using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rideshare;

/// <summary>
/// The satellites that are out, drawn: their own models while they are near (body and folding wings, the ion engine's glow), KSA's distant points when they are far, dots and two lines on the map.
/// Near the ship they are placed against her, at the second of her own state: against the Earth they would shake by the metres that a frame's clock is off.
/// </summary>
internal static class RideDraw
{
    private static PartModelDynamic[]? _models;          // body, panel of each kind
    private static bool _failed;
    private const double NearM = 300_000;

    public static void Apply(Harmony h) =>
        h.Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) }), postfix: new HarmonyMethod(typeof(RideDraw), nameof(DrawPostfix)));

    private static PartModelDynamic[]? Models()
    {
        if (_models != null || _failed) return _models;
        try
        {
            PartTemplate? tpl = RideBook.Template(RideGeo.Vis);
            if (tpl == null) { _failed = true; Log.Warn("rideshare: KJ_RIDE_VIS is not in the pack (tools/rideshare/install.py)"); return null; }
            PartTree tree = new Part(tpl.Id, tpl).CreateOwnTree();
            tree.ReinitializeDerivedValues();
            var byId = new Dictionary<string, PartModelDynamic>();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
            var arr = new PartModelDynamic[RideGeo.Sats.Length * 2];
            for (int i = 0; i < arr.Length; i++)
            {
                string id = $"{RideGeo.Part}{RideGeo.Sats[i / 2].Id}_{(i % 2 == 0 ? "BODY" : "PANEL")}";
                if (!byId.TryGetValue(id + "1", out var pm) && !byId.TryGetValue(id, out pm)) { _failed = true; Log.Warn($"rideshare: model {id} missing among {string.Join(" ", byId.Keys.Take(4))}..."); return null; }
                arr[i] = pm;
            }
            _models = arr;
            Log.Info($"rideshare: {arr.Length} models ready");
        }
        catch (Exception ex) { _failed = true; Log.Error("rideshare: models", ex); }
        return _models;
    }

    // ------------------------------------------------------------------ where they are for a camera
    /// <summary>What they are placed against: the vehicle the camera is with, or their mother ship, or the planet.</summary>
    private readonly struct Frame
    {
        private readonly double3 _egoAt, _cciAt; private readonly doubleQuat _cci2cce; public readonly double T;
        public Frame(Camera cam, Celestial body, Vehicle? by)
        {
            _cci2cce = body.GetCci2Cce();
            if (by != null) { var sv = by.Orbit.StateVectors; T = sv.StateTime.Seconds(); _cciAt = sv.PositionCci; _egoAt = cam.GetPositionEgo(by); }
            else { T = KsaBridge.Now; _cciAt = default; _egoAt = cam.GetPositionEgo(body); }
        }
        public double3 Ego(double3 cci) => _egoAt + (cci - _cciAt).Transform(_cci2cce);
        public doubleQuat Cce(doubleQuat toCci) => doubleQuat.Concatenate(toCci, _cci2cce);
        public double3 Dir(double3 cci) => cci.Transform(_cci2cce);
    }

    private static Vehicle? Mother(RideOps.Group g)
    {
        Vehicle? With(Vehicle? v) => v is { IsDisposed: false } && v.Orbit?.Parent == g.Body && !v.Situation.HasAnyContact() ? v : null;
        return With(Program.ControlledVehicle) is { } c && RideOps.Column(c) != null ? c : Ships(g).FirstOrDefault(s => With(s) != null);
    }
    private static double _shipsAt; private static readonly List<Vehicle> _ships = new();
    private static IEnumerable<Vehicle> Ships(RideOps.Group g)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall > _shipsAt) { _shipsAt = wall + 1; _ships.Clear(); if (Universe.CurrentSystem != null) foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>()) if (!v.IsDisposed && v is not KittenEva && RideOps.Column(v) != null) _ships.Add(v); }
        // the one that carried it first
        return _ships.Where(v => !v.IsDisposed).OrderBy(v => RideOps.Aboard(v)?.N == g.Ride.N ? 0 : 1);
    }
    private static Frame Of(Camera cam, RideOps.Group g)
    {
        Vehicle? by = cam.Following as Vehicle;
        if (by is not { IsDisposed: false } || by.Orbit?.Parent != g.Body || by.Situation.HasAnyContact()) by = Mother(g);
        if (by != null && g.Sats.Count > 0)
        {
            // far from them all it is no use: the planet will do
            var sv = by.Orbit.StateVectors; g.Sats[^1].Path.State(sv.StateTime.Seconds(), out double3 p, out _);
            if ((p - sv.PositionCci).Length() > NearM) by = null;
        }
        return new Frame(cam, g.Body, by);
    }

    private static readonly List<StaticCelestialDistanceRendering.InstanceData> Batch = new();
    private static double Radius(RideOps.Sat s) => s.Geo.W + s.Geo.L * s.Geo.Panels;

    private static void DrawPostfix(IViewport viewport, int frameIndex)
    {
        try
        {
            var groups = RideOps.Groups();
            if (groups.Count == 0) return;
            var models = Models();
            Camera cam = viewport.GetCamera();
            double3 fwd = cam.GetForwardEcl();
            var sun = Universe.WorldSun; double3 sunEcl = sun != null ? sun.GetPositionEcl() : default;
            bool shadows = GameSettings.ShowSkyboxShadows();
            Batch.Clear();
            foreach (var g in groups)
            {
                var f = Of(cam, g);
                double3 bodyEcl = g.Body.GetPositionEcl();
                foreach (var s in g.Sats)
                {
                    s.Path.State(f.T, out double3 pos, out double3 vel);
                    double3 ego = f.Ego(pos);
                    double far = ego.Length(), r = Radius(s), px = cam.GetObjectDiameterPixels(2 * r, far);
                    if (px > 2.5 && models != null) Model(models, s, f, pos, ego, viewport, frameIndex);
                    if (px > 6 || double3.Dot(ego, fwd) < 0 || !cam.IsPointWithinFov(ego)) continue;
                    double3 ecl = f.Dir(pos) + bodyEcl;
                    if (shadows && VirtualConstellation.InEarthShadow(ecl, sunEcl, bodyEcl, g.Body.MeanRadius)) continue;
                    if (VirtualConstellation.Point(cam, ego, ecl, fwd, r, px) is { } inst) Batch.Add(inst);
                }
            }
            if (Batch.Count > 0) VirtualConstellation.AddPoints(viewport, frameIndex, Batch);
        }
        catch (Exception ex) { if (_bad++ < 5) Log.Error("rideshare drawing", ex); }
    }
    private static int _bad;

    private static void Model(PartModelDynamic[] models, RideOps.Sat s, in Frame f, double3 pos, double3 ego, IViewport vp, int frame)
    {
        double4x4 at = double4x4.CreateFromQuaternion(f.Cce(s.Path.Attitude(f.T, s.Left, pos))) * double4x4.CreateTranslation(ego);
        models[s.Model * 2].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in at), Temperature = 250f }, vp, frame);
        double u = RidePath.Wings(f.T - s.Since, s.N);
        for (int e = -1; e <= 1; e += 2)
            for (int i = 0; i < s.Geo.Panels; i++)
            {
                double4x4 m = RideClock.Panel(s.Geo, e, i, u) * at;
                models[s.Model * 2 + 1].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in m), Temperature = 250f }, vp, frame);
            }
    }

    // ------------------------------------------------------------------ the engines' glow: with the plumes of the ship that let them go (HallPlume's hook)
    private static readonly Dictionary<RideOps.Sat, VolumetricExhaustInstance> Glows = new();
    public static void Glow(Vehicle v, Camera cam, VolumetricExhaustRenderer renderer, double frameDt)
    {
        var groups = RideOps.Groups();
        if (groups.Count == 0 || RideOps.Column(v) == null) return;
        foreach (var g in groups)
        {
            if (g.Body != v.Orbit?.Parent || !ReferenceEquals(Mother(g), v)) continue;
            var f = Of(cam, g);
            int lit = 0;
            foreach (var s in g.Sats)
            {
                bool on = s.Path.Firing(f.T), had = Glows.TryGetValue(s, out var inst);
                if (!on && !had) continue;
                s.Path.State(f.T, out double3 pos, out _);
                double3 ego = f.Ego(pos);
                if (ego.Length() > 1500 || lit >= 12) { if (had) Glows.Remove(s); continue; }
                lit++;
                if (!had) { if (HallPlume.New() is not { } made) return; Glows[s] = inst = made; }
                doubleQuat q = f.Cce(s.Path.Attitude(f.T, s.Left, pos));
                bool live = HallPlume.Puff(inst!, renderer, ego + new double3(0, 0, 0.09).Transform(q), new double3(0, 0, 1).Transform(q), on, frameDt * Universe.GetSimulationSpeed());
                if (!live && !on) Glows.Remove(s);
            }
        }
    }

    // ------------------------------------------------------------------ the map
    private sealed class Ring { public Orbit Orbit = null!; public double Sma; }
    private static readonly Dictionary<(int n, bool low), Ring> Rings = new();
    private static Orbit OrbitOf(RideOps.Group g, RideOps.Sat s, double t)
    {
        s.Path.State(t, out double3 p, out double3 v);
        // the speed of the orbit it is on now, without the climb
        return Orbit.CreateFromStateCci(g.Body, new UniverseTime(t), p, v, new byte4(120, 200, 255, 255));
    }

    /// <summary>After a body's own lines: of each mission the orbit where most still are, and the one they go to.</summary>
    public static void Lines(Celestial body, IViewport viewport)
    {
        var groups = RideOps.Groups();
        if (groups.Count == 0 && Rings.Count == 0) return;
        double now = KsaBridge.Now;
        var seen = new HashSet<(int, bool)>();
        foreach (var g in groups)
        {
            if (!ReferenceEquals(g.Body, body) || g.Sats.Count == 0) continue;
            foreach (bool low in new[] { true, false })
            {
                RideOps.Sat s = low ? g.Sats[^1] : g.Sats[0];
                double t = low ? now : Math.Max(now, s.Path.T2 + 1);
                if (low && (s.Path.Home(now) || g.Sats.Count == 1)) continue;
                seen.Add((g.Ride.N, low));
                double sma = s.Path.Sma(t);
                if (!Rings.TryGetValue((g.Ride.N, low), out var ring) || Math.Abs(ring.Sma - sma) > 2000 || ring.Orbit.Parent != g.Body)
                {
                    ring?.Orbit.ReleaseCachedPoints();
                    Orbit o = OrbitOf(g, s, t); o.UpdateCachedPoints(UpdateTaskUtils.GenerateSpacedPoints(o));
                    Rings[(g.Ride.N, low)] = ring = new Ring { Orbit = o, Sma = sma };
                }
                if (!Astronomical.ShouldDrawUiOrLines((Astronomical)body, viewport, ring.Orbit)) continue;
                ring.Orbit.DrawLines(viewport, Double3Ex.NaN, UniverseTime.Zero, FlightPlan.InactiveColor, TrueAnomaly.NaN, TrueAnomaly.NaN, joinEnds: true, bypassVisibilityCheck: false, fadeOpacity: true, Orbit.DangerDisplay.None);
            }
        }
        if (groups.Count > 0 && !groups.Exists(g => ReferenceEquals(g.Body, body))) return;
        foreach (var k in Rings.Keys.Where(k => !seen.Contains(k)).ToList()) { Rings[k].Orbit.ReleaseCachedPoints(); Rings.Remove(k); }
    }

    /// <summary>A dot for each, one name for the mission; the name of the one under the mouse and what it does.</summary>
    public static void Markers(IGameViewport viewport)
    {
        var groups = RideOps.Groups();
        if (groups.Count == 0) return;
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(viewport);
        Camera cam = viewport.GetCamera();
        float2 origin = viewport.Position, mouse = ImGui.GetMousePos(), at = default;
        double3 camPos = cam.PositionEcl;
        byte4 dot = new(150, 215, 255, 210), label = new(170, 205, 230, 255), hot = new(255, 255, 0, 255);
        float pad = MathF.Max(viewport.Size.Y * 0.005f, 8f), best = pad * pad;
        double now = KsaBridge.Now; string text = "", more = "";
        foreach (var g in groups)
        {
            double3 bodyEcl = g.Body.GetPositionEcl(); doubleQuat q = g.Body.GetCci2Cce(); bool told = false;
            foreach (var s in g.Sats)
            {
                s.Path.State(now, out double3 p, out _);
                double3 ecl = p.Transform(q) + bodyEcl, ego = ecl - camPos;
                if (!cam.IsPointWithinFov(ego) || VirtualConstellation.InEarthShadow(ecl, camPos, bodyEcl, g.Body.MeanRadius)) continue;
                float2 c = origin + cam.EgoToScreen(ego);
                if (float.IsNaN(c.X) || float.IsNaN(c.Y)) continue;
                dl.AddRectFilled(c - new float2(1.5f), c + new float2(1.5f), dot);
                if (!told) { told = true; ImGuiHelper.DrawTextOnScreen(dl, c + new float2(8f, -7f), $"{g.Ride.Name} x{g.Sats.Count}", label); }
                float dx = c.X - mouse.X, dy = c.Y - mouse.Y, d = dx * dx + dy * dy;
                if (d >= best) continue;
                best = d; at = c; text = $"{s.Id}, {RideBook.SatNames[s.Model]}";
                more = s.Path.Home(now) ? $"on its orbit, {(p.Length() - g.Body.MeanRadius) / 1000:0} km" : s.Path.T1 > now ? $"waits its turn: its engine starts in {Dur.Of(s.Path.T1 - now)}" : $"climbs with its ion engine, there in {Dur.Of(s.Path.T2 - now)}";
            }
        }
        if (text.Length == 0) return;
        dl.AddRect(at - new float2(pad), at + new float2(pad), hot);
        ImGuiHelper.DrawTextOnScreen(dl, at + new float2(15f, 0f), text, hot);
        ImGuiHelper.DrawTextOnScreen(dl, at + new float2(15f, 15f), more, label);
    }
}
