using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The NOMAD, the pressurised rover (user 01-01-2027, docs/ROVER.md): a house on six wheels brought by the cargo ship. Here: what each one is doing, its wheels on the real ground (as the StarAnts:
/// springs and tyres of ours, written as speeds right before KSA's step), its moving pieces (wings, mast, door, steps, lockers), its parking in time warp, and the keys. Its
/// arithmetic is RoverDrive, its energy and cabin RoverLife, its glasses RoverScreens, what it carries RoverStow.
/// </summary>
internal static class RoverOps
{
    internal sealed class Clip { public double T; public bool Out; }

    internal sealed class State
    {
        public readonly RoverDrive Drive = new();
        public readonly Dictionary<string, Clip> Clips = new();
        public readonly Dictionary<string, Part> Pieces = new();
        public readonly Dictionary<string, double3> Home = new();
        public readonly RoverLife.Store Life = new();
        public bool Found, ParkNow, Logged;
        public double RestFor, WarpParkAt = double.NegativeInfinity, LookAt, LogAt, G = 1.62, Tilt;
        public double3? Order, Face; public bool OrderCrab; public double OrderUntil;
        public double TiltL, TiltR;
        public string? Exit, Enter; public double AskedAt; public bool DoorByUs;
        public readonly RoverLamps.Set Light = new(); public readonly RoverLock.Store Air = new(); public bool InDoorway, InPorch, LightsWere = true, LightKnown, Hurry; public string Wait = "";
        public bool Cabin = true; public bool Lamps { get => Light.Beam != RoverLamps.Off; set => Light.Beam = value ? Math.Max(Light.Beam, RoverLamps.Low) : RoverLamps.Off; }
        public double Roll, Pitch, Climb;
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    private static bool _complained;

    public static bool Is(Vehicle? v)
    {
        if (v == null || v is KittenEva) return false;
        if (States.TryGetValue(v, out _)) return true;
        foreach (Part p in v.Parts.Parts) return p.Template.Id == RoverGeo.Part;
        return false;
    }

    public static State Of(Vehicle v) => States.GetValue(v, _ => { var s = new State(); foreach (string c in ClipNames) s.Clips[c] = new Clip(); return s; });
    public static List<Vehicle> Vehicles()
    {
        var l = new List<Vehicle>();
        if (Universe.CurrentSystem != null) foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>()) if (!v.IsDisposed) l.Add(v);
        return l;
    }
    public static readonly string[] ClipNames = new[] { "sun", "mast", "door", "hatch", "steps" }.Concat(Enumerable.Range(0, 10).Select(i => "lock" + i)).ToArray();

    public static List<Vehicle> All() => Vehicles().Where(Is).ToList();

    // ------------------------------------------------------------------ where it is
    public static double3 CcfOf(Vehicle v) => StarAnt.CcfOf(v);
    public static doubleQuat Body2Ccf(Vehicle v) => StarAnt.Body2Ccf(v);
    /// <summary>A point of its part's frame in the body's fixed frame.</summary>
    public static double3 PointCcf(Vehicle v, double3 asmb) => CcfOf(v) + (asmb - v.CenterOfMassAsmb).Transform(Body2Ccf(v));

    // ------------------------------------------------------------------ orders
    /// <summary>Go there by itself (straight: used to come off the lift's platform), sideways if said.</summary>
    public static void Go(Vehicle v, double3 ccf, bool crab, double seconds)
    {
        State s = Of(v); s.Order = ccf; s.OrderCrab = crab; s.Face = null; s.OrderUntil = Environment.TickCount64 / 1000.0 + seconds; Wake(v, s);
    }

    /// <summary>Turn on the spot until its nose points along this line (fixed frame).</summary>
    public static void Turn(Vehicle v, double3 ccf) { State s = Of(v); s.Order = null; s.Face = ccf; s.OrderUntil = Environment.TickCount64 / 1000.0 + 60; Wake(v, s); }

    private static void Wake(Vehicle v, State s)
    {
        HlsPark.ReleaseUnit(v);
        s.ParkNow = false; s.RestFor = Environment.TickCount64 / 1000.0;
        if (v.Situation.IsOnRails() && Grounded(v)) v.TakeOffRails();
    }

    public static bool Moving(Vehicle v) => States.TryGetValue(v, out State? s) && (s.Order != null || s.Face != null || s.Drive.Busy || Keys(v) != (0, 0, 0));
    public static void ParkForWarp(Vehicle v) => Of(v).WarpParkAt = Environment.TickCount64 / 1000.0;

    /// <summary>KSA asks whether it may coast or be put on rails: on its springs it touches nothing, so it would be taken for falling. Null: not one of ours.</summary>
    public static bool? Parks(Vehicle v) => Is(v) && Grounded(v) ? States.TryGetValue(v, out State? s) && s.ParkNow : null;

    /// <summary>Standing (or a hop away from) the ground: on its springs it has no contact KSA knows of.</summary>
    public static bool Grounded(Vehicle v) { try { return v.Parent is Celestial && (v.GetRadarAltitude() < 8 || v.Situation.HasTerrainContact()); } catch { return false; } }

    // ------------------------------------------------------------------ keys
    /// <summary>W S ahead and back, A D the wheel (or sideways as a crab), Q E round on the spot.</summary>
    private static (double ahead, double side, double spot) Keys(Vehicle v)
    {
        if (Program.ControlledVehicle != v || StarAntRts.On || RoverWalk.Player(v) != null) return default;     // (who walks inside has the keys)
        ThrusterMapFlags f = default;
        try { f = v.GetThrusterFlags(); } catch { }
        double K(ThrusterMapFlags a, ThrusterMapFlags b) => (f.HasFlag(a) ? 1 : 0) - (f.HasFlag(b) ? 1 : 0);
        return (K(ThrusterMapFlags.PitchDown, ThrusterMapFlags.PitchUp), K(ThrusterMapFlags.YawLeft, ThrusterMapFlags.YawRight), K(ThrusterMapFlags.RollLeft, ThrusterMapFlags.RollRight));
    }

    // ------------------------------------------------------------------ physics (Patches.PrepareWorkerPrefix)
    public static void Physics(Vehicle v, double dt)
    {
        if (!(dt > 0) || v is KittenEva || !Is(v)) return;
        try { Step(v, Of(v), dt); }
        catch (Exception ex)
        {
            if (_complained) return;
            _complained = true;
            Log.Error($"rover physics failed on '{v.Id}'", ex);
        }
    }

    private const double MaxSpringDt = 0.055, RestAfter = 1.0, RestSpeed = 0.04;

    private static double Height(Celestial body, double3 at)
    {
        double r = at.Length(), g = body.GetTerrainHeightFromDirCcf(at / r, true);
        if (CargoLift.FloorAt(at, out double floor)) g = Math.Max(g, floor);
        return r - body.MeanRadius - g;
    }

    private static void Step(Vehicle v, State s, double dt)
    {
        if (!s.Found) Find(v, s);
        if (!v.HasPhysicsBubble || v.Parent is not Celestial body) return;
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 velCcf, out doubleQuat q);
        double3 com = v.CenterOfMassAsmb; double mass = v.TotalMass, r0 = pos.Length(), g = ((IParentBody)body).Mu / (r0 * r0);
        s.G = g;
        double over = Height(body, pos);
        if (over > 40) { s.Drive.Stop(); return; }                  // flown, dropped or aboard: nothing to do with the ground
        if (HlsPark.IsParked(v)) { s.Drive.Stop(); return; }
        double wall = Environment.TickCount64 / 1000.0;
        doubleQuat inv = q.Inverse(), b2p = st.Kinematic.Body2Phys;
        double3 up = (pos / r0).Transform(inv);

        // ---- what it is asked
        bool mine = Program.ControlledVehicle == v;
        var (ahead, side, spot) = Keys(v);
        bool keys = ahead != 0 || side != 0 || spot != 0;
        if (keys) { s.Order = null; s.Face = null; }
        if ((s.Order != null || s.Face != null) && wall > s.OrderUntil) { Log.Info($"rover '{v.Id}': order given up"); s.Order = null; s.Face = null; }
        if (s.Order is double3 goal)
        {
            double3 to = (goal - pos).Transform(inv); double far = Math.Sqrt(to.Y * to.Y + to.Z * to.Z);
            if (far < 0.35) { s.Order = null; }
            else if (s.OrderCrab) { s.Drive.Crab = true; ahead = Math.Clamp(to.Y / 1.5, -0.7, 0.7); side = Math.Clamp(to.Z / 1.5, -0.7, 0.7); }
            else { double a = Math.Atan2(to.Z, to.Y); ahead = Math.Abs(a) < 1 ? Math.Clamp(far / 8, 0.1, 0.6) : 0; side = Math.Clamp(a * 2, -1, 1); spot = Math.Abs(a) >= 1 ? Math.Sign(a) : 0; }
        }
        else if (s.Face is double3 nose)
        {
            double3 d = nose.Transform(inv); double a = Math.Atan2(d.Z, d.Y);
            if (Math.Abs(a) < 0.012) s.Face = null; else spot = Math.Clamp(a * 2.5, -1, 1);
        }
        double have = BatteryFraction(v);
        if (have <= 0.005) ahead = side = spot = 0;
        bool asks = ahead != 0 || side != 0 || spot != 0;
        // it does not go off with its steps down or its door open: they come in first
        s.Hurry = false; s.Wait = "";
        if (asks && !Shut(s)) { s.Clips["door"].Out = s.Clips["steps"].Out = false; for (int i = 0; i < 10; i++) s.Clips["lock" + i].Out = false; if (!ReadyToRoll(s)) { ahead = side = spot = 0; s.Hurry = true; s.Wait = s.Clips["door"].T > 0 ? "closing the door" : s.Clips["steps"].T > 0 ? "folding the steps" : "closing the lockers"; } }
        else if (asks && RoverHouse.SitAll(v) is string crew) { ahead = side = spot = 0; s.Wait = crew; }
        else if (have <= 0.005) s.Wait = "the battery is empty";
        bool slow = s.Clips["sun"].T > 0.02 || s.Clips["mast"].T > 0.02;

        // ---- the ground coming, ten times a second
        if (wall - s.LookAt > 0.1)
        {
            s.LookAt = wall;
            double dir = s.Drive.V < -0.1 || Math.Abs(s.Drive.V) <= 0.1 && ahead < 0 ? -1 : 1;
            double3 f = new double3(0, dir, 0).Transform(q);
            Span<double> hs = stackalloc double[10];
            for (int i = 0; i < hs.Length; i++) hs[i] = (pos + f * (i * RoverDrive.Every)).Length() - Height(body, pos + f * (i * RoverDrive.Every));
            // (heights along a straight line in space: the world's own roundness is nothing in 15 m)
            s.Drive.Safe = RoverDrive.LookAhead(hs, g);
        }
        s.Drive.Wish(ahead, side, spot, g, slow, dt);
        if (s.Order == null && s.OrderCrab && !s.Drive.Busy) { s.Drive.Crab = false; s.OrderCrab = false; }

        bool asked = asks || s.Drive.Busy || s.Order != null || s.Face != null, railed = v.Situation.IsOnRails();
        double low = com.X - over * up.X;
        if (railed && !asked && low > 0.03 && dt <= MaxSpringDt) asked = true;            // parked lower than it stands: its springs lift it
        double3 velB = velCcf.Transform(inv), fwd = new double3(0, 1, 0).Transform(q), rup = pos / r0;
        s.Climb = double3.Dot(fwd, rup) * s.Drive.V + double3.Dot(new double3(0, 0, 1).Transform(q), rup) * s.Drive.Side;
        s.Pitch = Math.Asin(Math.Clamp(up.Y, -1, 1)); s.Roll = Math.Asin(Math.Clamp(up.Z, -1, 1)); s.Tilt = Math.Acos(Math.Clamp(up.X, -1, 1));
        s.Life.MotorJ += s.Drive.Watts(mass, g, s.Climb) * dt;
        if (railed && !asked) return;

        double3 spin = st.Kinematic.AngularVelocityPhys.Transform(b2p.Inverse());
        var I = v.TotalMassPropsBody.Inertia; double3 inertia = new(I.XX, I.YY, I.ZZ);
        double3 dv, dw; bool stands;
        if (dt > MaxSpringDt)
        {
            // a step too long for springs (few frames a second, or a little warp): laid on the plane of the ground under its wheels, whatever the step
            double G(double y, double z) { double3 at = pos + (new double3(0, y, z) - com).Transform(q); return Height(body, at); }
            double a = G(1.74, 1.58), b = G(1.74, -1.58), c = G(-1.74, 1.58), d = G(-1.74, -1.58), mid = (a + b + c + d) / 4;
            // nothing asked of it: put down right there, still, on KSA's rails. By its speeds it never was: with Mars' gravity and warp's steps of 2 s it went up 8 m in each (428, Nomad 1 at x600, 44 m up)
            if (!asked && Math.Abs(mid) < StarAnt.SetDown(dt))
            {
                double3 upC = pos / r0, at = pos; doubleQuat qn = q;
                if (up.X > 0.5)
                {
                    double3 xw = double3.Normalize(up + new double3(0, (a + b - c - d) / (4 * 1.74), (a + c - b - d) / (4 * 1.58))).Transform(q), yw = new double3(0, 1, 0).Transform(q); yw = double3.Normalize(yw - xw * double3.Dot(yw, xw));
                    at = pos - upC * mid; qn = KittenJeb.Modules.DockJets.FromAxes(xw, yw, double3.Cross(xw, yw));
                }
                st.UpdateFromSurface(st.Origin.Time, body, at, qn, Situation.Landed);
                s.ParkNow = true; return;
            }
            double3 flat = double3.Normalize(up + new double3(0, (a + b - c - d) / (4 * 1.74), (a + c - b - d) / (4 * 1.58)));
            double k = 1 / Math.Max(dt, 0.15); double3 want = new double3(0, s.Drive.V, s.Drive.Side), x = new(1, 0, 0);
            want -= flat * double3.Dot(want, flat);
            dv = want - up * (Math.Clamp(mid, -0.3, 0.3) * k) + up * StarAnt.Hover(g, dt) - velB;
            dw = double3.Cross(x, flat) * k + up * s.Drive.W - spin;
            s.Drive.Roll(dt); stands = Math.Abs(mid) < 0.04 && up.X > 0.9;
        }
        else
        {
            Span<double> high = stackalloc double[6];
            for (int i = 0; i < 6; i++)
            {
                var (y, z) = RoverGeo.Hubs[i]; double c = Math.Cos(s.Drive.Steer[i]) * RoverDrive.Reach, sn = Math.Sin(s.Drive.Steer[i]) * RoverDrive.Reach;
                double At(double k) => Height(body, pos + (new double3(0, y + k * c, z + k * sn) - com).Transform(q));
                high[i] = RoverDrive.Touch(At(0), At(1), At(-1));
            }
            (dv, dw, double load, int down) = s.Drive.Push(high, up, velB, spin, com, mass, inertia, g, dt);
            stands = Math.Abs(load - mass * g) < 0.2 * mass * g && down >= 5 && up.X > 0.85;
        }
        if (!double.IsFinite(dv.X + dv.Y + dv.Z + dw.X + dw.Y + dw.Z)) return;
        if (asked && railed) v.TakeOffRails();
        st.Kinematic.VelocityPhys += dv.Transform(b2p);
        st.Kinematic.AngularVelocityPhys += dw.Transform(b2p);

        // ---- parked by KSA's own way when it has nothing to do
        double motion = velB.Length() + spin.Length();
        if (!asked && stands && motion < 0.1 && wall - s.WarpParkAt < 1) s.ParkNow = true;
        else if (mine || asked || motion >= RestSpeed || !stands) { s.RestFor = wall; s.ParkNow = false; }
        else s.ParkNow = wall - s.RestFor > RestAfter;
        if (mine && asks && wall > s.LogAt)
        {
            s.LogAt = wall + 5;
            Log.Info(FormattableString.Invariant($"rover '{v.Id}': asked {ahead:0.0}/{side:0.0}/{spot:0.0}, {s.Drive.V:0.0} m/s (safe {s.Drive.Safe:0.0}), real {velB.Y:0.0}/{velB.Z:0.0}, nose {s.Pitch * 57.3:0} side {s.Roll * 57.3:0} deg, battery {have * 100:0} %, step {dt:0.000} s"));
        }
        if (!s.Logged) { s.Logged = true; Log.Info(FormattableString.Invariant($"rover '{v.Id}': {mass:0} kg, centre of mass {com.X:0.00} m up, g {g:0.00}, pieces {s.Pieces.Count}")); }
    }

    /// <summary>It fell on its side: stood up where it is (a button; nothing of this on a slope it can drive).</summary>
    public static string Right(Vehicle v)
    {
        State s = Of(v);
        if (s.Tilt < 0.9) return "it stands on its wheels";
        if (v.Parent is not Celestial body) return "not here";
        Wake(v, s); s.Drive.Stop();
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat q);
        double3 up = double3.Normalize(pos), y = new double3(0, 1, 0).Transform(q); y -= up * double3.Dot(y, up);
        if (y.Length() < 0.2) { y = new double3(1, 0, 0).Transform(q); y -= up * double3.Dot(y, up); }
        y = double3.Normalize(y);
        pos = up * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(up, true) + v.CenterOfMassAsmb.X + 0.3);
        st.UpdateFromSurface(Universe.GetElapsedTime(), body, pos, KittenJeb.Modules.DockJets.FromAxes(up, y, double3.Cross(up, y)), st.Props.Situation);
        Log.Info($"rover '{v.Id}' stood up again");
        return "";
    }

    // ------------------------------------------------------------------ battery
    public static double BatteryFraction(Vehicle v) { var (c, cap) = BatteryEdit.Of(v); return cap > 0 ? Math.Clamp(c / cap, 0, 1) : 0; }

    // ------------------------------------------------------------------ the moving pieces
    private static void Find(Vehicle v, State s)
    {
        s.Found = true;
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id == RoverGeo.Part)
                foreach (Part sp in p.SubParts) { s.Pieces[sp.Id] = sp; s.Home[sp.Id] = sp.PositionParentAsmb; }
    }

    /// <summary>Everything in: it may drive.</summary>
    public static bool Shut(State s) => s.Clips.All(c => c.Key is "sun" or "mast" or "hatch" || c.Value.T <= 0 && !c.Value.Out);
    private static bool ReadyToRoll(State s) => s.Clips.All(c => c.Key is "sun" or "mast" or "hatch" || c.Value.T <= 0.001);

    /// <summary>A piece's place at a moment of its clip (33 keys, straight between them).</summary>
    internal static (double3 at, doubleQuat rot) Pose(RoverGeo.Track t, double k)
    {
        double f = Math.Clamp(k, 0, 1) * (RoverGeo.Keys - 1); int i = Math.Min((int)f, RoverGeo.Keys - 2); f -= i;
        double K(int n) => t.Keys[i * 7 + n] * (1 - f) + t.Keys[(i + 1) * 7 + n] * f;
        double x = K(3), y = K(4), z = K(5), w = K(6), n = Math.Sqrt(x * x + y * y + z * z + w * w);
        return (new double3(K(0), K(1), K(2)), new doubleQuat(x / n, y / n, z / n, w / n));
    }

    /// <summary>A wing tipped up about its hinge (the way the Sun is low): + for the left one, - for the right one.</summary>
    internal static (double3 at, doubleQuat rot) Tip(double3 at, doubleQuat rot, double3 hinge, double angle)
    {
        doubleQuat t = doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), angle);
        return (hinge + (at - hinge).Transform(t), doubleQuat.Concatenate(rot, t));
    }

    private static readonly double3 Away = new(-60, 0, 0);

    internal static void Move(State s, double dt)
    {
        // never both doors of the airlock, never the door before the steps, never the steps in before the door; and each door only with the same pressure on both its sides
        RoverLock.Step(s.Air, s.Air.Out, s.Clips["door"].Out, s.Clips["door"].T, s.Clips["hatch"].Out, s.Clips["hatch"].T, dt);
        foreach (var (name, c) in s.Clips)
        {
            bool want = c.Out;
            if (name == "door" && want && (s.Clips["steps"].T < 0.55 || s.Clips["hatch"].T > 0 || !s.Air.DoorSafe)) want = false;
            if (name == "hatch" && want && (s.Clips["door"].T > 0 || !s.Air.HatchSafe)) want = false;
            if (name == "hatch" && !want && s.InDoorway && c.T > 0) want = true;                       // somebody is in its way
            if (name == "door" && !want && s.InPorch && c.T > 0) want = true;                          // (the steps wait for the door)
            if (name == "steps" && !want && s.Clips["door"].T > 0) want = true;
            // the wings come down flat before they fold
            if (name == "sun" && !want && Math.Abs(s.TiltL) + Math.Abs(s.TiltR) > 0.01) want = true;
            c.T = Math.Clamp(c.T + (want ? 1 : -1) * dt * (s.Hurry && !want ? 1.7 : 1) / RoverGeo.Seconds(name), 0, 1);
        }
        double l = 0, r = 0;
        if (s.Clips["sun"] is { Out: true, T: >= 1 } && Math.Abs(s.Drive.V) + Math.Abs(s.Drive.Side) < 0.05 && s.Life.SunBody is double3 sb && s.Life.Flux > 0)
        {
            double a = Math.Atan2(-sb.Z, sb.X);
            l = Math.Clamp(a, 0, 1.5); r = Math.Clamp(a, -1.5, 0);
        }
        s.TiltL = RoverDrive.Ramp(s.TiltL, l, 0.12 * dt); s.TiltR = RoverDrive.Ramp(s.TiltR, r, 0.12 * dt);
    }

    private static void Put(Vehicle v, State s)
    {
        foreach (RoverGeo.Track t in RoverGeo.Tracks)
        {
            if (!s.Pieces.TryGetValue(t.Id, out Part? p)) continue;
            var (at, rot) = Pose(t, s.Clips[t.Clip].T);
            if (t.Clip == "sun") (at, rot) = t.Id.Contains("SUNL", StringComparison.Ordinal) ? Tip(at, rot, RoverGeo.SunHingeL, s.TiltL) : Tip(at, rot, RoverGeo.SunHingeR, s.TiltR);
            p.PositionParentAsmb = at; p.Asmb2ParentAsmb = rot;
        }
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            double3 at = new(RoverGeo.WheelR + s.Drive.Drop[i], y, z);
            doubleQuat steer = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), s.Drive.Steer[i]);
            if (s.Pieces.TryGetValue(RoverGeo.Wheels[i], out Part? w)) { w.PositionParentAsmb = at; w.Asmb2ParentAsmb = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), s.Drive.Spin[i]), steer); }
            if (s.Pieces.TryGetValue(RoverGeo.Forks[i], out Part? f)) { f.PositionParentAsmb = at; f.Asmb2ParentAsmb = steer; }
        }
        // a bed slept in shows its blanket over who is in it, an empty one its blanket folded back
        foreach (IVASeat seat in v.Parts.Modules.Get<IVASeat>())
        {
            string id = seat.TemplateId ?? ""; int k = id.IndexOf("Seat_bed", StringComparison.Ordinal);
            if (k < 0) continue;
            string bed = id[(k + 8)..]; bool used = seat.AssignedKittenHash != KeyHash.Zero && RoverWalk.Of(seat) == null;
            Show("DUVET", !used); Show("SLEEP", used);
            void Show(string what, bool on)
            {
                string key = $"KJ_ROVER_{what}{bed}_1";
                if (s.Pieces.TryGetValue(key, out Part? p)) p.PositionParentAsmb = on ? s.Home[key] : Away;
            }
        }
    }

    private static bool Close(Vehicle v, IViewport vp, double m) { try { return vp.GetCamera().GetPositionEgo(v).Length() < m; } catch { return true; } }

    /// <summary>What KSA is about to draw of one (CargoLift's hook on every model): its cabin only from near by.</summary>
    public static bool Shows(Vehicle v, string model, IViewport? vp)
    {
        if (!(model.StartsWith("KJ_ROVER_CABIN", StringComparison.Ordinal) || model.StartsWith("KJ_ROVER_CASE", StringComparison.Ordinal)
            || model.StartsWith("KJ_ROVER_DUVET", StringComparison.Ordinal) || model.StartsWith("KJ_ROVER_SLEEP", StringComparison.Ordinal))) return true;
        return vp == null || Close(v, vp, 70);
    }

    // ------------------------------------------------------------------ lamps: (HlsInterior's hook on every light) 
    public static bool Lit(LightModule light, IViewport vp)
    {
        if (light.Parent?.Tree?.OwningVehicle is not Vehicle v || !Is(v)) return true;
        State s = Of(v); string id = light.TemplateId ?? "";
        if (BatteryFraction(v) < 0.01) return false;
        return id.Contains("_Cabin", StringComparison.Ordinal) && s.Cabin && Close(v, vp, 25);                // (all the others are RoverLamps')
    }

    // ------------------------------------------------------------------ every frame, on the main thread
    private static double _at = double.NaN;
    public static void FrameUpdate()
    {
        if (Universe.CurrentSystem == null) return;
        double wall = Environment.TickCount64 / 1000.0, dt = double.IsNaN(_at) ? 0 : Math.Clamp(wall - _at, 0, 0.1);
        _at = wall;
        RoverCargo.Update(); RoverHouse.Update();
        bool any = false;
        foreach (Vehicle v in All())
        {
            any = true;
            State s = Of(v);
            if (!s.Found) Find(v, s);
            try
            {
                if (Program.ControlledVehicle == v)
                {
                    if (Keys(v) != (0, 0, 0) && v.Situation.IsOnRails() && Grounded(v)) Wake(v, s);
                    if (!ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.R, false) && !StarAntRts.On) s.Drive.Crab = !s.Drive.Crab;
                }
                // KSA's own key for a vehicle's lights
                if (v.LightsOn != s.LightsWere) { s.LightsWere = v.LightsOn; if (s.LightKnown) s.Light.Beam = s.Light.Beam == RoverLamps.Off ? RoverLamps.Low : RoverLamps.Off; } s.LightKnown = true;
                RoverLife.Step(v, s);
                s.Air.Out = RoverLock.Outside(v);
                RoverLamps.Step(s.Light, s.Drive.V, s.Drive.Curve * 3, s.Drive.Crab, s.Clips.Any(c => c.Key is "sun" or "mast" or "door" or "steps" && c.Value.T is > 0 and < 1), dt);
                Move(s, dt);
                RoverCrew.Step(v, s);
                RoverWalk.Step(v, s, dt);
                Put(v, s);
            }
            catch (Exception ex) { if (!_complained) { _complained = true; Log.Error($"rover '{v.Id}'", ex); } }
        }
        if (!any) return;
        RoverLamps.Flares();
        RoverCrew.Kitten();
        RoverStow.Update(dt);
        RoverScreens.Update();
        if (Program.ControlledVehicle is Vehicle mine && Is(mine)) RoverWalk.Dot();
    }
}
