using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KittenJeb.Modules;
using KSA;

namespace KittenJeb.Game;

internal static class Starlink
{
    private enum Phase { Turning, Opening, Deploying, Closing }

    private sealed class Sequence
    {
        public Vehicle Ship = null!;
        public Phase Phase;
        public double Next;
        public int Deployed, InPair;
        public Part? Pending;
        public double PendingAt;
        public readonly HashSet<Part> Failed = new();
        public KeyframeAnimationModule? Door;
        /// <summary>Out of the slot (ship assembly frame), the ship's axis, and the point on the axis level with the
        /// slot: measured with the door shut, before the sequence opens it.</summary>
        public double3 ExitDir, Axis, SlotPoint;
        public bool HasSlot;
        /// <summary>The ship turned and held for the release (slot horizontal toward prograde, nose up): when it began
        /// turning, and whether KittenJeb holds its attitude.</summary>
        public double TurnSince;
        public bool Holding;
        /// <summary>Attitude error (deg) from the last physics hand-off (NaN: not held).</summary>
        public double TurnErr = double.NaN;
        /// <summary>The dispenser's piston: the stack still to move along the ship's axis (m), and the satellite it is
        /// bringing level with the slot.</summary>
        public double PistonLeft;
        public Part? Aligning;
        public double PistonLast = double.NaN, PistonTotal;
        /// <summary>Door end first: the satellite KSA can let go (the end of its stack in the part tree) takes the place
        /// of the one next to the slot, the others move up one place (positions handed to PhysicsTick), so the
        /// satellite seen at the door is the one that leaves.</summary>
        public List<(Part part, double3 pos)>? Swap;
        public Part? Swapped;
        public string Status = "";
    }

    private static readonly Dictionary<Vehicle, Sequence> Running = new();
    /// <summary>Every satellite let out this session, with its ship (for the in-game test log).</summary>
    public static readonly List<(Vehicle ship, Vehicle sat)> Out = new();
    private static readonly AccessTools.FieldRef<Vehicle, VehicleUpdateState> UpdateState =
        AccessTools.FieldRefAccess<Vehicle, VehicleUpdateState>("_threadWorkerUpdateState");

    public static bool IsSat(Part p)
    {
        string id = p.Template?.Id ?? "";
        return id.Contains("STARLINK", StringComparison.OrdinalIgnoreCase);
    }

    public static int Count(Vehicle v)
    {
        int n = 0;
        PartTree? tree = v.Parts;
        if (tree == null) return 0;
        foreach (Part p in tree.Parts) if (!p.IsSubPart && IsSat(p)) n++;
        return n;
    }

    public static bool IsRunning(Vehicle v) => Running.ContainsKey(v);
    public static List<Vehicle> RunningShips() => new(Running.Keys);
    public static string Status(Vehicle v) => Running.TryGetValue(v, out var s) ? s.Status : "";

    /// <summary>The ship's PEZ module (the door) if the vehicle has one.</summary>
    private static Part? PezModule(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
        {
            string id = p.Template?.Id ?? "";
            if (!p.IsSubPart && id.Contains("_SHIP_PEZ", StringComparison.Ordinal)) return p;
        }
        return null;
    }

    public static string Start(Vehicle v)
    {
        if (Running.ContainsKey(v)) return "already running";
        int n = Count(v);
        if (n == 0) return "no Starlink aboard";
        string why = NotHere(v);
        if (why.Length > 0) return why;
        var seq = new Sequence { Ship = v, Phase = Phase.Opening, Next = KsaBridge.Now };
        Part? pez = PezModule(v);
        if (pez != null)
            foreach (KeyframeAnimationModule a in pez.Modules.Get<KeyframeAnimationModule>()) { seq.Door = a; break; }
        // the slot is where the door leaf sits SHUT: measured in that pose (a vehicle built in the VAB comes with the
        // door open, and the open leaf stands aside of the slot), then the door is put back as it was
        if (seq.Door != null)
        {
            float was = seq.Door.TimeGoal;
            seq.Door.ApplyAnimationTransforms(0f);
            seq.HasSlot = Slot(v, out seq.ExitDir, out seq.Axis, out seq.SlotPoint);
            seq.Door.ApplyAnimationTransforms(was);
        }
        else seq.HasSlot = Slot(v, out seq.ExitDir, out seq.Axis, out seq.SlotPoint);
        Running[v] = seq;
        if (Config.Current.Starship.StarlinkTurnForRelease && seq.HasSlot && !Flown(v))
        {
            seq.Phase = Phase.Turning;
            seq.TurnSince = KsaBridge.Now;
            seq.Status = "turning: the slot to prograde, nose up";
            Log.Info($"STARLINK '{v.Id}': turning for the release (slot horizontal toward prograde, nose up)");
        }
        else OpenDoor(seq);
        if (seq.HasSlot)
            Log.Info($"STARLINK '{v.Id}': slot out along ({seq.ExitDir.X:0.00} {seq.ExitDir.Y:0.00} {seq.ExitDir.Z:0.00}), level with ({seq.SlotPoint.X:0.00} {seq.SlotPoint.Y:0.00} {seq.SlotPoint.Z:0.00}) on the axis");
        Log.Info($"STARLINK '{v.Id}': sequence started, {n} satellite(s), door {(seq.Door != null ? "found" : "none (deploying along the stack)")}");
        return $"deploying {n} satellite(s)";
    }

    /// <summary>A loaded game's ship letting its satellites out (OrderMemo).</summary>
    internal static void Resumed(List<string> on)
    {
        foreach (var (v, s) in new List<KeyValuePair<Vehicle, Sequence>>(Running))
        {
            s.Ship = v;
            if (s.Door != null && s.Phase is Phase.Opening or Phase.Deploying) s.Door.TimeGoal = s.Door.Shared.Duration;
            on.Add($"{v.Id} goes on letting its satellites out");
            Log.Info($"STARLINK '{v.Id}': goes on after the load: {s.Phase}, {s.Deployed} out, {Count(v)} aboard");
        }
    }

    private static void OpenDoor(Sequence seq)
    {
        seq.Phase = Phase.Opening;
        seq.Next = KsaBridge.Now;
        if (seq.Door == null) return;
        seq.Door.TimeGoal = seq.Door.Shared.Duration;
        seq.Next = KsaBridge.Now + Math.Max(seq.Door.Shared.Duration, 1) + 1;
        seq.Status = "opening the PEZ door";
        Radio.RadioOps.Say("deploy");
    }

    /// <summary>A KittenJeb autopilot is flying the ship: its attitude is left alone (released in that attitude).</summary>
    private static bool Flown(Vehicle v) => Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind != DriverKind.None;

    /// <summary>
    /// The release attitude: the slot's way out horizontal along the track, toward prograde (each satellite leaves with
    /// +0.5 m/s along its motion: a little higher, it falls behind the ship and never comes back to it - the train
    /// forms by itself and the push is not wasted: they raise anyway, user 10-14), the ship's axis up. KSA's flight
    /// computer points the control axes there (VehicleControl.PointAt). Returns the error (deg), NaN when not held.
    /// </summary>
    private static double HoldRelease(Sequence seq)
    {
        Vehicle v = seq.Ship;
        if (!seq.HasSlot || Flown(v)) { ReleaseHold(seq); return double.NaN; }
        double off = PointOut(v, seq.ExitDir, seq.Axis);
        if (!double.IsNaN(off)) seq.Holding = true;
        return off;
    }

    /// <summary>The ship held with that way out along its track and its axis up; the error, deg.</summary>
    internal static double PointOut(Vehicle v, double3 exit, double3 axis)
    {
        var sv = v.Orbit.StateVectors;
        double3 up = double3.Normalize(sv.PositionCci);
        double3 horiz = sv.VelocityCci - up * double3.Dot(sv.VelocityCci, up);
        if (horiz.LengthSquared() < 1e-6) return double.NaN;
        double3 pro = double3.Normalize(horiz);
        // body triad (exit, axis) -> world triad (prograde, up)
        double3 e1 = double3.Normalize(exit);
        double3 e2 = double3.Normalize(axis - e1 * double3.Dot(axis, e1));
        double3 e3 = double3.Cross(e1, e2);
        double3 f1 = pro, f2 = up, f3 = double3.Cross(f1, f2);
        double3 Map(double3 b) => f1 * double3.Dot(b, e1) + f2 * double3.Dot(b, e2) + f3 * double3.Dot(b, e3);
        double3 xW = Map(double3.UnitX.Transform(v.Helm2Body)), yW = Map(double3.UnitY.Transform(v.Helm2Body));
        Autopilots.For(v).Control.PointAt(KsaBridge.V(xW), KsaBridge.V(yW));
        doubleQuat b2c = v.GetBody2Cci();
        double ex = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(e1.Transform(b2c)), f1), -1, 1));
        double ax = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(e2.Transform(b2c)), f2), -1, 1));
        return Math.Max(ex, ax) * 180 / Math.PI;
    }

    private static void ReleaseHold(Sequence seq)
    {
        if (!seq.Holding) return;
        seq.Holding = false;
        try { if (Autopilots.TryGet(seq.Ship, out var ap) && ap != null && ap.DriverKind == DriverKind.None) ap.Control.Release(false); } catch { }
    }

    public static void Abort(Vehicle v)
    {
        if (!Running.TryGetValue(v, out var seq)) return;
        Log.Info($"STARLINK '{v.Id}': aborted by the pilot after {seq.Deployed}");
        Close(seq);
        Running.Remove(v);
    }

    private static void Close(Sequence seq)
    {
        ReleaseHold(seq);
        try { if (seq.Door != null) seq.Door.TimeGoal = 0; } catch { }
    }

    private const double PistonSpeed = 0.3;   // m/s
    private const double PistonRange = 9.0;   // m either way from where the stack was built

    /// <summary>
    /// The piston, from Vehicle.PrepareWorker (before KSA's physics step, as the leg suspension moves its parts): the
    /// satellites still aboard slide along the ship's axis together; their colliders follow.
    /// </summary>
    /// <summary>A satellite just out: its ship, the way out of the slot (ship assembly frame) and until when (game s)
    /// its velocity is held at the ship's + StarlinkExitSpeed out of the slot.</summary>
    private sealed class Exit { public Vehicle Ship = null!; public double3 DirAsmb; public double Until; }
    private static readonly Dictionary<Vehicle, Exit> Exiting = new();
    private const double ExitHoldS = 8;

    /// <summary>
    /// Holds a satellite leaving the slot at the ship's velocity + the exit speed, from inside the physics hand-off
    /// (as the piston): the one push at the split is lost under time warp - 10-14 at x30 they left at 0 m/s or anywhere,
    /// in all directions (the pilot saw it). For ExitHoldS (4 m at 0.5 m/s: clear of the hull), then it is free.
    /// </summary>
    private static void HoldExit(Vehicle v)
    {
        if (!Exiting.TryGetValue(v, out var ex)) return;
        double now = KsaBridge.Now;
        if (now > ex.Until || ex.Ship.IsDisposed || v.IsDisposed) { Exiting.Remove(v); return; }
        try
        {
            var ps = ex.Ship.GetPhysicsStatesMutable();
            var cs = v.GetPhysicsStatesMutable();
            double3 dir = ex.DirAsmb.Transform(ps.Kinematic.Body2Phys);
            cs.Kinematic.VelocityPhys = ps.Kinematic.VelocityPhys + dir * Config.Current.Starship.StarlinkExitSpeed;
            cs.Kinematic.AngularVelocityPhys = ps.Kinematic.AngularVelocityPhys;
        }
        catch (Exception e) { Log.Debug($"STARLINK exit hold: {e.Message}"); Exiting.Remove(v); }
    }

    public static void PhysicsTick(Vehicle v)
    {
        if (Exiting.Count > 0) HoldExit(v);
        if (!Running.TryGetValue(v, out var seq)) return;
        // the flight computer takes its target in the physics hand-off (as the autopilots do): set from the mod's frame
        // loop it was lost, the ship never turned (10-14: 179 deg off for 5 min, KSA's own error 0)
        if (seq.Phase != Phase.Closing && (seq.Phase == Phase.Turning || seq.Holding)) seq.TurnErr = HoldRelease(seq);
        if (seq.Swap != null)
        {
            foreach (var (p, pos) in seq.Swap) Moved(p, pos - p.PositionParentAsmb);
            seq.Swap = null;
        }
        if (Math.Abs(seq.PistonLeft) <= 0.001) return;
        double now = KsaBridge.Now;
        double dt = double.IsNaN(seq.PistonLast) ? 0 : Math.Clamp(now - seq.PistonLast, 0, 0.25);
        seq.PistonLast = now;
        if (dt <= 0) return;
        double step = Math.Clamp(seq.PistonLeft, -PistonSpeed * dt, PistonSpeed * dt);
        double3 d = seq.Axis * step;
        foreach (Part p in v.Parts.Parts)
            if (!p.IsSubPart && IsSat(p)) Moved(p, d);
        seq.PistonLeft -= step;
        seq.PistonTotal += step;
        if (Math.Abs(seq.PistonLeft) <= 0.001)
        {
            seq.PistonLeft = 0;
            seq.Next = now + 1;   // settle, then out
            seq.Status = $"#{seq.Deployed + 1} level with the slot";
        }
    }

    /// <summary>Moves a satellite aboard along with its subparts and colliders (from PrepareWorker only).</summary>
    private static void Moved(Part p, double3 d)
    {
        p.PositionParentAsmb += d;
        foreach (Part sp in p.SubParts)
        {
            sp.ResetCachedPosMatrixValues();
            var cols = sp.Modules.Get<ColliderModule>();
            for (int i = 0; i < cols.Length; i++) cols[i].NeedsColliderUpdate = true;
        }
        var own = p.Modules.Get<ColliderModule>();
        for (int i = 0; i < own.Length; i++) own[i].NeedsColliderUpdate = true;
    }

    /// <summary>
    /// The stack seen from the door: its satellites from the tree's root (on the dispenser) to the end KSA can let go.
    /// When the root end is the one nearer the slot, the plan that puts the end in the root's place and moves every
    /// other satellite one place away from the door; null when the end is already the nearer one.
    /// </summary>
    private static List<(Part, double3)>? DoorFirst(Sequence seq, Part end)
    {
        var chain = new List<Part> { end };
        while (chain[^1].TreeParent != null && IsSat(chain[^1].TreeParent!)) chain.Add(chain[^1].TreeParent!);
        if (chain.Count < 2) return null;
        chain.Reverse();   // root .. end
        double dRoot = Math.Abs(double3.Dot(Centre(chain[0]) - seq.SlotPoint, seq.Axis));
        double dEnd = Math.Abs(double3.Dot(Centre(end) - seq.SlotPoint, seq.Axis));
        if (dEnd <= dRoot) return null;
        var plan = new List<(Part, double3)> { (end, chain[0].PositionParentAsmb) };
        for (int i = 0; i < chain.Count - 1; i++) plan.Add((chain[i], chain[i + 1].PositionParentAsmb));
        return plan;
    }

    /// <summary>Highest time warp while satellites are being released or opened (user 10-14: above x30 the ship and the
    /// satellites still at the slot are in full physics and it lags; at x30 all worked at good fps).</summary>
    public const double DeployMaxWarp = 30;
    private static double _capLogAt = double.NegativeInfinity;

    /// <summary>Releasing, or satellites out but not yet open and settled.</summary>
    public static bool Deploying()
    {
        if (Running.Count > 0) return true;
        foreach (var (ship, sat) in Out)
            if (!sat.IsDisposed && !SatelliteControl.IsReady(sat)) return true;
        return false;
    }

    private static void CapWarp()
    {
        if (Universe.GetSimulationSpeed() <= DeployMaxWarp + 0.5 || !Deploying()) return;
        Universe.SetSimulationSpeed(DeployMaxWarp, false);
        if (KsaBridge.Now - _capLogAt > 30)
        {
            _capLogAt = KsaBridge.Now;
            Log.Info($"STARLINK: time warp held at x{DeployMaxWarp:0} while the satellites are released and opened");
            UI.MainWindow.Notify($"Time warp held at x{DeployMaxWarp:0} until the Starlinks are out and open");
        }
    }

    public static void Update()
    {
        try { CapWarp(); } catch { }
        try { ShutOnPad(Program.ControlledVehicle); } catch { }
        if (Running.Count == 0) return;
        double now = KsaBridge.Now;
        var cfg = Config.Current.Starship;
        foreach (var seq in new List<Sequence>(Running.Values))
        {
            try
            {
                Step(seq, now, cfg);
            }
            catch (Exception ex)
            {
                Log.Error($"STARLINK '{seq.Ship.Id}' failed", ex);
                Close(seq);
                Running.Remove(seq.Ship);
            }
        }
    }

    private static void Step(Sequence seq, double now, StarshipSettings cfg)
    {
        Vehicle v = seq.Ship;
        if (v.Parts == null || !Universe.CurrentSystem!.All.TryGet(v.Id, out Astronomical _))
        {
            Running.Remove(v);
            return;
        }
        double err = seq.TurnErr;
        if (seq.Phase == Phase.Turning && double.IsNaN(err) && now - seq.TurnSince < 2) return;   // first hand-off pending
        if (seq.Phase == Phase.Turning)
        {
            double rate = v.BodyRates.Length() * 180 / Math.PI;
            bool ready = !double.IsNaN(err) && err < 3 && rate < 0.2;
            if (double.IsNaN(err) || ready || now - seq.TurnSince > 300)
            {
                Log.Info($"STARLINK '{v.Id}': {(ready ? "in the release attitude" : double.IsNaN(err) ? "attitude not held" : "still turning after 300 s - releasing anyway")} (error {err:0.0} deg, {rate:0.00} deg/s) after {now - seq.TurnSince:0} s");
                OpenDoor(seq);
            }
            else seq.Status = $"turning for the release: {err:0} deg off, {rate:0.0} deg/s";
            return;
        }
        if (now < seq.Next) return;
        switch (seq.Phase)
        {
            case Phase.Opening:
                seq.Phase = Phase.Deploying;
                Radio.RadioOps.Say("door");
                seq.Next = now;
                return;

            case Phase.Deploying:
                if (seq.Pending != null)
                {
                    // KSA did not let it go: leave it and go on with the others
                    if (now - seq.PendingAt < 3) return;
                    Log.Info($"STARLINK '{v.Id}': {seq.Pending.Template.Id} did not separate, skipped");
                    seq.Failed.Add(seq.Pending);
                    seq.Pending = null;
                }
                Part? next = NextSat(v, seq);
                if (next == null)
                {
                    seq.Phase = Phase.Closing;
                    if (seq.Deployed > 0) Radio.RadioOps.Say("allout");
                    seq.Next = now + 20;   // the last one clear of the slot
                    seq.Status = $"{seq.Deployed} deployed, closing the door";
                    return;
                }
                Part.Connector? link = LinkToStack(next);
                if (link == null)
                {
                    Log.Info($"STARLINK '{v.Id}': {next.Template.Id} is not attached to anything, skipped");
                    seq.Failed.Add(next);
                    return;
                }
                // the one at the door goes first: hand the end of the stack the door place (hidden in the hull)
                if (seq.HasSlot && seq.Swapped != next)
                {
                    seq.Swapped = next;
                    var plan = DoorFirst(seq, next);
                    if (plan != null)
                    {
                        seq.Swap = plan;
                        Log.Info($"STARLINK '{v.Id}': #{seq.Deployed + 1} {next.Template.Id} takes the door place of its stack ({plan.Count} satellites moved one place)");
                        return;
                    }
                }
                if (seq.Swap != null) return;   // PhysicsTick moves them
                if (seq.HasSlot && seq.Aligning != next)
                {
                    double off = double3.Dot(seq.SlotPoint - Centre(next), seq.Axis);
                    if (Math.Abs(off) > 0.01)
                    {
                        if (Math.Abs(seq.PistonTotal + off) > PistonRange)
                        {
                            Log.Info($"STARLINK '{v.Id}': {next.Template.Id} is {off:0.00} m from the slot, beyond the piston's {PistonRange} m: released where it is");
                        }
                        else
                        {
                            seq.Aligning = next;
                            seq.PistonLeft = off;
                            seq.PistonLast = double.NaN;
                            seq.Status = $"piston: bringing #{seq.Deployed + 1} to the slot ({off:+0.00;-0.00} m)";
                            Log.Info($"STARLINK '{v.Id}': piston moves the stack {off:+0.00;-0.00} m to bring {next.Template.Id} level with the slot");
                            return;
                        }
                    }
                }
                if (Math.Abs(seq.PistonLeft) > 0.001) return;   // still moving
                seq.Aligning = null;
                Log.Info($"STARLINK '{v.Id}': releasing #{seq.Deployed + 1} (parent {next.TreeParent?.Template.Id}, {next.TreeChildren.Count} children) at {link.Id}");
                seq.Pending = next;
                seq.PendingAt = now;
                Release(v, next, link);
                seq.Status = $"deploying #{seq.Deployed + 1} ({(seq.InPair == 0 ? "A" : "B")})";
                return;

            case Phase.Closing:
                Close(seq);
                Log.Info($"STARLINK '{v.Id}': sequence complete, {seq.Deployed} deployed{(seq.Failed.Count > 0 ? $", {seq.Failed.Count} stuck" : "")}");
                Running.Remove(v);
                return;
        }
    }

    /// <summary>
    /// Next satellite: the end of a stack (nothing below it), the stacks taken in turn so each pair is one from each.
    /// </summary>
    private static Part? NextSat(Vehicle v, Sequence seq)
    {
        var ends = new List<(int column, Part sat)>();
        var tops = new List<Part>();
        foreach (Part p in v.Parts.Parts)
        {
            if (p.IsSubPart || !IsSat(p) || seq.Failed.Contains(p) || p.TreeChildren.Count > 0) continue;
            // the stack it belongs to: its first satellite (the one on the dispenser)
            Part top = p;
            while (top.TreeParent != null && IsSat(top.TreeParent)) top = top.TreeParent;
            int k = tops.IndexOf(top);
            if (k < 0) { tops.Add(top); k = tops.Count - 1; }
            ends.Add((k, p));
        }
        if (ends.Count == 0) return null;
        // stacks in a fixed order (across the dispenser), A then B
        ends.Sort((a, b) => Lateral(a.sat).CompareTo(Lateral(b.sat)));
        return ends[Math.Min(seq.InPair, ends.Count - 1)].sat;
    }

    /// <summary>The middle of a satellite (its bounds), not its node: the piston centres that on the slot.</summary>
    private static double3 Centre(Part p)
    {
        try
        {
            var b = p.BoundingBoxPartAsmb;
            double3 c = (b.Min + b.Max) * 0.5;
            if (c.IsFinite()) return p.PositionVehicleAsmb + c.Transform(p.Asmb2VehicleAsmb);
        }
        catch { }
        return p.PositionVehicleAsmb;
    }

    private static double Lateral(Part p)
    {
        Part top = p;
        while (top.TreeParent != null && IsSat(top.TreeParent)) top = top.TreeParent;
        double3 x = top.PositionVehicleAsmb;
        return Math.Atan2(x.Z, x.Y);
    }

    /// <summary>The satellite's connector to what holds it (the dispenser or the satellite above), whichever node.</summary>
    private static Part.Connector? LinkToStack(Part sat)
    {
        if (sat.TreeParent == null) return null;
        foreach (Part.Connector c in sat.Connectors)
            if (c.Connection != null && c.Connection.OtherPart(sat) == sat.TreeParent) return c;
        return null;
    }

    /// <summary>Our releases: KSA's decouple path (it runs the split where KSA expects it) without the pyro puff.</summary>
    private static readonly HashSet<Decoupler> Releases = new();

    /// <summary>
    /// Lets the satellite go at that connector through KSA's own decouple queue, with a decoupler of ours that exists
    /// only for this (the dispenser's latch has no charge: no puff, no bang, no push along the stack).
    /// </summary>
    private static void Release(Vehicle v, Part sat, Part.Connector link)
    {
        var d = new Decoupler("KJ_PEZ_Latch", new Decoupler.TemplateData { Key = "KJ_PEZ_Latch", Connector = new Part.ConnectorReference { KeyRef = link.Id }, Force = 0 })
        {
            Parent = sat,
            Connector = link,
            Force = 0,
        };
        Releases.Add(d);
        InputEvents.IActivateInputBuffer.Add(new InputEvents.IActivateInputData
        {
            Operation = InputEvents.ActivateOp.Decouple,
            Vehicle = v,
            Decoupler = d,
        });
    }

    public static bool InstallHooks(Harmony h)
    {
        var m = AccessTools.Method(typeof(Decoupler), nameof(Decoupler.Decouple));
        if (m == null) return false;
        h.Patch(m, prefix: new HarmonyMethod(typeof(Starlink), nameof(DecouplePrefix)));
        var e = AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.EditorUpdateModules));
        if (e != null) h.Patch(e, prefix: new HarmonyMethod(typeof(Starlink), nameof(EditorDoorPrefix)));
        return true;
    }

    private static bool DecouplePrefix(Decoupler __instance, Vehicle oldVehicle, ref Vehicle? __result)
    {
        if (Payload.PayloadDeploy.Decouple(__instance, oldVehicle, ref __result)) return false;
        if (!Releases.Remove(__instance)) return true;
        try
        {
            Vehicle owner = __instance.Parent.FullPart.Tree?.OwningVehicle ?? oldVehicle;
            // a Starlink leaves as Starlink3-N-k (Constellation); simulators keep KSA's ship_n
            string? name = SatelliteControl.IsSatPart(__instance.Parent) ? Constellation.NameFor(owner) : null;
            __result = owner.Split(__instance.Connector, 0.0, out _, name);
        }
        catch (Exception ex)
        {
            Log.Error("STARLINK release failed", ex);
            __result = null;
        }
        return false;
    }

    // ---- the PEZ door: open in the VAB (to load the satellites), shut on the pad (real Starships launch closed)

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<KeyframeAnimationModule, object> EditorOpened = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, object> PadChecked = new();

    private static bool IsPezDoor(KeyframeAnimationModule a) =>
        (a.Parent?.FullPart?.Template?.Id ?? "") is var id && (id.Contains("_SHIP_PEZ", StringComparison.Ordinal) || id == V3CargoGeo.Part);

    private static void EditorDoorPrefix(PartTree tree)
    {
        try
        {
            foreach (KeyframeAnimationModule a in tree.Modules.Get<KeyframeAnimationModule>())
            {
                if (!IsPezDoor(a) || EditorOpened.TryGetValue(a, out _)) continue;
                EditorOpened.Add(a, a);
                a.TimeGoal = a.Shared.Duration;   // once per door: the pilot can still close it
            }
        }
        catch { }
    }

    /// <summary>A Starship on the ground (built with its door open in the VAB): the door shuts before launch.</summary>
    private static void ShutOnPad(Vehicle? v)
    {
        if (v == null || PadChecked.TryGetValue(v, out _) || v.Parts == null) return;
        PadChecked.Add(v, v);
        if (v.HasLaunched) return;
        Part? pez = PezModule(v);
        if (pez == null) return;
        foreach (KeyframeAnimationModule a in pez.Modules.Get<KeyframeAnimationModule>())
            if (a.TimeGoal > 0) { a.TimeGoal = 0; Log.Info($"STARLINK '{v.Id}': PEZ door closed for launch"); }
    }

    /// <summary>The door of the dispenser opened or shut by whoever loads the ship on the ground (the Gigabay).</summary>
    public static void Door(Vehicle v, bool open)
    {
        if (v.Parts == null || Running.ContainsKey(v) || PezModule(v) is not { } pez) return;
        foreach (KeyframeAnimationModule a in pez.Modules.Get<KeyframeAnimationModule>())
        {
            float goal = open ? a.Shared.Duration : 0;
            if (a.TimeGoal == goal) continue;
            a.TimeGoal = goal;
            Log.Info($"STARLINK '{v.Id}': PEZ door {(open ? "opens for its satellites" : "shut")}");
        }
    }

    /// <summary>Why the sequence cannot run here (empty: it can): the satellites only go out in space.</summary>
    public static string NotHere(Vehicle v)
    {
        try
        {
            if (v.Situation.HasAnyContact()) return "on the ground - deploy in space";
            if (v.PhysicsEnvironment.AtmosphericPressure > 100) return "in the atmosphere - deploy above ~70 km";
        }
        catch { }
        return "";
    }

    /// <summary>
    /// From Vehicle.Split's postfix: a satellite of a running sequence came off. Pushes it out of the PEZ slot, keeps the
    /// ship from shoving it while it is still inside the hull, and schedules the next one. True = it was ours.
    /// </summary>
    public static bool OnSplit(Vehicle original, Vehicle created)
    {
        if (!Running.TryGetValue(original, out var seq) || seq.Pending == null) return false;
        Part sat = seq.Pending;
        if (sat.Tree?.OwningVehicle != created && !created.Parts.Contains(sat)) return false;
        seq.Pending = null;
        seq.Deployed++;
        if (seq.Deployed == 1) Radio.RadioOps.Say("firstout");
        Out.Add((original, created));
        var cfg = Config.Current.Starship;
        double now = KsaBridge.Now;
        try
        {
            var ps = original.GetPhysicsStatesMutable();
            doubleQuat body2Phys = ps.Kinematic.Body2Phys;
            double3 dirAsmb = seq.HasSlot ? seq.ExitDir : default;
            if (dirAsmb.LengthSquared() > 0.5)
            {
                var cs = created.GetPhysicsStatesMutable();
                double3 dv = dirAsmb.Transform(body2Phys) * cfg.StarlinkExitSpeed;
                double mSat = created.TotalMass, mShip = original.TotalMass;
                cs.Kinematic.VelocityPhys += dv * (mShip / (mShip + mSat));
                ps.Kinematic.VelocityPhys -= dv * (mSat / (mShip + mSat));
                // 11-14 (KSA 5707): Split set both orbits BEFORE this push, and a vehicle going on rails keeps an orbit that is
                // not older than its state (PhysicsBubble.PopulateAnalyticStatesFromKinematicStates). 5707 puts the ship and
                // the satellite on rails at x30 (5482 did not), so they flew the pre-push orbit: no exit, a slow drift along the
                // stack. The orbits again from the pushed states (as Split does, and HlsRope).
                created.SetFlightPlan(new FlightPlan(cs.ComputeOrbit(created.OrbitColor), created.Hash));
                original.SetFlightPlan(new FlightPlan(ps.ComputeOrbit(original.OrbitColor), original.Hash));
            }
            // inside the hull it overlaps the ship's colliders: no contacts until it is out (KSA drops the pair then)
            var mine = UpdateState(created);
            var theirs = UpdateState(original);
            if (mine != null && theirs != null)
                foreach (CollisionAvoidancePair pair in mine.CollisionAvoidancePairs)
                    if (pair.Other(mine) == theirs) { pair.SuppressAllContacts = true; pair.OverlapThisStep = true; }
        }
        catch (Exception ex)
        {
            Log.Debug($"STARLINK exit push failed: {ex.Message}");
        }
        if (seq.HasSlot && seq.ExitDir.LengthSquared() > 0.5)
            Exiting[created] = new Exit { Ship = original, DirAsmb = seq.ExitDir, Until = now + ExitHoldS };
        bool second = seq.InPair == 1;
        seq.InPair = second ? 0 : 1;
        seq.Next = now + (second ? cfg.StarlinkPairInterval : cfg.StarlinkPairGap);
        seq.Status = $"{seq.Deployed} deployed, next in {seq.Next - now:0} s";
        int took = 0;
        foreach (Part p in created.Parts.Parts) if (!p.IsSubPart && IsSat(p)) took++;
        if (SatelliteControl.IsSatPart(sat) && Config.Current.Starship.StarlinkAutoDeploy) SatelliteControl.ScheduleDeploy(created, original);
        Log.Info($"STARLINK '{original.Id}': #{seq.Deployed} {sat.Template.Id} out as '{created.Id}' at {cfg.StarlinkExitSpeed:0.0} m/s ({took} satellite(s), {created.Parts.Count} parts in it)");
        return true;
    }

    /// <summary>
    /// The PEZ slot (ship assembly frame): the direction out of it across the ship's axis, the axis, and the point on
    /// the axis level with the slot. From the door panel's mesh (the door subpart, wherever its animation puts it).
    /// </summary>
    private static bool Slot(Vehicle v, out double3 exit, out double3 axis, out double3 level)
    {
        exit = axis = level = default;
        Part? pez = PezModule(v);
        if (pez == null) return false;
        axis = double3.Normalize(double3.UnitX.Transform(pez.Asmb2VehicleAsmb));
        double3 origin = pez.PositionVehicleAsmb;
        // the door's outer skin (vertices out at the hull, not its hinge arms inside): the opening it closes
        var pts = new List<double3>();
        double rMax = 0;
        foreach (Part sp in pez.SubParts)
        {
            if (!(sp.Template?.Id ?? "").Contains("Anim", StringComparison.Ordinal)) continue;
            var meshes = new List<MeshReference>();
            foreach (PartModelModule m in sp.Modules.Get<PartModelModule>()) if (m.PartModel?.Template?.Mesh?.Get() is { } a) meshes.Add(a);
            foreach (PartModelDynamicModule m in sp.Modules.Get<PartModelDynamicModule>()) if (m.PartModelDynamic?.Template?.Mesh?.Get() is { } b) meshes.Add(b);
            double4x4 mat = sp.MatrixAsmb2VehicleAsmb;
            foreach (MeshReference mesh in meshes)
                if (mesh.PositionsCompare != null)
                    foreach (double3[] prim in mesh.PositionsCompare)
                        foreach (double3 q in prim)
                        {
                            double3 c = q.Transform(mat) - origin;
                            double3 rad = c - axis * double3.Dot(c, axis);
                            rMax = Math.Max(rMax, rad.Length());
                            pts.Add(c);
                        }
        }
        if (pts.Count == 0 || rMax < 1) return false;
        double lo = double.MaxValue, hi = double.MinValue;
        double3 sum = default;
        int n = 0;
        foreach (double3 c in pts)
        {
            double along = double3.Dot(c, axis);
            double3 rad = c - axis * along;
            if (rad.Length() < rMax - 0.25) continue;
            lo = Math.Min(lo, along);
            hi = Math.Max(hi, along);
            sum += rad;
            n++;
        }
        if (n == 0 || sum.Length() < 1e-6) return false;
        exit = double3.Normalize(sum);
        double mid = 0.5 * (lo + hi);
        // the door's parts reach above the opening: the opening itself is the gap in the hull behind the door
        if (HullGap(pez, origin, axis, exit, out double gLo, out double gHi))
        {
            Log.Info($"STARLINK '{v.Id}': PEZ slot (gap in the hull) {gHi - gLo:0.00} m tall, from {gLo:0.00} to {gHi:0.00} m along the PEZ module's axis (door parts {lo:0.00}..{hi:0.00})");
            mid = 0.5 * (gLo + gHi);
        }
        else Log.Info($"STARLINK '{v.Id}': no gap found in the hull, slot from the door parts {lo:0.00}..{hi:0.00} m");
        // the pilot's fine trim on top
        level = origin + axis * (mid + Config.Current.Starship.StarlinkSlotOffset);
        return true;
    }

    /// <summary>
    /// The opening in the PEZ module's hull facing the door: over the hull's outer skin (5 deg x 0.1 m cells, +-30 deg
    /// around the exit), the longest run of heights left uncovered.
    /// </summary>
    private static bool HullGap(Part pez, double3 origin, double3 axis, double3 exit, out double lo, out double hi)
    {
        lo = hi = 0;
        double3 e2 = double3.Normalize(double3.Cross(axis, exit));
        var tris = new List<(double3 a, double3 b, double3 c)>();
        foreach (Part sp in pez.SubParts)
        {
            string id = sp.Template?.Id ?? "";
            if (id.Contains("Anim", StringComparison.Ordinal) || id.Contains("Thruster", StringComparison.Ordinal)) continue;
            var meshes = new List<MeshReference>();
            foreach (PartModelModule m in sp.Modules.Get<PartModelModule>()) if (m.PartModel?.Template?.Mesh?.Get() is { } a) meshes.Add(a);
            foreach (PartModelDynamicModule m in sp.Modules.Get<PartModelDynamicModule>()) if (m.PartModelDynamic?.Template?.Mesh?.Get() is { } b) meshes.Add(b);
            double4x4 mat = sp.MatrixAsmb2VehicleAsmb;
            foreach (MeshReference mesh in meshes)
                if (mesh.PositionsCompare != null)
                    foreach (double3[] prim in mesh.PositionsCompare)
                        for (int k = 0; k + 2 < prim.Length; k += 3)
                            tris.Add((prim[k].Transform(mat) - origin, prim[k + 1].Transform(mat) - origin, prim[k + 2].Transform(mat) - origin));
        }
        if (tris.Count == 0) return false;
        // hull radius: the most common radius of the skin
        var radii = new List<double>();
        foreach (var t in tris)
        {
            double3 c = (t.a + t.b + t.c) / 3;
            double r = (c - axis * double3.Dot(c, axis)).Length();
            if (r > 2) radii.Add(r);
        }
        if (radii.Count < 50) return false;
        radii.Sort();
        double rHull = radii[(int)(radii.Count * 0.75)];
        const double cell = 0.1, deg = 5, win = 30;
        double hMin = double.MaxValue, hMax = double.MinValue;
        foreach (var t in tris) { double h = double3.Dot(t.a, axis); hMin = Math.Min(hMin, h); hMax = Math.Max(hMax, h); }
        int nh = (int)Math.Ceiling((hMax - hMin) / cell) + 1, na = (int)(2 * win / deg);
        if (nh <= 2 || nh > 2000) return false;
        var cov = new bool[nh, na];
        double[] us = { 1 / 3.0, 0.1, 0.8, 0.1, 0.45, 0.45, 0.1 }, vs = { 1 / 3.0, 0.1, 0.1, 0.8, 0.45, 0.1, 0.45 };
        foreach (var t in tris)
        {
            for (int k = 0; k < us.Length; k++)
            {
                double3 q = t.a + (t.b - t.a) * us[k] + (t.c - t.a) * vs[k];
                double h = double3.Dot(q, axis);
                double3 rad = q - axis * h;
                double r = rad.Length();
                if (r < rHull - 0.25 || r > rHull + 0.3) continue;
                double ang = Math.Atan2(double3.Dot(rad, e2), double3.Dot(rad, exit)) * 180 / Math.PI;
                if (Math.Abs(ang) >= win) continue;
                cov[(int)((h - hMin) / cell), (int)((ang + win) / deg)] = true;
            }
        }
        // heights where the window is (nearly) all open; of the runs of them with skin below AND above (the nose
        // tapering away is open too), the longest up to 4 m
        var open = new bool[nh];
        for (int i = 0; i < nh; i++)
        {
            int c = 0;
            for (int a = 0; a < na; a++) if (cov[i, a]) c++;
            open[i] = c <= na / 4;
        }
        int bestStart = -1, bestLen = 0;
        for (int i = 0; i < nh;)
        {
            if (!open[i]) { i++; continue; }
            int st = i;
            while (i < nh && open[i]) i++;
            int len = i - st;
            bool below = st > 0, above = i < nh;
            if (below && above && len >= 2 && len * cell <= 4 && len > bestLen) { bestStart = st; bestLen = len; }
        }
        if (bestStart < 0) return false;
        lo = hMin + bestStart * cell;
        hi = hMin + (bestStart + bestLen) * cell;
        return true;
    }
}
