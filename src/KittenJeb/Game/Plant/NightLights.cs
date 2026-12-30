using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Brutal.Numerics;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// Night at Starbase (user 12-27: "cuando es de noche no se ve ni pija"): the factory had no lamp outside its halls and the road none at all. High masts in the yard, lamp posts along the
/// road, the pads' masts, floods on the tall bays, red lamps on the roofs and lit office windows. Where they stand comes from tools/starfactory/lights.py (KJNIGHT/lamps.json).
/// The lamps are KSA's own lights, so they light vehicles, transporters and stands too; they go on as the sun goes down. Without the pack nothing is drawn.
/// </summary>
internal static class NightLights
{
    internal readonly record struct Thing(string Id, double E, double N, double Z, double H, double Seen, bool Night);
    internal readonly record struct Lamp(double E, double N, double Z, double3 To, double Power, double Range, double Wide, bool Warm);

    /// <summary>What the masts reach: ranges no other light has (BaseLights gives the bare ground, dark as it is, more of these).</summary>
    internal const float Reach = 175.5f;
    private const double Far = 9000;
    private static readonly float3 White = new(0.93f, 0.97f, 1.0f), Road = new(1.0f, 0.88f, 0.70f);

    internal static readonly List<Thing> Things = new();
    internal static readonly List<Lamp> Lamps = new();
    private static readonly Dictionary<string, StaticObject?> _objs = new();
    private static bool _asked, _failed;
    /// <summary>How much of the lamps is on, 0 by day.</summary>
    public static double Lit { get; private set; }

    internal static string? Dir;
    internal static bool Load()
    {
        if (_asked) return Things.Count > 0;
        _asked = true;
        string dir = Dir ?? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(typeof(NightLights).Assembly.Location) ?? ".") ?? ".", "KittenJebParts", "KJNIGHT"), f = Path.Combine(dir, "lamps.json");
        if (!File.Exists(f)) { Log.Info("night: no lamps in the pack"); return false; }
        try
        {
            using JsonDocument d = JsonDocument.Parse(File.ReadAllText(f));
            JsonElement r = d.RootElement;
            static double[] Nums(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
            double Of(string k, string v) => r.GetProperty(k).GetProperty(v).GetDouble();
            foreach (JsonElement e in r.GetProperty("mast").GetProperty("at").EnumerateArray())
            {
                double[] a = Nums(e);
                Things.Add(new("KJNI_MAST", a[0], a[1], 0, 0, 5000, false));
                Things.Add(new("KJNI_MAST_LED", a[0], a[1], 0, 0, Far, true));
                Lamps.Add(new(a[0], a[1], Of("mast", "h"), default, Of("mast", "power"), Reach, 0, false));
            }
            foreach (JsonElement e in r.GetProperty("post").GetProperty("at").EnumerateArray())
            {
                double[] a = Nums(e);
                double h = a[2] * Math.PI / 180, x = Of("post", "ahead");
                Things.Add(new("KJNI_POST", a[0], a[1], 0, h, 2500, false));
                Things.Add(new("KJNI_POST_LED", a[0], a[1], 0, h, 6000, true));
                Lamps.Add(new(a[0] + x * Math.Cos(h), a[1] + x * Math.Sin(h), Of("post", "h"), default, Of("post", "power"), Of("post", "range"), 0, true));
            }
            foreach (JsonElement e in r.GetProperty("pad").GetProperty("at").EnumerateArray())
            {
                double[] a = Nums(e);
                double h = a[2] * Math.PI / 180;
                Things.Add(new("KJNI_PAD_LED", a[0], a[1], 0, h, Far, true));
                Lamps.Add(new(a[0] + 1.2 * Math.Cos(h), a[1] + 1.2 * Math.Sin(h), Of("pad", "h"), default, Of("pad", "power"), Reach, 0, false));
            }
            foreach (JsonElement e in r.GetProperty("flood").EnumerateArray())
            {
                double[] a = Nums(e.GetProperty("at")), b = Nums(e.GetProperty("to"));
                Lamps.Add(new(a[0], a[1], a[2], new double3(b[0], b[1], b[2]), e.GetProperty("power").GetDouble(), e.GetProperty("range").GetDouble(), e.GetProperty("wide").GetDouble(), false));
            }
            foreach (JsonElement e in r.GetProperty("beacon").EnumerateArray())
            {
                double[] a = Nums(e);
                Things.Add(new("KJNI_BEACON", a[0], a[1], a[2], 0, 1500, false));
                Things.Add(new("KJNI_BEACON_LED", a[0], a[1], a[2], 0, 16000, true));
            }
            double[] w = Nums(r.GetProperty("windows"));
            Things.Add(new("KJNI_WINDOWS", w[0], w[1], 0, w[2] * Math.PI / 180, 5000, true));
            Masseys(Path.Combine(Path.GetDirectoryName(dir) ?? ".", "KJMASSEY", "lamps.json"));
            Log.Info($"night: {Lamps.Count} lamps at Starbase");
        }
        catch (Exception ex) { Things.Clear(); Lamps.Clear(); Log.Warn($"night: lamps.json not read: {ex.Message}"); }
        return Things.Count > 0;
    }

    /// <summary>Massey's own masts, the floods on what is being tested, the red lamp on its tower (tools/masseys/night.py).</summary>
    private static void Masseys(string f)
    {
        if (!File.Exists(f)) return;
        using JsonDocument d = JsonDocument.Parse(File.ReadAllText(f));
        static double[] Nums(JsonElement e) => e.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        foreach (JsonElement e in d.RootElement.GetProperty("lamp").EnumerateArray()) { double[] a = Nums(e); Lamps.Add(new(a[0], a[1], a[2], default, a[3], Reach, 0, false)); }
        foreach (JsonElement e in d.RootElement.GetProperty("flood").EnumerateArray())
        {
            double[] a = Nums(e.GetProperty("at")), b = Nums(e.GetProperty("to"));
            Lamps.Add(new(a[0], a[1], a[2], new double3(b[0], b[1], b[2]), e.GetProperty("power").GetDouble(), e.GetProperty("range").GetDouble(), e.GetProperty("wide").GetDouble(), false));
        }
        foreach (JsonElement e in d.RootElement.GetProperty("beacon").EnumerateArray())
        {
            double[] a = Nums(e);
            Things.Add(new("KJNI_BEACON", a[0], a[1], a[2], 0, 1500, false));
            Things.Add(new("KJNI_BEACON_LED", a[0], a[1], a[2], 0, 16000, true));
        }
        double[] p = Nums(d.RootElement.GetProperty("piece"));
        Things.Add(new("KJMA_NIGHT", p[0], p[1], p[2], 0, Far, true));
    }

    /// <summary>On from a little before the sun is down (its height in degrees).</summary>
    internal static double On(double sunDeg) => Math.Clamp((4 - sunDeg) / 5, 0, 1);

    public static void Draw(IViewport viewport, Celestial c, int frame)
    {
        if (_failed || !Load() || !GroundSite.Ready(out _)) return;
        try
        {
            Camera cam = viewport.GetCamera();
            doubleQuat c2e = c.GetCcf2Cce();
            double3 body = cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
            double3 At(double e, double n, double z) => GroundSite.Point(e, n, z).Transform(c2e) + body;
            double3 mid = At(-1400, -600, 0);
            if (mid.Length() > 16000) { if (viewport.IsMain()) Lit = 0; return; }
            double lit = 0;
            if (Universe.WorldSun is { } sun)
            {
                double3 up = (mid - body).Normalized(), to = (sun.GetPositionEcl() - c.GetPositionEcl()).Normalized();
                lit = On(Math.Asin(Math.Clamp(double3.Dot(up, to), -1, 1)) * 180 / Math.PI);
            }
            if (viewport.IsMain()) Lit = lit;
            bool blink = Environment.TickCount64 % 3000 < 1700;
            foreach (Thing t in Things)
            {
                if (t.Night && (lit < 0.05 || !blink && t.Id == "KJNI_BEACON_LED")) continue;
                double3 p = At(t.E, t.N, t.Z);
                if (p.Length() > t.Seen || Obj(t.Id) is not { } what) continue;
                GroundSite.Axes(t.E, t.N, t.H, out double3 u, out double3 f, out double3 l);
                u = u.Transform(c2e); f = f.Transform(c2e); l = l.Transform(c2e);
                var m = new double4x4(u.X, u.Y, u.Z, 0, f.X, f.Y, f.Z, 0, l.X, l.Y, l.Z, 0, p.X, p.Y, p.Z, 1);
                what.UpdateRenderData(viewport, frame, in m);
            }
            double k = lit * Math.Clamp(Config.Current.Starship.SiteLight, 0, 4);
            if (k < 0.01) return;
            foreach (Lamp a in Lamps)
            {
                double3 p = At(a.E, a.N, a.Z);
                double fade = Math.Clamp((Far - p.Length()) / 2000, 0, 1);
                if (fade <= 0) continue;
                float power = (float)(a.Power * k * fade);
                Program.LightSystem.CreateLightInstance(a.Wide > 0
                    ? Light.CreateSpotLight(p, At(a.To.X, a.To.Y, a.To.Z) - p, (float)a.Range, (float)a.Wide, (float)a.Wide * 0.45f, White, power)
                    : Light.CreatePointLight(p, (float)a.Range, a.Warm ? Road : White, power, ELightFlags.None), viewport);
            }
        }
        catch (Exception ex) { _failed = true; Lit = 0; Log.Error("night: drawing the lamps failed, left out", ex); }
    }

    private static StaticObject? Obj(string id)
    {
        if (!_objs.TryGetValue(id, out StaticObject? o)) { _objs[id] = o = StaticObject.Find(id); if (o == null) Log.Warn($"night: no piece {id}"); }
        return o;
    }
}
