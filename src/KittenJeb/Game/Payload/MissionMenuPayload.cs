using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Payload;
using KittenJeb.Game.BigSats;
using KittenJeb.Game.MarsBase;
using KittenJeb.Game.Rideshare;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Craft = KittenJeb.Game.Econ.Craft;

namespace KittenJeb.Game;

/// <summary>The Starship V3 Cargo in the menu (user 12-31): the list of payloads, which one goes on which pad, and the way into their builder (PayloadEditor).</summary>
internal static partial class MissionMenu
{
    /// <summary>The payload chosen for pad A, pad B, the factory's order, and the Gigabay's place; "": an empty bay.</summary>
    private static readonly string[] Loads = { "", "", "", "" };
    private static int _payFor, _payPlace = -1;
    private static bool _cargoPay;
    private static float _payScroll;
    private static string _payDrop = "";
    private static double _payDropUntil;

    private static string LoadOn(int pad)
    {
        if (!Busy && BigBook.Theirs(Loads[pad]) && BigBook.Where(Loads[pad]).Length > 0) Loads[pad] = "";          // it has gone with a ship: each flies once
        return Find(Choice[pad]) is { Made.Upper: Fleet.Upper.Bay } ? Loads[pad] : "";
    }
    private static double LoadUsd(string name) => PayloadBook.Find(name)?.Usd ?? 0;
    private static string LoadSays(int pad) => Loads[pad].Length == 0 ? "Empty bay: choose or build a payload" : PayloadBook.Find(Loads[pad]) is { } e ? $"{e.Name}: {(RideBook.Of(e.Name) is { } r ? $"{r.Count} satellites, {e.Kg / 1000:0.0} t, to {r.Orbit}" : BigBook.Of(e.Name) is { } m ? $"{e.Kg / 1000:0.0} t, to {m.Orbit}" : $"{e.Kg / 1000:0.0} t{(Money.On ? ", " + Money.Str(e.Usd) : "")}")}" : "Its payload is gone: choose another";
    /// <summary>Why a chosen payload cannot fly, "": it can, or there is none.</summary>
    private static string WhyNotLoad(string name)
    {
        if (name.Length == 0) return "";
        if (BigBook.WhyNot(name) is { Length: > 0 } ride) return ride;
        if (BigBook.Theirs(name)) for (int i = 0; i < 2; i++) if (Loads[i] == name && Loads[1 - i] == name && Find(Choice[1 - i]) is { Made.Upper: Fleet.Upper.Bay }) return $"{name} is chosen for both pads.";
        if (PayloadBook.Find(name) is not { } e) return $"The payload {name} is not in the list any more.";
        if (!e.Good) return $"{e.Name} cannot fly: {e.Wrong}";
        return PayloadBook.Has(e) ? "" : $"The saved vehicle \"{e.Save}\" of {e.Name} is missing.";
    }

    internal static void OpenPayloads(int forWhat, int place = -1) { _payFor = forWhat; _payPlace = place; _cargoPay = true; _tab = 1; _mini = false; Visible = true; }

    /// <summary>The CARGO page is of two ships: the one to the Moon with its crates, the ship V3 with its bay. True: the second one is drawn.</summary>
    private static bool CargoKinds(ImDrawListPtr dl, float2 a, float2 b)
    {
        float x = a.X;
        foreach (var (t, k) in new[] { ("Cargo ship, to the Moon", false), ("Ship V3 Cargo, your payloads", true) })
        {
            bool q = k; float w = W(t, 13) + 24;
            Pick(dl, V(x, a.Y + 10), V(x + w, a.Y + 34), t, _cargoPay == k, () => _cargoPay = q);
            x += w + 8;
        }
        if (_cargoPay) PayloadPage(dl, a + V(0, 40), b);
        return _cargoPay;
    }

    /// <summary>From a contract's button: the list, for the pad that has a ship V3 Cargo chosen, with that mission chosen.</summary>
    internal static void OpenRide(string name)
    {
        int pad = Enumerable.Range(0, 2).FirstOrDefault(i => Find(Choice[i]) is { Made.Upper: Fleet.Upper.Bay }, 0);
        OpenPayloads(pad); _payScroll = 0;
        if (BigBook.WhyNot(name).Length == 0) { for (int i = 0; i < Loads.Length; i++) if (Loads[i] == name) Loads[i] = ""; Loads[pad] = name; _billAt = 0; }
    }

    /// <summary>The rideshare missions, above the player's own payloads.</summary>
    private static void RideRow(ImDrawListPtr dl, float2 p, float2 q, RideBook.Ride r, Contract? c, bool over)
    {
        var e = RideBook.Entry(r.Name)!;
        string no = RideBook.WhyNot(r.Name);
        bool sel = Loads[_payFor] == r.Name;
        Rect(dl, p, q, sel ? new Col(78, 160, 255, 30) : over ? CardHi : Card);
        Hair(dl, p, q, sel ? Blue : Line);
        Rect(dl, p, V(p.X + 4, q.Y), no.Length > 0 ? Line : Blue);
        float2 ia = p + V(10, 6), ib = V(p.X + 80, q.Y - 6);
        BayPicture(dl, ia, ib, PayloadBook.Outline(e.Front), true, true);
        // the column from above: six faces, a satellite on each
        float2 o = V(p.X + 118, (p.Y + q.Y) / 2);
        var steel = new Col(120, 128, 138, 255); var sat = r.Kind == 1 ? new Col(200, 206, 214, 255) : new Col(226, 172, 66, 255);
        for (int f = 0; f < 6; f++)
        {
            double a = Math.PI / 3 * f; float2 d = V((float)Math.Sin(a), (float)Math.Cos(a)), s = V(d.Y, -d.X);
            dl.AddQuadFilled(o, o + d * 13 + s * 7.5f, o + d * 13 - s * 7.5f, o, steel);
            float w = r.Kind == 2 ? 6.5f : 6, l = r.Kind == 0 ? 25 : 30;
            dl.AddQuadFilled(o + d * 15 + s * w, o + d * l + s * w, o + d * l - s * w, o + d * 15 - s * w, sat);
        }
        float tx = p.X + 166, bx = q.X - 12, tw = bx - tx;
        Txt(dl, V(tx, p.Y + 9), White, $"{r.Name} Mission", 16);
        if (c != null) { string pay = "pays " + Money.Str(c.Reward); Txt(dl, V(bx - W(pay, 15), p.Y + 10), Good, pay, 15); }
        Txt(dl, V(tx, p.Y + 32), Grey, Fit($"{RideBook.Client(r)}. {RideBook.Wares(r)}", tw - 10, 13), 13);
        MassBar(dl, V(tx, p.Y + 52), Math.Min(tw, 320), e.Kg);
        string left = c == null ? "" : c.State == "active" ? $"Contract taken, {Dur.Of(Math.Max(0, c.Deadline - Money.Now))} left" : $"On offer for {Dur.Of(Math.Max(0, c.OfferUntil - Money.Now))}";
        Txt(dl, V(tx, p.Y + 68), no.Length > 0 ? Warn : Pale2, Fit(no.Length > 0 ? no : $"To {r.Orbit}, everything set by itself. {left}", tw, 12), 12);
    }
    /// <summary>A big satellite's mission: its two outlines in the bay, whose it is, what it pays.</summary>
    private static void BigRow(ImDrawListPtr dl, float2 p, float2 q, BigBook.Mission m, Contract? c, bool over)
    {
        var e = BigBook.Entry(m.Name)!;
        string no = BigBook.WhyNot(m.Name);
        bool sel = Loads[_payFor] == m.Name;
        Rect(dl, p, q, sel ? new Col(78, 160, 255, 30) : over ? CardHi : Card);
        Hair(dl, p, q, sel ? Blue : Line);
        Rect(dl, p, V(p.X + 4, q.Y), no.Length > 0 ? Line : Blue);
        float2 ia = p + V(8, 6), ib = V(p.X + 150, q.Y - 6);
        BayPicture(dl, ia, V((ia.X + ib.X) / 2 - 2, ib.Y), PayloadBook.Outline(e.Front), true, true);
        BayPicture(dl, V((ia.X + ib.X) / 2 + 2, ia.Y), ib, PayloadBook.Outline(e.Side), false, true);
        float tx = p.X + 166, bx = q.X - 12, tw = bx - tx;
        Txt(dl, V(tx, p.Y + 9), White, $"{m.Name} Mission", 16);
        if (c != null) { string pay = "pays " + Money.Str(c.Reward); Txt(dl, V(bx - W(pay, 15), p.Y + 10), Good, pay, 15); }
        Txt(dl, V(tx, p.Y + 32), Grey, Fit($"{m.Client}. {m.Wares}", tw - 10, 13), 13);
        MassBar(dl, V(tx, p.Y + 52), Math.Min(tw, 320), e.Kg);
        string left = c == null ? "" : $"Contract taken, {Dur.Of(Math.Max(0, c.Deadline - Money.Now))} left";
        Txt(dl, V(tx, p.Y + 68), no.Length > 0 ? Warn : Pale2, Fit(no.Length > 0 ? no : $"To {m.Orbit}, set by itself. Out there it opens alone. {left}", tw, 12), 12);
    }
    private static readonly Col Pale2 = new(170, 196, 228, 255);

    private static string ForWhat(int k) => k switch { 0 => "Pad A", 1 => "Pad B", 2 => "the factory's next one", _ => _payPlace >= 0 ? $"place {_payPlace + 1} of the Gigabay" : "" };

    private static void PayloadPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (_payFor == 3 && (Starfactory.PlantOps.Works is not { } pw || _payPlace < 0 || pw.Berths[_payPlace].Length == 0)) _payFor = 0;
        Txt(dl, V(a.X, a.Y + 8), Grey, $"A ship V3 with big doors: up to {PayloadRoom.MaxKg / 1000:0} t, 9.9 m tall and 6.0 m wide. In orbit it opens, lets your payload go and backs off.", 13);
        // whom it is chosen for
        float x = a.X;
        Txt(dl, V(x, a.Y + 40), Dim, "CHOOSE FOR", 12);
        x += 86;
        foreach (int k in Starfactory.PlantOps.Works != null ? new[] { 0, 1, 2 } : new[] { 0, 1 })
        {
            string t = k == 2 ? "Factory order" : ForWhat(k); int q = k; float w = W(t, 12) + 20;
            Pick(dl, V(x, a.Y + 34), V(x + w, a.Y + 58), t, _payFor == k, () => _payFor = q);
            x += w + 6;
        }
        if (_payFor == 3) { string t = "Place " + (_payPlace + 1); float w = W(t, 12) + 20; Pick(dl, V(x, a.Y + 34), V(x + w, a.Y + 58), t, true, () => { }); }
        BigButton(dl, V(b.X - 200, a.Y + 28), V(b.X, a.Y + 62), "Build a new payload", !Busy, true, () => OpenPayloadEditor(""));

        float2 la = V(a.X, a.Y + 74), lb = V(b.X, b.Y - 64);
        const float RH = 96;
        var all = PayloadBook.All;
        var rides = RideBook.Installed ? RideBook.Open() : new();
        if (Money.On) foreach (Contract t in Contracts.Active.Where(t => t.Kind == Contracts.Ride && rides.All(q => q.c != t))) if (RideBook.Of(t.What) is { } gone) rides.Add((gone, t));          // out already in part
        var bigs = BigBook.Installed ? BigBook.Open() : new();
        if (Money.On) foreach (Contract t in Contracts.Active.Where(t => t.Kind == Contracts.Big && bigs.All(q => q.c != t))) if (BigBook.Of(t.What) is { } gone) bigs.Add((gone, t));          // out, and not open yet
        int waiting = Money.On && BigBook.Installed ? Contracts.Offers.Count(t => t.Kind == Contracts.Big) : 0;
        bool hintBig = bigs.Count == 0 && waiting > 0;
        int offered = Money.On && RideBook.Installed ? Contracts.Offers.Count(t => t.Kind == Contracts.Ride) : 0;
        bool hint = rides.Count == 0 && offered > 0;
        float total = (all.Count + 1 + rides.Count + bigs.Count) * RH + (MarsBook.Installed ? RH + 26 : 0) + (rides.Count > 0 ? 26 : hint ? 70 : 0) + (bigs.Count > 0 ? 26 : hintBig ? 70 : 0) + (rides.Count + bigs.Count > 0 || hint || hintBig || MarsBook.Installed ? 26 : 0);
        Wheel(ref _payScroll, la, lb, total);
        dl.PushClipRect(la, lb, true);
        float y = la.Y - _payScroll;
        void Row(PayloadBook.Entry? e)
        {
            float2 p = V(a.X, y), q = V(b.X - 12, y + RH - 8);
            y += RH;
            if (q.Y < la.Y || p.Y > lb.Y) return;
            string name = e?.Name ?? "";
            bool sel = Loads[_payFor] == name, inside = In(la, lb), over = inside && In(p, q);
            Rect(dl, p, q, sel ? new Col(78, 160, 255, 30) : over ? CardHi : Card);
            Hair(dl, p, q, sel ? Blue : Line);
            float2 ia = p + V(8, 6), ib = V(p.X + 150, q.Y - 6);
            BayPicture(dl, ia, V((ia.X + ib.X) / 2 - 2, ib.Y), PayloadBook.Outline(e?.Front ?? Array.Empty<int>()), true, e?.Good ?? true);
            BayPicture(dl, V((ia.X + ib.X) / 2 + 2, ia.Y), ib, PayloadBook.Outline(e?.Side ?? Array.Empty<int>()), false, e?.Good ?? true);
            float tx = p.X + 166, bx = q.X - 12;
            if (e == null)
            {
                Txt(dl, V(tx, p.Y + 14), White, "Empty bay", 16);
                Txt(dl, V(tx, p.Y + 38), Grey, "The ship flies, opens its doors and comes back. A good first test.", 13);
            }
            else
            {
                string drop = _payDrop == name && wall < _payDropUntil ? "Sure?" : "Delete";
                bool kit = MarsBook.Is(name);
                if (kit) SmallButton(dl, V(bx - 92, p.Y + 10), V(bx, p.Y + 34), "Its crates", !Busy, () => _cargoPay = false);
                else if (inside)
                {
                    SmallButton(dl, V(bx - 72, p.Y + 10), V(bx, p.Y + 34), drop, !Busy, () => { if (drop == "Sure?") { PayloadBook.Drop(name); for (int i = 0; i < Loads.Length; i++) if (Loads[i] == name) Loads[i] = ""; _payDrop = ""; } else { _payDrop = name; _payDropUntil = wall + 4; } });
                    SmallButton(dl, V(bx - 72, p.Y + 40), V(bx, p.Y + 64), "Edit", !Busy, () => OpenPayloadEditor(name));
                }
                float tw = bx - 90 - tx;
                Txt(dl, V(tx, p.Y + 9), White, Fit(e.Name, tw - 130, 16), 16);
                string price = Money.On ? Money.Str(e.Usd) : "";
                Txt(dl, V(bx - 90 - W(price, 14), p.Y + 11), White, price, 14);
                Txt(dl, V(tx, p.Y + 32), Grey, Fit(kit ? $"Beams, platform and four StarAnts, {e.Dry / 1000:0.0} t. In the crates: {LoadText(Cargo.Plan)}" : $"{e.Size}, {e.Parts} part{(e.Parts == 1 ? "" : "s")}, {e.Dry / 1000:0.0} t dry and {e.Prop / 1000:0.0} t of propellant", tw, 12), 12);
                MassBar(dl, V(tx, p.Y + 52), Math.Min(tw, 320), e.Kg);
                Txt(dl, V(tx, p.Y + 68), e.Good ? Good : Bad, Fit(kit ? "Lowers both crates to the ground, wherever it lands" : e.Good ? "Fits, and leaves through the doors" : e.Wrong, tw, 12), 12);
            }
            if (over && _clicked && _m.X < bx - 84 && (e == null || e.Good)) { Loads[_payFor] = name; _billAt = 0; }
        }
        void Title(string t) { Txt(dl, V(a.X, y + 7), Dim, t, 12); y += 26; }
        void Offered(int n)
        {
            Txt(dl, V(a.X, y + 11), Grey, $"{n} on offer. Take the contract and its mission is here to choose.", 13);
            if (y > la.Y - 4 && y + 36 < lb.Y) SmallButton(dl, V(b.X - 132, y + 5), V(b.X - 12, y + 31), "Contracts", true, () => _tab = 2);
            y += 44;
        }
        void Mission(string name, Action<float2, float2, bool> draw)
        {
            float2 p = V(a.X, y), q = V(b.X - 12, y + RH - 8); y += RH;
            if (q.Y < la.Y || p.Y > lb.Y) return;
            bool over = In(la, lb) && In(p, q), can = BigBook.WhyNot(name).Length == 0;
            draw(p, q, over && can);
            if (over && _clicked && can) { for (int i = 0; i < Loads.Length; i++) if (Loads[i] == name) Loads[i] = ""; Loads[_payFor] = name; _billAt = 0; }
        }
        if (hintBig || bigs.Count > 0) Title("BIG SATELLITES (EXPERIMENTAL): one craft that comes ready in the bay");
        if (hintBig) Offered(waiting);
        foreach (var (m, c) in bigs) Mission(m.Name, (p, q, o) => BigRow(dl, p, q, m, c, o));
        if (hint || rides.Count > 0) Title("RIDESHARE MISSIONS: other people's satellites, they pay by the kilo");
        if (hint) Offered(offered);
        foreach (var (r, c) in rides) Mission(r.Name, (p, q, o) => RideRow(dl, p, q, r, c, o));
        if (MarsBook.Installed)
        {
            Title("MARS (EXPERIMENTAL): it stays aboard, and the ship is a Martian one");
            Row(MarsBook.Entry(MarsBook.Name));
        }
        if (hint || hintBig || rides.Count + bigs.Count > 0 || MarsBook.Installed) Title("YOUR OWN PAYLOADS");
        Row(null);
        foreach (var e in all.ToList()) Row(e);
        dl.PopClipRect();
        Bar(dl, la, lb, total, _payScroll);
        if (all.Count == 0) Txt(dl, V(a.X + 4, Math.Min(y + 8, lb.Y - 18)), Dim, "No payload yet. Build one with any of KSA's parts, or load a vehicle you have saved and put it on the adapter.", 13);

        dl.AddLine(V(a.X, b.Y - 58), V(b.X, b.Y - 58), Line, 1);
        string load = Loads[_payFor];
        Txt(dl, V(a.X, b.Y - 38), White, Fit($"For {ForWhat(_payFor)}: {(load.Length == 0 ? "an empty bay" : load)}{(load.Length > 0 && Money.On ? RideBook.Of(load) is { } lr ? $", to {lr.Orbit}" : BigBook.Of(load) is { } lm ? $", to {lm.Orbit}" : ", " + Money.Str(LoadUsd(load)) : "")}", b.X - a.X - 260, 15), 15);
        if (_payFor == 3)
        {
            int at = _payPlace; double usd = LoadUsd(load);
            string no = load.Length == 0 ? "choose one" : WhyNotLoad(load) is { Length: > 0 } w ? w : Money.CanPay(usd) ? "" : "not enough money";
            BigButton(dl, V(b.X - 230, b.Y - 48), V(b.X, b.Y - 14), "Put it in the bay", no.Length == 0 && !Busy, true, () => PutInBay(at, load));
        }
        else BigButton(dl, V(b.X - 230, b.Y - 48), V(b.X, b.Y - 14), _payFor == 2 ? "Back to the factory" : "Back to the launch page", true, true, () =>
        {
            if (_payFor < 2)
            {
                if (Find(Choice[_payFor]) is not { Made.Upper: Fleet.Upper.Bay } && Find(BayStack) != null) Choose(_payFor, BayStack);
                _tab = 0; _billAt = 0;
            }
            else { _tab = GroundTab; Choose("F"); _gWorks = 0; }
        });
    }

    // ------------------------------------------------------------------ in the Gigabay
    /// <summary>What the ship V3 Cargo in a place (or being built for it) has in its bay; null: it is not one.</summary>
    private static string? InBay(string vehicle, Starfactory.PJob? job)
    {
        if (vehicle.Length == 0) return job != null ? BayJob(job) : null;
        return Fleet.In(vehicle).FirstOrDefault(c => c.Kind == Fleet.Upper.Bay)?.Payload;
    }
    private static string? BayJob(Starfactory.PJob j) => j.Extra.StartsWith("bay:", StringComparison.Ordinal) ? j.Extra[4..] : j.Build == BayStack ? "" : null;

    private static void BayBox(ImDrawListPtr dl, int at, string had, float x, float yy, float wd)
    {
        Txt(dl, V(x, yy + 2), Dim, "PAYLOAD BAY", 12);
        yy += 20;
        if (had.Length > 0)
        {
            float half = (wd - 8) / 2;
            yy = Lines(dl, V(x, yy), White, $"{had} is in its bay.", wd, 2) + 4;
            BigButton(dl, V(x, yy), V(x + half, yy + 34), "Take it out", !Busy, true, () => { if (Starfactory.LiftOps.TakeOut(at) is { Length: > 0 } no) Note(no); });
            BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Put another in", !Busy, false, () => OpenPayloads(3, at));
            if (Money.On) Lines(dl, V(x, yy + 40), Grey, RideBook.Is(had) ? "The payload lift takes the column out through the doors." : BigBook.Is(had) ? "The payload lift takes it out through the doors." : "The payload lift takes it out through the doors. Its price comes back.", wd, 2, 12);
            return;
        }
        BigButton(dl, V(x, yy), V(x + wd, yy + 34), "Put a payload in", !Busy, true, () => OpenPayloads(3, at));
        Lines(dl, V(x, yy + 40), Grey, "Its bay is empty. The payload lift brings it and puts it in through the doors.", wd, 2, 12);
    }

    private static void PutInBay(int place, string name)
    {
        if (Starfactory.PlantOps.Works is not { } w) return;
        string id = w.Berths[place], no = Starfactory.PlantOps.WhyNotFetch(place);
        double usd = LoadUsd(name);
        if (no.Length == 0) no = WhyNotLoad(name);
        if (no.Length == 0 && InBay(id, null) == null) no = "it has no payload bay";
        if (no.Length == 0 && !Money.CanPay(usd)) no = "not enough money";
        if (no.Length == 0) no = InBay(id, null) is { Length: > 0 } ? Starfactory.LiftOps.TakeOut(place, name) : Starfactory.LiftOps.PutIn(place, name);
        if (no.Length > 0) { Note(no); return; }
        Money.Pay(usd, $"{GroundOps.NameOf(id)}: {name}");
        MarsBook.Bought(GroundOps.NameOf(id), name);
        Loads[3] = "";
        _tab = GroundTab; Choose("F"); _gWorks = 3; _gPlace = place;
    }

    // ------------------------------------------------------------------ pictures
    /// <summary>0 to 110 t: what is used of what the ship can carry.</summary>
    private static void MassBar(ImDrawListPtr dl, float2 p, float w, double kg)
    {
        double f = kg / PayloadRoom.MaxKg;
        string t = $"{kg / 1000:0.0} of {PayloadRoom.MaxKg / 1000:0} t";
        float bw = w - W(t, 12) - 12;
        Rect(dl, V(p.X, p.Y + 5), V(p.X + bw, p.Y + 10), Line);
        Rect(dl, V(p.X, p.Y + 5), V(p.X + bw * (float)Math.Clamp(f, 0, 1), p.Y + 10), f > 1 ? Bad : f > 0.92 ? Warn : Blue);
        Txt(dl, V(p.X + bw + 12, p.Y), f > 1 ? Bad : White, t, 12);
    }

    /// <summary>The bay cut open with a payload's outline in it. front: seen through the doors, with their width; else from the side, the doors on the left.</summary>
    internal static void BayPicture(ImDrawListPtr dl, float2 a, float2 b, double[,]? shape, bool front, bool good)
    {
        const double lo = -4.75, hi = 6.6, r = 4.5;
        float s = (float)Math.Min((b.X - a.X) / (2 * r), (b.Y - a.Y) / (hi - lo)), cx = (a.X + b.X) / 2, cy = (a.Y + b.Y) / 2;
        float X(double m) => cx + (float)m * s;
        float Y(double h) => cy - (float)(h - (lo + hi) / 2) * s;
        var air = new Col(255, 255, 255, 14); var wall = new Col(170, 178, 188, 255); var way = new Col(78, 160, 255, 26);
        const int n = PayloadRoom.N;
        double dh = (V3CargoGeo.Roof - V3CargoGeo.Deck) / n;
        for (int i = 0; i < n; i++)
        {
            double h0 = V3CargoGeo.Deck + dh * i, h1 = h0 + dh, m = h0 + dh / 2, rad = PayloadRoom.Radius(m);
            Rect(dl, V(X(-rad), Y(h1)), V(X(rad), Y(h0)), air);
            if (front && m > V3CargoGeo.DoorLow && m < V3CargoGeo.DoorTop) { double hw = PayloadRoom.Half(m); Rect(dl, V(X(-hw), Y(h1)), V(X(hw), Y(h0)), way); }
            if (shape != null && !double.IsNaN(shape[i, 0]))
            {
                double l = Math.Max(shape[i, 0], -r), g = Math.Min(shape[i, 1], r);
                Rect(dl, V(X(l), Y(h1) - 0.5f), V(Math.Max(X(g), X(l) + 1), Y(h0)), good ? new Col(150, 200, 255, 235) : new Col(244, 150, 120, 235));
                double lim = front ? PayloadRoom.Half(m) : rad;
                if (g > lim) Rect(dl, V(X(Math.Max(lim, l)), Y(h1) - 0.5f), V(X(g), Y(h0)), Bad);
                if (l < -lim) Rect(dl, V(X(l), Y(h1) - 0.5f), V(X(Math.Min(-lim, g)), Y(h0)), Bad);
            }
            foreach (int k in new[] { -1, 1 })
            {
                bool door = !front && k < 0 && m > V3CargoGeo.DoorLow && m < V3CargoGeo.DoorTop;
                if (!door || i % 4 < 2) dl.AddLine(V(X(k * rad), Y(h0)), V(X(k * PayloadRoom.Radius(h1)), Y(h1)), door ? Blue : wall, 1.4f);
            }
        }
        double rd = PayloadRoom.Radius(V3CargoGeo.Deck), rt = PayloadRoom.Radius(V3CargoGeo.Roof);
        dl.AddLine(V(X(-rd), Y(V3CargoGeo.Deck)), V(X(rd), Y(V3CargoGeo.Deck)), wall, 1.4f);
        dl.AddLine(V(X(-rt), Y(V3CargoGeo.Roof)), V(X(rt), Y(V3CargoGeo.Roof)), wall, 1.4f);
        // the adapter
        dl.AddQuadFilled(V(X(-0.9), Y(V3CargoGeo.NodeX)), V(X(0.9), Y(V3CargoGeo.NodeX)), V(X(1.3), Y(V3CargoGeo.Deck)), V(X(-1.3), Y(V3CargoGeo.Deck)), new Col(120, 128, 138, 255));
    }

    // ------------------------------------------------------------------ the builder
    /// <summary>BUILD PAYLOAD: KSA's own editor with this ship's bay in it, its doors open, and the payload if it has one already.</summary>
    private static void OpenPayloadEditor(string name)
    {
        if (Busy || Program.IsEditorOpen) return;
        try
        {
            PartTree? tree = LoadBuild(BayCraft, 0);
            if (tree == null) { _status = $"'{BayCraft}' did not load (see the log)."; Money.Say(_status, false); return; }
            if (name.Length > 0 && PayloadBook.Into(tree, name, false) is { Length: > 0 } no) { Money.Say($"{name}: {no}.", false); return; }
            _flownBefore = Program.ControlledVehicle;
            _speedBefore = Math.Min(1, Universe.GetSimulationSpeed());
            Program.Editor = new VehicleEditor(Program.ControlledVehicle, newVehicle: true);
            Program.ControlledVehicle = null;
            Program.EditorFlag = true;
            Program.Editor.EditingSpace.Id = "Payload bay";
            Program.Editor.LoadVehicle(tree);
            _editorWas = _editorOurs = true;
            PayloadEditor.Begin(name.Length > 0 ? name : PayloadBook.NextName());
            Log.Info($"payload editor: {(name.Length > 0 ? $"'{name}'" : "a new one")}, for {ForWhat(_payFor)}");
        }
        catch (Exception ex) { _status = $"The editor did not open ({ex.Message})."; Log.Error("payload editor: opening", ex); }
    }

    internal static void PayloadEditorForTest() => OpenPayloadEditor("");
    /// <summary>The whole way through MISSIONS for LegTestPayload: 0 what flies, 1 its payload, 2 START.</summary>
    internal static string MissionForTest(int step, string name)
    {
        switch (step)
        {
            case 0: Scan(); Visible = true; _mini = false; _tab = 0; Choose(0, BayStack); Choose(1, ""); return $"chosen '{Choice[0]}'";
            case 1: OpenPayloads(0); return $"{PayloadBook.All.Count} payload(s) in the list";
            case 2: Loads[0] = name; _billAt = 0; Visible = true; _tab = 0; return $"payload '{LoadOn(0)}'";
            case 3: Start(); return $"started, busy {Busy}, '{_status}'";
            default: return $"busy {Busy}, '{_status}', {Money.Str(Money.S.Usd)}; {string.Join("; ", Fleet.Crafts.Where(c => c.Payload.Length > 0).Select(c => $"{c.Name} {c.Kind} {c.State} '{c.Vehicle}' carries {c.Payload}"))}";
        }
    }

    /// <summary>KSA stops the clock for its editor and leaves it stopped when nothing is launched: after ours it goes on as it was.</summary>
    private static double _speedBefore = double.NaN;

    private const float EdW = 392;
    private static float _edScroll;
    private static float2 _edOff;
    private static bool _edDrag;

    /// <summary>Our window in the editor, beside KSA's list of parts: its right side is taken by the stages and LAUNCH.</summary>
    /// <summary>The rest of our menus sleeps while KSA's editor is open.</summary>
    internal static void DrawInEditor()
    {
        if (Program.MainViewport is not IGameViewport vp) return;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { PayloadWindow(vp); }
        catch (Exception ex) { if (_edBad++ < 5) Log.Error("payload window", ex); }
        finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
    }
    private static int _edBad;

    private static void PayloadWindow(IGameViewport vp)
    {
        PayloadEditor.Frame();
        if (!PayloadEditor.Shows) return;
        PayloadEditor.Look();
        bool ours = PayloadEditor.Session;
        float h = PayloadEditor.List ? 640 : ours ? 640 : 430;
        float2 size = V(EdW, Math.Min(h, vp.Size.Y - 40)), a = vp.Position + V(446f * ImGuiHelper.InterfaceScale, vp.Size.Y - size.Y - 20f * ImGuiHelper.InterfaceScale) + _edOff;
        a = V(Math.Clamp(a.X, vp.Position.X, vp.Position.X + vp.Size.X - EdW), Math.Clamp(a.Y, vp.Position.Y, vp.Position.Y + vp.Size.Y - 60));
        PayloadEditor.Overlay(vp);
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(size + V(1, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_payload_editor", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try
        {
            _m = ImGui.GetIO().MousePos;
            _hover = ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows);
            _clicked = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            EditorPanel(ImGui.GetWindowDrawList(), a, a + size, ours);
        }
        finally { ImGui.End(); }
    }

    private static void EditorPanel(ImDrawListPtr dl, float2 a, float2 b, bool ours)
    {
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        float x = a.X + 16, w = b.X - a.X - 32, y = a.Y + 12;
        Txt(dl, V(x, y), White, "PAYLOAD BAY", 18);
        Txt(dl, V(x + W("PAYLOAD BAY", 18) + 12, y + 5), Grey, "Ship V3 Cargo", 13);
        if (_clicked && In(a, V(b.X, a.Y + 36))) _edDrag = true;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _edDrag = false;
        if (_edDrag) _edOff += ImGui.GetIO().MouseDelta;
        y += 32;
        var s = PayloadEditor.State;
        if (PayloadEditor.List) { SavedList(dl, V(x, y), V(x + w, b.Y - 14)); return; }

        if (ours)
        {
            Txt(dl, V(x, y + 4), Dim, "NAME", 12);
            ImGui.SetCursorScreenPos(V(x + 48, y));
            ImGui.PushItemWidth(w - 48);
            ImGui.InputText("##kjpayname", PayloadEditor.NameBuf);
            PayloadEditor.Typing = ImGui.IsItemActive();
            ImGui.PopItemWidth();
            y += 34;
        }
        // the bay cut open, from the front and from the side
        float ph = ours ? 210 : 170;
        float2 m = V(x + w / 2, y);
        Rect(dl, V(x, y), V(x + w, y + ph), new Col(0, 0, 0, 70));
        BayPicture(dl, V(x + 4, y + 18), V(m.X - 4, y + ph - 4), s.Room?.Front, true, s.Fits);
        BayPicture(dl, V(m.X + 4, y + 18), V(x + w - 4, y + ph - 4), s.Room?.Side, false, s.Fits);
        Txt(dl, V(x + 8, y + 4), Dim, "THROUGH THE DOORS", 12); Txt(dl, V(m.X + 8, y + 4), Dim, "FROM THE SIDE", 12);
        y += ph + 8;
        if (!s.Any)
        {
            y = Lines(dl, V(x, y), White, "The bay is empty.", w, 1, 15);
            y = Lines(dl, V(x, y + 2), Grey, "Take a part from KSA's list and join it to the adapter at the foot of the bay, or load something you have saved.", w, 3, 13) + 4;
        }
        else
        {
            MassBar(dl, V(x, y), w, s.Mass.Kg);
            y += 20;
            Txt(dl, V(x, y), Grey, $"{s.Room!.Height:0.0} m tall, {s.Room.Width:0.0} m wide, {s.Room.Depth:0.0} m deep", 13);
            y += 20;
            string v = s.Verdict.Length > 0 ? s.Verdict : s.Room.Left < PayloadRoom.Snug ? $"It fits, by {s.Room.Left * 100:0} cm: very tight" : $"It fits, with {s.Room.Left:0.0} m to spare";
            y = Lines(dl, V(x, y), s.Verdict.Length > 0 ? Bad : s.Room.Left < PayloadRoom.Snug ? Warn : Good, v, w, 2, 14) + 2;
            foreach (var (t, bad) in s.Notes.Take(ours ? 4 : 2)) { dl.AddCircleFilled(V(x + 4, y + 8), 3, bad ? Warn : Dim, 12); y = Lines(dl, V(x + 14, y), bad ? Warn : Grey, t, w - 14, 2, 12); }
            if (ours && Money.On)
            {
                y += 4;
                float2 ca = V(x, y), cb = V(x + w, y + 20);
                Txt(dl, ca, Grey, "Cost", 13); string usd = Money.Str(s.Bill.Usd); Txt(dl, V(x + w - W(usd, 15), y - 1), White, usd, 15);
                y += 18;
                foreach (var (what, u) in s.Bill.Lines()) { Txt(dl, V(x + 10, y), Dim, what, 12); string t = Money.Str(u); Txt(dl, V(x + w - W(t, 12), y), Grey, t, 12); y += 15; }
            }
        }
        // what can be done
        void Three(float ty)
        {
            float t = (w - 16) / 3;
            SmallButton(dl, V(x, ty), V(x + t, ty + 26), s.DoorsOpen ? "Shut the doors" : "Open the doors", true, PayloadEditor.Doors);
            SmallButton(dl, V(x + t + 8, ty), V(x + 2 * t + 8, ty + 26), "Turn it 90 deg", s.Any, PayloadEditor.Turn);
            SmallButton(dl, V(x + 2 * t + 16, ty), V(x + w, ty + 26), PayloadEditor.Limits ? "Hide limits" : "Show limits", true, () => PayloadEditor.Limits = !PayloadEditor.Limits);
        }
        float half = (w - 8) / 2, by = b.Y - (ours ? 122 : 46);
        if (!ours)
        {
            Three(by + 3);
            return;
        }
        if (PayloadEditor.Said.Length > 0) Txt(dl, V(x, by - 20), PayloadEditor.SaidBad ? Warn : Good, Fit(PayloadEditor.Said, w, 12), 12);
        Three(by);
        by += 32;
        if (s.Loose && !s.Any) SmallButton(dl, V(x, by), V(x + half, by + 26), "Put it on the adapter", true, PayloadEditor.PutOn);
        else SmallButton(dl, V(x, by), V(x + half, by + 26), "Load a saved build", true, () => { PayloadEditor.List = true; _edScroll = 0; });
        SmallButton(dl, V(x + half + 8, by), V(x + w, by + 26), "Leave", true, PayloadEditor.Leave);
        by += 34;
        BigButton(dl, V(x, by), V(x + half, by + 36), "Save", s.Any, false, () => PayloadEditor.Save(out _));
        string use = _payFor switch { 0 => "Save, for Pad A", 1 => "Save, for Pad B", 2 => "Save, for the factory", _ => "Save and choose" };
        BigButton(dl, V(x + half + 8, by), V(x + w, by + 36), use, s.Any && s.Fits, true, () =>
        {
            if (!PayloadEditor.Save(out PayloadBook.Entry? e) || e == null) return;
            Loads[_payFor] = e.Name;
            if (_payFor < 2 && Find(BayStack) != null) Choose(_payFor, BayStack);
            _billAt = 0;
            PayloadEditor.Leave();
        });
    }

    private static void SavedList(ImDrawListPtr dl, float2 a, float2 b)
    {
        Txt(dl, V(a.X, a.Y + 4), Grey, "Your saved vehicles. One click puts it in the bay.", 13);
        SmallButton(dl, V(b.X - 62, a.Y), V(b.X, a.Y + 25), "Back", true, () => PayloadEditor.List = false);
        float2 la = V(a.X, a.Y + 36), lb = b;
        var all = PayloadEditor.Saved();
        float total = all.Count * 30;
        Wheel(ref _edScroll, la, lb, total);
        dl.PushClipRect(la, lb, true);
        for (int i = 0; i < all.Count; i++)
        {
            float2 p = V(la.X, la.Y + i * 30 - _edScroll), q = V(lb.X - 10, p.Y + 28);
            if (q.Y < la.Y || p.Y > lb.Y) continue;
            bool over = In(p, q) && In(la, lb);
            Rect(dl, p, q, over ? CardHi : Card);
            Txt(dl, p + V(10, 6), all[i].mine ? White : new Col(214, 218, 223, 255), Fit(all[i].name, q.X - p.X - 90, 13), 13);
            if (all[i].mine) Txt(dl, V(q.X - 10 - W("payload", 12), p.Y + 7), Blue, "payload", 12);
            if (over && _clicked) { PayloadEditor.LoadIn(all[i].name); PayloadEditor.List = false; }
        }
        dl.PopClipRect();
        Bar(dl, la, lb, total, _edScroll);
    }
}
