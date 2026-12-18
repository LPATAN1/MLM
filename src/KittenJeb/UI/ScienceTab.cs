using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    /// <summary>CIENCIA (user 12-14): the surface science - points, the station networks, what is set out, the samples, the missions (phase 5: goals only).</summary>
    private static void DrawScience(Vehicle v)
    {
        Gui.Row("Science", $"{SciLedger.Points:0} points", in Gui.Green);
        Gui.Row("Samples on Earth", $"{SciLedger.ReturnedKg:0.00} kg");
        if (SciWorld.MsgFresh) Gui.TextColored(in Gui.Yellow, SciWorld.Msg);

        ImGui.SeparatorText(Lang.S("Stations"));
        if (SciWorld.Nets.Count == 0) Gui.TextColored(in Gui.Muted, "No network: deploy the central station and connect things with cables.");
        foreach (SciWorld.Net n in SciWorld.Nets)
        {
            if (!n.HasStation)
            {
                Gui.Row($"Network without a station ({n.Members.Count} devices)", n.Live ? $"{n.GenW:0} W / {n.LoadW:0} W" : "NO POWER", n.Live ? Gui.Yellow : Gui.Red);
                if (n.CapJ > 0) Gui.Row("  Batteries", $"{n.StoreJ / 3.6e6:0.00} of {n.CapJ / 3.6e6:0.0} kWh");
                Gui.TextColored(in Gui.Muted, "  Powered, but without a central station the data does not reach Earth.");
                continue;
            }
            Gui.Row($"Station {n.Station.Id}", n.Live ? $"{n.GenW:0} W / {n.LoadW:0} W" : "NO POWER", n.Live ? Gui.Green : Gui.Red);
            if (n.CapJ > 0) Gui.Row("  Batteries", $"{n.StoreJ / 3.6e6:0.00} of {n.CapJ / 3.6e6:0.0} kWh");
            Gui.Row("  Earth", double.IsNaN(n.EarthEl) ? "?" : $"{n.EarthEl * 180 / Math.PI:0.0}° above the horizon", n.EarthEl > 0 ? Gui.Green : Gui.Yellow);
        }

        ImGui.SeparatorText(Lang.S("Set out on the ground"));
        var ground = SciWorld.Things.Where(t => t.W == Where.Ground && SciCatalog.Of(t.K).Instrument).ToList();
        if (ground.Count == 0) Gui.TextColored(in Gui.Muted, "Nothing yet: the kit is in the science cabinets of the HLS's airlock deck.");
        foreach (Thing t in ground)
        {
            KindDef d = SciCatalog.Of(t.K);
            string st = !t.Deployed ? "not set up" : d.Cable && !t.Powered ? "NOT CONNECTED" : d.Cable && !t.Linked ? "powered, no station" : t.Data > 0 ? $"{t.Data:0.0} pts" : "ready";
            Gui.Row(d.Name, $"{st}{(t.Deployed && t.Quality > 0 ? $"  ({t.Quality * 100:0} %)" : "")}", !t.Deployed || d.Cable && !t.Powered ? Gui.Yellow : Gui.Green);
        }

        ImGui.SeparatorText(Lang.S("Samples"));
        int bags = SciWorld.Samples.Count(s => s.Holder.Length > 0 && !s.Returned), boxed = SciWorld.Samples.Count(s => s.Box >= 0 && !s.Returned), home = SciWorld.Samples.Count(s => s.Returned);
        Gui.Row("In bags on the suit", $"{bags}");
        Gui.Row("In boxes", $"{boxed} ({SciWorld.Samples.Where(s => s.Box >= 0 && !s.Returned).Sum(s => s.Kg):0.00} kg)");
        Gui.Row("On Earth", $"{home}");
        foreach (SciCatalog.Rock r in Enum.GetValues<SciCatalog.Rock>())
        {
            var list = SciWorld.Samples.Where(s => s.Type == r).ToList();
            if (list.Count > 0) Gui.Row($"  {SciCatalog.RockName(r)}", $"{list.Count} ({list.Sum(s => s.Kg):0.00} kg)");
        }

        // phase 5 (user 12-14): the science helps the colony's research - lab-days on a research, permanent upgrades
        ImGui.SeparatorText(Lang.S("Science for the colony (RTS mode research)"));
        Gui.Row("Points to spend", $"{SciLedger.Bank:0}", in Gui.Green);
        Gui.TextColored(in Gui.Muted, $"{SciLedger.PtsPerLabDay:0} points = 1 lab day. The robots still carry the materials.");
        bool auto = SciLedger.Auto;
        if (ImGui.Checkbox(Lang.S("Spend them by themselves on the first research in the queue##sci_auto"), ref auto)) SciLedger.Auto = auto;
        if (SciLedger.Target() is Game.Base.ResearchNode tn)
        {
            var pr = Game.Base.Research.Of(tn.Id);
            double daysLeft = Math.Max(0, tn.Days - pr.Days);
            Gui.Row($"Now: {tn.Name}", $"{daysLeft:0.0} lab days to go");
            if (ImGui.Button(Lang.S("Spend 1000 points (1 day)##sci_s50"))) SciLedger.Spend(1000, tn.Id);
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("Spend all it needs##sci_sall"))) SciLedger.Spend(SciLedger.Bank, tn.Id);
            int mat = Game.Base.Research.CostItems(tn);
            Gui.TextColored(in Gui.Muted, mat > 0 ? $"  It also needs {Math.Max(0, mat - pr.Used)} loads of material at the lab." : "  It needs no materials: science alone can finish it.");
        }
        else Gui.TextColored(in Gui.Muted, "Put research in the RTS mode's queue to spend the points on it.");
        Gui.Row("Faster labs", $"+{SciLedger.SpeedLv * 10} %  (level {SciLedger.SpeedLv}/{SciLedger.SpeedMax})");
        if (SciLedger.SpeedLv < SciLedger.SpeedMax)
        {
            ImGui.SameLine();
            if (ImGui.Button(Lang.S($"Upgrade: {SciLedger.SpeedPrice:0} pts##sci_spd"))) { if (!SciLedger.BuySpeed()) SciWorld.Say("Not enough science points."); }
        }
        Gui.Row("Cheaper research", $"-{SciLedger.CostLv * 10} % of materials  (level {SciLedger.CostLv}/{SciLedger.CostMax})");
        if (SciLedger.CostLv < SciLedger.CostMax)
        {
            ImGui.SameLine();
            if (ImGui.Button(Lang.S($"Upgrade: {SciLedger.CostPrice:0} pts##sci_cst"))) { if (!SciLedger.BuyCost()) SciWorld.Say("Not enough science points."); }
        }

        ImGui.SeparatorText(Lang.S("Missions (they pay points for the research)"));
        foreach (SciLedger.Mission m in SciLedger.Missions)
        {
            double p = 0;
            try { p = Math.Clamp(m.Progress(), 0, 1); } catch { }
            bool paid = SciLedger.Paid.Contains(m.Id);
            Gui.Row(m.Name, paid ? "done" : $"{p * 100:0} %", p >= 1 ? Gui.Green : Gui.Muted);
            if (ImGui.IsItemHovered()) Gui.SetTooltip($"{m.Goal}\nReward: {m.Research * 100:0} points for the colony's research");
        }

        // practice (user 12-14, the new mini games): each one on the kitten flown now, with pretend pieces - nothing in the kit changes
        ImGui.SeparatorText(Lang.S("Try the mini games (practice: it does not change the kit)"));
        if (v is not KittenEva k || k.Parent is not Celestial body) Gui.TextColored(in Gui.Muted, "Take a kitten outside to the surface to try them.");
        else
        {
            double3 at = SciFrames.Ccf(k);
            Thing Fake(Kind kind) => new() { Id = -100 - (int)kind, K = kind, W = Where.Ground, Body = body.Id, At = at };
            (string, Func<SciGames.Mini>)[] games =
            {
                ("RTG: fuel", () => new SciGames.Fuel(Fake(Kind.Rtg), Fake(Kind.RtgCask))),
                ("Seismometer: level and turn", () => new SciGames.Level(Fake(Kind.Seismo), true)),
                ("Central station", () => new SciGames.StationSetup(Fake(Kind.Station))),
                ("Retroreflector", () => new SciGames.Aim(Fake(Kind.Retro), "Earth", true)),
                ("Solar panel", () => new SciGames.Aim(Fake(Kind.Solar), "Sol", true)),
                ("Magnetometer", () => new SciGames.Booms(Fake(Kind.Magneto))),
                ("Plants", () => new SciGames.Plants(Fake(Kind.Leaf))),
                ("Drill", () => new SciGames.Drill(Fake(Kind.HeatFlow), at)),
                ("Core tube", () => new SciGames.Hammer(Fake(Kind.CoreTube))),
                ("Scoop", () => new SciGames.Scoop(false)),
                ("Rake", () => new SciGames.Rake()),
                ("Tongs", () => new SciGames.Tongs(new RockSpot { Key = "practice", R = SciCatalog.Rock.Basalt, At = at, Scale = 1 }, true)),
                ("Dielectric probe", () => new SciGames.Probe(Fake(Kind.LdaBox))),
            };
            for (int i = 0; i < games.Length; i++)
            {
                if (i % 3 != 0) ImGui.SameLine();
                if (ImGui.Button(Lang.S(games[i].Item1 + "##sci_practice" + i), new float2(190, 0)))
                {
                    SciGames.Mini g = games[i].Item2();
                    g.Practice = true;
                    SciGames.Start(g, k, at);
                }
            }
        }

        ImGui.SeparatorText(Lang.S("Log"));
        foreach (var e in SciLedger.Events.AsEnumerable().Reverse().Take(8))
            Gui.TextColored(in Gui.Muted, $"{Dur.Of(Math.Max(0, Game.KsaBridge.Now - e.t))} ago: {e.what} +{e.pts:0.0}");
    }
}
