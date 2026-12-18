using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The science cabinets of the HLS's lower deck (user 12-14: "en unos armarios que se cierran y abren, en cajas"): standard ones (2 x 2
/// compartments) and a tall one (3 tall compartments) against the airlock's wall, each compartment behind its own hinged door; the
/// instruments in their transport cases on the shelves, the sample boxes, the RTG's cask, a compartment of tools and one of reels.
/// Models: tools/hls/blender/sci_props.py cabinet / cabinet_tall / cabinet_door. Where each cabinet stands is checked against the deck's walls,
/// furniture and the stowed cage when the kit comes aboard (slid along the wall if it does not fit) and saved.
/// </summary>
internal static class SciStow
{
    public sealed class Cabinet
    {
        public bool Tall;
        public bool Gear;                       // the work gear's big one (12-16): 2 x 2 high compartments
        public double Y, Z, Yaw;                // on the deck floor (nose frame), turned as SciFrames.NoseModel (0: its doors face the outer door)
        public int Cols => Tall ? 3 : 2;
        public int Rows => Tall ? 1 : 2;
        public double W => Gear ? 1.80 : Tall ? 1.60 : 1.70;
        public double H => Gear ? 1.565 : Tall ? 1.20 : 1.04;
        public const double D = 0.66;
        public double ColW => (W - 0.05) / Cols;
        public double RowH => (H - 0.075) / Rows;
        public double[] DoorT = new double[3 * 2];
        public bool[] DoorOpen = new bool[3 * 2];
    }

    public static readonly Dictionary<string, List<Cabinet>> Cabinets = new();
    [ThreadStatic] private static bool _laying;            // Layout is choosing the places: the boxes of those already standing are not in its way

    /// <summary>A compartment: its cabinet, its column and row, and its global index in the HLS (the things' Slot).</summary>
    public readonly record struct Comp(Cabinet Cab, int Col, int Row, int Index);

    public static List<Comp> Comps(string host)
    {
        var l = new List<Comp>();
        if (!Cabinets.TryGetValue(host, out var cabs)) return l;
        int i = 0;
        foreach (Cabinet c in cabs)
            for (int col = 0; col < c.Cols; col++)
                for (int row = 0; row < c.Rows; row++) l.Add(new Comp(c, col, row, i++));
        return l;
    }

    /// <summary>A compartment's middle on its shelf, in its cabinet's frame.</summary>
    public static double3 CompFloor(Comp c) => new(-c.Cab.W / 2 + 0.025 + (c.Col + 0.5) * c.Cab.ColW, 0.02, 0.05 + c.Row * c.Cab.RowH + 0.009);

    public static int DoorIndex(Comp c) => c.Col * c.Cab.Rows + c.Row;

    // ------------------------------------------------------------------ where the cabinets stand
    private static readonly (bool tall, double y, double z, double yaw)[] Plan =
    {
        (false, -2.90, 0.43, Math.PI),     // cabin side of the airlock wall, left of the inner hatch, doors to the cabin
        (false, -1.17, 0.43, Math.PI),
        (true, 3.00, 0.43, Math.PI),       // right of the hatch
        (false, -2.75, 1.17, 0.0),         // airlock side, left: doors to the chamber
    };

    /// <summary>The work gear's cabinet (user 12-16: "tendras que añadir mas armarios no para poder llevarlo?"): in the airlock chamber, right of the
    /// inner hatch, doors to the chamber. What stood there on the deck is stowed again. False: no room for it.</summary>
    public static bool AddGear(Vehicle hls)
    {
        if (!Cabinets.TryGetValue(hls.Id, out var list)) return false;
        if (list.Any(c => c.Gear)) return true;
        double cy = 0, cz = 2.6;
        try { if (HlsElevator.CageToNose(hls, new double3(SciFrames.CageFloorX, 0, 0)) is double3 cn && cn.X < SciFrames.Deck0 + 2.5) { cy = cn.Y; cz = cn.Z; } } catch { }
        Cabinet? got = null;
        _laying = true;
        var lying = SciWorld.DeckDiscs.ToList();
        SciWorld.DeckDiscs.Clear();                                                  // (what lies there makes way)
        try
        {
            foreach (double dy in new[] { 0.0, 0.03, -0.03, 0.06, 0.1 })
            {
                var c = new Cabinet { Gear = true, Y = 3.04 + dy, Z = 1.17, Yaw = 0.0 };
                if (Fits(c, list, cy, cz)) { got = c; break; }
            }
        }
        finally { _laying = false; SciWorld.DeckDiscs.AddRange(lying); }
        if (got == null) { Log.Warn($"science: the work gear's cabinet does not fit on '{hls.Id}'"); return false; }
        list.Add(got);                                                               // last: the other compartments keep their numbers
        var (y0, y1, z0, z1) = Box(got, 0.15);
        int moved = 0;
        foreach (Thing t in SciWorld.Things)
            if (t.W == Where.Deck && t.Host == hls.Id && t.K != Kind.Cart && t.Local.X < SciFrames.Deck0 + got.H && t.Local.Y > y0 && t.Local.Y < y1 && t.Local.Z > z0 && t.Local.Z < z1)
            { t.W = Where.Locker; t.Slot = -1; moved++; }
        Log.Info($"science: the work gear's cabinet on '{hls.Id}' at y {got.Y:0.00} z {got.Z:0.00}" + (moved > 0 ? $", {moved} things that stood there stowed again" : ""));
        return true;
    }

    /// <summary>The cabinets' places for this HLS: the plan, each checked and slid along its wall up to 0.6 m if something is in the way.</summary>
    public static List<Cabinet> Layout(Vehicle hls)
    {
        var list = new List<Cabinet>();
        double cy = 0, cz = 2.6;
        try { if (HlsElevator.CageToNose(hls, new double3(SciFrames.CageFloorX, 0, 0)) is double3 cn && cn.X < SciFrames.Deck0 + 2.5) { cy = cn.Y; cz = cn.Z; } } catch { }
        // HlsDecks.Free counts every ship's cabinets as in the way, whatever ship they are in: another HLS's stand at these very spots
        // (the new ones keep clear of each other in Fits)
        _laying = true;
        try
        {
            foreach (var (tall, y0, z0, yaw) in Plan)
            {
                Cabinet? got = null;
                foreach (double dy in new[] { 0.0, 0.1, -0.1, 0.2, -0.2, 0.3, -0.3, 0.45, -0.45, 0.6, -0.6 })
                {
                    var c = new Cabinet { Tall = tall, Y = y0 + dy, Z = z0, Yaw = yaw };
                    if (Fits(c, list, cy, cz)) { got = c; break; }
                }
                if (got != null) list.Add(got);
                else Log.Warn($"science: a {(tall ? "tall " : "")}cabinet does not fit at y {y0:0.00} z {z0:0.00} on '{hls.Id}'");
            }
        }
        finally { _laying = false; }
        Cabinets[hls.Id] = list;
        Log.Info($"science: {list.Count} cabinets on the lower deck of '{hls.Id}': " + string.Join(", ", list.Select(c => $"{(c.Tall ? "tall" : "std")} y {c.Y:0.00} z {c.Z:0.00}")));
        return list;
    }

    private static bool Fits(Cabinet c, List<Cabinet> others, double cageY, double cageZ)
    {
        var (y0, y1, z0, z1) = Box(c, 0);
        if (z1 > HlsAirlockGeo.AirZ + 0.05 && Math.Abs((y0 + y1) / 2 - cageY) < c.W / 2 + 1.5 && z1 > cageZ - 1.3) return false;   // the cage and its way out
        foreach (Cabinet o in others)
        {
            var (a0, a1, b0, b1) = Box(o, 0);
            if (y0 < a1 + 0.05 && y1 > a0 - 0.05 && z0 < b1 + 0.05 && z1 > b0 - 0.05) return false;
        }
        // HlsDecks's free cells keep a kitten (0.28 m) off everything: the box drawn in by 0.30 m must all be free
        for (double y = y0 + 0.30; y <= y1 - 0.30 + 1e-6; y += 0.1)
            for (double z = z0 + 0.30; z <= z1 - 0.30 + 1e-6; z += 0.06)
                if (!HlsDecks.Free(SciFrames.Deck0, y, z)) return false;
        double r = HlsDecks.HullR(SciFrames.Deck0 + c.H) - 0.12;
        foreach (var (y, z) in new[] { (y0, z0), (y0, z1), (y1, z0), (y1, z1) }) if (y * y + z * z > r * r) return false;
        return true;
    }

    /// <summary>A cabinet's footprint on the deck (nose y and z ranges), grown by pad. Their yaw is 0 or pi: axis-aligned.</summary>
    public static (double y0, double y1, double z0, double z1) Box(Cabinet c, double pad) =>
        (c.Y - c.W / 2 - pad, c.Y + c.W / 2 + pad, c.Z - Cabinet.D / 2 - pad, c.Z + Cabinet.D / 2 + pad);

    /// <summary>Every cabinet's footprint (for the kittens' and the cart's collisions).</summary>
    public static IEnumerable<(string host, double y0, double y1, double z0, double z1)> Boxes()
    {
        if (_laying) yield break;
        foreach (var (host, cabs) in Cabinets)
            foreach (Cabinet c in cabs) { var b = Box(c, 0); yield return (host, b.y0, b.y1, b.z0, b.z1); }
    }

    // ------------------------------------------------------------------ what goes where
    /// <summary>Does this thing fit in this compartment beside what is already there?</summary>
    public static bool Room(Comp c, Thing t)
    {
        var inside = SciWorld.Things.Where(x => x.W == Where.Locker && x.Slot == c.Index && x.Host == t.Host && x != t).ToList();
        if (IsSmall(t.K)) return inside.All(x => IsSmall(x.K)) && inside.Count < 30;
        if (inside.Any(x => IsSmall(x.K))) return false;
        var (sx, sy, sh) = Size(t.K);
        if (t.K == Kind.CaseLong) { sx = 0.30; sh = 1.04; }               // stands on its end
        if (sh > c.Cab.RowH - 0.03 || sy > Cabinet.D - 0.04) return false;
        inside.Add(t);
        // the flood lights stand two deep
        int floods = inside.Count(x => x.K == Kind.Flood), groups = inside.Count - floods + (floods + 1) / 2;
        double used = inside.Where(x => x.K != Kind.Flood).Sum(x => Width(x)) + (floods + 1) / 2 * Width(new Thing { K = Kind.Flood }) + 0.02 * (groups - 1);
        return used <= c.Cab.ColW - 0.03;
    }

    private static double Width(Thing t) => t.K == Kind.CaseLong ? 0.30 : Size(t.K).x;

    /// <summary>The small loose things kept together (tools, reels, flags, core tubes, the dust detector, the probe).</summary>
    public static bool IsSmall(Kind k) => k is Kind.Tongs or Kind.Scoop or Kind.Rake or Kind.Hammer or Kind.CoreTube or Kind.Gnomon or Kind.Flag
        or Kind.Reel or Kind.Dust or Kind.Lda;

    /// <summary>Put a thing in the first compartment with room (tall ones first for the tall and long cases); false if none.</summary>
    public static bool Store(Thing t, Vehicle hls)
    {
        t.Host = hls.Id;
        var comps = Comps(hls.Id);
        IEnumerable<Comp> order = t.K is Kind.Air or Kind.Lamp or Kind.Flood ? comps.OrderByDescending(c => c.Cab.Gear) : comps.OrderBy(c => c.Cab.Gear).ThenBy(c => t.K is Kind.CaseTall or Kind.CaseLong ? !c.Cab.Tall : c.Cab.Tall);
        foreach (Comp c in order)
        {
            if (!Room(c, t)) continue;
            t.W = Where.Locker;
            t.Slot = c.Index;
            t.Holder = "";
            t.CartId = -1;
            return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ every frame: the doors and the lids swing
    public static void Animate(double dt)
    {
        foreach (var cabs in Cabinets.Values)
            foreach (Cabinet c in cabs)
                for (int i = 0; i < c.DoorT.Length; i++)
                    c.DoorT[i] = Math.Clamp(c.DoorT[i] + (c.DoorOpen[i] ? dt : -dt) * 1.6, 0, 1);
        foreach (Thing t in SciWorld.Things)
            if (IsCase(t.K)) t.LidT = Math.Clamp(t.LidT + (t.Open ? dt : -dt) * 1.4, 0, 1);
    }

    // ------------------------------------------------------------------ drawing (SciDraw calls it with the nose frame)
    public static void Draw(Vehicle h, double4x4 n2e, Action<int, double4x4> put, Action<Thing, double4x4> item)
    {
        if (!Cabinets.TryGetValue(h.Id, out var cabs)) return;
        var comps = Comps(h.Id);
        foreach (Cabinet c in cabs)
        {
            double4x4 f = SciFrames.NoseModel(SciFrames.Deck0, c.Y, c.Z, c.Yaw) * n2e;
            put(c.Gear ? SciGeo.CabinetGear : c.Tall ? SciGeo.CabinetTall : SciGeo.Cabinet, f);
            foreach (Comp cp in comps.Where(x => x.Cab == c))
            {
                double t = c.DoorT[DoorIndex(cp)];
                double a = -1.9 * (t * t * (3 - 2 * t));
                double3 hinge = new(-c.W / 2 + 0.025 + cp.Col * c.ColW + 0.006, -Cabinet.D / 2, 0.05 + cp.Row * c.RowH + 0.005);
                put(c.Gear ? SciGeo.CabinetGearDoor : c.Tall ? SciGeo.CabinetTallDoor : SciGeo.CabinetDoor,
                    double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a)) * double4x4.CreateTranslation(hinge) * f);
                // what is inside, side by side on the shelf (drawn always: seen through an open door)
                double3 fl = CompFloor(cp);
                var inside = SciWorld.Things.Where(x => x.W == Where.Locker && x.Host == h.Id && x.Slot == cp.Index).OrderBy(x => x.Id).ToList();
                if (inside.Count == 0) continue;
                if (inside.All(x => IsSmall(x.K)))
                {
                    int k = 0;
                    foreach (Thing x in inside)
                    {
                        // tools lie along the shelf in a row of layers; reels stand
                        double4x4 m = x.K == Kind.Reel
                            ? double4x4.CreateTranslation(fl + new double3(-c.ColW / 2 + 0.18 + (k % 3) * 0.24, 0.10, 0))
                            : double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), Math.PI / 2))
                              * double4x4.CreateTranslation(fl + new double3(c.ColW / 2 - 0.04, -0.20 + (k % 6) * 0.07, 0.03 + (k / 6) * 0.05));
                        item(x, m * f);
                        k++;
                    }
                    continue;
                }
                double x0 = fl.X - c.ColW / 2 + 0.02;
                bool flood = false;
                foreach (Thing x in inside.OrderBy(x => x.K == Kind.Flood))
                {
                    double w = Width(x);
                    double4x4 m = x.K == Kind.CaseLong
                        ? double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.PI / 2)) * double4x4.CreateTranslation(new double3(x0 + w / 2, fl.Y + 0.13, fl.Z + 0.52))
                        : double4x4.CreateTranslation(new double3(x0 + w / 2, x.K == Kind.Flood ? fl.Y + (flood ? 0.12 : -0.13) : fl.Y, fl.Z));
                    item(x, m * f);
                    if (x.K == Kind.Flood && !flood) { flood = true; continue; }        // the next one stands behind it
                    flood = false;
                    x0 += w + 0.02;
                }
            }
        }
    }

    // ------------------------------------------------------------------ save (the cabinets' places)
    public static List<double[]> Save(out List<string> hosts)
    {
        var rows = new List<double[]>();
        hosts = new List<string>();
        foreach (var (host, cabs) in Cabinets)
            foreach (Cabinet c in cabs) { rows.Add(new[] { c.Gear ? 2.0 : c.Tall ? 1.0 : 0, c.Y, c.Z, c.Yaw }); hosts.Add(host); }
        return rows;
    }

    public static void Load(List<double[]>? rows, List<string>? hosts)
    {
        Cabinets.Clear();
        if (rows == null || hosts == null) return;
        for (int i = 0; i < rows.Count && i < hosts.Count; i++)
        {
            if (!Cabinets.TryGetValue(hosts[i], out var l)) Cabinets[hosts[i]] = l = new List<Cabinet>();
            l.Add(new Cabinet { Tall = rows[i][0] == 1, Gear = rows[i][0] == 2, Y = rows[i][1], Z = rows[i][2], Yaw = rows[i][3] });
        }
    }
}
