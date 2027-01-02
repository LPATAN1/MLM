using System;
using System.Collections.Generic;
using System.Linq;

namespace KittenJeb.Game.Radio;

/// <summary>What can be said at each moment, by the number of the cut (VOCES). Several for one moment: any of them, never the same twice running (user 12-30).</summary>
internal static class Lines
{
    internal static readonly Dictionary<string, int[]> Of = new()
    {
        ["poll"] = new[] { 1 }, ["green"] = new[] { 6, 7 }, ["launch"] = new[] { 3 }, ["liftoff"] = new[] { 11, 12 },
        ["pressure"] = new[] { 21 }, ["maxq"] = new[] { 27 }, ["supersonic"] = new[] { 22 }, ["pitch"] = new[] { 19 },
        ["meco"] = new[] { 31 }, ["shipstart"] = new[] { 34 }, ["separation"] = new[] { 36 }, ["shippressure"] = new[] { 90 }, ["views"] = new[] { 28 }, ["nominal"] = new[] { 92 },
        ["boostback"] = new[] { 43 }, ["boostbackoff"] = new[] { 44 }, ["comingback"] = new[] { 48 },
        ["asked"] = new[] { 53 }, ["boostergo"] = new[] { 50, 51, 59, 60 }, ["boosternogo"] = new[] { 52, 65 },
        ["fts"] = new[] { 67 }, ["burn20"] = new[] { 68 }, ["boosterburn"] = new[] { 71, 159 }, ["boostercaught"] = new[] { 75 }, ["insane"] = new[] { 81 }, ["onedown"] = new[] { 81, 82 }, ["splash"] = new[] { 84 },
        ["seco"] = new[] { 95 }, ["shipfts"] = new[] { 104 }, ["orbit"] = new[] { 102 },
        ["deploy"] = new[] { 105 }, ["door"] = new[] { 151, 152 }, ["firstout"] = new[] { 153 }, ["allout"] = new[] { 110 },
        ["cargodoor"] = new[] { 151 },          // the V3 Cargo: any payload, so no PEZ, no "first one", no Starlinks
        ["deorbit2"] = new[] { 114 }, ["relight"] = new[] { 155 }, ["relightoff"] = new[] { 113 },
        ["entry"] = new[] { 117, 119 }, ["attitude"] = new[] { 118 }, ["plasma"] = new[] { 120 }, ["flaps"] = new[] { 121 }, ["trajectory"] = new[] { 123 }, ["cooling"] = new[] { 122 }, ["transonic"] = new[] { 128 },
        ["shipgo"] = new[] { 132, 60 }, ["shipnogo"] = new[] { 65 }, ["gate"] = new[] { 158 },
        ["min3"] = new[] { 133 }, ["min1"] = new[] { 134 }, ["sec45"] = new[] { 135 }, ["sec20"] = new[] { 136 }, ["target"] = new[] { 137 },
        ["shipburn"] = new[] { 156 }, ["flip"] = new[] { 138 }, ["shipcaught"] = new[] { 160 }, ["shipinsane"] = new[] { 141 }, ["both"] = new[] { 147, 149 }, ["bye"] = new[] { 149 },
    };

    /// <summary>9: the moment itself, nothing may be in its way. 7: on the clock. 5: worth saying. 2: only if there is room.</summary>
    internal static int Rank(string key) => key switch
    {
        "liftoff" or "meco" or "shipstart" or "separation" or "boosterburn" or "boostercaught" or "shipburn" or "shipcaught" or "boostergo" or "boosternogo" or "shipgo" or "shipnogo" or "seco" or "launch" => 9,
        "poll" or "green" or "maxq" or "supersonic" or "pitch" or "boostback" or "boostbackoff" or "burn20" or "min3" or "min1" or "sec45" or "sec20" or "target" or "flip" or "gate" or "orbit" or "splash"
            or "deploy" or "door" or "cargodoor" or "firstout" or "allout" or "relight" or "relightoff" or "entry" or "flaps" or "transonic" => 7,
        "pressure" or "shippressure" or "nominal" or "views" or "trajectory" or "attitude" or "cooling" => 2,
        _ => 5,
    };

    /// <summary>How long (s) it may wait for its turn and still be true.</summary>
    internal static double Stale(string key) => key switch
    {
        "separation" => 4, "shipstart" => 1.5, "boostback" => 3, "boosterburn" or "shipburn" => 1.2, "flip" => 1, "liftoff" => 1, "maxq" => 1.5, "supersonic" => 2.5, "pitch" => 2.5,
        "burn20" or "min1" or "sec45" or "sec20" or "target" => .8, "min3" => 3, "green" => 4, "boostergo" or "boosternogo" or "shipgo" or "shipnogo" => 6, "asked" => 1,
        "shipfts" or "comingback" or "onedown" or "insane" or "both" or "bye" or "shipinsane" => 10, "pressure" or "shippressure" or "nominal" or "views" or "trajectory" or "attitude" or "cooling" => 6,
        _ => 2,
    };
}

/// <summary>One voice at a time, the one that matters most, and nothing that would still be talking when something bigger comes. Pure; every time in real seconds.</summary>
internal sealed class Announcer
{
    internal readonly record struct Cut(int Number, double Seconds, string File);
    private readonly record struct Wait(string Key, double At, double Till);

    private readonly Dictionary<int, Cut> _cuts;
    private readonly Random _dice;
    private readonly List<Wait> _wait = new();
    private readonly Dictionary<string, int> _last = new();
    private readonly Dictionary<string, double> _said = new();
    private double _till = double.NegativeInfinity;
    /// <summary>s between one voice and the next (user 12-30: with .12 "PEZ door is open" and "First one's deployed" were heard as one).</summary>
    internal const double Breath = .4;
    public string Now { get; private set; } = "";

    public Announcer(IEnumerable<Cut> cuts, Random dice) { _cuts = cuts.ToDictionary(c => c.Number); _dice = dice; }

    public bool Talking(double now) => now < _till;
    public void Clear() => _wait.Clear();
    /// <summary>It has been answered meanwhile.</summary>
    public void Drop(string key) => _wait.RemoveAll(w => w.Key == key);
    /// <summary>The voice was stopped.</summary>
    public void Hush(double now) { _till = now; Now = ""; }

    /// <summary>In: seconds from now.</summary>
    public void Call(string key, double now, double In = 0)
    {
        if (!Lines.Of.ContainsKey(key)) return;
        // two crafts at once (four caught together): said once
        if (_said.TryGetValue(key, out double t) && now + In - t is >= 0 and < 5 || _wait.Exists(w => w.Key == key)) return;
        _wait.Add(new Wait(key, now + In, now + In + Lines.Stale(key)));
    }

    /// <summary>The cut to start now, if any. due: what is about to happen, how much it matters and in how long.</summary>
    public Cut? Next(double now, IReadOnlyList<(int rank, double inS)> due)
    {
        _wait.RemoveAll(w => now > w.Till);
        if (Talking(now)) return null;
        Now = "";
        foreach (Wait w in _wait.Where(w => w.At <= now).OrderByDescending(w => Lines.Rank(w.Key)).ThenBy(w => w.At).ToList())
        {
            int rank = Lines.Rank(w.Key);
            // of several, those that are over in time
            var fit = Lines.Of[w.Key].Where(n => _cuts.TryGetValue(n, out Cut c) && !due.Any(d => d.rank > rank && d.inS > -.2 && d.inS < c.Seconds + .1)).ToList();
            if (fit.Count == 0) { if (!Lines.Of[w.Key].Any(_cuts.ContainsKey)) _wait.Remove(w); continue; }
            if (fit.Count > 1 && _last.TryGetValue(w.Key, out int last)) fit.Remove(last);
            Cut cut = _cuts[fit[_dice.Next(fit.Count)]];
            _last[w.Key] = cut.Number;
            _said[w.Key] = now;
            _wait.Remove(w);
            _till = now + cut.Seconds + Breath;
            Now = w.Key;
            return cut;
        }
        return null;
    }
}
