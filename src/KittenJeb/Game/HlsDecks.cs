using System;
using System.Collections.Generic;
using BepuPhysics;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS V3 interior's walkable decks (tools/hls/iva_decks.py; user 10-30: walk inside with the kittens). The interior
/// has no colliders (a moving collider set lifted the HLS on contact, 10-26): its floors, ceilings, hull lining, the
/// airlock's walls (passable only through its inner hatch), the gallery, the railings and the dome are held here, every physics step, the way
/// HlsElevator holds the cage; and a kitten on a deck counts as standing on ground for KSA's walking. The central hole
/// (r 0.75) leads down to the airlock deck: its ladder is a KSA grab rail (the interior part's Grab nodes), the dome's
/// ladder up to the docking hatch another (the nose's).
/// All in the nose's frame: X = h + NoseX0 (h above the vehicle base), the window side +Z.
/// </summary>
internal static class HlsDecks
{
    private const double NoseX0 = -37.9233, Liner = 0.10, KittenR = 0.28, KittenTall = 1.06, Slab = 0.08;
    // against furniture the legs and hips count, not the shoulders (a kitten squeezes past a chair)
    private const double FurniturePad = 0.18;
    // floor tops (h) and the inner radius of each (the central hole): the airlock deck (solid), the main level
    // (iva_decks.build_v3, user 10-30: the official render) - above it the dome is open up to the docking hatch
    private static readonly (double h, double rIn)[] Floors = { (34.98, 0.0), (37.80, 0.75) };
    private const double MainH = 37.80, HoleR = 0.75, DomeTop = 51.20;
    // the seats' gallery along the windows: its floor, inner edge (the numbered lockers' fronts are 1 cm inside), angles;
    // its steps at the 155 deg end (5 x 0.25 m)
    // 12-22: the gallery 45 cm wider toward the axis (was 2.55: 35 cm behind the seats, no way past - user)
    private const double GalH = 39.05, GalR = 2.10, GalA0 = 25, GalA1 = 155, StepA0 = 155, StepA1 = 176, StepR0 = 2.10, StepR1 = 3.40;
    // the airlock chamber and its inner hatch (generated from tools/hls: 10-31 it is 4.90 m wide, the hatch on its back wall's
    // +Y side, clear of the stowed cage)
    private const double AirY = HlsAirlockGeo.AirY, AirZ = HlsAirlockGeo.AirZ, AirTop = HlsAirlockGeo.AirTop;
    private const double HatchYc = HlsAirlockGeo.HatchYc, HatchY = HlsAirlockGeo.HatchHalf, HatchH0 = 35.10, HatchH1 = 37.10;
    // the stowed cage in the chamber (tools/hls/elevator.py: half width, its ends; its ramps' half width)
    private const double CageY = 1.10, CageZ0 = 2.30, CageZ1 = 3.80, CageTop = 35.07 + 1.91, CageRampY = 1.04;
    // the nose skin's radius over the vehicle base (build_hls.hull_r sampled)
    private static readonly (double h, double r)[] Hull =
    {
        (33.0, 4.40), (39.5, 4.40), (41.2, 4.362), (43.1, 4.214), (45.0, 3.925), (46.0, 3.707), (47.0, 3.438), (48.0, 3.114),
        (49.0, 2.741), (50.0, 2.30), (51.0, 1.653), (51.4, 1.377), (51.5, 1.31),
    };

    public static double HullR(double h)
    {
        if (h <= Hull[0].h) return Hull[0].r;
        for (int i = 1; i < Hull.Length; i++)
            if (h <= Hull[i].h)
            {
                double f = (h - Hull[i - 1].h) / (Hull[i].h - Hull[i - 1].h);
                return Hull[i - 1].r + f * (Hull[i].r - Hull[i - 1].r);
            }
        return Hull[^1].r;
    }

    private static double KH => Config.Current.Starship.HlsElevatorKittenHeight;   // body centre over the feet

    /// <summary>Inside the nose's decks (not the airlock chamber, not outside the hull)?</summary>
    public static bool Inside(double h, double y, double z)
    {
        double feet = h - KH;
        if (feet < Floors[0].h - 0.3 || feet > DomeTop) return false;
        double r = Math.Sqrt(y * y + z * z);
        if (r > HullR(h) - Liner + 0.05) return false;
        return !InAirlock(feet, y, z);
    }

    private static bool InAirlock(double feet, double y, double z) => feet < AirTop && Math.Abs(y) < AirY && z > AirZ;

    /// <summary>The floor under a kitten (h of its top) or NaN: the highest floor below its feet (+ a step) that exists
    /// at its radius.</summary>
    private static double FloorUnder(double feet, double r, double y, double z)
    {
        double best = double.NaN;
        foreach (var (h, rIn) in Floors)
        {
            if (r < rIn || h > feet + 0.35) continue;
            if (h == Floors[1].h && InAirlock(h + 0.01, y, z)) continue;        // deck 1's floor stops at the airlock casing
            best = h;
        }
        double a = Angle(y, z);
        // the gallery (1.25 m over the main level: reached by its steps, a kitten climbing its front is held back)
        if (r >= GalR && a >= GalA0 && a <= GalA1 && GalH <= feet + 0.35) best = Math.Max(double.IsNaN(best) ? GalH : best, GalH);
        // the steps: a tread every 0.25 m, rising toward the gallery's end
        if (r >= StepR0 && r <= StepR1 && a >= StepA0 && a <= StepA1)
        {
            int k = Math.Clamp((int)Math.Floor((StepA1 - a) / ((StepA1 - StepA0) / 5)), 0, 4);
            double t = MainH + 0.25 * (k + 1);
            if (t <= feet + 0.35) best = Math.Max(double.IsNaN(best) ? t : best, t);
        }
        // furniture a kitten has climbed onto (its top within a step of the feet)
        foreach (var o in HlsObstacles.All)
            if (o.H1 <= feet + 0.35 && o.H1 > feet - 0.6 && Penetration(o, y, z, 0.0, out _, out _) > 0)
                best = double.IsNaN(best) ? o.H1 : Math.Max(best, o.H1);
        return best;
    }

    /// <summary>How deep a kitten's footprint (radius pad) is inside an obstacle's footprint (m, <= 0 outside), and
    /// the (y, z) that takes it out by the shortest way.</summary>
    private static double Penetration(HlsObstacles.Obstacle o, double y, double z, double pad, out double ny, out double nz)
    {
        ny = y; nz = z;
        if (o.Round)
        {
            // (angle A, centre radius B, footprint radius C - read swapped until 10-30: every seat was a 3.2 m disc, an
            // invisible floor at its top 1.3 m over the gallery)
            double ca = o.A * Math.PI / 180, cy = o.B * Math.Cos(ca), cz = o.B * Math.Sin(ca);
            double dy = y - cy, dz = z - cz, d = Math.Sqrt(dy * dy + dz * dz), need = o.C + pad;
            if (d >= need) return need - d;
            if (d < 1e-6) { dy = -cy; dz = -cz; d = Math.Sqrt(dy * dy + dz * dz); }
            ny = cy + dy / d * need; nz = cz + dz / d * need;
            return need - d;
        }
        double r = Math.Sqrt(y * y + z * z);
        if (r < 1e-6) return -1;
        double span = o.B - o.A, da = ((Angle(y, z) - o.A) % 360 + 360) % 360;
        if (da > span + 180) da -= 360;                                // just before a0: negative
        double d0 = da * Math.PI / 180 * r, d1 = (span - da) * Math.PI / 180 * r;
        double pIn = r - (o.C - pad), pOut = (o.D + pad) - r, pA0 = d0 + pad, pA1 = d1 + pad;
        double pen = Math.Min(Math.Min(pIn, pOut), Math.Min(pA0, pA1));
        if (pen <= 0) return pen;
        if (pen == pIn) { ny = y * (o.C - pad) / r; nz = z * (o.C - pad) / r; }
        else if (pen == pOut) { ny = y * (o.D + pad) / r; nz = z * (o.D + pad) / r; }
        else
        {
            double na = (pen == pA0 ? o.A - pad / r * 180 / Math.PI : o.B + pad / r * 180 / Math.PI) * Math.PI / 180;
            ny = r * Math.Cos(na); nz = r * Math.Sin(na);
        }
        return pen;
    }

    private static double Angle(double y, double z) => (Math.Atan2(z, y) * 180 / Math.PI + 360) % 360;

    private static double CeilingOver(double feet, double r)
    {
        foreach (var (h, rIn) in Floors)
            if (h - Slab > feet + 0.5 && r >= rIn) return h - Slab;
        return DomeTop;
    }

    /// <summary>The kitten's new (h, y, z) held inside the decks, and which constraints acted.</summary>
    /// <summary>What held the kitten in the last Hold (for the telemetry).</summary>
    private static string Why = "";

    /// <summary>One pass of the horizontal constraints at these feet: moves (y, z) out of what it is inside; true if it
    /// moved. Also used to test a spot (Free).</summary>
    private static bool Horizontal(double feet, ref double y, ref double z, ref bool radial, ref bool wall)
    {
        bool moved = false;
        double r = Math.Sqrt(y * y + z * z);
        // the lining (the dome narrows upward: the head's height counts)
        double rMax = Math.Min(HullR(feet), HullR(feet + KittenTall)) - Liner - KittenR;
        if (r > rMax + 1e-4 && r > 1e-6) { y *= rMax / r; z *= rMax / r; radial = true; moved = true; Why += " lining"; }
        double rr = Math.Sqrt(y * y + z * z), ang = Angle(y, z);
        // on the main level: the gallery's front (its lockers) is a wall, the hole's railing holds a kitten back
        if (feet > MainH - 0.3 && feet < GalH - 0.3)
        {
            if (ang > GalA0 && ang < GalA1 && rr > GalR - 0.02 - KittenR && rr > 1e-6 && !(rr >= StepR0 && ang >= StepA0))
            {
                double t = GalR - 0.02 - KittenR;
                if (rr > t + 1e-4) { y *= t / rr; z *= t / rr; wall = true; moved = true; Why += " gallery front"; }
            }
            bool ladderSide = ang > 245 && ang < 295;
            if (!ladderSide && rr < HoleR + 0.05 + KittenR && rr > HoleR - 0.3 && rr > 1e-6)
            {
                double t = HoleR + 0.05 + KittenR;
                if (rr < t - 1e-4) { y *= t / rr; z *= t / rr; wall = true; moved = true; Why += " hole railing"; }
            }
        }
        // on the gallery: its railing (open at the steps)
        if (feet > GalH - 0.3 && feet < GalH + 0.6 && ang > GalA0 && ang < GalA1 - 3 && rr < GalR + 0.06 + KittenR && rr > GalR - 0.5 && rr > 1e-6)
        {
            double t = GalR + 0.06 + KittenR;
            if (rr < t - 1e-4) { y *= t / rr; z *= t / rr; wall = true; moved = true; Why += " gallery railing"; }
        }
        // the furniture (iva_decks.obstacles -> HlsObstacles.cs): a kitten level with it is pushed out of its footprint;
        // one whose top is within a step of the feet is a floor instead (FloorUnder)
        foreach (var o in HlsObstacles.All)
        {
            if (feet >= o.H1 - 0.35 || feet + KittenTall <= o.H0) continue;
            if (Penetration(o, y, z, FurniturePad, out double py, out double pz) > 1e-4) { y = py; z = pz; wall = true; moved = true; Why += " " + o.What; }
        }
        // the science cabinets on the lower deck (12-14, Game/Sci/SciStow): boxes from the floor to 1.12 m
        if (feet < Floors[0].h + 1.12 && feet + KittenTall > Floors[0].h)
            foreach (var bx in Sci.SciStow.Boxes())
            {
                double y0 = bx.y0 - KittenR, y1 = bx.y1 + KittenR, z0 = bx.z0 - KittenR, z1 = bx.z1 + KittenR;
                if (y <= y0 || y >= y1 || z <= z0 || z >= z1) continue;
                double dy0 = y - y0, dy1 = y1 - y, dz0 = z - z0, dz1 = z1 - z;
                double m = Math.Min(Math.Min(dy0, dy1), Math.Min(dz0, dz1));
                if (m == dy0) y = y0; else if (m == dy1) y = y1; else if (m == dz0) z = z0; else z = z1;
                wall = true; moved = true; Why += " science cabinet";
            }
        // the science kit standing on the lower deck's floor (12-14, Game/Sci): walked round
        if (Sci.SciWorld.DeckDiscs.Count > 0)
            foreach (var d in Sci.SciWorld.DeckDiscs)
            {
                if (feet > d.h0 + 0.8 || d.h0 > feet + 0.6) continue;               // on another deck, or up on a cabinet
                double dy = y - d.y, dz = z - d.z, dd = Math.Sqrt(dy * dy + dz * dz), need = d.r + KittenR;
                if (dd >= need) continue;
                if (dd < 1e-4) { dy = 1; dz = 0; dd = 1; }
                y = d.y + dy / dd * need; z = d.z + dz / dd * need;
                wall = true; moved = true; Why += " science kit";
            }
        // the airlock: its back wall passable only through the inner hatch, its side walls, its casing in deck 1
        if (feet < AirTop)
        {
            bool throughHatch = ThroughHatch(feet, y);
            bool inside = Math.Abs(y) < AirY && z > AirZ;
            if (!throughHatch && Math.Abs(y) < AirY + KittenR && Math.Abs(z - AirZ) < KittenR)
            {
                z = inside ? AirZ + KittenR : AirZ - KittenR;
                wall = true; moved = true; Why += " airlock wall";
            }
            if (z > AirZ && Math.Abs(Math.Abs(y) - AirY) < KittenR)
            {
                double s = Math.Sign(y == 0 ? 1 : y);
                y = s * (Math.Abs(y) < AirY ? AirY - KittenR : AirY + KittenR);
                wall = true; moved = true; Why += " airlock side";
            }
            // the inner hatch's leaf, out of its frame (swinging or open along the casing): a thick plate
            if (_hatch > 0.001 && feet + KittenTall > HlsAirlockGeo.DoorH0 && feet < HlsAirlockGeo.DoorH1)
            {
                var (ay, az, by, bz) = Leaf(_hatch);
                double ex = by - ay, ez = bz - az, L2 = ex * ex + ez * ez;
                double t = Math.Clamp(((y - ay) * ex + (z - az) * ez) / L2, 0, 1);
                double cy = ay + t * ex, cz = az + t * ez, dy = y - cy, dz = z - cz, d = Math.Sqrt(dy * dy + dz * dz);
                double need = LeafHalf + FurniturePad;
                if (d < need)
                {
                    double ny, nz;
                    if (d > 1e-6) { ny = dy / d; nz = dz / d; }
                    else { double l = Math.Sqrt(L2); ny = ez / l; nz = -ex / l; if (nz > 0) { ny = -ny; nz = -nz; } }   // to the cabin
                    y = cy + ny * need; z = cz + nz * need;
                    wall = true; moved = true; Why += " hatch leaf";
                }
            }
        }
        return moved;
    }

    /// <summary>In the inner hatch's open doorway (its leaf open, the kitten within its jambs and under its head)?</summary>
    private static bool ThroughHatch(double feet, double y) =>
        _hatch >= 0.98 && Math.Abs(y - HatchYc) < HatchY - 0.12 && feet > HatchH0 - 0.15 && feet + KittenTall < HatchH1 + 0.25;

    /// <summary>The stowed cage's state of the HLS being solved (last frame): stowed in the chamber, its hull ramp down.</summary>
    [ThreadStatic] private static bool _cageIn, _cageRampOpen;

    /// <summary>A kitten in the chamber beside the stowed cage stays out of it, one in it stays in (its sides and its
    /// ramps up are walls; its hull ramp down is the way in) - the chamber is wider than the cage since 10-31. Returns
    /// whether it moved (y, z changed).</summary>
    private static bool CageOutside(double feet, ref double y, ref double z)
    {
        if (!_cageIn || feet > CageTop || feet + KittenTall < 35.0) return false;
        bool moved = false;
        // its side walls, along its length (a kitten on either side is kept on that side)
        if (z > CageZ0 - 0.05 && z < CageZ1 + 0.05 && Math.Abs(Math.Abs(y) - CageY) < KittenR)
        {
            double s = Math.Sign(y == 0 ? 1 : y);
            y = s * (Math.Abs(y) < CageY ? CageY - KittenR : CageY + KittenR);
            moved = true;
        }
        // its hull end: a wall unless the ramp is down (then the ramp's width is the way in)
        bool rampWay = _cageRampOpen && Math.Abs(y) < CageRampY - 0.12;
        if (!rampWay && Math.Abs(y) < CageY && Math.Abs(z - CageZ0) < KittenR)
        {
            z = z < CageZ0 ? CageZ0 - KittenR : CageZ0 + KittenR;
            moved = true;
        }
        return moved;
    }

    /// <summary>The inner hatch's opening (0 shut .. 1 open) of the HLS being solved (HlsAirlock, last frame).</summary>
    [ThreadStatic] private static double _hatch;
    private const double LeafHalf = 0.10;          // the leaf's half thickness with its wheel and hinge arms

    private static double Smooth(double u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }

    /// <summary>The hatch leaf's plane (hinge edge y, z; far edge y, z) at this opening - tools/hls/airlock.py pose.</summary>
    private static (double ay, double az, double by, double bz) Leaf(double opening)
    {
        double t = opening * HlsAirlockGeo.TOpen;
        double o = HlsAirlockGeo.Out * Smooth(t / HlsAirlockGeo.TUnplug);
        double phi = HlsAirlockGeo.Swing * Math.PI / 180 * Smooth((t - HlsAirlockGeo.TUnplug) / (HlsAirlockGeo.TOpen - HlsAirlockGeo.TUnplug));
        double py = HatchYc + HlsAirlockGeo.HingeY, pz = HlsAirlockGeo.SeatZ - HlsAirlockGeo.HingeDz - o;
        double c = Math.Cos(phi), s = Math.Sin(phi);
        (double, double) Move(double y, double z)
        {
            double ry = y - py, rz = z - o - pz;
            return (py + c * ry - s * rz, pz + s * ry + c * rz);
        }
        var (ay, az) = Move(HatchYc + HlsAirlockGeo.HingeY, HlsAirlockGeo.SeatZ);
        var (by, bz) = Move(HatchYc + HlsAirlockGeo.HingeY - HlsAirlockGeo.DoorW - 0.02, HlsAirlockGeo.SeatZ);
        return (ay, az, by, bz);
    }

    private static volatile HashSet<Vehicle> _indoors = new();

    /// <summary>Once a frame (Mod.Frame): the kittens inside an HLS's decks or airlock. KSA runs Bepu steps only when
    /// its own collider test expects a contact - in flight (the HLS coasting down, user 10-30 "me salgo de la nave como
    /// si no existieran las paredes") the steps were analytic and Constrain never ran; LegSuspension keeps them on
    /// while one of these is in the sim.</summary>
    public static void FrameUpdate()
    {
        var s = new HashSet<Vehicle>();
        var shielded = new Dictionary<Vehicle, RadiationTransmission>();
        Vehicle? burning = null;
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o is not KittenEva ke || HlsElevator.NearbyHls(ke, 60) is not Vehicle host) continue;
            if (NoseLocal(host, ke) is var (h, y, z) && (Inside(h, y, z) || InChamber(h, y, z)))
            {
                s.Add(ke);
                if (HlsElevator.NosePart(host) is Part nose) shielded[ke] = RadiationShield.GetTransmission(nose);
                if (HlsElevator.AnyEngineOn(host)) burning = host;
            }
        }
        _indoors = s;
        HlsRadiation.SetIndoors(shielded);
        // a kitten loose inside an HLS whose engines burn: no time warp - under warp the ship's push comes in big steps
        // and the kitten (its own vehicle) met the hull at speed: the HLS blew up (10-31 09:19, the lunar braking burn
        // at x10 with a kitten flying about on its jetpack inside)
        if (burning != null)
        {
            try
            {
                double sp = KSA.Universe.SimulationSpeed;
                if (sp > 1.0001)
                {
                    if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
                    KSA.Universe.SetNearestSimulationSpeed(1.0);
                    double now = KsaBridge.Now;
                    if (now - _warpLogAt > 5) { _warpLogAt = now; Log.Info($"'{burning.Id}': time warp x{sp:0} -> x1 (a kitten loose inside while the engines burn)"); }
                }
            }
            catch (Exception ex) { Log.Debug($"HLS decks warp: {ex.Message}"); }
        }
        try { UpdateFelt(); } catch (Exception ex) { Log.Debug($"HLS decks felt: {ex.Message}"); }
    }

    private static double _warpLogAt = double.NegativeInfinity;

    public static bool Indoors(Vehicle? v) => v != null && _indoors.Contains(v);

    // the felt acceleration of each HLS (its velocity's change less gravity): ~0 coasting or in orbit, where a kitten
    // inside floats and flies with its suit's RCS (user 10-31: "en gravedad 0 no puedo usar los RCS de los kitten") -
    // the decks then are no ground for KSA's walking
    private static volatile Dictionary<Vehicle, double> _felt = new();
    private static readonly Dictionary<Vehicle, (double t, double3 v, double a)> FeltMem = new();

    private static void UpdateFelt()
    {
        double now = KsaBridge.Now;
        var outD = new Dictionary<Vehicle, double>();
        var wl = new HashSet<Vehicle>();
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o is KittenEva || !HlsElevator.Has(o)) continue;
            double3 r = o.Orbit.StateVectors.PositionCci, v = o.Orbit.StateVectors.VelocityCci;
            double rl = r.Length();
            double3 g = r * (-o.Orbit.Parent.Mu / (rl * rl * rl));
            double a = FeltMem.TryGetValue(o, out var m) ? m.a : 9.8;
            if (m.t > 0 && now - m.t > 1e-4 && now - m.t < 1.0)
            {
                double inst = ((v - m.v) * (1 / (now - m.t)) - g).Length();
                // a jump in speed is a teleport, not a push (12-16: 1671 m/s in one frame took 7 s to fade; a kitten that got up meanwhile was given a
                // floor in orbit and KSA destroyed it as hitting the ground)
                if (inst > 300) a = 0;
                else
                a += (inst - a) * Math.Min(1, (now - m.t) / 0.5);        // half a second's smoothing
            }
            FeltMem[o] = (now, v, a);
            outD[o] = o.Situation.HasTerrainContact() ? Math.Max(a, 1) : a;
            // with a margin both ways (12-22): the attitude thrusters' pushes in orbit flipped it about 0.3 m/s^2 several times a second, and the
            // kittens with it between floating and standing (KSA's upright servo then turned them toward the planet: "dan tumbos")
            double felt = outD[o];
            if (felt < 0.3) wl.Add(o);
            else if (felt < 0.9 && _weightless.Contains(o)) wl.Add(o);
        }
        _felt = outD;
        _weightless = wl;
    }

    private static volatile HashSet<Vehicle> _weightless = new();

    /// <summary>Is this HLS weightless inside (felt acceleration under 0.3 m/s^2, back to weight above 0.9)? Unknown: no.</summary>
    public static bool Weightless(Vehicle? host) => host != null && _weightless.Contains(host);

    /// <summary>A kitten's position in this HLS's nose frame (h over the vehicle base, y, z), now (frame time).</summary>
    public static (double h, double y, double z)? NoseLocal(Vehicle host, Vehicle k)
    {
        if (HlsElevator.NosePart(host) is not Part np || k.Orbit.Parent != host.Orbit.Parent) return null;
        double3 pAsmb = (k.Orbit.StateVectors.PositionCci - host.Orbit.StateVectors.PositionCci).Transform(host.GetAsmb2Cci().Inverse())
                        + host.CenterOfMassAsmb;
        double3 l = (pAsmb - np.PositionVehicleAsmb).Transform(np.Asmb2VehicleAsmb.Inverse());
        return (l.X - NoseX0, l.Y, l.Z);
    }

    /// <summary>The airlock chamber (behind the inner hatch, up to its roof), by a body centre's h and (y, z).</summary>
    private static bool InChamber(double h, double y, double z) =>
        h - KH > Floors[0].h - 0.3 && h - KH < AirTop && Math.Abs(y) < AirY && z > AirZ - 0.05 && y * y + z * z < HullR(h) * HullR(h);

    public static bool InChamberOf(Vehicle host, Vehicle k) => NoseLocal(host, k) is var (h, y, z) && InChamber(h, y, z);

    // ------------------------------------------------------------------ for putting things down (Game/Sci/SciPlace)
    private static bool HasTop(HlsObstacles.Obstacle o) => o.What is "table" or "bench" or "console";

    /// <summary>The heights things can stand at: the floors, the gallery, the furniture's tops.</summary>
    public static readonly double[] TopHeights = BuildTops();

    private static double[] BuildTops()
    {
        var l = new List<double> { GalH };
        foreach (var f in Floors) l.Add(f.h);
        foreach (var o in HlsObstacles.All) if (HasTop(o) && !l.Contains(o.H1)) l.Add(o.H1);
        return l.ToArray();
    }

    /// <summary>The floor in front of a kitten whose body is at h, there (y, z): its height, or NaN (the ladder's hole, the hull).</summary>
    public static double FloorAt(double h, double y, double z)
    {
        double r = Math.Sqrt(y * y + z * z);
        return r > HullR(h) - Liner - 0.1 ? double.NaN : FloorUnder(h - KH, r, y, z);
    }

    /// <summary>Is there a floor (or a piece of furniture's top) at this height here?</summary>
    public static bool IsTop(double h, double y, double z)
    {
        double r = Math.Sqrt(y * y + z * z), a = Angle(y, z);
        if (r > HullR(h)) return false;
        foreach (var o in HlsObstacles.All)
            if (Math.Abs(o.H1 - h) < 1e-6 && HasTop(o) && Penetration(o, y, z, 0.0, out _, out _) > 0) return true;
        if (h == GalH) return r >= GalR && a >= GalA0 && a <= GalA1;
        if (h == MainH) return r >= HoleR && !(r >= GalR && a >= GalA0 && a <= GalA1);
        return h == Floors[0].h;
    }

    /// <summary>Why a thing's point (its bottom h0, its top h1) cannot be here: inside a wall, the furniture, a way through; null: it can.</summary>
    public static string? Solid(double h0, double h1, double y, double z)
    {
        double r = Math.Sqrt(y * y + z * z), a = Angle(y, z);
        if (r > Math.Min(HullR(h0), HullR(h1)) - Liner) return "hits the wall";
        foreach (var o in HlsObstacles.All)
            if (h0 < o.H1 - 0.01 && h1 > o.H0 + 0.01 && Penetration(o, y, z, 0.0, out _, out _) > 0.005) return "hits the furniture";
        if (h0 < AirTop)
        {
            if (h1 > AirTop) return "hits the ceiling";
            if (Math.Abs(z - AirZ) < 0.09 && Math.Abs(y) < AirY) return "hits the wall";
            if (h0 < Floors[0].h + 0.1 && Math.Sqrt(y * y + (z + 1.0) * (z + 1.0)) < 0.55) return "it would block the ladder";
            return null;
        }
        if (h0 < GalH - 0.01)
        {
            if (a > GalA0 && a < GalA1 && r > GalR - 0.02) return "hits the furniture";
            if (a >= StepA0 && a <= StepA1 && r >= StepR0 - 0.02 && r <= StepR1) return "it would block the steps";
            if (h0 < MainH + 0.1 && (r < HoleR + 0.10 || r < HoleR + 0.60 && a > 245 && a < 295)) return "it would block the ladder";
        }
        else if (h0 < GalH + 0.01 && r < GalR + 0.06) return "it would fall off the gallery";
        return null;
    }

    /// <summary>Is a kitten standing at these feet / (y, z) clear of every wall, railing and piece of furniture?</summary>
    public static bool Free(double feet, double y, double z)
    {
        bool r = false, w = false;
        double y0 = y, z0 = z;
        return !Horizontal(feet, ref y0, ref z0, ref r, ref w);
    }

    private static (double h, double y, double z, bool floor, bool radial, bool wall) Hold(double h, double y, double z, bool onLadder,
        (double, double)? prev = null)
    {
        double feet = h - KH;
        double r = Math.Sqrt(y * y + z * z);
        bool floor = false, radial = false, wall = false;
        // floor / ceiling
        if (!onLadder)
        {
            double f = FloorUnder(feet, r, y, z);
            if (!double.IsNaN(f) && feet < f && feet > f - 0.6) { h = f + KH; feet = f; floor = true; }
            double c = CeilingOver(feet, r);
            if (!double.IsNaN(c) && feet + KittenTall > c && feet < c) { h = c - KittenTall + KH; feet = h - KH; }
        }
        // the walls, railings and furniture, solved together: a kitten held between two of them was pushed back and forth
        // every step (10-30: "colisiones rotisimas"); still inside one after a few passes -> it stays where it was free
        Why = "";
        bool any = false;
        for (int pass = 0; pass < 4; pass++)
        {
            if (!Horizontal(feet, ref y, ref z, ref radial, ref wall)) break;
            any = true;
            if (pass == 3 && prev is (double py, double pz) && Horizontal(feet, ref py, ref pz, ref radial, ref wall) == false)
            {
                y = py; z = pz; Why += " stuck->last free";
            }
        }
        if (!any) Why = "";
        return (h, y, z, floor, radial, wall);
    }

    private static System.Numerics.Vector3 F(double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static double3 D(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    private static readonly Dictionary<int, (double y, double z)> LastFree = new();
    /// <summary>Each kitten's last place inside an HLS (body h, y, z; in the airlock chamber or the decks), for the hull guard.</summary>
    private static readonly Dictionary<int, (Vehicle host, double h, double y, double z, bool chamber)> LastIn = new();

    /// <summary>
    /// A kitten floating inside a weightless HLS (12-22, user: "en órbita empiezan a dar tumbos sin sentido"): its head is brought round to
    /// the decks' up (the nose's X) at up to ~90 deg/s, it turns with the ship and keeps only its own turn about that axis (its suit can
    /// still face it about), and the cabin air takes its speed through the ship down slowly (1/e in 8 s) so it does not drift for ever;
    /// the suit's RCS still flies it. Under time warp it rides with the ship (no speed of its own: big steps would carry it through a wall).
    /// </summary>
    private static void Float(BodyReference kb, BodyReference hb, doubleQuat nr, System.Numerics.Quaternion hq, double dt, System.Numerics.Vector3 offset)
    {
        if (!(dt > 0)) return;
        var shipUp = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(F(new double3(1, 0, 0).Transform(nr)), hq));
        var kq = kb.Pose.Orientation;
        var kUp = -System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, kq);   // the kitten's body: -Z its up (HlsElevator.ToPlace)
        float dot = Math.Clamp(System.Numerics.Vector3.Dot(kUp, shipUp), -1f, 1f);
        float ang = MathF.Acos(dot);
        if (ang > 0.002f)
        {
            var axis = System.Numerics.Vector3.Cross(kUp, shipUp);
            if (axis.LengthSquared() < 1e-10f) axis = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, kq);
            float step = Math.Min(ang, (float)(1.6 * dt));
            kb.Pose.Orientation = System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.Normalize(axis), step) * kq);
        }
        var w = kb.Velocity.Angular - hb.Velocity.Angular;
        float yaw = System.Numerics.Vector3.Dot(w, shipUp);
        kb.Velocity.Angular = hb.Velocity.Angular + shipUp * yaw;
        bool warp = false;
        try { warp = KSA.Universe.SimulationSpeed > 1.0001; } catch { }
        var hV = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, offset);   // the cabin's own speed where the kitten is
        var rel = kb.Velocity.Linear - hV;
        kb.Velocity.Linear = hV + (warp ? System.Numerics.Vector3.Zero : rel * (float)Math.Exp(-dt / 8.0));
        kb.Awake = true;
    }
    private static readonly Dictionary<int, double> OnLadderAt = new();
    private const double LadderOut = 270 * Math.PI / 180;     // the hole railing's open side
    private static double lastLog;

    /// <summary>Every physics step (HlsElevator.SimulatePrefix): each kitten inside an HLS's decks held in them.</summary>
    public static void Constrain(ConstraintSim sim0, List<(BodyHandle h, VehicleUpdateState s, Vehicle v)> hosts, Func<Vehicle, Part?> nose)
    {
        var sim = sim0.Simulation;
        foreach (var kv in sim0.HandleToState)
        {
            if (kv.Value.ReadOnlyVehicle is not KittenEva k) continue;
            BodyReference kb = sim.Bodies[kv.Key];
            if (!kb.Exists) continue;
            double3 kAbs = kv.Value.Origin.PositionBub + D(kb.Pose.Position);
            foreach (var (hh, hs, hv) in hosts)
            {
                if (nose(hv) is not Part np) continue;
                BodyReference hb = sim.Bodies[hh];
                if (!hb.Exists) continue;
                System.Numerics.Quaternion hq = hb.Pose.Orientation, hqi = System.Numerics.Quaternion.Conjugate(hq);
                double3 rel = D(System.Numerics.Vector3.Transform(F(kAbs - hs.Origin.PositionBub - D(hb.Pose.Position)), hqi));
                double3 pAsmb = rel + hv.CenterOfMassAsmb;
                doubleQuat nr = np.Asmb2VehicleAsmb, nri = nr.Inverse();
                double3 l = (pAsmb - np.PositionVehicleAsmb).Transform(nri);
                double h = l.X - NoseX0;
                _hatch = HlsAirlock.HatchOpeningCached(hv);
                (_cageIn, _cageRampOpen) = HlsElevator.StowedCageCached(hv);
                if (InChamber(h, l.Y, l.Z) && !Inside(h, l.Y, l.Z))
                {
                    // in the airlock: its floor and side walls always (user 10-30 "me caí por el suelo de la escotilla": with the hatch
                    // open nothing held the chamber's floor); the inner hatch not open is a wall
                    // the nose's own collider (the HLS project's) is solid all round its old 2.6 m airlock corridor:
                    // the airlock is the deck's half now, those boxes stood in it as invisible walls (10-31) - its
                    // walls, floor, hull and furniture are held here, as in the decks
                    SuppressHullContacts(kv.Value, hs);
                    LastIn[kv.Key.Value] = (hv, h, l.Y, l.Z, true);
                    if (Weightless(hv) && k.LocomotionState.Mode != LocomotionMode.Ladder) Float(kb, hb, nr, hq, sim0.SimStep.DeltaTime, F(kAbs - hs.Origin.PositionBub - D(hb.Pose.Position)));
                    bool hold = false, onFloor = false, onSide = false, onHatch = false;
                    double ch = l.X, cy = l.Y, cz = l.Z;
                    if (h - KH < Floors[0].h) { ch = Floors[0].h + KH + NoseX0; hold = onFloor = true; }
                    if (Math.Abs(cy) > AirY - KittenR) { cy = Math.Sign(cy) * (AirY - KittenR); hold = onSide = true; }
                    // the hull (10-31: the airlock is the deck's whole door-side half, the hull its wall)
                    {
                        // but for the outer door's opening while the door is out (10-31: with the elevator deployed
                        // this held the kittens back from the hull ramp - "una pared invisible")
                        bool doorway = !_cageIn && Math.Abs(cy) < 1.20 && h - KH < 37.60;
                        double rr = Math.Sqrt(cy * cy + cz * cz), rmax = HullR(h) - Liner - KittenR;
                        if (!doorway && rr > rmax && rr > 1e-6) { cy *= rmax / rr; cz *= rmax / rr; hold = onSide = true; }
                    }
                    // the back wall: solid but for the open hatch's doorway (10-31: with the hatch open a kitten went
                    // through the wall anywhere along it)
                    if (cz < AirZ + KittenR && !ThroughHatch(h - KH, cy)) { cz = AirZ + KittenR; hold = onHatch = true; }
                    // the suit stations in the chamber, and the stowed cage
                    double fc = h - KH;
                    foreach (var o in HlsObstacles.All)
                    {
                        if (fc >= o.H1 - 0.35 || fc + KittenTall <= o.H0) continue;
                        if (Penetration(o, cy, cz, FurniturePad, out double py, out double pz) > 1e-4) { cy = py; cz = pz; hold = onSide = true; }
                    }
                    if (CageOutside(fc, ref cy, ref cz)) hold = onSide = true;
                    double nowC = Environment.TickCount64 / 1000.0;
                    if (nowC - lastLog > 1.0)
                    {
                        // in the chamber (10-31: a kitten back from the cage could not get past the hatch - no telemetry here)
                        lastLog = nowC;
                        Log.Info($"HLS decks: '{k.Id}' in the AIRLOCK feet h {h - KH:0.00} (y {l.Y:0.00} z {l.Z:0.00}) {k.LocomotionState.Mode}, "
                                 + $"hatch {_hatch:0.00}, elevator {HlsElevator.Status(hv)}, held by:{(onFloor ? " floor" : "")}{(onSide ? " side" : "")}{(onHatch ? " hatch" : "")}{(hold ? "" : " -")}");
                    }
                    if (hold)
                    {
                        double3 cl = new(ch, cy, cz);
                        double3 cAsmb = np.PositionVehicleAsmb + cl.Transform(nr);
                        var cRel = System.Numerics.Vector3.Transform(F(cAsmb - hv.CenterOfMassAsmb), hq);
                        kb.Pose.Position = F(hs.Origin.PositionBub + D(hb.Pose.Position) + D(cRel) - kv.Value.Origin.PositionBub);
                        var hV = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, cRel);
                        double3 cv = D(System.Numerics.Vector3.Transform(kb.Velocity.Linear - hV, hqi)).Transform(nri);
                        if (onHatch && cv.Z < 0) cv.Z = 0;
                        if (onSide && !onHatch) { double dy = cy - l.Y, dz = cz - l.Z, dl = Math.Sqrt(dy * dy + dz * dz);
                            if (dl > 1e-6 && (cv.Y * dy + cv.Z * dz) < 0) { double kk = (cv.Y * dy + cv.Z * dz) / (dl * dl); cv.Y -= kk * dy; cv.Z -= kk * dz; } }
                        if (onFloor && cv.X < 0) cv.X = 0;
                        if (onSide && Math.Abs(cy) >= AirY - KittenR - 1e-6 && cv.Y * cy > 0) cv.Y = 0;
                        kb.Velocity.Linear = hV + System.Numerics.Vector3.Transform(F(cv.Transform(nr)), hq);
                        kb.Awake = true;
                    }
                    break;
                }
                if (!Inside(h, l.Y, l.Z))
                {
                    // out through the hull in one step (12-22 "se salen de la HLS"): a kitten inside the decks last step and now just outside
                    // the skin, not by the airlock, is put back where it was, at the ship's speed. The way out is the airlock chamber only.
                    double er = Math.Sqrt(l.Y * l.Y + l.Z * l.Z), ef = h - KH, ehr = HullR(Math.Clamp(h, 33, 51.5));
                    bool side = er > ehr - Liner && er < ehr + 3 && ef > Floors[0].h - 0.3 && ef < DomeTop - 0.3;   // out through the skin
                    bool under = ef < Floors[0].h - 0.3 && ef > Floors[0].h - 3 && er < ehr;                        // down through the lowest deck
                    if ((side || under) && LastIn.TryGetValue(kv.Key.Value, out var li) && li.host == hv && !li.chamber)
                    {
                        double3 bl = new(li.h + NoseX0, li.y, li.z);
                        var bRel = System.Numerics.Vector3.Transform(F(np.PositionVehicleAsmb + bl.Transform(nr) - hv.CenterOfMassAsmb), hq);
                        kb.Pose.Position = F(hs.Origin.PositionBub + D(hb.Pose.Position) + D(bRel) - kv.Value.Origin.PositionBub);
                        kb.Velocity.Linear = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, bRel);
                        kb.Velocity.Angular = hb.Velocity.Angular;
                        kb.Awake = true;
                        Log.Info($"HLS decks: '{k.Id}' went through the hull (h {h:0.00} r {Math.Sqrt(l.Y * l.Y + l.Z * l.Z):0.00}) - put back inside at h {li.h:0.00}");
                        break;
                    }
                    continue;
                }
                SuppressHullContacts(kv.Value, hs);
                bool ladder = k.LocomotionState.Mode == LocomotionMode.Ladder;
                // off the central ladder at its top: KSA lets go at the rail's end with the kitten still over the hole, so
                // it fell back to the airlock deck (user 10-30 "me vuelvo a caer hacia abajo del todo") - it steps out onto
                // the main level on the railing's open side (270 deg)
                double now = Environment.TickCount64 / 1000.0;
                bool stepped = false;
                if (ladder) OnLadderAt[kv.Key.Value] = now;
                else if (OnLadderAt.TryGetValue(kv.Key.Value, out double la) && now - la < 1.5 && h - KH > MainH - 0.7
                         && h - KH < MainH + 1.0 && l.Y * l.Y + l.Z * l.Z < HoleR * HoleR)
                {
                    OnLadderAt.Remove(kv.Key.Value);
                    double step = HoleR + 0.05 + KittenR + 0.05;
                    l = new double3(MainH + KH + NoseX0 + 0.02, step * Math.Cos(LadderOut), step * Math.Sin(LadderOut));
                    h = l.X - NoseX0;
                    stepped = true;
                    kb.Velocity.Linear = hb.Velocity.Linear;
                    Log.Info($"HLS decks: '{k.Id}' off the ladder's top - steps out onto the main level");
                }
                (double, double)? prev = LastFree.TryGetValue(kv.Key.Value, out var lf) ? lf : null;
                var (nh, ny, nz, floor, radial, wall) = Hold(h, l.Y, l.Z, ladder, prev);
                if (Free(nh - KH, ny, nz)) LastFree[kv.Key.Value] = (ny, nz);
                LastIn[kv.Key.Value] = (hv, nh, ny, nz, false);
                // weightless (orbit, coasting): it floats, upright to the decks, turning with the ship - no tumbling (12-22)
                if (Weightless(hv) && k.LocomotionState.Mode != LocomotionMode.Ladder) Float(kb, hb, nr, hq, sim0.SimStep.DeltaTime, F(kAbs - hs.Origin.PositionBub - D(hb.Pose.Position)));
                if (now - lastLog > 1.0)
                {
                    lastLog = now;
                    double lr = Math.Sqrt(l.Y * l.Y + l.Z * l.Z);
                    Log.Info($"HLS decks: '{k.Id}' feet h {h - KH:0.00} ang {Angle(l.Y, l.Z):0.0} r {lr:0.00} (y {l.Y:0.00} z {l.Z:0.00}) "
                             + $"{k.LocomotionState.Mode} held by:{(Why == "" ? " -" : Why)}{(floor ? " floor" : "")}");
                }
                if (nh == h && ny == l.Y && nz == l.Z && !stepped) break;
                double3 nl = new(nh + NoseX0, ny, nz);
                double3 nAsmb = np.PositionVehicleAsmb + nl.Transform(nr);
                var nRel = System.Numerics.Vector3.Transform(F(nAsmb - hv.CenterOfMassAsmb), hq);
                kb.Pose.Position = F(hs.Origin.PositionBub + D(hb.Pose.Position) + D(nRel) - kv.Value.Origin.PositionBub);
                // no speed on into what held it (relative to the HLS)
                var hostV = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, nRel);
                double3 vl = D(System.Numerics.Vector3.Transform(kb.Velocity.Linear - hostV, hqi)).Transform(nri);
                if (floor && vl.X < 0) vl.X = 0;
                if (radial)
                {
                    double rr = Math.Sqrt(ny * ny + nz * nz);
                    if (rr > 1e-6)
                    {
                        double out_ = (vl.Y * ny + vl.Z * nz) / rr;
                        if (out_ > 0) { vl.Y -= out_ * ny / rr; vl.Z -= out_ * nz / rr; }
                    }
                }
                if (wall) { vl.Y *= 0.2; vl.Z *= 0.2; }
                kb.Velocity.Linear = hostV + System.Numerics.Vector3.Transform(F(vl.Transform(nr)), hq);
                kb.Awake = true;
                break;
            }
        }
    }

    /// <summary>No contacts between a kitten inside the decks and its HLS's own colliders (the nose's are solid: a
    /// kitten that got up from its seat was pushed out through the hull in 3 s, user 10-30). KSA's own way, as for a
    /// kitten on a ladder (ConstraintSim.RefreshLadderContactSuppression): a collision-avoidance pair with every contact
    /// suppressed, kept alive each step.</summary>
    internal static void SuppressHullContacts(VehicleUpdateState kitten, VehicleUpdateState host)
    {
        foreach (CollisionAvoidancePair p in kitten.CollisionAvoidancePairs)
            if (p.Other(kitten) == host && !p.Exonerated)
            {
                p.SuppressAllContacts = true;
                p.OverlapThisStep = true;
                return;
            }
        CollisionAvoidancePair n = CollisionAvoidancePair.Link(kitten, host);
        n.SuppressAllContacts = true;
        n.OverlapThisStep = true;
    }

    /// <summary>A deck floor a kitten stands on ("" none) and the point of it under the kitten (host asmb), for the
    /// standing-on-ground contact KSA's walking needs.</summary>
    public static string Surface(Part nose, double3 pAsmb, out double3 floorAsmb)
    {
        floorAsmb = default;
        double3 l = (pAsmb - nose.PositionVehicleAsmb).Transform(nose.Asmb2VehicleAsmb.Inverse());
        double h = l.X - NoseX0;
        if (!Inside(h, l.Y, l.Z)) return "";
        double feet = h - KH, r = Math.Sqrt(l.Y * l.Y + l.Z * l.Z);
        double f = FloorUnder(feet, r, l.Y, l.Z);
        if (double.IsNaN(f) || feet - f > 0.30) return "";
        floorAsmb = nose.PositionVehicleAsmb + new double3(f + NoseX0, l.Y, l.Z).Transform(nose.Asmb2VehicleAsmb);
        for (int i = 0; i < Floors.Length; i++) if (Floors[i].h == f) return $"deck {i} floor";
        return "deck floor";
    }

    /// <summary>Is this kitten inside an HLS's nose (decks or airlock)? For the interior's drawing and first person.</summary>
    public static bool KittenInside(KittenEva k, Vehicle host, Part nose)
    {
        try
        {
            double3 rel = (k.Orbit.StateVectors.PositionCci - host.Orbit.StateVectors.PositionCci).Transform(host.GetAsmb2Cci().Inverse());
            double3 pAsmb = rel + host.CenterOfMassAsmb;
            double3 l = (pAsmb - nose.PositionVehicleAsmb).Transform(nose.Asmb2VehicleAsmb.Inverse());
            double h = l.X - NoseX0, r = Math.Sqrt(l.Y * l.Y + l.Z * l.Z);
            return h > Floors[0].h - 0.3 && h < DomeTop + 0.5 && r < HullR(h) - 0.02;
        }
        catch
        {
            return false;
        }
    }
}
