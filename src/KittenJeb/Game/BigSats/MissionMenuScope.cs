using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.BigSats;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Read = KittenJeb.Game.BigSats.Scope.Read;

namespace KittenJeb.Game;

/// <summary>The Telescopes page: which one, what it looks at, its picture, what it reads and what is known of that world.</summary>
internal static partial class MissionMenu
{
    internal const int ScopeTab = 6;
    /// <summary>What is known of a world, for the page: apart from the game so that a bench can draw it.</summary>
    internal sealed class Sheet
    {
        public string Id = "", Name = "", Sub = "";
        public int[] Known = new int[4];
        public List<(string k, string v)> Facts = new();
        public bool HasAir;
        public List<(string gas, double share)> Gases = new();
        public (double km, double k)[] Profile = Array.Empty<(double, double)>();
    }
    internal sealed class ScopeView
    {
        public List<(string name, string at, bool on)> Glasses = new();
        public List<(string id, string name, string sub, int known, bool on)> Worlds = new();
        public string Name = "", Target = "", Why = "", Line = "", Status = "", Skip = "";
        public bool Down, Flying, Runs;
        public double Tall, Least, Most, Done = -1;
        public int Job = -1;
        public (Read what, int grade, double hours)[] Tools = Array.Empty<(Read, int, double)>();
        public Sheet? Sheet;
        public List<(string name, string sub, bool on)> Places = new();
        public ImTextureRef? Picture;
    }

    private static string _scope = "";
    private static float _scopeScroll;
    private static bool _scopeDrag;
    private static string _scopeSaid = ""; private static double _scopeSaidAt;
    private static BigBook.Flown? ScopeOf() { var l = ScopeOps.All(); return l.FirstOrDefault(f => f.Name == _scope) ?? l.FirstOrDefault(f => ReferenceEquals(ScopeOps.Craft(f), Program.ControlledVehicle)) ?? l.FirstOrDefault(); }

    private static void ScopePage(ImDrawListPtr dl, float2 a, float2 b)
    {
        Txt(dl, V(a.X + 230, b.Y - 38), new Col(255, 190, 90, 255), "EXPERIMENTAL, still in development", 12);
        var l = ScopeOps.All();
        if (ScopeOf() is not { } f)
        {
            Txt(dl, V(a.X, a.Y + 28), White, "No telescope is out yet", 20);
            Lines(dl, V(a.X, a.Y + 60), Grey, "Take the mission of a big satellite (Horizon is the first telescope), carry it up in a ship V3 Cargo and let it go. Once it is open you point it from here: other worlds, their maps and their air.", 720, 4, 14);
            BigButton(dl, V(a.X, a.Y + 132), V(a.X + 200, a.Y + 166), "See the contracts", true, true, () => _tab = 2);
            return;
        }
        _scope = f.Name;
        var g = ScopeOps.Glass(f)!; var st = ScopeOps.Of(f); var s = f.Look; Celestial? c = s != null ? ScopeOps.World(s.At) : null;
        if (c == null && g.Down && ScopeOps.Targets(f).FirstOrDefault() is { } home) { ScopeOps.Point(f, home); s = f.Look; c = home; }
        var w = new ScopeView { Name = f.Name, Down = g.Down, Flying = ReferenceEquals(ScopeOps.Craft(f), Program.ControlledVehicle), Tools = g.Tools.Select(t => (t.What, t.Grade, t.Hours)).ToArray() };
        foreach (var q in l) w.Glasses.Add((q.Name, q.Look is { At.Length: > 0 } k ? "looks at " + ScopeOps.NameOf(k.At) : "at rest", q == f));
        foreach (Celestial t in ScopeOps.Targets(f)) w.Worlds.Add((t.Id, Cap(ScopeOps.NameOf(t.Id)), SunSays(f, t), Enumerable.Range(0, 3).Sum(i => ScopeOps.Known(t.Id, (Read)i)), t == c));
        if (c != null && s != null)
        {
            (w.Least, w.Most) = ScopeOps.Zoom(f, c); w.Tall = s.Tall; w.Target = Cap(ScopeOps.NameOf(c.Id)); w.Job = s.Job; w.Sheet = SheetOf(c);
            foreach (var p in ScopeOps.Places(c)) w.Places.Add((p.Name, p.Sub, s.Held && s.Place == p.Name));
            w.Picture = ScopeOps.Picture(f, out w.Why);
            w.Line = g.Down ? FormattableString.Invariant($"{Math.Abs(s.Lat):0.00} {(s.Lat < 0 ? "S" : "N")}, {Math.Abs(s.Lon):0.00} {(s.Lon < 0 ? "W" : "E")}, {st.High:0} deg over its horizon{(st.Lit < .5 ? ", night there" : "")}") : $"{Far(st.Far)} away, {st.Lit * 100:0} % of its face lit, {st.Sun:0} deg from the Sun{(st.Dark ? ", night there" : "")}{(st.Clear && st.Change < 1e6 ? ", in sight for " + Dur.Of(st.Change) : "")}";
            w.Skip = ScopeOps.Skipping(f, false) ? "Stop here" : st.Hidden && st.Change < 1e6 ? "Skip the wait" : "";
            w.Status = st.Clear && st.Why.Length > 0 ? st.Why : "";
            w.Runs = ScopeOps.Skipping(f, true);
            if (s.Job >= 0 && g.Tools.FirstOrDefault(t => (int)t.What == s.Job) is { } tool) w.Done = Math.Clamp(s.Got / (tool.Hours * 3600), 0, 1);
        }
        ScopeDraw(dl, a, b, w, what => ScopeAct(f, c, what));
    }

    private static void ScopeAct(BigBook.Flown f, Celestial? c, string what)
    {
        string[] q = what.Split(' ', 2);
        double N(int i) => double.Parse(q[1].Split(' ')[i], System.Globalization.CultureInfo.InvariantCulture);
        switch (q[0])
        {
            case "glass": _scope = q[1]; break;
            case "world": if (ScopeOps.World(q[1]) is { } t) ScopeOps.Point(f, t); break;
            case "zoom": if (c != null) ScopeOps.ZoomBy(f, c, N(0)); break;
            case "pan": if (c != null) ScopeOps.Pan(f, c, N(0), N(1)); break;
            case "read": ScopeOps.Start(f, (Read)int.Parse(q[1])); break;
            case "next": if (c != null && f.Look is { } d && ScopeOps.Craft(f) is { } v) ScopeOps.Below(f, d, v, c, 60); break;
            case "place": if (c != null && ScopeOps.Places(c).FirstOrDefault(p => p.Name == q[1]) is { } place) { _scopeSaid = ScopeOps.Hold(f, c, place) is { Length: > 0 } no ? Cap(no) + "." : ""; _scopeSaidAt = Environment.TickCount64 / 1000.0; } break;
            case "run": case "skip": _scopeSaid = (q[0] == "run" ? ScopeOps.Run(f) : ScopeOps.Skip(f)) is { Length: > 0 } wait ? Cap(wait) + "." : ""; _scopeSaidAt = Environment.TickCount64 / 1000.0; break;
            case "rest": ScopeOps.Rest(f); break;
            case "fly": if (ScopeOps.Craft(f) is { } fly) { Program.ControlledVehicle = fly; try { Program.MainViewport.GetCamera().SetFollow(fly, false, true, false); } catch (Exception ex) { Log.Debug($"scope camera: {ex.Message}"); } } break;
        }
    }

    private static string SunSays(BigBook.Flown f, Celestial t)
    {
        if (ScopeOps.Craft(f) is not { } v || Universe.WorldSun is not { } sun) return "";
        double3 eye = v.GetPositionEcl(), at = t.GetPositionEcl();
        double off = Scope.SunOff(eye, at, sun.GetPositionEcl());
        return ScopeOps.Glass(f)!.Down ? "the ground below it" : off < Scope.SunGuard ? "too near the Sun" + (v.Orbit?.Parent is Celestial e && ScopeOps.SunFree(e, t, KsaBridge.Now) is var free && free < 8.9e7 ? $", {Math.Ceiling(free / 86400):0} days" : "") : v.Orbit?.Parent is Celestial h && Scope.Behind(eye, at, h.GetPositionEcl(), h.MeanRadius + 60e3) ? $"behind {ScopeOps.NameOf(h.Id)} now" : Far((at - eye).Length());
    }
    internal static string Far(double m) => m > 1.495978707e11 * .1 ? FormattableString.Invariant($"{m / 1.495978707e11:0.00} AU") : m > 1e9 ? FormattableString.Invariant($"{m / 1e9:0.0} million km") : m > 1e4 ? $"{m / 1000:#,0} km" : $"{m:0} m";

    /// <summary>What the player may read of a world: what any book says, and what the telescopes have found, KSA's own numbers.</summary>
    private static Sheet SheetOf(Celestial c)
    {
        var s = new Sheet { Id = c.Id, Name = Cap(ScopeOps.NameOf(c.Id)) };
        for (int i = 0; i < 4; i++) s.Known[i] = ScopeOps.Known(c.Id, (Read)i);
        double r = c.MeanRadius, mu = ((IParentBody)c).Mu, w = Math.Abs(c.GetAngularVelocity()), au = Universe.WorldSun is { } sun ? (c.GetPositionEcl() - sun.GetPositionEcl()).Length() / 1.495978707e11 : 1;
        s.Sub = $"{2 * r / 1000:#,0} km across";
        s.Facts.Add(("Gravity", FormattableString.Invariant($"{mu / (r * r):0.00} m/s2")));
        if (w > 1e-9) s.Facts.Add(("One turn", Dur.Of(2 * Math.PI / w)));
        var air = c.GetPhysicalAtmosphere(); s.HasAir = air != null;
        int ga = s.Known[(int)Read.Air], gh = s.Known[(int)Read.Heat];
        if (ga > 0 && air != null)
        {
            double p = air.SeaLevelPressure;
            s.Facts.Add(("Pressure", Scope.Pressure(ga >= 2 ? p : Scope.Rough(p, 1)) + (ga >= 2 ? "" : ", about")));
            s.Facts.Add(("Top of the air", $"{(ga >= 2 ? air.Height / 1000 : Scope.Rough(air.Height / 1000, 1)):0} km"));
            s.Gases = Scope.Gases(air.Mixture.Components.Select(q => (q.Gas.Substance.Id, q.MoleFraction)), ga);
        }
        else if (ga > 0) s.Facts.Add(("Air", "none"));
        if (gh > 0)
        {
            var (noon, mean) = Scope.Bare(au);
            if (air != null) s.Facts.Add(("At the ground", Temp(air.ComputeTemperatureAtAltitude(0)))); else { s.Facts.Add(("At noon", Temp(noon))); s.Facts.Add(("Day and night", Temp(mean))); }
        }
        if (air != null && (ga >= 2 || gh >= 2)) { double top = Math.Min(air.Height, Math.Max(6e4, air.Height * .6)); s.Profile = Enumerable.Range(0, 41).Select(i => (top * i / 40 / 1000, air.ComputeTemperatureAtAltitude(top * i / 40))).ToArray(); }
        return s;
    }
    private static string Temp(double k) => $"{k:0} K, {k - 273.15:0} C";

    // ------------------------------------------------------------------ as it is drawn
    internal static void ScopeDraw(ImDrawListPtr dl, float2 a, float2 b, ScopeView w, Action<string> act)
    {
        const float LW = 212, RW = 250;
        // the telescopes and the worlds
        float y = a.Y + 14;
        Txt(dl, V(a.X, y), Dim, "TELESCOPES", 12); y += 20;
        bool many = w.Glasses.Count > 4;          // in one line each, or the worlds have no room left
        foreach (var (name, at, on) in w.Glasses.Take(9))
        {
            if (many)
            {
                float2 mp = V(a.X, y), mq = V(a.X + LW, y + 25); string mn = name; float nw = W(name, 13);
                Rect(dl, mp, mq, on ? new Col(78, 160, 255, 30) : In(mp, mq) ? CardHi : Card); Hair(dl, mp, mq, on ? Blue : Line);
                Txt(dl, mp + V(10, 5), White, name, 13); string look = Fit(at.Replace("looks at ", ""), LW - nw - 32, 12); Txt(dl, V(mq.X - 10 - W(look, 12), mp.Y + 6), Grey, look, 12);
                if (Hit(mp, mq)) act("glass " + mn);
                y += 29; continue;
            }
            float2 p = V(a.X, y), q = V(a.X + LW, y + 40); string n = name;
            Rect(dl, p, q, on ? new Col(78, 160, 255, 30) : In(p, q) ? CardHi : Card); Hair(dl, p, q, on ? Blue : Line);
            Txt(dl, p + V(10, 5), White, Fit(name, LW - 20, 14), 14); Txt(dl, p + V(10, 22), Grey, Fit(at, LW - 20, 12), 12);
            if (Hit(p, q)) act("glass " + n);
            y += 46;
        }
        y += 6; Txt(dl, V(a.X, y), Dim, w.Down ? "IT LOOKS DOWN AT" : "POINT IT AT", 12); y += 20;
        float2 la = V(a.X, y), lb = V(a.X + LW, b.Y - 58);
        float all = w.Worlds.Count * 42 + w.Places.Count * 36;
        Wheel(ref _scopeScroll, la, lb, all);
        dl.PushClipRect(la, lb, true);
        float wy = y - _scopeScroll;
        foreach (var (id, name, sub, known, on) in w.Worlds)
        {
            float2 p = V(a.X, wy), q = V(a.X + LW - 6, wy + 38); wy += 42; string n = id;
            // what is ours on it
            if (on) foreach (var (place, what, held) in w.Places)
            {
                float2 pp = V(a.X + 14, wy), pq = V(a.X + LW - 6, wy + 32); wy += 36; string k = place;
                if (pq.Y < la.Y || pp.Y > lb.Y) continue;
                bool there = In(la, lb) && In(pp, pq);
                Rect(dl, pp, pq, held ? new Col(78, 160, 255, 30) : there ? CardHi : Card); Hair(dl, pp, pq, held ? Blue : Line);
                Txt(dl, pp + V(10, 2), White, Fit(place, LW - 40, 13), 13); Txt(dl, pp + V(10, 17), Grey, Fit(what, LW - 40, 12), 12);
                if (there && _clicked) act("place " + k);
            }
            if (q.Y < la.Y || p.Y > lb.Y) continue;
            bool over = In(la, lb) && In(p, q);
            Rect(dl, p, q, on ? new Col(78, 160, 255, 30) : over ? CardHi : Card); Hair(dl, p, q, on ? Blue : Line);
            Txt(dl, p + V(10, 4), White, Fit(name, LW - 70, 14), 14); Txt(dl, p + V(10, 21), Grey, Fit(sub, LW - 26, 12), 12);
            for (int i = 0; i < Math.Min(known, 6); i++) Rect(dl, V(q.X - 14 - i * 8, p.Y + 9), V(q.X - 9 - i * 8, p.Y + 14), Good);
            if (over && _clicked) act("world " + n);
        }
        dl.PopClipRect();
        Bar(dl, la, lb, all, _scopeScroll);
        SmallButton(dl, V(a.X, b.Y - 44), V(a.X + LW / 2 - 3, b.Y - 16), w.Flying ? "Flying it" : "Fly it", !w.Flying, () => act("fly"));
        SmallButton(dl, V(a.X + LW / 2 + 3, b.Y - 44), V(a.X + LW, b.Y - 16), "Let it rest", w.Target.Length > 0 && !w.Down, () => act("rest"));

        // the picture
        float2 pa = V(a.X + LW + 18, a.Y + 34), pb = V(b.X - RW - 18, 0);
        pb.Y = pa.Y + (pb.X - pa.X) * ScopeOps.PicH / ScopeOps.PicW;
        Txt(dl, V(pa.X, a.Y + 11), White, w.Target.Length == 0 ? w.Name : $"{w.Name}: {w.Target}", 16);
        string span = w.Target.Length == 0 ? "" : "picture " + Far(w.Tall) + " tall"; Txt(dl, V(pb.X - W(span, 12), a.Y + 15), Grey, span, 12);
        Rect(dl, pa, pb, new Col(4, 6, 9, 255));
        if (w.Picture is { } tex) dl.AddImage(tex, pa, pb);
        else { string why = w.Why.Length > 0 ? Cap(w.Why) : w.Target.Length == 0 ? "Choose a world to point it at" : "The picture is coming"; Txt(dl, V((pa.X + pb.X - W(why, 15)) / 2, (pa.Y + pb.Y) / 2 - 8), Grey, why, 15); }
        float2 ka = V((pa.X + pb.X) / 2 - 75, (pa.Y + pb.Y) / 2 + 22), kb = ka + V(150, 32); bool skip = w.Skip.Length > 0 && w.Picture == null;
        if (skip) BigButton(dl, ka, kb, w.Skip, true, w.Skip[1] == 'k', () => act("skip"));
        ScopeMarks(dl, pa, pb, w);
        Hair(dl, pa, pb, Line);
        bool inside = In(pa, pb) && w.Target.Length > 0 && !(skip && In(ka, kb));
        var io = ImGui.GetIO();
        if (inside && io.MouseWheel != 0) act("zoom " + Inv(Math.Pow(.7, io.MouseWheel)));
        if (inside && _clicked) _scopeDrag = true;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _scopeDrag = false;
        if (_scopeDrag && w.Target.Length > 0 && (io.MouseDelta.X != 0 || io.MouseDelta.Y != 0)) act($"pan {Inv(-io.MouseDelta.X / (pb.Y - pa.Y))} {Inv(io.MouseDelta.Y / (pb.Y - pa.Y))}");
        y = pb.Y + 8;
        if (w.Target.Length > 0)
        {
            string line = Environment.TickCount64 / 1000.0 - _scopeSaidAt < 5 && _scopeSaid.Length > 0 ? _scopeSaid : w.Status.Length > 0 ? Cap(w.Status) + "." : w.Line;
            Txt(dl, V(pa.X, y), w.Status.Length > 0 ? Warn : Pale2, Fit(line, pb.X - pa.X - 8, 13), 13); y += 24;
            float x = pa.X;
            void B(string t, bool on, string q) { float k = W(t, 12) + 22; SmallButton(dl, V(x, y), V(x + k, y + 26), t, on, () => act(q)); x += k + 6; }
            B("-", w.Tall < w.Most * .99, "zoom 2"); B("+", w.Tall > w.Least * 1.01, "zoom .5"); B(w.Down ? "Wide" : "Whole", w.Tall < w.Most * .97, "zoom 1e9"); B("Closest", w.Tall > w.Least * 1.01, "zoom 1e-9");
            if (w.Down) { B("Next place", true, "next"); }
            Txt(dl, V(x + 8, y + 6), Dim, Fit("wheel: zoom, drag: move", pb.X - x - 10, 12), 12);
            y += 38;
            // what it can read
            if (w.Tools.Length == 0) Lines(dl, V(pa.X, y + 4), Grey, "It only takes pictures, and those are theirs. You may look.", pb.X - pa.X, 2, 13);
            float tw = (pb.X - pa.X - 10) / 2;
            for (int i = 0; i < w.Tools.Length; i++)
            {
                var (what, grade, hours) = w.Tools[i]; int k = (int)what, had = w.Sheet?.Known[k] ?? 0; bool on = w.Job == k;
                float2 p = V(pa.X + i * (tw + 10), y), q = p + V(tw, 58);
                Rect(dl, p, q, on ? new Col(78, 160, 255, 30) : Card); Hair(dl, p, q, on ? Blue : Line);
                Txt(dl, p + V(12, 9), White, what switch { Read.Map => "Map its face", Read.Air => "Read its air", Read.Heat => "Read its heat", _ => "Radar map" }, 14);
                string sub = on ? $"{w.Done * 100:0} %, {Dur.Of((1 - w.Done) * hours * 3600)} left" : had >= grade ? "read already" : $"{Dur.Of(hours * 3600)} of clear sight, {Scope.Worth(w.Sheet?.Id ?? "", what, grade) - (had > 0 ? Scope.Worth(w.Sheet?.Id ?? "", what, had) : 0):#,0} points";
                Txt(dl, p + V(12, 31), had >= grade && !on ? Good : Grey, Fit(sub, tw - (on ? 184 : 100), 12), 12);
                if (on) SmallButton(dl, V(q.X - 160, p.Y + 14), V(q.X - 84, p.Y + 40), w.Runs ? "Hold" : "Run time", true, () => act("run"));
                if (on) Rect(dl, V(p.X, q.Y - 3), V(p.X + tw * (float)Math.Max(0, w.Done), q.Y), Blue);
                if (on || had < grade) SmallButton(dl, V(q.X - 78, p.Y + 14), V(q.X - 10, p.Y + 40), on ? "Stop" : "Start", true, () => act("read " + k));
            }
        }
        // what is known
        if (w.Sheet is { } sh) SheetDraw(dl, V(b.X - RW, a.Y + 11), V(b.X, b.Y - 16), sh, w.Down);
    }
    private static string Inv(double x) => x.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The cross, the corners and the scale.</summary>
    private static void ScopeMarks(ImDrawListPtr dl, float2 pa, float2 pb, ScopeView w)
    {
        var c = new Col(200, 220, 240, 110); float2 m = (pa + pb) / 2;
        if (w.Picture != null) for (int i = 0; i < 4; i++) { float2 d = i switch { 0 => V(1, 0), 1 => V(-1, 0), 2 => V(0, 1), _ => V(0, -1) }; dl.AddLine(m + d * 8, m + d * 22, c, 1); }
        foreach (var (o, sx, sy) in new[] { (pa, 1f, 1f), (V(pb.X, pa.Y), -1f, 1f), (V(pa.X, pb.Y), 1f, -1f), (pb, -1f, -1f) }) { float2 k = o + V(10 * sx, 10 * sy); dl.AddLine(k, k + V(18 * sx, 0), c, 1); dl.AddLine(k, k + V(0, 18 * sy), c, 1); }
        if (w.Tall <= 0 || w.Target.Length == 0) return;
        double k0 = w.Tall * .3, p10 = Math.Pow(10, Math.Floor(Math.Log10(k0))), len = k0 / p10 >= 5 ? 5 * p10 : k0 / p10 >= 2 ? 2 * p10 : p10;
        float px = (float)(len / w.Tall * (pb.Y - pa.Y)); float2 s = V(pa.X + 38, pb.Y - 26);
        dl.AddLine(s, s + V(px, 0), White, 1.5f); dl.AddLine(s + V(0, -4), s + V(0, 4), White, 1.5f); dl.AddLine(s + V(px, -4), s + V(px, 4), White, 1.5f);
        Txt(dl, s + V(px + 10, -8), White, len >= 1000 ? $"{len / 1000:#,0} km" : $"{len:0} m", 12);
    }

    private static void SheetDraw(ImDrawListPtr dl, float2 a, float2 b, Sheet s, bool down)
    {
        float w = b.X - a.X, y = a.Y;
        Txt(dl, V(a.X, y), White, s.Name, 16); Txt(dl, V(a.X, y + 22), Grey, s.Sub, 13); y += 48;
        foreach (var (k, v) in s.Facts) { Txt(dl, V(a.X, y), Dim, k, 13); string t = Fit(v, w - W(k, 13) - 14, 13); Txt(dl, V(b.X - W(t, 13), y), White, t, 13); y += 20; }
        y += 6;
        foreach (var (what, name) in down ? new[] { (Read.Radar, "Radar map") } : new[] { (Read.Map, "Map"), (Read.Air, "Air"), (Read.Heat, "Heat") })
        {
            int g = s.Known[(int)what]; string t = g == 0 ? "not read" : g == 1 ? "roughly" : "in full";
            Txt(dl, V(a.X, y), Dim, name, 13); Txt(dl, V(b.X - W(t, 13), y), g == 0 ? Grey : g == 1 ? Warn : Good, t, 13); y += 20;
        }
        if (s.Gases.Count > 0)
        {
            y += 12; Txt(dl, V(a.X, y), Dim, "ITS AIR", 12); y += 20;
            foreach (var (gas, share) in s.Gases.Take(7))
            {
                Txt(dl, V(a.X, y), White, gas, 13);
                float x0 = a.X + 46, x1 = b.X - 66; Rect(dl, V(x0, y + 5), V(x1, y + 11), new Col(40, 48, 58, 255)); Rect(dl, V(x0, y + 5), V(x0 + (x1 - x0) * (float)Math.Clamp(Math.Max(share, .004), 0, 1), y + 11), Blue);
                string t = share >= .001 ? FormattableString.Invariant($"{share * 100:0.0#} %") : FormattableString.Invariant($"{share * 1e6:0} ppm"); Txt(dl, V(b.X - W(t, 12), y), Grey, t, 12); y += 20;
            }
        }
        if (s.Profile.Length > 2 && b.Y - y > 150)
        {
            y += 12; Txt(dl, V(a.X, y), Dim, "TEMPERATURE BY HEIGHT", 12); y += 20;
            float x0 = a.X + 44, x1 = b.X - 4, y0 = y, y1 = Math.Min(b.Y - 22, y + 170); double lo = s.Profile.Min(q => q.k), hi = Math.Max(lo + 10, s.Profile.Max(q => q.k)), top = s.Profile[^1].km;
            float X(double k) => x0 + (x1 - x0) * (float)((k - lo) / (hi - lo)); float Y(double km) => y1 - (y1 - y0) * (float)(km / top);
            dl.AddLine(V(x0, y0), V(x0, y1), LineHi, 1); dl.AddLine(V(x0, y1), V(x1, y1), LineHi, 1);
            for (int i = 1; i < s.Profile.Length; i++) dl.AddLine(V(X(s.Profile[i - 1].k), Y(s.Profile[i - 1].km)), V(X(s.Profile[i].k), Y(s.Profile[i].km)), Blue, 2);
            Txt(dl, V(a.X, y0 - 2), Grey, $"{top:0}", 12); Txt(dl, V(a.X, y1 - 12), Grey, "0 km", 12); Txt(dl, V(x0, y1 + 5), Grey, $"{lo:0} K", 12); string h = $"{hi:0} K"; Txt(dl, V(x1 - W(h, 12), y1 + 5), Grey, h, 12);
        }
        else if (s.Known[(int)Read.Air] == 0 && !down) { y += 10; Lines(dl, V(a.X, y), Grey, "Nobody has read its air yet.", w, 2, 13); }
    }
}
