using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// The launch pad's steam and water (12-23), fed by KittenJeb (Game/PadFxLink.cs, by reflection) and drawn by FxRenderer with PadShaders.
///
/// Steam is simulated, not scripted: every puff is a parcel of hot wet air thrown out by its source. It drags in the air around it (it grows
/// with the distance it flies and slows down as it does), rises while it is warmer than the air, spreads along the ground, drifts with the
/// wind, rolls, and at last evaporates. All in the planet's own frame, so nothing is carried along by the rocket.
/// Each puff also knows how much of the sun and the sky the others leave it: one cloud with a lit side and a dark side, not separate balls.
/// </summary>
public static class PadFx
{
    public const int SteamStride = 16, JetStride = 16, LightStride = 4;
    internal const int MaxPuffs = 480, MaxNozzles = 96;

    internal struct Puff
    {
        public Celestial Planet;
        public double3 Pos, Vel;               // planet-fixed (CCF)
        public double GroundR, R, Age, Life, Heat, Density, Buoyancy, Roll, Seed;
        public double Sun, Sky, Stretch, Erosion;
        public double3 Axis;
        public bool Small;                     // a vent's: gives way first
    }

    internal sealed class Source
    {
        public Celestial Planet = null!;
        public double[] Data = Array.Empty<double>();
        public double[] Owed = Array.Empty<double>();
        public double SetAt;
    }

    private static readonly Dictionary<string, Source> Steam = new(), Water = new(), Fire = new();
    private static readonly object Lock = new();
    private static readonly List<Puff> Puffs = new();
    private static readonly Random Rng = new(1223);
    private static double _last = double.NaN;
    private static int _tick;
    private static Puff[] _render = Array.Empty<Puff>();
    internal static Puff[] Render => _render;
    public static string Status = "";
    private static double _logAt = double.NegativeInfinity;

    /// <summary>False when the effect cannot be drawn (off, or its shaders failed): the caller then uses KSA's particles.</summary>
    public static bool Ready() => Settings.Current.PadVolumes && FxRenderer.PadReady;

    /// <summary>Steam sources, 16 doubles each: place (CCF) 3, direction (CCF) 3, speed (m/s), first radius (m), puffs a second, burning 0..1,
    /// life (s), scatter round the place (m), height over the ground (m), density 0..1, lift (m/s2), spread (rad; over 1.5: any level
    /// direction).</summary>
    public static void SetSteam(string key, Celestial planet, double[] data) => Set(Steam, key, planet, data, SteamStride);

    /// <summary>Water nozzles, 16 doubles each: place 3, direction 3, speed, share 0..1, drop to the ground (m), half width of the row (m),
    /// seconds since opened, seconds since closed (-1 open), row axis (CCF) 3, kind (0 jet, 1 trench).</summary>
    public static void SetJets(string key, Celestial planet, double[] data) => Set(Water, key, planet, data, JetStride);

    /// <summary>The fire that lights them, 4 doubles each: place (CCF) 3, strength.</summary>
    public static void SetLights(string key, Celestial planet, double[] data) => Set(Fire, key, planet, data, LightStride);

    public static void Clear(string key)
    {
        lock (Lock) { Steam.Remove(key); Water.Remove(key); Fire.Remove(key); }
    }

    private static void Set(Dictionary<string, Source> to, string key, Celestial planet, double[] data, int stride)
    {
        lock (Lock)
        {
            if (data == null || data.Length < stride || planet == null) { to.Remove(key); return; }
            if (!to.TryGetValue(key, out var s)) to[key] = s = new Source();
            s.Planet = planet;
            s.Data = (double[])data.Clone();
            if (s.Owed.Length != data.Length / stride) s.Owed = new double[data.Length / stride];
            s.SetAt = Universe.GetElapsedSeconds();
        }
    }

    internal static List<Source> Jets() => Fresh(Water);
    internal static List<Source> Lights() => Fresh(Fire);

    private static List<Source> Fresh(Dictionary<string, Source> d)
    {
        var list = new List<Source>();
        double now = Universe.GetElapsedSeconds();
        lock (Lock)
        {
            List<string>? old = null;
            foreach (var kv in d)
                if (now - kv.Value.SetAt > 2 || now < kv.Value.SetAt - 1) (old ??= new()).Add(kv.Key);
                else list.Add(kv.Value);
            if (old != null) foreach (string k in old) d.Remove(k);
        }
        return list;
    }

    /// <summary>Steam detail 0.4..1, live: under 42 fps with steam in the air it gets cheaper step by step, over 54 it comes back.</summary>
    internal static double Quality { get; private set; } = 1;
    private static double _ms = 16, _cpu;
    private static long _clock, _judged;

    private static void Pace()
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp(), f = System.Diagnostics.Stopwatch.Frequency;
        double ms = (t - _clock) * 1000.0 / f;
        _clock = t;
        if (ms is > 1 and < 200) _ms += (ms - _ms) * 0.05;
        PadHalf.Settle();
        if ((t - _judged) * 2 < f) return;
        _judged = t;
        if (_render.Length < 20 || _ms < 1000.0 / 54) Quality = Math.Min(1, Quality + 0.05);
        else if (_ms > 1000.0 / 42) Quality = Math.Max(0.4, Quality - 0.10);
    }

    /// <summary>Main thread, once a frame.</summary>
    internal static void Update()
    {
        Pace();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        double now = Universe.GetElapsedSeconds();
        double dt = double.IsNaN(_last) ? 0 : now - _last;
        _last = now;
        if (dt < 0 || dt > 20) { Puffs.Clear(); dt = 0; }          // a load, a jump, high warp
        if (!Settings.Current.PadVolumes) { if (Puffs.Count > 0) Puffs.Clear(); _render = Array.Empty<Puff>(); return; }
        var sources = Fresh(Steam);
        if (dt > 0 && dt < 2) foreach (var s in sources) Emit(s, dt);
        if (Puffs.Count == 0) { _render = Array.Empty<Puff>(); return; }
        int steps = dt <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(dt / 0.05), 1, 12);
        for (int k = 0; k < steps; k++) Step(dt / steps);
        if (_tick++ % 2 == 0) Shade();
        _render = Puffs.ToArray();
        Status = $"{Puffs.Count} steam puffs";
        _cpu += ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency - _cpu) * 0.05;
        if (now - _logAt > 5 || now < _logAt) { _logAt = now; Log.Info($"PAD FX: {Puffs.Count} puffs, {sources.Count} steam source group(s), draw {FxRenderer.PadStatus}, quality {Quality:0.00}, {1000 / _ms:0} fps, simulation {_cpu:0.0} ms, FX draw {FxRenderer.DrawMs:0.0} ms CPU"); }
    }

    private static double Rand() => Rng.NextDouble();
    private static double Gauss() => (Rand() + Rand() + Rand() - 1.5) * 1.1;

    private static void Emit(Source s, double dt)
    {
        double[] d = s.Data;
        for (int i = 0; i + SteamStride <= d.Length; i += SteamStride)
        {
            int k = i / SteamStride;
            s.Owed[k] = Math.Min(s.Owed[k] + d[i + 8] * dt * Math.Clamp(Settings.Current.PadSteamAmount, 0, 3), 4);
            while (s.Owed[k] >= 1)
            {
                s.Owed[k] -= 0.8 + 0.4 * Rand();
                double3 pos = new(d[i], d[i + 1], d[i + 2]);
                double3 up = double3.Normalize(pos);
                double3 dir = double3.Normalize(new double3(d[i + 3], d[i + 4], d[i + 5]));
                double3 e1 = double3.Normalize(double3.Cross(up, Math.Abs(up.Z) < 0.9 ? new double3(0, 0, 1) : new double3(1, 0, 0)));
                double3 e2 = double3.Cross(up, e1);
                double spread = d[i + 15];
                if (spread > 1.5)
                {
                    double a = Rand() * 2 * Math.PI;
                    dir = double3.Normalize(e1 * Math.Cos(a) + e2 * Math.Sin(a) + up * (0.05 + 0.15 * Rand()));
                }
                else dir = double3.Normalize(dir + e1 * (Gauss() * spread) + e2 * (Gauss() * spread) + up * (Gauss() * spread * 0.6));
                double sc = d[i + 11];
                double groundR = pos.Length() - d[i + 12];
                pos += e1 * (Gauss() * sc) + e2 * (Gauss() * sc);
                bool small = d[i + 7] < 1.3;
                if (Puffs.Count >= MaxPuffs && !MakeRoom(small)) return;
                double3 vel = dir * (d[i + 6] * (0.80 + 0.40 * Rand()));
                pos += vel * (Rand() * dt);       // (spread over the frame: a steady stream, not beats)
                Puffs.Add(new Puff
                {
                    Planet = s.Planet, Pos = pos, Vel = vel, GroundR = groundR, R = d[i + 7] * (0.75 + 0.5 * Rand()),
                    Life = d[i + 10] * (0.7 + 0.6 * Rand()), Heat = d[i + 9], Density = d[i + 13], Buoyancy = d[i + 14] * (0.7 + 0.6 * Rand()),
                    Roll = Rand() * 6.28, Seed = Rand(), Sun = 1, Sky = 1, Stretch = 1, Axis = dir, Small = small,
                });
            }
        }
    }

    /// <summary>Full: the most evaporated vent puff goes first; a vent puff never pushes the pad's own cloud out.</summary>
    private static bool MakeRoom(bool small)
    {
        int best = -1;
        double most = -1;
        for (int i = 0; i < Puffs.Count; i++)
        {
            Puff p = Puffs[i];
            if (small && !p.Small) continue;
            double v = p.Age / p.Life + (p.Small ? 1 : 0);
            if (v > most) { most = v; best = i; }
        }
        if (best < 0) return false;
        Puffs.RemoveAt(best);
        return true;
    }

    private static void Step(double dt)
    {
        for (int i = Puffs.Count - 1; i >= 0; i--)
        {
            Puff p = Puffs[i];
            p.Age += dt;
            if (p.Age >= p.Life) { Puffs.RemoveAt(i); continue; }
            double len = p.Pos.Length(), h = len - p.GroundR;
            double3 up = p.Pos / len;
            // a light breeze, stronger with height, from one side of the site
            double3 east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            double3 north = double3.Cross(up, east);
            double3 wind = (east * -0.8 + north * 0.6) * (1.7 * Math.Pow(Math.Clamp(h, 1, 300) / 20, 0.25));
            // and its own eddies
            double w = p.Seed * 40 + p.Age * (0.5 + p.Seed * 0.4);
            wind += (east * Math.Sin(w * 1.3) + north * Math.Cos(w * 1.7)) * 0.9;
            double3 rel = p.Vel - wind;
            double s = rel.Length();
            // it swallows the air it moves through: growing, slowing, cooling
            double grow = (0.115 * (0.45 + 0.55 * Math.Min(1, p.Age / 1.0)) * s + 0.12 * Math.Sqrt(p.R)) / (1 + Math.Pow(p.R / 26, 3));
            double was = p.R;
            p.R += grow * dt;
            double mix = Math.Pow(was / p.R, 2.3);
            p.Buoyancy *= Math.Pow(was / p.R, 1.1) * Math.Exp(-dt / 10);
            p.Vel = wind + rel * (mix * Math.Exp(-dt * 0.10)) + up * (p.Buoyancy * dt);
            // (heavy with droplets: it does not keep climbing)
            p.Vel -= up * (Math.Max(double3.Dot(p.Vel, up), 0) * Math.Min(1, 0.30 * dt));
            p.Pos += p.Vel * dt;
            // on the ground it flattens and runs out
            double low = 0.52 * p.R - h;
            if (low > 0)
            {
                p.Pos += up * (low * Math.Min(1, 3 * dt));
                double vn = double3.Dot(p.Vel, up);
                if (vn < 0) { double3 flat = p.Vel - up * vn; double fl = flat.Length(); p.Vel = fl > 0.5 ? flat * (1 + Math.Min(0.5, -vn / fl * 0.5)) : flat; }
            }
            p.Heat *= Math.Exp(-dt / 0.75);
            p.Roll += dt * Math.Clamp(s / Math.Max(p.R, 0.5) * 0.45, 0.05, 2.5);
            double want = 1 + Math.Min(1.1, s / 38);
            p.Stretch += (want - p.Stretch) * Math.Min(1, dt * 4);
            if (s > 1) p.Axis = double3.Normalize(p.Axis + rel / s * Math.Min(1, dt * 3));
            double x = p.Age / p.Life;
            p.Erosion = 0.02 + 0.98 * Math.Pow(x, 1.35);
            Puffs[i] = p;
        }
    }

    /// <summary>The sun and the sky the other puffs leave to each one.</summary>
    private static void Shade()
    {
        if (Puffs.Count == 0) return;
        double3 sun = SunDir(Puffs[0].Planet);
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Puffs);
        double3 up = double3.Normalize(span[0].Pos);
        for (int i = 0; i < span.Length; i++)
        {
            double odSun = 0, odSky = 0;
            double3 pi = span[i].Pos;
            for (int j = 0; j < span.Length; j++)
            {
                if (j == i) continue;
                ref Puff q = ref span[j];
                double3 v = q.Pos - pi;
                double vv = double3.Dot(v, v), rq = q.R * 0.85, r2 = rq * rq;
                double k = q.Density * (1 - q.Erosion);
                double t = double3.Dot(v, sun), perp = vv - t * t;
                if (t > 0 && perp < r2) odSun += k * (1 - perp / r2) * Math.Min(1, t / rq);
                t = double3.Dot(v, up); perp = vv - t * t;
                if (t > 0 && perp < r2) odSky += k * (1 - perp / r2) * Math.Min(1, t / rq);
            }
            double sunNow = 0.10 + 0.90 * Math.Exp(-0.85 * odSun), skyNow = 0.34 + 0.66 * Math.Exp(-0.55 * odSky);
            double e = span[i].Age < 0.3 ? 1 : 0.15;
            span[i].Sun += (sunNow - span[i].Sun) * e;
            span[i].Sky += (skyNow - span[i].Sky) * e;
        }
    }

    /// <summary>Towards the sun, in the planet's own frame.</summary>
    private static double3 SunDir(Celestial planet)
    {
        try
        {
            if (Universe.WorldSun == null) return new double3(0, 0, 1);
            double3 d = Universe.WorldSun.GetPositionEcl() - planet.GetPositionEcl();
            return double3.Normalize(d.Transform(doubleQuat.Inverse(planet.GetCci2Cce())).Transform(doubleQuat.Inverse(planet.GetCcf2Cci())));
        }
        catch { return new double3(0, 0, 1); }
    }
}
