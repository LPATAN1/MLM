using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Math;
using KittenJeb.Game.Rideshare;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Payload;

/// <summary>
/// DEPLOY PAYLOAD (user 12-31): the ship turns the bay to the way it flies, the latches let go and the doors open, the adapter lets the payload go straight out, the ship taps its thrusters twice to back off, the doors
/// shut. The payload is left alone in space, awake, without having done anything. As the satellites' (Starlink): one order per ship, saved with the game.
/// </summary>
internal static class PayloadDeploy
{
    internal enum Phase { Turning, Opening, Settling, Leaving, Shutting, Releasing }

    private sealed class Sequence
    {
        public Vehicle Ship = null!;
        public Phase Phase;
        public double Since, Next;
        public string Name = "";
        /// <summary>The way out through the doors and the ship's axis, in the ship's own frame.</summary>
        public double3 ExitDir, Axis;
        public bool Holding;
        public double TurnErr = double.NaN;
        public Part? Pending;
        public int Tries;
        /// <summary>What came out, when, and how far it has to go to be clear of the doors.</summary>
        public Vehicle? Out;
        public double OutAt, From, Far, Clear;
        public string Status = "";
        /// <summary>A rideshare column (Rideshare/): held where it is, by the player; when its last row was out; it stops for good.</summary>
        public bool Held, Enough;
        public double LastOut = double.NaN;
    }

    /// <summary>A payload on its way out: held on a straight line from the ship, so it touches nothing whatever the warp.</summary>
    private sealed class Exit { public Vehicle Ship = null!; public double3 DirAsmb, Rel, Sum; public double At, Clear, Last = double.NaN; public Steer.Peak Off; }

    /// <summary>What keeps a payload on its straight way out: its place in the ship's own frame against the one it should have. Without it the ship's own taps, never quite straight, slid it 2.3 m up the
    /// bay (seen 12-31). Never more than Most: what does not answer must not be flung when it does.</summary>
    internal static class Steer
    {
        internal struct Peak { public double Side; }
        internal const double Kp = 4, Ki = 5, Most = 0.4, Lost = 1.0;
        internal static double3 Speed(double3 want, double3 isAt, double dt, ref double3 sum)
        {
            double3 off = want - isAt;
            double far = off.Length();
            sum += off * (Ki * Math.Clamp(dt, 0, 0.05));
            double s = sum.Length();
            if (s > 0.25) sum *= 0.25 / s;
            double3 v = off * Kp + sum;
            double n = v.Length();
            return n > Most ? v * (Most / n) : v;
        }
    }

    private static readonly Dictionary<Vehicle, Sequence> Running = new();
    private static readonly Dictionary<Vehicle, Exit> Exiting = new();
    private static double _capLogAt = double.NegativeInfinity;
    private static readonly AccessTools.FieldRef<Vehicle, VehicleUpdateState> UpdateState = AccessTools.FieldRefAccess<Vehicle, VehicleUpdateState>("_threadWorkerUpdateState");

    public static bool IsRunning(Vehicle v) => Running.ContainsKey(v);
    /// <summary>Kept in full physics while one goes out (SatelliteControl).</summary>
    public static void Awake(HashSet<Vehicle> set) { foreach (Vehicle v in Running.Keys) set.Add(v); lock (Exiting) foreach (Vehicle v in Exiting.Keys) set.Add(v); }
    public static string Status(Vehicle v) => Running.TryGetValue(v, out var s) ? s.Status : "";
    /// <summary>0 to 1 over the whole sequence, for the bars.</summary>
    public static double Done(Vehicle v) => !Running.TryGetValue(v, out var s) ? 0 : s.Phase switch
    {
        Phase.Turning => double.IsNaN(s.TurnErr) ? 0 : 0.2 * (1 - Math.Clamp(s.TurnErr / 180, 0, 1)), Phase.Opening => 0.2 + 0.3 * Math.Clamp((KsaBridge.Now - s.Since) / (V3CargoGeo.End + 1), 0, 1),
        Phase.Settling => 0.52, Phase.Releasing => RideOps.Column(v) is { } col ? 0.3 + 0.6 * Math.Clamp(RideOps.Clock(col) / RideClock.End(RideOps.KindOf(col)), 0, 1) : 0.9, Phase.Leaving => 0.55 + 0.25 * Math.Clamp(s.Clear > 0 ? s.Far / s.Clear : 0, 0, 1), _ => 0.8 + 0.2 * Math.Clamp((KsaBridge.Now - s.Since) / V3CargoGeo.End, 0, 1),
    };

    /// <summary>Speed of the payload away from the ship, m/s, by the seconds since it was let go: the adapter's springs, then a tap, then the other one.</summary>
    internal static double Pace(double t) => t < 0 ? 0 : t < 1 ? 0.12 * t : t < Tap1 ? 0.12 : t < Tap1 + 1.5 ? 0.12 + 0.18 * (t - Tap1) / 1.5 : t < Tap2 ? 0.30 : t < Tap2 + 1.5 ? 0.30 + 0.20 * (t - Tap2) / 1.5 : 0.50;
    internal const double Tap1 = 3, Tap2 = 12, TapS = 0.9;
    /// <summary>The path of Pace: how far it is after so many seconds.</summary>
    internal static double Path(double t) { double d = 0; const double h = 0.05; for (double x = 0; x < t; x += h) d += Pace(x + h / 2) * Math.Min(h, t - x); return d; }

    /// <summary>Why it cannot be let go now, "": it can.</summary>
    public static string NotHere(Vehicle v)
    {
        try
        {
            if (v.Situation.HasAnyContact() || KsaBridge.Stands(v)) return "on the ground - deploy in space";
            if (v.PhysicsEnvironment.AtmosphericPressure > 100) return "in the atmosphere - deploy above ~70 km";
            if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind is DriverKind.Ascent or DriverKind.Landing or DriverKind.HlsAscent or DriverKind.MarsAscent) return "it is being flown - wait for the orbit";
            if (Autopilots.TryGet(v, out ap) && ap is { DriverKind: DriverKind.Maneuver } && KsaBridge.ActiveEngineCount(v) > 0) return "its engines burn - wait for the end";
        }
        catch { }
        return "";
    }

    /// <summary>What the order would say: "" it can start.</summary>
    public static string Why(Vehicle v) => Running.ContainsKey(v) ? "it is under way" : !PayloadBay.Is(v) ? "no payload bay" : PayloadBay.Payload(v) == null ? "the bay is empty" : MarsBase.MarsLift.Has(v) ? "the Mars lift stays in its bay: it works once landed" : RideOps.Column(v) != null && RideOps.Left(v) == 0 ? "its satellites are all out" : NotHere(v);

    public static string Start(Vehicle v)
    {
        string why = Why(v);
        if (why.Length > 0) return why;
        Part nose = PayloadBay.NoseOf(v.Parts)!, root = PayloadBay.Payload(v)!;
        var room = PayloadBay.Measure(nose, root);
        var s = new Sequence { Ship = v, Name = PayloadBook.NameOf(v), Since = KsaBridge.Now, ExitDir = double3.Normalize((-double3.UnitZ).Transform(nose.Asmb2VehicleAsmb)), Axis = double3.Normalize(double3.UnitX.Transform(nose.Asmb2VehicleAsmb)) };
        // all of it past the hull and the open leaves, and 5 m more
        s.Clear = 9.5 + Math.Max(0, room.Points > 0 ? room.Z1 : 2);
        Running[v] = s;
        if (Flown(v)) Open(s); else { s.Phase = Phase.Turning; s.Status = "turning the bay to the way it flies"; }
        Log.Info($"PAYLOAD '{v.Id}': deploying {s.Name} ({PayloadBay.PartsOf(root).Count} parts, {PayloadBay.MassOf(root).Kg / 1000:0.0} t, {room.Height:0.0} x {room.Width:0.0} x {room.Depth:0.0} m, room left {room.Left:0.00} m{(room.Leaves ? "" : ", WIDER THAN THE DOORS")}); clear after {s.Clear:0.0} m");
        return "deploying " + s.Name;
    }

    private static bool Flown(Vehicle v) => Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind != DriverKind.None;

    private static void Open(Sequence s)
    {
        s.Phase = Phase.Opening;
        s.Since = KsaBridge.Now;
        s.Next = s.Since + V3CargoGeo.End + 1;
        s.Status = "the latches let go";
        PayloadBay.SetDoors(s.Ship, true);
        Radio.RadioOps.Say("deploy");
    }

    /// <summary>Before it is let go: the doors shut again and it stays aboard. After: it goes on, there is nothing to call off.</summary>
    public static string Abort(Vehicle v)
    {
        if (!Running.TryGetValue(v, out var s)) return "nothing is under way";
        if (s.Phase is Phase.Leaving or Phase.Shutting) return "it is out already";
        if (s.Phase == Phase.Releasing)
        {
            if (RideOps.Column(v) is { } col) RideOps.Hold(col);
            s.Held = s.Enough = true; s.LastOut = KsaBridge.Now;
            Log.Info($"RIDESHARE '{v.Id}': called off, {RideOps.Left(v)} satellites stay aboard");
            return "the rest stay aboard, the doors shut in a moment";
        }
        Log.Info($"PAYLOAD '{v.Id}': called off ({s.Phase})");
        LetGo(s);
        PayloadBay.SetDoors(v, false);
        Running.Remove(v);
        return "the payload stays aboard, the doors shut";
    }

    private static void LetGo(Sequence s)
    {
        if (!s.Holding) return;
        s.Holding = false;
        try { if (Autopilots.TryGet(s.Ship, out var ap) && ap != null) { ap.Control.TranslationFlags = ThrusterMapFlags.None; if (ap.DriverKind == DriverKind.None) ap.Control.Release(false); } } catch { }
    }

    /// <summary>A loaded game's ship with this order under way (OrderMemo).</summary>
    internal static void Resumed(List<string> on)
    {
        foreach (var (v, s) in new List<KeyValuePair<Vehicle, Sequence>>(Running))
        {
            s.Ship = v;
            if (s.Phase is Phase.Opening or Phase.Settling or Phase.Leaving or Phase.Releasing) PayloadBay.SetDoors(v, true);
            if (s.Phase == Phase.Releasing && !s.Held && RideOps.Column(v) is { } col) RideOps.Go(col);
            on.Add($"{v.Id} goes on with its payload");
            Log.Info($"PAYLOAD '{v.Id}': goes on after the load: {s.Phase}, {s.Name}{(s.Out != null ? $" out as '{s.Out.Id}'" : "")}");
        }
        foreach (var (v, _) in Exiting) PayloadBay.Sleeping.AddOrUpdate(v, v);
    }

    // ------------------------------------------------------------------ in the physics hand-off
    public static void PhysicsTick(Vehicle v)
    {
        if (Exiting.Count > 0 && Exiting.TryGetValue(v, out var ex)) Hold(v, ex);
        if (Running.Count == 0 || !Running.TryGetValue(v, out var s)) return;
        if (s.Phase == Phase.Releasing && RideOps.Column(v) is { } ride) { try { RideOps.Lighten(v, ride); } catch (Exception e) { Log.Debug($"rideshare mass: {e.Message}"); } }
        if (Flown(v)) { s.TurnErr = double.NaN; s.Holding = false; return; }
        if (s.Phase == Phase.Shutting) return;
        s.TurnErr = Starlink.PointOut(v, s.ExitDir, s.Axis);
        if (!double.IsNaN(s.TurnErr)) s.Holding = true;
        // the two taps: away from what it has let go
        var ctl = Autopilots.For(v).Control;
        double t = s.Phase == Phase.Leaving ? KsaBridge.Now - s.OutAt : -1;
        bool tap = t >= Tap1 && t < Tap1 + TapS || t >= Tap2 && t < Tap2 + TapS;
        if (s.Phase == Phase.Releasing && RideOps.Column(v) is { } col) tap = !s.Held && RideClock.Tap(RideOps.KindOf(col), RideOps.Clock(col)) || !double.IsNaN(s.LastOut) && RideClock.TapAfter(KsaBridge.Now - s.LastOut);
        ctl.TranslationFlags = tap ? KsaBridge.TranslationFor(v, KsaBridge.V((-s.ExitDir).Transform(v.GetBody2Cci()))) : ThrusterMapFlags.None;
    }

    /// <summary>
    /// What goes out stays in full physics. A payload with nothing that moves was back on its rails in the same step, on the orbit it had when it was let go: KSA works a coasting craft's orbit out again only
    /// when time has gone by (PopulateAnalyticStatesFromKinematicStates), so the speed given here was thrown away and the taps alone moved it (seen 12-31: 1 m off its way after 7 s).
    /// </summary>
    internal static void InstallHooks(HarmonyLib.Harmony h)
    {
        var m = AccessTools.Method(typeof(PhysicsBubble), "RunFlightComputer");
        if (m == null) { Log.Warn("payload: PhysicsBubble.RunFlightComputer not found"); return; }
        h.Patch(m, postfix: new HarmonyMethod(typeof(PayloadDeploy), nameof(ComputerPostfix)));
    }

    private static void ComputerPostfix(object[] __args)
    {
        if (Exiting.Count == 0 || __args.Length == 0 || __args[0] is not VehicleUpdateState u) return;
        bool on;
        lock (Exiting) on = Exiting.ContainsKey(u.ReadOnlyVehicle);
        if (on) u.FlightComputerOutput.AnyActuatorCommanded = true;
    }

    private static void Hold(Vehicle v, Exit ex)
    {
        double t = KsaBridge.Now - ex.At;
        if (ex.Ship.IsDisposed || v.IsDisposed || t > 90) { lock (Exiting) Exiting.Remove(v); return; }
        try
        {
            var ps = ex.Ship.GetPhysicsStatesMutable();
            var cs = v.GetPhysicsStatesMutable();
            double3 dir = ex.DirAsmb.Transform(ps.Kinematic.Body2Phys), arm = cs.Kinematic.PositionPhys - ps.Kinematic.PositionPhys;
            if (Path(t) > ex.Clear + 2) { lock (Exiting) Exiting.Remove(v); return; }
            double now = ex.At + t;
            double3 rel = arm.Transform(ps.Kinematic.Body2Phys.Inverse());
            if (double.IsNaN(ex.Last)) ex.Rel = rel - ex.DirAsmb * Path(t);
            double3 want = ex.Rel + ex.DirAsmb * Path(t), fix = Steer.Speed(want, rel, double.IsNaN(ex.Last) ? 0 : now - ex.Last, ref ex.Sum);
            ex.Last = now;
            double off = (rel - want).Length();
            ex.Off.Side = Math.Max(ex.Off.Side, off);
            if (off > Steer.Lost) { Log.Info($"PAYLOAD: '{v.Id}' is {off:0.0} m off its way out after {t:0} s: left to itself"); lock (Exiting) Exiting.Remove(v); return; }
            cs.Kinematic.VelocityPhys = ps.Kinematic.VelocityPhys + dir * Pace(t) + fix.Transform(ps.Kinematic.Body2Phys) + (arm.Length() < 60 ? double3.Cross(ps.Kinematic.AngularVelocityPhys, arm) : default);
            cs.Kinematic.AngularVelocityPhys = ps.Kinematic.AngularVelocityPhys;
        }
        catch (Exception e) { Log.Debug($"payload exit hold: {e.Message}"); lock (Exiting) Exiting.Remove(v); }
    }

    // ------------------------------------------------------------------ every frame
    private static double _scanAt = double.NegativeInfinity;

    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _scanAt > 0.5) { _scanAt = wall; try { Scan(); } catch (Exception ex) { Log.Debug($"payload scan: {ex.Message}"); } }
        if (Running.Count == 0) return;
        try { CapWarp(); } catch { }
        double now = KsaBridge.Now;
        foreach (var s in new List<Sequence>(Running.Values))
            try { Step(s, now); }
            catch (Exception ex) { Log.Error($"PAYLOAD '{s.Ship.Id}' failed", ex); LetGo(s); Running.Remove(s.Ship); }
    }

    /// <summary>What is aboard sleeps, what is out is awake; the doors are never open under thrust, in the air or on a pad with its countdown on.</summary>
    private static void Scan()
    {
        if (Universe.CurrentSystem == null || Program.IsEditorOpen) return;
        var all = new List<Vehicle>();
        foreach (Vehicle o in Universe.CurrentSystem.All.OfType<Vehicle>()) all.Add(o);
        foreach (Vehicle v in all)
        {
            if (v.IsDisposed || v.Parts == null || v is KittenEva) continue;
            if (!PayloadBay.Is(v)) { if (!Exiting.ContainsKey(v) && Asleep(v)) PayloadBay.Wake(v); continue; }
            PayloadBay.Sleep(v.Parts, v);
            if (Running.ContainsKey(v) || !PayloadBay.DoorsOpen(v) || Starfactory.LiftOps.At(v.Id)) continue;
            bool stands = v.Situation.HasAnyContact() || KsaBridge.Stands(v);          // (on its own legs KSA sees no contact: the doors opened and shut twice a second)
            string why = v.PhysicsEnvironment.AtmosphericPressure > 100 && !stands ? "it is in the air" : Autopilots.TryGet(v, out var ap) && ap is { DriverKind: DriverKind.Ascent or DriverKind.Landing } ? "it is being flown"
                : PadLaunch.Running(v) || Poll.LaunchPoll.Running(v) ? "its countdown is on" : v.Situation.HasAnyContact() && StarshipControl.IsBooster(v) ? "it is stacked on the pad" : "";
            if (why.Length > 0) { Log.Info($"PAYLOAD '{v.Id}': {why}"); PayloadBay.SetDoors(v, false); }
        }
    }

    private static bool Asleep(Vehicle v)
    {
        if (PayloadBay.Sleeping.TryGetValue(v, out _)) return true;
        SequenceList? l = v.Parts.SequenceList;
        if (l == null) return false;
        int low = int.MaxValue;
        foreach (KSA.Sequence q in l.Sequences) if (!q.Parts.IsEmpty) low = Math.Min(low, q.Number);
        return low < int.MaxValue && PayloadBay.Sleeps(low);
    }

    public const double MaxWarp = 4;
    private static void CapWarp()
    {
        double cap = Running.Values.Any(s => s.Phase is Phase.Settling or Phase.Leaving or Phase.Releasing) ? MaxWarp : 10;
        if (Universe.GetSimulationSpeed() <= cap + 0.1) return;
        Universe.SetSimulationSpeed(cap, false);
        if (KsaBridge.Now - _capLogAt < 30) return;
        _capLogAt = KsaBridge.Now;
        UI.MainWindow.Notify($"Time warp held at x{cap:0} until the payload is out");
    }

    private static void Step(Sequence s, double now)
    {
        Vehicle v = s.Ship;
        if (v.IsDisposed || v.Parts == null || !Universe.CurrentSystem!.All.TryGet(v.Id, out Astronomical _)) { Running.Remove(v); return; }
        if (s.Phase is Phase.Turning or Phase.Opening && NotHere(v) is { Length: > 0 } no) { Log.Info($"PAYLOAD '{v.Id}': {no}"); Abort(v); return; }
        switch (s.Phase)
        {
            case Phase.Turning:
            {
                if (double.IsNaN(s.TurnErr) && now - s.Since < 2) return;
                double rate = v.BodyRates.Length() * 180 / Math.PI;
                bool ready = s.TurnErr < 3 && rate < 0.2;
                if (!ready && !double.IsNaN(s.TurnErr) && now - s.Since < 300) { s.Status = $"turning the bay to the way it flies: {s.TurnErr:0} deg off"; return; }
                Log.Info($"PAYLOAD '{v.Id}': {(ready ? "in its attitude" : "not in its attitude, it opens all the same")} ({s.TurnErr:0.0} deg, {rate:0.00} deg/s) after {now - s.Since:0} s");
                Open(s);
                return;
            }
            case Phase.Opening:
                s.Status = now - s.Since < V3CargoGeo.Unlatched ? "the latches let go" : now < s.Next ? $"the doors open: {Math.Clamp((now - s.Since - V3CargoGeo.Unlatched) / (V3CargoGeo.End - V3CargoGeo.Unlatched) * 100, 0, 100):0} %" : "the doors are open";
                if (now < s.Next) return;
                Radio.RadioOps.Say("cargodoor");
                s.Phase = Phase.Settling; s.Since = now; s.Next = now + 2;
                s.Status = "the doors are open, the ship holds still";
                return;
            case Phase.Settling:
                if (s.Pending == null)
                {
                    if (now < s.Next || v.BodyRates.Length() * 180 / Math.PI > 0.15 && now - s.Since < 60) return;
                    if (RideOps.Column(v) is { } col)
                    {
                        s.Phase = Phase.Releasing; s.Since = now; s.LastOut = double.NaN; s.Held = s.Enough = false;
                        s.Status = "the first row is ready";
                        RideOps.Go(col);
                        Log.Info($"RIDESHARE '{v.Id}': {s.Name}: {RideOps.Left(v)} satellites to let go, the column at {RideOps.Clock(col):0} s of {RideClock.End(RideOps.KindOf(col)):0}");
                        return;
                    }
                    Universe.SetSimulationSpeed(Math.Min(Universe.GetSimulationSpeed(), 1), false);          // the split itself, at the clock's pace
                    if (PayloadBay.Payload(v) is not { } root || PayloadBay.Node(PayloadBay.NoseOf(v.Parts)!) is not { } node) { Shut(s, "there is nothing on the adapter"); return; }
                    s.Pending = root;
                    s.Next = now + 4;
                    s.Status = "the adapter lets go";
                    Release(v, node);
                    return;
                }
                if (now < s.Next) return;
                s.Pending = null; s.Since = now;
                if (++s.Tries >= 3) { Log.Warn($"PAYLOAD '{v.Id}': KSA did not let it go"); Shut(s, "it did not come off"); }
                return;
            case Phase.Leaving:
            {
                double t = now - s.OutAt;
                s.Far = s.Out is { IsDisposed: false } o ? double3.Dot(o.GetPositionCci() - v.GetPositionCci(), s.ExitDir.Transform(v.GetBody2Cci())) - s.From : Path(t);
                bool tap = t >= Tap1 && t < Tap1 + TapS || t >= Tap2 && t < Tap2 + TapS;
                s.Status = tap ? $"thrusters: the ship backs off, {s.Far:0.0} m" : $"{s.Name} goes out: {s.Far:0.0} m of {s.Clear:0} m";
                if (s.Far < s.Clear && t < 90) return;
                if (s.Out is { IsDisposed: false } free) { lock (Exiting) { if (Exiting.Remove(free, out var ex)) Log.Info($"PAYLOAD '{v.Id}': never more than {ex.Off.Side * 100:0.0} cm off its way out"); } PayloadBay.Wake(free); }
                Log.Info($"PAYLOAD '{v.Id}': {s.Name} is {s.Far:0.0} m away after {t:0} s, on its own");
                Money($"{s.Name} is out, on its own.");
                Shut(s, "");
                return;
            }
            case Phase.Releasing: Ride(s, now); return;
            case Phase.Shutting:
                if (now < s.Next) return;
                Running.Remove(v);
                Log.Info($"PAYLOAD '{v.Id}': sequence complete");
                return;
        }
    }

    /// <summary>A rideshare column: its clock runs, each that leaves is written down; when the last one is clear of the doors they shut.</summary>
    private static void Ride(Sequence s, double now)
    {
        Vehicle v = s.Ship;
        if (RideOps.Column(v) is not { } col || RideOps.Aboard(v) is not { } ride) { Shut(s, "there is no column in the bay"); return; }
        int k = RideOps.KindOf(col); double t = RideOps.Clock(col);
        RideOps.Release(v, col, ride);
        if (t >= RideClock.End(k) - 0.01 && double.IsNaN(s.LastOut)) { s.LastOut = now; }
        if (double.IsNaN(s.LastOut)) { s.Status = s.Held ? $"held: {RideClock.Out(k, t)} of {ride.Count} out" : RideClock.Say(k, t); return; }
        int left = RideOps.Left(v);
        s.Status = left == 0 ? $"all {ride.Count} are out, the ship backs off" : $"{left} stay aboard, the ship backs off";
        if (now - s.LastOut < 14) return;
        Log.Info($"RIDESHARE '{v.Id}': {ride.Name}: {ride.Count - left} of {ride.Count} out after {now - s.Since:0} s");
        Money(left == 0 ? $"{ride.Name}: all {ride.Count} satellites are out. They climb to {ride.Orbit} by themselves." : $"{ride.Name}: {left} satellites stay aboard.");
        Shut(s, "");
    }
    /// <summary>The column held where it is, or on again: "" done.</summary>
    public static string Pause(Vehicle v, bool hold)
    {
        if (!Running.TryGetValue(v, out var s) || s.Phase != Phase.Releasing || !double.IsNaN(s.LastOut) || RideOps.Column(v) is not { } col) return "nothing goes out now";
        s.Held = hold;
        if (hold) RideOps.Hold(col); else RideOps.Go(col);
        Log.Info($"RIDESHARE '{v.Id}': {(hold ? "held" : "goes on")} at {RideOps.Clock(col):0.0} s");
        return "";
    }
    public static bool Releasing(Vehicle v) => Running.TryGetValue(v, out var s) && s.Phase == Phase.Releasing && double.IsNaN(s.LastOut);
    public static bool Held(Vehicle v) => Running.TryGetValue(v, out var s) && s.Held;

    private static void Money(string s) => Econ.Money.Say(s);

    private static void Shut(Sequence s, string why)
    {
        s.Phase = Phase.Shutting;
        s.Since = KsaBridge.Now;
        s.Next = s.Since + V3CargoGeo.End;
        s.Status = why.Length > 0 ? why + ", the doors shut" : "the doors shut";
        LetGo(s);
        PayloadBay.SetDoors(s.Ship, false);
    }

    private static readonly HashSet<Decoupler> Releases = new();

    /// <summary>Through KSA's own decouple queue, with a latch of ours that exists only for this: no charge, no bang.</summary>
    private static void Release(Vehicle v, Part.Connector node)
    {
        var d = new Decoupler("KJ_BAY_Latch", new Decoupler.TemplateData { Key = "KJ_BAY_Latch", Connector = new Part.ConnectorReference { KeyRef = node.Id }, Force = 0 }) { Parent = node.Parent.FullPart, Connector = node, Force = 0 };
        Releases.Add(d);
        InputEvents.IActivateInputBuffer.Add(new InputEvents.IActivateInputData { Operation = InputEvents.ActivateOp.Decouple, Vehicle = v, Decoupler = d });
    }

    /// <summary>From Starlink's hook on Decoupler.Decouple: a latch of ours is a plain split, named after the payload. True: it was.</summary>
    internal static bool Decouple(Decoupler d, Vehicle old, ref Vehicle? result)
    {
        if (!Releases.Remove(d)) return false;
        try
        {
            Vehicle owner = d.Parent.FullPart.Tree?.OwningVehicle ?? old;
            string want = PayloadBook.NameOf(owner), name = want;
            for (int i = 2; Universe.CurrentSystem!.All.TryGet(name, out Astronomical _); i++) name = $"{want} {i}";
            result = owner.Split(d.Connector, 0.0, out _, name);
        }
        catch (Exception ex) { Log.Error("PAYLOAD release failed", ex); result = null; }
        return true;
    }

    /// <summary>From Vehicle.Split's postfix: what came off is a payload. True: it was ours, no stage.</summary>
    public static bool OnSplit(Vehicle original, Vehicle created)
    {
        if (!Running.TryGetValue(original, out var s) || s.Pending == null) return false;
        Vehicle ship = original, load = created;
        if (PayloadBay.Is(created)) (ship, load) = (created, original);                 // the root was in the payload
        s.Pending = null;
        if (ship != original) { Running.Remove(original); Running[ship] = s; s.Ship = ship; }
        double now = KsaBridge.Now;
        s.Phase = Phase.Leaving; s.OutAt = now; s.Since = now; s.Out = load;
        PayloadBay.Sleeping.AddOrUpdate(load, load);
        try
        {
            s.From = double3.Dot(load.GetPositionCci() - ship.GetPositionCci(), s.ExitDir.Transform(ship.GetBody2Cci()));
            VehicleUpdateState? mine = UpdateState(load), theirs = UpdateState(ship);
            if (mine != null && theirs != null)
                foreach (CollisionAvoidancePair pair in mine.CollisionAvoidancePairs)
                    if (pair.Other(mine) == theirs) { pair.SuppressAllContacts = true; pair.OverlapThisStep = true; }
        }
        catch (Exception ex) { Log.Debug($"payload split: {ex.Message}"); }
        lock (Exiting) Exiting[load] = new Exit { Ship = ship, DirAsmb = s.ExitDir, At = now, Clear = s.Clear };
        try { BigSats.BigOps.Out(load, s.Name); } catch (Exception ex) { Log.Error("big satellite not written down", ex); }
        foreach (Econ.Craft c in Econ.Fleet.In(ship.Id)) if (c.Payload.Length > 0) { Log.Info($"PAYLOAD: {c.Name} carries {c.Payload} no more"); c.Payload = ""; }
        Log.Info($"PAYLOAD '{ship.Id}': {s.Name} let go as '{load.Id}' ({load.Parts.Count} parts, {load.TotalMass / 1000:0.0} t)");
        return true;
    }

    // ------------------------------------------------------------------ for the menus
    /// <summary>One line on the bay, for any screen.</summary>
    public static string Line(Vehicle v) => IsRunning(v) ? Status(v) : RideOps.Column(v) is { } col ? RideOps.Line(v, col) : PayloadBay.Payload(v) is { } r ? $"{PayloadBook.NameOf(v)}, {PayloadBay.MassOf(r).Kg / 1000:0.0} t" : "the bay is empty";

    /// <summary>The doors by hand: "" done, or why not.</summary>
    public static string Doors(Vehicle v, bool open)
    {
        if (IsRunning(v)) return "the payload is on its way: stop that first";
        if (Starfactory.LiftOps.At(v.Id)) return "the payload lift works at it";
        if (open)
        {
            if (v.Situation.HasAnyContact() || KsaBridge.Stands(v)) return "not on the ground";
            string no = NotHere(v);
            if (no.Length > 0) return no;
        }
        PayloadBay.SetDoors(v, open);
        return "";
    }
}
