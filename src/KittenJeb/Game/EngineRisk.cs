using System;
using System.Collections.Generic;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A Raptor breaks: 1 % each and flight (user 12-27: "de momento fijemos siempre al 1%" until there are tests), less in a craft that has been tested (Tested, 12-28). Half of it on the way up, at any
/// moment of the burn; the rest when the engines are lit for the way home.
/// </summary>
internal static class EngineRisk
{
    public const double PerFlight = 0.01;
    /// <summary>What part of it falls on the way up, on the boostback and on the booster's landing burn; the ship has the way up and its landing.</summary>
    public const double Up = PerFlight * 0.5, Boostback = PerFlight * 0.25, Landing = PerFlight * 0.25, ShipLanding = PerFlight * 0.5;
    /// <summary>The burns the way up's failures are spread over (s): a little shorter than the real ones, so that each one drawn is seen.</summary>
    public const double BoosterBurn = 120, ShipBurn = 240;
    /// <summary>What is left of it after a cryo test and a static fire: 1 %, 0.6 % with one of them, 0.3 % with both.</summary>
    public static double Tested(bool cryo, bool fired) => cryo && fired ? 0.3 : cryo || fired ? 0.6 : 1;
    public static readonly Random Dice = new();

    /// <summary>Which of `n` engines break, and how long after the start.</summary>
    public static List<(int i, double at)> Draw(int n, double chance, double over, Random rnd)
    {
        var l = new List<(int, double)>();
        for (int i = 0; i < n; i++) if (rnd.NextDouble() < chance) l.Add((i, rnd.NextDouble() * over));
        return l;
    }
    /// <summary>...each with a chance of its own: one the checks found bad (Poll/Flaws).</summary>
    public static List<(int i, double at)> Draw(int n, Func<int, double> chance, double over, Random rnd)
    {
        var l = new List<(int, double)>();
        for (int i = 0; i < n; i++) if (rnd.NextDouble() < chance(i)) l.Add((i, rnd.NextDouble() * over));
        return l;
    }

    /// <summary>The way up of one stack: the booster's engines drawn as it leaves the pad, the ship's as they light.</summary>
    public sealed class Ascent
    {
        private readonly List<(Rocket r, double at)> _due = new();
        private bool _booster, _ship;
        private double _look;

        public void Tick(Vehicle v, bool contact, double now)
        {
            if (contact) { _due.Clear(); _booster = _ship = false; return; }
            for (int i = _due.Count - 1; i >= 0; i--)
                if (now >= _due[i].at) { EngineModes.Fail(v, _due[i].r); _due.RemoveAt(i); }
            if (_ship || now < _look && _look - now < 2) return;
            _look = now + 0.5;
            if (StarshipControl.IsBooster(v)) { if (!_booster) { _booster = true; Plan(v, true, BoosterBurn, now); } return; }
            // only the ship that comes back to the tower: HLS, Cargo and Depot burn for the Moon on their vacuum engines alone, which cannot make up for one that is missing
            if (!ComesBack(v)) { _ship = true; return; }
            if (KsaBridge.EngineStatus(v).active == 0) return;
            _ship = true;
            Plan(v, false, ShipBurn, now);
        }

        private void Plan(Vehicle v, bool booster, double over, double now)
        {
            var all = EngineModes.Raptors(v, booster);
            foreach (var (i, at) in Draw(all.Count, k => Poll.Flaws.Chance(v, all[k].r, Up, false), over, Dice)) _due.Add((all[i].r, now + at));
        }
    }

    private static bool ComesBack(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts) if (p.Template.Id == "KJV3_SHIP_CORE") return true;
        return false;
    }
}
