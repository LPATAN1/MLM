using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Brutal.VulkanApi;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Planet;

namespace KittenJeb.Game;

/// <summary>The MAP page of the HLS screens (user 11-05): KSA's own flat planet map (its the old tower set window, GroundTrackWindow) on the glass, with
/// the ship, the next orbits over the ground, the body's locations and the places real missions landed. The picture comes from a
/// PlanetMapExporter of our own, rendered only while a screen shows the page.</summary>
internal static partial class HlsScreens
{
    private const float MapX = 16, MapY = 58, MapW = 760, MapH = 380;
    private const int TrackSamples = 512;
    private const double TrackOrbits = 3, TrackEveryS = 1, MapRedrawS = 10;

    private static PlanetMapExporter? _mapExp;
    private static bool _mapFailed;
    private static double _mapWanted = double.NegativeInfinity, _mapNextDraw;
    private static int _mapBurst;
    private static readonly List<(float X0, float Y0, float X1, float Y1)> _mapLabels = new();
    private static Celestial? _mapBody;
    private static float2 _mapMin = float2.Zero, _mapMax = new float2(1f, 1f), _mapDrawnMin, _mapDrawnMax;
    private static int _mapZoom;                         // 0: the whole body, each step twice as close, on the ship
    private static bool _mapSites = true, _mapHistory = true, _mapLight = false, _mapLightDrawn = false;
    private static readonly (double Lat, double Lon, bool Air)[] _track = new (double, double, bool)[TrackSamples];
    private static int _trackN;
    private static double _trackAt = double.NegativeInfinity;
    private static string _trackOf = "";
    private static (double Lat, double Lon, double InS)? _impact;

    /// <summary>Where real missions landed or launch from: public coordinates, rounded (deg).</summary>
    private static readonly (string Body, string Name, double Lat, double Lon)[] MapHistory =
    {
        ("Luna", "APOLLO 11", 0.674, 23.473), ("Luna", "APOLLO 12", -3.012, -23.422), ("Luna", "APOLLO 14", -3.645, -17.471),
        ("Luna", "APOLLO 15", 26.132, 3.634), ("Luna", "APOLLO 16", -8.973, 15.500), ("Luna", "APOLLO 17", 20.191, 30.772),
        ("Luna", "LUNA 9", 7.08, -64.37), ("Luna", "CHANG'E 3", 44.12, -19.51), ("Luna", "CHANG'E 4", -45.46, 177.60),
        ("Luna", "CHANG'E 5", 43.06, -51.92), ("Luna", "CHANG'E 6", -41.64, -153.99), ("Luna", "CHANDRAYAAN 3", -69.37, 32.32),
        ("Earth", "STARBASE", 25.997, -97.156), ("Earth", "LC-39A", 28.608, -80.604), ("Earth", "BAIKONUR", 45.92, 63.34),
        ("Earth", "KOUROU", 5.24, -52.77), ("Earth", "WENCHANG", 19.61, 110.95),
    };

    internal static void ApplyMapHook(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.ProcessGroundTrackMap));
            if (m == null) { Log.Warn("HLS map: Vehicle.ProcessGroundTrackMap not found"); return; }
            h.Patch(m, postfix: new HarmonyMethod(typeof(HlsScreens), nameof(MapRenderPostfix)));
        }
        catch (Exception ex) { Log.Error("HLS map: hook failed", ex); }
    }

    /// <summary>KSA's map pass, in the frame's command buffer, as GroundTrackWindow.RenderGroundTrackMap does it.</summary>
    private static void MapRenderPostfix(CommandBuffer commandBuffer, Celestial nearbyCelestial, IViewport viewport, int frameIndex)
    {
        var exp = _mapExp;
        if (exp == null || !exp.Enabled || _mapFailed) return;
        double now = Environment.TickCount64 / 1000.0;
        if (now - _mapWanted > 1) return;
        // the terrain does not change: only when the view or the body does, and now and then for the day/night line. 3 frames, one per
        // frame resource. Every frame cost too many fps (user 11-05; the marks that did not match were the clip and the labels, not this)
        bool changed = _mapBody != nearbyCelestial || !_mapMin.Equals(_mapDrawnMin) || !_mapMax.Equals(_mapDrawnMax) || _mapLight != _mapLightDrawn;
        if (changed || now >= _mapNextDraw) { _mapBurst = 3; _mapNextDraw = now + MapRedrawS; }
        if (_mapBurst <= 0) return;
        _mapBurst--;
        try
        {
            _mapBody = nearbyCelestial;
            _mapDrawnMin = _mapMin;
            _mapDrawnMax = _mapMax;
            _mapLightDrawn = _mapLight;
            exp.SetViewportMin(_mapMin);
            exp.SetViewportMax(_mapMax);
            exp.SetMapLightingEnabled(_mapLight);
            var data = new PlanetViewportData.PushConstData
            {
                MeshMatrix = float4x4.Identity,
                TextureMatrix = Program.GetPlanetRenderer().GetRenderTextureMatrix(viewport.GetCamera()),
            };
            exp.OnFrame(nearbyCelestial, data);
            exp.Render(commandBuffer, nearbyCelestial, viewport, frameIndex);
        }
        catch (Exception ex)
        {
            _mapFailed = true;
            Log.Error("HLS map: render failed, the page stays without its picture", ex);
        }
    }

    private static void MapEnsure()
    {
        _mapWanted = Environment.TickCount64 / 1000.0;
        if (_mapExp != null || _mapFailed) return;
        try
        {
            _mapExp = new PlanetMapExporter(Program.GetRenderer(), Program.GetPlanetRenderer());
            _mapExp.ToggleEnabled();
            Log.Info("HLS map: planet map exporter on");
        }
        catch (Exception ex)
        {
            _mapFailed = true;
            Log.Error("HLS map: could not create the planet map exporter", ex);
        }
    }

    /// <summary>The next orbits over the ground, as GroundTrackWindow.DrawGroundTrack samples them: a planned burn's path once it comes.</summary>
    private static void MapTrack(Vehicle v, Celestial body)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (_trackOf == v.Id + body.Id && wall - _trackAt < TrackEveryS) return;
        _trackOf = v.Id + body.Id;
        _trackAt = wall;
        _trackN = 0;
        _impact = null;
        if (!v.HasMeaningfulOrbit) return;
        Orbit orbit = v.Orbit;
        if (orbit.Parent != body) return;
        UniverseTime t0 = orbit.StateVectors.StateTime;
        double span = orbit.IsBound() ? TrackOrbits * orbit.Period : 86400.0;
        if (!(span > 0)) return;
        double dt = span / (TrackSamples - 1);
        double atm = body.GetPhysicalAtmosphere()?.Height ?? 0;   // KSA 6067
        BurnPlan burns = v.FlightComputer.BurnPlan;
        FlightPlan plan = v.FlightPlan;
        PatchedConic? last = null;
        int b = 0;
        for (int j = 0; j < TrackSamples; j++)
        {
            UniverseTime t = t0 + j * dt;
            for (; burns.TryGetBurn(b, out Burn burn); b++)
            {
                if (!(burn.BranchTime <= t)) break;
                if (burn.FlightPlan.Patches.Count > 0) plan = burn.FlightPlan;
            }
            PatchedConic? p = plan.TryFindPatch(t);
            if (p == null && last != null && last.EndTransition == PatchTransition.Impact && t > last.EndTime) p = last;
            if (p == null || p.PrimaryBody != body) break;
            last = p;
            bool end = p.EndTransition == PatchTransition.Impact && t >= p.EndTime;
            if (end) t = p.EndTime;
            double3 cci = p.GetStateVectorsAt(t).PositionCci;
            double3 ccf = cci.Transform(body.GetCci2Ccf(t));
            double lat = Celestial.GetLatitudeFromCcf(ccf), lon = Celestial.GetLongitudeFromCcf(ccf);
            _track[_trackN++] = (lat, lon, atm > 0 && atm > cci.Length() - body.MeanRadius);
            if (end) { _impact = (lat, lon, j * dt); break; }
        }
    }

    private static (float X, float Y) MapAt(double lat, double lon)
    {
        lon = ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        double u = (lon + 180.0) / 360.0, w = (90.0 - Math.Clamp(lat, -90.0, 90.0)) / 180.0;
        return (MapX + (float)((u - _mapMin.X) / (_mapMax.X - _mapMin.X)) * MapW, MapY + (float)((w - _mapMin.Y) / (_mapMax.Y - _mapMin.Y)) * MapH);
    }

    private static bool MapInside(float x, float y) => x >= MapX && x <= MapX + MapW && y >= MapY && y <= MapY + MapH;

    private static void MapMark(double lat, double lon, string name, ImColor8 c, float r, bool named = true)
    {
        var (x, y) = MapAt(lat, lon);
        if (!MapInside(x, y)) return;
        Fill(x - r, y - r, 2 * r, 2 * r, c);
        if (!named) return;
        // the name beside its point, or none: a name moved away read as a place in the wrong spot (user 11-05: Miami over South America)
        float w = Measure(name, 13), lx = x + r + 3;
        if (lx + w > MapX + MapW - 2) lx = x - r - 3 - w;
        (float X0, float Y0, float X1, float Y1) box = (lx - 1, y - 8, lx + w + 1, y + 8);
        foreach (var o in _mapLabels)
            if (box.X0 < o.X1 && box.X1 > o.X0 && box.Y0 < o.Y1 && box.Y1 > o.Y0) return;
        _mapLabels.Add(box);
        TextMid(lx, y, 13, name, c);
    }

    private static void MapPage()
    {
        Vehicle v = _host;
        MapEnsure();
        Fill(MapX, MapY, MapW, MapH, CardC);
        if (v.Orbit.Parent is not Celestial body)
        {
            TextMid(MapX + MapW / 2, MapY + MapH / 2, 20, "NO GROUND TRACK HERE", GreyC, 0);
            return;
        }
        double3 cci = v.Orbit.StateVectors.PositionCci;
        double3 ccf = cci.Transform(body.GetCci2Ccf(Universe.GetElapsedTime()));
        double lat = Celestial.GetLatitudeFromCcf(ccf), lon = Celestial.GetLongitudeFromCcf(ccf);
        // the part of the map on show: 2:1, on the ship
        float size = 1f / (1 << _mapZoom);
        float cu = (float)((lon + 180.0) / 360.0), cw = (float)((90.0 - lat) / 180.0);
        float u0 = _mapZoom == 0 ? 0 : Math.Clamp(cu - size / 2, 0, 1 - size), w0 = _mapZoom == 0 ? 0 : Math.Clamp(cw - size / 2, 0, 1 - size);
        _mapMin = new float2(u0, w0);
        _mapMax = new float2(u0 + size, w0 + size);
        bool same = _mapBody == body;
        ClipTo(MapX, MapY, MapX + MapW, MapY + MapH);
        if (same && !_mapFailed && _mapExp is { Enabled: true, PlanetMapImGuiIds: { Length: > 0 } ids })
            Image(ids[0], MapX, MapY, MapW, MapH, 0, 0, 1, 1);
        else if (_mapFailed)
            TextMid(MapX + MapW / 2, MapY + 24, 16, "MAP PICTURE NOT AVAILABLE", AmberC, 0);
        // the grid each 30 deg
        var grid = new ImColor8(255, 255, 255, 34);
        for (int g = -150; g <= 150; g += 30) { var (gx, _) = MapAt(0, g); Line(gx, MapY, gx, MapY + MapH, grid, 1); }
        for (int g = -60; g <= 60; g += 30) { var (_, gy) = MapAt(g, 0); Line(MapX, gy, MapX + MapW, gy, grid, 1); }
        // the sites
        _mapLabels.Clear();
        if (_mapHistory)
            foreach (var h in MapHistory)
                if (h.Body == body.Id) MapMark(h.Lat, h.Lon, h.Name, AmberC, 2.5f);
        if (_mapSites)
            foreach (LocationReference loc in body.BodyTemplate.Locations)
                MapMark((double)loc.Latitude * (180.0 / Math.PI), (double)loc.Longitude * (180.0 / Math.PI), loc.Key, WhiteC, 2.5f);
        // the track, fading with time; red in the atmosphere
        MapTrack(v, body);
        for (int k = 1; k < _trackN; k++)
        {
            var a = _track[k - 1];
            var b = _track[k];
            var (x0, y0) = MapAt(a.Lat, a.Lon);
            var (x1, y1) = MapAt(b.Lat, b.Lon);
            if (Math.Abs(b.Lon - a.Lon) > 40) continue;               // the map's edge, or over a pole (a sample moves ~2 deg at the equator)
            if (!MapInside(x0, y0) && !MapInside(x1, y1)) continue;
            byte al = (byte)(70 + 185 * (1f - (float)k / TrackSamples));
            Line(x0, y0, x1, y1, b.Air ? new ImColor8(255, 72, 62, al) : new ImColor8(61, 200, 255, al), 2f);
        }
        if (_impact is { } im)
        {
            var (ix, iy) = MapAt(im.Lat, im.Lon);
            Line(ix - 6, iy - 6, ix + 6, iy + 6, RedC, 2f);
            Line(ix - 6, iy + 6, ix + 6, iy - 6, RedC, 2f);
        }
        var (sx, sy) = MapAt(lat, lon);
        if (MapInside(sx, sy))
        {
            Circle(sx, sy, 8, GreenC, 2f);
            Fill(sx - 2.5f, sy - 2.5f, 5, 5, GreenC);
        }
        ClipAll();
        Line(MapX, MapY, MapX + MapW, MapY, RuleC, 1);
        Line(MapX, MapY + MapH, MapX + MapW, MapY + MapH, RuleC, 1);
        Line(MapX, MapY, MapX, MapY + MapH, RuleC, 1);
        Line(MapX + MapW, MapY, MapX + MapW, MapY + MapH, RuleC, 1);

        // ---- the column on the right
        float cx = MapX + MapW + 12, cwid = VW - cx - 16, y = MapY;
        TextMid(cx, y + 12, 22, body.Id.ToUpperInvariant(), WhiteC);
        y += 34;
        TextMid(cx, y, 13, "POSITION", GreyC);
        TextMid(cx, y + 20, 18, F($"{Math.Abs(lat):0.00}° {(lat >= 0 ? "N" : "S")}"), WhiteC);
        TextMid(cx, y + 42, 18, F($"{Math.Abs(lon):0.00}° {(lon >= 0 ? "E" : "W")}"), WhiteC);
        y += 66;
        TextMid(cx, y, 13, "ALTITUDE", GreyC);
        double alt = cci.Length() - body.MeanRadius;
        TextMid(cx, y + 20, 18, alt >= 10000 ? F($"{alt / 1000:0.0} km") : F($"{alt:0} m"), WhiteC);
        y += 44;
        if (_impact is { } imp)
        {
            TextMid(cx, y, 13, "IMPACT IN", RedC);
            TextMid(cx, y + 20, 18, KittenJeb.Util.Dur.Of(imp.InS), RedC);
        }
        else if (v.HasMeaningfulOrbit && v.Orbit.IsBound())
        {
            TextMid(cx, y, 13, "ORBIT PERIOD", GreyC);
            TextMid(cx, y + 20, 18, F($"{KittenJeb.Util.Dur.Of(v.Orbit.Period)}"), WhiteC);
        }
        y += 48;
        float bw = (cwid - 8) / 2;
        if (Button(cx, y, bw, 34, "-", _mapZoom > 0)) _mapZoom--;
        if (Button(cx + bw + 8, y, bw, 34, "+", _mapZoom < 5)) _mapZoom++;
        y += 42;
        if (Button(cx, y, cwid, 30, "SITES", true, _mapSites)) _mapSites = !_mapSites;
        y += 36;
        if (Button(cx, y, cwid, 30, "MISSIONS", true, _mapHistory)) _mapHistory = !_mapHistory;
        y += 36;
        if (Button(cx, y, cwid, 30, "DAY / NIGHT", true, _mapLight)) _mapLight = !_mapLight;
    }
}
