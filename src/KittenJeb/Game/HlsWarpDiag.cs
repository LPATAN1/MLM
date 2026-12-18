using System;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Development (LegTest elevprof=1): as soon as the elevator's cage stands on the Moon, the profiler runs for 5 minutes and every 5 s a
/// WARPDIAG line gives warp, fps and each vehicle's situation, while the pilot takes the warp up (user 11-03: bad fps at a high warp
/// with the elevator down and a kitten out). Reads only: it changes nothing in the flight.
/// </summary>
internal static class HlsWarpDiag
{
    public static bool Armed;
    private static bool _started;
    private static double _last, _untilWall;
    private static int _frames;

    public static void Update()
    {
        if (!Armed || Universe.CurrentSystem == null) return;
        double wall = Environment.TickCount64 / 1000.0;
        _frames++;
        if (!_started)
        {
            if (wall - _last < 1) return;
            _last = wall;
            _frames = 0;
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (!HlsRope.Active(v) || !HlsRope.PodGrounded(v)) continue;
                _started = true;
                _untilWall = wall + 300;
                if (Patches.Instance != null) KsaProfiler.Start(Patches.Instance);
                KsaProfiler.Until = Environment.TickCount64 + 300_000;
                Log.Info("WARPDIAG: the cage is on the ground, measuring for 5 minutes");
                return;
            }
            return;
        }
        if (wall - _last < 5) return;
        double dt = wall - _last;
        _last = wall;
        var sb = new System.Text.StringBuilder();
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>()) sb.Append($" | {v.Id} {v.Situation} parts {v.Parts.Count}");
        Log.Info(FormattableString.Invariant($"WARPDIAG warp x{Universe.GetSimulationSpeed():0} achieved {Universe.GetAchivedSpeedFraction():0.00}: {_frames / dt:0.0} fps{sb}"));
        _frames = 0;
        if (wall > _untilWall) { Armed = false; Log.Info("WARPDIAG: done"); }
    }
}
