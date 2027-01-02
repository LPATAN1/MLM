using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// Draws the science kit (pack KJSCI, tools/hls/build_sci.py), instanced like the base: the locker on the airlock deck with what is still in it,
/// the cart (wheels turning) and its load, what each kitten carries, what stands on the elevator's cage, everything set out on the ground (the
/// station's dish turned to where it was aimed), the laid cables with their plugs, the bore holes, the core tubes in the ground and the stones.
/// Also the holding poses: where a carried thing sits in a kitten's frame and where its hands go (SciArms).
/// </summary>
internal static class SciDraw
{
    private static PartModelDynamic[]? _models;
    private static bool _failed;
    private const double CullM = 450, RockCullM = 220;
    private static readonly HashSet<string> _stones = new();

    public static void Apply(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) }),
            postfix: new HarmonyMethod(typeof(SciDraw), nameof(DrawPostfix)));
    }

    private static PartModelDynamic[]? Models()
    {
        if (_models != null || _failed) return _models;
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(SciGeo.Vis);
            if (tpl == null) { _failed = true; Log.Warn("science: KJ_SCIVIS not installed (tools/hls/build_sci.py)"); return null; }
            var root = new Part(tpl.Id, tpl);
            PartTree tree = root.CreateOwnTree();
            tree.ReinitializeDerivedValues();
            var byId = new Dictionary<string, PartModelDynamic>();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
            var arr = new PartModelDynamic[SciGeo.Subparts.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                string id = SciGeo.Subparts[i];
                if (!byId.TryGetValue(id, out PartModelDynamic? pm) && !byId.TryGetValue(id[..^1], out pm)) { _failed = true; Log.Warn($"science: model {id} missing"); return null; }
                arr[i] = pm;
            }
            _models = arr;
            Log.Info($"science: {arr.Length} models ready");
        }
        catch (Exception ex) { _failed = true; Log.Error("science: models", ex); }
        return _models;
    }

    private static IViewport _vp = null!;
    private static int _frame;

    /// <summary>Models from here on are the base's (KJBASE, BaseDraw), not the kit's.</summary>
    public const int BasePack = 10000;

    private static void Put(int model, double4x4 m)
    {
        if (model >= BasePack) { Base.BaseDraw.PutModel(model - BasePack, m, _vp, _frame); return; }
        if (model < 0 || _models == null || model >= _models.Length) return;
        _models[model].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in m), Temperature = 250f, StateBitFlag = _flags }, _vp, _frame);
    }

    /// <summary>One of the kit's models drawn for somebody else (the helmet lamps' lenses), placed in the camera's frame.</summary>
    internal static void Glow(int model, double4x4 m, IViewport vp, int frame)
    {
        if (Models() is { } l && model < l.Length) l[model].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in m), Temperature = 250f }, vp, frame);
    }

    // KSA's part highlight for the thing being placed: bit 0 tints red, bit 10 makes it green (as BaseDraw)
    private static int _flags;

    private static double4x4 M(double3 at, double yaw = 0, double scale = 1) =>
        double4x4.CreateScale(scale) * double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), yaw)) * double4x4.CreateTranslation(at);

    /// <summary>The kit's scale in front of a frame: what is drawn in it (and every offset inside it) at KS.</summary>
    private static readonly double4x4 S = double4x4.CreateScale(KS);

    private static double4x4 Rx(double a) => double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), a));

    // ------------------------------------------------------------------ holding poses (a kitten's frame: feet, X right, Y facing, Z up)
    public readonly record struct Pose(int Model, double4x4 Item, double3? L, double3? R, double3 DirL, double3 DirR);

    private static readonly double3 Fwd = new(0, 1, 0);

    /// <summary>Where a held thing sits and where the hands go.</summary>
    public static Pose HoldPose(KittenEva k, Thing t)
    {
        SciArms.Dims d = SciArms.DimsOf(k);
        KindDef def = Of(t.K);
        var (sx, sy, sh) = Size(t.K);
        sx *= KS; sy *= KS; sh *= KS;
        double sz = d.ShoulderZ, reach = d.Reach, hw = d.HalfWidth;
        double3 back = new(0, 0.55 * d.Hand, 0);            // the wrist is behind the palm
        switch (def.Hold)
        {
            case Hold.Arms:
            {
                double zc = sz - 0.55 * reach;
                double bottom = Math.Max(0.04, zc - sh / 2);
                zc = bottom + Math.Min(sh / 2, sz - bottom - 0.05);
                double fwd = 0.07 + sy / 2;
                double hx = Math.Clamp(sx / 2 + 0.01, hw * 0.55, hw + reach * 0.7);
                return new Pose(def.CarryModel, M(new double3(0, fwd, bottom)), new double3(-hx, fwd, zc) - back * 0.3, new double3(hx, fwd, zc) - back * 0.3,
                    double3.Normalize(new double3(0.6, 1, 0)), double3.Normalize(new double3(-0.6, 1, 0)));
            }
            case Hold.Reel:
            {
                double hz = sz - 0.65 * reach, fwd = 0.06 + 0.25 * reach + 0.12 * KS;
                return new Pose(def.CarryModel, M(new double3(0, fwd, Math.Max(0.02, hz - 0.27 * KS)), Math.PI / 2), new double3(-0.06 * KS, fwd, hz) - back, new double3(0.06 * KS, fwd, hz) - back,
                    new double3(1, 0, 0), new double3(-1, 0, 0));
            }
            case Hold.Drill:
            {
                double hz = sz - 0.55 * reach, fwd = 0.08 + 0.5 * reach;
                double baseZ = Math.Max(0.0, hz - 0.86 * KS);
                return new Pose(def.CarryModel, M(new double3(0, fwd, baseZ)), new double3(-0.20 * KS, fwd - 0.02, baseZ + 0.86 * KS) - back * 0.2,
                    new double3(0.20 * KS, fwd - 0.02, baseZ + 0.86 * KS) - back * 0.2, new double3(-1, 0, 0), new double3(1, 0, 0));
            }
            default:
            {
                double3 grip = new(hw + 0.02, 0.06 + 0.45 * reach, sz - 0.8 * reach);
                double4x4 item = t.K switch
                {
                    Kind.Tongs or Kind.Scoop or Kind.Rake or Kind.Lda => Rx(0.9) * double4x4.CreateTranslation(grip),
                    Kind.CoreTube => double4x4.CreateTranslation(new double3(0, 0, -0.18 * KS)) * double4x4.CreateTranslation(grip),
                    Kind.Gnomon => double4x4.CreateTranslation(new double3(0, 0, -0.20 * KS)) * double4x4.CreateTranslation(grip),
                    Kind.Flag => double4x4.CreateTranslation(new double3(0, 0, -0.32 * KS)) * double4x4.CreateTranslation(grip),
                    Kind.Dust => double4x4.CreateTranslation(new double3(0, 0, -0.40 * KS)) * double4x4.CreateTranslation(grip),
                    _ => double4x4.CreateTranslation(grip),
                };
                return new Pose(def.CarryModel, item, null, grip - back, Fwd, Fwd);
            }
        }
    }

    /// <summary>Pushing a cart: both hands on its grip, wherever the grip is (the wrists a hand behind it).</summary>
    public static (double3 l, double3 r) CartHands(KittenEva k)
    {
        if (SciCart.PushedBy(k.Id) is not Thing cart) return (default, default);
        var (l, r) = SciCart.Grips(k, cart);
        double3 back = new(0, 0.55 * SciArms.DimsOf(k).Hand, 0);
        return (l - back, r - back);
    }

    // ------------------------------------------------------------------ extra things a mini game wants drawn this frame (SciGames)
    public static readonly List<(int model, double4x4 m)> ExtraKitten = new();     // in the controlled kitten's frame
    public static readonly List<(int model, double4x4 m)> ExtraEgo = new();        // ego frame
    public static KittenEva? ExtraOf;

    // ------------------------------------------------------------------ drawing
    private static void DrawPostfix(IViewport viewport, int frameIndex)
    {
        SuitLamps.Frame(viewport, frameIndex);
        Rover.RoverLamps.Frame(viewport);
        if (Universe.CurrentSystem == null || SciWorld.Things.Count == 0 && SciWorld.Rocks.Count == 0) return;
        if (Models() == null) return;
        try
        {
            using (Perf.T("draw.science")) Draw(viewport, frameIndex);
        }
        catch (Exception ex) { Log.Debug($"science draw: {ex.Message}"); }
    }

    private static void Draw(IViewport viewport, int frameIndex)
    {
        _vp = viewport;
        _frame = frameIndex;
        Camera cam = viewport.GetCamera();
        var hosts = new Dictionary<string, Vehicle>();
        var kittens = new Dictionary<string, KittenEva>();
        var rovers = new List<Vehicle>();
        foreach (Vehicle v in Program.VehiclesInFrame)
        {
            if (v.IsDisposed) continue;
            if (Rover.RoverOps.Is(v)) { rovers.Add(v); if (cam.GetPositionEgo(v).Length() < 120) Rover.RoverStow.Draw(v, cam, (t, f) => DrawItem(t, S * f)); continue; }
            if (v is KittenEva k) kittens[k.Id] = k;
            else if (SciWorld.Kits.Contains(v.Id)) hosts[v.Id] = v;
        }
        // the HLS: the locker and what is in it, the cart on the deck, what stands on the cage
        foreach (Vehicle h in hosts.Values)
        {
            if (cam.GetPositionEgo(h).Length() > KittenJeb.Game.Base.BaseDraw.Reach(cam, CullM + 60)) continue;
            if (SciFrames.NoseToEgo(cam, h) is double4x4 n2e)
            {
                SciStow.Draw(h, n2e, (m, f) => Put(m, S * f), (t, f) => DrawItem(t, S * f));
                foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Deck && x.Host == h.Id))
                {
                    double4x4 f = S * SciFrames.NoseModel(t.Local.X, t.Local.Y, t.Local.Z, t.Yaw) * n2e;
                    if (t.K == Kind.Cart) DrawCart(t, f); else DrawItem(t, SciPlace.StandM(t) * f);
                }
                if (SciPlace.Ghost is Thing g && g.W == Where.Deck && g.Host == h.Id)
                    DrawGhost(g, SciFrames.NoseModel(g.Local.X, g.Local.Y, g.Local.Z, g.Yaw) * n2e);
            }
            if (SciPlace.Ghost is Thing gc && gc.W == Where.Cage && gc.Host == h.Id && SciFrames.CageToEgo(cam, h) is double4x4 gm)
                DrawGhost(gc, SciFrames.CageModel(gc.Local, gc.Yaw) * gm);
            if (SciWorld.Things.Any(x => x.W == Where.Cage && x.Host == h.Id) && SciFrames.CageToEgo(cam, h) is double4x4 c2e)
                foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Cage && x.Host == h.Id))
                {
                    double4x4 f = S * SciFrames.CageModel(t.Local, t.Yaw) * c2e;
                    if (t.K == Kind.Cart) DrawCart(t, f); else DrawItem(t, SciPlace.StandM(t) * f);
                }
        }
        var bodies = new Dictionary<string, Celestial?>();
        Celestial? BodyNamed(string id)
        {
            if (!bodies.TryGetValue(id, out Celestial? b)) bodies[id] = b = Universe.CurrentSystem!.All.TryGet(id, out Astronomical? a) ? a as Celestial : null;
            return b;
        }
        // what the kittens carry, push or lay
        foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Held))
        {
            if (!kittens.TryGetValue(t.Holder, out KittenEva? k)) continue;
            if (ExtraOf == k && t.K != Kind.Cart) continue;                  // at work with it: the mini game draws it where it is (12-23: two drills were seen)
            double4x4 k2e = SciFrames.KittenToEgo(cam, k);
            if (SciFrames.Pos(k2e).Length() > KittenJeb.Game.Base.BaseDraw.Reach(cam, CullM)) continue;
            if (t.K == Kind.Cart)
            {
                // pushed: a body of its own on the ground (SciCart.Follow)
                if (BodyNamed(t.Body) is Celestial cb && SciCart.DrawCci(t) is var (cc, cq) && SciFrames.CciToEgo(cam, cb, cc, cq) is double4x4 cf) DrawCart(t, S * cf);
                continue;
            }
            Pose p = HoldPose(k, t);
            DrawItem(t, S * p.Item * k2e);
        }
        if (ExtraOf != null && kittens.ContainsKey(ExtraOf.Id))
        {
            double4x4 k2e = SciFrames.KittenToEgo(cam, ExtraOf);
            foreach (var (model, m) in ExtraKitten) Put(model, S * m * k2e);
        }
        foreach (var (model, m) in ExtraEgo) Put(model, m);
        // on the ground
        foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Ground))
        {
            if (BodyNamed(t.Body) is not Celestial b) continue;
            double4x4 f = S * SciFrames.CcfToEgo(cam, b, t.At, SciFrames.GroundRot(t.At, t.Yaw));
            if (SciFrames.Pos(f).Length() > KittenJeb.Game.Base.BaseDraw.Reach(cam, CullM)) continue;
            DrawGround(t, t.Deployed || t.InGround || t.K == Kind.Cart ? f : SciPlace.StandM(t) * f, cam, b);
        }
        if (SciPlace.Ghost is Thing gg && gg.W == Where.Ground && BodyNamed(gg.Body) is Celestial gbody)
            DrawGhost(gg, SciFrames.CcfToEgo(cam, gbody, gg.At, SciFrames.GroundRot(gg.At, gg.Yaw)));
        foreach (string bid in SciWorld.Things.Where(x => x.K == Kind.Air && x.W == Where.Ground).Select(x => x.Body).Distinct())
            if (BodyNamed(bid) is Celestial ab) SciAir.DrawHoses(cam, ab, bid, Put);
        // cables
        foreach (Cable c in SciWorld.Cables)
        {
            if (BodyNamed(c.Body) is not Celestial b || c.Pts.Count < 2) continue;
            DrawCable(c, b, cam, kittens);
        }
        // the stones round each landed HLS and each rover, once each
        _stones.Clear();
        foreach (Vehicle h in hosts.Values.Concat(rovers))
        {
            if (h.Parent is not Celestial b || !h.Orbit.StateVectors.PositionCci.Equals(h.Orbit.StateVectors.PositionCci)) continue;
            double3 hc = SciFrames.Ccf(h);
            double alt = hc.Length() - b.MeanRadius - b.GetTerrainHeightFromDirCcf(double3.Normalize(hc), true);
            if (alt > 60) continue;
            foreach (RockSpot r in SciWorld.Stones(b, h))
            {
                if (!_stones.Add(r.Key)) continue;
                double4x4 f = SciFrames.CcfToEgo(cam, b, r.At, SciFrames.GroundRot(r.At, r.Yaw));
                if (SciFrames.Pos(f).Length() > KittenJeb.Game.Base.BaseDraw.Reach(cam, RockCullM)) continue;
                Put(RockModel(r.R), double4x4.CreateScale(r.Scale) * f);
            }
        }
    }

    /// <summary>A thing as carried / stored: its packed model; a case with its lid (swung open by LidT about its back hinge) and, open, what is in it.</summary>
    /// <summary>The thing being placed, where it would stand: green if it fits there, red if not.</summary>
    private static void DrawGhost(Thing g, double4x4 f)
    {
        _flags = 1 | (SciPlace.Fits ? 1 << 10 : 0);
        try { DrawItem(g, S * SciPlace.StandM(g) * f); } finally { _flags = 0; }
    }

    public static void DrawItem(Thing t, double4x4 f)
    {
        if (!IsCase(t.K)) { Put(Of(t.K).CarryModel, f); if (t.K == Kind.Air) SciAir.DrawReels(t, f, Put); return; }
        Put(Of(t.K).Model, f);
        var (_, d, h) = Size(t.K);
        double hb = h - CaseLidH;
        double e = t.LidT * t.LidT * (3 - 2 * t.LidT);
        Put(LidModel(t.K), Rx(-2.0 * e) * double4x4.CreateTranslation(new double3(0, d / 2, hb)) * f);
        if (t.LidT > 0.2 && SciWorld.Content(t) is Thing c)
        {
            double4x4 m = c.K == Kind.Drill
                ? Rx(-Math.PI / 2) * double4x4.CreateTranslation(new double3(0, 0.47, hb - 0.20))
                : double4x4.CreateTranslation(new double3(0, 0, Math.Min(CaseFloor, Math.Max(0.02, hb - Size(c.K).h - 0.01))));   // on the foam floor (hollow cases, 12-14)
            Put(Of(c.K).CarryModel, m * f);
        }
    }

    private static void DrawCart(Thing cart, double4x4 f)
    {
        Put(SciGeo.Cart, f);
        foreach (var (x, y) in SciCart.Wheels)
        {
            double4x4 wm = Rx(cart.Spin) * double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), x > 0 ? 0 : Math.PI))
                           * double4x4.CreateTranslation(new double3(x, y, SciCart.WheelR));
            Put(SciGeo.CartWheel, wm * f);
        }
        var (slots, _) = SciCart.Layout(cart);
        foreach (SciCart.Slot s in slots)
        {
            double4x4 m = s.Lying ? Rx(-Math.PI / 2) * double4x4.CreateTranslation(new double3(0, 0.48, 0.08)) * M(s.At, s.Yaw)
                                  : M(s.At, s.Yaw);
            DrawItem(s.T, m * f);
        }
    }

    private static void DrawGround(Thing t, double4x4 f, Camera cam, Celestial b)
    {
        KindDef def = Of(t.K);
        switch (t.K)
        {
            case Kind.Cart: DrawCart(t, f); return;
            case Kind.Station:
                if (t.Deployed)
                {
                    Put(SciGeo.Station, f);
                    // the dish: yaw then elevation, from the aim (ground frame: yaw from north = the thing's own yaw + its local turn)
                    double yawLocal = t.AimYaw - t.Yaw;
                    double4x4 ant = Rx(t.AimEl) * double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), -yawLocal))
                                    * double4x4.CreateTranslation(new double3(0.14, 0.10, 0.765));
                    Put(SciGeo.StationAnt, ant * f);
                }
                else Put(SciGeo.StationPacked, f);
                break;
            case Kind.Solar: Put(t.Deployed ? SciGeo.Solar : SciGeo.SolarPacked, f); break;     // aimed: the thing itself turned (its -Y to the Sun)
            case Kind.Retro: Put(t.Deployed ? SciGeo.Retro : SciGeo.RetroPacked, f); break;
            case Kind.SolarWind: Put(SciGeo.Swind, f); break;
            case Kind.Lamp when t.Deployed: SciLamp.Draw(t, f, Put); break;
            case Kind.Flood when t.Tip == 0: SciLamp.Draw(t, f, Put); break;
            case Kind.CoreTube when t.InGround:
                Put(SciGeo.CoreTube, double4x4.CreateTranslation(new double3(0, 0, -t.Depth)) * f);
                break;
            case Kind.HeatFlow:
                Put(SciGeo.Heatflow, f);
                foreach (double3 hole in t.Holes)
                {
                    double4x4 hf = S * SciFrames.CcfToEgo(cam, b, hole, SciFrames.GroundRot(hole, 0));
                    Put(SciGeo.Borehole, hf);
                    // the probe cable from the box's reel to the hole, on the ground
                    double3 from = t.At + (new double3(0.17, 0, 0.02) * KS).Transform(SciFrames.GroundRot(t.At, t.Yaw));
                    Seg(from, hole + double3.Normalize(hole) * 0.01, b, cam);
                }
                break;
            default:
                if (IsCase(t.K) || t.K == Kind.Air) DrawItem(t, f); else Put(t.Deployed ? def.Model : def.CarryModel, f);
                break;
        }
    }

    /// <summary>One straight piece of cable (cable_seg is 1 m along +Y), from a to b (CCF).</summary>
    private static void Seg(double3 a, double3 bb, Celestial body, Camera cam)
    {
        double3 d = bb - a;
        double len = d.Length();
        if (len < 1e-3) return;
        double3 y = d / len;
        double3 up = double3.Normalize(a);
        double3 x = double3.Cross(y, up);
        if (x.Length() < 1e-6) x = double3.Cross(y, new double3(1, 0, 0));
        x = double3.Normalize(x);
        double3 z = double3.Cross(x, y);
        doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(x, y, z);
        double4x4 f = SciFrames.CcfToEgo(cam, body, a - up * 0.004, q);
        if (SciFrames.Pos(f).Length() > KittenJeb.Game.Base.BaseDraw.Reach(cam, CullM)) return;
        Put(SciGeo.CableSeg, double4x4.CreateScale(new double3(KS, len, KS)) * f);
    }

    private static void DrawCable(Cable c, Celestial b, Camera cam, Dictionary<string, KittenEva> kittens)
    {
        for (int i = 1; i < c.Pts.Count; i++) Seg(c.Pts[i - 1], c.Pts[i], b, cam);
        // its plugs: from each device's socket down to the ground
        void Plug(int id, int port)
        {
            if (SciWorld.ById(id) is not Thing t || t.W != Where.Ground) return;
            int p = t.K == Kind.Station ? c.Port : -1;
            double3 sock = SciPorts.Ccf(t, p);
            bool behind = t.K == Kind.Flood;                                        // its socket is on its back
            double4x4 pf = S * SciFrames.CcfToEgo(cam, b, sock, SciFrames.GroundRot(t.At, behind ? t.Yaw + Math.PI : t.Yaw));
            Put(SciGeo.Plug, pf);
            double3 drop = sock + (new double3(0, behind ? 0.09 : -0.09, -0.04) * KS).Transform(SciFrames.GroundRot(t.At, t.Yaw));
            Seg(drop, SciPorts.Foot(t, p), b, cam);
        }
        Plug(c.A, c.Port);
        if (c.B >= 0) Plug(c.B, c.Port);
        else if (kittens.TryGetValue(c.Holder, out KittenEva? k) && SciWorld.Held(k.Id) is Thing reel && reel.K == Kind.Reel)
        {
            // being laid: from the last point on the ground up to the reel in the kitten's hands
            Pose p = HoldPose(k, reel);
            double3 reelAt = SciFrames.KittenPointCcf(k, SciFrames.Pos(p.Item) + new double3(0, 0, 0.13 * KS));
            Seg(c.Pts[^1], reelAt, b, cam);
        }
    }
}
