using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KittenPlasma;

/// <summary>Menu entry and the KittenPlasma window.</summary>
internal static class Window
{
    public static void DrawMenu()
    {
        if (!ImGui.BeginMenu("KittenPlasma")) return;
        try
        {
            var s = Settings.Current;
            bool on = s.Enabled;
            if (ImGui.MenuItem("Re-entry plasma", "", ref on)) { s.Enabled = on; Settings.Save(); }
            bool w = s.WindowVisible;
            if (ImGui.MenuItem("KittenPlasma window", "", ref w)) { s.WindowVisible = w; Settings.Save(); }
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
        ImGui.SetNextWindowSize(new float2(520, 520), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("KittenPlasma", ref open) & WinSize.Keep("plasma"))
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
        if (ImGui.Checkbox("Re-entry plasma", ref on)) { s.Enabled = on; changed = true; }
        changed |= Slider("Brightness (x)", s.Brightness, 0, 4, v => s.Brightness = v);
        changed |= Slider("Gas density (x)", s.Density, 0, 4, v => s.Density = v);
        changed |= Slider("Wake length (x)", s.WakeLength, 0, 4, v => s.WakeLength = v);
        if (ImGui.CollapsingHeader("When it glows"))
        {
            changed |= Slider("Glow starts at (kW/m2)", s.GasStartFlux / 1000, 0.5f, 50, v => s.GasStartFlux = v * 1000);
            changed |= Slider("Full glow at (kW/m2)", s.GasFullFlux / 1000, 20, 500, v => s.GasFullFlux = v * 1000);
            changed |= Slider("Ionises above (m/s)", s.IonisationSpeed, 1000, 6000, v => s.IonisationSpeed = v);
        }
        if (ImGui.CollapsingHeader("Re-entry gas"))
        {
            changed |= Slider("Gas brightness (x)", s.GasBrightness, 0, 4, v => s.GasBrightness = v);
            changed |= Slider("Gas thickness (x)", s.GasThickness, 0.3f, 3, v => s.GasThickness = v);
        }
        if (ImGui.CollapsingHeader("Vapour collars (transonic)"))
        {
            bool ve = s.VaporEnabled;
            if (ImGui.Checkbox("Vapour collars near Mach 1", ref ve)) { s.VaporEnabled = ve; changed = true; }
            changed |= Slider("Vapour brightness (x)", s.VaporBrightness, 0, 8, v => s.VaporBrightness = v);
            changed |= Slider("Vapour opacity (x)", s.VaporOpacity, 0, 3, v => s.VaporOpacity = v);
            changed |= Slider("Air humidity (x typical)", s.VaporHumidity, 0, 1.5f, v => s.VaporHumidity = v);
            bool vs = s.VaporShells;
            if (ImGui.Checkbox("Sheets on the pieces (flaps, fins) - costly", ref vs)) { s.VaporShells = vs; changed = true; }
            float mc = s.VaporMaxCollars;
            if (ImGui.SliderFloat("Collars per vehicle", ref mc, 1, 6, "%.0f")) { s.VaporMaxCollars = (int)Math.Round(mc); changed = true; }
            changed |= Slider("Test: force Mach (0 = off)", s.VaporForceMach, 0, 2, v => s.VaporForceMach = v < 0.05f ? 0 : v);
            ImGui.Text($"collars drawn: {FxRenderer.LastCollars}");
            foreach (var vv in Vapor.Render) ImGui.TextWrapped($"'{vv.Vehicle.Id}' {vv.Status}");
        }
        if (ImGui.CollapsingHeader("Raptor glow and frost"))
        {
            bool rl = s.RaptorLook;
            if (ImGui.Checkbox("Realistic Raptor plumes (Raptor 3 look)", ref rl)) { s.RaptorLook = rl; changed = true; }
            bool rf = s.RaptorFold;
            if (ImGui.Checkbox("Raptor plumes fold back in the wind (KSA's effect)", ref rf)) { s.RaptorFold = rf; changed = true; }
            bool eg = s.EngineGlow;
            if (ImGui.Checkbox("Hot powerheads (rise with burn time, fade when off)", ref eg)) { s.EngineGlow = eg; changed = true; }
            changed |= Slider("Glow brightness (x)", s.EngineGlowBrightness, 0, 4, v => s.EngineGlowBrightness = v);
            bool ef = s.EngineFrost;
            if (ImGui.Checkbox("Frost on the cold engines on the pad", ref ef)) { s.EngineFrost = ef; changed = true; }
            changed |= Slider("Frost opacity (x)", s.EngineFrostOpacity, 0, 2, v => s.EngineFrostOpacity = v);
            ImGui.TextWrapped(EngineGlow.Status);
            bool hs = s.HotStageScorch;
            if (ImGui.Checkbox("Hot staging marks on the booster dome", ref hs)) { s.HotStageScorch = hs; changed = true; }
            changed |= Slider("Marks opacity (x)", s.ScorchOpacity, 0, 2, v => s.ScorchOpacity = v);
            changed |= Slider("Splash flames brightness (x)", s.SplashBrightness, 0, 3, v => s.SplashBrightness = v);
            ImGui.TextWrapped(HotStageScorch.Status);
        }
        if (ImGui.CollapsingHeader("Launch pad steam and water"))
        {
            bool pv = s.PadVolumes;
            if (ImGui.Checkbox("Simulated steam and water (off: the game's particles)", ref pv)) { s.PadVolumes = pv; changed = true; }
            changed |= Slider("Steam amount (x)", s.PadSteamAmount, 0, 2, v => s.PadSteamAmount = v);
            changed |= Slider("Steam thickness (x)", s.PadSteamDensity, 0.2f, 3, v => s.PadSteamDensity = v);
            changed |= Slider("Steam brightness (x)", s.PadSteamBrightness, 0.2f, 2, v => s.PadSteamBrightness = v);
            changed |= Slider("Water opacity (x)", s.PadWater, 0, 1, v => s.PadWater = v);
            ImGui.TextWrapped(PadFx.Status);
        }
        if (ImGui.CollapsingHeader("Colours"))
        {
            bool pc = s.PlanetColors;
            if (ImGui.Checkbox("Colour from the planet's air", ref pc)) { s.PlanetColors = pc; changed = true; }
            changed |= Color("On the hull", s.GasHotColor);
            changed |= Color("Gas layer", s.GasColor);
            changed |= Color("Outskirts", s.GasOuterColor);
            if (s.UseVolumes)
            {
                changed |= Color("Volume core", s.CoreColor);
                changed |= Color("Volume shock layer", s.LayerColor);
                changed |= Color("Volume wake", s.WakeColor);
            }
        }
        if (ImGui.Button("Reset to defaults")) { Settings.ResetToDefaults(); return; }
        ImGui.SeparatorText("Status");
        ImGui.Text("raymarcher: " + PlasmaShader.Status);
        ImGui.Text($"effect: {FxRenderer.Status}, vehicles with gas drawn: {FxRenderer.LastGas}");
        if (s.UseVolumes) ImGui.Text($"volumes drawn last frame: {Plasma.LastSegments}");
        int n = 0;
        foreach (var pv in Plasma.All) { n++; ImGui.TextWrapped($"'{pv.Vehicle.Id}' {pv.Status} | {Palette.Name(pv.Parent)}"); }
        if (n == 0) ImGui.Text("No vehicle hot enough for plasma.");
        if (changed) Settings.Save();
    }

    private static bool Slider(string label, float value, float min, float max, Action<float> set)
    {
        float v = value;
        if (!ImGui.SliderFloat(label, ref v, min, max)) return false;
        set(v);
        return true;
    }

    private static bool Color(string label, float[] c)
    {
        if (c.Length < 3) return false;
        float r = c[0], g = c[1], b = c[2];
        bool ch = false;
        ImGui.Text(label);
        ImGui.PushID(label);
        ch |= ImGui.SliderFloat("R", ref r, 0, 1);
        ch |= ImGui.SliderFloat("G", ref g, 0, 1);
        ch |= ImGui.SliderFloat("B", ref b, 0, 1);
        ImGui.PopID();
        if (ch) { c[0] = r; c[1] = g; c[2] = b; }
        return ch;
    }
}
