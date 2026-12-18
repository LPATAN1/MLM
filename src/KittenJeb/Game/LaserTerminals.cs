using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starlink V3 optical inter-satellite link terminals, aimed (user 12-13: "pueden girar para apuntar al receptor de
/// otro starlink"). Each satellite carries six (tools/starlink/generate.py: three on each narrow end): a fixed rotation
/// stage, a turning periscope head (subpart *_LaserHead*, turning about the telescope axis, +y of its frame) and its
/// steering mirror (*_LaserMirror*, tilting about x; at rest at 45 deg it sends the beam out along +z, the head's window;
/// a tilt t turns the beam by 2t, towards the axis for t &lt; 0).
///
/// Every frame, for every real Starlink (the ones near the camera are real vehicles, the rest are virtual points): its
/// laser partners from the mesh (VirtualComms: the 4 nearest satellites, and the vehicles that talk through it) get a
/// terminal each - the one that sees the partner closest to its axis, kept while it can - and the terminal slews to it
/// at a realistic rate; the others go back to rest. The pose is written into the parts' safe pose too, so the arrays'
/// deploy animation (which resets every other subpart to its safe pose) does not undo it.
/// </summary>
internal static class LaserTerminals
{
    private const string HeadTemplate = "KJ_STARLINK_V3_LaserHead", MirrorTemplate = "KJ_STARLINK_V3_LaserMirror";
    private const double HeadRate = 25 * Math.PI / 180, MirrorRate = 20 * Math.PI / 180;
    /// <summary>Housing tilt limit either way (rad): past it the housing would swing into the satellite.</summary>
    private const double MaxTilt = 80 * Math.PI / 180;
    /// <summary>The window's middle from the housing's middle, head frame (generate.py: window face z = 0.085, x 0.93).</summary>
    private static readonly double3 WindowFromPivot = new(0, 0, 0.085 * 0.93);
    /// <summary>Beam angle from the terminal axis it can reach (rad): a little past square (the bus is behind).</summary>
    private const double MaxTheta = 100 * Math.PI / 180;

    private sealed class Terminal
    {
        public Part Owner = null!, Head = null!, Mirror = null!;   // Owner: the satellite part they sit on
        public double3 HeadPos0, MirrorOffset0;      // rest: head origin and mirror pivot offset (head rest frame)
        public doubleQuat Rot0;                      // rest rotation of the head (terminal base frame)
        public double Az, El;                        // current turn and tilt
        public object? Partner;                      // key of the partner it is locked on
        public bool UseB;                            // on the half-turn solution (mirror past the axis)
        public double3 MirrorEcl;                    // where its beam leaves (for the drawing)
    }

    private sealed class Sat
    {
        public readonly List<Terminal> T = new();
        public double LastWall;
    }

    private static readonly ConditionalWeakTable<Vehicle, Sat> Sats = new();
    private static double _lastWall = double.NaN;
    private static readonly List<(object Key, double3 Ecl)> Partners = new();

    /// <summary>Every frame (Mod frame loop): aim the terminals of the real Starlinks near the camera.</summary>
    public static void Update()
    {
        using var __sw = new SlowWatch("laser.terminals");
        double wall = Environment.TickCount64 / 1000.0;
        // the drives run in simulated time (they kept the wall-clock rate under time warp and fell behind, 12-13)
        double dt = double.IsNaN(_lastWall) ? 0 : Math.Clamp(wall - _lastWall, 0, 0.25) * Math.Max(1.0, Universe.SimulationSpeed);
        _lastWall = wall;
        if (!Config.Current.Starship.StarlinkLasers) return;
        var now = Universe.GetElapsedTime();
        foreach (Vehicle v in VirtualComms.RealSatellites())
        {
            if (v.IsDisposed) continue;
            try { Aim(v, now, dt); }
            catch (Exception ex) { Log.Debug($"laser terminals '{v.Id}': {ex.Message}"); }
        }
    }

    /// <summary>The point the beam to this partner leaves from, when one of the satellite's terminals is locked on it.</summary>
    public static bool BeamStart(Vehicle v, object partner, out double3 ecl)
    {
        ecl = default;
        if (!Sats.TryGetValue(v, out var s)) return false;
        foreach (var t in s.T)
            if (t.Partner != null && t.Partner.Equals(partner)) { ecl = t.MirrorEcl; return true; }
        return false;
    }

    private static Sat? Find(Vehicle v)
    {
        if (Sats.TryGetValue(v, out var s)) return s.T.Count > 0 ? s : null;
        s = new Sat();
        foreach (Part p in v.Parts.Parts)
        {
            var heads = new Dictionary<string, Part>();
            var mirrors = new Dictionary<string, Part>();
            foreach (Part sp in p.SubParts)
            {
                string id = sp.Id ?? "";
                if (sp.Template?.Id == HeadTemplate || id.StartsWith(HeadTemplate, StringComparison.Ordinal)) heads[id.Replace("LaserHead", "")] = sp;
                else if (sp.Template?.Id == MirrorTemplate || id.StartsWith(MirrorTemplate, StringComparison.Ordinal)) mirrors[id.Replace("LaserMirror", "")] = sp;
            }
            foreach (var (k, h) in heads)
            {
                if (!mirrors.TryGetValue(k, out var m)) continue;
                var rot0 = h.Asmb2ParentAsmbSafe;
                s.T.Add(new Terminal
                {
                    Owner = p, Head = h, Mirror = m, HeadPos0 = h.PositionParentAsmbSafe, Rot0 = rot0,
                    MirrorOffset0 = (m.PositionParentAsmbSafe - h.PositionParentAsmbSafe).Transform(rot0.Inverse()),
                });
            }
        }
        Sats.AddOrUpdate(v, s);
        if (s.T.Count > 0) Log.Info($"laser terminals: '{v.Id}' has {s.T.Count} optical terminals");
        return s.T.Count > 0 ? s : null;
    }

    private static void Aim(Vehicle v, UniverseTime now, double dt)
    {
        var s = Find(v);
        if (s == null) return;
        VirtualComms.PartnersOf(v, now, Partners);
        double3 satEcl = v.GetPositionEcl();
        doubleQuat body2Cce = v.Body2Cce, cce2Body = body2Cce.Inverse();
        double3 com = v.CenterOfMassAsmb;

        // direction to each partner in each terminal's base frame; keep locks that still see their partner
        var free = new List<Terminal>(s.T);
        var wanted = new Dictionary<Terminal, double3>();
        var unassigned = new List<(object Key, double3 Dir)>();
        int far = 0;
        foreach (var (key, ecl) in Partners)
        {
            // its own virtual twin (a satellite turned real keeps its data) or anything right beside it: no direction
            if ((ecl - satEcl).LengthSquared() < 1000.0 * 1000.0) continue;
            far++;
            double3 dBody = double3.Normalize(ecl - satEcl).Transform(cce2Body);
            Terminal? locked = null;
            foreach (var t in free) if (t.Partner != null && t.Partner.Equals(key)) { locked = t; break; }
            if (locked != null && Theta(locked, dBody) <= MaxTheta) { free.Remove(locked); wanted[locked] = dBody; }
            else unassigned.Add((key, dBody));
        }
        foreach (var t in free) t.Partner = null;
        foreach (var (key, dBody) in unassigned)
        {
            Terminal? best = null; double bestTh = MaxTheta;
            foreach (var t in free)
            {
                if (wanted.ContainsKey(t)) continue;
                double th = Theta(t, dBody);
                if (th < bestTh) { bestTh = th; best = t; }
            }
            if (best == null) continue;
            best.Partner = key;
            wanted[best] = dBody;
        }

        double wallNow = Environment.TickCount64 / 1000.0;
        if (wallNow - s.LastWall > 10)
        {
            s.LastWall = wallNow;
            var th = new List<string>();
            foreach (var kv in wanted)
            {
                // the beam the terminal sends now (head turn, mirror tilt: (0, -sin 2el, cos 2el) in the head frame)
                var tt = kv.Key;
                double3 beamHead = new double3(0, -Math.Sin(tt.El), Math.Cos(tt.El)).Transform(doubleQuat.Identity);
                doubleQuat headRot = tt.Rot0 * doubleQuat.CreateFromAxisAngle(double3.UnitY, tt.Az);   // beamHead already has the tilt
                double3 beamBody = beamHead.Transform(headRot).Transform(tt.Owner.Asmb2VehicleAsmb);
                double err = Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(beamBody), kv.Value), -1, 1)) * 180 / Math.PI;
                th.Add($"{Theta(tt, kv.Value) * 180 / Math.PI:0} deg off axis, aimed within {err:0.0}");
            }
            Log.Info($"laser terminals '{v.Id}': {Partners.Count} partners ({far} not beside it), {wanted.Count} of {s.T.Count} terminals locked: [{string.Join("; ", th)}] deg");
        }
        foreach (var t in s.T)
        {
            // two-axis mount (user 12-13: "solo gira, no apunta bien" - with the periscope only the hidden mirror steered
            // and the window never faced the partner): the stage turns the head about the telescope axis (az) and the
            // whole housing tilts about its middle (el) so that its window - and the beam out of it - face the partner.
            // Window normal = Ry(az) Rx(el) +z = (sin az cos el, -sin el, cos az cos el).
            double az = t.Az, el = 0;
            if (wanted.TryGetValue(t, out var dBody))
            {
                double3 d = Local(t, dBody);
                el = Math.Clamp(-Math.Asin(Math.Clamp(d.Y, -1, 1)), -MaxTilt, MaxTilt);
                // near the axis the turn hardly matters and jumps with the slightest motion: keep it
                if (d.X * d.X + d.Z * d.Z > Math.Pow(Math.Sin(4 * Math.PI / 180), 2)) az = Math.Atan2(d.X, d.Z);
            }
            else az = 0;
            t.Az = Slew(t.Az, az, HeadRate * dt, wrap: true);
            t.El = Slew(t.El, el, MirrorRate * dt, wrap: false);
            Pose(t);
            // where the beam leaves: the window (the middle of the housing's window face), in the ecliptic frame
            double3 winAsmb = t.Mirror.PositionVehicleAsmb + WindowFromPivot.Transform(t.Head.Asmb2VehicleAsmb);
            t.MirrorEcl = satEcl + (winAsmb - com).Transform(body2Cce);
        }
    }

    /// <summary>A body-frame direction in the terminal's base frame (its rest pose: +y the axis, +z the window).</summary>
    private static double3 Local(Terminal t, double3 dBody)
    {
        // the heads sit on the satellite part (the root of a lone Starlink): body ~ that part's assembly frame
        doubleQuat part2Body = t.Owner.Asmb2VehicleAsmb;
        return dBody.Transform(part2Body.Inverse()).Transform(t.Rot0.Inverse());
    }

    private static double Theta(Terminal t, double3 dBody) => Math.Acos(Math.Clamp(Local(t, dBody).Y, -1, 1));

    private static double Slew(double cur, double target, double step, bool wrap)
    {
        double e = target - cur;
        if (wrap) { e = Math.IEEERemainder(e, 2 * Math.PI); }
        if (Math.Abs(e) <= step) return wrap ? cur + e : target;
        return cur + Math.Sign(e) * step;
    }

    private static void Pose(Terminal t)
    {
        doubleQuat turn = t.Rot0 * doubleQuat.CreateFromAxisAngle(double3.UnitY, t.Az);
        doubleQuat head = turn * doubleQuat.CreateFromAxisAngle(double3.UnitX, t.El);
        // tilt about the housing's middle (the mirror pivot, MirrorOffset0 in the head's rest frame)
        double3 piv = t.MirrorOffset0;
        double3 headPos = t.HeadPos0 + (piv - piv.Transform(doubleQuat.CreateFromAxisAngle(double3.UnitX, t.El))).Transform(turn);
        double3 mirrorPos = headPos + piv.Transform(head);
        t.Head.PositionParentAsmb = headPos; t.Head.PositionParentAsmbSafe = headPos;
        t.Head.Asmb2ParentAsmb = head; t.Head.Asmb2ParentAsmbSafe = head;
        t.Mirror.Asmb2ParentAsmb = head; t.Mirror.Asmb2ParentAsmbSafe = head;
        t.Mirror.PositionParentAsmb = mirrorPos; t.Mirror.PositionParentAsmbSafe = mirrorPos;
    }
}
