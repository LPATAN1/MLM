using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenIce;

/// <summary>Menu entry and the KittenIce window: switches, rates, live status and the tank geometry.</summary>
internal static class Window
{
    public static void DrawMenu()
    {
        if (!ImGui.BeginMenu("KittenIce")) return;
        try
        {
            var s = Settings.Current;
            bool on = s.Enabled;
            if (ImGui.MenuItem("Tank ice", "", ref on)) { s.Enabled = on; Settings.Save(); }
            bool w = s.WindowVisible;
            if (ImGui.MenuItem("KittenIce window", "", ref w)) { s.WindowVisible = w; Settings.Save(); }
        }
        finally
        {
            ImGui.EndMenu();
        }
    }

    public static void Draw()
    {
        var s = Settings.Current;
        if (!s.WindowVisible) return;
        ImGui.SetNextWindowSize(new float2(560, 640), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("KittenIce", ref open) & WinSize.Keep("ice"))
        {
            try { Body(); }
            catch (Exception ex) { ImGui.Text("error: " + ex.Message); Log.Debug("UI: " + ex); }
        }
        ImGui.End();
        if (!open) { s.WindowVisible = false; Settings.Save(); }
    }

    private static void Body()
    {
        var s = Settings.Current;
        bool changed = false;
        bool on = s.Enabled;
        if (ImGui.Checkbox("Tank ice", ref on)) { s.Enabled = on; changed = true; }
        ImGui.SameLine();
        bool bands = s.ShowBands;
        if (ImGui.Checkbox("Show tank bands (LOX blue, CH4 green)", ref bands)) { s.ShowBands = bands; changed = true; }
        changed |= Slider("Frost strength", s.Strength, 0, 1, v => s.Strength = v);
        changed |= Slider("Shedding speed (x)", s.ShedScale, 0, 5, v => s.ShedScale = v);
        changed |= Slider("Ice particles (x)", s.ParticleScale, 0, 5, v => s.ParticleScale = v);
        changed |= Slider("Particle size (x)", s.ParticleSize, 0.2f, 4, v => s.ParticleSize = v);

        ImGui.SeparatorText("Re-entry wear");
        bool wear = s.Wear;
        if (ImGui.Checkbox("Scuffed tiles and heat colours on flown ships", ref wear)) { s.Wear = wear; changed = true; }
        ImGui.TextWrapped(KittenIce.Wear.Status);

        ImGui.SeparatorText("Shader");
        ImGui.Text("vertex: " + IceShader.VertStatus);
        ImGui.Text("fragment: " + IceShader.FragStatus);
        ImGui.Text("pre-pass: " + IceShader.PrePassStatus);

        ImGui.SeparatorText("Parts with ice");
        int n = 0;
        foreach (var ice in IceSystem.All)
        {
            n++;
            ImGui.PushID("ice_" + n);
            ImGui.TextWrapped($"'{ice.Vehicle.Id}' {ice.Status}");
            if (ImGui.SmallButton("Frost it now")) ice.Cover = 1;
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear frost")) ice.Cover = 0;
            ImGui.SameLine();
            if (ImGui.SmallButton("Shake (lift-off)")) ice.Shake = 1;
            ImGui.PopID();
        }
        if (n == 0) ImGui.Text("None loaded (Starship V3 ship / booster cores).");

        if (ImGui.CollapsingHeader("Rates (advanced)"))
        {
            changed |= Slider("Frost forms in (s)", s.FormTime, 5, 600, v => s.FormTime = v);
            changed |= Slider("Dry wall keeps its frost for (s)", s.MeltDelay, 0, 120, v => s.MeltDelay = v);
            changed |= Slider("Then thaws in (s)", s.MeltLag, 1, 60, v => s.MeltLag = v);
            changed |= Slider("Least cover while cold", s.ColdFloor, 0, 1, v => s.ColdFloor = v);
            changed |= Slider("Leftover patches last (s, in air)", s.ResidueTime, 5, 300, v => s.ResidueTime = v);
            changed |= Slider("Loss per s per g over 1 g", s.GShed, 0, 0.05f, v => s.GShed = v);
            changed |= Slider("Loss per s when shaken", s.ShakeShed, 0, 0.3f, v => s.ShakeShed = v);
            changed |= Slider("Loss per s at 30 kPa", s.AirShed, 0, 0.05f, v => s.AirShed = v);
            changed |= Slider("Sublimates in vacuum in (s)", s.SublimationTime, 60, 7200, v => s.SublimationTime = v);
            changed |= Slider("Chunks per m2", s.ChunksPerM2, 0, 20, v => s.ChunksPerM2 = v);
            changed |= Slider("No particles above warp", s.MaxParticleWarp, 1, 100, v => s.MaxParticleWarp = v);
        }

        if (ImGui.CollapsingHeader("Tank geometry (hull frame, m)"))
        {
            ImGui.TextWrapped("Heights along the hull axis. Wall = where the liquid touches the hull. Dome below > 0: the tank goes below its wall "
                              + "(aft dome, common-dome pocket). Dome above > 0: forward dome; < 0: the dome of the tank above hangs into this one.");
            bool geo = false;
            foreach (var def in PartDefs.All)
            {
                ImGui.PushID("def_" + def.PartId);
                if (ImGui.TreeNode(def.PartId))
                {
                    double r = def.HullRadius;
                    if (Input("Hull radius", ref r)) { def.HullRadius = r; geo = true; }
                    double rm = def.FrostMaxRadius;
                    if (Input("Frost max radius", ref rm)) { def.FrostMaxRadius = rm; geo = true; }
                    double a0 = def.TilesFromDeg, a1 = def.TilesToDeg;
                    if (Input("Tiles from (deg)", ref a0)) { def.TilesFromDeg = a0; geo = true; }
                    if (Input("Tiles to (deg)", ref a1)) { def.TilesToDeg = a1; geo = true; }
                    int t = 0;
                    foreach (var tank in def.Tanks)
                    {
                        ImGui.PushID("t" + t++);
                        ImGui.Text(tank.Substance);
                        double v;
                        v = tank.WallBottom; if (Input("Wall bottom", ref v)) { tank.WallBottom = v; geo = true; }
                        v = tank.WallTop; if (Input("Wall top", ref v)) { tank.WallTop = v; geo = true; }
                        v = tank.DomeBelow; if (Input("Dome below", ref v)) { tank.DomeBelow = v; geo = true; }
                        v = tank.DomeAbove; if (Input("Dome above", ref v)) { tank.DomeAbove = v; geo = true; }
                        ImGui.PopID();
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            if (geo) IceSystem.RefreshProfiles();
            if (ImGui.Button("Save geometry")) PartDefs.Save();
            ImGui.SameLine();
            if (ImGui.Button("Back to the measured V3 values")) { PartDefs.ResetToDefaults(); IceSystem.Clear(); }
        }
        if (changed) Settings.Save();
    }

    private static bool Slider(string label, float value, float min, float max, Action<float> set)
    {
        float v = value;
        if (!ImGui.SliderFloat(label, ref v, min, max)) return false;
        set(v);
        return true;
    }

    private static bool Input(string label, ref double v)
    {
        ImGui.SetNextItemWidth(130);
        return ImGui.InputDouble(label, ref v, 0.1, 1.0, "%.2f") && double.IsFinite(v);
    }
}
