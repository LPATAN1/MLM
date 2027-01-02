using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Frame-rate watchdog: when the game runs slow (under 25 fps for 10 s) the log gets the frame time, what the
/// controlled vehicle is made of (parts, engines, RCS jets) and how much of each frame KittenJeb's own hooks take,
/// so a "8 fps with this ship" report says whether the time goes to the mod or to the game.
/// </summary>
internal static class Perf
{
    private static readonly Dictionary<string, long> _ticks = new();
    private static long _frameStart, _windowStart;
    private static int _frames;
    private static double _lastReport = double.NegativeInfinity;
    public static double ReportEvery = 60;       // s; LegTest launch tests: 10

    public static long Start() => Stopwatch.GetTimestamp();

    /// <summary>using (Perf.T("name")) { ... }: times a block (no allocation) into the PERF line (11-19: the base's sim, drawing and HUD were not measured).</summary>
    public static Scope T(string name) => new(name);
    public readonly struct Scope : System.IDisposable
    {
        private readonly string _n; private readonly long _t;
        public Scope(string n) { _n = n; _t = Stopwatch.GetTimestamp(); }
        public void Dispose() => Add(_n, _t);
    }

    public static void Add(string name, long start)
    {
        long dt = Stopwatch.GetTimestamp() - start;
        _ticks[name] = (_ticks.TryGetValue(name, out long t) ? t : 0) + dt;
        _frameMine += dt;
        if (dt > _worst) { _worst = dt; _worstName = name; }
    }

    private static long _frameMine, _worst;
    private static string _worstName = "";
    private static double _avgMs = double.NaN, _hitchLogAt = double.NegativeInfinity;
    private static int _hitches;
    // the .NET garbage collector, frame by frame: a full collection on the game's ~11 GB heap is the suspect of the
    // ~1 s stutters every few seconds (10-30); the HITCH line says if the frame had one and how long it paused
    private static int _gc0, _gc1, _gc2;
    private static System.TimeSpan _gcPause;

    /// <summary>A frame far slower than the ones around it (the pilot: smooth fps, then a stutter - in the RCS docking and the
    /// re-entry, 10-22): logged with how much of it was KittenJeb, so a stutter says whether it is the mod or the game.</summary>
    private static void Hitch(Vehicle v, double ms)
    {
        double mine = _frameMine * 1000.0 / Stopwatch.Frequency;
        string most = _worst > 0 ? string.Create(CultureInfo.InvariantCulture, $" (most: {_worstName} {_worst * 1000.0 / Stopwatch.Frequency:0.0})") : "";
        _frameMine = 0; _worst = 0;
        int g0 = System.GC.CollectionCount(0), g1 = System.GC.CollectionCount(1), g2 = System.GC.CollectionCount(2);
        System.TimeSpan pause = System.GC.GetTotalPauseDuration();
        int d0 = g0 - _gc0, d1 = g1 - _gc1, d2 = g2 - _gc2;
        double pauseMs = (pause - _gcPause).TotalMilliseconds;
        _gc0 = g0; _gc1 = g1; _gc2 = g2; _gcPause = pause;
        if (double.IsNaN(_avgMs)) { _avgMs = ms; return; }
        if (ms > System.Math.Max(3 * _avgMs, 40))
        {
            _hitches++;
            double nowS = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (nowS - _hitchLogAt > 1)
            {
                _hitchLogAt = nowS;
                string gc;
                try
                {
                    var info = System.GC.GetGCMemoryInfo();
                    gc = $"GC {d0}/{d1}/{d2} (gen0/1/2) paused {pauseMs:0} ms, heap {System.GC.GetTotalMemory(false) / 1e9:0.00} GB, "
                         + $"process {Process.GetCurrentProcess().WorkingSet64 / 1e9:0.0} GB, load {info.MemoryLoadBytes / 1e9:0.0}/{info.TotalAvailableMemoryBytes / 1e9:0.0} GB";
                }
                catch { gc = "GC ?"; }
                Log.Debug(string.Create(CultureInfo.InvariantCulture, $"HITCH: frame {ms:0} ms (usual {_avgMs:0.0} ms), KittenJeb {mine:0.0} ms of it{most}, on '{v.Id}' ({_hitches} so far); {gc}; warp x{Universe.GetSimulationSpeed():0}"));
            }
            return;
        }
        _avgMs += 0.05 * (ms - _avgMs);
    }

    /// <summary>Call once per frame (the controlled vehicle's update).</summary>
    public static void Frame(Vehicle v)
    {
        long now = Stopwatch.GetTimestamp();
        if (_windowStart == 0) { _windowStart = now; _frameStart = now; return; }
        _frames++;
        Hitch(v, (now - _frameStart) * 1000.0 / Stopwatch.Frequency);
        _frameStart = now;
        double window = (now - _windowStart) / (double)Stopwatch.Frequency;
        if (window < 10) return;
        double fps = _frames / window;
        if (window > 0 && Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency - _lastReport > ReportEvery)
        {
            _lastReport = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            double ms(long t) => t * 1000.0 / Stopwatch.Frequency / System.Math.Max(_frames, 1);
            string mine = string.Join(", ", _ticks.OrderByDescending(kv => kv.Value).Take(16)
                .Select(kv => kv.Key + " " + ms(kv.Value).ToString("0.00", CultureInfo.InvariantCulture)));
            int parts = 0, jets = 0, engines = 0, tanks = 0;
            try
            {
                parts = v.Parts.Parts.Length;
                jets = v.Parts.Modules.Get<ThrusterController>().Length;
                engines = v.Parts.Modules.Get<Rocket>().Length;
                tanks = v.Parts.Modules.Get<Tank>().Length;
            }
            catch { }
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"PERF: {fps:0.0} fps ({1000 / fps:0.0} ms/frame) on '{v.Id}': {parts} parts, {engines} rockets (incl. RCS jets), {jets} RCS controllers, {tanks} tanks. KittenJeb per frame (ms): {mine}"));
        }
        _frames = 0;
        _windowStart = now;
        _ticks.Clear();
    }
}
