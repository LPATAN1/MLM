using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.Econ;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Cargo = KittenJeb.Game.Econ.Cargo;
using Craft = KittenJeb.Game.Econ.Craft;

namespace KittenJeb.Game;

/// <summary>The missions menu's money (user 12-25): the bill of a setup, and its three other pages - CARGO (what the next cargo ship carries), CONTRACTS (steps
/// and hints) and COMPANY (the account, the hangar, the satellites).</summary>
internal static partial class MissionMenu
{
    private static int _tab;
    private static readonly string[] TabNames = { "Launch", "Cargo", "Contracts", "Company", "Fleet", "Ground", "Telescopes" };
    private static readonly int[] TabOrder = { 0, 5, 4, 1, 2, 3, 6 };

    public static void OpenAt(int tab) { _tab = tab; Open(); }

    private static float Tabs(ImDrawListPtr dl, float2 a)
    {
        float x = a.X + 28;
        foreach (int i in TabOrder)
        {
            float w = W(TabNames[i], 17);
            float2 p = V(x - 8, a.Y + 12), q = V(x + w + 8, a.Y + TitleH - 1);
            bool over = In(p, q), on = _tab == i;
            Txt(dl, V(x, a.Y + 23), on ? White : over ? Grey : Dim, TabNames[i], 17);
            if (on) Rect(dl, V(x, a.Y + TitleH - 3), V(x + w, a.Y + TitleH - 1), Blue);
            if (Hit(p, q)) { _tab = i; _mini = false; }
            x += w + 28;
        }
        return x - 12;
    }

    private static void Balance(ImDrawListPtr dl, float2 right)
    {
        if (!Money.On) return;
        string s = Money.Exact(Money.Live);
        Txt(dl, V(right.X - W(s, 17), right.Y + 3), Money.S.Usd < 1e6 ? Warn : White, s, 17);
    }

    private static void PriceTag(ImDrawListPtr dl, float2 p, double usd)
    {
        if (Money.On) Txt(dl, p, Money.CanPay(usd) ? new Col(170, 196, 228, 255) : Bad, Money.Str(usd), 13);
    }

    // ------------------------------------------------------------------ CARGO
    private static int _bay = 1, _group;

    private static void CargoPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        if (CargoKinds(dl, a, b)) return;
        a.Y += 34;
        float w = b.X - a.X;
        Txt(dl, V(a.X, a.Y + 14), Grey, "What the next cargo ship carries: two crates, each with robots or with a container you fill.", 13);
        Cargo.Load plan = Cargo.Plan;
        float cw = (w - 16) / 2, y = a.Y + 40;
        for (int i = 0; i < 2; i++)
        {
            Cargo.Box box = plan[i];
            float2 p = V(a.X + i * (cw + 16), y), q = p + V(cw, 78);
            bool sel = _bay == i;
            Rect(dl, p, q, sel ? new Col(78, 160, 255, 26) : Card);
            Hair(dl, p, q, sel ? Blue : Line);
            Txt(dl, V(p.X + 14, p.Y + 10), White, $"Crate {i + 1}", 15);
            // what it is
            float bx = q.X - 14;
            var kinds = i == 0 ? new[] { (Cargo.Bay.Rover, "Rover"), (Cargo.Bay.Supplies, "Supplies"), (Cargo.Bay.Optimus, "14 Optimus") } : new[] { (Cargo.Bay.Empty, "Empty"), (Cargo.Bay.Supplies, "Supplies"), (Cargo.Bay.Optimus, "14 Optimus") };
            foreach (var (k, label) in kinds)
            {
                float lw = W(label, 12) + 16;
                float2 ka = V(bx - lw, p.Y + 8), kb = V(bx, p.Y + 30);
                bool on = box.Kind == k, over = In(ka, kb);
                Rect(dl, ka, kb, on ? Blue : over ? CardHi : Card);
                Hair(dl, ka, kb, on ? Blue : Line);
                Txt(dl, V(ka.X + 8, ka.Y + 4), on ? new Col(6, 12, 22, 255) : White, label, 12);
                if (Hit(ka, kb)) { _bay = i; Cargo.Choose(box, k); }
                bx -= lw + 6;
            }
            var (s, kg, usd) = Cargo.Sum(box);
            string sum = box.Kind == Cargo.Bay.Empty ? "nothing" : box.Kind == Cargo.Bay.Optimus ? "14 robots with their tools, charger and solar tower" : box.Kind == Cargo.Bay.Rover ? $"the Nomad, a house on wheels (EXPERIMENTAL),  {kg / 1000:0.0} t" : $"{s} of {Cargo.Slots} slots,  {kg / 1000:0.0} t";
            Txt(dl, V(p.X + 14, p.Y + 38), new Col(170, 196, 228, 255), sum, 13);
            Txt(dl, V(p.X + 14, p.Y + 56), Grey, Money.On ? Money.Str(usd) : "", 12);
            if (box.Kind != Cargo.Bay.Empty) { Rect(dl, V(p.X, q.Y - 3), V(q.X, q.Y), Card); Rect(dl, V(p.X, q.Y - 3), V(p.X + cw * Math.Min(1, s / (float)Cargo.Slots), q.Y), Blue); }
            if (_clicked && In(p, q)) _bay = i;
        }
        y += 94;
        Cargo.Box cur = plan[_bay];
        if (cur.Kind != Cargo.Bay.Supplies)
            Txt(dl, V(a.X, y + 6), Dim, cur.Kind == Cargo.Bay.Optimus ? "The Optimus crate takes the whole place. Two of them give 28 robots." : cur.Kind == Cargo.Bay.Rover ? "EXPERIMENTAL. Pressurised rover, for the Moon and for now for Mars too: 2 seats in front, a table, a science bench, 4 bunks. It rolls off the lift by itself." : "This place flies empty.", 13);
        else
        {
            // ready loads
            float x = a.X;
            Txt(dl, V(x, y + 5), Grey, "Ready loads", 12);
            x += W("Ready loads", 12) + 14;
            foreach (var (name, note) in Cargo.Presets)
            {
                float lw = W(name, 12) + 20;
                float2 p = V(x, y), q = V(x + lw, y + 24);
                SmallButton(dl, p, q, name, true, () => cur.Goods = Cargo.Preset(name).Goods);
                if (In(p, q)) Txt(dl, V(b.X - W(note, 12), y + 5), Dim, note, 12);
                x += lw + 8;
            }
            y += 38;
            x = a.X;
            for (int i = 0; i < Cargo.Groups.Length; i++)
            {
                float lw = W(Cargo.Groups[i], 13);
                bool on = _group == i, over = In(V(x - 6, y), V(x + lw + 6, y + 26));
                Txt(dl, V(x, y + 4), on ? White : over ? Grey : Dim, Cargo.Groups[i], 13);
                if (on) Rect(dl, V(x, y + 24), V(x + lw, y + 26), Blue);
                if (over && _clicked) _group = i;
                x += lw + 24;
            }
            dl.AddLine(V(a.X, y + 26), V(b.X, y + 26), Line, 1);
            y += 32;
            int id = 100;
            var goods = Cargo.All.Where(g => g.Group == Cargo.Groups[_group]).ToList();
            float rh = Math.Min(35, (b.Y - 64 - 42 - y) / goods.Count);          // the longest group still ends over the bars
            foreach (Cargo.Good g in goods)
            {
                GoodRow(dl, V(a.X, y), V(b.X, y + rh - 1), cur, g, id += 2);
                y += rh;
            }
        }
        // the bars and the sum
        float by = b.Y - 64;
        if (cur.Kind == Cargo.Bay.Supplies)
        {
            var (s, kg, _) = Cargo.Sum(cur);
            Gauge(dl, V(a.X, by - 34), 250, "Slots", $"{s} / {Cargo.Slots}", s / (float)Cargo.Slots);
            Gauge(dl, V(a.X + 290, by - 34), 250, "Weight", $"{kg / 1000:0.0} / {Cargo.MaxKg / 1000:0} t", (float)(kg / Cargo.MaxKg));
        }
        dl.AddLine(V(a.X, by - 6), V(b.X, by - 6), Line, 1);
        string? warn = plan.A.Kind != Cargo.Bay.Optimus && plan.B.Kind != Cargo.Bay.Optimus && !Optimus.AllBots().Any() ? "No robots aboard and none on the Moon: nobody will unload the container." : null;
        Txt(dl, V(a.X, by + 10), Grey, Money.On ? $"Load {Money.Str(Cargo.Price(plan))}. From the pad: you fly it. Delivered at the Moon: {Money.Str(CargoPrice)}, flown by others." : "", 12);
        Txt(dl, V(a.X, by + 28), warn != null ? Warn : Busy ? White : Grey, Fit(warn ?? (Busy ? "Setting up: " + Todo.Peek().what : _status), w - 440, 12), 12);
        BigButton(dl, V(b.X - 420, by + 8), V(b.X - 212, by + 46), "Delivered to Malapert", !Busy && Money.CanPay(CargoPrice), false, SpawnCargoMoon);
        BigButton(dl, V(b.X - 200, by + 8), V(b.X, by + 46), "Launch it from a pad", !Busy && _builds.Any(x => x.Craft == CargoStack), true, CargoOnPad);
    }

    private static void Gauge(ImDrawListPtr dl, float2 p, float w, string label, string val, float f)
    {
        Txt(dl, p, Grey, label, 12);
        Txt(dl, V(p.X + w - W(val, 12), p.Y), White, val, 12);
        Rect(dl, V(p.X, p.Y + 18), V(p.X + w, p.Y + 21), new Col(255, 255, 255, 30));
        Rect(dl, V(p.X, p.Y + 18), V(p.X + w * Math.Clamp(f, 0, 1), p.Y + 21), f > 0.97f ? Warn : Blue);
    }

    private static string Pic(Cargo.Good g) => g.Id == Cargo.Module ? "bp_nuke_module" : g.Item == Item.None ? "bp_asm_" + g.Id : GameHud.PicOf(g.Item);

    private static void GoodRow(ImDrawListPtr dl, float2 a, float2 b, Cargo.Box box, Cargo.Good g, int id)
    {
        int n = box.Goods.GetValueOrDefault(g.Id), room = Cargo.Room(box, g);
        if (In(a, b)) Rect(dl, a, b, Card);
        float my = (a.Y + b.Y) / 2;
        a.Y = my - 17; b.Y = my + 17;
        if (!GameHud.Image(dl, Pic(g), V(a.X + 5, a.Y + 4), V(a.X + 31, a.Y + 30), 255, 2)) Icon(dl, g.Item != Item.None ? IconOf(g.Item) : g.Id == Cargo.Module ? "power" : "mine", V(a.X + 18, a.Y + 17), 9, Grey);
        Txt(dl, V(a.X + 42, a.Y + (g.Note.Length > 0 ? 3 : 10)), n > 0 ? White : new Col(200, 205, 211, 255), Fit(g.Name, 330, 13), 13);
        Txt(dl, V(a.X + 42, a.Y + 19), Dim, Fit(g.Note, 330, 12), 12);
        string s = $"{g.Slots} slot{(g.Slots == 1 ? "" : "s")}", kg = g.Kg >= 1000 ? $"{g.Kg / 1000:0.#} t" : $"{g.Kg:0} kg";
        Txt(dl, V(a.X + 480 - W(s, 12), a.Y + 10), Grey, s, 12);
        Txt(dl, V(a.X + 560 - W(kg, 12), a.Y + 10), Grey, kg, 12);
        if (Money.On) { string p = Money.Str(g.Usd); Txt(dl, V(a.X + 660 - W(p, 12), a.Y + 10), Grey, p, 12); }
        bool ten = ImGui.GetIO().KeyShift;
        if (Step(dl, V(b.X - 128, a.Y + 9), false, id, n > 0)) Cargo.Put(box, g.Id, ten ? -10 : -1);
        if (Step(dl, V(b.X - 22, a.Y + 9), true, id + 1, room > 0)) Cargo.Put(box, g.Id, ten ? 10 : 1);
        string t = n.ToString();
        Txt(dl, V(b.X - 67 - W(t, 14) / 2, a.Y + 9), n > 0 ? White : Dim, t, 14);
    }

    // ------------------------------------------------------------------ CONTRACTS
    private static int _picked = -1;
    private static float _listScroll;
    private static string _said = "";
    private static double _saidAt;

    private static void ContractsPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        if (!Money.On) { Txt(dl, V(a.X, a.Y + 24), Grey, "Money does not count in this game: no contracts. Turn it on in COMPANY.", 14); return; }
        const float lw = 316, rh = 46;
        var list = new List<(string? head, Contract? c)>();
        void Sec(string h, IEnumerable<Contract> cs) { var l = cs.ToList(); if (l.Count == 0) return; list.Add((h, null)); foreach (var c in l) list.Add((null, c)); }
        Sec("PROGRAMMES", Contracts.Active.Where(Contracts.Programme));
        Sec($"TAKEN  {Contracts.Active.Count(Contracts.Counts)} OF {Contracts.MaxTaken}", Contracts.Active.Where(c => !Contracts.Programme(c)));
        Sec("OFFERS", Contracts.Offers.OrderBy(c => c.OfferUntil));
        Sec("ENDED", Money.S.Contracts.Where(c => c.State is "done" or "failed").OrderByDescending(c => c.EndedAt).Take(6));
        Contract? sel = Money.S.Contracts.FirstOrDefault(c => c.Id == _picked) ?? Contracts.Tracked ?? list.FirstOrDefault(x => x.c != null).c;
        float2 la = V(a.X, a.Y + 14), lb = V(a.X + lw, b.Y - 18);
        Hair(dl, la, lb, Line);
        float total = list.Sum(x => x.head != null ? 26 : rh), view = lb.Y - la.Y - 2;
        if (In(la, lb) && ImGui.GetIO().MouseWheel != 0) _listScroll -= ImGui.GetIO().MouseWheel * rh;
        _listScroll = Math.Clamp(_listScroll, 0, Math.Max(0, total - view));
        dl.PushClipRect(la + V(1, 1), lb - V(1, 1), true);
        float y = la.Y + 1 - _listScroll;
        foreach (var (head, c) in list)
        {
            if (head != null) { Txt(dl, V(la.X + 12, y + 8), Dim, head, 12); y += 26; continue; }
            float2 p = V(la.X + 1, y), q = V(lb.X - 1, y + rh);
            y += rh;
            if (q.Y < la.Y || p.Y > lb.Y) continue;
            bool on = ReferenceEquals(c, sel), over = In(p, q) && In(la, lb);
            if (on) { Rect(dl, p, q, new Col(78, 160, 255, 34)); Rect(dl, p, V(p.X + 2, q.Y), Blue); } else if (over) Rect(dl, p, q, Card);
            Contracts.Kind k = Contracts.Of(c!);
            string pay = Money.Str(c!.Reward);
            Txt(dl, V(p.X + 14, p.Y + 6), c.State is "done" or "failed" ? Grey : White, Fit(k.Title, lw - 40 - W(pay, 12), 14), 14);
            Txt(dl, V(q.X - 10 - W(pay, 12), p.Y + 8), c.State == "failed" ? Dim : Good, pay, 12);
            string sub = c.State switch { "active" => $"Step {Math.Min(c.Step + 1, k.Steps.Length)} of {k.Steps.Length}" + (c.Deadline > 0 ? $",  {Dur.Of(Math.Max(0, c.Deadline - Money.Now))} left" : ""), "offer" => $"{k.Client},  {c.Days:0} days", "done" => "Done", _ => "Failed" };
            Txt(dl, V(p.X + 14, p.Y + 25), Dim, Fit(sub, lw - 28, 12), 12);
            if (over && _clicked) { _picked = c.Id; _said = ""; }
        }
        dl.PopClipRect();
        if (total > view) { float h = view * view / total, y0 = la.Y + 1 + (view - h) * _listScroll / Math.Max(1, total - view); Rect(dl, V(lb.X - 3, y0), V(lb.X - 1, y0 + h), LineHi); }
        if (sel != null) ContractDetail(dl, V(lb.X + 24, la.Y), V(b.X, lb.Y), sel);
    }

    private static void ContractDetail(ImDrawListPtr dl, float2 a, float2 b, Contract c)
    {
        Contracts.Kind k = Contracts.Of(c);
        float w = b.X - a.X, y = a.Y;
        Txt(dl, V(a.X, y), Dim, k.Client.ToUpperInvariant(), 12);
        y += 18;
        Txt(dl, V(a.X, y), White, Fit(k.Title, w, 20), 20);
        y += 32;
        foreach (string l in GameHud.Wrap(k.Brief, w)) { Txt(dl, V(a.X, y), Grey, l, 14); y += 19; }
        y += 10;
        float x = a.X;
        void Fact(string label, string val, Col col) { Txt(dl, V(x, y), Dim, label, 12); Txt(dl, V(x, y + 15), col, val, 15); x += Math.Max(W(label, 12), W(val, 15)) + 28; }
        Fact("Pays", Money.Str(c.Reward), Good);
        if (c.Advance > 0) Fact("Of it, now", Money.Str(c.Advance), White);
        if (c.State == "active" && c.Deadline > 0) Fact("Time left", Dur.Of(Math.Max(0, c.Deadline - Money.Now)), c.Deadline - Money.Now < 2 * Money.Day ? Warn : White);
        else if (c.State == "offer") Fact("Time to do it", $"{c.Days:0} days", White);
        if (c.Radius > 0 && ContractView.Distance(c) is double d) Fact("From you", d >= 10000 ? $"{d / 1000:0} km" : d >= 1000 ? $"{d / 1000:0.0} km" : $"{d:0} m", White);
        else if (c.Radius > 0) Fact("Where", $"{Math.Abs(c.Lat):0.0} {(c.Lat < 0 ? "S" : "N")}  {Math.Abs(c.Lon):0.0} {(c.Lon < 0 ? "W" : "E")}", White);
        y += 46;
        dl.AddLine(V(a.X, y), V(b.X, y), Line, 1);
        y += 12;
        for (int i = 0; i < k.Steps.Length; i++)
        {
            Contracts.Step s = k.Steps[i];
            bool done = c.State == "done" || c.State != "offer" && i < c.Step, now = c.State == "active" && i == c.Step;
            float2 m = V(a.X + 8, y + 9);
            if (done) { dl.AddLine(m + V(-5, 0), m + V(-1, 4), Good, 2); dl.AddLine(m + V(-1, 4), m + V(6, -4), Good, 2); }
            else { Txt(dl, V(a.X + 4, y + 1), now ? Blue : Dim, $"{i + 1}", 14); }
            Txt(dl, V(a.X + 26, y), done ? Grey : now ? White : new Col(200, 205, 211, 255), Fit(s.Text, w - 130, 15), 15);
            if (now)
            {
                var (have, need) = SafeDone(s, c);
                if (need > 1) { string pr = $"{Num(Math.Clamp(have, 0, need))} / {Num(need)}"; Txt(dl, V(b.X - W(pr, 13), y + 1), White, pr, 13); }
                y += 21;
                if (need > 1) { Rect(dl, V(a.X + 26, y + 2), V(b.X, y + 5), new Col(255, 255, 255, 30)); Rect(dl, V(a.X + 26, y + 2), V(a.X + 26 + (w - 26) * (float)Math.Clamp(have / need, 0, 1), y + 5), Blue); y += 10; }
                foreach (string l in GameHud.Wrap(s.Hint, w - 26)) { Txt(dl, V(a.X + 26, y), new Col(170, 196, 228, 255), l, 14); y += 19; }
                if (s.Act.Length > 0)
                {
                    BigButton(dl, V(a.X + 26, y + 4), V(a.X + 226, y + 36), s.Act == "site" ? "Set as landing site" : s.Act == "ride" ? "Choose its ship" : "Hand it over", true, false, () => { _said = Contracts.Act(c); _saidAt = Environment.TickCount64 / 1000.0; });
                    y += 42;
                }
                y += 8;
            }
            else
            {
                y += 21;
                if (c.State == "offer") { foreach (string l in GameHud.Wrap(s.Hint, w - 26).Take(2)) { Txt(dl, V(a.X + 26, y), Dim, l, 14); y += 18; } y += 4; }
                y += 4;
            }
        }
        float by = b.Y - 36;
        if (_said.Length > 0 && Environment.TickCount64 / 1000.0 - _saidAt < 8) Txt(dl, V(a.X, by - 22), Warn, Fit(_said, w, 12), 12);
        if (c.State == "offer")
        {
            bool can = Contracts.CanTake(c);
            BigButton(dl, V(b.X - 180, by), V(b.X, by + 36), "Take the contract", can, true, () => { Contracts.Take(c, Contracts.Read()); _picked = c.Id; });
            Txt(dl, V(a.X, by + 11), can ? Dim : Warn, can ? $"Offer open for {Dur.Of(Math.Max(0, c.OfferUntil - Money.Now))}" : "You already have three: finish or give one up", 12);
        }
        else if (c.State == "active")
        {
            BigButton(dl, V(b.X - 180, by), V(b.X, by + 36), c.Tracked ? "On screen" : "Show on screen", true, c.Tracked, () => Contracts.Track(c.Tracked ? null : c));
            if (!Contracts.Programme(c)) BigButton(dl, V(b.X - 320, by), V(b.X - 192, by + 36), "Give it up", true, false, () => Contracts.Drop(c));
        }
    }

    internal static (double have, double need) SafeDone(Contracts.Step s, Contract c) { try { return s.Done(Contracts.Last, c); } catch { return (0, 1); } }
    internal static string Num(double v) => v >= 100 || Math.Abs(v - Math.Round(v)) < 0.05 ? $"{v:#,0}" : $"{v:0.0}";

    // ------------------------------------------------------------------ COMPANY
    private static void CompanyPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        float y = a.Y + 18, half = (b.X - a.X - 32) / 2;
        bool on = Money.On;
        Toggle(dl, V(b.X - W("Money counts in this game", 13) - 30, b.Y - 34), "Money counts in this game", ref on);
        if (on != Money.On) { Money.S.Off = !on; Log.Info($"money: {(on ? "on" : "off")}"); }
        if (!Money.On) { Txt(dl, V(a.X, y + 6), Grey, "Everything is free, and there are no contracts.", 14); return; }
        Money.Saved s = Money.S;
        void Row(float x0, string label, string val, Col col) { Txt(dl, V(x0, y), Grey, label, 14); Txt(dl, V(x0 + half - W(val, 14), y), col, val, 14); y += 24; }
        Txt(dl, V(a.X, y), Dim, "BALANCE", 12);
        Txt(dl, V(a.X, y + 16), White, Money.Exact(Money.Live), 30);
        y += 62;
        Row(a.X, "Earned so far", Money.Str(s.Earned), Good);
        Row(a.X, "Spent so far", Money.Str(s.Spent), White);
        y += 14;
        Txt(dl, V(a.X, y), Dim, "STARLINK", 12); y += 20;
        Row(a.X, "Satellites in service", $"{Money.Sats:#,0}", White);
        Row(a.X, "Connection", $"{Money.Sats:#,0} PB", White);
        Row(a.X, "Pays each day", "+" + Money.Exact(Money.PerDay), Good);
        foreach (string l in GameHud.Wrap($"Each V3 is 1 PB and pays {Money.Str(Money.SatPerDay)} a day while it is open and on its shell.", half)) { Txt(dl, V(a.X, y), Dim, l, 14); y += 18; }
        y += 14;
        Txt(dl, V(a.X, y), Dim, "HANGAR", 12); y += 20;
        Row(a.X, "Boosters in it", $"{Fleet.Crafts.Count(c => c.Booster && c.State == "hangar")}", White);
        Row(a.X, "Ships in it", $"{Fleet.Crafts.Count(c => !c.Booster && c.State == "hangar")}", White);
        Row(a.X, "Launches", $"{s.Launches}", White);
        Row(a.X, "Caught", $"{s.BoostersCaught} booster{(s.BoostersCaught == 1 ? "" : "s")}, {s.ShipsCaught} ship{(s.ShipsCaught == 1 ? "" : "s")}", White);
        y += 14;
        Txt(dl, V(a.X, y), Dim, "NAME IN THE TRADE", 12); y += 20;
        for (int i = 0; i < 5; i++) Icon(dl, "star", V(a.X + 10 + i * 24, y + 9), 9, i < Contracts.Stars ? Warn : new Col(255, 255, 255, 40));
        Txt(dl, V(a.X + 134, y + 1), Grey, Contracts.Stars == 0 ? "Contracts done well raise what you are offered" : $"New contracts pay {Contracts.Stars * 10} % more", 13);
        // the other half: results, the bank, the book
        float x = a.X + half + 32;
        y = a.Y + 18;
        Txt(dl, V(x, y), Dim, "RESULTS TO SEND TO NASA", 12);
        Txt(dl, V(x, y + 16), Findings.Waiting >= 1 ? Warn : Grey, Money.Str(Findings.Waiting), 20);
        y += 46;
        foreach (string l in GameHud.Wrap("Send them from the central station, a habitat's computer, the science module or the HLS cabin.", half)) { Txt(dl, V(x, y), Dim, l, 14); y += 18; }
        y += 16;
        Txt(dl, V(x, y), Dim, "BANK", 12); y += 18;
        if (s.Loan > 0) { Txt(dl, V(x, y + 4), White, $"{Money.Str(s.Loan)} to pay back: half of what comes in", 13); y += 34; }
        else
        {
            BigButton(dl, V(x, y), V(x + 190, y + 32), $"Borrow {Money.Str(Money.LoanUsd)}", true, false, () => Money.TakeLoan());
            Txt(dl, V(x + 202, y + 9), Dim, Fit($"{Money.Str(Money.LoanOwed)} back", half - 204, 12), 12);
            y += 44;
        }
        y += 14;
        Txt(dl, V(x, y), Dim, "THE BOOK", 12); y += 20;
        foreach (Money.Line l in s.Book.AsEnumerable().Reverse())
        {
            if (y > b.Y - 62) break;
            string v = (l.Usd > 0 ? "+" : "") + Money.Str(l.Usd);
            Txt(dl, V(x, y), Grey, Fit(l.What, half - W(v, 13) - 14, 13), 13);
            Txt(dl, V(x + half - W(v, 13), y), l.Usd > 0 ? Good : White, v, 13);
            y += 20;
        }
        if (s.Book.Count == 0) Txt(dl, V(x, y), Dim, "Nothing yet.", 13);
    }

    /// <summary>The CARGO page's "from a pad": its mission on the first pad that has none.</summary>
    private static void CargoOnPad()
    {
        int pad = Choice[0].Length == 0 || Choice[0] == CargoStack ? 0 : Choice[1].Length == 0 || Choice[1] == CargoStack ? 1 : 0;
        Choose(pad, CargoStack);
        View[pad] = 1;
        _tab = 0;
    }

    // ------------------------------------------------------------------ FLEET
    private static string _craft = "";
    private static float _fleetScroll;

    private static void FleetPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        int Rank(Craft c) => c.State switch { "arms" => 0, "flight" => 1, "pad" => 2, "ground" => 3, "hangar" => 4, _ => 5 };
        var all = Fleet.Crafts.OrderBy(Rank).ThenBy(c => c.Booster).ThenBy(c => c.Name.Length).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        if (all.Count == 0) { Txt(dl, V(a.X, a.Y + 24), Grey, "No boosters and no ships yet: the first launch builds them.", 14); return; }
        const float rh = 44;
        float2 la = V(a.X, a.Y + 40), lb = V(a.X + 660, b.Y - 16);
        float[] cx = { 14, 96, 210, 284, 352 };
        string[] head = { "NAME", "WHAT", "FLIGHTS", "CAUGHT", "WHERE" };
        for (int i = 0; i < head.Length; i++) Txt(dl, V(la.X + cx[i], a.Y + 18), Dim, head[i], 12);
        Hair(dl, la, lb, Line);
        float total = all.Count * rh;
        Wheel(ref _fleetScroll, la, lb, total);
        Craft sel = Fleet.Named(_craft) ?? all[0];
        dl.PushClipRect(la + V(1, 1), lb - V(1, 1), true);
        for (int i = 0; i < all.Count; i++)
        {
            Craft c = all[i];
            float2 p = V(la.X + 1, la.Y + 1 + i * rh - _fleetScroll), q = V(lb.X - 1, p.Y + rh);
            if (q.Y < la.Y || p.Y > lb.Y) continue;
            bool on = c == sel, over = In(p, q) && In(la, lb), lost = c.State == "lost";
            if (on) { Rect(dl, p, q, new Col(78, 160, 255, 34)); Rect(dl, p, V(p.X + 2, q.Y), Blue); } else if (over) Rect(dl, p, q, Card);
            if (i > 0) dl.AddLine(V(p.X + 14, p.Y), V(q.X - 14, p.Y), new Col(255, 255, 255, 16), 1);
            Txt(dl, V(la.X + cx[0], p.Y + 13), lost ? Dim : White, Fit(c.Name, 78, 16), 16);
            Txt(dl, V(la.X + cx[1], p.Y + 15), lost ? Dim : Grey, c.Booster ? "Booster" : Fleet.NameOf(c.Kind), 13);
            Txt(dl, V(la.X + cx[2], p.Y + 15), lost ? Dim : White, $"{c.Flights}", 13);
            Txt(dl, V(la.X + cx[3], p.Y + 15), lost ? Dim : White, $"{c.Caught}", 13);
            Txt(dl, V(la.X + cx[4], p.Y + 15), lost ? Dim : c.State == "arms" ? Warn : c.State == "hangar" ? Good : Grey, Fit(Where(c), 300, 13), 13);
            if (over && _clicked) _craft = c.Name;
        }
        dl.PopClipRect();
        Bar(dl, la, lb, total, _fleetScroll);

        // the one chosen: what it is, what it has done
        float x = lb.X + 26, w = b.X - x, y = a.Y + 18;
        Rocket(dl, V(x - 4, y - 6), V(x + 118, y + 262), Aim(sel.Booster ? 2 : 1, sel.Kind, 268), sel.Booster ? Fleet.Upper.None : sel.Kind, sel.Booster, false, 0, 0);
        float tx = x + 132;
        Txt(dl, V(tx, y), White, sel.Name, 26);
        Txt(dl, V(tx, y + 34), Grey, sel.Booster ? "Super Heavy booster" : Fleet.NameOf(sel.Kind), 14);
        float fy = y + 64;
        foreach (var (k, val) in new[] { ("Flights", $"{sel.Flights}"), ("Caught", $"{sel.Caught}"), ("Now", Where(sel)) })
        {
            Txt(dl, V(tx, fy), Dim, k, 12);
            foreach (string l in GameHud.Wrap(val, w - 136)) { Txt(dl, V(tx, fy + 14), White, l, 14); fy += 18; }
            fy += 22;
        }
        Vehicle? v = World(sel);
        float by = y + 218;
        if (v != null)
        {
            BigButton(dl, V(tx, by), V(tx + 92, by + 32), "Fly it", Program.ControlledVehicle != v, false, () => GoTo(v));
            if (sel.State == "ground" && GroundCrew.GroundOps.PadOf(v) < 0) BigButton(dl, V(tx + 102, by), V(tx + 210, by + 32), "Recover", !Busy, false, () => Recover(v));
            else if (sel.State == "arms" || KsaBridge.OnGround(v) && sel.State == "flight" && v.Orbit?.Parent is Celestial { Id: "Earth" })
                BigButton(dl, V(tx + 102, by), V(tx + 210, by + 32), "Recover", WhyNotIn(v).Length == 0, true, () => Recover(v));
        }
        y += 290;
        Txt(dl, V(x, y), Dim, "ITS STORY", 12);
        y += 20;
        foreach (Money.Line l in sel.Story.AsEnumerable().Reverse())
        {
            if (y > b.Y - 34) break;
            string ago = Dur.Of(Math.Max(0, Money.Now - l.T)) + " ago";
            Txt(dl, V(x, y), White, Fit(char.ToUpperInvariant(l.What[0]) + l.What[1..], w - W(ago, 12) - 12, 13), 13);
            Txt(dl, V(b.X - W(ago, 12), y + 1), Dim, ago, 12);
            y += 21;
        }
        if (sel.Story.Count == 0) Txt(dl, V(x, y), Dim, "Nothing written yet.", 13);
    }

    internal static void GoTo(Vehicle v)
    {
        try { Program.GetMainCamera().SetFollow(v, tidalLocking: true, changeControl: true); } catch (Exception ex) { Log.Debug($"go to '{v.Id}': {ex.Message}"); }
    }
}
