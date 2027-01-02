using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using GameHud = KittenJeb.Game.Base.GameHud;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Cargo = KittenJeb.Game.Econ.Cargo;
using Craft = KittenJeb.Game.Econ.Craft;

namespace KittenJeb.Game;

/// <summary>The GROUND page (user 12-26: "un boton tipo Manage SPMT ... un juego dentro de otro con ese menu"): Starbase from above with its transporters and stands,
/// what each tower holds and what can be done with it, and what is rolled out of the factory.</summary>
internal static partial class MissionMenu
{
    internal const int GroundTab = 5;
    /// <summary>What is chosen: P0 / P1 a tower, F the factory, S3 a stand, R1 a transporter.</summary>
    private static string _gSel = "";
    private static int _gView, _gBuild, _gSats, _gWorks;
    private static string _gNote = "";
    private static double _gNoteAt;
    private static readonly Col ShipCol = new(120, 190, 255, 255), BoostCol = new(250, 176, 84, 255), YouCol = new(255, 214, 64, 255), Dark = new(9, 11, 14, 225);

    private static void Note(string s) { if (s.Length == 0) return; _gNote = char.ToUpperInvariant(s[0]) + s[1..] + (s.EndsWith('.') ? "" : "."); _gNoteAt = Environment.TickCount64 / 1000.0 + 8; }
    private static Stand? SelStand(GroundYard y) => _gSel.StartsWith('S') && int.TryParse(_gSel[1..], out int i) ? y.Get(i) : null;
    private static Rig? SelRig(GroundYard y) => _gSel.StartsWith('R') && int.TryParse(_gSel[1..], out int i) ? y.Rigs.Find(r => r.Id == i) : null;

    /// <summary>Chosen, and the map goes where it is.</summary>
    private static void Choose(string sel, double? e = null)
    {
        _gSel = sel;
        if (sel.StartsWith('P')) _gView = 0; else if (e < -6000) _gView = 3; else if (sel == "F") _gView = 1; else if (e < -2700) _gView = 1; else if (e > -200) _gView = 0;
    }

    /// <summary>Where the pilot's vehicle is, null: not at Starbase.</summary>
    private static Pt? Here() => Program.ControlledVehicle is { IsDisposed: false } v ? GroundSite.Where(v) : null;

    // the map's pictures, by tools/starfactory/mapshot.py: west, east, south, north (m)
    private static readonly (string pic, double e0, double e1, double n0, double n1)[] Views =
        { ("gm_site", -130, 410, -165, 195), ("gm_factory", -3180, -2790, -1425, -1165), ("gm_road", -3250, 550, -1950, 583.33), ("gm_massey", MasseyAt.E0 - 330, MasseyAt.E0 + 330, MasseyAt.N0 - 170, MasseyAt.N0 + 270) };
    private static bool HasMassey => StarbasePad.Masseys;

    private static void GroundPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        if (GroundOps.Yard is not { } y)
        {
            Txt(dl, V(a.X, a.Y + 24), Warn, StarbasePad.PadCount < 2 ? "Starbase is not at its real place: turn it on in the KittenJeb window (STARSHIP tab) and restart the game." : "The ground crew is not there yet: go near Starbase once, so that the launch site is drawn.", 14);
            return;
        }
        Pt? you = Here();
        if (_gSel.Length == 0 || _gSel[0] == 'S' && SelStand(y) == null || _gSel[0] == 'R' && SelRig(y) == null)
            Choose(you is { } h && (h - new Pt(365.99, -96.92)).Len < 90 ? "P1" : "P0");
        const float mw = 750, mh = 500;
        // which map
        float x = a.X;
        foreach (var (t, v, w) in new[] { ("Launch site", 0, 120), ("Factory", 1, 100), ("Massey's", 3, 100) }) { int q = v; if (v == 3 && !HasMassey) continue; Chip(dl, V(x, a.Y + 12), V(x + w, a.Y + 42), t, _gView == v, () => _gView = q); x += w + 8; }
        if (you == null) Txt(dl, V(x + 10, a.Y + 20), Grey, Fit(Program.ControlledVehicle is { } far ? $"You fly {far.Id}, away from Starbase" : "", 300, 13), 13);
        BigButton(dl, V(a.X + mw - 190, a.Y + 12), V(a.X + mw, a.Y + 42), "See it from above", GroundCam.WhyNot.Length == 0, false, () => { GroundCam.Open(_gView == 3 ? MasseyAt.E0 - 40 : _gView == 1 ? -2985 : 120, _gView == 3 ? MasseyAt.N0 - 20 : _gView == 1 ? -1340 : 20); _mini = true; });
        float2 ma = V(a.X, a.Y + 52), mb = ma + V(mw, mh);
        BigMap(dl, ma, mb, y, you);
        // what goes on, or what to do now
        float yy = mb.Y + 10;
        bool note = _gNote.Length > 0 && Environment.TickCount64 / 1000.0 < _gNoteAt;
        string say = note ? _gNote : Busy ? "Now: " + Todo.Peek().what : _status.Length > 0 && !_status.StartsWith("Ready", StringComparison.Ordinal) ? _status
: Goes(y) is var (gs, gr) && (gs != null || gr != null) ? (gs != null ? GroundOps.WhyNotMove(gs) : gr!.Job != null ? "it is at work" : "") is { Length: > 0 } stay ? Cap(stay) + "."
                : gs is { ForTest: true } ? "This stand only goes between Massey's and the Gigabay: use the buttons on the right."
                : $"Click a blue place on the map to send {(gs == null ? gr!.Name : gs.Load.Length > 0 ? GroundOps.NameOf(gs.Load) : gs.Name)} there. More places: {(_gView == 0 ? "Factory" : "Launch site")}, above the map." : "Click a tower, a vehicle, a stand or a transporter on the map.";
        Rect(dl, V(a.X, yy), V(a.X + mw, yy + 30), Card);
        Txt(dl, V(a.X + 12, yy + 8), note || Busy ? White : Grey, Fit(say, mw - 24, 13), 13);
        // the transporters
        yy += 38;
        float cw = (mw - 8 * (y.Rigs.Count - 1)) / Math.Max(1, y.Rigs.Count);
        for (int i = 0; i < y.Rigs.Count; i++)
        {
            Rig r = y.Rigs[i];
            float2 p = V(a.X + i * (cw + 8), yy), q = p + V(cw, 26);
            Hair(dl, p, q, _gSel == "R" + r.Id ? Blue : In(p, q) ? White : Line);
            Txt(dl, p + V(10, 6), White, r.Name, 12);
            Txt(dl, p + V(66, 6), Grey, Fit(RigSays(r, y), cw - 76, 12), 12);
            if (Hit(p, q)) Choose("R" + r.Id, r.E);
        }
        yy += 34;
        Txt(dl, V(a.X, yy + 4), Grey, "Transporter speed", 12);
        x = a.X + 136;
        foreach (int k in new[] { 1, 3, 10 }) { int q = k; Pick(dl, V(x, yy), V(x + 34, yy + 22), "x" + k, y.Pace == k, () => y.Pace = q); x += 38; }
        Txt(dl, V(x + 26, yy + 4), Grey, "What the arms lower goes to", 12);
        x += 26 + W("What the arms lower goes to", 12) + 12;
        foreach (var (k, t) in new[] { ("yard", "the yard"), ("factory", "the factory"), ("", "stays") }) { string q = k; float w = W(t, 12) + 16; Pick(dl, V(x, yy), V(x + w, yy + 22), t, GroundOps.S.Then == k, () => GroundOps.S.Then = q); x += w + 4; }
        // right: what is chosen
        float2 ra = V(a.X + mw + 24, a.Y + 12), rb = V(b.X, b.Y - 12);
        x = ra.X;
        foreach (var (t, id, w) in new[] { ("Pad A", "P0", 104), ("Pad B", "P1", 104), (Starfactory.PlantOps.Works != null ? "Factory" : "Roll out", "F", 126) }) { string q = id; Chip(dl, V(x, ra.Y), V(x + w, ra.Y + 30), t, _gSel == id, () => Choose(q)); x += w + 8; }
        ra.Y += 40;
        Rect(dl, ra, rb, new Col(255, 255, 255, 6));
        Hair(dl, ra, rb, Line);
        if (_gSel == "F") Factory(dl, ra, rb);
        else if (SelStand(y) is { } st) StandBox(dl, st, ra, rb, y);
        else if (SelRig(y) is { } rg) RigBox(dl, rg, ra, rb, y);
        else PadBox(dl, _gSel == "P1" ? 1 : 0, ra, rb, y);
    }

    private static string RigSays(Rig r, GroundYard y) => r.Manual ? "driven by you" : r.Job != null ? r.Say : r.Stand >= 0 ? $"carries {y.Get(r.Stand)?.Name}" : "free";

    private static void Chip(ImDrawListPtr dl, float2 a, float2 b, string t, bool on, Action act)
    {
        if (on) Rect(dl, a, b, new Col(78, 160, 255, 46)); else if (In(a, b)) Rect(dl, a, b, CardHi);
        Hair(dl, a, b, on ? Blue : In(a, b) ? White : LineHi);
        Txt(dl, V((a.X + b.X - W(t, 14)) / 2, a.Y + 7), on ? White : Grey, t, 14);
        if (Hit(a, b)) act();
    }

    // ------------------------------------------------------------------ names on a picture: none over another
    private static readonly List<(float2 a, float2 b)> _tags = new();

    /// <summary>A name beside a point (r: how far off it), where there is room. Gives its box.</summary>
    private static (float2 a, float2 b) Tag(ImDrawListPtr dl, float2 c, float r, string t, Col side, Col ink, Col back, float size, float2 lo, float2 hi)
    {
        float w = W(t, size) + 16, h = size + 8;
        float2 best = default;
        bool ok = false;
        foreach (float far in new[] { 1f, 1.9f, 3f, 4.4f })
        {
            float q = r + (far - 1) * h;
            foreach (float2 p in new[] { V(c.X - w / 2, c.Y - q - h), V(c.X - w / 2, c.Y + q), V(c.X + q, c.Y - h / 2), V(c.X - q - w, c.Y - h / 2) })
            {
                float2 e = p + V(w, h);
                if (p.X < lo.X || p.Y < lo.Y || e.X > hi.X || e.Y > hi.Y || _tags.Exists(o => p.X < o.b.X + 2 && e.X > o.a.X - 2 && p.Y < o.b.Y + 2 && e.Y > o.a.Y - 2)) continue;
                best = p; ok = true;
                break;
            }
            if (ok) break;
        }
        if (!ok) best = V(Math.Clamp(c.X - w / 2, lo.X, Math.Max(lo.X, hi.X - w)), Math.Clamp(c.Y - r - h, lo.Y, Math.Max(lo.Y, hi.Y - h)));
        float2 z = best + V(w, h), at = V(Math.Clamp(c.X, best.X, z.X), Math.Clamp(c.Y, best.Y, z.Y));
        if (Math.Abs(at.X - c.X) + Math.Abs(at.Y - c.Y) > r + 6) dl.AddLine(at, c, side, 1);
        Rect(dl, best, z, back);
        Rect(dl, best, V(best.X + 3, z.Y), side);
        Txt(dl, best + V(9, 3), ink, t, size);
        _tags.Add((best, z));
        return (best, z);
    }

    private static void Turned(ImDrawListPtr dl, string pic, float2 c, double h, float half, byte alpha = 255)
    {
        float2 f = V((float)Math.Cos(h), -(float)Math.Sin(h)) * half, l = V(f.Y, -f.X);
        GameHud.Quad(dl, "gm_" + pic, c - f + l, c + f + l, c + f - l, c - f - l, alpha);
    }

    // ------------------------------------------------------------------ the map
    private static void BigMap(ImDrawListPtr dl, float2 a, float2 b, GroundYard y, Pt? you)
    {
        var (pic, e0, e1, n0, n1) = Views[_gView];
        Rect(dl, a, b, new Col(62, 64, 52, 255));
        GameHud.Picture(dl, pic, a, b, V(0, 0), V(1, 1), 255);
        float k = (b.X - a.X) / (float)(e1 - e0);
        float2 At(Pt p) => V(a.X + (float)(p.E - e0) * k, b.Y - (float)(p.N - n0) * k);
        bool Inside(float2 c, float m = 0) => c.X > a.X - m && c.X < b.X + m && c.Y > a.Y - m && c.Y < b.Y + m;
        _tags.Clear();
        float2 lo = a + V(6, 6), hi = b - V(6, 6), ia = V(a.X + 8, b.Y - 134), ib = ia + V(190, 126);
        _tags.Add((ia, ib));                                 // the small map, the compass, the pilot's pin
        _tags.Add((V(b.X - 40, a.Y), V(b.X, a.Y + 48)));
        if (you is { } pin && Inside(At(pin))) _tags.Add((At(pin) + V(-10, -31), At(pin) + V(10, 2)));
        float big = _gView is 0 or 3 ? 1.4f : 1.15f;                  // a little larger than they are, to be seen
        string? want = null;
        double wantE = 0;
        void Take(string id, double e, bool over) { if (over && _clicked) { want = id; wantE = e; } }
        dl.PushClipRect(a, b, true);
        void Word(double e, double n, string t) { float2 p = At(new Pt(e, n)) - V(W(t, 12) / 2, 6); if (_gView == 3) Rect(dl, p - V(4, 2), p + V(W(t, 12) + 4, 15), new Col(9, 11, 14, 130)); Txt(dl, p + V(1, 1), new Col(0, 0, 0, 200), t, 12); Txt(dl, p, White, t, 12); }
        if (_gView == 0) { Word(268, 86, "TANK FARM"); Word(-84, 118, "< TO THE FACTORY"); } else if (_gView == 1) Word(-2888, -1322, "TO THE PADS >"); else { Word(MasseyAt.E0 + 95, MasseyAt.N0 + 252, "TO THE FACTORY ^"); Word(MasseyAt.Mount.E + 6, MasseyAt.Mount.N - 34, "FLAME TRENCH"); Word(MasseyAt.E0 + 62, MasseyAt.N0 + 78, "TANK FARM"); }
        var (sel, alone) = Goes(y);
        // the ways they go
        foreach (Rig r in y.Rigs)
            if (r.Job is { Path: { } path } j)
                for (int i = (int)j.S; i < path.Count - 1; i += 5) dl.AddLine(At(path[i]), At(path[Math.Min(path.Count - 1, i + 3)]), Blue, 3);
        // where the chosen stand can go
        if (sel != null && GroundOps.WhyNotMove(sel).Length == 0 || alone is { Job: null, Manual: false })
            foreach (Spot s in GroundOps.Net!.Spots)
            {
                float2 c = At(s.At), h = V(8.5f, 8.5f) * k;
                if (!Inside(c) || !y.FreeSpot(s, alone ?? y.Carrier(sel!) ?? y.Doing(sel!) ?? y.Under(sel!)) || (s.At - (alone?.At ?? sel!.At)).Len < 1 || alone == null && GroundYard.WrongPlace(sel!, s).Length > 0) continue;
                bool over = In(c - h, c + h) && In(a, b);
                Rect(dl, c - h, c + h, new Col(78, 160, 255, (byte)(over ? 170 : 90)));
                Hair(dl, c - h, c + h, over ? White : Blue);
                _tags.Add((c - h, c + h));
                if (over) Tag(dl, c, 9.5f * k, y.PlaceName(s.Id), Blue, White, Dark, 13, lo, hi);
                if (over && _clicked)
                {
                    SendTo(y, sel, alone, s);
                    _clicked = false;
                }
            }
        // things, then their names
        foreach (Rig r in y.Rigs) { float2 c = At(r.At); if (Inside(c, 30)) Turned(dl, "spmt", c, r.H, 15 * k * big); }
        foreach (Stand s in y.Stands)
        {
            float2 c = At(s.At);
            if (!Inside(c, 30)) continue;
            Turned(dl, s.Kind switch { StandKind.Low => "low", StandKind.Tall => "tall", StandKind.Fire => "fire", StandKind.ShipCryo => "scryo", StandKind.BoostCryo => "bcryo", _ => "boost" }, c, s.H, 15 * k * big);
            if (s.Load.Length > 0) Turned(dl, s.ForShip ? "ship" : "booster", c, s.H + s.Turn, 15 * k * big);
        }
        void Ring(float2 c, float r, Col col) => dl.AddCircle(c, r, col, 40, 2);
        if (_gView == 0)
            for (int p = 0; p < 2; p++)
            {
                Pt m = p == 0 ? new(0, 0) : new(365.99, -96.92);
                double turn = p == 0 ? -2.178944313 : -1.015009083;
                GroundOps.Pad on = GroundOps.Look(p);
                float2 c = At(m);
                float r = 17 * k;
                string ship = on.Ship.Length > 0 ? GroundOps.OneName(on.Ship, false) : "", boost = on.Booster.Length > 0 ? GroundOps.OneName(on.Booster, true) : "";
                if (boost.Length > 0) Turned(dl, "booster", c, turn, 15 * k * big);
                if (ship.Length > 0) Turned(dl, "ship", c, turn, 15 * k * big);
                string has = ship.Length > 0 && boost.Length > 0 ? $"{ship} + {boost}" : ship + boost;
                var t = Tag(dl, c, r + 3, GroundOps.PadName(p).ToUpperInvariant() + (has.Length > 0 ? "  " + has : "  empty"), _gSel == "P" + p ? White : Blue, White, _gSel == "P" + p ? new Col(28, 74, 128, 240) : Dark, 15, lo, hi);
                bool over = In(a, b) && (In(c - V(r, r), c + V(r, r)) || In(t.a, t.b));
                if (over || _gSel == "P" + p) Ring(c, r, over ? White : Blue);
                Take("P" + p, m.E, over && !In(ia, ib));
            }
        foreach (Stand s in y.Stands)
        {
            float2 c = At(s.At);
            if (!Inside(c)) continue;
            string id = "S" + s.Id;
            float r = 12 * k;
            Col col = s.ForShip ? ShipCol : BoostCol;
            bool full = s.Load.Length > 0;
            var t = Tag(dl, c, r + 2, full ? GroundOps.NameOf(s.Load) : s.Name, col, full ? White : new Col(200, 206, 214, 255), _gSel == id ? new Col(28, 74, 128, 240) : Dark, full ? 14 : 12, lo, hi);
            bool over = In(a, b) && (In(c - V(r, r), c + V(r, r)) || In(t.a, t.b)) && !In(ia, ib);
            if (over || _gSel == id) Ring(c, r, over ? White : Blue);
            Take(id, s.E, over);
        }
        foreach (Rig r in y.Rigs)
        {
            float2 c = At(r.At);
            if (!Inside(c)) continue;
            string id = "R" + r.Id;
            var t = Tag(dl, c, 10 * k + 2, r.Name, White, White, _gSel == id ? new Col(28, 74, 128, 240) : Dark, 12, lo, hi);
            bool over = In(t.a, t.b);
            if (over || _gSel == id) Ring(c, 12 * k, over ? White : Blue);
            Take(id, r.E, over);
        }
        // the pilot
        if (you is { } me)
        {
            float2 c = At(me);
            bool inn = Inside(c);
            if (inn) Pin(dl, c);
            else c = V(Math.Clamp(c.X, a.X + 80, b.X - 130), Math.Clamp(c.Y, a.Y + 40, b.Y - 40));
            Tag(dl, c, inn ? 28 : 4, inn ? "YOU ARE HERE" : "YOU ARE THIS WAY", YouCol, new Col(20, 18, 6, 255), YouCol, 13, lo, hi);
        }
        // the whole of it, small
        var (rp, re0, re1, rn0, rn1) = Views[2];
        GameHud.Picture(dl, rp, ia, ib, V(0, 0), V(1, 1), 255);
        float kr = (ib.X - ia.X) / (float)(re1 - re0);
        float2 Rt(Pt p) => V(ia.X + (float)(p.E - re0) * kr, ib.Y - (float)(p.N - rn0) * kr);
        Rect(dl, ia, ib, new Col(9, 11, 14, 90));
        foreach (Pt[] line in GroundOps.Net!.Ways) for (int i = 0; i < line.Length - 1; i += 24) dl.AddLine(Rt(line[i]), Rt(line[Math.Min(line.Length - 1, i + 24)]), new Col(235, 238, 242, 170), 2);
        Hair(dl, ia, ib, LineHi);
        for (int v = 0; v < 2; v++)
        {
            var q = Views[v];
            float2 c = Rt(new Pt((q.e0 + q.e1) / 2, (q.n0 + q.n1) / 2)), h = V(17, 13);
            Hair(dl, c - h, c + h, _gView == v ? Blue : White);
            string t = v == 0 ? "PADS" : "FACTORY";
            Txt(dl, V(Math.Clamp(c.X - W(t, 12) / 2, ia.X + 4, ib.X - W(t, 12) - 4), c.Y + 15), _gView == v ? White : new Col(200, 206, 214, 255), t, 12);
            if (In(ia, ib) && Hit(c - V(26, 18), c + V(26, 32))) _gView = v;
        }
        if (HasMassey)                                       // seven kilometres off the small map's corner
        {
            float2 p = V(ia.X + 68, ib.Y - 22), q = p + V(W("< MASSEY'S", 12) + 10, 17);
            Rect(dl, p, q, Dark);
            Hair(dl, p, q, _gView == 3 ? Blue : In(p, q) ? White : LineHi);
            Txt(dl, p + V(5, 2), _gView == 3 ? White : new Col(200, 206, 214, 255), "< MASSEY'S", 12);
            if (Hit(p, q)) _gView = 3;
        }
        foreach (Rig r in y.Rigs) if (r.E > re0) dl.AddCircleFilled(Rt(r.At), 3, r.Job != null ? Blue : White, 12);
        if (you is { } yo && yo.E > re0 && yo.N > rn0) { dl.AddCircleFilled(Rt(yo), 4.5f, Dark, 14); dl.AddCircleFilled(Rt(yo), 3.5f, YouCol, 14); }
        // north
        float2 nn = V(b.X - 22, a.Y + 30);
        dl.AddCircleFilled(nn, 15, Dark, 24);
        dl.AddTriangleFilled(nn + V(0, -11), nn + V(-4, -2), nn + V(4, -2), White);
        Txt(dl, nn + V(-W("N", 12) / 2, -1), White, "N", 12);
        dl.PopClipRect();
        Hair(dl, a, b, LineHi);
        if (want != null) { Choose(want, wantE); _clicked = false; }
    }

    /// <summary>What the chosen thing would take along: its stand, or the transporter alone.</summary>
    private static (Stand? stand, Rig? alone) Goes(GroundYard y)
    {
        if (SelStand(y) is { } s) return (s, null);
        if (SelRig(y) is not { } r) return (null, null);
        Stand? on = y.Get(r.Stand) ?? (r.Job != null ? y.Get(r.Job.Stand) : y.Above(r));
        return on != null ? (on, null) : (null, r);
    }

    private static void SendTo(GroundYard y, Stand? s, Rig? alone, Spot to)
    {
        string no = s != null ? GroundOps.Move(s, to.Id) : y.SendRig(alone!, to.Id), what = s == null ? alone!.Name : s.Load.Length > 0 ? GroundOps.NameOf(s.Load) : s.Name;
        Note(no.Length == 0 ? $"{what} goes to {y.PlaceName(to.Id)}" : no);
    }

    /// <summary>Two buttons: to the factory, to the yard. Gives where the next line would be.</summary>
    private static float Away(ImDrawListPtr dl, GroundYard y, float x, float yy, float w)
    {
        var (s, alone) = Goes(y);
        if (s == null && alone == null) return yy;
        string no = s != null ? GroundOps.WhyNotMove(s) : alone!.Job != null ? "it is at work" : alone.Manual ? "it is driven by hand" : "";
        Rig? r = alone ?? y.Carrier(s!) ?? y.Doing(s!) ?? y.Under(s!);
        Pt at = alone?.At ?? s!.At;
        float half = (w - 8) / 2, p = x;
        string full = "";
        foreach (var (kind, t) in s is { ForTest: true } ? new[] { ("bay", "To the Gigabay"), ("test", "Back to Massey's") } : new[] { ("factory", "To the factory"), ("yard", "To the yard") })
        {
            Spot? to = kind == "test" ? s!.Spot != s.Home ? GroundOps.Net!.Find(s.Home) : null : GroundOps.FreeFor(r, at, kind);
            if (to == null) full = kind == "test" ? "It stands in its place at Massey's." : $"No place is free {(kind == "yard" ? "in the yard" : kind == "bay" ? "in the Gigabay" : "at the factory")}.";
            BigButton(dl, V(p, yy), V(p + half, yy + 34), t, no.Length == 0 && to != null, true, () => { SendTo(y, s, alone, to!); _gView = kind == "test" ? 3 : kind is "factory" or "bay" ? 1 : 0; });
            p += half + 8;
        }
        yy += 40;
        if (no.Length > 0 || full.Length > 0) yy = Lines(dl, V(x, yy), Grey, no.Length > 0 ? Cap(no) : full, w, 2, 12);
        return yy + 6;
    }

    private static void Pin(ImDrawListPtr dl, float2 c)
    {
        float2 top = c + V(0, -20);
        dl.AddTriangleFilled(c, top + V(-7, 3), top + V(7, 3), new Col(20, 18, 6, 255));
        dl.AddCircleFilled(top, 9, new Col(20, 18, 6, 255), 24);
        dl.AddTriangleFilled(c + V(0, -3), top + V(-5.5f, 3), top + V(5.5f, 3), YouCol);
        dl.AddCircleFilled(top, 7.5f, YouCol, 24);
        dl.AddCircleFilled(top, 3, new Col(20, 18, 6, 255), 16);
    }

    private static void Pick(ImDrawListPtr dl, float2 a, float2 b, string t, bool on, Action act)
    {
        if (on) Rect(dl, a, b, new Col(78, 160, 255, 60));
        Hair(dl, a, b, on ? Blue : In(a, b) ? White : LineHi);
        Txt(dl, V((a.X + b.X - W(t, 12)) / 2, a.Y + 4), on ? White : Grey, t, 12);
        if (Hit(a, b)) act();
    }

    /// <summary>Text in lines no wider than w. Gives where the next line would be.</summary>
    private static float Lines(ImDrawListPtr dl, float2 p, Col c, string t, float w, int most, float size = 13)
    {
        string line = "";
        int n = 0;
        foreach (string word in t.Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (W(next, size) > w && line.Length > 0)
            {
                if (++n == most) { Txt(dl, p, c, Fit(next, w, size), size); return p.Y + size + 5; }
                Txt(dl, p, c, line, size);
                p.Y += size + 5;
                line = word;
            }
            else line = next;
        }
        if (line.Length > 0) { Txt(dl, p, c, line, size); p.Y += size + 5; }
        return p.Y;
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // ------------------------------------------------------------------ a tower: its stack as it stands, what can be done beside each stage
    private static void PadBox(ImDrawListPtr dl, int pad, float2 a, float2 b, GroundYard y)
    {
        if (CrewBox(dl, pad, a, b)) return;
        GroundOps.Pad p = GroundOps.Look(pad);
        ArmJob? j = GroundOps.JobAt(pad);
        StackOrder? o = GroundOps.S.Orders.Find(q => q.Pad == pad && q.Stand >= 0);
        bool filling = p.Tower != null && PadFueling.IsOn(p.Tower);
        string now = p.Tower == null ? "No tower stands here" : j != null ? "Arms: " + j.Say : o != null && y.Get(o.Stand) is { } os ? $"{GroundOps.NameOf(os.Load)} {(o.Why.Length > 0 ? "waits: " + o.Why : "is on its way here")}"
            : filling ? PadFueling.Status(p.Tower!) : p.Stack && GroundOps.IsDry(p.Tower) ? "Stacked, tanks empty" : p.Stack ? "Stacked, tanks full" : p.Caught.Length > 0 ? "Caught, in the arms" : p.Ship.Length + p.Booster.Length > 0 ? "Half a stack" : "Empty";
        Txt(dl, a + V(16, 12), White, GroundOps.PadName(pad), 19);
        Lines(dl, a + V(16, 38), j != null || o != null || filling ? new Col(170, 196, 228, 255) : Grey, now, b.X - a.X - 32, 2);
        float2 pa = V(a.X + 10, a.Y + 78), pb = V(a.X + 172, b.Y - 96);
        string Of(bool booster) => p.Caught.Length > 0 && World(p.Caught, booster) ? p.Caught : booster ? p.Booster : p.Ship;
        string ship = Of(false), low = Of(true);
        Fleet.Upper kind = ship.Length == 0 ? Fleet.Upper.None : Fleet.In(ship).FirstOrDefault(c => !c.Booster)?.Kind ?? Fleet.Upper.Ship;
        float2 eye = Aim(0, kind, pb.Y - pa.Y);
        Rocket(dl, pa, pb, eye, kind, low.Length > 0, true, 0, 0);
        for (int k = 0; k < 2; k++)
        {
            bool booster = k == 1;
            string id = booster ? low : ship;
            float z = (pa.Y + pb.Y) / 2 - ((booster ? 6 : 66) - eye.X) * eye.Y, x0 = pb.X + 4, x1 = b.X - 12, yy = z - 44;
            Txt(dl, V(x0, yy), Dim, booster ? "BOOSTER" : "SHIP", 12);
            if (id.Length > 0)
            {
                dl.AddLine(V((pa.X + pb.X) / 2 + 7 * eye.Y, z), V(x0 - 6, z), LineHi, 1);
                Txt(dl, V(x0, yy + 16), White, GroundOps.OneName(id, booster), 20);
                string why = GroundOps.WhyNotLower(pad, booster);
                BigButton(dl, V(x0, yy + 44), V(x1, yy + 76), "Lower to stand", why.Length == 0, true, () => GroundOps.Lower(pad, booster));
                if (p.Caught.Length > 0 && id == p.Caught)
                {
                    string wm = GroundOps.WhyNotMount(pad, booster);
                    BigButton(dl, V(x0, yy + 80), V(x1, yy + 112), booster ? "Back on the mount" : "Onto the booster", wm.Length == 0, true, () => GroundOps.Mount(pad, booster));
                    if (wm.Length > 0) Lines(dl, V(x0, yy + 117), Grey, Cap(wm), x1 - x0, 2, 12);
                    continue;
                }
                if (why.Length > 0) Lines(dl, V(x0, yy + 82), Grey, Cap(why), x1 - x0, 3, 12);
                continue;
            }
            // what waits on a stand for this place
            yy += 18;
            var wait = y.Stands.Where(s => s.Load.Length > 0 && !s.ForTest && s.ForShip == !booster).Take(3).ToList();
            string no = "";
            foreach (Stand s in wait)
            {
                string w = GroundOps.WhyNotStack(s, pad);
                if (w.Length > 0) no = w;
                BigButton(dl, V(x0, yy), V(x1, yy + 32), Fit("Stack " + GroundOps.NameOf(s.Load), x1 - x0 - 10, 14), w.Length == 0, true, () => GroundOps.Stack(s, pad));
                yy += 37;
            }
            if (wait.Count == 0) { yy = Lines(dl, V(x0, yy), Grey, booster ? "None. No booster is on a stand." : "None. No ship is on a stand.", x1 - x0, 3, 12) + 4; SmallButton(dl, V(x0, yy), V(x1, yy + 24), "Roll one out", true, () => Choose("F")); }
            else if (no.Length > 0) Lines(dl, V(x0, yy + 2), Grey, Cap(no), x1 - x0, 3, 12);
        }
        dl.AddLine(V(a.X, b.Y - 88), V(b.X, b.Y - 88), Line, 1);
        if (o != null) { BigButton(dl, V(a.X + 14, b.Y - 76), V(b.X - 14, b.Y - 42), "Cancel the order", true, false, () => GroundOps.S.Orders.Remove(o)); return; }
        if (TestOps.OnPad(pad) is { } hot)
        {
            Txt(dl, V(a.X + 14, b.Y - 78), hot.Leaks ? Warn : White, Fit($"Static fire {TestLogic.Clock(hot)}  {TestOps.Says(hot)}".Replace("  ", ", "), b.X - a.X - 28, 13), 13);
            Gauge(dl, V(a.X + 14, b.Y - 56), b.X - a.X - 28, Far(hot), Tone(hot));
            if (hot.Stage != TestStage.Drain) BigButton(dl, V(a.X + 14, b.Y - 44), V(b.X - 14, b.Y - 12), "Stop the static fire", true, false, () => hot.Ask = "abort");
            return;
        }
        if (p.Booster.Length > 0 && p.Ship.Length == 0 && p.Caught.Length == 0)
        {
            string cold = TestOps.WhyNotPad(pad);
            BigButton(dl, V(a.X + 14, b.Y - 76), V(b.X - 14, b.Y - 42), "Static fire, all 33", cold.Length == 0, true, () => TestOps.StartPad(pad));
            Txt(dl, V(a.X + 14, b.Y - 30), Grey, Fit(cold.Length > 0 ? Cap(cold) : $"Filled, lit for {TestLogic.BurnS(new TestJob()):0} s, emptied. {Money.Str(TestOps.PadFireUsd)}.", b.X - a.X - 28, 12), 12);
            return;
        }
        if (CrewFoot(dl, pad, a, b)) return;
        if (GoalFoot(dl, pad, a, b)) return;
        string nof = GroundOps.WhyNoFuel(pad);
        BigButton(dl, V(a.X + 14, b.Y - 76), V(b.X - 14, b.Y - 42), "Refuel", nof.Length == 0, true, () => GroundOps.Refuel(pad));
        Txt(dl, V(a.X + 14, b.Y - 30), Grey, Fit(filling ? "Time acceleration works while it fills." : nof.Length > 0 ? Cap(nof) : $"Fills ship and booster, {Money.Str(Fleet.Propellant)}.", b.X - a.X - 28, 12), 12);
    }

    /// <summary>A ship with the refuelling port stands on the mount: where this flight goes, its propellant, and the launch.</summary>
    private static bool GoalFoot(ImDrawListPtr dl, int pad, float2 a, float2 b)
    {
        if (GroundOps.Look(pad) is not { Stack: true, Tower: { } v } || !PadLaunch.Detect(v) || !(RendezvousLaunch.LaunchOf(v) || RendezvousLaunch.HasActivePort(v))) return false;
        bool under = RendezvousLaunch.LaunchOf(v), busy = PadLaunch.Running(v) || Poll.LaunchPoll.Running(v);
        var ships = HlsDockFlow.Ships(v); Vehicle? t = HlsDockFlow.Selected(v);
        string nof = GroundOps.WhyNoFuel(pad), nol = GroundOps.WhyNoLaunch(v);
        double km = BigSats.BigOps.Aboard(v)?.ShipKm ?? Rideshare.RideOps.Aboard(v)?.ShipKm ?? Config.Current.Ascent.TargetAltitude / 1000;
        GoalDraw(dl, a, b, RendezvousLaunch.ToDepot(v), $"Orbit, {km:0} km", t == null ? "" : GroundOps.NameOf(t.Id), ships.Count, under ? RendezvousLaunch.Status : null, busy,
            nof, nol, what =>
            {
                switch (what)
                {
                    case "orbit": RendezvousLaunch.SetToDepot(v, false); break;
                    case "depot": if (RendezvousLaunch.ToDepot(v) && t != null && ships.Count > 1) HlsDockFlow.Select(v, ships[(ships.IndexOf(t) + 1) % ships.Count]); else RendezvousLaunch.SetToDepot(v, true); break;
                    case "fuel": GroundOps.Refuel(pad); break;
                    case "launch": Poll.LaunchPoll.Start(v); break;
                    case "cancel": RendezvousLaunch.Cancel("missions window"); break;
                }
            });
        return true;
    }

    /// <summary>launch: how a launch to the depot stands, null if none is under way.</summary>
    internal static void GoalDraw(ImDrawListPtr dl, float2 a, float2 b, bool toDepot, string orbit, string depot, int depots, string? launch, bool busy, string noFuel, string noLaunch, Action<string> act)
    {
        float x0 = a.X + 14, x1 = b.X - 14, m = (x0 + x1) / 2;
        if (launch != null)
        {
            BigButton(dl, V(x0, b.Y - 76), V(x1, b.Y - 42), "Cancel this launch", true, false, () => act("cancel"));
            Txt(dl, V(x0, b.Y - 30), Grey, Fit("To the depot: " + launch, x1 - x0, 12), 12);
            return;
        }
        Pick(dl, V(x0, b.Y - 82), V(m - 4, b.Y - 58), Fit(orbit, m - x0 - 12, 12), !toDepot, () => { if (!busy) act("orbit"); });
        Pick(dl, V(m + 4, b.Y - 82), V(x1, b.Y - 58), Fit(depot.Length == 0 ? "No depot in orbit" : $"Refuel at {depot}" + (toDepot && depots > 1 ? " >" : ""), x1 - m - 12, 12), toDepot, () => { if (!busy && depot.Length > 0) act("depot"); });
        BigButton(dl, V(x0, b.Y - 52), V(m - 4, b.Y - 24), "Fill her up", noFuel.Length == 0 && !busy, noLaunch.Length > 0, () => act("fuel"));
        BigButton(dl, V(m + 4, b.Y - 52), V(x1, b.Y - 24), "Launch", noLaunch.Length == 0 && !busy, true, () => act("launch"));
        Txt(dl, V(x0, b.Y - 18), Grey, Fit(busy ? "The checks or the count are running." : noLaunch.Length > 0 ? Cap(noLaunch) : toDepot ? "GO / NO GO, then it waits for its moment, climbs and docks." : "GO / NO GO, then the count.", x1 - x0, 12), 12);
    }

    private static bool World(string id, bool booster) => GroundOps.Find(id) is { } v && Fleet.CountCached(v).Boosters > 0 == booster;

    // ------------------------------------------------------------------ a stand, a transporter
    private static void StandBox(ImDrawListPtr dl, Stand s, float2 a, float2 b, GroundYard y)
    {
        Rig? r = y.Carrier(s) ?? y.Doing(s);
        bool full = s.Load.Length > 0;
        float w = b.X - a.X - 28, x = a.X + 14;
        Txt(dl, a + V(16, 12), White, Fit(full ? GroundOps.NameOf(s.Load) : s.Name, w, 19), 19);
        string at = s.Spot.Length > 0 ? y.PlaceName(s.Spot) : "in the open";
        float yy = Lines(dl, a + V(16, 38), Grey, r is { Say.Length: > 0 } ? $"{r.Name} {r.Say}" : full ? $"On {s.Name.ToLowerInvariant()}, {at}" : $"Empty, {at}. For {(s.ForShip ? "ships" : "boosters")}.", w, 2);
        float2 pa = V(a.X + 14, a.Y + 80), pb = V(b.X - 14, a.Y + 290);
        Rect(dl, pa, pb, new Col(0, 0, 0, 70));
        if (full)
        {
            Fleet.Upper kind = s.ForShip ? Fleet.In(s.Load).FirstOrDefault(c => !c.Booster)?.Kind ?? Fleet.Upper.Ship : Fleet.Upper.None;
            Rocket(dl, pa, pb, Aim(s.ForShip ? 1 : 2, kind, pb.Y - pa.Y), kind, !s.ForShip, false, 1, 0);
        }
        else Turned(dl, s.Kind switch { StandKind.Low => "low", StandKind.Tall => "tall", StandKind.Fire => "fire", StandKind.ShipCryo => "scryo", StandKind.BoostCryo => "bcryo", _ => "boost" }, (pa + pb) * 0.5f, Math.PI / 2, 200);
        if (full && TestOps.For(s.Load) is { } test)
        {
            yy = TestPanel(dl, test, x, pb.Y + 14, w);
            BigButton(dl, V(x, yy), V(x + w, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { GroundCam.Open(s.E, s.N); _mini = true; });
            return;
        }
        yy = Away(dl, y, x, pb.Y + 14, w);
        if (full && Starfactory.PlantOps.Works is not null)
        {
            string why = Starfactory.PlantOps.WhyNotStore(s);
            BigButton(dl, V(x, yy), V(x + w, yy + 34), "Store in the Gigabay", why.Length == 0, true, () => { Starfactory.PlantOps.Store(s); Choose("F"); _gWorks = 3; });
            yy += 38;
            if (why.Length > 0) yy = Lines(dl, V(x, yy), Grey, Cap(why), w, 1, 12);
            yy += 6;
        }
        if (full && !s.ForTest)
            for (int p = 0; p < 2; p++)
            {
                int q = p;
                string why = GroundOps.WhyNotStack(s, p);
                BigButton(dl, V(x, yy), V(x + w, yy + 34), "Stack on " + GroundOps.PadName(p), why.Length == 0, true, () => { GroundOps.Stack(s, q); Choose("P" + q); });
                yy += 38;
                if (why.Length > 0) yy = Lines(dl, V(x, yy), Grey, Cap(why), w, 2, 12);
                yy += 6;
            }
        if (r is { Job: not null } && r.Job.Stage is not (JobStage.Lift or JobStage.Lower)) { BigButton(dl, V(x, yy), V(x + w, yy + 34), "Stop it", true, false, () => { GroundOps.S.Orders.RemoveAll(o => o.Stand == s.Id); y.Halt(r); }); yy += 42; }
        BigButton(dl, V(x, yy), V(x + w, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { GroundCam.Open(s.E, s.N); _mini = true; });
        if (!s.ForTest) Lines(dl, V(x, yy + 46), Grey, "Or click one of the blue places on the map.", w, 2, 12);
    }

    private static void RigBox(ImDrawListPtr dl, Rig r, float2 a, float2 b, GroundYard y)
    {
        float w = b.X - a.X - 28, x = a.X + 14;
        Txt(dl, a + V(16, 12), White, r.Name, 19);
        Lines(dl, a + V(16, 38), Grey, Cap(RigSays(r, y)), w, 2);
        float2 pa = V(a.X + 14, a.Y + 80), pb = V(b.X - 14, a.Y + 290);
        Rect(dl, pa, pb, new Col(0, 0, 0, 70));
        dl.PushClipRect(pa, pb, true);
        Turned(dl, "spmt", (pa + pb) * 0.5f, 0, 170);
        if (y.Get(r.Stand) is { } s) Turned(dl, s.Kind switch { StandKind.Low => "low", StandKind.Tall => "tall", StandKind.Fire => "fire", StandKind.ShipCryo => "scryo", StandKind.BoostCryo => "bcryo", _ => "boost" }, (pa + pb) * 0.5f, s.H - r.H, 170);
        dl.PopClipRect();
        float yy = Away(dl, y, x, pb.Y + 14, w);
        string no = GroundCam.WhyNot.Length > 0 ? GroundCam.WhyNot : r.Job != null ? "it is at work" : "";
        BigButton(dl, V(x, yy), V(x + w, yy + 34), "Drive it yourself", no.Length == 0, true, () => { _mini = true; GroundCam.Drive(r); });
        yy += 38;
        if (no.Length > 0) yy = Lines(dl, V(x, yy), Grey, Cap(no), w, 2, 12);
        yy += 6;
        BigButton(dl, V(x, yy), V(x + w, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { GroundCam.Open(r.E, r.N); _mini = true; });
        yy += 42;
        if (r is { Job: not null } && r.Job.Stage is not (JobStage.Lift or JobStage.Lower)) BigButton(dl, V(x, yy), V(x + w, yy + 34), "Stop it", true, false, () => { int st = r.Job.Stand; GroundOps.S.Orders.RemoveAll(o => o.Stand == st); y.Halt(r); });
    }

    // ------------------------------------------------------------------ out of the factory, or out of the hangar
    private static readonly List<Build> _rollBuilds = new();

    private static void Factory(ImDrawListPtr dl, float2 a, float2 b)
    {
        if (Starfactory.PlantOps.Works is { } w0)
        {
            float cx = a.X + 14;
            foreach (var (t, k, cw) in new[] { ("Order", 0, 52), ($"Works  {w0.Jobs.Count}", 1, 70), ($"Engines  {w0.Store.Count}", 2, 88), ($"Bays  {w0.Berths.Count(q => q.Length > 0)}", 3, 62) }) { int q = k; Pick(dl, V(cx, a.Y + 10), V(cx + cw, a.Y + 34), t, _gWorks == k, () => _gWorks = q); cx += cw + 6; }
            if (_gWorks == 1) { InWorks(dl, w0, a + V(0, 40), b); return; }
            if (_gWorks == 3) { BaysPage(dl, w0, a + V(0, 40), b); return; }
            if (_gWorks == 2) { EngineStore(dl, w0, a + V(0, 40), b); return; }
            a.Y += 34;
        }
        float x = a.X + 14, w = b.X - a.X - 28;
        bool plant = Starfactory.PlantOps.Works != null;
        Txt(dl, a + V(16, 12), White, plant ? "Order a vehicle" : "Roll out", 19);
        Txt(dl, a + V(16, 38), Grey, plant ? "Built ring by ring. You mount its engines in the Gigabay." : "Onto a stand at the factory, tanks empty.", 13);
        _rollBuilds.Clear();
        _rollBuilds.Add(new Build("", "Super Heavy booster", false, 0, new Fleet.Made(true, Fleet.Upper.None, 0)));
        foreach (Build q in _builds) if (Known.ContainsKey(q.Craft) && q.Craft != "FULLSTACKPASIVE" && q.Craft != "FULLSTACK") _rollBuilds.Add(q);
        _gBuild = Math.Clamp(_gBuild, 0, _rollBuilds.Count - 1);
        Txt(dl, V(x, a.Y + 68), Dim, "1  WHAT", 12);
        float yy = a.Y + 86;
        for (int i = 0; i < _rollBuilds.Count; i++, yy += 27)
        {
            float2 p = V(x, yy), q = V(x + w, yy + 26);
            if (_gBuild == i) { Rect(dl, p, q, new Col(78, 160, 255, 34)); Rect(dl, p, V(p.X + 2, q.Y), Blue); } else if (In(p, q)) Rect(dl, p, q, Card);
            Txt(dl, p + V(10, 5), _gBuild == i ? White : Grey, Fit(_rollBuilds[i].Label.Replace(" (Moon lander, 4 crew)", "").Replace(" (fills a depot)", "").Replace(" (freight)", ""), w - 20, 13), 13);
            if (Hit(p, q)) { _gBuild = i; _gSats = _rollBuilds[i].Sats; }
        }
        Build sel = _rollBuilds[_gBuild];
        bool boost = sel.Craft.Length == 0;
        yy += 12;
        if (sel.Sats > 0)
        {
            _gSats = Math.Clamp(_gSats, 0, sel.Sats);
            Txt(dl, V(x, yy + 2), Dim, "SATELLITES", 12);
            _gSats = SatsPick(dl, V(x + 84, yy), w - 84, _gSats, sel.Sats);
            yy += 30;
        }
        int sats = sel.Sats > 0 ? _gSats : 0;
        bool bay = sel.Made.Upper == Fleet.Upper.Bay;
        if (bay)
        {
            SmallButton(dl, V(x + w - 84, yy - 2), V(x + w, yy + 22), "Payload", true, () => OpenPayloads(2));
            Txt(dl, V(x, yy + 2), Dim, "PAYLOAD", 12);
            Txt(dl, V(x + 66, yy + 1), White, Fit(Loads[2].Length > 0 ? Loads[2] : "none", w - 160, 13), 13);
            yy += 30;
        }
        bool takes = RefuelPort.Takes(sel.Made.Upper) && !Built(sel.Craft), port = takes && Ports[2];
        bool legged = MarsBase.MarsLegs.Takes(sel.Made.Upper), legs = legged && LegsOn[2];
        void Tick(bool[] which, string what, double price)
        {
            float2 p0 = V(x, yy - 2), p1 = V(x + w, yy + 22);
            if (In(p0, p1)) Rect(dl, p0, p1, Card);
            PortTick(dl, V(x + 2, yy + 2), which[2], false);
            string cost = Money.Str(price);
            Txt(dl, V(x + 26, yy + 1), which[2] ? White : Grey, Fit(what, w - 36 - W(cost, 13), 13), 13);
            Txt(dl, V(x + w - W(cost, 13), yy + 1), Grey, cost, 13);
            if (Hit(p0, p1)) which[2] = !which[2];
            yy += 30;
        }
        if (takes) Tick(Ports, "Refuelling port, for a depot", RefuelPort.Usd);
        if (legged) Tick(LegsOn, "Mars landing legs", MarsBase.MarsLegs.Usd);
        double fitP = port ? RefuelPort.Usd : 0, fitL = legs ? MarsBase.MarsLegs.Usd : 0, fit = fitP + fitL;
        Stand? on = GroundOps.StandForNew(boost);
        double usd = sats * Fleet.Sat + (sel.Made.Upper == Fleet.Upper.Cargo ? Cargo.Price(Cargo.Plan) : bay ? LoadUsd(Loads[2]) : 0) + fit, hard = boost ? Fleet.Booster : Fleet.PriceOf(sel.Made.Upper);
        string no = Busy ? "a pad is being set up" : on == null ? $"no {(boost ? "booster" : "ship")} stand is empty" : "";
        string badLoad = bay ? WhyNotLoad(Loads[2]) : "";
        if (badLoad.Length > 0) no = badLoad;
        Txt(dl, V(x, yy), Dim, "2  WHICH ONE", 12);
        yy += 20;
        void Row(string t, string side, bool can, Action act, string say = "Roll out")
        {
            float2 p = V(x, yy), q = V(x + w, yy + 34);
            if (q.Y > b.Y - 34) return;
            BigButton(dl, V(q.X - 84, yy), V(q.X, yy + 32), say, can, true, act);
            Txt(dl, p + V(0, 1), White, Fit(t, w - 96, 14), 14);
            Txt(dl, p + V(0, 18), can ? Good : Dim, side, 12);
            yy += 42;
        }
        string next = boost ? Fleet.NextBooster() : Fleet.NextShip();
        double own = plant ? EnginesPaid(boost ? Fleet.Upper.None : sel.Made.Upper) : 0;
        if (plant) Row($"Build {next}", $"{Money.Str(usd + hard - own)}, about {Dur.Of(Starfactory.PlantOps.Whole(boost, sats) / Starfactory.PlantOps.Works!.Pace)}", badLoad.Length == 0 && Money.CanPay(usd + hard - own), () => { Order(sel, sats); _gWorks = 1; }, "Build");
        Row(plant ? $"{next} at once" : $"New {next}", plant ? $"{Money.Str(usd + hard)}, without watching" : Money.Str(usd + hard), no.Length == 0 && Money.CanPay(usd + hard), () => RollOut(sel, null, sats));
        foreach (Craft c in Fleet.Ready(boost ? Fleet.Upper.None : sel.Made.Upper, false, true).Take(5)) { Craft q = c; double her = usd - (c.Port ? fitP : 0) - (c.Legs ? fitL : 0); Row($"{c.Name}, {(c.Flights == 0 ? "never flown" : Flights(c.Flights))}", her > 0 ? Money.Str(her) : "in the hangar, free", no.Length == 0 && Money.CanPay(her), () => RollOut(sel, q, sats)); }
        Txt(dl, V(x, b.Y - 24), no.Length > 0 ? Warn : Dim, Fit(no.Length > 0 ? Cap(no) : $"At once: on {on!.Name.ToLowerInvariant()}, {GroundOps.Yard!.PlaceName(on.Spot.Length > 0 ? on.Spot : "Y0")}", w, 12), 12);
    }

    private static int _gPlace = -1, _gFill = 58;

    /// <summary>The Gigabay's places from above, and what can be done with the vehicle in the chosen one (user 12-27: "verlas ahí todas stackeadas y poder irlas usando").</summary>
    private static void BaysPage(ImDrawListPtr dl, Starfactory.PlantWorks w, float2 a, float2 b)
    {
        float x = a.X + 14, wd = b.X - a.X - 28, yy = a.Y + 6;
        if (_gEngines && _gPlace is >= 0 and < Starfactory.PlantWorks.PlacesN && w.Berths[_gPlace].Length > 0) { EnginesPage(dl, w, _gPlace, x, yy, wd, b.Y); return; }
        _gEngines = false;
        // four rows across the aisles, as they stand: the stacking cells, then the places
        float cw = (wd - 5 * 6) / 6, ch = 46;
        void Head(string t) { Txt(dl, V(x, yy), Dim, t, 12); yy += 18; }
        void Row(int first)
        {
            for (int c = 0; c < 6; c++)
            {
                int i = first + c;
                float2 p = V(x + c * (cw + 6), yy), q = p + V(cw, ch);
                string id = w.Berths[i];
                Starfactory.PJob? job = w.Jobs.Find(j => j.Slot == i);
                Starfactory.PMove? move = w.Moves.Find(m => m.Place == i);
                bool on = _gPlace == i, over = In(p, q), booster = id.Length > 0 ? Starfactory.PlantOps.KindOf(id) == 0 : job?.Booster ?? move?.Kind == 0;
                bool any = id.Length > 0 || job != null || move != null;
                Rect(dl, p, q, on ? new Col(78, 160, 255, 60) : over ? CardHi : Card);
                if (id.Length > 0 && Fleet.In(id).Exists(k => k.Out is { Count: > 0 } || Poll.Flaws.Suspects(k) > 0)) dl.AddCircleFilled(V(q.X - 9, p.Y + 11), 4, Warn, 14);
                Hair(dl, p, q, on ? Blue : over ? White : Line);
                if (any) Rect(dl, p, V(p.X + 3, q.Y), booster ? BoostCol : ShipCol);
                Txt(dl, p + V(8, 5), Dim, $"{i + 1}", 12);
                string t = id.Length > 0 ? GroundOps.NameOf(id) : job?.Name ?? move?.Name ?? "";
                if (any) Txt(dl, p + V(8, 22), id.Length > 0 ? White : Grey, Fit(t, cw - 12, 14), 14);
                if (Hit(p, q)) { _gPlace = i; _gFill = Starfactory.PlantOps.MaxSats; }
            }
            yy += ch + 6;
        }
        Head("FIRST HALL, WHERE NEW ONES ARE FINISHED"); Row(0);
        yy += 4;
        Head("SECOND HALL"); Row(6); Row(12);
        yy += 6;
        if (_gPlace is < 0 or >= Starfactory.PlantWorks.PlacesN) _gPlace = Array.FindIndex(w.Berths, q => q.Length > 0);
        if (_gPlace < 0) { Lines(dl, V(x, yy), Grey, "Every place is free. A vehicle built here is finished on one of them and stays. To bring one that is outside: click it on the map, Store in the Gigabay.", wd, 5); return; }
        int at = _gPlace;
        string here = w.Berths[at];
        Starfactory.PMove? mv = w.Moves.Find(m => m.Place == at);
        Starfactory.PJob? jb = w.Jobs.Find(j => j.Slot == at);
        if (here.Length == 0 && mv == null && jb == null) { Txt(dl, V(x, yy), White, $"Place {at + 1}: free", 15); Lines(dl, V(x, yy + 22), Grey, "To bring a vehicle: click it on the map, Store in the Gigabay.", wd, 2); return; }
        string name = here.Length > 0 ? GroundOps.NameOf(here) : jb?.Name ?? mv?.Name ?? "";
        int kind = here.Length > 0 ? Starfactory.PlantOps.KindOf(here) : jb?.Kind ?? mv?.Kind ?? 0, sats = here.Length > 0 ? Starfactory.PlantOps.SatsIn(at) : 0;
        Txt(dl, V(x, yy), White, name, 17);
        string sort = (Fleet.Upper)kind switch { Fleet.Upper.None => "Booster", Fleet.Upper.Hls => "Moon lander", Fleet.Upper.Cargo => "Cargo ship", Fleet.Upper.Depot => "Depot", _ => InBay(here, jb) is { } pay ? "Ship V3 Cargo, " + (pay.Length > 0 ? pay : "empty bay") : sats > 0 ? $"Ship, {sats} satellites" : "Ship, no satellites" };
        Txt(dl, V(x + W(name, 17) + 12, yy + 4), Grey, $"{sort}, place {at + 1}", 13);
        yy += 26;
        string doing = mv != null ? Cap(Starfactory.PlantWorks.Says(mv)) : jb != null ? Cap(w.Says(jb)) : "";
        if (doing.Length > 0) yy = Lines(dl, V(x, yy), mv is { Why.Length: > 0, Stage: "wait" } || jb is { Why.Length: > 0 } ? Warn : Grey, doing, wd, 2) + 4;
        float half = (wd - 8) / 2;
        if (here.Length > 0 && TestOps.For(here) is { } test)
        {
            yy = TestPanel(dl, test, x, yy, wd);
            BigButton(dl, V(x, yy), V(x + wd, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { if (jb != null) Starfactory.PlantOps.SeeEngines(at); else Starfactory.PlantOps.SeePlace(at); _mini = true; });
            return;
        }
        if (here.Length > 0 && mv == null && jb == null)
        {
            // no pad without engines: in place of the two pads, what is missing (user 12-28: they only go in when asked for)
            if (Starfactory.EngineBook.In(at) is { Gone.Count: > 0 } bare) MountButton(dl, w, at, bare, x, yy, wd);
            else for (int p = 0; p < 2; p++) { string to = p.ToString(); BigButton(dl, V(x + p * (half + 8), yy), V(x + p * (half + 8) + half, yy + 34), "To " + GroundOps.PadName(p), true, true, () => Starfactory.PlantOps.Fetch(at, to)); }
            yy += 40;
            BigButton(dl, V(x, yy), V(x + half, yy + 34), "Take it outside", true, true, () => Starfactory.PlantOps.Fetch(at, ""));
            BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { Starfactory.PlantOps.SeePlace(at); _mini = true; });
            yy += 40;
            int sick = Fleet.In(here).Sum(k => k.Out?.Count ?? 0), odd = Fleet.In(here).Sum(Poll.Flaws.Suspects);
            BigButton(dl, V(x, yy), V(x + wd, yy + 34), sick > 0 ? $"Engines, {sick} out" + (odd > 0 ? $", {odd} to look at" : "") : odd > 0 ? $"Engines, {odd} to look at" : "Engines", true, sick + odd > 0, () => { _gEngines = true; _pick.Clear(); });
            yy += 42;
            yy = TestButtons(dl, at, x, yy, wd);
            if (kind != (int)Fleet.Upper.Ship) return;
            if (Fleet.In(here) is [{ Booster: false } hull])
            {
                bool tanker = Built(BuildOf(hull)), has = tanker || hull.Port;
                Txt(dl, V(x, yy + 9), has ? Good : Grey, Fit(tanker ? "Refuelling port, part of her" : has ? "Refuelling port, fitted" : "No refuelling port", wd - 150, 13), 13);
                if (!tanker) BigButton(dl, V(x + wd - 140, yy), V(x + wd, yy + 32), has ? "Take it off" : $"Fit, {Money.Str(RefuelPort.Usd)}", !Busy && (has || Money.CanPay(RefuelPort.Usd)), !has, () => { if (RefitPort(at, !has) is { Length: > 0 } why) Note(why); });
                yy += 40;
                if (MarsBase.MarsLegs.Takes(hull.Kind))
                {
                    bool legs = hull.Legs; double usdL = MarsBase.MarsLegs.Usd;
                    Txt(dl, V(x, yy + 9), legs ? Good : Grey, Fit(legs ? "Mars legs (EXPERIMENTAL), fitted" : "No Mars legs (EXPERIMENTAL)", wd - 150, 13), 13);
                    BigButton(dl, V(x + wd - 140, yy), V(x + wd, yy + 32), legs ? "Take them off" : $"Fit, {Money.Str(usdL)}", !Busy && (legs || Money.CanPay(usdL)), !legs, () => { if (RefitPort(at, !legs, true) is { Length: > 0 } why) Note(why); });
                    yy += 40;
                }
            }
            if (InBay(here, null) is { } had) { BayBox(dl, at, had, x, yy, wd); return; }
            int room = Starfactory.PlantOps.MaxSats - sats;
            if (room <= 0) { Txt(dl, V(x, yy), Grey, "Its dispenser is full.", 13); return; }
            Txt(dl, V(x, yy + 2), Dim, "STARLINK", 12);
            _gFill = SatsPick(dl, V(x + 74, yy), wd - 74, Math.Clamp(_gFill, 0, room), room);
            yy += 28;
            double usd = _gFill * Fleet.Sat;
            string no = _gFill == 0 ? "choose how many" : Money.CanPay(usd) ? "" : "not enough money";
            BigButton(dl, V(x, yy), V(x + wd, yy + 34), $"Load {_gFill} Starlink, {Money.Str(usd)}", no.Length == 0, true, () => Starfactory.PlantOps.Fill(at, _gFill));
            return;
        }
        BigButton(dl, V(x, yy), V(x + half, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { if (jb is { Lift: true }) Starfactory.PlantOps.SeeLift(at); else Starfactory.PlantOps.SeePlace(at); _mini = true; });
        if (jb is { Swap.Count: > 0 }) BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Engines", true, false, () => { _gEngines = true; _pick.Clear(); });
        if (mv is { Stage: "wait" }) BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Leave it where it is", true, false, () => Starfactory.PlantOps.Cancel(mv));
    }

    private static void MountButton(ImDrawListPtr dl, Starfactory.PlantWorks w, int at, Craft c, float x, float yy, float wd)
    {
        double usd = Starfactory.EngineBook.Price(w, c, c.Gone);
        BigButton(dl, V(x, yy), V(x + wd, yy + 34), $"Mount {(c.Gone.Count == 1 ? "the engine" : $"the {c.Gone.Count} engines")}{(usd > 0 ? ", " + Money.Str(usd) : "")}", Money.CanPay(usd), true, () => Starfactory.EngineBook.Change(at, c.Gone.OrderBy(i => i).ToArray()));
    }

    private static bool _gEngines;
    private static readonly HashSet<int> _pick = new();
    /// <summary>The engines of what stands in a place, from below as they really stand, to choose those that are changed.</summary>
    private static void EnginesPage(ImDrawListPtr dl, Starfactory.PlantWorks w, int at, float x, float yy, float wd, float bottom)
    {
        SmallButton(dl, V(x, yy), V(x + 62, yy + 25), "Back", true, () => _gEngines = false);
        if (Starfactory.EngineBook.In(at) is not { } c) { Txt(dl, V(x + 74, yy + 4), Grey, "It is not in the books.", 13); return; }
        var lay = Starfactory.PlantSite.Layout(c.Hull);
        Txt(dl, V(x + 74, yy + 2), White, $"{c.Name}, engines", 17);
        yy += 32;
        if (lay.Length == 0) return;
        List<int> no = Starfactory.EngineBook.Numbers(c, w);
        Starfactory.PJob? job = w.Jobs.Find(j => j.Slot == at && j.Swap.Count > 0);
        int now = job != null ? Starfactory.PlantWorks.At(job) : -1, over = -1;
        _pick.RemoveWhere(i => i >= lay.Length || job != null);
        // the picture: as wide as there is room for with what stands under it
        float d = Math.Min(wd, bottom - yy - 178), r = d / 2;
        float2 mid = V(x + wd / 2, yy + r);
        double far = lay.Max(e => Math.Sqrt(e.Y * e.Y + e.Z * e.Z) + (e.Vac ? 1.2 : 0.66));
        float k = (float)((r - 4) / far);
        dl.AddCircleFilled(mid, r, Card, 64);
        dl.AddCircle(mid, r, Line, 64, 1.5f);
        for (int i = 0; i < lay.Length; i++)
        {
            float2 p = mid + V((float)lay[i].Z * k, (float)lay[i].Y * k);
            float er = (float)(lay[i].Vac ? 1.13 : 0.6) * k;
            bool sick = c.Out.Contains(i), odd = Poll.Flaws.Suspect(c, i), chosen = _pick.Contains(i) || job != null && job.Swap.IndexOf(i) > job.K, on = _hover && Math.Sqrt((_m.X - p.X) * (_m.X - p.X) + (_m.Y - p.Y) * (_m.Y - p.Y)) < er;
            if (on) over = i;
            dl.AddCircleFilled(p, er, i == now ? new Col(255, 190, 70, 90) : sick ? new Col(230, 70, 60, 120) : odd && !chosen ? new Col(250, 192, 64, 80) : chosen ? new Col(78, 160, 255, 110) : new Col(255, 255, 255, on ? (byte)56 : (byte)26), 32);
            dl.AddCircle(p, er, chosen ? Blue : sick || odd || i == now ? Warn : on ? White : Line, 32, chosen ? 2.5f : 1.5f);
            string t = i == now && Starfactory.PlantWorks.Bare(job!) == i || c.Gone.Contains(i) ? "" : no[i].ToString();
            Txt(dl, V(p.X - W(t, 12) / 2, p.Y - 7), White, t, 12);
            if (on && _clicked && job == null && !_pick.Remove(i)) _pick.Add(i);
        }
        yy += d + 8;
        string tell = over >= 0 && c.Gone.Contains(over) ? $"No {(lay[over].Vac ? "vacuum" : "sea-level")} engine is in here." : over >= 0 ? $"Raptor {no[over]}, {(lay[over].Vac ? "vacuum" : "sea level")}: {(c.Out.Contains(over) ? "broken" : Poll.Flaws.Suspect(c, over) ? "the checks before the launch found it bad" : "works")}" : job != null ? Cap(w.Says(job)) : c.Out.Count + c.Gone.Count > 0 ? Starfactory.EngineBook.State(c, w) : "Every engine works. Click those you want to change.";
        yy = Lines(dl, V(x, yy), over >= 0 ? White : c.Out.Count > 0 || job is { Why.Length: > 0 } ? Warn : Grey, tell, wd, 2) + 6;
        float half = (wd - 8) / 2;
        BigButton(dl, V(x, yy), V(x + half, yy + 34), "Go and look", GroundCam.WhyNot.Length == 0, false, () => { Starfactory.PlantOps.SeeEngines(at); _mini = true; });
        if (job != null) return;
        if (_pick.Count > 0) BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Choose none", true, false, () => _pick.Clear());
        else BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Choose the bad ones", c.Out.Count + Poll.Flaws.Suspects(c) > 0, false, () => { for (int i = 0; i < lay.Length; i++) if (c.Out.Contains(i) || Poll.Flaws.Suspect(c, i)) _pick.Add(i); });
        yy += 40;
        double usd = Starfactory.EngineBook.Price(w, c, _pick);
        if (_pick.Count == 0 && c.Gone.Count > 0) MountButton(dl, w, at, c, x, yy, wd);
        else BigButton(dl, V(x, yy), V(x + wd, yy + 34), _pick.Count == 0 ? "Choose engines to change" : $"{(_pick.All(c.Gone.Contains) ? "Mount" : "Change")} {_pick.Count} engine{(_pick.Count == 1 ? "" : "s")}{(usd > 0 ? ", " + Money.Str(usd) : "")}", _pick.Count > 0 && Money.CanPay(usd), true, () => { Starfactory.EngineBook.Change(at, _pick.ToArray()); _pick.Clear(); });
        yy += 42;
        Lines(dl, V(x, yy), Dim, "New ones come from the store, or are ordered. A good old one goes back there, a broken one is scrapped.", wd, 3, 12);
    }

    /// <summary>What the Starfactory is building, how far each is, and the ways to look at it.</summary>
    private static void InWorks(ImDrawListPtr dl, Starfactory.PlantWorks w, float2 a, float2 b)
    {
        float x = a.X + 14, wd = b.X - a.X - 28, yy = a.Y + 6;
        Txt(dl, V(x, yy + 4), Grey, "Factory speed", 12);
        float px = x + 92;
        foreach (int k in new[] { 1, 3, 10 }) { int q = k; Pick(dl, V(px, yy), V(px + 34, yy + 22), "x" + k, w.Pace == k, () => w.Pace = q); px += 38; }
        yy += 32;
        Txt(dl, V(x, yy), Dim, "LOOK INSIDE", 12);
        yy += 18;
        float vw = (wd - 6) / 2;
        for (int i = 0; i < Starfactory.PlantOps.Views.Length; i++)
        {
            int q = i;
            float2 p = V(x + (i % 2) * (vw + 6), yy);
            Pick(dl, p, p + V(vw, 24), Starfactory.PlantOps.Views[i].name, false, () => { if (GroundCam.WhyNot.Length > 0) { Note(GroundCam.WhyNot); return; } Starfactory.PlantOps.See(q); _mini = true; });
            if (i % 2 == 1 || i == Starfactory.PlantOps.Views.Length - 1) yy += 28;
        }
        yy += 8;
        if (w.Jobs.Count == 0) { Txt(dl, V(x, yy + 4), Grey, "Nothing is being built. Order a vehicle.", 13); return; }
        foreach (Starfactory.PJob j in w.Jobs.ToList())
        {
            if (yy > b.Y - 74) { Txt(dl, V(x, b.Y - 20), Dim, "more below, once these are out", 12); break; }
            double d = w.Done(j);
            Rect(dl, V(x, yy), V(x + wd, yy + 66), Card);
            Txt(dl, V(x + 10, yy + 6), White, j.Name, 15);
            Txt(dl, V(x + 66, yy + 8), Grey, Fit(j.Swap.Count > 0 ? "engines, in the Gigabay" : j.Booster ? "Booster" : ((Fleet.Upper)j.Kind) switch { Fleet.Upper.Hls => "Moon lander", Fleet.Upper.Cargo => "Cargo ship", Fleet.Upper.Depot => "Depot", _ => BayJob(j) is { } pay ? "Ship V3 Cargo" + (pay.Length > 0 ? ", " + pay : "") : j.Sats > 0 ? $"Ship, {j.Sats} satellites" : "Ship" }, wd - 150, 12), 12);
            string pc = $"{d * 100:0} %";
            Txt(dl, V(x + wd - 10 - W(pc, 13), yy + 7), White, pc, 13);
            Rect(dl, V(x + 10, yy + 28), V(x + wd - 10, yy + 32), Line);
            Rect(dl, V(x + 10, yy + 28), V(x + 10 + (float)((wd - 20) * d), yy + 32), Blue);
            string left = Dur.Of(Starfactory.PlantOps.Left(w, j));
            Txt(dl, V(x + 10, yy + 42), j.Why.Length > 0 ? Warn : Grey, Fit(Cap(w.Says(j)), wd - 96, 12), 12);
            Txt(dl, V(x + wd - 10 - W(left, 12), yy + 42), Dim, left, 12);
            yy += 72;
        }
    }

    // ------------------------------------------------------------------ names over the things themselves, in the view from above
    private static void Names(IGameViewport vp, GroundYard y)
    {
        ImDrawListPtr dl = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        float2 lo = vp.Position + V(10, 10), hi = vp.Position + V(vp.Size.X - 10, vp.Size.Y - 130);
        _tags.Clear();
        void One(double e, double n, double z, string t, Col side, float size, bool me = false) { if (GroundSite.ToScreen(vp, e, n, z, out float2 c) && c.X > lo.X && c.X < hi.X && c.Y > lo.Y && c.Y < hi.Y) Tag(dl, c, 4, t, side, me ? new Col(20, 18, 6, 255) : White, me ? YouCol : new Col(9, 11, 14, 190), size, lo, hi); }
        for (int p = 0; p < 2; p++)
        {
            GroundOps.Pad on = GroundOps.Look(p);
            string has = string.Join(" + ", new[] { on.Ship.Length > 0 ? GroundOps.OneName(on.Ship, false) : "", on.Booster.Length > 0 ? GroundOps.OneName(on.Booster, true) : "" }.Where(s => s.Length > 0));
            Pt m = p == 0 ? new(0, 0) : new(365.99, -96.92);
            One(m.E, m.N, on.Ship.Length > 0 ? 146 : on.Booster.Length > 0 ? 95 : 26, GroundOps.PadName(p).ToUpperInvariant() + (has.Length > 0 ? "  " + has : ""), Blue, 15);
        }
        if (Here() is { } you) One(you.E, you.N, 6, "YOU ARE HERE", YouCol, 13, true);
        foreach (Stand s in y.Stands) One(s.E, s.N, s.Load.Length == 0 ? s.Seat + 2 : s.ForShip ? 64 : 82, s.Load.Length > 0 ? GroundOps.NameOf(s.Load) : s.Name, s.ForShip ? ShipCol : BoostCol, s.Load.Length > 0 ? 14 : 12);
        foreach (Rig r in y.Rigs) One(r.E, r.N, 2.5, r.Name, White, 12);
        if (Starfactory.PlantOps.Works is { } pw)
            for (int i = 0; i < Starfactory.PlantWorks.PlacesN; i++)
                if (pw.Berths[i].Length > 0) { Pt q = Starfactory.PlantSite.ToSite(pw.Map.Slots[i].F, pw.Map.Slots[i].L); bool bo = Starfactory.PlantOps.KindOf(pw.Berths[i]) == 0; One(q.E, q.N, bo ? 82 : 66, GroundOps.NameOf(pw.Berths[i]), bo ? BoostCol : ShipCol, 13); }
    }

    private static string BuildOf(Craft c)
    {
        if (c.Build.Length > 0 && Find(c.Build) != null) return c.Build;
        string noted = KittenJeb.Core.Crafts.ShipNumber.CraftOf(Config.Current.Starship.ShipCrafts, c.Name) ?? "";
        if (Find(noted) != null) return noted;
        return c.Kind switch { Fleet.Upper.Hls => "HLS_FULL_STACK", Fleet.Upper.Cargo => CargoStack, Fleet.Upper.Depot => "KJ_DEPOT_STACK", Fleet.Upper.Bay => BayStack, _ => StarlinkCraft };
    }

    /// <summary>One stage out of a saved stack.</summary>
    private static PartTree? LoadStage(string craft, int sats, bool booster)
    {
        PartTree? tree = LoadBuild(craft, sats);
        if (tree == null) return null;
        Complete(tree);
        Part? mine = null;
        void Look() { mine = null; foreach (Part p in tree!.Parts) if (Body.From(p) is { } b && b.Booster == booster) { mine = p; break; } }
        Look();
        if (mine == null) return null;
        Part from = mine;
        void Cut(Part at, bool boosterJoint)
        {
            if (GroundOps.Joint(at, boosterJoint)?.Connection is not { } c) throw new InvalidOperationException("no joint in " + craft);
            Part root = Part.FindSplitRoot(c.Connectors[0].ConnectionPart, c.Connectors[1].ConnectionPart);
            root.Tree!.Split(root);
            c.Disconnect();
            Part.PartitionSymmetryLinksByTree(root);
        }
        if (booster)
        {
            // the ship above it first, then the mount under it
            Part? ship = null;
            foreach (Part p in tree.Parts) if (Body.From(p) is { Booster: false }) { ship = p; break; }
            if (ship != null) Cut(ship, false);
            Cut(from, true);
        }
        else Cut(from, false);
        PartTree t = from.Tree!;
        t.SetRootPose(t.Root.PositionParentAsmb, doubleQuat.Identity);
        t.ResetStaging();
        return t;
    }

    private static void RollOut(Build b, Craft? old, int sats)
    {
        bool booster = b.Craft.Length == 0;
        if (Busy || GroundOps.StandForNew(booster) is not { } stand) return;
        Fleet.Upper kind = booster ? Fleet.Upper.None : b.Made.Upper;
        string pay = kind == Fleet.Upper.Bay ? Loads[2] : "";
        if (WhyNotLoad(pay) is { Length: > 0 } bad) { Note(bad); return; }
        bool port = PortFor(b), legs = LegsOn[2] && MarsBase.MarsLegs.Takes(kind);
        double usd = (port && old?.Port != true ? RefuelPort.Usd : 0) + (legs && old?.Legs != true ? MarsBase.MarsLegs.Usd : 0) + sats * Fleet.Sat + (kind == Fleet.Upper.Cargo ? Cargo.Price(Cargo.Plan) : 0) + LoadUsd(pay) + (old != null ? 0 : booster ? Fleet.Booster : Fleet.PriceOf(kind));
        if (!Money.CanPay(usd)) { Note("not enough money"); return; }
        string name = old?.Name ?? (booster ? Fleet.NextBooster() : Fleet.NextShip());
        if (kind == Fleet.Upper.Bay) MarsBase.MarsBook.Bought(name, pay);
        _flyFirst = null; _readyText = $"{name} is on {stand.Name.ToLowerInvariant()}. STACK takes it to a tower."; _status = "";
        Todo.Enqueue(($"{name} rolls out", () =>
        {
            string no = Make(booster ? "HLS_FULL_STACK" : b.Craft, booster, kind, name, old, sats, kind == Fleet.Upper.Cargo ? Cargo.Plan.Copy() : null, stand, default, pay, false, port, null, legs);
            if (no.Length > 0) { _status = no; Todo.Clear(); return false; }
            Money.Pay(usd, $"{name}: {(old != null ? "made ready" : "built")}");
            // with a Starfactory a new one has no engines yet, however it was made: they are in the store
            if (old == null && Starfactory.PlantOps.Works is { } w && Fleet.Named(name) is { } made)
            {
                for (int i = 0; i < Starfactory.PlantWorks.EnginesOf(booster); i++) w.Store.Add(new Starfactory.PEngine { No = w.NextEngine++, Vac = w.VacAt((int)Fleet.HullOf(kind), i) });
                Starfactory.EngineBook.Unfitted(made);
                Money.Say($"{name} has no engines yet: they are in the store. Mount them in the Gigabay.");
            }
            return true;
        }));
        _stepAt = 0;
    }

    /// <summary>The real vehicle, made on a stand, or in its place at the Gigabay. "" done, else why not.</summary>
    private static string Make(string craft, bool booster, Fleet.Upper kind, string name, Craft? old, int sats, Cargo.Load? load, Stand? stand, GPose at = default, string payload = "", bool lift = false, bool port = false, Payload.PayloadBay.Carried? hers = null, bool legs = false)
    {
        if (stand is { Load.Length: > 0 } || !GroundSite.Ready(out _)) return "The stand is taken.";
        Celestial earth = GroundSite.Earth!;
        PartTree? tree = LoadStage(craft, sats, booster);
        if (tree == null) return $"'{craft}' did not load (see the log).";
        port |= old?.Port == true;
        if (port && !booster && RefuelPort.Takes(kind) && RefuelPort.Fit(tree) is { Length: > 0 } bare) return bare;
        legs |= old?.Legs == true;
        if (legs && !booster && MarsBase.MarsLegs.Takes(kind) && MarsBase.MarsLegs.Fit(tree) is { Length: > 0 } lame) return lame;
        // what stands in her bay goes over as it is; else a new one from the list
        if (hers != null) { if (Payload.PayloadBay.PutOn(tree, hers.Tree, hers.Joint, (hers.P, hers.Q)) is { Length: > 0 } off) return $"{payload}: {off}"; Payload.PayloadBay.Sleep(tree, null); }
        else if (payload.Length > 0 && Payload.PayloadBook.Into(tree, payload) is { Length: > 0 } bad) return $"{payload}: {bad}";
        if (lift) Payload.PayloadBay.Opened(tree);                       // the lift stands in its doors
        tree.ApplyTankAssignments();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        double3 d = GroundSite.Point(stand?.E ?? at.E, stand?.N ?? at.N, 0).Normalized();
        var st = Vehicle.GetInitialKinematicStateForLocation(earth, Universe.GetNextSimStep().NextTime, Math.Asin(d.Z) * 180 / Math.PI, Math.Atan2(d.Y, d.X) * 180 / Math.PI, min, max, double3.Unpack(in mp.Offset), new byte4(255, 255, 255, 60));
        string id = name;
        for (int i = 2; Universe.CurrentSystem!.All.TryGet(id, out Astronomical _); i++) id = $"{name}_{i}";
        Vehicle v = Vehicle.CreateVehicle(Universe.CurrentSystem, st.Body2Cce, st.BodyRates, Universe.CurrentSystem.HomeBody, id, tree.Root, st.Orbit);
        st.Orbit.Parent.Children.Add(v);
        v.UpdatePerFrameData();
        Craft c = old ?? Fleet.Build(kind, name);
        c.Vehicle = v.Id; c.State = "ground";
        if (!booster && RefuelPort.Takes(kind)) c.Port = port;
        if (!booster && MarsBase.MarsLegs.Takes(kind)) c.Legs = legs;
        if (!booster) { c.Build = craft; NumberUsed(v.Id, CraftName(craft, sats)); }
        if (load != null) Fleet.SetLoad(c.Name, v.Id, load);
        c.Payload = payload;
        if (stand != null) GroundOps.Deliver(v, stand); else GroundOps.Deliver(v, at, old == null ? "finished in the Gigabay" : payload.Length > 0 ? $"loaded with {payload} in the Gigabay" : lift ? "its payload taken out in the Gigabay" : $"loaded with {sats} satellites in the Gigabay");
        _madeId = v.Id;
        Log.Info($"ground: '{v.Id}' {(stand != null ? "rolled out on " + stand.Name : "made in the Gigabay")} ({v.Parts.Count} parts)");
        return "";
    }

    /// <summary>A vehicle finished in the Starfactory (Plant/PlantOps): the real one, where the crane has set it down.</summary>
    internal static string FromWorks(Starfactory.PJob j, GPose at, out string id)
    {
        id = "";
        if (Busy) return "a pad is being set up";
        if (_builds.Count == 0) Scan();
        if (!j.Booster && Find(j.Build) == null) return $"its saved build '{j.Build}' is missing";
        Cargo.Load? load = null;
        if ((Fleet.Upper)j.Kind == Fleet.Upper.Cargo) { try { load = System.Text.Json.JsonSerializer.Deserialize<Cargo.Load>(j.Extra); } catch { } load ??= Cargo.Plan.Copy(); }
        string no = Make(j.Booster ? "HLS_FULL_STACK" : j.Build, j.Booster, BayJob(j) != null ? Fleet.Upper.Bay : (Fleet.Upper)j.Kind, j.Name, null, j.Sats, load, null, at, "", false, j.Port, null, j.Legs);
        if (no.Length == 0) { id = _madeId; _flyFirst = null; _status = ""; }
        return no;
    }

    /// <summary>The payload a new ship was ordered with: the lift brings it once she stands in her place.</summary>
    internal static string PayloadFor(Starfactory.PJob j) => BayJob(j) ?? "";

    private static string _madeId = "";

    /// <summary>A ship in the Gigabay gets satellites: the same ship made again with them, exactly where it stands. "" begun (Busy till it is done), else why not.</summary>
    internal static string Refit(string vehicle, int sats, GPose at, string payload = "", bool lift = false, bool port = false, int place = -1)
    {
        if (Busy) return "a pad is being set up";
        if (_builds.Count == 0) Scan();
        if (Fleet.In(vehicle) is not [{ Booster: false } ship] || GroundOps.Find(vehicle) is null) return "the ship is not in the books";
        string craft = BuildOf(ship);
        if (port) { if (sats > 0 && Find(craft) is not { Sats: > 0 }) craft = StarlinkCraft; }
        else if (payload.Length > 0 || lift) craft = Find(craft) is { Made.Upper: Fleet.Upper.Bay } ? craft : BayStack;
        else if (Find(craft) is not { Sats: > 0 }) craft = StarlinkCraft;
        if (Find(craft) == null) return $"its saved build '{craft}' is missing";
        if (Program.ControlledVehicle is { } me && me.Id == vehicle && !AllVehicles().Any(o => o != me)) return "nothing else to control meanwhile";
        bool aboard = false;
        Payload.PayloadBay.Carried? hers = null;
        _status = "";
        _flyFirst = null;
        _readyText = lift ? "" : port ? $"{ship.Name} {_refitSay}." : payload.Length > 0 ? $"{ship.Name} has {payload} in its bay." : $"{ship.Name} has {sats} satellites.";
        Todo.Enqueue((payload.Length > 0 || lift ? $"{ship.Name}: its bay" : $"{ship.Name}: its dispenser", () =>
        {
            if (GroundOps.Find(vehicle) is not { } v) return true;
            if (Program.ControlledVehicle == v)
            {
                Program.GetMainCamera().SetFollow(AllVehicles().Where(o => o != v).OrderBy(o => StarbasePad.PadOf(o) >= 0 ? 0 : 1).First(), tidalLocking: true, changeControl: true);
                aboard = true;
                return false;
            }
            if (port) { hers = Payload.PayloadBay.Copy(v); if (payload.Length > 0 && hers == null) { _status = $"{payload} could not be taken over."; Todo.Clear(); _refitUndo?.Invoke(); Money.Say($"{ship.Name}: {_status}", false); return false; } Starfactory.LiftOps.Ghost.Keep(v, ship.Name); }
            ship.Vehicle = ""; ship.State = "hangar";                // whatever happens now, the ship is not lost
            Tower.LetGo(v);
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = true });
            return true;
        }));
        Todo.Enqueue((payload.Length > 0 || lift ? $"{ship.Name}: {(payload.Length > 0 ? payload : "its empty bay")}" : $"{ship.Name}: {sats} satellites", () =>
        {
            if (GroundOps.Find(vehicle) != null) return false;
            string no = Make(craft, false, ship.Kind, ship.Name, ship, sats, null, null, at, payload, lift, false, hers);
            if (no.Length > 0) { Log.Warn($"plant: {ship.Name}: {no}"); Money.Say($"{ship.Name} is in the hangar: {no}", false); }
            else if (aboard && GroundOps.Find(_madeId) is { } made) Program.GetMainCamera().SetFollow(made, tidalLocking: true, changeControl: true);
            if (place >= 0 && Starfactory.PlantOps.Works is { } pw) { pw.Berths[place] = ship.Vehicle; if (ship.Vehicle.Length == 0) Starfactory.LiftOps.Ghost.Drop(); }
            return true;
        }));
        _stepAt = 0;
        return "";
    }

    private static string _refitSay = ""; private static Action? _refitUndo;
    private static bool PortFor(Build b) => Ports[2] && RefuelPort.Takes(b.Made.Upper) && !Built(b.Craft);

    /// <summary>The refuelling port onto the ship of a place of the Gigabay, or off her: the same ship made again. "" begun, else why not.</summary>
    internal static string RefitPort(int place, bool on, bool legs = false)
    {
        if (Starfactory.PlantOps.Works is not { } w) return "the Starfactory is not there";
        if (Starfactory.PlantOps.WhyNotFetch(place) is { Length: > 0 } busy) return busy;
        string id = w.Berths[place];
        if (Fleet.In(id) is not [{ Booster: false } ship] || !RefuelPort.Takes(ship.Kind)) return "only a ship V3 takes the refuelling port";
        if (legs && !MarsBase.MarsLegs.Takes(ship.Kind)) return "only a ship V3 Cargo takes the landing legs";
        if (!legs && Built(BuildOf(ship))) return "she is a tanker, it is part of her";
        if ((legs ? ship.Legs : ship.Port) == on) return "";
        double cost = legs ? MarsBase.MarsLegs.Usd : RefuelPort.Usd; string what = legs ? "Mars landing legs" : "refuelling port";
        void Put(bool there) { if (legs) ship.Legs = there; else ship.Port = there; }
        if (on && !Money.CanPay(cost)) return "not enough money";
        string pay = ship.Payload;
        Put(on);
        _refitSay = on ? $"has the {what}" : $"has no {what} any more"; _refitUndo = () => Put(!on);
        string no = Refit(id, Starfactory.PlantOps.SatsIn(place), Starfactory.PlantOps.PoseIn(place), pay, false, true, place);
        if (no.Length > 0) { Put(!on); return no; }
        Starfactory.PlantOps.Swapping = id;                  // her place is kept for her meanwhile
        if (on) Money.Pay(cost, $"{ship.Name}: {what}"); else Money.Gain(cost, $"{ship.Name}: {what} taken off", false);
        return "";
    }

    private static void Order(Build b, int sats)
    {
        if (Starfactory.PlantOps.Works is not { } w) return;
        bool booster = b.Craft.Length == 0;
        Fleet.Upper kind = booster ? Fleet.Upper.None : b.Made.Upper;
        string pay = kind == Fleet.Upper.Bay ? Loads[2] : "";
        if (WhyNotLoad(pay) is { Length: > 0 } bad) { Note(bad); return; }
        bool port = PortFor(b), legs = LegsOn[2] && MarsBase.MarsLegs.Takes(kind);
        double usd = (port ? RefuelPort.Usd : 0) + (legs ? MarsBase.MarsLegs.Usd : 0) + sats * Fleet.Sat + (kind == Fleet.Upper.Cargo ? Cargo.Price(Cargo.Plan) : 0) + LoadUsd(pay) + (booster ? Fleet.Booster : Fleet.PriceOf(kind)) - EnginesPaid(kind);
        if (!Money.CanPay(usd)) { Note("not enough money"); return; }
        string name = booster ? Fleet.NextBooster() : Fleet.NextShip();
        Money.Pay(usd, $"{name}: ordered");
        int hull = (int)Fleet.HullOf(kind);
        var (sl, vac) = w.Missing(hull);
        Starfactory.PJob j = w.Order(hull, name, b.Craft, sats, usd);
        j.Port = port;
        j.Legs = legs;
        if (kind == Fleet.Upper.Bay) { j.Extra = "bay:" + pay; MarsBase.MarsBook.Bought(name, pay); }
        if (kind == Fleet.Upper.Cargo) j.Extra = System.Text.Json.JsonSerializer.Serialize(Cargo.Plan);
        Note(sl + vac == 0 ? $"{name} is ordered, its engines are in the store" : $"{name} is ordered, and {sl + vac} engines for it");
    }

    /// <summary>What the engines nobody waits for take off the price of a new vehicle.</summary>
    private static double EnginesPaid(Fleet.Upper kind)
    {
        kind = Fleet.HullOf(kind);
        if (Starfactory.PlantOps.Works is not { } w) return 0;
        int n = Starfactory.PlantWorks.EnginesOf(kind == Fleet.Upper.None), v = 0;
        for (int i = 0; i < n; i++) if (w.VacAt((int)kind, i)) v++;
        var (sl, vac) = w.Missing((int)kind);
        return (n - v - sl) * Fleet.Raptor + (v - vac) * Fleet.RaptorVac;
    }

    private static bool _dragG;
    /// <summary>How many satellites: minus, a bar to drag, plus.</summary>
    private static int SatsPick(ImDrawListPtr dl, float2 p, float w, int n, int all)
    {
        float2 ga = V(p.X + 26, p.Y + 6), gb = V(p.X + w - 62, p.Y + 10);
        if (Step(dl, p, false, 91, true)) n--;
        if (Step(dl, V(gb.X + 10, p.Y), true, 92, true)) n++;
        if (_clicked && In(ga - V(6, 9), gb + V(6, 9))) _dragG = true;
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _dragG = false;
        if (_dragG) n = (int)Math.Round((_m.X - ga.X) / (gb.X - ga.X) * all);
        n = Math.Clamp(n, 0, all);
        float kx = ga.X + (gb.X - ga.X) * n / all;
        Rect(dl, ga, gb, new Col(255, 255, 255, 30));
        Rect(dl, ga, V(kx, gb.Y), Blue);
        dl.AddCircleFilled(V(kx, ga.Y + 2), 6, White, 16);
        Txt(dl, V(gb.X + 34, p.Y), White, $"{n}", 14);
        return n;
    }

    /// <summary>Raptors bought ahead: how many there are, what comes, more of them.</summary>
    private static void EngineStore(ImDrawListPtr dl, Starfactory.PlantWorks w, float2 a, float2 b)
    {
        float x = a.X + 14, wd = b.X - a.X - 28, yy = a.Y + 6;
        Txt(dl, V(x, yy), White, "Engine store", 19);
        yy += 26;
        yy = Lines(dl, V(x, yy), Grey, "Order engines ahead. They come on a trailer, stand here, and go into the next ship or booster one by one.", wd, 3, 13) + 8;
        foreach (bool v in new[] { false, true })
        {
            bool vac = v;
            double each = vac ? Fleet.RaptorVac : Fleet.Raptor;
            int here = w.Store.Count(e => e.Vac == vac), come = w.Road.Count(e => e.Vac == vac) + w.Tug.Count(e => e.Vac == vac), free = Math.Max(0, w.Free(vac));
            Rect(dl, V(x, yy), V(x + wd, yy + 104), Card);
            Txt(dl, V(x + 10, yy + 8), White, vac ? "Raptor, vacuum" : "Raptor, sea level", 15);
            string pr = Money.Str(each) + " each";
            Txt(dl, V(x + wd - 10 - W(pr, 12), yy + 10), Grey, pr, 12);
            Txt(dl, V(x + 10, yy + 32), Grey, Fit($"{here} in the store, {come} on the way", wd - 20, 13), 13);
            Txt(dl, V(x + 10, yy + 49), free > 0 ? Good : Dim, free > 0 ? $"{free} free for a new vehicle" : "none free, all are spoken for", 12);
            int[] many = vac ? new[] { 1, 3, 6 } : new[] { 1, 3, 6, 33 };
            float bw = (wd - 20 - 6 * (many.Length - 1)) / many.Length;
            for (int i = 0; i < many.Length; i++)
            {
                int n = many[i];
                float2 p = V(x + 10 + i * (bw + 6), yy + 70);
                SmallButton(dl, p, p + V(bw, 25), $"Buy {n}", w.Places >= n && Money.CanPay(n * each), () => BuyEngines(w, n, vac));
            }
            yy += 112;
        }
        Txt(dl, V(x, yy), w.Places == 0 ? Warn : Dim, $"Room for {w.Places} more", 12);
        yy += 22;
        BigButton(dl, V(x, yy), V(x + wd, yy + 34), "Look at the store", GroundCam.WhyNot.Length == 0, false, () => { Starfactory.PlantOps.See(Array.FindIndex(Starfactory.PlantOps.Views, q => q.name == "Engine store")); _mini = true; });
        yy += 44;
        if (w.Store.Count == 0 || yy > b.Y - 40) return;
        Txt(dl, V(x, yy), Dim, "NUMBERS IN THE STORE", 12);
        Lines(dl, V(x, yy + 18), Grey, Starfactory.PlantWorks.Runs(w.Store.Select(e => e.No)), wd, Math.Max(1, (int)((b.Y - yy - 30) / 17)), 13);
    }

    private static void BuyEngines(Starfactory.PlantWorks w, int n, bool vac)
    {
        double usd = n * (vac ? Fleet.RaptorVac : Fleet.Raptor);
        if (w.Places < n) { Note("the engine store is full"); return; }
        if (!Money.CanPay(usd)) { Note("not enough money"); return; }
        var (first, last) = w.Buy(n, vac);
        Money.Pay(usd, n == 1 ? $"Raptor {first}" : $"Raptors {first} to {last}");
        Note(n == 1 ? $"Raptor {first} is ordered" : $"Raptors {first} to {last} are ordered");
    }

    // ------------------------------------------------------------------ one stack again
    /// <summary>Ship on booster on the mount, put there by the arms: they are taken off and the same ship and booster stand there as a stack KSA can launch, tanks
    /// empty. "" started, else why not.</summary>
    internal static string Restack(int pad, Craft ship, Craft booster, int sats)
    {
        if (Busy) return "a pad is being set up";
        if (_builds.Count == 0) Scan();
        string craft = BuildOf(ship), was = ship.Vehicle;
        if (Find(craft) == null) return $"its saved build '{craft}' is missing";
        if (Find(craft) is { Sats: 0 }) sats = 0;
        string key = Fleet.LoadKey(was);
        Cargo.Load? load = ship.Kind == Fleet.Upper.Cargo && Money.S.Loads.TryGetValue(key, out Cargo.Load? l) ? l.Copy() : null;
        var d = new Deal();
        foreach (Craft c in new[] { ship, booster }) d.Back.Add((c.Vehicle, GroundOps.Find(c.Vehicle), 0, null, new List<(Craft, string)> { (c, c.State) }));
        d.Fly[pad].Add(ship); d.Fly[pad].Add(booster);
        foreach (Craft c in d.Fly[pad]) { c.State = "pad"; c.Vehicle = ""; }
        Gone.Clear();
        _deal = d; _flyFirst = null; _status = "";
        _readyText = $"{ship.Name} stands on {booster.Name}, {GroundOps.PadName(pad)}. REFUEL fills them.";
        // the build read beforehand; then the loose ones off and the stack on between two frames (user 12-27: "por unos segundos desaparece la torre con el stack")
        PartTree? tree = null;
        string pay = ship.Payload;
        bool asked = false, placed = false, ok = false;
        Todo.Enqueue(($"{ship.Name} joined to {booster.Name}", () =>
        {
            if (asked) return placed && (ok || Todo.Count == 0);
            tree = LoadBuild(craft, sats);
            if (tree == null) { _status = $"'{craft}' did not load."; Todo.Clear(); return false; }
            // what stands in its bay goes over as it is, whatever its builder has done to the saved one since
            if (Payload.PayloadBay.Copy(GroundOps.Find(was)) is { } hers)
            {
                string bad = Payload.PayloadBay.PutOn(tree, hers.Tree, hers.Joint, (hers.P, hers.Q));
                if (bad.Length > 0) { _status = $"its payload: {bad}."; Todo.Clear(); return false; }
                Payload.PayloadBay.Sleep(tree, null);
            }
            asked = true;
            StackSwap.Ask(() => { bool clear = _clear; _clear = true; try { ClearPad(pad, true, true); } finally { _clear = clear; } return Gone; }, () => { try { ok = Place(); } finally { placed = true; } return ok ? GroundOps.Find(ship.Vehicle) : null; });
            return false;
        }));
        bool Place()
        {
            if (!PlaceStack(pad, craft, sats, tree, pay)) return false;
            _flyFirst = null;          // the camera and the controls went over with it
            ship.Build = craft;
            if (GroundOps.Find(ship.Vehicle) is not { } v) return true;
            if (load != null) Fleet.SetLoad(ship.Name, v.Id, load);
            GroundOps.S.Dry.Add(v.Id);
            PropTransfer.Fill(v, PropTransfer.Propellant(v), 0, 1e8);
            return true;
        }
        _stepAt = 0;
        return "";
    }

    // ------------------------------------------------------------------ the bar under the view from above
    private static void GroundBar(IGameViewport vp)
    {
        if (!GroundCam.On) return;
        if (Control.ControlRoom.On) { RoomBar(vp); return; }
        if (GroundOps.Yard is not { } y) { GroundCam.Hands(false); return; }
        Names(vp, y);
        const float w = 940, h = 92;
        float2 a = vp.Position + V((float)Math.Round((vp.Size.X - w) / 2), vp.Size.Y - h - 26);
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(V(w, h));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_ground_bar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        bool over = false;
        try
        {
            var dl = ImGui.GetWindowDrawList();
            _m = ImGui.GetIO().MousePos;
            over = _hover = ImGui.IsWindowHovered();
            _clicked = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            Rect(dl, a, a + V(w, h), Ink);
            Hair(dl, a, a + V(w, h), Line);
            float x = a.X + 12;
            Rig? mine = GroundCam.Driven;
            foreach (Rig r in y.Rigs)
            {
                Pick(dl, V(x, a.Y + 10), V(x + 74, a.Y + 34), r.Name, r == mine, () => { if (r == mine) GroundCam.Leave(); else if (r.Job == null) GroundCam.Drive(r); else { GroundCam.Leave(); GroundCam.Open(r.E, r.N); GroundCam.Say = $"{r.Name}: {r.Say}"; } });
                x += 80;
            }
            x += 10;
            foreach (int k in new[] { 1, 3, 10 }) { int q = k; Pick(dl, V(x, a.Y + 10), V(x + 34, a.Y + 34), "x" + k, y.Pace == k, () => y.Pace = q); x += 38; }
            if (mine != null)
            {
                Stand? under = y.Above(mine);
                BigButton(dl, V(x + 10, a.Y + 8), V(x + 150, a.Y + 36), mine.Stand >= 0 ? "Set down (F)" : "Take stand (F)", mine.Job == null && (mine.Stand >= 0 || under != null), true, () => GroundCam.Say = y.TakeOrSet(mine));
                x += 160;
                BigButton(dl, V(x, a.Y + 8), V(x + 110, a.Y + 36), "Hands off", true, false, GroundCam.Leave);
            }
            BigButton(dl, V(a.X + w - 346, a.Y + 8), V(a.X + w - 228, a.Y + 36), "Mission control", Control.ControlRoom.WhyNot.Length == 0, false, () => { GroundCam.Leave(); Control.ControlRoom.Enter(); });
            BigButton(dl, V(a.X + w - 220, a.Y + 8), V(a.X + w - 112, a.Y + 36), "Ground page", true, false, () => { _tab = GroundTab; Open(); });
            BigButton(dl, V(a.X + w - 104, a.Y + 8), V(a.X + w - 12, a.Y + 36), "Leave", true, false, GroundCam.Close);
            string keys = mine != null ? "W S drive   A D turn   Q E sideways   F take or set down   right button turns the view   wheel nearer" : "W A S D move   Q E turn   right button turns the view   wheel nearer   click an SPMT to drive it";
            Txt(dl, V(a.X + 14, a.Y + 48), Grey, keys, 13);
            string say = GroundCam.Say.Length > 0 ? GroundCam.Say : mine != null ? FormattableString.Invariant($"{mine.Name}: {Math.Abs(mine.V):0.0} m/s{(mine.Stand >= 0 ? $", carries {y.Get(mine.Stand)!.Name}{(y.Get(mine.Stand)!.Load.Length > 0 ? $" with {GroundOps.NameOf(y.Get(mine.Stand)!.Load)}" : "")}" : "")}") : "";
            Txt(dl, V(a.X + 14, a.Y + 68), GroundCam.Say.Length > 0 ? Warn : White, Fit(say, w - 28, 13), 13);
        }
        catch (Exception ex) { Log.Debug($"ground bar: {ex.Message}"); }
        finally { ImGui.End(); }
        GroundCam.Hands(over || Visible && !_mini && _hoverPanel);
    }
    private static bool _hoverPanel;
}
