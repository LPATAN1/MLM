using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using BepuPhysics;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The buildings are solid (user 12-23: "los optimus atraviesan la mayoría de suelos y paredes de construcciones"): until now only a closed habitat had
/// walls, everything else was drawn only. Each finished piece of a site is drawn into a grid of 0.1 m columns, 64 heights of 0.1 m each, from the points
/// on its own model's surface (Data/solids.bin, tools/hls/build_solids.py): what is seen is what stops. From it: walls (anything between knee and head
/// height), floors (flat, wide, with head room, up to MaxFloor over the ground - stepped up onto), and the robots' map (Nav).
/// The bodies are held before each physics step, as the habitat's and the HLS's walls hold them. A robot working by itself is let through the last metre
/// to its spot (its work is on the machine), and when it is really stuck: a job never stops for this.
/// </summary>
internal static class Solids
{
    public const double Cell = 0.1, Z0 = -0.3, StepUp = 0.45, Tall = 1.55, BodyR = 0.24, MaxFloor = 0.65, RobotKH = 0.69;

    public sealed class Grid
    {
        public double X0, Y0;
        public int Nx, Ny;
        public ulong[] Bits = Array.Empty<ulong>();
        public float[] Floor = Array.Empty<float>();       // NaN: none
        public float[] Base = Array.Empty<float>();        // the ground's height in the site's frame (a site without a pad follows the terrain)
        public bool[] Wide = Array.Empty<bool>();          // a robot's middle cannot be here (walking on the floor or the ground)
        public long Key;

        public int I(double x) => (int)Math.Floor((x - X0) / Cell);
        public int J(double y) => (int)Math.Floor((y - Y0) / Cell);
        public bool In(int i, int j) => i >= 0 && j >= 0 && i < Nx && j < Ny;
        public bool WideAt(double x, double y) { int i = I(x), j = J(y); return In(i, j) && Wide[j * Nx + i]; }
        /// <summary>The highest floor under the feet's middle, or NaN.</summary>
        public double FloorAt(double x, double y, double feet)
        {
            int i = I(x), j = J(y);
            double best = double.NaN;
            for (int b = -1; b <= 1; b++)
                for (int a = -1; a <= 1; a++)
                    if (In(i + a, j + b) && Floor[(j + b) * Nx + i + a] is var f && !float.IsNaN(f) && f <= feet + StepUp && !(f <= best)) best = f;
            return best;
        }

        public static ulong Band(double lo, double hi)
        {
            int a = Math.Clamp((int)Math.Ceiling((lo - Z0) / Cell), 0, 64), b = Math.Clamp((int)Math.Floor((hi - Z0) / Cell), 0, 64);
            if (b <= a) return 0;
            ulong top = b >= 64 ? ulong.MaxValue : (1UL << b) - 1;
            return top & ~((1UL << a) - 1);
        }

        /// <summary>The nearest solid to a body there: false if it stands free. How far in, and the way out.</summary>
        public bool Hit(double x, double y, double feet, out double depth, out double nx, out double ny)
        {
            ulong band = Band(feet + StepUp, feet + Tall);
            int i0 = I(x - BodyR), i1 = I(x + BodyR), j0 = J(y - BodyR), j1 = J(y + BodyR);
            double best = BodyR * BodyR;
            depth = nx = ny = 0;
            bool hit = false;
            for (int j = Math.Max(0, j0); j <= Math.Min(Ny - 1, j1); j++)
                for (int i = Math.Max(0, i0); i <= Math.Min(Nx - 1, i1); i++)
                {
                    if ((Bits[j * Nx + i] & band) == 0) continue;
                    double dx = x - (X0 + (i + 0.5) * Cell), dy = y - (Y0 + (j + 0.5) * Cell), d2 = dx * dx + dy * dy;
                    if (d2 >= best) continue;
                    best = d2; hit = true;
                    double d = Math.Sqrt(d2);
                    depth = BodyR - d;
                    (nx, ny) = d > 1e-6 ? (dx / d, dy / d) : (1, 0);
                }
            return hit;
        }
    }

    // ------------------------------------------------------------------ the models' points
    private static Dictionary<string, short[]>? _points;

    private static Dictionary<string, short[]> Points()
    {
        if (_points != null) return _points;
        var d = new Dictionary<string, short[]>();
        foreach (string file in new[] { "KittenJeb.solids.bin", "KittenJeb.mars_solids.bin" })
        {
            using Stream? st = typeof(Solids).Assembly.GetManifestResourceStream(file);
            if (st == null) continue;
            using var z = new ZLibStream(st, CompressionMode.Decompress);
            using var r = new BinaryReader(z);
            int n = r.ReadInt32();
            for (int k = 0; k < n; k++)
            {
                string name = System.Text.Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
                var p = new short[r.ReadInt32() * 3];
                byte[] raw = r.ReadBytes(p.Length * 2);
                Buffer.BlockCopy(raw, 0, p, 0, raw.Length);
                d[name] = p;
            }
        }
        return _points = d;
    }

    public readonly record struct Piece(int Model, double3 At, doubleQuat Rot, double3 Scale);

    /// <summary>A closed habitat's shell and doors have their own walls (BaseWorld.Hold): here only what stands inside it.</summary>
    private static bool Shell(int m) => m is BaseGeo.HabFooting or BaseGeo.HabRib or BaseGeo.HabStringer or BaseGeo.HabPanel or BaseGeo.HabEndWindow or BaseGeo.HabEndDoor or BaseGeo.HabAirlock;

    /// <summary>What stands of a site now.</summary>
    public static List<Piece> PiecesOf(Site s, Func<double3, double> groundZ)
    {
        var l = new List<Piece>();
        int ground = s.StageIndex(st => st.Ground);
        for (int si = 0; si < s.Bp.Stages.Count && si <= s.Stage; si++)
            for (int i = 0; i < s.Bp.Stages[si].Elements.Count; i++)
            {
                ElementDef e = s.Bp.Stages[si].Elements[i];
                if (e.Model < 0 || e.Temporary || e.Track || e.Lift == 2 || !(s.Stage > si || s.Elements[si][i].Done) || s.Closed && Shell(e.Model)) continue;
                double3 at = e.At;
                if (!s.Bp.HasPad || si <= ground) at.Z += groundZ(e.At);
                l.Add(new Piece(e.Model, at, e.Rot, e.Scale));
            }
        if (s.Bp.Id == "warehouse" && s.Complete && Warehouse.Of(s).Door > 0.5)
            l.Add(new Piece(BaseGeo.WhDoor, new double3(0, -WarehouseLayout.HouseHy - 0.03, WarehouseLayout.DoorH + 0.06), doubleQuat.Identity, new double3(1, 1, 1)));
        return l;
    }

    public static Grid Build(List<Piece> pieces, Func<double3, double>? groundZ)
    {
        var pts = Points();
        var all = new List<float3>();
        double x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9;
        foreach (Piece p in pieces)
        {
            if (!pts.TryGetValue(p.Model < BaseGeo.Names.Length ? BaseGeo.Names[p.Model] : MarsBase.MarsSite.NameOf(p.Model), out short[]? m)) continue;
            double3 ex = new double3(p.Scale.X, 0, 0).Transform(p.Rot) * 0.001, ey = new double3(0, p.Scale.Y, 0).Transform(p.Rot) * 0.001, ez = new double3(0, 0, p.Scale.Z).Transform(p.Rot) * 0.001;
            for (int k = 0; k < m.Length; k += 3)
            {
                double3 v = p.At + ex * m[k] + ey * m[k + 1] + ez * m[k + 2];
                if (v.Z < Z0 || v.Z > Z0 + 6.3) continue;
                all.Add(new float3((float)v.X, (float)v.Y, (float)v.Z));
                x0 = Math.Min(x0, v.X); x1 = Math.Max(x1, v.X); y0 = Math.Min(y0, v.Y); y1 = Math.Max(y1, v.Y);
            }
        }
        var g = new Grid();
        if (all.Count == 0) return g;
        g.X0 = x0 - 0.5; g.Y0 = y0 - 0.5;
        g.Nx = (int)Math.Ceiling((x1 - x0 + 1.0) / Cell); g.Ny = (int)Math.Ceiling((y1 - y0 + 1.0) / Cell);
        int n = g.Nx * g.Ny;
        g.Bits = new ulong[n]; g.Floor = new float[n]; g.Wide = new bool[n]; g.Base = new float[n];
        foreach (float3 v in all) g.Bits[g.J(v.Y) * g.Nx + g.I(v.X)] |= 1UL << Math.Clamp((int)((v.Z - Z0) / Cell), 0, 63);
        if (groundZ != null)
            for (int j = 0; j < g.Ny; j += 10)
                for (int i = 0; i < g.Nx; i += 10)
                {
                    float h = (float)groundZ(new double3(g.X0 + (Math.Min(i + 5, g.Nx) + 0.5) * Cell, g.Y0 + (Math.Min(j + 5, g.Ny) + 0.5) * Cell, 0));
                    for (int b = j; b < Math.Min(g.Ny, j + 10); b++) for (int a = i; a < Math.Min(g.Nx, i + 10); a++) g.Base[b * g.Nx + a] = h;
                }
        // the floors: a surface low enough over the ground with head room over it ...
        var raw = new float[n];
        Array.Fill(raw, float.NaN); Array.Fill(g.Floor, float.NaN);
        var top = new float[n];
        Array.Fill(top, float.NaN);
        foreach (float3 v in all)
        {
            int c = g.J(v.Y) * g.Nx + g.I(v.X);
            double over = v.Z - g.Base[c];
            if (over is < 0.02 or > MaxFloor || (g.Bits[c] & Grid.Band(v.Z + 0.12, v.Z + Tall)) != 0) continue;
            if (!(v.Z <= top[c])) top[c] = v.Z;
        }
        Array.Copy(top, raw, n);
        // ... and wide: most of what is within 0.3 m is at the same height (not a pipe, a rail, a cable tray)
        for (int j = 3; j < g.Ny - 3; j++)
            for (int i = 3; i < g.Nx - 3; i++)
            {
                float f = raw[j * g.Nx + i];
                if (float.IsNaN(f)) continue;
                int same = 0;
                for (int b = -3; b <= 3; b++) for (int a = -3; a <= 3; a++) if (Math.Abs(raw[(j + b) * g.Nx + i + a] - f) < 0.12f) same++;
                if (same >= 24) g.Floor[j * g.Nx + i] = f;
            }
        // the robots' map: where one cannot stand
        for (int j = 0; j < g.Ny; j++)
            for (int i = 0; i < g.Nx; i++)
            {
                double x = g.X0 + (i + 0.5) * Cell, y = g.Y0 + (j + 0.5) * Cell, b = g.Base[j * g.Nx + i], f = g.FloorAt(x, y, b + MaxFloor);
                g.Wide[j * g.Nx + i] = g.Hit(x, y, double.IsNaN(f) ? b : Math.Max(b, f), out _, out _, out _);
            }
        return g;
    }

    // ------------------------------------------------------------------ kept up with the building
    private static readonly ConcurrentDictionary<int, (Site s, Grid g)> Grids = new();
    private static readonly HashSet<int> Pending = new();
    private static double _nextAt;

    public static void Reset() { Grids.Clear(); LastFree.Clear(); }

    private static long KeyOf(Site s)
    {
        long k = s.Stage * 1000003L + 1;
        if (!s.Complete) for (int i = 0; i < s.Elements[s.Stage].Length; i++) if (s.Elements[s.Stage][i].Done) k = k * 31 + i + 7;
        if (s.Bp.Id == "warehouse" && s.Complete && Warehouse.Of(s).Door > 0.5) k = k * 31 + 5;
        return k + (s.PadProgress >= 1 ? 1 : 0);
    }

    /// <summary>Every frame: a site that changed is drawn again, on another thread.</summary>
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _nextAt) return;
        _nextAt = wall + 0.3;
        foreach (int id in Grids.Keys) if (!Sites.Contains(Grids[id].s)) Grids.TryRemove(id, out _);
        foreach (Site s in Sites)
        {
            if (s.Kind is "zone" or "pipe" || s.Bp.LandingPad) continue;
            long key = KeyOf(s);
            if (Grids.TryGetValue(s.Id, out var have) && have.s == s && have.g.Key == key) continue;
            lock (Pending) if (!Pending.Add(s.Id)) continue;
            // the ground under it is asked for here (KSA's terrain, the game's thread)
            Func<double3, double>? gz = null;
            List<Piece> pieces;
            try
            {
                if (BodyOf(s) is not Celestial body) { lock (Pending) Pending.Remove(s.Id); continue; }
                pieces = PiecesOf(s, at => BaseDraw.GroundZ(s, body, at));
                if (!s.Bp.HasPad)
                {
                    const int R = 10;                       // a 1.5 m net round the site
                    var h = new double[2 * R + 1, 2 * R + 1];
                    for (int a = -R; a <= R; a++) for (int b = -R; b <= R; b++) h[a + R, b + R] = BaseDraw.GroundZ(s, body, new double3(a * 1.5, b * 1.5, 0));
                    gz = at =>
                    {
                        double u = Math.Clamp(at.X / 1.5 + R, 0, 2 * R - 1e-6), v = Math.Clamp(at.Y / 1.5 + R, 0, 2 * R - 1e-6);
                        int i = (int)u, j = (int)v;
                        u -= i; v -= j;
                        return (h[i, j] * (1 - u) + h[i + 1, j] * u) * (1 - v) + (h[i, j + 1] * (1 - u) + h[i + 1, j + 1] * u) * v;
                    };
                }
            }
            catch (Exception ex) { Log.Debug($"Solids: {ex.Message}"); lock (Pending) Pending.Remove(s.Id); continue; }
            Task.Run(() =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    Grid g = Build(pieces, gz);
                    g.Key = key;
                    Grids[s.Id] = (s, g);
                    if (s.Complete) Log.Info($"Solids: {s.Name} is solid, {pieces.Count} pieces, {g.Nx} x {g.Ny} columns, {g.Floor.Count(f => !float.IsNaN(f)) * Cell * Cell:0.0} m2 of floor ({sw.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex) { Log.Error($"Solids: {s.Name}", ex); }
                finally { lock (Pending) Pending.Remove(s.Id); }
            });
        }
    }

    public static Grid? Of(Site s) => Grids.TryGetValue(s.Id, out var v) && v.s == s && v.g.Nx > 0 ? v.g : null;

    /// <summary>How far a building's floor is over the ground at a point (CCF on the ground), 0 if none: for the robots on rails.</summary>
    public static double FloorOver(double3 groundCcf)
    {
        foreach (var (s, g) in Grids.Values)
        {
            if (g.Nx == 0 || (groundCcf - s.Origin).LengthSquared() > 1600) continue;
            double3 l = s.ToLocal(groundCcf);
            double f = g.FloorAt(l.X, l.Y, l.Z + 0.2);
            if (f > l.Z) return f - l.Z;
        }
        return 0;
    }

    // ------------------------------------------------------------------ the bodies
    private static readonly ConcurrentDictionary<string, (int site, double x, double y)> LastFree = new();
    private static readonly ConcurrentDictionary<int, bool> OnFloor = new();

    private static double HeightOf(KittenEva k) => Optimus.Is(k) ? RobotKH : Config.Current.Starship.HlsElevatorKittenHeight;

    /// <summary>Where a body goes instead of (x, y): out of what it is in, sliding along it; as it was if it cannot.</summary>
    public static bool Slide(Grid g, ref double x, ref double y, double feet)
    {
        double sx = x, sy = y;
        for (int k = 0; k < 8; k++)
        {
            if (!g.Hit(x, y, feet, out double d, out double nx, out double ny)) return true;
            x += nx * (d + 0.004); y += ny * (d + 0.004);
        }
        x = sx; y = sy;
        return false;
    }

    /// <summary>The nearest place it can stand, within 3 m.</summary>
    public static (double x, double y)? NearestFree(Grid g, double x, double y, double feet)
    {
        for (double r = 0.1; r < 3; r += 0.1)
            for (int a = 0; a < 24; a++)
            {
                double px = x + r * Math.Cos(a * Math.PI / 12), py = y + r * Math.Sin(a * Math.PI / 12);
                if (!g.Hit(px, py, feet, out _, out _, out _)) return (px, py);
            }
        return null;
    }

    /// <summary>Before each physics step (BaseWorld.SimulatePrefix).</summary>
    public static void Constrain(ConstraintSim sim0)
    {
        if (Grids.IsEmpty) return;
        var sim = sim0.Simulation;
        double dt = Math.Clamp(sim0.SimStep.DeltaTime, 0, 0.1);
        foreach (var kv in sim0.HandleToState)
        {
            if (kv.Value.ReadOnlyVehicle is not KittenEva k) continue;
            OnFloor.TryRemove(kv.Key.Value, out _);
            bool mine = Program.ControlledVehicle == k;
            Optimus.Bot? bot = Optimus.Of(k);
            if (!mine && bot == null) continue;
            BodyReference kb = sim.Bodies[kv.Key];
            if (!kb.Exists) continue;
            double3 o = kv.Value.Origin.PositionBub, abs = o + new double3(kb.Pose.Position.X, kb.Pose.Position.Y, kb.Pose.Position.Z);
            foreach (var (s, g) in Grids.Values)
            {
                if (g.Nx == 0 || (abs - s.Origin).LengthSquared() > 3600) continue;
                double3 l = s.ToLocal(abs);
                if (!g.In(g.I(l.X), g.J(l.Y)) || l.Z < -1.5 || l.Z > 6) continue;
                double kh = HeightOf(k), feet = l.Z - kh, x = l.X, y = l.Y, z = l.Z;
                double floor = g.FloorAt(x, y, feet);
                bool stand = floor > feet - 0.03;
                if (stand)
                {
                    // onto the step, not in one jump
                    if (floor > feet) z += Math.Min(floor - feet, Math.Max(0.004, 2.0 * dt));
                    OnFloor[kv.Key.Value] = true;
                    feet = Math.Max(feet, floor);
                }
                // a robot on its own: free on the last metre to its work and when it could not get past any other way
                bool walls = mine || bot!.Goal is double3 goal && Optimus.Clock > bot.GhostUntil && !bot.Backing && Flat(s.ToLocal(goal), l) > 1.0;
                if (walls && g.Hit(x, y, feet, out _, out _, out _))
                {
                    bool was = LastFree.TryGetValue(k.Id, out var lf) && lf.site == s.Id && (lf.x - x) * (lf.x - x) + (lf.y - y) * (lf.y - y) < 0.36;
                    if (was) { if (!Slide(g, ref x, ref y, feet)) { (x, y, z) = (lf.x, lf.y, l.Z); feet = l.Z - kh; } }     // (nor up onto a step it cannot stand on)
                    else if (mine && NearestFree(g, x, y, feet) is var (fx, fy))
                    {
                        // it was already inside when it was taken over: walked out, no jump
                        double dx = fx - x, dy = fy - y, d = Math.Sqrt(dx * dx + dy * dy), m = Math.Min(d, 1.5 * dt);
                        if (d > 1e-6) { x += dx / d * m; y += dy / d * m; }
                    }
                }
                if (!g.Hit(x, y, feet, out _, out _, out _)) LastFree[k.Id] = (s.Id, x, y);
                if (x == l.X && y == l.Y && z == l.Z && !stand) break;
                double3 v = new(kb.Velocity.Linear.X, kb.Velocity.Linear.Y, kb.Velocity.Linear.Z);
                double ox = x - l.X, oy = y - l.Y, ol = Math.Sqrt(ox * ox + oy * oy);
                if (ol > 1e-9)
                {
                    double3 n = s.Right * (ox / ol) + s.Fwd * (oy / ol);
                    double into = double3.Dot(v, n);
                    if (into < 0) v -= n * into;
                }
                if (stand && double3.Dot(v, s.Up) < 0) v -= s.Up * double3.Dot(v, s.Up);
                double3 na = s.ToCcf(new double3(x, y, z)) - o;
                kb.Pose.Position = new System.Numerics.Vector3((float)na.X, (float)na.Y, (float)na.Z);
                kb.Velocity.Linear = new System.Numerics.Vector3((float)v.X, (float)v.Y, (float)v.Z);
                kb.Awake = true;
                break;
            }
        }
    }

    private static double Flat(double3 a, double3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>After it: whoever stands on a building's floor stands on ground as far as KSA's walking knows (as HlsElevator.SimulatePostfix).</summary>
    public static void SimulatePostfix(ConstraintSim __instance)
    {
        if (OnFloor.IsEmpty) return;
        try
        {
            foreach (var kv in __instance.HandleToState)
            {
                if (!OnFloor.ContainsKey(kv.Key.Value) || kv.Value.ReadOnlyVehicle is not KittenEva || __instance.BodyHasFreshTerrainContact.Contains(kv.Key.Value)) continue;
                double3 up = double3.Normalize(kv.Value.Origin.PositionBub);
                __instance.BodyHasFreshTerrainContact.Add(kv.Key.Value, __instance.BufferPool);
                kv.Value.TerrainContactNormalSumPhys = float3.Pack(in up);
                kv.Value.TerrainContactNormalCount = 1;
                ref readonly VehicleProperties props = ref kv.Value.GetReadOnlyProps();
                __instance.BodyTerrainAccumulatedImpulse[kv.Key] = props.TotalMass * (float)kv.Value.Disturbances[0].GravitationMagnitude * (float)__instance.SimStep.DeltaTime;
            }
        }
        catch { }
    }
}
