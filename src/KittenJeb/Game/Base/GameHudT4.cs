using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The T4 power unit's control (user 11-18: "controlada remotamente desde la Tierra... también desde uno de los hábitats... con sus
/// configuraciones, baja, media y alta potencia... algo técnico"): the plants in the right panel, the reactor's control room panel (commands
/// with the light delay from the Earth, the modes, every gauge with its bar and number, the event log), the NUCLEAR chip.</summary>
internal static partial class GameHud
{
    private static int _reactor;

    private static (string, Col) ReactorStatus(Site s, Reactor r)
    {
        if (!r.Delivered) return ("NO MODULE", Muted);
        if (r.Trip.Length > 0) return ("TRIPPED", Bad);
        return r.Phase switch
        {
            Reactor.Ph.Power => r.N > 0.02 ? (r.RadLimited ? "RAD LIMITED" : "AT POWER", r.RadLimited ? Warn : Good) : ("CRITICAL", Warn),
            Reactor.Ph.Startup => ("STARTUP", Warn),
            Reactor.Ph.Preheat => ("PREHEAT", Warn),
            Reactor.Ph.Filling => ("FILLING", Warn),
            Reactor.Ph.Draining => ("DRAINING", Warn),
            Reactor.Ph.Shutdown => ("SHUT DOWN", Muted),
            Reactor.Ph.Drained => ("DRAINED", Muted),
            _ => ("COLD", Muted),
        };
    }

    /// <summary>The power plants in the right panel: each reactor's state and output, each fuel plant's; a click on a reactor opens its control.</summary>
    private static bool PlantsSection(ImDrawListPtr dl, float x0, ref float y, float w, float tipX, List<Site> plants)
    {
        float h = 30 + plants.Count * 48;
        Glass(dl, V(x0, y), V(x0 + w, y + h), 10, new Col(120, 230, 140));
        Header(dl, V(x0, y), V(x0 + w, y + h), "POWER PLANTS", new Col(120, 230, 140), "power", "", 12, 28);
        bool over = In(V(x0, y), V(x0 + w, y + h));
        float yy = y + 30;
        foreach (Site s in plants)
        {
            float2 a = V(x0 + 8, yy), b = V(x0 + w - 8, yy + 42);
            bool hov = In(a, b);
            CutFill(dl, a, b, 6, hov ? new Col(32, 46, 64, 242) : new Col(13, 20, 31, 232));
            Txt(dl, V(a.X + 8, a.Y + 3), Text, s.Name, 13);
            if (Nuclear.Of(s) is Reactor r)
            {
                var (st, col) = s.Stage < s.StageIndex(x => x.Name == "Reactor module") ? ("BUILDING", Accent) : ReactorStatus(s, r);
                Pill(dl, V(b.X - W(st) - 22, a.Y + 3), st, col);
                string v = r.NetW > 0 ? $"{r.NetW / 1e6:0.0} MWe" : r.Delivered ? $"{r.SaltC:0} C salt" : $"stage {s.Stage + 1}/{s.Bp.Stages.Count}";
                Txt(dl, V(a.X + 8, a.Y + 21), Muted, v, 12);
                Bar(dl, V(a.X + 100, a.Y + 26), b.X - a.X - 108, 7, r.InCore ? r.N : 0, col);
                if (hov) Tip(dl, V(tipX, yy), s.Name.ToUpperInvariant(), ReactorCard(s, r) + "\nclick: the control room");
                if (hov && _click) { _reactor = _reactor == s.Id ? 0 : s.Id; _machine = 0; _tank = 0; }
                if (_reactor == s.Id) CutEdge(dl, a, b, 6, Accent, 2);
            }
            else if (Nuclear.FuelOf(s) is FuelPlant f)
            {
                var (st, col) = !s.Complete ? ("BUILDING", Accent) : f.RateKgH > 1 ? ("WORKING", Good) : f.Supply < 0.3 ? ("NO POWER", Bad) : ("IDLE", Muted);
                Pill(dl, V(b.X - W(st) - 22, a.Y + 3), st, col);
                Txt(dl, V(a.X + 8, a.Y + 21), Muted, $"Th {f.ThKg * 1000:0} g  U {f.UKg * 1000:0} g", 12);
                Bar(dl, V(a.X + 150, a.Y + 26), b.X - a.X - 158, 7, f.RateKgH / FuelPlant.SlagKgH, col);
                if (hov) Tip(dl, V(tipX, yy), s.Name.ToUpperInvariant(), FuelCard(s, f));
            }
            yy += 48;
        }
        y += h + 10;
        return over;
    }

    private static string FuelCard(Site s, FuelPlant f)
    {
        var l = new List<string>();
        if (!s.Complete) { l.Add(CN($"being built: stage {s.Stage + 1} of {s.Bp.Stages.Count}")); return string.Join("\n", l); }
        l.Add(CB(f.RateKgH / FuelPlant.SlagKgH, Teal, "slag worked", $"{f.RateKgH / 1000:0.0} / {FuelPlant.SlagKgH / 1000:0} t/h"));
        l.Add(CK("thorium ready", $"{f.ThKg * 1000:0} g", Good));
        l.Add(CK("uranium ready", $"{f.UKg * 1000:0} g", Good));
        l.Add(CK("slag worked so far", $"{f.SlagDoneKg / 1000:0} t"));
        l.Add(CK("canisters cast", $"{f.Cast}   in the yard {s.Slots.Count(x => x.Item == Item.FuelCanister && x.Count > 0)}", Good));
        l.Add(CB(f.ThKg / FuelPlant.CanThKg, new Col(120, 220, 160), "next canister", $"{f.ThKg * 1000:0} / {FuelPlant.CanThKg * 1000:0} g Th"));
        l.Add(CK("shipped to reactors", $"{f.ShippedKg:0.00} kg"));
        l.Add(CK("grade in the slag", $"{FuelPlant.ThPpmSlag:0.0} ppm Th, {FuelPlant.UPpmSlag:0.0} ppm U"));
        l.Add(f.Status.StartsWith("WORKING") ? CG("working") : CN(f.Status));
        return string.Join("\n", l);
    }

    private static string ReactorCard(Site s, Reactor r)
    {
        var l = new List<string> { CH(r.PhaseName.ToUpperInvariant()) };
        l.Add(CB(r.ThW / Reactor.RatedThW, Accent, "thermal", $"{r.ThW / 1e6:0.0} MW  {r.ThW / Reactor.RatedThW * 100:0} %"));
        l.Add(CB(Math.Max(0, r.NetW) / (Reactor.RatedThW * Reactor.EtaMax), Good, "electric to the grid", $"{r.NetW / 1e6:0.0} MWe"));
        l.Add(CB(r.SaltC / 800, SaltCol(r.SaltC), r.InCore ? "salt (in the core)" : "salt (drain tank)", $"{r.SaltC:0} C"));
        l.Add(CK("radiators", $"{r.Panels} / {r.PanelsMax} panels  {r.RejectCapW / 1e6:0} MW", r.Panels < r.PanelsMax ? Warn : Good));
        l.Add(CK("thorium in the salt", $"{r.ThKg:0} kg"));
        if (r.Trip.Length > 0) l.Add(CW($"TRIP: {r.Trip}"));
        return string.Join("\n", l);
    }

    private static Col SaltCol(double c) => c < Reactor.FreezeC + 20 ? Teal : c > Reactor.TripHighC - 40 ? Bad : c > 680 ? Warn : Good;

    /// <summary>The NUCLEAR chip in the resource bar: the reactors' net output, a gauge of their power, the card with each one.</summary>
    private static ((string pic, string glyph, Item item, string val, string title, string tip, Col col) chip, float fill, Col col) ReactorChip()
    {
        double net = 0, n = 0;
        int k = 0;
        var l = new List<string>();
        foreach (Site s in Sites.Where(x => x.Bp.Id == "nuke_t4"))
        {
            if (Nuclear.Of(s) is not Reactor r) continue;
            net += Math.Max(0, r.NetW); n += r.InCore ? r.N : 0; k++;
            var (st, col) = ReactorStatus(s, r);
            l.Add(CH($"{s.Name.ToUpperInvariant()}  -  {st}"));
            l.Add(CB(r.InCore ? r.N : 0, col, "power", $"{r.NetW / 1e6:0.0} MWe   {(r.InCore ? r.N : 0) * 100:0} %"));
        }
        if (k == 0) l.Add("no reactor yet");
        l.Add("click a reactor in POWER PLANTS: its control room");
        Col c = net > 1e6 ? Good : Muted;
        return (("", "power", Item.None, $"{net / 1e6:0.0} MW", "NUCLEAR", string.Join("\n", l), c), (float)Math.Clamp(k > 0 ? n / k : 0, 0, 1), c);
    }

    /// <summary>The nuclear fuel chip: lunar thorium and uranium waiting at the fuel plants, what the reactors hold, how long it lasts.</summary>
    private static (string pic, string glyph, Item item, string val, string title, string tip, Col col) FuelChip()
    {
        double th = Nuclear.FuelPlants.Values.Sum(f => f.ThKg), u = Nuclear.FuelPlants.Values.Sum(f => f.UKg);
        var l = new List<string> { CH("AT THE FUEL SALT PLANTS (lunar)") };
        l.Add(CK("thorium (ThF4)", $"{th * 1000:0} g", new Col(120, 220, 160)));
        l.Add(CK("uranium (UF4)", $"{u * 1000:0} g", new Col(255, 200, 90)));
        l.Add(CK("slag worked", $"{Nuclear.FuelPlants.Values.Sum(f => f.SlagDoneKg) / 1000:0} t"));
        foreach (Site s in Sites.Where(x => x.Bp.Id == "nuke_t4"))
        {
            if (Nuclear.Of(s) is not Reactor r || !r.Delivered) continue;
            l.Add(CH($"IN {s.Name.ToUpperInvariant()}'S SALT"));
            l.Add(CB(r.ThKg / Reactor.ThCapKg, new Col(120, 220, 160), "thorium", $"{r.ThKg:0} kg"));
            l.Add(CK("U-233 (bred)", $"{r.U233Kg:0.0} kg", new Col(255, 200, 90)));
            l.Add(CK("lasts at this power", double.IsInfinity(r.ThDaysLeft) ? "not burning" : r.ThDaysLeft > 730 ? $"{r.ThDaysLeft / 365:0} years" : $"{r.ThDaysLeft:0} days"));
        }
        return ("", "drop", Item.None, $"{(th + u) * 1000:0} g", "NUCLEAR FUEL", string.Join("\n", l), new Col(120, 220, 160));
    }

    // ------------------------------------------------------------------ the control room panel
    private static bool ReactorPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (_reactor == 0) return false;
        Site? s = Sites.FirstOrDefault(x => x.Id == _reactor);
        if (s == null || Nuclear.Of(s) is not Reactor r || !Rects.TryGetValue(PColony, out var cr)) { _reactor = 0; return false; }
        const float w = 640, h = 640;
        float2 p = VP0;
        float x0 = cr.a.X - w - 12 >= p.X + 2 ? cr.a.X - w - 12 : Math.Min(cr.b.X + 12, p.X + VS.X - w - 2);
        float y0 = Math.Clamp(cr.a.Y, p.Y + 2, Math.Max(p.Y + 2, p.Y + VS.Y - h - 2));
        float2 a = Float("reactor", V(x0, y0), V(w, h), 58), b = a + V(w, h);
        _sideRect = (a, b);
        var (st, scol) = ReactorStatus(s, r);
        Glass(dl, a, b, 12, scol, r.Trip.Length > 0 ? Pulse(1.2) : 0);
        Header(dl, a, b, "", scol, "", "", 12, 58);
        bool over = In(a, b);
        double now = KsaBridge.Now;
        if (!Image(dl, "bp_nuke_t4", a + V(12, 12), a + V(76, 58), 255, 5)) Icon(dl, "power", a + V(44, 35), 14, scol);
        Caps(dl, a + V(86, 9), s.Name.ToUpperInvariant() + "  -  CONTROL ROOM", Text, 16, 1.2f);
        Pill(dl, a + V(86, 33), st, scol);
        Txt(dl, a + V(96 + W(st) + 14, 34), Muted, r.PhaseName, 13);
        if (Btn(dl, V(b.X - 40, a.Y + 12), V(b.X - 12, a.Y + 36), "X", Muted)) { _reactor = 0; return true; }
        // the control link: the Earth (1.28 s each way) or a habitat on the reactor's grid
        bool habOk = BasePower.NetOf(s) is BasePower.Net net && net.Sites.Any(x => x.Bp.Habitat && x.Complete);
        if (!habOk) r.FromHabitat = false;
        float ly = a.Y + 64;
        Txt(dl, V(a.X + 14, ly + 5), A(Text, 220), "CONTROL FROM", 12);
        if (Btn(dl, V(a.X + 120, ly), V(a.X + 270, ly + 24), "EARTH  (1.28 s)", Teal, !r.FromHabitat)) r.FromHabitat = false;
        if (Btn(dl, V(a.X + 276, ly), V(a.X + 400, ly + 24), "HABITAT", Teal, r.FromHabitat, habOk)) r.FromHabitat = true;
        if (!habOk && In(V(a.X + 276, ly), V(a.X + 400, ly + 24))) Tip(dl, V(a.X + 276, ly + 28), "HABITAT CONTROL", "needs a finished habitat on the reactor's grid (cabled to it)");
        var q = r.Queue.OrderBy(x => x.at).FirstOrDefault();
        if (r.Queue.Count > 0) Txt(dl, V(a.X + 410, ly + 5), Warn, $"sending {q.cmd.ToUpperInvariant()} ... {Math.Max(0, q.at - now):0.0} s", 12);
        // the commands
        float cy = a.Y + 96;
        bool ok = r.Delivered;
        void Cmd(float x, float wd, string lab, string cmd, Col c, bool en = true)
        {
            if (Btn(dl, V(x, cy), V(x + wd, cy + 28), lab, c, false, en && ok, 13)) { r.Command(cmd, now); BaseUi.Say($"{s.Name}: {lab} {(r.FromHabitat ? "sent from the habitat" : "sent from the Earth: it arrives in 1.3 s")}"); }
        }
        Cmd(a.X + 14, 96, "START", "start", Good, r.Phase is Reactor.Ph.Cold or Reactor.Ph.Drained or Reactor.Ph.Shutdown or Reactor.Ph.Preheat && !r.StartWanted || r.Phase == Reactor.Ph.Shutdown);
        Cmd(a.X + 116, 110, "SHUTDOWN", "shutdown", Warn, r.Phase is Reactor.Ph.Power or Reactor.Ph.Startup);
        Cmd(a.X + 232, 80, "DRAIN", "drain", Teal, r.InCore && r.N < 0.01);
        Cmd(a.X + 318, 110, "RESET TRIP", "reset", Muted, r.Trip.Length > 0);
        Cmd(b.X - 124, 110, "SCRAM", "scram", Bad, r.InCore);
        // the modes
        float my = cy + 36;
        Txt(dl, V(a.X + 14, my + 5), A(Text, 220), "POWER MODE", 12);
        float mx = a.X + 120;
        for (int m = 1; m < Reactor.ModeNames.Length; m++)
        {
            float mw = m == 4 ? 124 : 104;
            if (Btn(dl, V(mx, my), V(mx + mw, my + 24), Reactor.ModeNames[m], m == 4 ? Teal : Accent, r.Mode == m, ok)) r.Command("mode" + m, now);
            mx += mw + 6;
        }
        // the gauges: two columns
        float gy = my + 40, cw = (w - 42) / 2;
        float lx = a.X + 14, rx = a.X + 28 + cw;
        float y1 = gy, y2 = gy;
        void G(ref float y, float x, string label, string val, double f, Col c, string sub = "")
        {
            Txt(dl, V(x, y), Muted, label, 12);
            Txt(dl, V(x + cw - W(val, 15), y - 2), Text, val, 15);
            Bar(dl, V(x, y + 18), cw, 9, f, c);
            if (sub.Length > 0) Txt(dl, V(x, y + 30), A(Muted, 210), sub, 12);
            y += sub.Length > 0 ? 50 : 36;
        }
        double nT = r.InCore ? r.N : 0;
        G(ref y1, lx, "THERMAL POWER", $"{r.ThW / 1e6:0.0} MW  {r.ThW / Reactor.RatedThW * 100:0} %", r.ThW / Reactor.RatedThW, Accent, $"fission {nT * 100:0.0} %  -  decay heat {r.DecayW / 1e6:0.00} MW");
        G(ref y1, lx, "ELECTRICITY TO THE GRID", $"{r.NetW / 1e6:0.0} MWe", Math.Max(0, r.NetW) / (Reactor.RatedThW * Reactor.EtaMax), r.NetW >= 0 ? Good : Bad,
          $"gross {r.GrossW / 1e6:0.0}  house {r.HouseW / 1e6:0.00}{(r.Mode == 4 ? $"  wants {r.FollowW / 1e6:0.0}" : "")} MW");
        // the salt temperature with its marks: freezing, operating, trip
        {
            float y = y1;
            Txt(dl, V(lx, y), Muted, r.InCore ? "FUEL SALT (in the core)" : "FUEL SALT (in the drain tank)", 12);
            string v = $"{r.SaltC:0} C";
            Txt(dl, V(lx + cw - W(v, 15), y - 2), SaltCol(r.SaltC), v, 15);
            Bar(dl, V(lx, y + 18), cw, 9, r.SaltC / 800, SaltCol(r.SaltC));
            foreach (var (t, c) in new[] { (Reactor.FreezeC, Teal), (Reactor.TavgRatedC, Good), (Reactor.TripHighC, Bad) })
            {
                float tx = lx + cw * (float)(t / 800);
                Box(dl, V(tx - 1, y + 15), V(tx + 1, y + 30), c, 0);
            }
            Txt(dl, V(lx, y + 30), A(Muted, 210), $"freezes {Reactor.FreezeC:0}  -  runs {Reactor.TavgRatedC:0}  -  trips {Reactor.TripHighC:0} C", 12);
            y1 += 50;
        }
        // the neutron flux on a log scale (source range to power range)
        double lf = Math.Log10(Math.Max(1e3, r.Flux));
        G(ref y1, lx, "NEUTRON FLUX", $"{r.Flux:0.0e+0} n/cm2 s", (lf - 3) / 12, Teal, r.InCore ? (r.N < 1e-6 ? "source range" : r.N < 0.01 ? "intermediate range" : "power range") : "no salt in the core");
        // the rods: the bar and the six indicators
        {
            float y = y1;
            Txt(dl, V(lx, y), Muted, "CONTROL RODS (withdrawn)", 12);
            string v = $"{r.Rod * 100:0.0} %";
            Txt(dl, V(lx + cw - W(v, 15), y - 2), Text, v, 15);
            for (int k = 0; k < 6; k++)
            {
                float rx0 = lx + k * 22, ry0 = y + 20;
                Box(dl, V(rx0, ry0), V(rx0 + 12, ry0 + 40), PanelLo, 3);
                float hh = 40 * (float)r.Rod;
                if (hh > 0.5f) Box(dl, V(rx0, ry0 + 40 - hh), V(rx0 + 12, ry0 + 40), r.Trip.Length > 0 ? Bad : Warn, 3);
                Frame(dl, V(rx0, ry0), V(rx0 + 12, ry0 + 40), A(Edge, 160), 3);
            }
            Txt(dl, V(lx + 140, y + 22), A(Muted, 210), $"worth {r.RodPcm:0} pcm", 12);
            Txt(dl, V(lx + 140, y + 40), A(Muted, 210), r.Phase is Reactor.Ph.Power or Reactor.Ph.Startup ? "automatic control" : "inserted", 12);
            y1 += 68;
        }
        // reactivity: a bar from -200 to +200 pcm about zero, the period, the balance
        {
            float y = y1;
            Txt(dl, V(lx, y), Muted, "REACTIVITY", 12);
            string v = r.InCore ? $"{r.RhoPcm:+0.0;-0.0;0.0} pcm  ({r.RhoPcm * 1e-5 / Reactor.Beta:+0.00;-0.00;0.00} $)" : "-";
            Txt(dl, V(lx + cw - W(v, 15), y - 2), Text, v, 15);
            Box(dl, V(lx, y + 18), V(lx + cw, y + 27), PanelLo, 4);
            float mid = lx + cw / 2, f = (float)Math.Clamp(r.RhoPcm / 200, -1, 1) * cw / 2;
            if (r.InCore && Math.Abs(f) > 0.5f) Box(dl, V(Math.Min(mid, mid + f), y + 18), V(Math.Max(mid, mid + f), y + 27), r.RhoPcm > 0 ? Warn : Teal, 3);
            Box(dl, V(mid - 1, y + 15), V(mid + 1, y + 30), Text, 0);
            string per = !r.InCore || double.IsInfinity(r.PeriodS) || Math.Abs(r.PeriodS) > 1e5 ? "period: steady (critical)" : r.PeriodS > 0 ? $"period +{r.PeriodS:0} s (rising)" : $"period {r.PeriodS:0} s (falling)";
            Txt(dl, V(lx, y + 30), A(Muted, 210), per, 12);
            Txt(dl, V(lx, y + 46), A(Muted, 210), $"rods {r.RodPcm:0}  T {r.TempPcm:0}  Xe {r.XePcm:0}  fuel {r.FuelPcm:+0} pcm", 12);
            y1 += 66;
        }
        // right column: radiators, xenon, fuel
        G(ref y2, rx, "RADIATOR FIELD", $"{r.Panels} / {r.PanelsMax} panels", r.PanelsMax > 0 ? (double)r.Panels / r.PanelsMax : 0, r.Panels < r.PanelsMax ? Warn : Good,
          $"cap {r.RejectCapW / 1e6:0} MW  rejecting {r.RejectW / 1e6:0} MW  max {r.CapN * 100:0} %");
        G(ref y2, rx, "XENON-135", $"{r.XePcm:0} pcm", r.Xe / 1.6, new Col(190, 140, 255), "sparged out by the off-gas system");
        G(ref y2, rx, "THORIUM IN THE SALT", $"{r.ThKg:0} kg", r.ThKg / Reactor.ThCapKg, new Col(120, 220, 160),
          double.IsInfinity(r.ThDaysLeft) ? "not burning" : $"{(r.ThDaysLeft > 730 ? $"{r.ThDaysLeft / 365:0} years" : $"{r.ThDaysLeft:0} days")} left at this power");
        G(ref y2, rx, "U-233 (FISSILE, BRED)", $"{r.U233Kg:0.0} kg", r.U233Kg / (Reactor.U0Kg * 1.2), new Col(255, 200, 90), $"breeding ratio {Reactor.BreedingRatio:0.00}  -  burning {r.BurnKgPerDay * 1000:0} g/day");
        {
            float y = y2;
            Txt(dl, V(rx, y), Muted, "FUEL HISTORY", 12);
            Txt(dl, V(rx, y + 18), A(Text, 220), $"burnup {r.MWd:#,0} MWd", 13);
            Txt(dl, V(rx, y + 36), A(Muted, 210), $"fed from the Moon: Th {r.ThFedKg:0.00} kg, U {r.UFedKg:0.00} kg", 12);
            Txt(dl, V(rx, y + 54), A(Muted, 210), $"fission products taken out {r.FpRemovedKg:0.0} kg", 12);
            y2 += 76;
        }
        // the alarms
        {
            float y = y2;
            var al = new List<(string, Col)>();
            if (!r.Delivered) al.Add(("NO MODULE: BUILD > POWER > Reactor module (once the cradle is built)", Bad));
            else if (!Nuclear.Online(s)) al.Add(("switchyard not built: its power cannot reach the grid", Warn));
            if (r.Trip.Length > 0) al.Add(($"TRIP: {r.Trip} - RESET TRIP, then START", Bad));
            if (r.RadLimited) al.Add(($"LIMITED BY THE RADIATORS: {r.Panels} of {r.PanelsMax} panels", Warn));
            if (r.Supply < 0.3 && r.NetW <= 0 && r.Delivered) al.Add(("NO GRID POWER: heaters and pumps off (the salt drains / freezes)", Bad));
            if (r.Phase == Reactor.Ph.Preheat) al.Add(($"preheating: {Math.Max(0, Reactor.FreezeC + 50 - r.SaltC) * Reactor.DrainJK / Math.Max(1, r.Supply * Reactor.PreheatW) / 3600 + (r.SaltC <= Reactor.FreezeC + 0.01 ? (Reactor.LatentJ - r.MeltJ) / Math.Max(1, r.Supply * Reactor.PreheatW) / 3600 : 0):0.0} h to molten (1.2 MW heaters)", Warn));
            int lines = 0;
            foreach (var (t, c) in al)
                foreach (string ln in Wrap(t, cw))
                {
                    if (++lines > 4) break;
                    Txt(dl, V(rx, y), c, ln, 12);
                    y += 16;
                }
        }
        // the event log
        float ey = b.Y - 108;
        Box(dl, V(a.X + 12, ey - 6), V(b.X - 12, ey - 5), new Col(120, 150, 185, 70), 0);
        Caps(dl, V(a.X + 14, ey), "EVENTS", Teal, 12, 1.4f);
        for (int i = 0; i < Math.Min(5, r.Events.Count); i++)
            Txt(dl, V(a.X + 14, ey + 17 + i * 17), i == 0 ? A(Text, 230) : Muted, r.Events[i].Length > 92 ? r.Events[i][..92] : r.Events[i], 12);
        if (_free && ImGui.IsKeyPressed(ImGuiKey.Escape)) _reactor = 0;
        return over;
    }
}
