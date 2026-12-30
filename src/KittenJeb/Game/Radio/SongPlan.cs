using System;
using System.Collections.Generic;

namespace KittenJeb.Game.Radio;

internal sealed class SongPlan
{
    /// <summary>bed.ogg: where the touch is, and its length; chorus.ogg, from there on: "Baby" and its length (s). build/voices/stream.py</summary>
    internal const double In = 56.72, BedLong = 60.72, Voice = .05, ChorusLong = 48.28;
    /// <summary>From here to the word only the crowd roars, evenly: a piece of it over again, or left out, is not heard (s of the song).</summary>
    internal const double Roar = 43.5;
    /// <summary>A touch that comes later than thought must not find "Baby" sung already: it aims at so long before the word (s).</summary>
    private const double Early = .13;
    /// <summary>The speeds there can be, in hundredths; build/voices/tempo.py makes them.</summary>
    internal static readonly int[] Speeds = { 94, 96, 98, 100, 102, 104, 106 };
    internal static string File(int speed) => speed == 100 ? "bed.ogg" : $"bed{speed}.ogg";

    internal enum Stage { Off, Bed, Chorus, Done }
    internal Stage At { get; private set; }
    /// <summary>What to do this frame. BedFrom: s of the song (not of the file). Jump: to another place of it, not only at another speed.</summary>
    internal record struct Do(bool StartBed, double BedFrom, int Speed, bool Jump, bool StartChorus, bool FadeBed);
    private readonly int[] _speeds;
    private double _since;
    internal int Speed { get; private set; } = 100;
    internal SongPlan(int[]? speeds = null) => _speeds = speeds is { Length: > 0 } ? speeds : new[] { 100 };

    /// <summary>touch: real s to the touch, NaN unknown. contact: it touches now. alive: it is still to be caught. bed: where the song is (s of the song). late: what the sound card needs. dt: this frame.</summary>
    internal Do Step(double dt, double touch, bool contact, bool alive, double bed, double late)
    {
        var a = new Do { Speed = Speed };
        double left = touch - Voice - late;          // the second half is to be started then
        switch (At)
        {
            case Stage.Off:
                if (contact && alive) { At = Stage.Chorus; a.StartChorus = true; return a; }
                if (!alive || !(left <= In) || left < 3) return a;
                At = Stage.Bed; Speed = a.Speed = 100; _since = 0;
                a.StartBed = a.Jump = true; a.BedFrom = Math.Max(0, In - left);
                return a;
            case Stage.Bed:
                if (contact && alive || alive && left <= dt / 2) { At = Stage.Chorus; a.StartChorus = a.FadeBed = true; return a; }
                if (!alive) { At = Stage.Done; a.FadeBed = true; return a; }
                _since += dt;
                if (!double.IsFinite(bed)) return a;
                // the ship takes its time over the arms (30-12, 16:15: it hung 3.5 s at 42 m, and "Baby" was heard before the touch): the crowd goes on
                if (bed > In + Voice - .02) { _since = 0; Speed = a.Speed = 100; a.StartBed = a.Jump = a.FadeBed = true; a.BedFrom = In - Math.Clamp(double.IsFinite(left) ? left : 1.5, .9, In - Roar); return a; }
                if (!double.IsFinite(left) || left < 1) return a;
                double Miss(int s) => bed + left * s / 100 - (In - Early);
                if (_since < Math.Clamp(left / 3, 1.2, 3) || Math.Abs(Miss(Speed)) < .1 + .03 * left) return a;
                if (bed > Roar && _since > 1 && Math.Abs(Miss(100)) > .7 + .02 * left)
                {
                    double to = Math.Clamp(In - left, Roar, In - .9);
                    if (Math.Abs(to - bed) > .6) { _since = 0; Speed = a.Speed = 100; a.StartBed = a.Jump = a.FadeBed = true; a.BedFrom = to; return a; }
                }
                int best = Speed;
                foreach (int s in _speeds) if (Math.Abs(Miss(s)) < Math.Abs(Miss(best)) - 1e-9) best = s;
                // the nearest to the real speed that is good enough, not the exact one: the touch is only known so well
                foreach (int s in _speeds) if (Math.Abs(Miss(s)) < .05 + .01 * left && Math.Abs(s - 100) < Math.Abs(best - 100)) best = s;
                // too far for any speed (let go of a warp, a computer that stood still): the only case for another place of the song
                if (Math.Abs(Miss(best)) > 1.5 + .02 * left && _since > 6) { _since = 0; Speed = a.Speed = 100; a.StartBed = a.Jump = a.FadeBed = true; a.BedFrom = Math.Clamp(In - left, 0, In); return a; }
                if (best == Speed) return a;
                _since = 0; Speed = a.Speed = best;
                a.StartBed = a.FadeBed = true; a.BedFrom = bed;
                return a;
            default: return a;
        }
    }

    /// <summary>How far the song was from the word when the second half took over, s.</summary>
    internal static double Miss(double bed) => bed - In;
    internal void Over() => At = Stage.Done;
}

/// <summary>Game seconds in a real one over the last while: a computer that stutters for a moment is not a slow one. Pure.</summary>
internal sealed class Pace
{
    private readonly Queue<(double now, double sim)> _q = new();
    private double _speed = double.NaN;

    /// <summary>One frame: the clock, the game's time, the warp.</summary>
    internal void Step(double now, double sim, double speed)
    {
        if (speed != _speed) { _q.Clear(); _speed = speed; }
        if (_q.Count > 0 && (now < _last.now || sim < _last.sim)) _q.Clear();
        _q.Enqueue(_last = (now, sim));
        while (now - _q.Peek().now > 40) _q.Dequeue();
    }
    private (double now, double sim) _last;
    internal void Stop() { _q.Clear(); }

    /// <summary>Over the last 's' seconds, or what there is of them (the first one is not counted as slow).</summary>
    internal double Over(double s)
    {
        double w = double.IsNaN(_speed) ? 1 : _speed;
        if (_q.Count < 2) return w;
        (double now, double sim) from = _q.Peek();
        foreach (var x in _q) { if (_last.now - x.now >= s) from = x; else break; }
        double t = _last.now - from.now;
        if (t < 1e-3) return w;
        double p = (_last.sim - from.sim) / t, k = Math.Min(1, t / Math.Min(s, 1.5));
        return Math.Clamp(w + (p - w) * k, .2 * w, 1.5 * w);
    }

    /// <summary>What to count on for something that is this many game seconds away.</summary>
    internal double Ahead(double gameS) => Over(Math.Clamp(gameS, 4, 35));
}
