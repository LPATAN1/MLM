using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Brutal.Numerics;
using Brutal.VulkanApi;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game;

/// <summary>
/// Where the graphics card's time goes, in the log, with the game's own stopwatch (the Profiler window's): 24 frames every 40 s, nothing of what is drawn is touched. Above all the six layers of the sun's shadow
/// (user 12-30: "Ganariamos mucho con el punto 1?"): what the vehicles take in each, and in how many of them no vehicle can throw a shadow at all. Only measured, so that the answer is a number.
/// </summary>
internal static class GpuMeter
{
    private const int Frames = 24;
    private const double Every = 40;
    private static readonly ProfilerTag VesselTag = new("KittenJeb: vehicles in a shadow layer"u8);
    private static double _next = Environment.TickCount64 / 1000.0 + 30;
    private static int _left, _wait, _from;
    private static bool _off, _open;

    /// <summary>Once a frame, from the drawing.</summary>
    public static void Step()
    {
        if (_off) return;
        try
        {
            GpuProfiler gpu = Profiler.Gpu;
            if (_left > 0)
            {
                if (--_left > 0) return;
                gpu.IsActive = false;
                _wait = 10;          // those still on the card come in
                return;
            }
            if (_wait > 0) { if (--_wait == 0 && !gpu.IsActive) Tell(gpu); return; }
            double wall = Environment.TickCount64 / 1000.0;
            if (wall < _next) return;
            _next = wall + Every;
            if (!gpu.IsSupported) { _off = true; Log.Info("GPU: this card has no stopwatch"); return; }
            if (gpu.IsActive || gpu.Paused || gpu.Frames.Length < 60 || Program.ControlledVehicle == null) return;          // the Profiler window has it
            _from = gpu.LastCompleteFrameIndex;
            _left = Frames;
            gpu.IsActive = true;
        }
        catch (Exception ex) { Stop("the stopwatch", ex); }
    }

    private static void Stop(string what, Exception ex)
    {
        _off = true;
        try { if (_left > 0) Profiler.Gpu.IsActive = false; } catch { }
        Log.Error($"GPU: {what}; no more of it", ex);
    }

    /// <summary>Round the game's own drawing of all vehicles into one shadow layer.</summary>
    internal static void Begin(CommandBuffer cmd) { _open = _left > 0 && !_off; if (_open) Profiler.Gpu.Begin(VesselTag, cmd); }
    internal static void End(CommandBuffer cmd) { if (_open) Profiler.Gpu.End(cmd); _open = false; }

    private static void Tell(GpuProfiler gpu)
    {
        int len = gpu.Frames.Length, had = ((gpu.LastCompleteFrameIndex - _from) % len + len) % len, n = 0;
        if (had < 6) return;
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency, all = 0;
        var tags = new Dictionary<int, double>();
        var layer = new double[8]; var ours = new double[8];
        int[] ids = Profiler.GpuTag.ShadowCascade.Select(t => t.Index).ToArray();
        for (int k = 3; k <= had; k++)
        {
            ProfilerFrame f = gpu.Frames[(_from + k + len) % len];
            if (!f.IsValid || f.SampleCount < 2) continue;
            n++;
            ReadOnlySpan<Sample> l = f.AsSpan();
            all += l[0].Ticks * ms;
            for (int i = 1; i < l.Length; i++)
            {
                double t = l[i].Ticks * ms;
                int c = Array.IndexOf(ids, l[i].IdIndex);
                if (c >= 0 && c < 8) layer[c] += t;
                else if (l[i].IdIndex == VesselTag.Index && l[i].ParentIndex < l.Length) { int o = Array.IndexOf(ids, l[l[i].ParentIndex].IdIndex); if (o >= 0 && o < 8) ours[o] += t; }
                else tags[l[i].IdIndex] = tags.GetValueOrDefault(l[i].IdIndex) + t;
            }
        }
        if (n == 0) return;
        string N(double v, string f = "0.00") => v.ToString(f, CultureInfo.InvariantCulture);
        Log.Info($"GPU: {N(all / n, "0.0")} ms a frame ({App.FramesPerSecond} fps, {n} frames): " + string.Join(", ", tags.Where(t => t.Value / n >= .1).OrderByDescending(t => t.Value).Take(18)
            .Select(t => $"{Encoding.UTF8.GetString(Profiler.GetTag(t.Key).RawBytes)} {N(t.Value / n)}")));
        var (touch, most) = Touch();
        double free = 0, sum = 0;
        var parts = new List<string>();
        for (int c = 0; c < touch.Length && c < 8; c++)
        {
            double v = ours[c] / n;
            sum += v;
            if (touch[c] == 0) free += v;
            parts.Add($"{c + 1}: {N(layer[c] / n)} (vehicles {N(v)}, {touch[c]} of {most} reach it)");
        }
        Log.Info($"GPU: sun's shadow layers, ms: {string.Join("; ", parts)}. Vehicles {N(sum)} in all, {N(free)} of it in layers that none reaches = {N(all > 0 ? 100 * free * n / all : 0, "0.0")} % of the frame");
    }

    /// <summary>How many vehicles lie, seen from the sun, over each layer: the sphere round them against its square and the softest edge it can have. How far towards the sun does not count: what stands there throws its shadow in.</summary>
    private static (int[] touch, int all) Touch()
    {
        CascadedShadowSystem sun = Program.GetCSMSystem();
        CascadedShadowMap.CascadeData[] data = sun.CascadeData;
        var r = new int[Math.Min(data.Length, sun.CurrentSettings.CascadeCount)];
        int all = 0;
        if (Program.MainViewport?.GetCamera() is not { } cam || Universe.CurrentSystem == null) return (r, 0);
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v.IsDisposed) continue;
            double3 p = cam.GetPositionEgo(v);
            if (!(p.Length() < 2e5)) continue;          // the farthest layer ends long before
            all++;
            for (int i = 0; i < r.Length; i++)
            {
                float4x4 m = data[i].ViewProj;
                double half = sun.CascadeSizeWs[i].X / 2;
                if (!(half > 0)) { r[i]++; continue; }
                double x = p.X * m.M11 + p.Y * m.M21 + p.Z * m.M31 + m.M41, y = p.X * m.M12 + p.Y * m.M22 + p.Z * m.M32 + m.M42;
                double reach = 1 + (v.BoundingSphereRadiusBody + sun.CurrentSettings.MaxPenumbraWorld * 2 + 5) / half;
                if (Math.Abs(x) <= reach && Math.Abs(y) <= reach) r[i]++;
            }
        }
        return (r, all);
    }
}
