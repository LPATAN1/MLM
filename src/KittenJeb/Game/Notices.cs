using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The lines in the middle of the screen, few of them (user 12-28: "saltan muchisimas cosas en pantalla ... que molestan bastante"). KSA adds one for every touch of the warp keys and keeps each
/// for seconds, one under another; the company added two or three for one order. Now one line of the warp and one of good news, the newest, and nothing twice. Bad news all stay.
/// </summary>
internal static class Notices
{
    internal enum Kind { Other, Warp, Good }

    /// <summary>Which to take away: of the warp's and of the good news all but the newest, of the same words all but the newest. Pure.</summary>
    internal static List<int> Old(IReadOnlyList<(string text, double until, Kind kind)> all)
    {
        var gone = new List<int>();
        for (int i = 0; i < all.Count; i++)
            for (int k = 0; k < all.Count; k++)
            {
                if (k == i || !(all[k].until > all[i].until || all[k].until == all[i].until && k > i)) continue;
                if (all[k].text != all[i].text && (all[i].kind == Kind.Other || all[k].kind != all[i].kind)) continue;
                gone.Add(i);
                break;
            }
        return gone;
    }

    private static readonly HashSet<string> Good = new();
    private static List<TimedAlert>? _all;
    private static AccessTools.FieldRef<TimedAlert, string>? _text;
    private static AccessTools.FieldRef<TimedAlert, double>? _until;
    private static HashSet<string>? _speeds;
    private static readonly List<(string, double, Kind)> _now = new();
    private static bool _failed;

    /// <summary>Good news of the company: seen until the next one.</summary>
    public static void Say(string s)
    {
        if (Good.Count > 200) Good.Clear();
        Good.Add(s);
        TimedAlert.Create(s, new Brutal.Numerics.byte4(120, 220, 140, 255), 5);
        Tick();
    }

    /// <summary>Main thread, once a frame.</summary>
    public static void Tick()
    {
        if (_failed) return;
        try
        {
            if (_all == null)
            {
                _all = (List<TimedAlert>)AccessTools.Field(typeof(TimedAlert), "All").GetValue(null)!;
                _text = AccessTools.FieldRefAccess<TimedAlert, string>("_displayName");
                _until = AccessTools.FieldRefAccess<TimedAlert, double>("_expirePlayerTime");
            }
            if (_all.Count < 2) return;
            if (_speeds == null || _speeds.Count == 0) { _speeds = new(); foreach (SimSpeed s in Universe.GetSimulationSpeeds()) if (s.AlertTitle is { Length: > 0 } t) _speeds.Add(t); }
            _now.Clear();
            foreach (TimedAlert a in _all)
            {
                string t = _text!(a) ?? "";
                _now.Add((t, _until!(a), _speeds.Contains(t) || t.StartsWith("Simulation x", StringComparison.Ordinal) ? Kind.Warp : Good.Contains(t) ? Kind.Good : Kind.Other));
            }
            List<int> old = Old(_now);
            for (int i = old.Count - 1; i >= 0; i--) _all.RemoveAt(old[i]);
        }
        catch (Exception ex) { _failed = true; Log.Error("notices", ex); }
    }
}
