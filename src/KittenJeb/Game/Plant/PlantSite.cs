using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game.Starfactory;

/// <summary>A place and an attitude on the production site: x ahead, y to the left, z up, in metres of the site's own frame (f, l, z).</summary>
internal readonly struct At
{
    public readonly double3 O, X, Y, Z;
    public At(double3 o, double3 x, double3 y, double3 z) { O = o; X = x; Y = y; Z = z; }
    public static readonly At Home = new(double3.Zero, new double3(1, 0, 0), new double3(0, 1, 0), new double3(0, 0, 1));
    public static At Of(double f, double l, double z, double deg = 0) => Home.Move(f, l, z).Turn(deg);
    public double3 P(double x, double y, double z) => O + X * x + Y * y + Z * z;
    public At Move(double x, double y, double z) => new(P(x, y, z), X, Y, Z);
    /// <summary>About up, rad, to the left.</summary>
    public At Turn(double a) { double c = Math.Cos(a), s = Math.Sin(a); return new At(O, X * c + Y * s, Y * c - X * s, Z); }
    /// <summary>About the left axis: up goes ahead.</summary>
    public At Tip(double a) { double c = Math.Cos(a), s = Math.Sin(a); return new At(O, X * c - Z * s, Y, Z * c + X * s); }
    public At Size(double kx, double ky, double kz) => new(O, X * kx, Y * ky, Z * kz);
    public double3 In(double3 p) { double3 d = p - O; return new double3(double3.Dot(d, X), double3.Dot(d, Y), double3.Dot(d, Z)); }
}

/// <summary>
/// The production site drawn (user 12-27: "que no sepan diferenciar si es SpaceX o un juego"): the buildings at their real places, the hall's machines, and the
/// vehicles in the works, which are cut from the very meshes that fly (tools/starfactory/realcut.py, real.json). What is where comes from PlantWorks.
/// </summary>
internal static class PlantSite
{
    private const double Deg = Math.PI / 180;
    public const double Turned = 46.3 * Deg;
    /// <summary>The middle of the Gigabay's aisle that the carts and the transporters use, along f.</summary>
    public const double Aisle = -1.1;
    private const double Floor = 0.10, Seat = 0.85, Hang = 9.5, Cart = 0.95;
    private const double Far = 16000, RoomM = 2600, WorkM = 750, FineM = 260;

    // ------------------------------------------------------------------ what the pack holds
    private sealed record Bit(int Ring, string Layer, int Tile, StaticObject Lit, StaticObject? Bare);
    private sealed record Ref(StaticObject What, string Part, int N, string Sub, string Mesh, double[] T);
    private sealed class Craft3
    {
        public double Nose;
        public readonly Dictionary<string, (int rings, double h, double z)> Secs = new();
        /// <summary>Where the rings of a section meet, over its lower edge: the first ring of a vehicle is not as high as the others (realcut.py).</summary>
        public readonly Dictionary<string, double[]> Welds = new();
        public readonly Dictionary<string, Bit[]> Bits = new();
        public List<Ref> Refs = new();
        public List<double[]> Outer = new();
        /// <summary>Where each engine stands, in the order they go in.</summary>
        public List<(List<Ref> pieces, double[] at)> Engines = new();
    }
    private static readonly Dictionary<string, Craft3> Kinds = new();
    private static readonly Dictionary<string, StaticObject?> _objs = new();
    private static StaticObject? _engine;
    private static bool _tried;
    /// <summary>For the bench: another folder of the pack, and who is told of each piece instead of the game.</summary>
    internal static string? Dir;
    internal static Action<StaticObject, double4x4>? Tap;
    public static PlantMap? Map { get; private set; }

    private static StaticObject? Obj(string id)
    {
        if (!_objs.TryGetValue(id, out StaticObject? o)) { o = StaticObject.Find("KJPL_" + id); _objs[id] = o; if (o == null) Log.Warn($"plant: no piece '{id}' in the pack"); }
        return o;
    }

    internal static string KindOf(PJob j) => (Fleet.Upper)j.Kind switch { Fleet.Upper.None => "BOOSTER", Fleet.Upper.Hls => "HLS", Fleet.Upper.Depot => "DEPOT", Fleet.Upper.Cargo => "CARGO", _ => "STARSHIP" };

    public static bool Load()
    {
        if (_tried) return Map != null;
        _tried = true;
        string dll = Path.GetDirectoryName(typeof(PlantSite).Assembly.Location) ?? ".", dir = Dir ?? Path.Combine(Path.GetDirectoryName(dll) ?? ".", "KittenJebParts", "KJPLANT");
        if (!File.Exists(Path.Combine(dir, "line.json")) || !File.Exists(Path.Combine(dir, "real.json")) || StaticObject.Find("KJPL_FAC_OUT") == null) { Log.Info("plant: the parts pack has no production site"); return false; }
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "real.json")));
            JsonElement r = d.RootElement;
            foreach (var k in r.GetProperty("kinds").EnumerateObject())
            {
                var c = new Craft3 { Nose = k.Value.GetProperty("nose").GetDouble() };
                foreach (var s in k.Value.GetProperty("sections").EnumerateObject()) if (s.Value.TryGetProperty("at", out var wl)) c.Welds[s.Name] = wl.EnumerateArray().Select(v => v.GetDouble()).ToArray();
                foreach (var s in k.Value.GetProperty("sections").EnumerateObject()) c.Secs[s.Name] = (s.Value.GetProperty("rings").GetInt32(), s.Value.GetProperty("h").GetDouble(), s.Value.GetProperty("z").GetDouble());
                foreach (var b in r.GetProperty("bits").EnumerateObject())
                    if (b.Name.StartsWith(k.Name + "_", StringComparison.Ordinal))
                        c.Bits[b.Name[(k.Name.Length + 1)..]] = b.Value.EnumerateArray().Select(Read).Where(q => q != null).ToArray()!;
                foreach (var q in k.Value.GetProperty("refs").EnumerateArray())
                    if (Obj(q.GetProperty("o").GetString()![5..]) is { } o)
                        c.Refs.Add(new Ref(o, q.GetProperty("part").GetString()!, q.GetProperty("n").GetInt32(), q.GetProperty("sub").GetString()!, q.GetProperty("mesh").GetString()!, Twelve(q.GetProperty("T"))));
                c.Outer = k.Value.GetProperty("outer").EnumerateArray().Select(Twelve).ToList();
                Kinds[k.Name] = c;
            }
            _engine = Obj(r.GetProperty("engine").GetString()![5..]);
            foreach (var (name, c) in Kinds)
            {
                if (name == "BOOSTER")
                {
                    foreach (Ref q in c.Refs.Where(q => q.Sub.Contains("_Nozzle"))) c.Engines.Add((new List<Ref> { q }, new[] { q.T[3], q.T[7], q.T[11] }));
                    foreach (double[] t in c.Outer) c.Engines.Add((new List<Ref> { new(_engine!, "ENG", 0, "outer", "", t) }, new[] { t[3], t[7], t[11] }));
                }
                else foreach (var g in c.Refs.Where(q => q.Part.StartsWith("KJV3_R3", StringComparison.Ordinal)).GroupBy(q => (q.Part, q.N)))
                {
                    Ref m = g.OrderBy(q => q.Sub.Contains("Nozzle") ? 0 : 1).First();
                    c.Engines.Add((g.ToList(), new[] { m.T[3], m.T[7], m.T[11] }));
                }
            }
            foreach (var (name, c) in Kinds) if (c.Engines.Count != (name == "BOOSTER" ? 33 : 6)) Log.Warn($"plant: {name} has {c.Engines.Count} engines");
            Map = PlantMap.Load(Path.Combine(dir, "line.json"));
            Log.Info($"plant: {Map.Stations.Count} stations, {Map.Props.Count} machines, {Map.Arms.Count} arms; engines {string.Join(", ", Kinds.Select(k => $"{k.Key} {k.Value.Engines.Count}"))}");
        }
        catch (Exception ex) { Log.Error("plant: real.json or line.json", ex); Map = null; }
        return Map != null;
    }

    private static double[] Twelve(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
    private static Bit? Read(JsonElement e)
    {
        string l = e[0].GetString()!, id = e[1].GetString()!;
        int ring = 0, dot = l.IndexOf('.');
        if (dot > 0) { ring = int.Parse(l[1..dot]); l = l[(dot + 1)..]; }
        if (Obj($"R_{id}_IN") is not { } lit) return null;
        return new Bit(ring, l, l.StartsWith("tile", StringComparison.Ordinal) ? int.Parse(l[4..]) : -1, lit, e.GetArrayLength() > 2 ? Obj($"R_{id}_BARE") : null);
    }

    // ------------------------------------------------------------------ the site's frame on the planet
    private static readonly double Cf = Math.Cos(Turned), Sf = Math.Sin(Turned);
    public static Pt ToSite(double f, double l) => new((f - 2900) * Cf - (l + 1400) * Sf, (f - 2900) * Sf + (l + 1400) * Cf);
    public static FL FromSite(double e, double n) => new(e * Cf + n * Sf + 2900, -e * Sf + n * Cf - 1400);

    private static IViewport _vp = null!;
    private static int _frame;
    private static double3 _o, _f, _l, _u, _eye;

    private static void Put(StaticObject? what, in At a)
    {
        if (what == null) return;
        double3 V(double3 v) => _f * v.X + _l * v.Y + _u * v.Z;
        double3 x = V(a.Z), y = V(a.X), z = V(a.Y), o = _o + V(a.O);
        var m = new double4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1);
        if (Tap != null) Tap(what, m); else what.UpdateRenderData(_vp, _frame, in m);
    }
    private static void Put(string id, in At a) => Put(Obj(id), a);

    /// <summary>A mesh of the vehicle, whose lower edge stands on a.</summary>
    private static void Put(Ref r, in At a) => Put(r.What, r.T, a);
    private static void Put(StaticObject what, double[] t, in At a)
    {
        At b = a;
        double3 C(int i) => b.Z * t[i] + b.X * t[4 + i] + b.Y * t[8 + i];
        // Put() hands the axes over as up, ahead, left: the mesh's own x, y, z
        Put(what, new At(b.O + C(3), C(1), C(2), C(0)));
    }
    /// <summary>Is a vehicle's engine n, in the order they go in, a vacuum one.</summary>
    public static bool VacAt(int kind, int n) => Kinds.TryGetValue(KindOf(new PJob { Kind = kind }), out Craft3? c) && n < c.Engines.Count ? IsVac(c.Engines[n].pieces) : kind != 0 && n >= 3;
    private static double Off(double3 p) => (p - _eye).Length();

    // ------------------------------------------------------------------ a section as far as it is built
    private struct Look { public double Rings, Felt, Tiles, Paint, Open; public bool Shell; }
    private static readonly Look All = new() { Rings = 99, Felt = 99, Tiles = 99, Paint = 99, Shell = true };

    private static void Section(string kind, string code, in At a, in Look k)
    {
        if (!Kinds.TryGetValue(kind, out Craft3? c) || !c.Bits.TryGetValue(code, out Bit[]? bits)) return;
        foreach (Bit b in bits)
        {
            double in_ = k.Rings - b.Ring;                               // the ring that is just coming on is let down from above
            if (in_ <= 0) continue;
            double up = in_ >= 0.4 ? 0 : 3.2 * Ease(1 - in_ / 0.4);
            if (b.Layer == "felt" && k.Felt <= b.Ring) continue;
            if (b.Tile >= 0 && k.Tiles <= (code == "N" ? b.Tile : b.Ring + b.Tile / 6.0) && kind != "BOOSTER") continue;
            bool half = b.Layer.StartsWith("half", StringComparison.Ordinal), white = b.Bare == null || k.Paint > b.Ring;
            if (half && !k.Shell || b.Layer == "paint" && k.Paint <= b.Ring) continue;
            Put(white ? b.Lit : b.Bare, half ? a.Move(0, (b.Layer[4] == '0' ? -1 : 1) * k.Open, 0) : a.Move(0, 0, up));
        }
    }

    private static double Ease(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double Part(double x, double a, double b) => Math.Clamp((x - a) / (b - a), 0, 1);

    /// <summary>How far a section is at a kind of station: 0 not there yet, 1 behind it.</summary>
    private static double Did(PlantWorks w, PSection s, string kind) => w.Did(s, kind);

    private static Look LookOf(PlantWorks w, PJob j, PSection s)
    {
        string kind = KindOf(j);
        int n = Kinds.TryGetValue(kind, out Craft3? c) && c.Secs.TryGetValue(s.Code.Split(':')[0], out var q) ? q.rings : s.Rings;
        var k = new Look { Rings = 99, Shell = true };
        if (s.Nose)
        {
            if (kind == "STARSHIP") { k.Felt = Did(w, s, "npins") > 0.7 ? 99 : 0; k.Tiles = 4 * Did(w, s, "ntiles1") + 4 * Did(w, s, "ntiles2"); k.Paint = 99; return k; }
            double shut = Did(w, s, "header");                            // the shell closes round the cabin
            k.Shell = Did(w, s, "weld2") >= 0.3 || shut > 0;
            k.Open = 5.2 * (1 - Ease(shut * 1.4));
            k.Paint = Did(w, s, "ntiles1") > 0.55 ? 99 : 0;
            return k;
        }
        k.Rings = 1 + (n - 1) * (Did(w, s, "stack") + Did(w, s, "stack2")) / 2;
        double coat = (Did(w, s, "tiles1") + Did(w, s, "tiles2")) / 2;
        k.Felt = kind == "BOOSTER" ? 99 : Did(w, s, "pins") * n * 1.05;
        k.Tiles = kind == "BOOSTER" ? 99 : coat * n;
        k.Paint = coat * n * 1.02;
        return k;
    }

    /// <summary>Everything of a section with what is fixed to it, on its cart or in the stack.</summary>
    private static void Dressed(PlantWorks w, PJob j, PSection s, in At a, bool fine)
    {
        string kind = KindOf(j), code = s.Code.Split(':')[0];
        if (!Kinds.TryGetValue(kind, out Craft3? c)) return;
        Section(kind, code, a, LookOf(w, j, s));
        if (s.Nose)
        {
            At low = a.Move(0, 0, -c.Nose);
            if (kind == "STARSHIP") { double fl = Did(w, s, "flaps"); double up = PlantWorks.DoorOf(j); At door = low.Move(0.02 * Math.Min(1, 4 * up), 0, 0.893 * up); foreach (Ref r in c.Refs) if (r.Part.Contains("PEZ") && (fine || !r.Part.Contains("DISP")) || r.Part.Contains("FWD") && fl > (r.Part.Contains("LEFT") ? 0.35 : 0.7) && (fine || !Small(r))) Put(r, r.Sub == "KJV3_SHIP_PEZ_Anim0" ? door : low); return; }
            double cab = Did(w, s, "weld1"), shut = Did(w, s, "header"), fit = Did(w, s, "ntiles2");
            if (kind == "HLS" && cab > 0 && shut < 0.7) Put("CABSTAND_IN", a);
            foreach (Ref r in c.Refs)
            {
                if (r.Part == "KJHLS_RING") { if (shut >= 0.7) Put(r, low); }
                else if (r.Part == "KJHLS_IVA") { if (shut >= 0.7 && !fine) continue; if (r.Mesh.Contains("Floor") ? cab > 0.1 : r.Mesh.Contains("Wall") ? cab > 0.45 : cab > 0.8) Put(r, low); }
                else if (r.Part == "KJ_CARGO_NOSE" && (r.Sub.Contains("Crate") || r.Sub.Contains("Wall") || r.Sub.Contains("Ants") || r.Sub.Contains("Platform"))) { if (cab > 0.4 && (fine || shut < 0.7)) Put(r, low); }
                else if (r.Part is "KJHLS_NOSE" or "KJ_CARGO_NOSE" or "KJ_DEPOT_NOSE" or "KJHLS_DOCK") { if (fit > 0.5 && (fine || r.Sub.Contains("WIN") || r.Sub.Contains("Door") || r.Sub.Contains("DOCK"))) Put(r, low); }
            }
            return;
        }
        if (kind != "BOOSTER") return;
        if (s.Thrust) { if (Did(w, s, "aft") > 0.5) foreach (Ref r in c.Refs) if (r.Part == "KJV3_BOOSTER_CLUSTER" && r.Sub.EndsWith("_Body", StringComparison.Ordinal) && r.Mesh != Twenty) Put(r, a); }
    }
    private const string Twenty = "KJ_BOOSTER_CLUSTER_Body_ENG_M0";          // the outer engines in one mesh: they go in one by one instead
    private static bool Small(Ref r) => r.Sub.Contains("_Anim") && !r.Sub.EndsWith("_Anim0", StringComparison.Ordinal);

    // ------------------------------------------------------------------ arms (tools/starfactory/plantshow.py: reach, arm)
    private const double Sc = 1.5, L1 = 1.55 * Sc, L2 = 1.92 * Sc;

    private static void Arm(in At foot, double z, double3 tip, string tool, bool spark)
    {
        At car = foot.Move(0, 0, z);
        Put("CARRIAGE_IN", car.Size(Sc, Sc, Sc));
        At b = foot.Move(0.75 * Sc, 0, z - 0.38 * Sc);
        double3 q = b.In(tip);
        double yaw = Math.Atan2(q.Y, q.X), r = Math.Sqrt(q.X * q.X + q.Y * q.Y), h = q.Z - 0.8 * Sc, l2 = L2 + (tool.Length > 0 ? 0.12 : 0);
        double d = Math.Min(Math.Max(Math.Sqrt(r * r + h * h), Math.Abs(l2 - L1) + 0.05), L1 + l2 - 0.02), el = Math.Atan2(h, r);
        double a = Math.Acos(Math.Clamp((L1 * L1 + d * d - l2 * l2) / (2 * L1 * d), -1, 1)), t1 = el + a, ex = L1 * Math.Cos(t1), ez = L1 * Math.Sin(t1);
        double t2 = Math.Atan2(d * Math.Sin(el) - ez, d * Math.Cos(el) - ex);
        At w = b.Turn(yaw);
        Put("ROB_BASE_IN", w.Size(Sc, Sc, Sc));
        Put("ROB_ARM_IN", w.Move(0, 0, 0.8 * Sc).Tip(Math.PI / 2 - t1).Size(Sc, Sc, Sc));
        At f = w.Move(ex, 0, 0.8 * Sc + ez).Tip(-t2);
        Put("ROB_FORE_IN", f.Size(Sc, Sc, Sc));
        if (tool.Length > 0) Put(tool.ToUpperInvariant() + "_IN", f.Move(L2, 0, 0.07).Size(Sc, Sc, Sc));
        if (!spark) return;
        double3 p = f.P(L2, 0, 0.07 * Sc);
        double fl = 0.6 + 0.4 * Math.Sin(Wall * 71 + foot.O.X) * Math.Sin(Wall * 43 + foot.O.Y);
        double far = Off(p);
        Put("SPARK_IN", new At(p, At.Home.X, At.Home.Y, At.Home.Z).Turn(Wall * 19).Size(fl * 0.6, fl * 0.6, fl * 0.6));
        _arcs.Add((far, p, fl));
        if (far < 240) Sparks(p, w.O, far, fl);
    }

    private static double Rnd(double a, double b) { double x = Math.Sin(a * 127.1 + b * 311.7) * 43758.5453; return x - Math.Floor(x); }

    /// <summary>A piece that always looks at the eye (halo, smoke), k metres to each side.</summary>
    private static void Facing(string id, double3 p, double k, double roll = 0)
    {
        double3 d = _eye - p;
        double n = d.Length();
        if (n < 0.3) return;
        d /= n;
        double3 side = double3.Cross(new double3(0, 0, 1), d);
        side = side.Length() < 1e-3 ? new double3(0, 1, 0) : side.Normalized();
        double3 up = double3.Cross(d, side);
        double c = Math.Cos(roll), s = Math.Sin(roll);
        Put(id, new At(p, d * k, (side * c + up * s) * k, (up * c - side * s) * k));
    }

    /// <summary>What flies off a weld: sparks in bows down to the floor, the glare, a little smoke, the seam still red behind the torch.</summary>
    private static void Sparks(double3 p, double3 robot, double far, double fl)
    {
        double3 away = robot - p;
        away = new double3(away.X, away.Y, 0);
        away = away.Length() > 0.1 ? away.Normalized() : new double3(1, 0, 0);
        double3 left = new(-away.Y, away.X, 0);
        double seed = Math.Round(robot.X * 3.1 + robot.Y * 7.7), floor = Floor + 0.02;
        int n = far < 45 ? 46 : far < 110 ? 22 : 9;
        for (int i = 0; i < n; i++)
        {
            double life = 0.55 + 0.75 * Rnd(i, seed), k = Wall / life + Rnd(i + 0.5, seed), turn = Math.Floor(k), t = (k - turn) * life, q = turn * 1.37 + i * 5.1 + seed;
            double a = (Rnd(q, 1) - 0.5) * 2.6, v = 0.6 + 3.0 * Rnd(q, 2) * Rnd(q, 3), lift = 1.9 * Rnd(q, 4) - 0.5;
            double3 dir = away * Math.Cos(a) + left * Math.Sin(a);
            double3 at = p + dir * (v * t) + new double3(0, 0, lift * t - 4.6 * t * t), fly = dir * v + new double3(0, 0, lift - 9.2 * t);
            if (at.Z < floor)
            {
                // it hops along the floor and dies
                double z0 = p.Z - floor, th = (lift + Math.Sqrt(lift * lift + 18.4 * Math.Max(0, z0))) / 9.2, u = t - th;
                if (u > 0.45) continue;
                at = p + dir * (v * th + v * 0.5 * u);
                at = new double3(at.X, at.Y, floor + Math.Max(0, 1.3 * u - 4.6 * u * u));
                fly = dir * v * 0.5 + new double3(0, 0, 1.3 - 9.2 * u);
            }
            double cool = 1 - 0.75 * t / life, wide = 0.0045 * cool + 0.00032 * far, len = Math.Clamp(fly.Length() * 0.045, 0.05, 0.34);
            double3 z = fly.Normalized(), x = double3.Cross(z, new double3(0.31, 0.52, 0.79)).Normalized(), y = double3.Cross(z, x);
            Put("EMBER_IN", new At(at, x * wide, y * wide, z * len));
        }
        // the bead: still glowing where the torch has just been
        if (far < 90) for (int i = 1; i <= 7; i++) { double3 b = p + left * (0.035 * i * Math.Sign(Math.Sin(seed) + 0.01)) - away * 0.02; Put("EMBER_IN", new At(b, away * (0.012 - 0.0012 * i), left * 0.022, new double3(0, 0, 0.014 - 0.0014 * i))); }
        Facing("HALO_IN", p + away * 0.06, (0.55 + 0.45 * fl) * (1.0 + far * 0.012), Wall * 3);
        if (far > 120) return;
        for (int i = 0; i < 6; i++)
        {
            double k = Wall / 5.5 + i / 6.0, turn = Math.Floor(k), t = k - turn, q = turn * 2.3 + i * 9.1 + seed;
            double3 at = p + away * (0.15 + 0.5 * t * Rnd(q, 5)) + left * ((Rnd(q, 6) - 0.5) * 0.8 * t) + new double3(0, 0, 0.1 + 2.6 * t);
            double k0 = (0.10 + 0.85 * t) * Math.Min(1, 6 * (1 - t)) * Math.Min(1, 8 * t);
            if (k0 > 0.02) Facing("PUFF_IN", at, k0, Rnd(q, 7) * 6.28);
        }
    }

    // ------------------------------------------------------------------ numbers on the bells, as they are painted on the real ones
    /// <summary>An engine's number twice round its bell. stage: where the vehicle's lower edge would be; at: the engine's middle in it (up, ahead, left).</summary>
    private static void Number(int no, bool vac, in At stage, double[] at)
    {
        At e = new(stage.O + stage.Z * at[0] + stage.X * at[1] + stage.Y * at[2], stage.X, stage.Y, stage.Z);
        if (Off(e.O) > 70) return;
        string t = no.ToString();
        double wide = vac ? 0.20 / 1.13 : 0.128 / 0.53, z = vac ? -1.36 : -2.44;
        for (int side = 0; side < 3; side++)
            for (int i = 0; i < t.Length; i++)
            {
                At d = e.Move(0, 0, z).Turn(side * 2 * Math.PI / 3 + (i - (t.Length - 1) / 2.0) * wide);
                Put((vac ? "VBELL" : "BELL") + t[i] + "_IN", vac ? d : d.Size(1.045, 1.045, 1));
            }
    }

    // ------------------------------------------------------------------ the engines' store, and the tug that fills it
    /// <summary>The store's middle and the lane the tug comes by (row C's last place).</summary>
    private static readonly FL Depot = new(115.7, -61.8);
    private const double DockF = 346, LaneL = -75.4;
    private static bool IsVac(List<Ref> pieces) => pieces.Exists(r => r.Part.Contains("VAC"));

    /// <summary>An engine alone, upright, its rim h over the floor.</summary>
    private static void Raptor(PEngine e, in At foot, double h)
    {
        if (!Kinds.TryGetValue("STARSHIP", out Craft3? c)) return;
        var g = c.Engines.Find(q => IsVac(q.pieces) == e.Vac);
        if (g.pieces == null) return;
        double bell = e.Vac ? 1.44 : 2.83;
        At s = foot.Move(0, 0, h + bell - g.at[0]);
        s = s.Move(-g.at[1], -g.at[2], 0);
        foreach (Ref r in g.pieces) Put(r, s);
        Number(e.No, e.Vac, s, g.at);
    }

    /// <summary>Where the n-th engine of a kind stands in the store: sea level in rows of twelve from the back, the wide ones along the front.</summary>
    private static At Place(int n, bool vac) => vac ? At.Of(Depot.F - 11.4 + 2.85 * (n % 9), Depot.L - 5.6 - 2.85 * (n / 9), Floor, -Math.PI / 2) : At.Of(Depot.F - 11.0 + 2.0 * (n % 12), Depot.L + 10.6 - 2.05 * (n / 12), Floor, -Math.PI / 2);

    private static void Store(PlantWorks w)
    {
        At mid = At.Of(Depot.F, Depot.L, 0);
        double d = Off(mid.O);
        // those the bay has already fetched stand in a row beside its cell (Engine)
        int sl = 0, va = 0;
        if (d < 420)
            foreach (PEngine e in w.Store)
            {
                At at = Place(e.Vac ? va++ : sl++, e.Vac);
                Put(e.Vac ? "CRADLE_VAC_IN" : "CRADLE_IN", at);
                if (d < 230) Raptor(e, at, 0.34);
            }
        double go = w.TugAt, f = DockF + (Depot.F + 3 - DockF) * Ease(go);
        bool back = w.TugT > PlantWorks.TugGo + PlantWorks.TugPut;
        At tug = At.Of(f, LaneL, Floor, back ? 0 : Math.PI);
        if (Off(tug.O) > 420) return;
        Shade(tug.Move(1.6, 0, 0), 5.6, 1.9);
        Put("ENGTUG_IN", tug);
        for (int i = 0; i < w.Tug.Count; i++)
        {
            PEngine e = w.Tug[i];
            At at = e.Vac ? tug.Move(-2.3 + 2.3 * i, 0, 0.48) : tug.Move(-2.2 + 2.1 * (i / 2), i % 2 == 0 ? -0.72 : 0.72, 0.48);
            Raptor(e, at, 0.12);
        }
    }

    /// <summary>The dark under something that moves: the halls' floors know only what always stands there.</summary>
    private static void Shade(in At at, double a, double b) => Put("SHADE_IN", at.Move(0, 0, 0.028).Size(a, b, 1));

    // ------------------------------------------------------------------ the satellites' loader
    private static void Loader(PlantWorks w, PJob j)
    {
        if (!PlantWorks.Loading(j)) return;
        PlantMap m = Map!;
        double aisle = w.AisleOf(j.Hall);
        FL[] way = { m.NoseWay[^3], new(aisle, m.NoseWay[^2].L), new(aisle, PlantWorks.LoaderL) };                                       // the road, the aisle's mouth, the crane's place
        double len = PlantWorks.Length(way), s = j.Bay == "sbox" ? len * Ease(j.P) : j.Bay == "sout" ? len * (1 - Ease(j.P)) : len;
        FL at = PlantWorks.Along(way, s);
        double turn = Math.PI / 2 * Ease(Math.Clamp((s - (way[1] - way[0]).Len + 6) / 12, 0, 1));
        At rig = At.Of(at.F, at.L, Floor, turn);
        Shade(rig, 11.5, 5.4);
        for (int e = -1; e <= 1; e += 2)
        {
            Put("SDECK_IN", rig.Move(0, 3.6 * e, 0));
            for (int i = 0; i < 12; i++) for (int k = -1; k <= 1; k += 2) { At b = rig.Move(-7.7 + 1.4 * i, 3.6 * e + 0.62 * k, 0); Put("SBOGIE_IN", b); Put("SWHEELS_IN", b.Move(-0.22, 0, 0.42).Tip(s / 0.42 + i)); }
        }
        // the box: on the transporter, up at the crane's hook, over to the ship; its own +f looks to the ship
        bool hung = j.Bay is "slift" or "sdown" or "sload";
        PHung q = w.BoxPose(j);
        At box = hung ? At.Of(q.F, q.L, q.Z, q.Head) : rig.Move(0, 0, PlantWorks.BoxDeck);
        Put("LDBOX_IN", box);
        if (hung) for (int i = 0; i < 4; i++) Rope(box.P((i < 2 ? -1 : 1) * 3.37, (i % 2 == 0 ? -1 : 1) * 3.97, 9.98), new double3(box.O.X, box.O.Y, PlantWorks.BoxHook(q.Z) + 0.9));
        // the satellites in it: two stacks, the front one first; the lift brings the next one down to the rollers
        int n = Math.Clamp(j.Sats, 1, 58), front = (n + 1) / 2, gone = j.Bay is "sdown" or "sout" ? n : 0;
        double t = 0;
        if (j.Bay == "sload") { double k = j.P * n; gone = Math.Min(n - 1, (int)k); t = k - gone; }
        const double pitch = 0.262, x1 = 1.75, x2 = -1.35;
        double rest = PlantWorks.BoxSlot;
        for (int i = gone; i < n; i++)
        {
            bool a = i < front;
            int first = a ? Math.Max(gone, 0) : Math.Max(gone, front), row = i - first;
            double x = a ? x1 : x2, h = rest + pitch * row;
            if (j.Bay == "sload" && a == (gone < front))
            {
                double slide = Ease(Part(t, 0.08, 0.72)), drop = Ease(Part(t, 0.74, 1));
                if (i == gone) { x += (9.0 - x) * slide; if (slide > 0.93) continue; }
                else h -= pitch * drop;
            }
            Put("SAT_IN", box.Move(x, 0, h));
        }
    }

    // ------------------------------------------------------------------ the payload lift
    /// <summary>The ship's nose as the lift sees it: X out of its doors, Y its left, Z up; at the ship this is the real one's place.</summary>
    internal static At NoseOf(in At cage) => cage.Move(LiftGeo.Mid, 0, LiftGeo.FloorU - LiftGeo.FloorX).Turn(Math.PI);

    private static void Lifter(PlantWorks w, PJob j)
    {
        if (!PlantWorks.LiftBusy(j)) return;
        double aisle = w.AisleOf(j.Hall);
        FL[] way = { Map!.NoseWay[^3], new(aisle, Map.NoseWay[^2].L), new(aisle, PlantWorks.LoaderL) };
        double len = PlantWorks.Length(way), s = j.Bay == "lbox" ? len * Ease(j.P) : j.Bay == "lexit" ? len * (1 - Ease(j.P)) : len;
        FL at = PlantWorks.Along(way, s);
        At rig = At.Of(at.F, at.L, Floor, Math.PI / 2 * Ease(Math.Clamp((s - (way[1] - way[0]).Len + 6) / 12, 0, 1)));
        Shade(rig, 11.5, 5.4);
        for (int e = -1; e <= 1; e += 2)
        {
            Put("SDECK_IN", rig.Move(0, 3.6 * e, 0));
            for (int i = 0; i < 12; i++) for (int k = -1; k <= 1; k += 2) { At b = rig.Move(-7.7 + 1.4 * i, 3.6 * e + 0.62 * k, 0); Put("SBOGIE_IN", b); Put("SWHEELS_IN", b.Move(-0.22, 0, 0.42).Tip(s / 0.42 + i)); }
        }
        At cage = rig.Move(0, 0, PlantWorks.BoxDeck);
        if (j.Bay is not ("lbox" or "lexit"))
        {
            PHung q = w.LiftPose(j);
            double near = j.Bay == "llift" ? Ease(Part(j.P, .84, 1)) : j.Bay == "ldown" ? Ease(Part(1 - j.P, .84, 1)) : 1;
            double3 off = ShiftOf(j.Real) * near;                          // under warp the ship is drawn a step behind: the lift with it
            cage = At.Of(q.F + off.X, q.L + off.Y, q.Z + off.Z, q.Head);
            var hook = new double3(cage.O.X, cage.O.Y, PlantWorks.LiftHook(q.Z) + off.Z + 0.9);
            for (int i = 0; i < 4; i++) Rope(cage.P((i < 2 ? -1 : 1) * (LiftGeo.HalfL - .15), (i % 2 == 0 ? -1 : 1) * (LiftGeo.HalfW - .15), LiftGeo.High + .30), hook);
        }
        LiftGear(cage, w.PosOf(j), w.HoldOf(j));
        At nose = NoseOf(cage);
        LiftPos p = w.PosOf(j);
        bool ghost = Tap == null && LiftOps.Ghost.Shown(j.Name);
        if (Tap == null && j.Load.Length > 0 && (p.Held || j.Bay == "lswap" && j.Take && !ghost && GroundOps.Find(j.Real) is { } v && Payload.PayloadBay.Payload(v) == null)) Freight(j, nose.Move(p.Way, 0, p.Up));
        if (Tap == null) { LiftOps.Ghost.Draw(_vp, _frame, _o, _f, _l, _u); if (j.Bay == "ldock") LiftOps.Compare(j, _vp, nose, _o, _f, _l, _u); }
    }

    /// <summary>The player's payload, the real parts of it, with the nose's axes at a.</summary>
    private static void Freight(PJob j, in At a)
    {
        if (Off(a.O) > WorkM) return;
        double3 E(double3 v) => _f * v.X + _l * v.Y + _u * v.Z;
        double3 x = E(a.Z), y = E(a.Y), z = -E(a.X), o = _o + E(a.O);
        LiftOps.Draw(j, new double4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1), _vp, _frame);
    }

    /// <summary>The cage and all that moves on it.</summary>
    internal static void LiftGear(in At cage, in LiftPos p, LiftHold h)
    {
        Put("PL_CAGE_IN", cage);
        if (Off(cage.O) > WorkM) return;
        // from the ship's frame to the cage's: ahead, left, up
        double F(double o) => LiftGeo.Mid - o;
        double U(double x) => x - LiftGeo.FloorX + LiftGeo.FloorU;
        double bump = LiftGeo.BumpO + (LiftGeo.Front - .05 - LiftGeo.BumpO) * (1 - p.Bump);
        Put("PL_BUMPL_IN", cage.Move(F(bump), LiftGeo.BumpY, U(LiftGeo.BumpX))); Put("PL_BUMPR_IN", cage.Move(F(bump), -LiftGeo.BumpY, U(LiftGeo.BumpX)));
        double slid = Ease(Part(p.Gang, 0, .75)), rise = Ease(Part(p.Gang, .75, 1));
        Put("PL_GANG_IN", cage.Move(F(LiftGeo.GangIn + LiftGeo.GangGo * (1 - slid)), 0, LiftGeo.FloorU - LiftGeo.GangSink * (1 - rise)));
        double over = Ease(Part(p.Ramp, 0, .12));
        Put("PL_RAMP_IN", cage.Move(F(LiftGeo.RampO + LiftGeo.RampGo * (1 - Part(p.Ramp, .12, 1))), 0, U(LiftGeo.RampX) - LiftGeo.RampSink * (1 - over)).Tip(p.Tilt * Math.Asin(LiftGeo.RampDown / LiftGeo.RampLen)));
        // the mini crane: the mast on its rails, a collar for each pair of arms and one for the boom
        At mast = cage.Move(F(p.Way + LiftGeo.Mast), 0, LiftGeo.FloorU);
        Put("PL_MAST_IN", mast);
        foreach (var (x, y, o) in h.Pads)
        {
            At on = mast.Move(0, -y, x + p.Up - LiftGeo.FloorX);
            if (y > 0) Put("PL_COLLAR_IN", on.Move(0, y, 0));
            const double root = .17;
            double back = root + LiftGeo.ArmIn, full = LiftGeo.Mast - o - LiftGeo.PadThick, to = back + (Math.Max(back, full) - back) * p.Grip;
            Put("PL_ARMO_IN", on.Move(root, 0, 0));
            Put("PL_ARMI_IN", on.Move(root + .02, 0, 0).Size(to - root - .02, 1, 1));
            Put("PL_PAD_IN", on.Move(to + LiftGeo.PadThick, 0, 0));
        }
        if (!h.Boom) return;
        At boom = mast.Move(0, 0, h.BoomX + p.Up - LiftGeo.FloorX);
        double tip = .17 + LiftGeo.BoomIn + (LiftGeo.Mast - .06 - .17 - LiftGeo.BoomIn) * p.Boom;
        Put("PL_COLLAR_IN", boom);
        Put("PL_BOOMO_IN", boom.Move(.17, 0, 0));
        Put("PL_BOOMI_IN", boom.Move(.19, 0, 0).Size(tip - .19 - .10, 1, 1));
        Put("PL_BOOMEND_IN", boom.Move(tip, 0, 0));
        At block = boom.Move(tip + .06, 0, -.34);
        Rope(block.P(-.05, 0, .10), block.P(-.05, 0, .30)); Rope(block.P(.05, 0, .10), block.P(.05, 0, .30));
        Put("PL_BLOCK_IN", block);
        double tight = Part(p.Boom, .96, 1);
        double3 eye = block.P(0, 0, -.13);
        foreach (var (x, y, o) in h.Slings)
        {
            double3 end = mast.P(LiftGeo.Mast - o, -y, x + p.Up - LiftGeo.FloorX), hang = eye + new double3((end.X - eye.X) * .06, (end.Y - eye.Y) * .06, -.26);
            Sling(eye, hang + (end - hang) * tight);
        }
    }
    /// <summary>A thin steel rope, whichever way it goes down.</summary>
    private static void Sling(double3 a, double3 b)
    {
        double3 d = a - b;
        if (d.Z > 0.02) Put("ROPE_IN", new At(b, new double3(.35, 0, 0), new double3(0, .35, 0), d));
    }

    private static readonly List<(double d, double3 p, double k)> _arcs = new();
    private static double Wall => Environment.TickCount64 / 1000.0;

    /// <summary>The nose's radius at a height over its lower edge.</summary>
    private static double NoseR(double z)
    {
        double[] zs = { 0, 5.3, 6.9, 8.5, 10.1, 11.7, 13.2, 14.6, 15.9, 17.1, 18.05 }, rs = { 4.5, 4.46, 4.34, 4.12, 3.80, 3.38, 2.86, 2.27, 1.60, .95, .42 };
        for (int i = 1; i < zs.Length; i++) if (z < zs[i]) return rs[i - 1] + (rs[i] - rs[i - 1]) * Math.Clamp((z - zs[i - 1]) / (zs[i] - zs[i - 1]), 0, 1);
        return 0.3;
    }

    private static void Arms(PlantWorks w)
    {
        foreach (PArm a in Map!.Arms)
        {
            PStation st = Map.Find(a.Station)!;
            At foot = At.Of(a.At.F, a.At.L, Floor, a.Deg);
            if (Off(foot.O) > WorkM * 0.6) continue;
            PSection? s = null; PJob? job = null;
            foreach (PJob j in w.Jobs) foreach (PSection q in j.Secs) if (q.Row == st.Row && q.Where == "hall" && q.At >= 0 && !q.Moving && w.Station(q, q.At) == st) { s = q; job = j; }
            if (st.Kind == "domejig") continue;                      // Domes moves these
            bool works = s is { P: > 0.02 and < 0.98 } && !PlantWorks.Skips(s, st.Kind);
            double t = w.Clock / 3 + a.At.F * 0.7 + a.At.L * 0.3, z = a.Lo;
            At on = At.Of(st.At.F, st.At.L, Floor + Seat, st.Turn);
            double3 seen = on.In(foot.O);
            double side = Math.Atan2(seen.Y, seen.X);
            if (!works) { Arm(foot, a.Mast ? a.Lo + 1 : z, foot.P(2.6, 0.4, (a.Mast ? a.Lo + 1 : z) + 2.2), a.Tool, false); continue; }
            double sweep = 0.30 * Math.Sin(t * 0.21), p = s!.P;
            if (a.Mast)
            {
                // up the hull with the work: a tile out of the rack beside the mast, onto the hull, back
                double c = t * 0.16 - Math.Floor(t * 0.16), out_ = Ease(Part(c, 0.05, 0.40)) - Ease(Part(c, 0.55, 0.92));
                bool nose = s!.Nose;
                z = Math.Clamp(a.Lo + (a.Hi - a.Lo) * (nose ? (st.Kind.EndsWith('2') ? 0.5 + 0.5 * p : 0.5 * p) : (st.Kind.EndsWith('2') ? 0.4 + 0.6 * p : 0.6 * p)), a.Lo, a.Hi);
                double hz = Math.Max(0.4, z - Seat - 0.3), hr = nose ? NoseR(hz) + 0.12 : 4.62, an = side - a.Side * 0.6 + sweep;
                double3 hull = on.P(hr * Math.Cos(an), hr * Math.Sin(an), hz), rack = foot.P(1.4, 2.6, z + 0.3);
                Arm(foot, z, rack + (hull - rack) * out_ + new double3(0, 0, 0.9 * Math.Sin(Math.PI * Math.Clamp(out_, 0, 1))) * 0.5, a.Tool, false);
                continue;
            }
            {
                double hz = st.Kind is "stack" or "stack2" ? Seam(job!, s!, w) : z - Seat - 0.5, hr = s!.Nose ? NoseR(hz) + 0.05 : 4.56, an = side - a.Side * 0.6 + sweep;
                Arm(foot, z, on.P(hr * Math.Cos(an), hr * Math.Sin(an), hz), a.Tool, Math.Sin(t * 0.8) > -0.55);
            }
        }
    }

    // ------------------------------------------------------------------ the domes
    private const double DomeT = 900, DomeZ = 1.35;
    private const int DomeSteps = 18;
    /// <summary>Where the crane over the domes' row is, 0: not told yet.</summary>
    private static double _domeCrane;

    /// <summary>A point of the dome's skin over its lower edge, b up the bow (0 the edge, 1.57 the top).</summary>
    private static (double r, double z) DomeSkin(double b) => (4.485 * Math.Cos(b), 2.35 * Math.Sin(b));

    /// <summary>
    /// Twelve petals make a dome. The cradle turns one petal on, one robot takes the next petal and holds it onto the ribs, the other welds the seam that has come
    /// round to it; the thirteenth to sixteenth step close the ring, then the hall's crane takes the dome to the store. The three cradles are a third apart, so
    /// that the one crane serves them.
    /// </summary>
    private static void Domes(PlantWorks w)
    {
        var jigs = Map!.Stations.Where(s => s.Kind == "domejig").OrderByDescending(s => s.At.F).ToList();
        PStation? store = Map.Stations.Find(s => s.Kind == "domes");
        if (jigs.Count == 0 || store == null) return;
        for (int n = 0; n < jigs.Count; n++)
        {
            PStation st = jigs[n];
            At on = At.Of(st.At.F, st.At.L, Floor, st.Turn);
            double turn = w.Clock / DomeT + n / (double)jigs.Count, at = turn - Math.Floor(turn);
            double next = jigs[(n - 1 + jigs.Count) % jigs.Count].At.F;                                 // whose turn it is after this one
            // the crane: over this cradle, to the store with the dome, back to the next
            if (at < 1.0 / jigs.Count)
            {
                double go = Ease(Part(at, 0.030, 0.075)), back = Ease(Part(at, 0.110, 1.0 / jigs.Count - 0.02));
                _domeCrane = st.At.F + (store.At.F - st.At.F) * go + (next - store.At.F) * back;
            }
            if (Off(on.O) > WorkM * 0.6) continue;
            double step = Math.Max(0, (at - 0.10) / 0.90 * DomeSteps);
            int k = Math.Min(DomeSteps - 1, (int)step);
            double c = at < 0.10 ? 0 : step - k, table = (k - 1 + Ease(Part(c, 0, 0.13))) * Math.PI / 6;
            if (at < 0.10) table = -Math.PI / 6;
            At rim = on.Turn(table);
            bool near = Off(on.O) < FineM;
            Put("DOMEJIG_IN", rim.Move(0, 0, 0));
            if (at < 0.10)
            {
                // finished: up, along the row, down onto the others
                double up = Ease(Part(at, 0.008, 0.030)) - Ease(Part(at, 0.075, 0.095));
                double low = DomeZ + (0.5 + 3 * 0.55 - DomeZ) * Ease(Part(at, 0.075, 0.095)), z = Floor + low + (6.6 - low) * up;
                At d = new(new double3(_domeCrane, st.At.L, z), rim.X, rim.Y, rim.Z);
                Put("DOME_IN", d);
                double3 hook = new(_domeCrane, st.At.L, z + 4.6);
                Put("HOOK_IN", new At(hook, At.Home.X, At.Home.Y, At.Home.Z).Size(.45, .45, .45));
                Rope(hook + new double3(0, 0, 0.5), new double3(hook.X, hook.Y, 14.4));
                for (int i = 0; i < 4; i++) { var (sr, sz) = DomeSkin(0.55); Rope(d.P(sr * Math.Cos(i * Math.PI / 2 + 0.785), sr * Math.Sin(i * Math.PI / 2 + 0.785), sz), hook); }
            }
            else if (k == DomeSteps - 1) Put("DOME_IN", rim.Move(0, 0, DomeZ));
            var arms = Map.Arms.Where(a => a.Station == st.Id).ToList();
            At? held = null; double3 grab = default; double hold = 0;
            // the petals: number m stands 30 deg further back than the one before it
            for (int m = 0; m < 12 && m <= k && at >= 0.10 && k < DomeSteps - 1; m++)
            {
                At g = rim.Move(0, 0, DomeZ).Turn((135 - 30 * m) * Deg);
                if (m == k && arms.Count > 0)
                {
                    // taken from beside the robot
                    double get = Ease(Part(c, 0.32, 0.56));
                    PArm a = arms[0];
                    At foot = At.Of(a.At.F, a.At.L, Floor, a.Deg);
                    var (gr, gz) = DomeSkin(0.52);
                    double3 to = g.P(gr, 0, gz), from = foot.P(1.5, 2.9, 2.35);
                    double3 way = (from - to) * (1 - get) + new double3(0, 0, 0.55 * Math.Sin(Math.PI * get)) - on.X * 0;
                    g = new At(g.O + way, g.X, g.Y, g.Z);
                    grab = g.P(gr + 0.04, 0, gz + 0.06);
                    held = g; hold = c;
                }
                Put("DGORE_IN", g);
                // welded: it has been at the other robot's place
                if (near && (m > 0 ? k - m > 4 || k - m == 4 && c > 0.9 : k > 16 || k == 16 && c > 0.9)) Put("DSEAM_IN", g);
            }
            for (int i = 0; i < arms.Count; i++)
            {
                PArm a = arms[i];
                At foot = At.Of(a.At.F, a.At.L, Floor, a.Deg);
                double3 rest = foot.P(2.5, 0.5, a.Lo + 2.3);
                if (i == 0)
                {
                    // to the petal, with it onto the ribs, back
                    double take = Ease(Part(hold, 0.14, 0.30)) - Ease(Part(hold, 0.72, 0.92));
                    Arm(foot, a.Lo, held == null ? rest : rest + (grab - rest) * take, "grip", false);
                    continue;
                }
                bool weld = at >= 0.10 && k is >= 5 and <= 16;
                double run = Part(c, 0.20, 0.92), b = 0.03 + 1.12 * run, reach = weld ? Ease(Part(c, 0.12, 0.20)) - Ease(Part(c, 0.92, 1)) : 0;
                var (r, h) = DomeSkin(b);
                double3 seam = on.P(0, (r + 0.02) * -1, DomeZ + h + 0.02);
                Arm(foot, a.Lo, rest + (seam - rest) * reach, a.Tool, weld && c is > 0.20 and < 0.92);
            }
        }
    }

    private static double Seam(PJob j, PSection s, PlantWorks w)
    {
        Look k = LookOf(w, j, s);
        int n = (int)Math.Max(1, Math.Floor(k.Rings));
        return Kinds.TryGetValue(KindOf(j), out Craft3? c) && c.Welds.TryGetValue(s.Code.Split(':')[0], out double[]? at) && n < at.Length ? at[n] : n * 1.83;
    }

    // ------------------------------------------------------------------ the bay
    /// <summary>The lower edge of a stack in the Gigabay over the floor, and its place and heading.</summary>
    private static At Stack(PJob j, out double hook)
    {
        PlantMap m = Map!;
        double cell = m.Cells[Math.Max(0, j.Home)], z = Hang, f = m.CellF, l = cell, deg = -Math.PI / 2;
        string kind = KindOf(j);
        double H(int i) => i >= 0 && i < j.Secs.Count && Kinds.TryGetValue(kind, out Craft3? c) && c.Secs.TryGetValue(j.Secs[i].Code.Split(':')[0], out var q) ? q.h : 5.5;
        switch (j.Bay)
        {
            case "lower": z = Hang + (Cart + H(j.Stacked) - Hang) * Ease(j.P); break;
            case "weld": z = Cart; break;                                 // the new section is part of the stack already
            case "raise": z = Cart + (Hang - Cart) * Ease(j.P); break;
            case "take": z = Cart + (Hang - Cart) * Ease(Part(j.P, 0.35, 1)); break;          // the hook comes down to it first
        }
        hook = z;
        return At.Of(f, l, z, deg);
    }

    /// <summary>What is left of the way between where a stored vehicle is sent and where it is drawn, in the site's own frame (GroundHold.Shift).</summary>
    public static Func<string, double3> ShiftOf = _ => default;
    public static double TallOf(int kind) => Kinds.TryGetValue(KindOf(new PJob { Kind = kind }), out Craft3? c) ? kind == 0 ? 67.45 : c.Nose + 19 : 51.3;
    /// <summary>What is hung on a vehicle once it stands on its stand: a booster's grid fins, a ship's after flaps, a lander's legs.</summary>
    private static List<List<Ref>> Hung(Craft3 c, int kind)
    {
        if (!_hung.TryGetValue(kind, out var l))
            _hung[kind] = l = c.Refs.Where(r => r.Part.Contains("_AFT_") || r.Part is "KJV3_BOOSTER_GRIDFIN" or "KJHLS_LEG").GroupBy(r => (r.Part, r.N)).OrderBy(g => g.Key.N).ThenBy(g => g.Key.Part).Select(g => g.ToList()).ToList();
        return l;
    }
    private static readonly Dictionary<int, List<List<Ref>>> _hung = new();
    public static int PiecesOf(int kind) => Kinds.TryGetValue(KindOf(new PJob { Kind = kind }), out Craft3? c) ? Hung(c, kind).Count : 0;

    private static void Bay(PlantWorks w, PJob j, bool fine)
    {
        if (j.Home < 0 && j.Slot < 0 || !Kinds.TryGetValue(KindOf(j), out Craft3? c)) return;
        if (j.Swap.Count > 0) { Changer(w, j, c); return; }
        if (j.Lift) { Lifter(w, j); return; }
        if (j.Real.Length > 0) { Loader(w, j); return; }                    // the real ship stands there itself
        if (j.Stacked == 0 && j.Bay is not "take" || j.Bay == "gone") return;
        bool done = j.Stacked >= j.Secs.Count && j.Bay is not ("wait" or "in" or "lower" or "weld" or "raise");
        At a;
        if (done) { PHung q = w.PoseOf(j); a = At.Of(q.F, q.L, q.Z, q.Head); } else a = Stack(j, out _).Move(0, 0, Floor);
        // the lowest section in it gives the height all the others count from
        int low = j.Bay == "take" ? 0 : Math.Max(0, j.Stacked - 1);
        At stage = a.Move(0, 0, -Low(c, j.Secs[low]));
        for (int i = 0; i <= low; i++) { PSection s = j.Secs[i]; Dressed(w, j, s, stage.Move(0, 0, Low(c, s)), fine); }
        if (!done) return;
        FL at = j.Slot >= 0 ? Map!.Slots[j.Slot] : new FL(Map!.CellF, Map.Cells[j.Home]);
        At foot = At.Of(at.F, at.L, Floor);
        // its fins, flaps or legs
        var hung = Hung(c, j.Kind);
        double g = j.Bay == "fins" ? j.P * hung.Count : j.Bay is "free" or "hook" or "lift" or "carry" or "down" ? 0 : hung.Count;
        for (int i = 0; i < hung.Count; i++)
        {
            if (g >= i + 1 - 1e-6) { foreach (Ref r in hung[i]) if (fine || !Small(r)) Put(r, stage); continue; }
            if (j.Bay != "fins") continue;
            double t = Math.Clamp(g - i, 0, 1);
            if (!j.Booster) { if (i == (int)g) Lifted(hung[i], t, stage, fine); continue; }
            PHung now = w.FinPose(j, i, t), to = w.FinPlace(j, i);
            At fin = new(stage.O + new double3(now.F - to.F, now.L - to.L, now.Z - to.Z), stage.X, stage.Y, stage.Z);
            foreach (Ref r in hung[i]) Put(r, fin);
            PHung rest = w.FinPose(j, i, 0);
            if (t < 0.12) Put("PALLET_IN", At.Of(rest.F, rest.L, Floor));
            if (t is > 0 and < 0.93) for (int k = 0; k < 4; k++) Rope(new double3(now.F + (k < 2 ? -1.3 : 1.3), now.L + (k % 2 == 0 ? -1.3 : 1.3), now.Z + 0.2), new double3(now.F, now.L, now.Z + PlantWorks.FinHook - 0.3));
        }
        Loader(w, j);
    }

    /// <summary>A flap or a leg on the lift truck: from the aisle round the stand to its side, up, in to the hull.</summary>
    private static void Lifted(List<Ref> piece, double t, in At stage, bool fine)
    {
        Ref first = piece[0];
        bool flap = first.Part.Contains("_AFT_");
        double want = Math.Atan2(first.T[11], first.T[7]), aisle = Math.Atan2(double3.Dot(new double3(1, 0, 0), stage.Y), double3.Dot(new double3(1, 0, 0), stage.X)), mid = flap ? 6.1 : 5.4, off = flap ? 0.95 : 2.2;
        double back = 1 - Ease(Part(t, 0.90, 1)), go = Math.Min(Part(t, 0, 0.34), Part(back, 0, 1)), r, th;
        double round = Math.IEEERemainder(want - aisle, 2 * Math.PI);
        const double ring = 9.4;
        r = go < 0.35 ? 17 + (ring - 17) * Ease(go / 0.35) : go < 0.8 ? ring : ring + (mid + off - ring) * Ease((go - 0.8) / 0.2);
        th = aisle + round * Ease(Part(go, 0.35, 0.8));
        double up = Ease(Part(t, 0.36, 0.60)) - Ease(Part(t, 0.84, 0.90)), into = Ease(Part(t, 0.60, 0.70)) - Ease(Part(t, 0.80, 0.84));
        if (t is > 0.36 and < 0.90) r = mid + off * (1 - into);
        // where the truck is: along the ring's tangent, a little outside of what it carries
        At around = new At(new double3(stage.O.X, stage.O.Y, Floor), stage.X, stage.Y, stage.Z).Turn(th);
        At car = around.Move(r + 0.6, 0, 0).Turn(Math.PI / 2);
        double foot = flap ? -0.09 : -0.16, high = stage.O.Z + foot - Floor, h = 0.5 + (high - 0.85 - 0.5) * up;
        Shade(car, 2.4, 1.7);
        Put("ENGLIFT_IN", car);
        for (int k = 0; k < 4; k++) Put("SCISSOR_IN", car.Move(0, 0, 0.57 + h / 4 * k).Size(1, 1, h / 4));
        Put("PALLET_IN", car.Move(0, 0, 0.57 + h));
        At piece0 = stage;
        if (t < 0.80)
        {
            double drop = 0.57 + h + 0.28 - high;
            piece0 = new At(stage.O, stage.X, stage.Y, stage.Z).Turn(th - want);
            double3 dir = around.X;
            piece0 = new At(piece0.O + dir * (r - mid) + new double3(0, 0, drop), piece0.X, piece0.Y, piece0.Z);
        }
        foreach (Ref q in piece) if (fine || !Small(q)) Put(q, piece0);
    }

    /// <summary>The hoist and the two welders of every stacking cell.</summary>
    private static void Cells(PlantWorks? w, bool fine)
    {
        for (int i = 0; i < Map!.Cells.Length; i++)
        {
            double l = Map.Cells[i], aside = w != null && i < w.Aside.Length ? w.Aside[i] : 0, z = PlantWorks.HookTop, hang = 0;
            At cell = At.Of(Map.CellF, l, Floor);
            PJob? j = w?.Jobs.Find(q => q.Cell == i);
            At? load = null;
            Craft3? c = null;
            if (j != null && Kinds.TryGetValue(KindOf(j), out c) && (j.Stacked > 0 || j.Bay == "take") && j.Bay is not ("hook" or "lift" or "carry"))
            {
                PHung q = w!.PoseOf(j);
                int low = j.Bay == "take" ? 0 : Math.Max(0, j.Stacked - 1);
                At a = j.Bay == "free" ? At.Of(q.F, q.L, q.Z, q.Head) : Stack(j, out _).Move(0, 0, Floor), stage = a.Move(0, 0, -Low(c, j.Secs[low]));
                double top = j.Secs[0].Nose ? c.Nose + 19 : 67.45, on = stage.O.Z + top + 2.2;
                hang = j.Secs[0].Nose ? c.Nose + 1.2 : top - 0.6;
                double held = j.Bay == "take" ? Ease(Part(j.P, 0, 0.30)) : j.Bay == "free" ? 1 - Ease(Part(j.P, 0.35, 1)) : 1;
                z = Math.Min(z, on) + (PlantWorks.HookTop - Math.Min(z, on)) * (1 - held);
                if (j.Bay == "take" ? j.P >= 0.30 : j.Bay != "free" || j.P < 0.35) load = stage;
            }
            Crane("HOIST_IN", 20.05, 1, 92.2, Map.CellF, l - aside, z, load, hang);
            for (int k = -1; k <= 1; k += 2)
            {
                At foot = cell.Move(0, 8.0 * k, 0).Turn(-k * Math.PI / 2);
                Put("MAST_IN", foot);
                if (!fine) continue;
                bool on = j is { Bay: "weld", P: > 0.03 and < 0.97 } && c != null;
                double seam = on && c!.Secs.TryGetValue(j!.Secs[Math.Max(0, j.Stacked - 1)].Code.Split(':')[0], out var q) ? Floor + Cart + q.h : 5, zc = Math.Clamp(seam - 0.8, 1.6, 8.2), t = w?.Clock ?? 0, an = k * Math.PI / 2 + (on ? 1.1 * Math.Sin(t * 0.05 + k) : 0);
                Arm(foot, on ? zc : 2.0, on ? cell.P(4.58 * Math.Cos(an), 4.58 * Math.Sin(an), 0) + new double3(0, 0, seam - Floor) : foot.P(1.9, 1.2, 4.0), "", on && Math.Sin(t * 0.6 + k) > -0.7);
            }
        }
    }

    /// <summary>The big crane of each hall, with what hangs from it.</summary>
    private static void Bridges(PlantWorks? w)
    {
        for (int h = 0; h < 2; h++)
        {
            PBridge b = w?.Bridges[h] ?? new PBridge { F = h == 0 ? 2 : -53, L = -152 };
            double f = b.F, l = b.L, z = b.Z, hang = 0;
            At? load = null;
            bool beam = true;
            void Holds(int kind, in PHung q, double3 off)
            {
                if (!Kinds.TryGetValue(KindOf(new PJob { Kind = kind }), out Craft3? c)) return;
                load = At.Of(q.F + off.X, q.L + off.Y, q.Z + off.Z, q.Head); hang = kind == 0 ? 66.85 : c.Nose + 1.2;
                f += off.X; l += off.Y; z += off.Z;
            }
            if (w?.Jobs.Find(j => j.Slot >= 0 && j.Hall == h && (j.Bay is "hook" or "lift" or "carry" or "down" || j.Bay == "fins" && j.Booster || PlantWorks.Loading(j))) is { } j)
            {
                if (j.Bay is "fins" || PlantWorks.Loading(j)) beam = false;
                else if (j.Bay != "hook" || j.P > 0) Holds(j.Kind, w.PoseOf(j), default);
            }
            else if (w?.Moves.Find(m => m.Hall == h && m.Stage != "wait") is { } m && (m.Hangs || m.P > 0)) Holds(m.Kind, w.PoseOf(m), m.Hangs ? ShiftOf(m.Vehicle) : default);
            Crane("BRIDGE_IN", h == 0 ? 2.2 : -54.0, h == 0 ? 29.3 / 28.4 : 26.9 / 28.4, 98.5, f, l, z, load, hang, beam);
        }
    }

    /// <summary>A section's lower edge over the stage's.</summary>
    private static double Low(Craft3 c, PSection s) => s.Nose ? c.Nose : c.Secs.TryGetValue(s.Code.Split(':')[0], out var q) ? q.z : 0;

    /// <summary>An engine of the real vehicle in a place is changed: the lift comes from that place's aisle. The real one is out of sight while the lift has it (EngineBook.Veil).</summary>
    private static void Changer(PlantWorks w, PJob j, Craft3 c)
    {
        int n = PlantWorks.At(j);
        if (n < 0 || n >= c.Engines.Count) return;
        PHung q = w.PoseOf(j);
        double3 off = ShiftOf(j.Real);
        At stage = At.Of(q.F + off.X, q.L + off.Y, q.Z + off.Z, q.Head).Move(0, 0, -Low(c, j.Secs[^1]));
        At foot = At.Of(q.F + off.X, q.L + off.Y, Floor, PlantWorks.Side(Map!, j.Slot) > 0 ? 0 : Math.PI);
        bool in_ = j.Bay == "ein";
        Engine(c, n, in_ ? j.P : 1 - j.P, foot, stage, in_ ? j.New > 0 ? j.New : -1 : Math.Max(0, NumberAt(j.Name, n)));
    }
    /// <summary>The number of an engine of ours, 0 not known.</summary>
    public static Func<string, int, int> NumberAt = (_, _) => 0;
    /// <summary>Where the engines of a kind stand across the hull, in the order of their places: for the picture of them.</summary>
    public static (double Y, double Z, bool Vac)[] Layout(int kind) => Load() && Kinds.TryGetValue(KindOf(new PJob { Kind = kind }), out Craft3? c) ? c.Engines.Select(e => (e.at[1], e.at[2], IsVac(e.pieces))).ToArray() : Array.Empty<(double, double, bool)>();

    /// <summary>The next engine rides in on the truck and up into its place.</summary>
    private static void Engine(Craft3 c, int n, double t, in At foot, in At stage, int no)
    {
        var (pieces, at) = c.Engines[n];
        double3 to = stage.P(at[1], at[2], 0);                            // under its place, on the floor
        double3 from = foot.P(12.5, 0, 0), gate = foot.P(3.0, 0, 0);       // from the aisle, in between two legs of the stand
        double go = Ease(Part(t, 0, 0.35)) - Ease(Part(t, 0.86, 1)), up = Ease(Part(t, 0.35, 0.68)) - Ease(Part(t, 0.74, 0.88));
        double way = go * 1.4, near = Math.Min(1, way), last = Math.Max(0, (way - 1) / 0.4);
        double3 p = new(from.X + (gate.X - from.X) * near + (to.X - gate.X) * last, from.Y + (gate.Y - from.Y) * near + (to.Y - gate.Y) * last, Floor);
        bool vac = pieces.Exists(r => r.Part.Contains("VAC"));
        double bell = vac ? 1.44 : 2.83, place = stage.O.Z + at[0], high = Math.Max(0.5, place - bell - 0.34 - 0.57 - Floor), h = 0.45 + (high - 0.45) * up;
        At car = At.Of(p.X, p.Y, Floor);
        Put("ENGLIFT_IN", car);
        for (int k = 0; k < 4; k++) Put("SCISSOR_IN", car.Move(0, 0, 0.57 + h / 4 * k).Size(1, 1, h / 4));
        Put("ENGCRADLE_IN", car.Move(0, 0, 0.57 + h));
        bool held = t < 0.72;
        double drop = held ? place - (Floor + 0.57 + h + 0.34 + bell) : 0;
        At e = held ? new At(stage.O + new double3(p.X - to.X, p.Y - to.Y, -drop), stage.X, stage.Y, stage.Z) : stage;
        if (no < 0 || !held) { Shade(car, 2.1, 1.5); return; }       // none is in the store: the lift waits empty; or the real one is in
        foreach (Ref r in pieces) Put(r, e);
        if (no > 0) Number(no, vac, e, at);
        Shade(car, 2.1, 1.5);
    }

    /// <summary>A crane of the Gigabay over a place, its hook at a height, slings down to the load. mid: the middle of its girders along f.</summary>
    private static void Crane(string girder, double mid, double wide, double rail, double f, double l, double hook, At? load, double hang, bool frame = true)
    {
        Put(girder, At.Of(mid, l, rail).Size(wide, 1, 1));
        double on = girder == "HOIST_IN" ? f : Math.Clamp(f, mid - 26 * wide, mid + 26 * wide);
        Put("TROLLEY_IN", At.Of(on, l, rail + 2.35));
        double z = Math.Min(hook, 88);
        Put("HOOK_IN", At.Of(f, l, z + 1.2));
        for (int i = 0; i < 4; i++) Rope(new double3(f + (i < 2 ? -.18 : .18), l + (i % 2 == 0 ? -.4 : .4), z + 2.7), new double3(on + (i < 2 ? -.18 : .18), l + (i % 2 == 0 ? -.4 : .4), rail + 2.9));
        if (load is not { } a) { if (frame) Put("LIFTBEAM_IN", At.Of(f, l, z, PlantWorks.Facing)); return; }
        At beam = a.Move(0, 0, 0);
        double top = z;
        Put("LIFTBEAM_IN", new At(new double3(f, l, top), beam.X, beam.Y, beam.Z));
        foreach (int k in new[] { -1, 1 }) { double3 e = beam.P(4.8 * k, 0, 0); Rope(new double3(e.X, e.Y, a.O.Z + hang), new double3(e.X, e.Y, top)); Put("LIFTLUG_IN", new At(new double3(e.X, e.Y, a.O.Z + hang), beam.X * k, beam.Y * k, beam.Z)); }
    }

    private static void Rope(double3 a, double3 b)
    {
        double3 d = b - a;
        if (d.Z > 0.05) Put("ROPE_IN", new At(a, At.Home.X, At.Home.Y, d));
    }

    // ------------------------------------------------------------------ every frame
    private static readonly double[] Rows = { 41.9, 7.3, -12.1, -46.5 };
    private static readonly string[] Plain = { "GROUND", "FAC_OUT", "OFFICES", "GARAGE", "SMALL" };
    private static bool _failed, _heights;

    public static void Draw(IViewport viewport, Celestial c, int frame, PlantWorks? w)
    {
        if (_failed || !Load() || !GroundSite.Ready(out _)) return;
        try
        {
            Camera cam = viewport.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            Pt o = ToSite(0, 0);
            GroundSite.Axes(o.E, o.N, Turned, out double3 u, out double3 f, out double3 l);
            _u = u.Transform(c2e); _f = f.Transform(c2e); _l = l.Transform(c2e);
            _o = GroundSite.Point(o.E, o.N, 0).Transform(c2e) + cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
            _eye = new double3(-double3.Dot(_o, _f), -double3.Dot(_o, _l), -double3.Dot(_o, _u));
            _vp = viewport; _frame = frame;
            double3 mid = new(80, -60, 0);
            double off = (_eye - mid).Length();
            if (off > Far) return;
            if (!_heights && off < 3000) Heights(c);
            Things(w, off);
        }
        catch (Exception ex) { _failed = true; Log.Error("plant: drawing it failed, left out", ex); }
    }

    /// <summary>All of it, in the site's own frame.</summary>
    private static void Things(PlantWorks? w, double off)
    {
            _arcs.Clear();
            At home = At.Home;
            At mb1 = At.Of(-30.6, -14.3, 0), mb2 = At.Of(20.4, 72.6, 0, -Math.PI / 2), gb = At.Of(-24.7, -129.8, 0, -Math.PI / 2);
            foreach (string s in Plain) Put(s, home);
            Put("MEGA_OUT", mb1); Put("MEGA_OUT", mb2); Put("GIGA_OUT", gb);
            Put("NEST", At.Of(-57.9, -13.7, 0, Math.PI)); Put("TENT", At.Of(-222.2, -113, 0));
            for (int i = 0; i < 8; i++)
            {
                foreach (At m in new[] { mb1, mb2 }) Put("MEGA_DOOR", m.Move(38.1 / 2 - .5 - .17 * i, 0, 82.0 + 6 - 82.0 / 8));
                foreach (int e in new[] { -1, 1 }) foreach (double q in new[] { -28.3, 23.6 }) Put("GIGA_DOOR", (e > 0 ? gb : gb.Turn(Math.PI)).Move(67 - .5 - .18 * i, q * e, 85.0 + 5 - 85.0 / 8));
            }
            if (off > RoomM) return;
            Put("FAC_IN_IN", home); Put("GIGA_IN_IN", gb); Put("MEGA_IN_IN", mb1); Put("MEGA_IN_IN", mb2);
            Giga(gb, w);
            if (off < 1500) { Mega(mb1, false); Mega(mb2, true); }
            bool close = Off(new double3(0, -120, 15)) < FineM;
            Cells(w, close); Bridges(w);
            if (w == null) return;
            foreach (PJob j in w.Jobs) Bay(w, j, close);
            foreach (PProp p in Map!.Props)
            {
                if (p.Piece == "domejig") continue;                    // Domes turns it
                At a = At.Of(p.At.F, p.At.L, p.Z, p.Deg);
                if (Off(a.O) > (p.Piece is "bench" or "toolchest" or "desk" or "welder" or "gasrack" or "reel" or "crates" or "fence" ? 150 : p.Piece is "shelf" or "pallet" or "tilerack" or "coil" or "stairs" or "forklift" or "cabinet" or "lift" ? 230 : WorkM)) continue;
                Put(p.Piece.ToUpperInvariant() + "_IN", p.Lie ? At.Of(p.At.F, p.At.L, p.Z).Tip(Math.PI / 2) : a.Size(p.Kx, p.Ky, p.Kz));
            }
            foreach (PJob j in w.Jobs)
                foreach (PSection s in j.Secs)
                {
                    if (w.CartAt(j, s) is not { } at) continue;
                    double turn = !s.Nose ? -Math.PI / 2 : s.Where == "hall" ? Math.PI / 2 : Map!.NoseHead(at, Map.Cells[Math.Max(0, j.Home)]);
                    At cart = At.Of(at.F, at.L, Floor, turn);
                    double d = Off(cart.O);
                    if (d > WorkM * 1.6) continue;
                    Put("CART_IN", cart);
                    if (d < 300) Shade(cart, 6.3, 5.0);
                    bool gone = s.Where == "back" || s.Where == "bay" && (j.Stacked > j.Secs.IndexOf(s) || j.Bay == "take" && j.P > 0.35);
                    if (!gone && !(j.Bay == "take" && s.Nose && s.Where == "bay")) Dressed(w, j, s, cart.Move(0, 0, Seat), d < FineM);
                }
            Store(w);
            Arms(w);
            Domes(w);
            for (int k = 0; k < 6; k++)
            {
                double l0 = new[] { -130.7, -97.6, -64.5, -31.4, 1.7, 34.8 }[k], x = w.Clock / 3 * 0.35 + k * 61;
                Put("HALLCRANE_IN", At.Of(k == 2 && _domeCrane > 0 ? _domeCrane : 105 + 230 * (0.5 - 0.5 * Math.Cos(x / 40)), l0, 13.0));
            }
            if (Tap != null) return;
            // the light of the welding, the nearest ones
            _arcs.Sort((a, b) => a.d.CompareTo(b.d));
            for (int i = 0; i < _arcs.Count && i < 5 && _arcs[i].d < 160; i++)
            {
                double3 p = _arcs[i].p, e = _o + _f * p.X + _l * p.Y + _u * p.Z;
                Program.LightSystem.CreateLightInstance(Light.CreatePointLight(e, 13f, new float3(0.62f, 0.78f, 1.0f), (float)(55 * _arcs[i].k * _arcs[i].k), ELightFlags.None), _vp);
            }
    }

    /// <summary>The Gigabay's other places: the turntables no cart reaches, the stands, the floors round them.</summary>
    private static void Giga(in At gb, PlantWorks? w)
    {
        if (Off(gb.O) > 1500) return;
        for (int r = 0; r < Rows.Length; r++)
            for (int i = 0; i < 6; i++)
            {
                At m = gb.Move(134.0 / 6 * (i - 2.5), Rows[r], 0);
                bool cell = false;
                foreach (double q in Map!.Cells) if (r == 0 && Math.Abs(m.O.Y - q) < 1) cell = true;
                if (r == 0) { if (!cell) { Put("TABLE_IN", m); Put("RING_IN", m); } }
                else { Put("STAND_IN", m.Move(0, 0, 0.1)); if (r > 1 && w?.Jobs.Exists(j => j.Swap.Count > 0 && j.Slot >= 0 && Math.Abs(Map.Slots[j.Slot].F - m.O.X) < 3 && Math.Abs(Map.Slots[j.Slot].L - m.O.Y) < 3) != true) Put("STANDDECK_IN", m.Move(0, 0, 0.1)); }          // the first hall's stay open below: the engines go in there. The steps along the row, not into the aisle: a transporter passes 0.6 m from them there
                At d = r is 1 or 3 ? m.Turn(Math.PI) : m;                   // the storeys are open to their aisle
                for (int k = 0; k < 8; k++) Put(cell ? "GIGA_FLOORS_IN" : $"GIGA_FLOOR{r}_IN", d.Move(0, 0, 14.7 + 8.54 * k));
                // what the welders of each platform need, only where one sees it
                for (int k = 0; k < 8; k++)
                {
                    double z = 14.72 + 8.54 * k;
                    if (Off(m.O + new double3(0, 0, z)) > 75) continue;
                    int q = (r * 5 + i * 3 + k * 7) % 6;
                    Put(q % 3 == 0 ? "WELDER_IN" : "TOOLCHEST_IN", d.Move(9.6, 5.2 - q, z).Turn(Math.PI));
                    Put(q % 2 == 0 ? "CRATES_IN" : "TOOLCHEST_IN", d.Move(-9.7, 3.0 + q * 0.6, z));
                    if (q > 2) Put("GASRACK_IN", d.Move(-9.4, -1.6, z));
                    if (q < 2) Put("CABINET_IN", d.Move(9.8, 0.6, z).Turn(Math.PI));
                }
            }
    }

    private static readonly (double x, double y)[] MegaCells = { (9.0, 17.6), (9.0, -17.6), (-9.2, 17.6), (-9.2, 0.0), (-9.2, -17.6) };
    private static void Mega(in At b, bool ship)
    {
        for (int i = 0; i < MegaCells.Length; i++)
        {
            var (x, y) = MegaCells[i];
            At m = b.Move(x, y, 0);
            if (i < 2 && (!ship || i == 1)) { Put("TABLE_IN", m); Put("RING_IN", m); Put("ROB_TOWER_IN", m.Move(x - 8.4 - x, y * .86 - y, .1).Turn(Math.Atan2(y * .14, 8.4))); }
            else Put("STAND_IN", m.Move(0, 0, .1));
        }
        if (Off(b.O) < 200)
            foreach (int e in new[] { -1, 1 })
                for (int i = 0; i < 6; i++) Put(new[] { "SHELF_IN", "TOOLCHEST_IN", "GASRACK_IN", "CABINET_IN", "BENCH_IN", "CRATES_IN" }[(i + (e > 0 ? 0 : 3)) % 6], b.Move(-14.5 + 5.6 * i, 24.0 * e, .1).Turn((i + (e > 0 ? 0 : 3)) % 6 is 0 or 4 ? (e > 0 ? Math.PI : 0) : -e * Math.PI / 2));
        Put("CRANE_IN", b.Move(0, 17.6, 85)); Put("TROLLEY_IN", b.Move(9, 17.6, 87.35));
        Put("CRANE_IN", b.Move(0, -8, 85)); Put("TROLLEY_IN", b.Move(-4, -8, 87.35));
    }

    /// <summary>How the ground lies under the site, once in the log: whether anything of it comes through the floors.</summary>
    private static void Heights(Celestial c)
    {
        _heights = true;
        double lo = 1e9, hi = -1e9;
        string at = "";
        for (double f = -240; f <= 400; f += 40)
            for (double l = -230; l <= 100; l += 30)
            {
                Pt p = ToSite(f, l);
                double3 d = GroundSite.Point(p.E, p.N, 0).Normalized();
                double h = c.MeanRadius + c.GetTerrainHeightFromDirCcf(d) - GroundSite.Radius;
                if (h < lo) lo = h;
                if (h > hi) { hi = h; at = $"f {f:0} l {l:0}"; }
            }
        Log.Info($"plant: the ground under the site lies {lo:0.00} to {hi:0.00} m against its floor (highest at {at})");
    }
}
