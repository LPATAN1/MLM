using System;
using System.Diagnostics;
using KSA;

namespace KittenJeb.Util;

/// <summary>
/// The game time that went by since the last look, for everything that is charged by the clock (the habitats' air, the machines, the farm, the food).
/// Loading a game moves the clock by years in one frame, and that is not time gone by: a kitten saved inside a habitat breathed ten years at once
/// (533000 ppm of CO2, "no good air" for half an hour) and each load gave the colony up to three years of ingots (12-25). So: Reset() on every load, and
/// whatever happens never more than the warp could have run in the real time since. New code that counts game time uses this, not a "_last" of its own.
/// </summary>
internal sealed class GameClock
{
    private const double SlackS = 30, HitchS = 10;      // game seconds always allowed; real seconds of a hitch the game may still hand out a frame or more later
    private double _game = double.NaN, _wall, _speed = 1, _credit;

    public void Reset() { _game = double.NaN; _credit = 0; }

    /// <summary>The seconds since the last call; 0 the first time and after Reset.</summary>
    public double Step() => Step(Game.KsaBridge.Now, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, Universe.GetSimulationSpeed());

    internal double Step(double game, double wall, double speed)
    {
        bool first = double.IsNaN(_game);
        double gap = game - _game, real = Math.Max(0, wall - _wall), fast = Math.Max(1, Math.Max(speed, _speed));      // the warp now or a frame ago, the faster
        _game = game; _wall = wall; _speed = speed;
        if (first) return 0;
        // what the warp can have run, kept for a while: the game hands out a hitch's time a frame later, when that frame itself was short
        _credit = Math.Min(_credit + real * fast * 1.5, HitchS * fast * 1.5);
        if (!(gap > 0)) return 0;                                   // paused, or an older game loaded
        double t = Math.Min(gap, SlackS + _credit);
        _credit = Math.Max(0, _credit - t);
        return t;
    }
}
