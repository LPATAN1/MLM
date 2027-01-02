using System;
using System.Collections.Generic;
using System.Linq;

namespace KittenJeb.Game.Control;

/// <summary>A camera that can be shown. Id: "s:" one of the site's (track, wide; tower and pad with the pad's number; test with the craft that is at Massey's), "c:S42:..." one a craft carries, "v:S42" beside
/// it in flight: by the craft's name, so that a picture stays with its craft whatever the room follows and whatever parts from it. Group: P the site's; of the flight that is followed S the ship's, B the booster's; O of any other.</summary>
internal sealed record Cam(string Id, string Name, char Group = 'P', string Craft = "")
{
    public string Full => Craft.Length > 0 ? Craft + "  " + Name : Name;
    /// <summary>What it shows, for the order in which the director takes them: outside first, then the engines, then the rest.</summary>
    public int Kind { get; } = Name.Contains("FLAP") || Name.Contains("FIN") ? 0 : Name.Contains("ENGINE") ? 2 : Name.StartsWith("DOCKING", StringComparison.Ordinal) || Name.StartsWith("DOOR", StringComparison.Ordinal) || Name.StartsWith("TOUCHDOWN", StringComparison.Ordinal) ? 4 : Name.StartsWith("CAMERA", StringComparison.Ordinal) ? 3 : 1;
}

/// <summary>What the director looks at: one craft.</summary>
internal readonly record struct Craft1(bool There, bool Ground, double Alt, double Vert, double FromPad, bool Seen)
{
    public bool Down => There && !Ground && Vert < -5;
    /// <summary>On its last kilometres to the tower.</summary>
    public bool Landing => Down && Alt < 9000 && FromPad < 20000;
}

/// <summary>Test: what is followed stands at Massey's. CrewUp: a crew that goes aboard is up at the access arm, no more by the cars.</summary>
internal readonly record struct Scene(double T, bool Apart, Craft1 Ship, Craft1 Boost, bool Test = false, bool CrewUp = false, bool Bay = false);

/// <summary>Chooses what the wall's three pictures show, as a broadcast does, while AUTO is on. Off (its button, or a camera chosen by hand) all three stay as they are: nothing changes but what the player presses
/// (user 12-29: they changed "sin tocar nada y con AUTO en off": only the picture chosen by hand stood still, and not even that one once its camera was gone for a moment).</summary>
internal sealed class Director
{
    public readonly string[] Now = { "", "", "" };
    public bool Auto { get; private set; } = true;
    private readonly Cam?[] _seen = new Cam?[3];
    /// <summary>The camera of a picture; with AUTO off also one that is not there at the moment.</summary>
    public Cam? Shown(int i) => Now[i].Length > 0 && _seen[i] is { } c && c.Id == Now[i] ? c : null;
    private string _phase = "";
    private bool _new;
    private double _since;
    /// <summary>How long a picture stays in the middle, and how long at least when something else begins (lift-off and a catch cut in at once).</summary>
    public const double Shot = 14, Least = 4;

    public static string PhaseOf(in Scene s)
    {
        if (s.Test) return "test";
        if (s.Boost.Landing || s.Ship.Landing)
        {
            Craft1 a = s.Boost.Landing ? s.Boost : s.Ship;
            return (s.Boost.Landing ? "booster " : "ship ") + (a.Alt < 1800 ? "catch" : "down");
        }
        if (s.Bay) return "bay";          // its payload goes out
        if (s.Apart) return "apart";
        bool ground = s.Ship.There ? s.Ship.Ground : s.Boost.Ground;
        if (!double.IsNaN(s.T) && s.T is > -12 and < 9) return "liftoff";
        return ground ? "pad" : "up";
    }

    /// <summary>The order of the pictures for a phase: the wall's middle goes round the first list; the small ones take the first of theirs that is free.</summary>
    private static (string[] main, string[] a, string[] b) Plan(string phase, in Scene s)
    {
        string far = s.Ship.Seen || s.Boost.Seen ? "s:track" : "";
        switch (phase)
        {
            case "test": return (new[] { "s:test", "c:S:E", "c:B:E", "c:S:0", "c:B:0" }, new[] { "c:S:E", "c:B:E" }, new[] { "c:S:0", "c:B:0", "s:track" });
            case "pad": return (new[] { "s:track", "s:tower", "s:pad", "s:wide" }, new[] { s.CrewUp ? "s:crewarm" : "s:crewcar", "s:tower", "s:track" }, new[] { "s:pad", "s:wide", "s:track" });          // s:crew..: only while one goes aboard
            case "liftoff": return (new[] { "s:pad" }, new[] { "s:tower" }, new[] { "s:track" });
            case "up": return (new[] { far, "c:B:0", "c:S:0", "v:S", "c:B:1", "c:S:1" }, new[] { "c:B:0", "c:B:1", "v:S" }, new[] { "c:S:0", "c:S:1", far });
            case "apart": return (new[] { "c:S:E", "c:B:0", "v:S", "v:B", "c:S:0", "c:S:1", "c:B:1" }, new[] { "c:B:0", "c:B:1", "v:B", far }, new[] { "c:S:1", "c:S:2", "v:S", far });
            case "bay": return (new[] { "c:S:P", "v:S" }, new[] { "v:S", "c:S:0" }, new[] { "c:S:1", "c:S:2" });
            case "booster down": return (new[] { "s:track", "c:B:0", "v:B" }, new[] { "c:B:0", "c:B:1", "v:B" }, new[] { "c:S:0", "v:S", "s:tower" });
            case "ship down": return (new[] { "s:track", "c:S:0", "v:S" }, new[] { "c:S:0", "c:S:1", "v:S" }, new[] { "s:tower", "v:S" });
            case "booster catch": return (new[] { "s:tower" }, new[] { "c:B:0", "v:B" }, new[] { "s:track", "v:B" });
            default: return (new[] { "s:tower" }, new[] { "c:S:0", "v:S" }, new[] { "s:track", "v:S" });
        }
    }

    /// <summary>"c:B:1": the second kind of camera there is on the followed booster (a flap, the nose...), "c:B:E" one that sees its engines; "s:tower" the nearer pad's. What is not there is left out.</summary>
    private static string Real(string want, List<Cam> cams)
    {
        if (want.Length == 0) return "";
        if (want[0] == 's') return cams.Find(c => c.Id.StartsWith(want, StringComparison.Ordinal))?.Id ?? "";
        if (want[0] == 'v') return cams.Find(c => c.Id[0] == 'v' && c.Group == want[2])?.Id ?? "";
        var of = cams.Where(c => c.Id[0] == 'c' && c.Group == want[2]).ToList();
        if (want[4] == 'E') return of.Find(c => c.Kind == 2 && c.Name.Contains("LOW"))?.Id ?? of.Find(c => c.Kind == 2)?.Id ?? "";
        if (want[4] == 'P') return of.Find(c => c.Name.Contains("PAYLOAD"))?.Id ?? "";
        // the first of each kind, then the seconds
        var turn = of.GroupBy(c => c.Kind).SelectMany(g => g.Select((c, k) => (c, k))).OrderBy(q => q.k).ThenBy(q => q.c.Kind).Select(q => q.c.Id).ToList();
        int i = want[4] - '0';
        return i < turn.Count ? turn[i] : "";
    }

    /// <summary>Another flight is followed: with AUTO on the pictures change to it at once.</summary>
    public void Cut() { _since = double.NegativeInfinity; _phase = ""; }

    public void Step(double wall, in Scene s, List<Cam> cams)
    {
        for (int i = 0; i < 3; i++)
        {
            if (Now[i].Length == 0) continue;
            if (cams.Find(c => c.Id == Now[i]) is { } here) _seen[i] = here;
            else if (Auto) Now[i] = "";          // that camera is gone
            // off: it waits for it; the same one under another number (a craft's parts are counted anew when it parts from the other) is taken for it
            else if (_seen[i] is { } gone && cams.Find(c => c.Full == gone.Full && Array.IndexOf(Now, c.Id) < 0) is { } same) { Now[i] = same.Id; _seen[i] = same; }
        }
        if (!Auto)
        {
            for (int i = 0; i < 3; i++) if (Now[i].Length == 0 && cams.Find(c => Array.IndexOf(Now, c.Id) < 0) is { } any) { Now[i] = any.Id; _seen[i] = any; }          // one that never had any
            return;
        }
        string phase = PhaseOf(s);
        var (main, a, b) = Plan(phase, s);
        if (phase != _phase) { _phase = phase; _new = true; }
        var taken = new HashSet<string>();
        string First(IEnumerable<string> of) => of.Select(q => Real(q, cams)).FirstOrDefault(q => q.Length > 0 && !taken.Contains(q)) ?? "";
        string Any() => cams.Select(c => c.Id).FirstOrDefault(q => !taken.Contains(q)) ?? "";
        {
            var round = main.Select(q => Real(q, cams)).Where(q => q.Length > 0 && !taken.Contains(q)).Distinct().ToList();
            // the next of the round after the one on now: a camera that comes or goes meanwhile cuts nothing short
            bool cut = Now[0].Length == 0 || taken.Contains(Now[0]) || _new && (wall - _since >= Least || phase is "liftoff" || phase.EndsWith("catch", StringComparison.Ordinal)) || !_new && wall - _since >= Shot;
            if (cut)
            {
                string next = round.Count == 0 ? Any() : round[_new ? 0 : (round.IndexOf(Now[0]) + 1) % round.Count];
                if (next != Now[0]) _since = wall;
                Now[0] = next;
                _new = false;
            }
            taken.Add(Now[0]);
        }
        foreach (var (i, of) in new[] { (1, a), (2, b) })
        {
            string q = First(of);
            Now[i] = q.Length > 0 ? q : Any();
            taken.Add(Now[i]);
        }
        for (int i = 0; i < 3; i++) _seen[i] = cams.Find(c => c.Id == Now[i]);
    }

    /// <summary>The player puts a camera on a picture: AUTO goes off. If another one shows it they change places, so that no camera is drawn twice.</summary>
    public void Put(int i, string cam)
    {
        int other = Array.IndexOf(Now, cam);
        if (other >= 0 && other != i) (Now[other], _seen[other]) = (Now[i], _seen[i]);
        Now[i] = cam;
        Auto = false;
    }

    /// <summary>The AUTO button: off, everything stays as it is; on, it chooses again.</summary>
    public void Switch() { if (Auto) Auto = false; else Free(); }
    public void Free() { Auto = true; _since = double.NegativeInfinity; _phase = ""; _new = true; }

    /// <summary>The next camera of all there are, for a picture.</summary>
    public void Turn(int i, int by, List<Cam> cams)
    {
        if (cams.Count == 0) return;
        int at = cams.FindIndex(c => c.Id == Now[i]);
        for (int k = 1; k <= cams.Count; k++)
        {
            string id = cams[((at + by * k) % cams.Count + cams.Count) % cams.Count].Id;
            if (Array.IndexOf(Now, id) >= 0) continue;
            Put(i, id);
            return;
        }
    }

    /// <summary>The field of view (degrees) that shows something so long from so far, with some air round it.</summary>
    public static double Fov(double dist, double len, double least = 0.35, double most = 62) => Math.Clamp(2 * Math.Atan(0.85 * len / Math.Max(dist, 1)) * 180 / Math.PI, least, most);
}

/// <summary>What has happened in a flight, told by the crafts themselves.</summary>
internal sealed class Timeline
{
    internal readonly record struct Look(bool There, bool Ground, bool Burns, double Alt, double Vert, bool Caught, bool Against = false, bool Jam = false, bool Away = false);
    public readonly List<(double t, string what, int level)> Events = new();
    private Look _s, _b;
    private bool _apart, _first = true, _top;

    public void Clear() { Events.Clear(); _first = true; _top = false; }
    /// <summary>Looked at again after a while: what changed meanwhile has no time of its own, so it is not told.</summary>
    public void Resume() => _first = true;
    /// <summary>It flies again: what is told of the flight before goes, this one's ignition stays.</summary>
    public void Again() { int i = Events.FindLastIndex(e => e.what == "Ignition"); if (i < 0) Events.Clear(); else Events.RemoveRange(0, i); _top = false; }

    /// <summary>t: from the lift-off. A look at both, one or more times a second.</summary>
    public void Step(double t, bool apart, Look ship, Look boost)
    {
        void Say(string what, int level = 0) { if (Events.Count == 0 || Events[^1].what != what) Events.Add((t, what, level)); if (Events.Count > 40) Events.RemoveAt(0); }
        if (!_first)
        {
            Look now = ship.There ? ship : boost, was = ship.There ? _s : _b;
            if (!_apart && !apart)
            {
                if ((ship.Burns || boost.Burns) && !_s.Burns && !_b.Burns && now.Ground) Say("Ignition");
                if (!now.Ground && was.Ground) Say("Lift-off", 1);
            }
            if (apart && !_apart) Say("Hot staging", 1);
            if (apart && _apart)
            {
                foreach (var (n, w, who) in new[] { (boost, _b, "Booster"), (ship, _s, "Ship") })
                {
                    if (!n.There) { if (w.There) Say(who + " lost from sight", 3); continue; }
                    if (!w.There) continue;
                    // (user 12-29: "por algun motivo no se han cerrado los chopsticks": nothing in the room said it)
                    if (n.Against && !w.Against) Say(who + " sent on against a NO GO", 2);
                    if (n.Jam && !w.Jam) Say("One of the tower's arms is stuck", 3);
                    if (n.Away && !w.Away) Say(who + " flies away from the tower", 3);
                    if (n.Burns && !w.Burns && !n.Ground) Say(who + (n.Vert < -60 && n.Alt < 6000 ? " landing burn" : who == "Booster" && n.Vert > -300 && n.Alt > 30000 ? " boostback burn" : " engines on"));
                    if (!n.Burns && w.Burns && !n.Ground && !n.Caught) Say(who + " engines off");
                    if (n.Caught && !w.Caught) Say(who + " caught", 1);
                    else if (n.Ground && !w.Ground && !n.Caught) Say(who + " is down", 2);
                }
                if (!_top && ship.There && boost.There && _b.Vert > 0 && boost.Vert <= 0) { _top = true; Say("Booster at its highest"); }
            }
        }
        (_s, _b, _apart, _first) = (ship, boost, apart, false);
    }
}
