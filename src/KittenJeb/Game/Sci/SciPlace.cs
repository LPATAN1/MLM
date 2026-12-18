using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// Putting a thing of the kit exactly where the player wants it (user 12-16: "poder ponerlos como uno desea, no simplemente dejar en el suelo"):
/// the thing follows the mouse over the decks' floors, the tables, the top of the cabinets and of other boxes, the cage and the ground; the wheel
/// turns it, it can be laid down, green where it fits and red (with the reason) where it does not; a click puts it there. What already stands
/// somewhere can be moved the same way.
/// </summary>
internal static class SciPlace
{
    private const double Arm = 1.8, HighUp = 1.30, Step = Math.PI / 12, Fine = Math.PI / 180;

    /// <summary>The thing being placed (held, or standing where it still is), and how it would stand: not one of SciWorld.Things.</summary>
    private static Thing? _src;
    public static Thing? Ghost { get; private set; }
    public static bool Fits { get; private set; }
    public static bool Active => _src != null;
    private static string _kitten = "", _why = "";
    private static double _yaw;
    private static int _tip;
    private static Where _frame = Where.Held;
    private static bool _keepYaw;
    private static float2 _downAt;
    private static bool _down;

    public static void Apply(Harmony h)
    {
        // the wheel turns the thing, not the camera's distance
        h.Patch(AccessTools.Method(typeof(Program), nameof(Program.OnScroll)), prefix: new HarmonyMethod(typeof(SciPlace), nameof(ScrollPrefix)));
    }

    private static bool ScrollPrefix() => !Active;

    public static void Start(KittenEva k, Thing t)
    {
        _src = t;
        _kitten = k.Id;
        _tip = t.W == Where.Held ? DefaultTip(t.K) : t.Tip;
        _yaw = t.Yaw;
        _keepYaw = t.W != Where.Held;
        _frame = t.W;
        _down = false;
        Ghost = null;
        _why = "";
    }

    public static void Cancel() { _src = null; Ghost = null; }

    // ------------------------------------------------------------------ the things' real outlines
    /// <summary>The long hand tools: their origin is at the grip, so they are set down by their outline (they were drawn sunk in the floor).</summary>
    public static bool IsTool(Kind k) => k is Kind.Tongs or Kind.Scoop or Kind.Rake or Kind.Hammer or Kind.Lda;
    public static int DefaultTip(Kind k) => IsTool(k) ? 1 : 0;

    /// <summary>A carried model's box in its own frame (m), measured from the models (tools/hls/props_glb, 12-16); the cases with their lid shut.</summary>
    private static (double3 lo, double3 hi) Model(Kind k) => k switch
    {
        Kind.Cart => (new(-0.50, -0.72, 0), new(0.50, 0.61, 0.62)),
        Kind.Station => (new(-0.266, -0.211, 0), new(0.266, 0.185, 0.320)),
        Kind.Rtg => (new(-0.174, -0.208, 0), new(0.174, 0.174, 0.625)),
        Kind.RtgCask => (new(-0.136, -0.098, 0.02), new(0.136, 0.098, 0.485)),
        Kind.Battery => (new(-0.150, -0.115, 0), new(0.150, 0.100, 0.246)),
        Kind.Solar => (new(-0.252, -0.196, 0), new(0.252, 0.200, 0.108)),
        Kind.Seismo => (new(-0.185, -0.185, 0), new(0.185, 0.185, 0.205)),
        Kind.Retro => (new(-0.256, -0.246, 0.005), new(0.256, 0.240, 0.156)),
        Kind.HeatFlow => (new(-0.198, -0.113, 0), new(0.198, 0.160, 0.161)),
        Kind.Drill => (new(-0.240, -0.100, 0), new(0.240, 0.140, 0.960)),
        Kind.Magneto => (new(-0.153, -0.150, 0.02), new(0.153, 0.171, 0.476)),
        Kind.SolarWind => (new(-0.160, -0.180, 0), new(0.160, 0.180, 0.288)),
        Kind.Dust => (new(-0.060, -0.060, 0), new(0.060, 0.060, 0.424)),
        Kind.Leaf => (new(-0.204, -0.218, 0.01), new(0.204, 0.200, 0.374)),
        Kind.Lda => (new(-0.040, -0.037, -0.351), new(0.064, 0.104, 0.101)),
        Kind.LdaBox => (new(-0.090, -0.087, 0.01), new(0.145, 0.070, 0.120)),
        Kind.Tongs => (new(-0.050, -0.034, -0.748), new(0.050, 0.034, 0.017)),
        Kind.Scoop => (new(-0.052, -0.020, -0.684), new(0.052, 0.123, 0.050)),
        Kind.Rake => (new(-0.100, -0.017, -0.752), new(0.100, 0.090, 0.050)),
        Kind.Hammer => (new(-0.021, -0.105, -0.060), new(0.021, 0.065, 0.272)),
        Kind.CoreTube => (new(-0.030, -0.030, 0), new(0.030, 0.030, 0.380)),
        Kind.SampleBox => (new(-0.205, -0.151, 0), new(0.205, 0.135, 0.266)),
        Kind.ColdBox => (new(-0.156, -0.117, 0.01), new(0.156, 0.117, 0.358)),
        Kind.Flag => (new(-0.010, -0.010, 0), new(0.010, 0.160, 0.705)),
        Kind.Gnomon => (new(-0.060, -0.081, 0), new(0.092, 0.081, 0.210)),
        Kind.Reel => (new(-0.136, -0.120, -0.009), new(0.185, 0.120, 0.286)),
        Kind.Lamp => (new(-0.185, -0.145, 0), new(0.185, 0.235, 0.650)),
        Kind.Flood => (new(-0.160, -0.104, 0), new(0.160, 0.104, 0.316)),
        Kind.Air => (new(-0.262, -0.215, 0), new(0.262, 0.210, 0.700)),
        Kind.CaseS => (new(-0.197, -0.196, 0), new(0.197, 0.172, 0.305)),
        Kind.CaseM => (new(-0.297, -0.256, 0), new(0.297, 0.232, 0.385)),
        Kind.CaseL => (new(-0.397, -0.326, 0), new(0.397, 0.302, 0.445)),
        Kind.CaseTall => (new(-0.237, -0.266, 0), new(0.237, 0.242, 0.765)),
        Kind.CaseLong => (new(-0.157, -0.556, 0), new(0.157, 0.532, 0.265)),
        _ => (new(-0.05, -0.05, 0), new(0.05, 0.05, 0.10)),
    };

    /// <summary>How a thing stands: its model turned (upright, on its back, on its side) and brought onto its spot, and its box then.</summary>
    public static (double4x4 m, double3 lo, double3 hi) Stand(Kind k, int tip)
    {
        var (lo, hi) = Model(k);
        if (tip == 0 && !IsTool(k)) return (double4x4.Identity, lo * KS, hi * KS);
        double4x4 r = tip switch
        {
            1 => double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), -Math.PI / 2)),
            2 => double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 1, 0), Math.PI / 2)),
            _ => double4x4.Identity,
        };
        double3 a = new(1e9, 1e9, 1e9), b = new(-1e9, -1e9, -1e9);
        for (int i = 0; i < 8; i++)
        {
            double3 p = double3.Transform(new double3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z), r);
            a = new(Math.Min(a.X, p.X), Math.Min(a.Y, p.Y), Math.Min(a.Z, p.Z));
            b = new(Math.Max(b.X, p.X), Math.Max(b.Y, p.Y), Math.Max(b.Z, p.Z));
        }
        double3 d = new(-(a.X + b.X) / 2, -(a.Y + b.Y) / 2, -a.Z);
        return (r * double4x4.CreateTranslation(d), (a + d) * KS, (b + d) * KS);
    }

    /// <summary>The standing pose's matrix (SciDraw puts it in front of the thing's frame).</summary>
    public static double4x4 StandM(Thing t) => Stand(t.K, t.Tip).m;

    private readonly record struct Box2(double2[] C, double H0, double H1);

    /// <summary>A thing on a deck or in the cage as an outline in that frame's (y, z) and its heights (the frame's x).</summary>
    private static Box2 Outline(Thing t)
    {
        var (_, lo, hi) = Stand(t.K, t.Tip);
        double4x4 m = t.W == Where.Cage ? SciFrames.CageModel(t.Local, t.Yaw) : SciFrames.NoseModel(t.Local.X, t.Local.Y, t.Local.Z, t.Yaw);
        double2 P(double x, double y) { double3 p = double3.Transform(new double3(x, y, 0), m); return new double2(p.Y, p.Z); }
        return new Box2(new[] { P(lo.X, lo.Y), P(hi.X, lo.Y), P(hi.X, hi.Y), P(lo.X, hi.Y) }, t.Local.X, t.Local.X + hi.Z);
    }

    private static double2[] Rect(double y0, double y1, double z0, double z1) => new double2[] { new(y0, z0), new(y1, z0), new(y1, z1), new(y0, z1) };

    private static bool Overlap(double2[] a, double2[] b)
    {
        const double slack = 0.004;                     // side by side, touching, is not inside each other
        foreach (double2[] q in new[] { a, b })
            for (int i = 0; i < 4; i++)
            {
                double2 e = q[(i + 1) % 4] - q[i];
                double l = Math.Sqrt(e.X * e.X + e.Y * e.Y);
                if (l < 1e-6) continue;
                double nx = -e.Y / l, ny = e.X / l;
                double a0 = a.Min(p => p.X * nx + p.Y * ny), a1 = a.Max(p => p.X * nx + p.Y * ny), b0 = b.Min(p => p.X * nx + p.Y * ny), b1 = b.Max(p => p.X * nx + p.Y * ny);
                if (a1 < b0 + slack || b1 < a0 + slack) return false;
            }
        return true;
    }

    private static bool In(double2[] c, double y, double z)
    {
        bool pos = false, neg = false;
        for (int i = 0; i < 4; i++)
        {
            double2 a = c[i], b = c[(i + 1) % 4];
            double s = (b.X - a.X) * (z - a.Y) - (b.Y - a.Y) * (y - a.X);
            if (s > 0) pos = true; else if (s < 0) neg = true;
        }
        return !(pos && neg);
    }

    /// <summary>Boxes with a flat top: other things go on them.</summary>
    private static bool FlatTop(Thing t) => !t.Open && (IsCase(t.K) || t.K is Kind.SampleBox or Kind.ColdBox or Kind.LdaBox or Kind.Battery or Kind.Solar);

    private static IEnumerable<Thing> Standing(Where w, string host) => SciWorld.Things.Where(t => t.W == w && t.Host == host);

    /// <summary>Something stands on this one: it can be neither taken nor opened.</summary>
    public static bool Loaded(Thing t)
    {
        if (t.W is not (Where.Deck or Where.Cage) || !FlatTop(t)) return false;
        Box2 b = Outline(t);
        return Standing(t.W, t.Host).Any(o => o != t && Math.Abs(o.Local.X - b.H1) < 0.02 && In(b.C, o.Local.Y, o.Local.Z));
    }

    /// <summary>Is it walked round (or stepped over: what lies flat, the small tools)?</summary>
    public static bool Solid(Thing t) => !SciStow.IsSmall(t.K) && Stand(t.K, t.Tip).hi.Z > 0.14;
    public static double DiscR(Thing t) { var (_, lo, hi) = Stand(t.K, t.Tip); return 0.45 * Math.Max(hi.X - lo.X, hi.Y - lo.Y); }

    // ------------------------------------------------------------------ every frame
    /// <summary>True while a thing is being placed (the rings wait).</summary>
    public static bool Update(KittenEva k, Vehicle? host)
    {
        if (_src is not Thing t) return false;
        if (k.Id != _kitten || (t.W == Where.Held ? t.Holder != k.Id : t.W is not (Where.Deck or Where.Cage or Where.Ground) || SciWorld.Held(k.Id) != null))
        { Cancel(); return false; }
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.GetCamera();
        var io = ImGui.GetIO();
        float2 mouse = ImGui.GetMousePos();
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { Cancel(); return true; }
        // the right button looks round: only a click without dragging puts it off
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) { _down = !io.WantCaptureMouse; _downAt = mouse; }
        if (_down && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
        {
            _down = false;
            float2 d = mouse - _downAt;
            if (d.X * d.X + d.Y * d.Y < 25) { Cancel(); return true; }
        }
        if (!io.WantCaptureMouse && io.MouseWheel != 0) _yaw += Math.Sign(io.MouseWheel) * (io.KeyShift ? Fine : Step);

        Where w = host != null && SciFrames.OnCage(host, k) ? Where.Cage : host != null && InShip(host, k) ? Where.Deck : Where.Ground;
        double3 dir = double3.Normalize(cam.ScreenToEgoRay(mouse - vp.Position).Direction);
        if (w != _frame || !_keepYaw)
        {
            _frame = w;
            _keepYaw = true;
            _yaw = FaceKitten(k, host, w);
        }
        _why = "";
        var g = new Thing { Id = t.Id, K = t.K, W = w, Tip = _tip, Yaw = _yaw, Host = host?.Id ?? "", Number = t.Number };
        bool at = w == Where.Ground ? OnGround(k, cam, dir, t, g) : OnShip(k, host!, cam, dir, t, g);
        Fits = at && _why.Length == 0;
        Ghost = at ? g : null;
        string line = Fits ? "click: place it here" : _why;
        float2 s = mouse + new float2(18, 14);
        dl.AddRectFilled(s - new float2(6, 4), s + new float2(7.4f * line.Length + 10, 20), new ImColor8(10, 14, 20, 210));
        dl.AddText(s, Fits ? new ImColor8(150, 240, 170, 255) : new ImColor8(255, 150, 130, 255), line);
        if (Fits && !io.WantCaptureMouse && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Commit(k, t, g, host);
        return true;
    }

    public static bool InShip(Vehicle host, KittenEva k) => HlsDecks.NoseLocal(host, k) is var (h, y, z) && (HlsDecks.Inside(h, y, z) || HlsDecks.InChamberOf(host, k));

    private static double Feet(double h) => h - Config.Current.Starship.HlsElevatorKittenHeight;

    /// <summary>The turn that shows the thing's front to the kitten, to the nearest step.</summary>
    private static double FaceKitten(KittenEva k, Vehicle? host, Where w)
    {
        if (k.Parent is not Celestial body) return 0;
        var (feet, rot) = SciFrames.KittenCcf(k);
        if (w == Where.Ground || host == null) return SciFrames.YawOf(feet, new double3(0, 1, 0).Transform(rot)) + Math.PI;
        doubleQuat fr;
        if (w == Where.Cage && SciFrames.CageCci(host) is var (_, cr)) fr = cr;
        else if (HlsElevator.NosePart(host) is Part np) fr = SciFrames.PartCci(host, np).r;
        else return 0;
        doubleQuat r2c = doubleQuat.Concatenate(rot, doubleQuat.Concatenate(body.GetCcf2Cce(), body.GetCci2Cce().Inverse()));
        double3 f = new double3(0, 1, 0).Transform(r2c).Transform(fr.Inverse());
        double yaw = w == Where.Cage ? Math.Atan2(f.Y, -f.Z) : Math.Atan2(-f.Y, -f.Z);
        return Math.Round(yaw / Step) * Step;
    }

    /// <summary>The mouse's ray in a frame given by its ego matrix (the matrix's rows are the frame's axes).</summary>
    private static (double3 from, double3 dir) Ray(double4x4 m, double3 dir)
    {
        double3 x = new(m.M11, m.M12, m.M13), y = new(m.M21, m.M22, m.M23), z = new(m.M31, m.M32, m.M33), o = new(m.M41, m.M42, m.M43);
        return (new double3(-double3.Dot(o, x), -double3.Dot(o, y), -double3.Dot(o, z)), new double3(double3.Dot(dir, x), double3.Dot(dir, y), double3.Dot(dir, z)));
    }

    /// <summary>Where the mouse's ray meets what things can stand on: the nearest top, heights from lo to hi.</summary>
    private sealed class Pick
    {
        public double3 From, Dir;
        public double Lo, Hi, T = 1e9, Y, Z, H;

        private bool Plane(double h, out double t, out double y, out double z)
        {
            t = y = z = 0;
            if (h < Lo || h > Hi || Dir.X > -1e-4) return false;
            t = (h - From.X) / Dir.X;
            y = From.Y + Dir.Y * t;
            z = From.Z + Dir.Z * t;
            return t > 0.05 && t < T;
        }

        private void Set(double t, double y, double z, double h) { T = t; Y = y; Z = z; H = h; }

        public void Floor(double h, Func<double, double, bool> here)
        {
            if (Plane(h, out double t, out double y, out double z) && here(y, z)) Set(t, y, z, h);
        }

        /// <summary>A solid with a flat top: pointing at its side means on it (a wide one, the cabinets: behind that point of its front; a box: its middle).</summary>
        public void Block(double2[] c, double h0, double h1)
        {
            if (Plane(h1, out double t, out double y, out double z) && In(c, y, z)) { Set(t, y, z, h1); return; }
            if (h1 < Lo || h1 > Hi) return;
            double my = c.Average(p => p.X), mz = c.Average(p => p.Y);
            for (int i = 0; i < 4; i++)
            {
                double2 a = c[i], e = c[(i + 1) % 4] - a;
                double den = Dir.Y * e.Y - Dir.Z * e.X, l = Math.Sqrt(e.X * e.X + e.Y * e.Y);
                if (Math.Abs(den) < 1e-9 || l < 1e-6) continue;
                double tt = ((a.X - From.Y) * e.Y - (a.Y - From.Z) * e.X) / den;
                if (tt < 0.05 || tt >= T) continue;
                double hh = From.X + Dir.X * tt, py = From.Y + Dir.Y * tt, pz = From.Z + Dir.Z * tt;
                double u = ((py - a.X) * e.X + (pz - a.Y) * e.Y) / (l * l);
                if (u < 0 || u > 1 || hh < h0 || hh > h1) continue;
                double along = l > 1.2 ? (u - 0.5) * l : 0;
                Set(tt, my + e.X / l * along, mz + e.Y / l * along, h1);
            }
        }
    }

    private static IEnumerable<(double2[] c, double h1)> CabinetBoxes(string host)
    {
        if (!SciStow.Cabinets.TryGetValue(host, out var cabs)) yield break;
        foreach (SciStow.Cabinet c in cabs) { var b = SciStow.Box(c, 0); yield return (Rect(b.y0, b.y1, b.z0, b.z1), SciFrames.Deck0 + c.H); }
    }

    private static bool OnShip(KittenEva k, Vehicle host, Camera cam, double3 dirEgo, Thing src, Thing g)
    {
        bool cage = g.W == Where.Cage;
        if ((cage ? SciFrames.CageToEgo(cam, host) : SciFrames.NoseToEgo(cam, host)) is not double4x4 m) return false;
        var (from, dir) = Ray(m, dirEgo);
        double feet, ky, kz;
        if (cage)
        {
            if (SciFrames.KittenInCage(host, k) is not double3 q) return false;
            (feet, ky, kz) = (SciFrames.CageFloorX, q.Y, q.Z);
        }
        else
        {
            if (HlsDecks.NoseLocal(host, k) is not var (h, y, z)) return false;
            (feet, ky, kz) = (Feet(h), y, z);
            from = new double3(from.X - SciFrames.NoseX0, from.Y, from.Z);          // heights over the vehicle base, as the things' places
        }
        var pick = new Pick { From = from, Dir = dir, Lo = feet - 0.35, Hi = feet + HighUp };
        if (cage) pick.Floor(SciFrames.CageFloorX, (y, z) => Math.Abs(y) < SciFrames.CageHalfY + 0.2 && Math.Abs(z) < SciFrames.CageHalfZ + 0.2);
        else
        {
            foreach (double h in HlsDecks.TopHeights) pick.Floor(h, (y, z) => HlsDecks.IsTop(h, y, z));
            foreach (var (c, h1) in CabinetBoxes(host.Id)) pick.Block(c, SciFrames.Deck0, h1);
        }
        foreach (Thing o in Standing(g.W, host.Id))
            if (o != src && FlatTop(o)) { Box2 b = Outline(o); pick.Block(b.C, b.H0, b.H1); }
        if (pick.T > 1e8) { _why = "point at the floor, a table, a cabinet or another box"; return false; }

        g.Local = new double3(pick.H, pick.Y, pick.Z);
        Box2 me = Outline(g);
        double gap = Math.Sqrt((pick.Y - ky) * (pick.Y - ky) + (pick.Z - kz) * (pick.Z - kz));
        if (gap > Arm) { _why = "too far: come closer"; return true; }
        foreach (Thing o in Standing(g.W, host.Id))
        {
            if (o == src) continue;
            Box2 b = Outline(o);
            if (me.H0 < b.H1 - 0.01 && me.H1 > b.H0 + 0.01 && Overlap(me.C, b.C)) { _why = $"hits: {Of(o.K).Name}"; return true; }
        }
        if (cage)
        {
            if (me.C.Any(p => Math.Abs(p.X) > SciFrames.CageHalfY || Math.Abs(p.Y) > SciFrames.CageHalfZ)) _why = "it does not fit: it sticks out of the cage";
        }
        else
        {
            foreach (var (c, h1) in CabinetBoxes(host.Id))
                if (me.H0 < h1 - 0.01 && me.H1 > SciFrames.Deck0 && Overlap(me.C, c)) { _why = "hits the cabinet"; return true; }
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                {
                    double2 a = me.C[i], b = me.C[(i + 1) % 4];
                    if (HlsDecks.Solid(me.H0, me.H1, a.X + (b.X - a.X) * j / 4.0, a.Y + (b.Y - a.Y) * j / 4.0) is string why) { _why = why; return true; }
                }
            if (HlsDecks.Solid(me.H0, me.H1, pick.Y, pick.Z) is string mid) { _why = mid; return true; }
            if (pick.H < SciFrames.Deck0 + 2.4)
            {
                // the cage's place (it comes back up into it) and the way in from it; the inner hatch with its leaf's swing
                double cy = 0, cz = 2.6;
                try { if (HlsElevator.CageToNose(host, new double3(SciFrames.CageFloorX, 0, 0)) is double3 cn && cn.X > SciFrames.Deck0 - 0.5 && cn.X < SciFrames.Deck0 + 2.5) { cy = cn.Y; cz = cn.Z; } } catch { }
                if (Overlap(me.C, Rect(cy - 1.20, cy + 1.20, cz - 1.25, 5.0))) { _why = "it would be in the elevator's way"; return true; }
                if (Overlap(me.C, Rect(0.90, 2.10, -0.30, 1.40))) { _why = "it would block the hatch"; return true; }
            }
        }
        if (_why.Length == 0 && !cage && Solid(g) && gap < DiscR(g) + 0.26 && pick.H < feet + 0.5) _why = "you are in the way: step back a little";
        return true;
    }

    private static bool OnGround(KittenEva k, Camera cam, double3 dirEgo, Thing src, Thing g)
    {
        if (k.Parent is not Celestial body) return false;
        doubleQuat cce2Ccf = body.GetCcf2Cce().Inverse();
        double3 from = (cam.PositionEcl - body.GetPositionEcl()).Transform(cce2Ccf), dir = double3.Normalize(dirEgo.Transform(cce2Ccf));
        var (feet, _) = SciFrames.KittenCcf(k);
        double3 up = double3.Normalize(feet), on = feet;
        for (int i = 0; i < 4; i++)
        {
            double den = double3.Dot(dir, up);
            double t = den < -1e-4 ? double3.Dot(on - from, up) / den : -1;
            if (t <= 0) { _why = "point at the ground"; return false; }
            double3 p = from + dir * t;
            if ((p - feet).Length() > 30) { _why = "too far: come closer"; return false; }
            on = SciFrames.Ground(body, p);
        }
        g.At = on;
        g.Body = body.Id;
        double gap = (on - feet - up * double3.Dot(on - feet, up)).Length(), r = DiscR(g);
        if (gap > Arm + 0.3) { _why = "too far: come closer"; return true; }
        if (gap < r + 0.20 && Solid(g)) { _why = "you are in the way: step back a little"; return true; }
        foreach (Thing o in SciWorld.Things)
        {
            if (o == src || o.W != Where.Ground || o.Body != body.Id) continue;
            double need = r + (o.K == Kind.Cart ? 0.55 : o.Deployed ? Math.Max(SciCollide.SolidR(o), 0.05) : DiscR(o));
            if ((o.At - on).Length() < need) { _why = $"hits: {Of(o.K).Name}"; return true; }
        }
        return true;
    }

    private static void Commit(KittenEva k, Thing t, Thing g, Vehicle? host)
    {
        double high = g.W == Where.Ground || host == null ? 0.15
            : g.W == Where.Cage ? g.Local.X - SciFrames.CageFloorX + 0.15
            : HlsDecks.NoseLocal(host, k) is var (h, _, _) ? g.Local.X - Feet(h) + 0.15 : 0.15;
        Where was = t.W;
        Cancel();
        SciInteract.ReachThen(k, new double3(0, 0.42, Math.Clamp(high, 0.10, 0.60)), 0.9, () =>
        {
            if (t.W != was || was == Where.Held && t.Holder != k.Id) return;
            if (g.W == Where.Ground)
            {
                if (k.Parent is not Celestial body) return;
                t.Tip = g.Tip;
                SciWorld.PutOnGround(t, body, g.At, g.Yaw);
                if (g.Tip == 0) SciInteract.SetOut(t);
                else if (Of(t.K).Instrument) SciWorld.Say($"{Of(t.K).Name}: lying down it does not measure. To use it, move it and stand it upright.");
                return;
            }
            if (host == null || host.IsDisposed) return;
            if (g.W == Where.Cage) SciWorld.PutOnCage(t, host, g.Local); else SciWorld.PutOnDeck(t, host, g.Local.Y, g.Local.Z, g.Yaw);
            t.Local = g.Local;
            t.Yaw = g.Yaw;
            t.Tip = g.Tip;
            Log.Info($"science: {t.K} {t.Id} placed ({g.W}) at {g.Local.X:0.00} {g.Local.Y:0.00} {g.Local.Z:0.00}, turned {g.Yaw * 180 / Math.PI:0} deg, tip {g.Tip}");
        });
    }

    // ------------------------------------------------------------------ the panel's lines (SciInteract.DrawHud)
    public static void Hud()
    {
        if (_src is not Thing t) return;
        Gui.TextColored(in Gui.Cyan, $"Placing: {Of(t.K).Name}");
        Gui.TextWrapped("Wheel: turn (with Shift, fine). Click: place. Esc or right click: cancel.");
        string next = ((_tip + 1) % 3) switch { 1 => "LAY DOWN", 2 => "ON ITS SIDE", _ => "UPRIGHT" };
        if (ImGui.Button(next)) _tip = (_tip + 1) % 3;
        ImGui.SameLine();
        if (ImGui.Button("TURN 90°")) _yaw += Math.PI / 2;
        ImGui.SameLine();
        if (ImGui.Button("CANCEL")) Cancel();
    }
}
