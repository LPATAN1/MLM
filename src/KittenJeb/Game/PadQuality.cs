using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Water, smoke and steam of two pads at once (user 12-17: everything from both, as good as it gets, and if it lags only the one farther
/// from the camera gets cheaper, live). The nearest pad always runs in full. The others run in full too while the game holds its frame
/// rate; under 45 fps they lose particles step by step (fewer, larger ones), over 58 they get them back.
/// </summary>
internal static class PadQuality
{
    private const double SlowMs = 1000.0 / 45, FastMs = 1000.0 / 58, Floor = 0.25;
    private static readonly Dictionary<Vehicle, (double dist, long at)> Seen = new();
    private static double _far = 1, _ms = 14, _nearest = double.PositiveInfinity;
    private static long _last, _step;
    private static bool _logged;

    /// <summary>Once a frame.</summary>
    public static void Tick()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double ms = (now - _last) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _last = now;
        if (ms is > 1 and < 250) _ms += (ms - _ms) * 0.04;
        if (Seen.Count == 0) { _far = 1; return; }
        long wall = Environment.TickCount64;
        _nearest = double.PositiveInfinity;
        List<Vehicle>? old = null;
        int far = 0;
        foreach (var kv in Seen)
            if (wall - kv.Value.at > 500) (old ??= new()).Add(kv.Key);
            else _nearest = Math.Min(_nearest, kv.Value.dist);
        if (old != null) foreach (Vehicle v in old) Seen.Remove(v);
        foreach (var kv in Seen) if (IsFar(kv.Value.dist)) far++;
        if (wall - _step < 400) return;
        _step = wall;
        double was = _far;
        if (far == 0) _far = Math.Min(1, _far + 0.1);
        else if (_ms > SlowMs) _far = Math.Max(Floor, _far - 0.1);
        else if (_ms < FastMs) _far = Math.Min(1, _far + 0.04);
        if (_far < was && !_logged) { _logged = true; Log.Info(FormattableString.Invariant($"pad quality: {1000 / _ms:0} fps - the farther pad's water and smoke get cheaper")); }
        if (_far >= 1) _logged = false;
    }

    private static bool IsFar(double dist) => dist > _nearest * 1.25 + 60;

    /// <summary>Share of its particles this vehicle's pad effects may use now (1 = all). Call each frame while they run.</summary>
    public static float Share(Vehicle v)
    {
        try
        {
            Camera cam = Program.MainViewport.GetCamera();
            double d = cam.EclToEgo(v.GetPositionEcl()).Length();
            Seen[v] = (d, Environment.TickCount64);
            return IsFar(d) ? (float)_far : 1f;
        }
        catch { return 1f; }
    }

    /// <summary>Fewer particles are drawn larger: the same cloud.</summary>
    public static float SizeFor(float share) => share >= 0.999f ? 1f : MathF.Min(1f / MathF.Pow(MathF.Max(share, 0.1f), 0.4f), 1.7f);
}
