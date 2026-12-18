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
        if (ImGui.Begin("KittenPlasma", ref open))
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
            changed |= Slider("Glow starts at (kW/m2)", s.GlowStartFlux / 1000, 1, 300, v => s.GlowStartFlux = v * 1000);
            changed |= Slider("Full glow at (kW/m2)", s.GlowFullFlux / 1000, 50, 2000, v => s.GlowFullFlux = v * 1000);
            changed |= Slider("Ionises above (m/s)", s.IonisationSpeed, 1000, 6000, v => s.IonisationSpeed = v);
        }
        if (ImGui.CollapsingHeader("Flow streaks"))
        {
            float cnt = s.StreakCount;
            if (ImGui.SliderFloat("Streaks per vehicle", ref cnt, 0, 256)) { s.StreakCount = (int)cnt; changed = true; }
            changed |= Slider("Streak length (x trail)", s.StreakLength, 0.05f, 2, v => s.StreakLength = v);
            changed |= Slider("Streak width (m)", s.StreakWidth, 0.02f, 2, v => s.StreakWidth = v);
            changed |= Slider("Streak brightness (x)", s.StreakBrightness, 0, 4, v => s.StreakBrightness = v);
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
        if (ImGui.CollapsingHeader("Colours"))
        {
            bool pc = s.PlanetColors;
            if (ImGui.Checkbox("Colour from the planet's air", ref pc)) { s.PlanetColors = pc; changed = true; }
            changed |= Color("Glow", s.GlowColor);
            changed |= Color("Hot glow", s.HotGlowColor);
            changed |= Color("Trail", s.TrailColor);
            changed |= Color("Outer trail", s.TrailColor2);
            changed |= Color("Wrap rim", s.WrapColor);
            changed |= Color("Tail", s.TailColor);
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
        ImGui.Text($"effect: {FxRenderer.Status}, streaks drawn: {FxRenderer.LastStreaks}");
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
