using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Crew;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game;

/// <summary>Who flies in an HLS (user 12-28): chosen with the ship on the LAUNCH page, or on the GROUND page for one that already stands on its pad.</summary>
internal static partial class MissionMenu
{
    private static readonly List<string>?[] Crewed = new List<string>?[2];        // null: nobody touched the list, the first free ones
    private static readonly float[] CrewScroll = { 0, 0 };
    private static int _skipPad = -1;                                              // "Skip the walk" pressed once here, and when
    private static double _skipAt;
    private static int _crewPick = -1;                                             // the pad whose crew is being chosen on the GROUND page

    /// <summary>This pad's mission takes a crew that is chosen here.</summary>
    private static bool TakesCrew(int pad) => Chosen(pad) is { Upper: Fleet.Upper.Hls } && BoardOps.On;

    private static List<string> CrewOf(int pad)
    {
        var free = BoardOps.Free().Select(k => k.Name).ToList();
        if (Crewed[pad] is { } l) { l.RemoveAll(n => !free.Contains(n)); return l; }
        List<string>? other = TakesCrew(1 - pad) ? Crewed[1 - pad] ?? (pad == 1 ? free.Take(BoardOps.Most).ToList() : null) : null;
        return free.Where(n => other == null || !other.Contains(n)).Take(BoardOps.Most).ToList();
    }

    private static string CrewSays(int pad) => CrewOf(pad) is { Count: > 0 } l ? string.Join(", ", l) : "Nobody";

    /// <summary>All of the roster, the free ones to be ticked.</summary>
    private static void CrewList(ImDrawListPtr dl, int pad, float2 a, float2 b, int most, bool both)
    {
        var chosen = CrewOf(pad);
        var free = BoardOps.Free().Select(k => k.Name).ToHashSet();
        var all = Universe.KittenRoster.Kittens.Where(k => !k.Kia && !k.Retired).OrderBy(k => free.Contains(k.Name) ? 0 : 1).ToList();
        const float rh = 38;
        float total = all.Count * rh;
        Wheel(ref CrewScroll[pad], a, b, total);
        if (all.Count == 0) Txt(dl, V(a.X + 14, a.Y + 10), Grey, "There are no kittens in the roster.", 13);
        dl.PushClipRect(a, b, true);
        for (int i = 0; i < all.Count; i++)
        {
            KittenRosterEntryData k = all[i];
            float2 ra = V(a.X, a.Y + i * rh - CrewScroll[pad]), rb = V(b.X, ra.Y + rh);
            if (rb.Y < a.Y || ra.Y > b.Y) continue;
            bool on = chosen.Contains(k.Name), other = both && !on && TakesCrew(1 - pad) && CrewOf(1 - pad).Contains(k.Name), live = free.Contains(k.Name) && !other && (on || chosen.Count < most);
            bool over = live && In(ra, rb) && In(a, b);
            if (on) Rect(dl, ra, rb, new Col(78, 160, 255, 22)); else if (over) Rect(dl, ra, rb, Card);
            if (i > 0) dl.AddLine(V(ra.X + 14, ra.Y), V(rb.X - 14, ra.Y), new Col(255, 255, 255, 16), 1);
            Txt(dl, V(ra.X + 14, ra.Y + 11), on ? White : live ? new Col(214, 218, 223, 255) : Dim, k.Name, 15);
            string sub = other ? $"goes from {(pad == 0 ? "Pad B" : "Pad A")}" : !free.Contains(k.Name) ? (string.IsNullOrEmpty(k.AssignedVehicleId) ? "on the way" : "in " + k.AssignedVehicleId) : on ? "" : live ? "free" : "no seat left";
            sub = Fit(sub, rb.X - ra.X - W(k.Name, 15) - 70, 12);
            if (!on) Txt(dl, V(rb.X - 34 - W(sub, 12), ra.Y + 13), Dim, sub, 12);
            else Tick(dl, V(rb.X - 18, ra.Y + rh / 2));
            if (!over || !_clicked || Busy) continue;
            var l = Crewed[pad] = chosen.ToList();
            if (on) l.Remove(k.Name); else l.Add(k.Name);
        }
        dl.PopClipRect();
        Bar(dl, a, b, total, CrewScroll[pad]);
    }

    /// <summary>A stack was set on its pad. An HLS's crew comes by road, and its propellant after them; any other build has all the free kittens aboard, as ever.</summary>
    private static bool CrewByRoad(int pad, Vehicle v, bool made)
    {
        if (!BoardOps.On || !BoardOps.Fits(v)) return false;
        if (!made) return true;                                                     // put together by the ground crew: its crew is sent from the GROUND page
        List<string> go = CrewOf(pad).ToList();
        if (go.Count > 0 && !BoardOps.Send(pad, v, go, true)) return false;
        Crewed[pad] = null;
        return true;
    }

    // ------------------------------------------------------------------ the GROUND page
    /// <summary>The foot of a pad's box while a crew boards, or when one can be sent. True: it has taken the place.</summary>
    private static bool CrewFoot(ImDrawListPtr dl, int pad, float2 a, float2 b)
    {
        float x0 = a.X + 14, x1 = b.X - 14;
        if (BoardOps.Job(pad) is { } j && BoardOps.Holds(pad).Length > 0)
        {
            string say = j.Say(BoardOps.Arm(pad)!);
            Txt(dl, V(x0, b.Y - 78), White, Fit("Crew: " + string.Join(", ", j.Riders.Select(r => r.Name)), x1 - x0, 13), 13);
            Txt(dl, V(x0, b.Y - 60), new Col(170, 196, 228, 255), Fit(Cap(say) + ".", x1 - x0, 12), 12);
            // pressed 25 s after they set out, their whole walk was gone (user 12-29): it says so, and wants a second press
            double now = Environment.TickCount64 / 1000.0;
            bool sure = _skipPad == pad && now - _skipAt < 5;
            BigButton(dl, V(x0, b.Y - 44), V(x1, b.Y - 12), sure ? j.Leaving ? "Press again: nobody walks, all of them home" : "Press again: nobody walks, all in their seats" : "Skip the walk", !j.Skip && !j.Done, false,
                () => { if (sure) { _skipPad = -1; BoardOps.Skip(pad); } else { _skipPad = pad; _skipAt = now; } });
            return true;
        }
        if (GroundOps.Look(pad) is not { Stack: true, Tower: { } v } || !BoardOps.On || !BoardOps.Fits(v)) return false;
        string nof = GroundOps.WhyNoFuel(pad), noc = BoardOps.WhyNot(pad);
        int n = BoardOps.Aboard(v);
        string noo = n > 0 ? BoardOps.WhyNotOff(pad) : "";
        // one that sits in it can get off again (user 12-29); three buttons only while there are seats left too
        var row = new List<(string label, bool live, bool strong, Action go)>();
        if (n == 0 || noc.Length == 0) row.Add((n > 0 ? "Send more" : "Send the crew", noc.Length == 0, noc.Length == 0 && n == 0, () => _crewPick = pad));
        if (n > 0) row.Add((row.Count > 0 ? "Crew off" : "Get the crew off", noo.Length == 0, false, () => BoardOps.GetOff(pad)));
        row.Add(("Refuel", nof.Length == 0, noc.Length > 0 || n > 0, () => GroundOps.Refuel(pad)));
        float bw = (x1 - x0 - 8 * (row.Count - 1)) / row.Count;
        for (int i = 0; i < row.Count; i++) { float bx = x0 + i * (bw + 8); BigButton(dl, V(bx, b.Y - 76), V(bx + bw, b.Y - 42), row[i].label, row[i].live, row[i].strong, row[i].go); }
        string t = PadFueling.IsOn(v) ? "Time acceleration works while it fills." : n > 0 ? $"{n} aboard. {(nof.Length > 0 ? Cap(nof) : "Propellant " + Money.Str(Fleet.Propellant))}."
            : noc.Length > 0 ? Cap(noc) + "." : GroundOps.IsDry(v) ? "The crew first, then the propellant." : "Its tanks are full, the crew can still go aboard.";
        Txt(dl, V(x0, b.Y - 30), Grey, Fit(t, x1 - x0, 12), 12);
        return true;
    }

    /// <summary>In place of a pad's box: who goes to the ship that stands there. False: nothing is being chosen.</summary>
    private static bool CrewBox(ImDrawListPtr dl, int pad, float2 a, float2 b)
    {
        if (_crewPick != pad) return false;
        if (BoardOps.WhyNot(pad).Length > 0 || GroundOps.Look(pad).Tower is not { } v) { _crewPick = -1; return false; }
        int most = Math.Min(BoardOps.Most, BoardOps.Seats(v));
        var chosen = CrewOf(pad);
        while (chosen.Count > most) chosen.RemoveAt(chosen.Count - 1);
        Txt(dl, a + V(16, 12), White, "Crew for " + GroundOps.OneName(v.Id, false), 19);
        Lines(dl, a + V(16, 40), Grey, $"{chosen.Count} of {most} seats. They come in Cybertrucks, two Roadsters ahead.", b.X - a.X - 32, 2);
        dl.AddLine(V(a.X, a.Y + 80), V(b.X, a.Y + 80), Line, 1);
        CrewList(dl, pad, V(a.X + 2, a.Y + 82), V(b.X - 2, b.Y - 92), most, false);
        dl.AddLine(V(a.X, b.Y - 88), V(b.X, b.Y - 88), Line, 1);
        BigButton(dl, V(a.X + 14, b.Y - 76), V(b.X - 14, b.Y - 42), "Send them", chosen.Count > 0, true, () => { if (BoardOps.Send(pad, v, chosen, false)) { Crewed[pad] = null; _crewPick = -1; } });
        SmallButton(dl, V(a.X + 14, b.Y - 34), V(b.X - 14, b.Y - 10), "Back", true, () => _crewPick = -1);
        return true;
    }
}
