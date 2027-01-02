using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using G = KittenJeb.Game.Base.BaseGeo;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Draws the base (pack KJBASE, tools/hls/build_base.py): every element done (and the one being worked, as it goes in), the compacted pads, survey stakes
/// and the tape between them, zone signs, the parts in the stockpiles stacked in their slots, the tool racks in the Optimus crates with the tools still
/// on them, and what each robot holds (its tool, the part it carries, the welding glow). Instanced, as the robots are; nothing here is a KSA vehicle.
/// </summary>
internal static class BaseDraw
{
    private static PartModelDynamic[]? _models;
    private static bool _failed;
    private const double CullM = 700;
    /// <summary>A lens brings what is far near: how many times as far the same thing can be and look as large, next to an eye of 50 deg (a telescope's picture of the base, 410).</summary>
    internal static double Lens(Camera cam) { double f = cam.GetFieldOfView(); return f is > 1e-4 and < .8 ? Math.Max(1, .4663 / Math.Tan(f / 2)) : 1; }
    /// <summary>Through a long lens the base is drawn from much farther still: a speck that turns into houses, not houses out of nothing.</summary>
    internal static double Reach(Camera cam, double m) => Lens(cam) is var k && k > 2 ? m * k * 4 : m * k;
    private static double _lens = 1;
    private const double SlotFarM = 220, SlotMidM = 90;

    public static void Apply(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) }),
            postfix: new HarmonyMethod(typeof(BaseDraw), nameof(DrawPostfix)));
        var lights = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.UpdateExhaustLights));
        BaseLights.Apply(h);
        if (lights != null) h.Patch(lights, postfix: new HarmonyMethod(typeof(BaseDraw), nameof(LightsPostfix)));
    }

    // ------------------------------------------------------------------ the habitats' lights (user 11-10: "no funcionan las luces"): real point lights, when powered and switched on
    private static readonly float3 Warm = new(1.0f, 0.93f, 0.82f);

    private static void LightsPostfix(Vehicle __instance, Camera camera, IViewport viewport)
    {
        try
        {
            if (!ReferenceEquals(__instance, Program.ControlledVehicle)) return;            // once per viewport
            foreach (Site s in Sites)
            {
                if (s.Hab is not Hab h || !s.Complete || !h.Powered || !h.Lights || BodyOf(s) is not Celestial body) continue;
                if (SiteToEgo(camera, s, body) is not double4x4 w) continue;
                if (new double3(w.M41, w.M42, w.M43).Length() > 90) continue;                                  // near the camera only (12-24: 40 m)
                void L(double3 local, float range, float power)
                {
                    double3 ego = double3.Transform(local, w);
                    // shadowed like KSA's own part lights: the shell holds the light in (11-10: unshadowed it lit the pad outside "como una bomba nuclear")
                    Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, range, Warm, power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), viewport);
                }
                for (int k = 0; k < 3; k++) L(new double3(0, -BaseCatalog.HalfLen + 1.5 + k * 3.0, BaseCatalog.RIn - 0.35), 6.5f, 5f);
                L(new double3(0, BaseCatalog.AlY, 2.15), 4.5f, 7f);                                          // the airlock (11-10: it was dark)
                L(new double3(0, BaseCatalog.AlY + BaseCatalog.AlL / 2 + 0.45, 2.25), 5f, 4f);             // over the outer door
            }
            Sci.SciLamp.Lights(camera, viewport);                                                        // the kittens' work lights (12-16)
            MarsBase.FuelFarmFx.Lights(camera, viewport);                                                    // the fuel farm's flare and hot cells (431)
            PlantFx.Lights(camera, viewport);                                                            // the plant's and the chargers' lights
            BaseLights.Draw(camera, viewport);                                                         // the light masts and the machines' work lights (12-24)
        }
        catch { }
    }

    private static PartModelDynamic[]? Models()
    {
        if (_models != null || _failed) return _models;
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(G.Vis);
            if (tpl == null) { _failed = true; Log.Warn("Base: KJ_BASEVIS not installed (tools/hls/build_base.py)"); return null; }
            var root = new Part(tpl.Id, tpl);
            PartTree tree = root.CreateOwnTree();
            tree.ReinitializeDerivedValues();
            var byId = new Dictionary<string, PartModelDynamic>();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
            var arr = new PartModelDynamic[G.Subparts.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                string id = G.Subparts[i];
                if (!byId.TryGetValue(id, out PartModelDynamic? pm) && !byId.TryGetValue(id[..^1], out pm)) { _failed = true; Log.Warn($"Base: model {id} missing"); return null; }
                arr[i] = pm;
            }
            arr = AddMars(arr);
            _models = arr;
            Log.Info($"Base: {arr.Length} models ready");
        }
        catch (Exception ex) { _failed = true; Log.Error("Base: models", ex); }
        return _models;
    }

    /// <summary>Mars' models after the base's own (MarsSite: their numbers go on from BaseGeo's); without that pack they are empty places.</summary>
    private static PartModelDynamic[] AddMars(PartModelDynamic[] own)
    {
        var all = new PartModelDynamic[own.Length + MarsBase.MarsSite.Names.Length];
        own.CopyTo(all, 0);
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(MarsBase.MarsSite.Vis);
            if (tpl == null) { Log.Warn($"Base: {MarsBase.MarsSite.Vis} not installed (tools/mars/install.py): nothing of Mars is drawn"); return all; }
            PartTree tree = new Part(tpl.Id, tpl).CreateOwnTree();
            tree.ReinitializeDerivedValues();
            var byId = new Dictionary<string, PartModelDynamic>();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
            int n = 0;
            // those that only shine are static models: KSA gives a colour of their own to no others
            _glows = new PartModel?[MarsBase.MarsSite.First + MarsBase.MarsSite.Names.Length - MarsBase.MarsSite.FirstGlow];
            foreach (ref PartModelModule m in tree.Modules.Get<PartModelModule>())
                for (int i = 0; i < _glows.Length; i++) { string id = MarsBase.MarsSite.SubpartOf(MarsBase.MarsSite.FirstGlow + i); if (m.Parent.Id == id || m.Parent.Id == id[..^1]) { _glows[i] = m.PartModel; n++; } }
            for (int i = own.Length; i < MarsBase.MarsSite.FirstGlow; i++)
            {
                string id = MarsBase.MarsSite.SubpartOf(i);
                if (byId.TryGetValue(id, out var pm) || byId.TryGetValue(id[..^1], out pm)) { all[i] = pm; n++; } else Log.Warn($"Base: model {id} missing");
            }
            Log.Info($"Base: {n} models of Mars");
        }
        catch (Exception ex) { Log.Error("Base: models of Mars", ex); }
        return all;
    }

    /// <summary>For the mining's drawing (MiningDraw): a model, a local transform, a frame on the ground.</summary>
    /// <summary>The benches look at what would be drawn (tools/StoreCheck FXDUMP=1); null in the game.</summary>
    internal static Action<int, double4x4>? Tap;
    internal static void PutModel(int model, double4x4 m, IViewport vp, int frame) { if (Tap != null && !(_onMars && Twin(model, m, vp, frame))) Tap(model, m); else if (Tap == null) Put(model, m, vp, frame); }

    /// <summary>What is being drawn stands on Mars (SiteToEgo, FrameToEgo). The user, 01-01-2027: "las tuberias se ven grises porque pilla algo de la luna".</summary>
    internal static bool _onMars;
    private static Dictionary<int, (int soil, int rest)>? _twins;
    /// <summary>A model that carries ground, on Mars: with the ground of there. False: it carries none.</summary>
    private static bool Twin(int model, double4x4 m, IViewport vp, int frame)
    {
        _twins ??= MarsBase.MarsSite.Twins.ToDictionary(t => t.model, t => (t.soil, t.rest));
        if (!_twins.TryGetValue(model, out var t) || Tap == null && (_models == null || t.soil >= _models.Length || _models[t.soil] == null)) return false;
        if (Tap != null) { Tap(t.soil, m); if (t.rest >= 0) Tap(t.rest, m); return true; }
        Put(t.soil, m, vp, frame); if (t.rest >= 0) Put(t.rest, m, vp, frame);
        return true;
    }
    private static PartModel?[] _glows = Array.Empty<PartModel?>();
    /// <summary>A lamp, a hot thing: a model that shines in this colour, k of 0..1 (0: it is there, dark).</summary>
    internal static void PutGlow(int model, double4x4 m, float3 col, double k, IViewport vp, int frame)
    {
        if (Tap != null) { Tap(model, m); return; }
        int i = model - MarsBase.MarsSite.FirstGlow;
        if (i < 0 || i >= _glows.Length || _glows[i] is not { } pm) return;
        k = Math.Clamp(k, 0, 1);
        pm.AddInstance(new PartModel.PerInstanceData { ModelMatrix = float4x4.Pack(in m), StateBitFlag = _flags | (k > 0.01 ? 1 << 7 : 1 << 6), EmissiveColor = Rover.RoverLamps.Pack(col, k) }, vp, frame);
    }
    internal static double4x4 Local(double3 at, doubleQuat rot, double3 scale) => M(at, rot, scale);

    /// <summary>Any frame on the ground (its CCF origin, its local-to-CCF turn) to the camera's ego frame; null: too far (SiteToEgo's rule).</summary>
    internal static double4x4? FrameToEgo(Camera cam, Celestial body, double3 originCcf, doubleQuat local2Ccf)
    {
        if (_ref == null || _ref.IsDisposed || _ref.Parent != body) _ref = BaseWorld.Vehicles().FirstOrDefault(v => !v.IsDisposed && v.Parent == body);
        if (_ref == null) return null;
        _onMars = body.Id == "Mars";
        doubleQuat ccf2Cce = body.GetCcf2Cce();
        double3 ego = cam.GetPositionEgo(_ref) + (originCcf - Optimus.CcfOf(_ref)).Transform(ccf2Cce);
        if (ego.Length() > Reach(cam, CullM)) return null;
        return double4x4.CreateFromQuaternion(doubleQuat.Concatenate(local2Ccf, ccf2Cce)) * double4x4.CreateTranslation(ego);
    }

    private static void Put(int model, double4x4 m, IViewport vp, int frame)
    {
        if (_onMars && Twin(model, m, vp, frame)) return;
        if (model < 0 || _models == null || model >= _models.Length || _models[model] == null) return;
        _models[model].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in m), Temperature = 250f, StateBitFlag = _flags }, vp, frame);
    }

    /// <summary>A local transform (scale, then rotation, then position) in a frame given as a matrix.</summary>
    private static double4x4 M(double3 at, doubleQuat rot, double3 scale) =>
        double4x4.CreateScale(scale) * double4x4.CreateFromQuaternion(rot) * double4x4.CreateTranslation(at);

    private static readonly double3 One = new(1, 1, 1);

    /// <summary>The building being placed, as it will be (BaseUi; null: none).</summary>
    public static Site? Ghost;
    public static bool GhostFits;
    private static int _flags;

    public static void ForgetMesh(int siteId) => PadMeshCache.Remove(siteId);

    // ------------------------------------------------------------------ the pad's ground: one mesh
    private static readonly Dictionary<int, (double prog, bool deck, List<double4x4> tris)> PadMeshCache = new();

    /// <summary>A pad's ground as triangles (each a matrix mapping the unit triangle onto them, in the site's frame): a 1 m lattice over the pad, its
    /// slopes and ramp, each point at BaseWorld.PadSurface (what the physics stands on); where the pad is under the natural ground the point sinks
    /// 6 cm into it, so the surfaces cross in a natural line, never a step or a gap. Under the finished deck nothing is drawn. Cached until the pad rises.</summary>
    private static List<double4x4> PadMesh(Site s, Celestial body)
    {
        int deckStage = s.StageIndex(st => st.Name == "Deck");
        bool deck = s.Bp.LandingPad && deckStage >= 0 && s.Stage > deckStage;
        if (PadMeshCache.TryGetValue(s.Id, out var hit) && Math.Abs(hit.prog - s.PadProgress) < 0.01 && hit.deck == deck) return hit.tris;
        var tris = new List<double4x4>();
        double top = BaseWorld.PadTopNow(s), depth = top - s.PadLow + 0.3, berm = BaseWorld.Berm(s);
        double2 c = s.Bp.PadCentre, h = s.Bp.PadHalf;
        // far enough for the banks and the ramp to reach the ground (their slope goes on until they meet it)
        double ext = Math.Min(4 * berm + 2, 40);
        double x0 = c.X - h.X - ext, x1 = c.X + h.X + ext, y0 = c.Y - h.Y - ext, y1 = c.Y + h.Y + ext;
        if (s.Bp.LandingPad) y0 = Math.Min(y0, c.Y - h.Y - Math.Min(3 * BaseWorld.RampRunFor(depth, berm) + 10, 90));
        const double step = 1.0;
        int nx = (int)Math.Ceiling((x1 - x0) / step), ny = (int)Math.Ceiling((y1 - y0) / step);
        var pp = new double3[nx + 1, ny + 1];      // on the pad's surface (its slopes carried on under the ground)
        var f = new double[nx + 1, ny + 1];        // how far the pad stands over the natural ground (+: over it)
        double rad = body.MeanRadius;
        BaseWorld.RawTerrain = true;
        try
        {
            for (int i = 0; i <= nx; i++)
                for (int j = 0; j <= ny; j++)
                {
                    double x = x0 + i * step, y = y0 + j * step;
                    double3 dir = double3.Normalize(s.ToCcf(new double3(x, y, 0)));
                    double raw = body.GetTerrainHeightFromDirCcf(dir, true);
                    double pad = BaseWorld.PadSurface(s, x, y);
                    if (double.IsNegativeInfinity(pad)) pad = raw - 2;
                    f[i, j] = pad - raw;
                    pp[i, j] = s.ToLocal(dir * (rad + pad));
                }
        }
        finally { BaseWorld.RawTerrain = false; }
        // each lattice triangle cut where the pad meets the ground (marching triangles): the edge of the fill follows the line where its slope enters
        // the ground, 4 cm under it, instead of 1 m steps (11-11: "como dientes de sierra")
        var poly = new List<double3>(5);
        void Cut((int i, int j) A, (int i, int j) B, (int i, int j) C)
        {
            var v = new[] { A, B, C };
            poly.Clear();
            for (int k = 0; k < 3; k++)
            {
                var (pi, pj) = v[k];
                var (qi, qj) = v[(k + 1) % 3];
                double fp = f[pi, pj], fq = f[qi, qj];
                if (fp > 0) poly.Add(pp[pi, pj]);
                if (fp > 0 != fq > 0)
                {
                    double t = fp / (fp - fq);
                    double3 x = pp[pi, pj] + (pp[qi, qj] - pp[pi, pj]) * t;
                    x.Z -= 0.04;
                    poly.Add(x);
                }
            }
            for (int k = 1; k + 1 < poly.Count; k++) Tri(tris, poly[0], poly[k], poly[k + 1]);
        }
        for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                if (!(f[i, j] > 0 || f[i + 1, j] > 0 || f[i, j + 1] > 0 || f[i + 1, j + 1] > 0)) continue;
                if (deck)
                {
                    // under the deck's sintered pieces (to 11 m): hidden, not drawn
                    double ax = x0 + i * step - c.X, ay = y0 + j * step - c.Y, dr = s.Bp.DeckR > 0 ? s.Bp.DeckR - 0.03 : 10.97 * BaseCatalog.PadK, r2 = dr * dr;
                    if (ax * ax + ay * ay < r2 && (ax + step) * (ax + step) + ay * ay < r2 && ax * ax + (ay + step) * (ay + step) < r2
                        && (ax + step) * (ax + step) + (ay + step) * (ay + step) < r2) continue;
                }
                // split along the diagonal that bends least
                if (Math.Abs(pp[i, j].Z - pp[i + 1, j + 1].Z) <= Math.Abs(pp[i + 1, j].Z - pp[i, j + 1].Z)) { Cut((i, j), (i + 1, j), (i + 1, j + 1)); Cut((i, j), (i + 1, j + 1), (i, j + 1)); }
                else { Cut((i, j), (i + 1, j), (i, j + 1)); Cut((i + 1, j), (i + 1, j + 1), (i, j + 1)); }
            }
        PadMeshCache[s.Id] = (s.PadProgress, deck, tris);
        return tris;
    }

    /// <summary>The matrix that maps the unit triangle (0,0,0) (1,0,0) (0,1,0) onto p0 p1 p2, its +Z onto their normal (row vectors).</summary>
    private static void Tri(List<double4x4> l, double3 p0, double3 p1, double3 p2)
    {
        double3 e1 = p1 - p0, e2 = p2 - p0, n = double3.Cross(e1, e2);
        if (n.LengthSquared() < 1e-12) return;
        n = double3.Normalize(n);
        if (n.Z < 0) { (e1, e2) = (e2, e1); n = -n; }
        l.Add(new double4x4(e1.X, e1.Y, e1.Z, 0, e2.X, e2.Y, e2.Z, 0, n.X, n.Y, n.Z, 0, p0.X, p0.Y, p0.Z, 1));
    }

    // ------------------------------------------------------------------ the frame: a site's local frame to the camera's ego frame
    private static Vehicle? _ref;

    internal static double4x4? SiteToEgo(Camera cam, Site s, Celestial body, double lift = 0, double cull = CullM)
    {
        if (_ref == null || _ref.IsDisposed || _ref.Parent != body) _ref = BaseWorld.Vehicles().FirstOrDefault(v => !v.IsDisposed && v.Parent == body);
        if (_ref == null) return null;
        _onMars = body.Id == "Mars";
        doubleQuat ccf2Cce = body.GetCcf2Cce();
        double3 ego = cam.GetPositionEgo(_ref) + (s.Origin + s.Up * lift - Optimus.CcfOf(_ref)).Transform(ccf2Cce);
        if (ego.Length() > Reach(cam, cull)) return null;
        doubleQuat q = doubleQuat.Concatenate(s.Rot, ccf2Cce);
        return double4x4.CreateFromQuaternion(q) * double4x4.CreateTranslation(ego);
    }

    private static void DrawPostfix(IViewport viewport, int frameIndex)
    {
        if (Universe.CurrentSystem == null || Models() == null) return;
        try
        {
            Camera cam = viewport.GetCamera(); _lens = Lens(cam);
            using (Perf.T("draw.sites"))
                foreach (Site s in Sites)
                {
                    if (BodyOf(s) is not Celestial body) continue;
                    if (SiteToEgo(cam, s, body) is not double4x4 w) continue;
                    DrawSite(s, body, w, viewport, frameIndex);
                }
            // the placing preview: the finished building where it would go
            if (Ghost is Site g && BaseUi.Placing && BodyOf(g) is Celestial gb && SiteToEgo(cam, g, gb) is double4x4 gw)
            {
                // KSA's part highlight (Content/Core/Shaders/Mesh/MeshIndirect.frag): bit 0 tints half red, bit 10 makes it green
                _flags = 1 | (GhostFits ? 1 << 10 : 0);
                try { DrawSite(g, gb, gw, viewport, frameIndex); } finally { _flags = 0; }
            }
            using (Perf.T("draw.racks")) DrawRacks(cam, viewport, frameIndex);
            using (Perf.T("draw.cables")) DrawCables(cam, viewport, frameIndex);
            using (Perf.T("draw.vaults")) BaseFluids.DrawVaults(cam, viewport, frameIndex);
            using (Perf.T("draw.mars")) { MarsBase.MarsSqd.Draw(cam, viewport, frameIndex); MarsBase.FuelFarmFx.Draw(cam, viewport, frameIndex); }
            using (Perf.T("draw.mining")) MiningDraw.Draw(cam, viewport, frameIndex);
            using (Perf.T("draw.plantfx")) PlantFx.Draw(cam, viewport, frameIndex);
        }
        catch (Exception ex) { Log.Debug($"Base draw: {ex.Message}"); }
    }

    private sealed class T2State { public double Mast, Array, Yaw; public int Frame = -1; public double Wall; }
    private static readonly Dictionary<int, T2State> T2States = new();

    /// <summary>The T2 solar mast's pose (11-14): how far the mast's stack is still down (bottom-jacked: a 3 m section a step), how far the array is
    /// (hoisted a row a step while it is built, ArrayDrop lower for the row being hung), and its yaw after the Sun (the array faces local +Y; held
    /// while the Sun is down, still while it is built). Eased so nothing jumps: 0.4 m/s, 3 deg/s; a site seen for the first time takes its pose at once.</summary>
    private static (double mast, double array, double yaw) T2Pose(Site s, int frame)
    {
        bool fresh = !T2States.TryGetValue(s.Id, out T2State? st);
        st ??= T2States[s.Id] = new T2State();
        if (!fresh && st.Frame == frame) return (st.Mast, st.Array, st.Yaw);
        int mastStage = s.StageIndex(x => x.Name == "Mast"), arrStage = s.StageIndex(x => x.Name == "Array");
        // the T2 mast and the T3 tower (11-17) are built the same way, at their own sizes
        bool t3 = s.Bp.Id == "solar_t3";
        int nSec = t3 ? BaseCatalog.T3NSec : BaseCatalog.NSec, nRows = t3 ? BaseCatalog.T3Rows : BaseCatalog.ArrayRows, nCols = t3 ? BaseCatalog.T3Cols : BaseCatalog.ArrayCols;
        double secH = t3 ? BaseCatalog.T3SecH : BaseCatalog.SecH, rowP = t3 ? BaseCatalog.T3RowP : BaseCatalog.RowP, drop = t3 ? 2.0 : BaseCatalog.ArrayDrop;
        int secModel = t3 ? G.T3MastSection : G.T2MastSection, modModel = t3 ? G.T3Cassette : G.T2PvModule;
        int secDone = nSec, rowsDone = nRows;
        if (!s.Complete && mastStage >= 0 && s.Stage <= mastStage)
            secDone = s.Stage < mastStage ? 0 : s.Bp.Stages[mastStage].Elements.Select((e, i) => (e, i)).Count(x => x.e.Model == secModel && s.Elements[mastStage][x.i].Done);
        if (!s.Complete && arrStage >= 0 && s.Stage <= arrStage)
            rowsDone = s.Stage < arrStage ? 0 : s.Bp.Stages[arrStage].Elements.Select((e, i) => (e, i)).Count(x => x.e.Model == modModel && s.Elements[arrStage][x.i].Done) / nCols;
        double tMast = -secH * (nSec - secDone);
        double tArr = rowsDone >= nRows && (s.Complete || s.Stage > arrStage || ArrayGuideDone(s, arrStage)) ? 0
            : -rowP * (nRows - rowsDone) - drop;
        double tYaw = st.Yaw;
        if (s.Complete && BaseWorld.SunLocal(s) is double3 sun && sun.Z > -0.02 && sun.X * sun.X + sun.Y * sun.Y > 1e-8) tYaw = Math.Atan2(-sun.X, sun.Y);
        double wall = Environment.TickCount64 / 1000.0;
        if (fresh) { st.Mast = tMast; st.Array = tArr; st.Yaw = s.Complete ? tYaw : 0; }
        else
        {
            double dt = Math.Clamp(wall - st.Wall, 0, 0.25);
            st.Mast += Math.Clamp(tMast - st.Mast, -0.4 * dt, 0.4 * dt);
            st.Array += Math.Clamp(tArr - st.Array, -0.4 * dt, 0.4 * dt);
            double dy = Math.IEEERemainder(tYaw - st.Yaw, 2 * Math.PI);
            // 11-20 (user: with high warp they stop facing the Sun, they catch up when it drops): the drive turns 3 deg/s of SIM time - the Sun
            // swings across faster than 3 deg a real second under warp; at x1 as before
            double sp = 1;
            try { sp = Math.Max(1, Universe.GetSimulationSpeed()); } catch { }
            double turn = 0.052 * dt * sp;
            st.Yaw = Math.IEEERemainder(st.Yaw + Math.Clamp(dy, -turn, turn), 2 * Math.PI);
        }
        st.Wall = wall;
        st.Frame = frame;
        return (st.Mast, st.Array, st.Yaw);
    }

    private static bool ArrayGuideDone(Site s, int arrStage)
    {
        if (arrStage < 0 || s.Stage != arrStage) return false;
        var els = s.Bp.Stages[arrStage].Elements;
        for (int i = 0; i < els.Count; i++) if (els[i].Model is G.T2ArrayGuide or G.T3ArrayGuide) return s.Elements[arrStage][i].Done;
        return false;
    }

    private static void DrawSite(Site s, Celestial body, double4x4 w, IViewport vp, int frame)
    {
        // a pipeline (11-17): its trenches, buried sections and markers along its route
        if (s.Kind == "pipe") { BaseFluids.DrawLine(s, body, w, vp, frame); return; }
        // a machine being put together (12-23): all its pieces in the machine's own frame, on the ground's slope as it will stand
        bool asm = BaseCatalog.IsAsm(s.Bp.Id);
        if (asm) w = Local(double3.Zero, doubleQuat.Concatenate(MiningMachines.AsmRot(s, body), doubleQuat.Inverse(s.Rot)), One) * w;
        if (s.Bp.Ports.Count > 0) BaseFluids.DrawPorts(s, body, w, vp, frame, at => GroundZ(s, body, at));
        // the pad: its top at the level reached so far (the site's floor is the finished pad top)
        if (s.Bp.HasPad && s.PadProgress > 0)
        {
            // the ground of the pad, its slopes and its ramp: one continuous mesh from the physics' own heights (11-10: "no separation between layers")
            int tri = s.Body == "Mars" && _models?[MarsBase.MarsSite.Tri] != null ? MarsBase.MarsSite.Tri : G.PadTri;
            foreach (double4x4 t in PadMesh(s, body)) Put(tri, t * w, vp, frame);
        }
        if (s == Ghost && s.Bp.Id == "mars_sqd") MarsBase.MarsSqd.DrawGhost(s, body, w, vp, frame);
        if (s == Ghost && s.Bp.Id == MarsBase.MarsWorks.FarmId) MarsBase.FuelFarmFx.DrawGhost(s, w, vp, frame);
        int groundStage = s.StageIndex(st => st.Ground);
        // parts laid ready at the feet of their elements by the haulers
        for (int si = s.Stage; si < Math.Min(s.Bp.Stages.Count, s.Stage + 2); si++)
        {
            if (s.Complete) break;
            StageDef rs = s.Bp.Stages[si];
            for (int i = 0; i < rs.Elements.Count; i++)
            {
                Element re = s.Elements[si][i];
                if (!re.Delivered || re.Done || re.By != null && BaseJobs.Of(re.By) is { Step: 3 }) continue;
                ElementDef e = rs.Elements[i];
                double3 at = BaseJobs.DropLocal(e);
                Put(BaseCatalog.Of(e.Needs).Model, M(at, doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), 0.3), One) * w, vp, frame);
            }
        }
        for (int si = 0; si < s.Bp.Stages.Count && si <= s.Stage; si++)
        {
            StageDef st = s.Bp.Stages[si];
            Element[] els = s.Elements[si];
            for (int i = 0; i < st.Elements.Count; i++)
            {
                ElementDef e = st.Elements[i];
                if (e.Model < 0) continue;
                bool done = els[i].Done;
                bool working = !done && els[i].By is Optimus.Bot b && b.WorkKind != Work.None && BaseJobs.Of(b) is { Step: 3 };
                if (!done && !working) continue;
                if (e.Temporary)
                {
                    // the tripod: only while its stage lasts; a building's stakes until its ground is done
                    if (e.Model is G.ToolTripod or G.ToolStand or G.ToolStandHigh && si < s.Stage) continue;
                    if (e.Model == G.ToolStake && s.Kind != "zone" && (groundStage < 0 ? s.Stage > si + 1 : s.Stage > groundStage)) continue;
                }
                double3 at = e.At;
                if (!asm && (s.Kind == "zone" || !s.Bp.HasPad || si <= groundStage)) at.Z += GroundZ(s, body, e.At);
                if (e.Model == G.ToolStake) at.Z -= 0.15;
                // being worked: it comes into place (a little above, settling) - the airlock doors open per the habitat
                if (working) at.Z += 0.15 * (1 - Math.Min(1, (BaseJobs.Of(els[i].By!)?.T ?? 0) / Math.Max(1, e.Seconds)));
                double3 sc = e.Scale;
                doubleQuat rot = e.Rot;
                if (e.Lift > 0 || e.Track)
                {
                    // the T2 solar mast (11-14): the stack jacked up section by section, the array hoisted row by row, turning after the Sun once built
                    var (pm, pa, yaw) = T2Pose(s, frame);
                    at.Z += e.Lift == 1 ? pm : e.Lift == 2 ? pa : 0;
                    if (e.Track && Math.Abs(yaw) > 1e-6)
                    {
                        double c = Math.Cos(yaw), sn = Math.Sin(yaw);
                        at = new double3(at.X * c - at.Y * sn, at.X * sn + at.Y * c, at.Z);
                        rot = doubleQuat.Concatenate(rot, doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw));
                    }
                }
                // the sphere's upper gores sit on its equator (11-17: drawn turned over about it)
                if (s.Hab is Hab hab && e.Model == G.HabDoor)
                {
                    // swung on its hinges, 100 degrees, into the airlock (outer) or into the cabin (inner): flat against the wall, clear of the way (eased)
                    bool outer = e.Name == "outer door";
                    double open = outer ? hab.OuterOpen : hab.InnerOpen;
                    if (!s.Complete) open = 1;
                    double eased = open * open * (3 - 2 * open);
                    rot = doubleQuat.Concatenate(rot, doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), eased * 100 * Math.PI / 180));
                }
                Put(e.Model, M(at, rot, sc) * w, vp, frame);
            }
        }
        // the tape between a zone's (or a survey's) stakes, in the order they went in round the pad
        DrawTape(s, body, w, vp, frame);
        if (s.Kind == "zone")
        {
            if (s.Complete)
            {
                double3 sp = new(-s.ZoneHx - 0.6, -s.ZoneHy, 0);
                sp.Z = GroundZ(s, body, sp);
                Put(BaseCatalog.ZoneSign(s.Zone), M(sp, doubleQuat.Identity, One) * w, vp, frame);
            }
            foreach (Slot sl in s.Slots) DrawSlot(s, body, sl, w, vp, frame);
        }
        if (s.Bp.Id is "plant" or "printer" or "refinery_t2" or "drill_t1" or "drill_t2" or "splitter" or "fuel_plant" or "nuke_t4" or ColonyKit.BpId) foreach (Slot sl in s.Slots) if (!sl.Yard) DrawSlot(s, body, sl, w, vp, frame);
        if (s.Demolish && s.Kind != "zone") foreach (Slot sl in s.Slots) if (sl.Yard) DrawSlot(s, body, sl, w, vp, frame);      // the parts taken off, beside it
        if (s.Bp.Id == "warehouse") DrawStoreLift(s, body, w, vp, frame);      // the machines' output racks
    }

    private static readonly HashSet<(int, int)> TapeLogged = new();

    private static void DrawTape(Site s, Celestial body, double4x4 w, IViewport vp, int frame)
    {
        StageDef? survey = s.Bp.Stages.FirstOrDefault(st => st.Name == "Survey");
        if (survey == null) return;
        int si = s.Bp.Stages.IndexOf(survey);
        int groundStage = s.StageIndex(st => st.Ground);
        if (s.Kind != "zone" && groundStage >= 0 && s.Stage > groundStage) return;
        var stakes = new List<double3>();
        for (int i = 0; i < survey.Elements.Count; i++)
            if (survey.Elements[i].Model == G.ToolStake && (si < s.Stage || s.Elements[si][i].Done))
            {
                double3 p = survey.Elements[i].At;
                p.Z += GroundZ(s, body, p);
                stakes.Add(p);
            }
        if (stakes.Count < 2) return;
        int n = stakes.Count == 4 ? 4 : stakes.Count - 1;
        for (int k = 0; k < n; k++)
        {
            double3 a = stakes[k], b = stakes[(k + 1) % stakes.Count];
            a.Z -= 0.15; b.Z -= 0.15;
            double3 d = b - a;
            double len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
            if (len < 0.1) continue;
            double yaw = Math.Atan2(-d.X, d.Y);
            doubleQuat q = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw);
            double3 step = d / len;
            // 1 m pieces, the model never stretched; the last one ends at the stake
            int pieces = (int)Math.Ceiling(len);
            double3 flat = new double3(d.X, d.Y, 0) / len;
            for (int pc = 0; pc < pieces; pc++)
            {
                // each piece from the ground under its start to the ground under its end (11-10: straight between stakes it sank into rises)
                double3 pa = a + flat * Math.Min(pc, len - 1), pb = pa + flat;
                double za = GroundZ(s, body, pa) - 0.15, zb = GroundZ(s, body, pb) - 0.15;
                pa.Z = za;
                doubleQuat pq = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(zb - za, 1.0)), q);
                Put(G.Tape, M(pa, pq, One) * w, vp, frame);
            }
            if (TapeLogged.Add((s.Id, k)))
            {
                double3 egoA = new double3(w.M41, w.M42, w.M43);
                Log.Info($"Base tape {s.Name} #{k}: from {a.X:0.0},{a.Y:0.0},{a.Z:0.00} to {b.X:0.0},{b.Y:0.0}, {len:0.0} m; site {egoA.Length():0} m from the camera");
            }
        }
    }

    /// <summary>A slot's stack: beams in layers of four (crossed), plates flat in a pile, kits and footings side by side and stacked two high.</summary>
    /// <summary>The colony store's lift (11-19, Warehouse): the deck with its loads while the door is not shut, the roller door rolled as far as it is,
    /// the sheave turning, the ropes from the spreader to the roof.</summary>
    private static void DrawStoreLift(Site s, Celestial body, double4x4 w, IViewport vp, int frame)
    {
        int lift = s.StageIndex(st => st.Name == "Lift");
        int hh = s.StageIndex(st => st.Name == "Headhouse");
        if (s.Stage <= hh && !s.Complete) return;
        Warehouse.Lift l = Warehouse.Of(s);
        double sheave = s.Complete ? l.Sheave / 0.9 : 0;
        Put(G.WhSheave, M(new double3(0, 0, WarehouseLayout.SheaveZ), doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), sheave), One) * w, vp, frame);
        if (!s.Complete && s.Stage <= lift) return;
        double door = s.Complete ? l.Door : 0;
        if (door < 0.999 || !s.Complete)
        {
            double dz = WarehouseLayout.DeckZ;
            Put(G.WhPlatform, M(new double3(0, 0, dz), doubleQuat.Identity, One) * w, vp, frame);
            double top = WarehouseLayout.Eave + 0.3, rope = top - (dz + WarehouseLayout.SpreaderTop);
            foreach (double y in new[] { -0.9, 0.9 })
                Put(G.WhCable, M(new double3(0, y, dz + WarehouseLayout.SpreaderTop), doubleQuat.Identity, new double3(1, 1, rope)) * w, vp, frame);
            foreach (Slot sl in s.Slots) DrawSlot(s, body, sl, w, vp, frame, dz);
        }
        // the roller door: hanging from its drum, rolled up as far as it is open
        if (door > 0.02)
            Put(G.WhDoor, M(new double3(0, -WarehouseLayout.HouseHy - 0.03, WarehouseLayout.DoorH + 0.06), doubleQuat.Identity, new double3(1, 1, door)) * w, vp, frame);
    }

    private static void DrawSlot(Site s, Celestial body, Slot sl, double4x4 w, IViewport vp, int frame, double? zFix = null)
    {
        if (sl.Item == Item.None || sl.Count <= 0) return;
        // 11-19 (user: 10-15 fps at x1 with full stockpiles): each item is its own instance - thousands of ingots and bottles a frame. Far off
        // they are specks: none past SlotFarM, only the bottom layers past SlotMidM (the stack's footprint stays, its height does not matter there)
        double ex = sl.At.X * w.M11 + sl.At.Y * w.M21 + sl.At.Z * w.M31 + w.M41, ey = sl.At.X * w.M12 + sl.At.Y * w.M22 + sl.At.Z * w.M32 + w.M42,
               ez = sl.At.X * w.M13 + sl.At.Y * w.M23 + sl.At.Z * w.M33 + w.M43;
        double far2 = (ex * ex + ey * ey + ez * ez) / (_lens * _lens);
        if (far2 > SlotFarM * SlotFarM) return;
        int count = far2 > SlotMidM * SlotMidM ? Math.Min(sl.Count, 6) : sl.Count;
        ItemDef d = BaseCatalog.Of(sl.Item);
        double z0 = zFix ?? GroundZ(s, body, sl.At);
        for (int k = 0; k < count; k++)
        {
            double3 at;
            doubleQuat r = doubleQuat.Identity;
            switch (sl.Item)
            {
                case Item.Beam:
                {
                    int layer = k / 4, pos = k % 4;
                    at = new double3(-0.33 + pos * 0.22, 0, z0 + layer * 0.125);
                    break;
                }
                case Item.Plate:
                    at = new double3(0, 0, z0 + k * 0.115);
                    break;
                case Item.Footing:
                    at = new double3(k % 2 == 0 ? -0.27 : 0.27, (k / 2 % 2 == 0 ? -0.4 : 0.4), z0 + k / 4 * 0.33);
                    break;
                case Item.O2Bottle or Item.H2Bottle or Item.WaterBottle:
                    // lying side by side across the place, three to a layer, two layers
                    at = new double3(0, -0.62 + (k % 3) * 0.31, z0 + k / 3 * 0.30);
                    break;
                case Item.IngotFe or Item.IngotAl or Item.IngotTi or Item.IngotSi or Item.IngotAlSi or Item.IngotCu:
                    // stacked crosswise as in a foundry: three to a layer, each layer turned a quarter
                {
                    int layer = k / 3, pos = k % 3;
                    bool turn = layer % 2 == 1;
                    at = turn ? new double3(-0.26 + pos * 0.26, 0, z0 + layer * 0.095) : new double3(0, -0.26 + pos * 0.26, z0 + layer * 0.095);
                    r = turn ? doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2) : doubleQuat.Identity;
                    break;
                }
                case Item.IronCrate or Item.TiO2Crate or Item.AnorthiteCrate or Item.FeedCrate:
                    // two side by side along the place, three high
                    at = new double3(0, k % 2 == 0 ? -0.32 : 0.32, z0 + k / 2 * 0.35);
                    r = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2);
                    break;
                default:
                    at = new double3(0, k % 2 == 0 ? -0.45 : 0.45, z0 + k / 2 * 0.52);
                    r = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2);
                    break;
            }
            Put(d.Model, M(sl.At + at, r, One) * w, vp, frame);
        }
    }

    /// <summary>The natural ground's height at a local point, against the site's floor (zones and padless sites follow the ground). Cached per point.</summary>
    private static readonly Dictionary<(int, long, long), double> GroundCache = new();

    internal static double GroundZ(Site s, Celestial body, double3 local)
    {
        var key = (s.Id, (long)Math.Round(local.X * 20), (long)Math.Round(local.Y * 20));
        if (GroundCache.TryGetValue(key, out double z)) return z;
        double3 p = s.ToCcf(new double3(local.X, local.Y, 0));
        double3 dir = double3.Normalize(p);
        double h = body.MeanRadius + body.GetTerrainHeightFromDirCcf(dir, true);
        z = h - p.Length();
        if (GroundCache.Count > 20000) GroundCache.Clear();
        GroundCache[key] = z;
        return z;
    }

    public static void ForgetGround() { GroundCache.Clear(); CableCache.Clear(); }

    /// <summary>The cables, as far as laid (user 11-10: "tienen que ser cables, no trocitos... que se doblen"): one smooth line - a point every 0.5 m along
    /// the route, each on the ground there, with a slow hand-laid wander - and a tube from each point exactly to the next (the ends always meet).</summary>
    private static void DrawCables(Camera cam, IViewport vp, int frame)
    {
        foreach (BasePower.Cable c in BasePower.Cables)
        {
            if (c.Laid < 0.05 || Sites.FirstOrDefault(x => x.Id == c.A) is not Site s || BodyOf(s) is not Celestial body) continue;
            if (SiteToEgo(cam, s, body) is not double4x4 w) continue;
            List<double3> pts = CablePoints(c, s, body);
            for (int i = 1; i < pts.Count; i++)
            {
                double3 a = pts[i - 1], b = pts[i];
                double3 d = b - a;
                double len = d.Length();
                if (len < 1e-3) continue;
                double run = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                double yaw = Math.Atan2(-d.X, d.Y), pitch = Math.Atan2(d.Z, run);
                doubleQuat q = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), pitch), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw));
                Put(G.Cable, M(a, q, new double3(1, len, 1)) * w, vp, frame);
            }
        }
    }

    private static readonly Dictionary<int, (double laid, List<double3> pts)> CableCache = new();

    /// <summary>The cable's points in its first site's frame, as a laid rope (user 11-10: "como una cuerda, natural"): every 0.33 m along the route,
    /// wandering in slow irregular curves (three waves of different lengths, its own phases), lying on the ground but bridging the small dips as a rope
    /// under a little tension does (relaxed toward the line of its neighbours, never under the ground, never more than 12 cm over it), and rising at each
    /// end into the junction's gland. Cached until it grows or the ground changes.</summary>
    private static List<double3> CablePoints(BasePower.Cable c, Site s, Celestial body)
    {
        if (CableCache.TryGetValue(c.Id, out var hit) && Math.Abs(hit.laid - c.Laid) < 0.25 && GroundCache.Count > 0) return hit.pts;
        var pts = new List<double3>();
        var ground = new List<double>();
        double3 prevDir = new(0, 1, 0);
        var rng = new Random(c.Id * 7919);
        double p1 = rng.NextDouble() * 6.3, p2 = rng.NextDouble() * 6.3, p3 = rng.NextDouble() * 6.3;
        const double step = 0.33, R = 0.022;
        for (double dd = 0; ; dd += step)
        {
            double at = Math.Min(dd, c.Laid);
            double3 p = s.ToLocal(BasePower.Along(c, at).at);
            double3 q = s.ToLocal(BasePower.Along(c, Math.Min(c.Length, at + 0.5)).at);
            double3 dir = new(q.X - p.X, q.Y - p.Y, 0);
            if (dir.LengthSquared() > 1e-8) prevDir = double3.Normalize(dir);
            double ends = Math.Min(1, Math.Min(at, c.Length - at) / 1.5);
            double wob = ends * (0.10 * Math.Sin(at / 4.1 + p1) + 0.05 * Math.Sin(at / 1.7 + p2) + 0.02 * Math.Sin(at / 0.6 + p3));
            p += new double3(-prevDir.Y, prevDir.X, 0) * wob;
            double gz = GroundZ(s, body, new double3(p.X, p.Y, 0)) + R;
            p.Z = gz;
            pts.Add(p);
            ground.Add(gz);
            if (at >= c.Laid) break;
        }
        // a rope under a little tension: relaxed toward its neighbours' line, held above the ground, never far over it
        for (int it = 0; it < 40; it++)
            for (int i = 1; i < pts.Count - 1; i++)
            {
                double want = (pts[i - 1].Z + pts[i + 1].Z) / 2;
                double z = Math.Max(ground[i], Math.Min(ground[i] + 0.12, pts[i].Z + (want - pts[i].Z) * 0.5));
                pts[i] = new double3(pts[i].X, pts[i].Y, z);
            }
        // the ends: up into the junctions' glands (0.2 m up, 0.12 m in front of the pedestal)
        if (pts.Count >= 2)
        {
            double3 a0 = pts[0], a1 = pts[1];
            double3 back = a0 - a1; back.Z = 0;
            if (back.LengthSquared() > 1e-6) back = double3.Normalize(back);
            pts.Insert(0, a0 + back * 0.12 + new double3(0, 0, 0.18));
            if (c.Laid >= c.Length - 0.05)
            {
                double3 b0 = pts[^1], b1 = pts[^2];
                double3 fwd = b0 - b1; fwd.Z = 0;
                if (fwd.LengthSquared() > 1e-6) fwd = double3.Normalize(fwd);
                pts.Add(b0 + fwd * 0.12 + new double3(0, 0, 0.18));
            }
        }
        CableCache[c.Id] = (c.Laid, pts);
        return pts;
    }

    // ------------------------------------------------------------------ the racks in the crates: over the places, a shelf on each wall with the tools still there
    /// <summary>The racks' shelf: just over the heads of the robots hanging in their places, within reach of one standing in front.</summary>
    public const double RackZ = 2.12;

    private static void DrawRacks(Camera cam, IViewport vp, int frame)
    {
        foreach (Vehicle crate in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (crate.IsDisposed || !OptimusCrate.Is(crate)) continue;
            if (cam.GetPositionEgo(crate).Length() > 120) continue;
            float4x4? wm = crate.GetWorldMatrix(cam);
            if (wm == null) continue;
            float4x4 a2e = wm.Value;
            a2e.Translation -= float3.Transform(crate.CenterOfMassAsmbF, a2e) - a2e.Translation;
            // the crate's Blender frame (X across, Y along, Z up) to its part frame (X up, Y along, Z across)
            double4x4 cb = double4x4.CreateFromQuaternion(KittenJeb.Modules.DockJets.FromAxes(new double3(0, 0, -1), new double3(0, 1, 0), new double3(1, 0, 0)));
            double4x4 w = cb * a2e.ToDouble();
            int[] rack = BaseJobs.RackOf(crate);
            double hw = OptimusCrateGeo.W / 2 - OptimusCrateGeo.Wall;
            int slot = 0;
            for (int side = 0; side < 2; side++)
            {
                double sx = side == 0 ? -1 : 1;
                doubleQuat face = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), sx < 0 ? -Math.PI / 2 : Math.PI / 2);
                double3 at = new(sx * (hw - 0.01), 0, RackZ);
                Put(G.ToolRack, M(at, face, One) * w, vp, frame);
            }
            // the pallet jacks, folded, standing against the end walls beside the doors
            double hl = OptimusCrateGeo.L / 2 - OptimusCrateGeo.Wall;
            for (int n = 0; n < rack[(int)Tool.PalletJack] && n < 2; n++)
            {
                double ey = n == 0 ? -1 : 1;
                doubleQuat up = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), -Math.PI / 2), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), ey > 0 ? Math.PI : 0));
                Put(G.ToolJackFolded, M(new double3(0.86, ey * (hl - 0.03), OptimusCrateGeo.ZF + 0.12), up, new double3(0.75, 0.75, 0.75)) * w, vp, frame);
            }
            // the tools still on the racks, in their cradles (left rack first)
            for (int t = 1; t < BaseCatalog.Tools.Length; t++)
                for (int n = 0; n < (t == (int)Tool.PalletJack ? 0 : rack[t]); n++)
                {
                    int side = slot / 7 % 2, pos = slot % 7;
                    slot++;
                    double sx = side == 0 ? -1 : 1;
                    double y = -1.08 + pos * 0.36;
                    double3 at = new(sx * (hw - 0.22), sx < 0 ? -y : y, RackZ + 0.03);
                    doubleQuat r = doubleQuat.Identity;          // lying along the shelf: nothing reaches back through the wall (11-10: the welders' cables showed outside)
                    int model = BaseCatalog.Tools[t].Model;
                    double s = model == G.ToolCompactor ? 0.45 : model is G.ToolPick or G.ToolShovel ? 0.5 : 1.0;      // the big ones folded
                    if (model == G.ToolSurveyor) at.Z += 0.30;
                    Put(model, M(at, r, new double3(s, s, s)) * w, vp, frame);
                }
        }
    }

    /// <summary>A pallet of a light material on the jack's forks (12-23): as many as it carries, stacked as in the stockpiles.</summary>
    private static void JackLoad(Optimus.Bot b, double4x4 r2e, IViewport vp, int frame)
    {
        ItemDef d = BaseCatalog.Of(b.Carry);
        int n = Math.Clamp(BaseJobs.Of(b)?.N ?? 1, 1, d.PerSlot);
        doubleQuat turn = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2);
        double k75 = b.Carry is Item.KitInterior or Item.KitSolar ? 0.6 : 0.8;
        for (int k = 0; k < n; k++)
        {
            double3 at;
            doubleQuat r = doubleQuat.Identity;
            if (Works.IsIngot(b.Carry)) { bool t = k / 3 % 2 == 1; double o = (k % 3 - 1) * 0.26; at = t ? new double3(o, 0, k / 3 * 0.095) : new double3(0, o, k / 3 * 0.095); if (t) r = turn; }
            else if (b.Carry == Item.Beam) at = new double3(-0.33 + k % 4 * 0.22, 0, k / 4 * 0.125);
            else if (b.Carry == Item.Plate) at = new double3(0, 0, k * 0.115);
            else if (b.Carry is Item.O2Bottle or Item.H2Bottle or Item.WaterBottle) at = new double3(0, (k % 3 - 1) * 0.31, k / 3 * 0.30);
            else { at = new double3(0, n == 1 ? 0 : k % 2 == 0 ? -0.32 : 0.32, k / 2 * 0.36); r = turn; }
            Put(d.Model, M(new double3(0.15, -1.32, 0.07) + at * k75, r, new double3(k75, k75, k75)) * r2e, vp, frame);
        }
    }

    // ------------------------------------------------------------------ what a robot holds (Optimus.DrawCratesPostfix calls this with its robot-to-ego matrix)
    public static void Held(Optimus.Bot b, float4x4 robot2Ego, IViewport vp, int frame)
    {
        if (Models() == null || b.Tool == Tool.None && b.Carry == Item.None && !b.HasJack) return;
        try
        {
            double4x4 r2e = robot2Ego.ToDouble();
            OptimusAnim a = b.Anim;
            // the hand: the fist below the wrist joint
            ORt hand = a.Seg[OptimusAnim.HdR];
            double3 fist = hand.Apply(new double3(0, 0.0, -0.075));
            if (b.Tool != Tool.None && !(b.Tool == Tool.Surveyor && b.WorkKind == Work.Survey))
            {
                int model = BaseCatalog.Of(b.Tool).Model;
                if (b.Tool == Tool.Compactor)
                {
                    // pushed along in front, its handle in both hands
                    Put(model, M(new double3(0, 0.97, 0), doubleQuat.Identity, One) * r2e, vp, frame);
                }
                else
                {
                    // the grip in the fist: held tools point along the forearm's normal (drill nose forward when the forearm is level); the surveyor hangs from its handle
                    doubleQuat off = b.Tool == Tool.Surveyor ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), -Math.PI / 2);
                    doubleQuat q = doubleQuat.Concatenate(off, hand.R);
                    if (b.Tool == Tool.Surveyor) q = doubleQuat.Identity;
                    Put(model, M(fist, q, One) * r2e, vp, frame);
                    if (b.Tool == Tool.Welder && b.WorkKind == Work.Weld && a.WorkW > 0.8 && ((int)(a.WorkT * 23) % 5) != 0)
                    {
                        double3 tip = fist + new double3(0, 0.255, 0.09).Transform(q);
                        double flick = 0.7 + 0.6 * ((int)(a.WorkT * 37) % 3) / 2.0;
                        Put(G.Spark, M(tip, doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), a.WorkT * 9), new double3(flick, flick, flick)) * r2e, vp, frame);
                    }
                }
            }
            bool onJack = false;
            if (b.HasJack)
            {
                double since = Optimus.Clock - b.JackOutAt;
                var js = new double3(0.75, 0.75, 0.75);
                if (b.At != Optimus.Where.Out)
                    Put(G.ToolJackFolded, M(new double3(0, 0.95, 0.30), doubleQuat.Identity, js) * r2e, vp, frame);          // carried folded, forks ahead
                else if (since < 1.6)
                    Put(G.ToolJackFolded, M(new double3(0.10, -0.95, 0), doubleQuat.Identity, js) * r2e, vp, frame);         // being unfolded behind it
                else
                {
                    Put(G.ToolJack, M(new double3(0.15, -0.85, 0), doubleQuat.Identity, js) * r2e, vp, frame);                // pulled by its tiller
                    onJack = b.Carry != Item.None;
                    if (onJack && !BaseCatalog.Heavy(b.Carry)) JackLoad(b, r2e, vp, frame);
                    else if (onJack)
                    {
                        ItemDef hd = BaseCatalog.Of(b.Carry);
                        double ks = b.Carry == Item.Footing ? 0.85 : 0.75;
                        Put(hd.Model, M(new double3(0.15, -1.32, 0.07), doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2), new double3(ks, ks, ks)) * r2e, vp, frame);
                    }
                }
            }
            if (b.Carry != Item.None && b.WorkKind != Work.Place && !onJack)
            {
                ItemDef d = BaseCatalog.Of(b.Carry);
                double3 at;
                doubleQuat r = doubleQuat.Identity;
                if (d.Shoulder) at = new double3(0.17, -0.05, 1.05);                         // a beam on the right shoulder, fore and aft
                else if (b.Carry == Item.Plate) { at = new double3(0, 0.36, 0.42); r = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2); }
                else if (b.Carry == Item.Footing) at = new double3(0, 0.32, 0.50);
                else if (b.Carry is Item.IronCrate or Item.TiO2Crate or Item.AnorthiteCrate or Item.FeedCrate) at = new double3(0, 0.34, 0.50);   // a crate in both arms, against the chest
                else if (Works.IsIngot(b.Carry)) { at = new double3(0, 0.33, 0.62); r = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2); }   // an ingot in both hands
                else if (b.Carry is Item.O2Bottle or Item.H2Bottle or Item.WaterBottle) at = new double3(0, 0.30, 0.52);          // a bottle across both arms
                else { at = new double3(0, 0.36, 0.48); r = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI / 2); }
                Put(d.Model, M(at, r, b.Carry is Item.KitAirlock or Item.KitSystems or Item.KitInterior or Item.KitSolar ? new double3(0.7, 0.7, 0.7) : One) * r2e, vp, frame);
            }
        }
        catch (Exception ex) { Log.Debug($"Base held: {ex.Message}"); }
    }
}

internal static class BaseDrawExt
{
    public static double4x4 ToDouble(this float4x4 m) => new(m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);
}
