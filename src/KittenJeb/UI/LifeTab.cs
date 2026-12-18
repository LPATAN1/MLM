using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    /// <summary>LIFE (user 12-13): the same life support the HLS cabin screens show, for the vehicle being flown.</summary>
    private static void DrawLife(Vehicle v)
    {
        LifeStatus.Read(v);
        if (!LifeStatus.LsEnabled) { Gui.TextColored(in Gui.Muted, "Life support is off in this game's rules."); return; }
        if (!LifeStatus.Has) { Gui.TextColored(in Gui.Muted, "No habitat on this vehicle."); return; }
        int k = LifeStatus.Kittens;
        float4 Col(double s, bool isShort) => isShort ? Gui.Red : k == 0 ? Gui.Muted : LifeStatus.Level(s) switch { 2 => Gui.Red, 1 => Gui.Yellow, _ => Gui.Green };

        ImGui.SeparatorText(Lang.S("Crew"));
        Gui.Row("Kittens", $"{k} of {LifeStatus.Seats} seats, {LifeStatus.Zones} habitat zone(s)");
        if (k > 0)
        {
            Gui.Row("Lasts", LifeStatus.Span(LifeStatus.WorstS), Col(LifeStatus.WorstS, false));
            Gui.Row("Limited by", LifeStatus.Limit == "" ? "-" : LifeStatus.Limit.ToLowerInvariant());
        }
        Gui.Row("Outside air", LifeStatus.Outside == OutsideAir.Breathable ? "breathable" : "none");

        ImGui.SeparatorText(Lang.S("Stores"));
        Gui.Row("Oxygen", $"{LifeStatus.AirKg:0} kg   {(LifeStatus.AirShort ? "SHORT" : k > 0 ? LifeStatus.Span(LifeStatus.AirS) : "")}", Col(LifeStatus.AirS, LifeStatus.AirShort));
        Gui.Row("Water", $"{LifeStatus.WaterKg:0} kg   {(LifeStatus.WaterShort ? "SHORT" : k > 0 ? LifeStatus.Span(LifeStatus.WaterS) : "")}", Col(LifeStatus.WaterS, LifeStatus.WaterShort));
        Gui.Row("Food", $"{LifeStatus.Meals} meals   {(LifeStatus.FoodShort ? "SHORT" : k > 0 ? LifeStatus.Span(LifeStatus.FoodS) : "")}", Col(LifeStatus.FoodS, LifeStatus.FoodShort));
        Gui.Row("CO2", $"{LifeStatus.Canisters} LiOH canisters   {(LifeStatus.ScrubShort ? "SHORT" : k > 0 ? LifeStatus.Span(LifeStatus.ScrubS) : "")}", Col(LifeStatus.ScrubS, LifeStatus.ScrubShort));
        Gui.Tip("From KSA's life support, with the recycling below counted in: 'lasts' is for the kittens aboard now.");

        ImGui.SeparatorText(Lang.S("ECLSS systems"));
        if (LifeStatus.Systems.Count == 0) { Gui.TextColored(in Gui.Muted, "No recycling: stores only."); return; }
        foreach (var s in LifeStatus.Systems)
        {
            string st = s.Running ? $"running, {s.W:0} W" : s.On ? "NO POWER" : "off";
            Gui.Row(s.Name.ToLowerInvariant(), st, s.Running ? Gui.Green : s.On ? Gui.Red : Gui.Yellow);
            Gui.Tip(s.What.ToLowerInvariant());
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S((s.On ? "OFF" : "ON") + "##ls_" + s.Name))) LifeStatus.Toggle(s);
        }
        Gui.Row("Total", $"{LifeStatus.SystemsW:0} W");
        Gui.Tip("Off or without power, KSA takes the oxygen, water and CO2 canisters from the stores again.");
    }
}
