using System;
using System.Collections.Generic;
using System.Diagnostics;
using KittenJeb.Util;

namespace KittenJeb.Game;

/// <summary>Logs a named piece of work when it takes over 15 ms (at most once per 5 s per name): finds periodic hitches.</summary>
internal readonly struct SlowWatch : IDisposable
{
    private static readonly Dictionary<string, double> LastLog = new();
    private readonly string _name;
    private readonly long _t0;

    public SlowWatch(string name) { _name = name; _t0 = Stopwatch.GetTimestamp(); }

    public void Dispose()
    {
        double ms = (Stopwatch.GetTimestamp() - _t0) * 1000.0 / Stopwatch.Frequency;
        if (ms < 15) return;
        double wall = Environment.TickCount64 / 1000.0;
        lock (LastLog)
        {
            if (LastLog.TryGetValue(_name, out double at) && wall - at < 5) return;
            LastLog[_name] = wall;
        }
        Log.Info($"SLOW {_name}: {ms:0.0} ms");
    }
}
