using System;
using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;

namespace KittenJeb.UI;

/// <summary>Small ImGui helpers shared by the tabs.</summary>
internal static class Gui
{
    /// <summary>F2 is hiding the interface (and the user did not ask to keep ours): no window, HUD, prompt or ring of
    /// ours is drawn; everything keeps working underneath (user 12-22: F2 hides ALL the menus).</summary>
    public static bool Hidden => !KSA.Program.DrawUI && !Config.Current.KeepWindowsOnF2;

    public static readonly float4 Green = new(0.35f, 0.9f, 0.45f, 1f);
    public static readonly float4 Yellow = new(1f, 0.85f, 0.3f, 1f);
    public static readonly float4 Red = new(1f, 0.4f, 0.35f, 1f);
    public static readonly float4 Muted = new(0.6f, 0.62f, 0.66f, 1f);
    public static readonly float4 Cyan = new(0.45f, 0.85f, 1f, 1f);
    public static readonly float4 Orange = new(1f, 0.62f, 0.22f, 1f);

    private static bool _dirty;
    private static DateTime _dirtySince;

    public static string F(double v, string fmt = "0.0") =>
        double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "-";

    public static string Dist(double m)
    {
        if (!double.IsFinite(m)) return "-";
        double a = Math.Abs(m);
        if (a >= 1e6) return F(m / 1000, "0") + " km";
        if (a >= 1e4) return F(m / 1000, "0.0") + " km";
        if (a >= 1e3) return F(m / 1000, "0.00") + " km";
        return F(m, "0.0") + " m";
    }

    public static string Time(double s)
    {
        if (!double.IsFinite(s)) return "-";
        bool neg = s < 0;
        s = Math.Abs(s);
        string r = s >= 3600 ? $"{(int)(s / 3600)}h {(int)(s % 3600 / 60):00}m {(int)(s % 60):00}s"
            : s >= 60 ? $"{(int)(s / 60)}m {s % 60:00}s" : F(s, "0.0") + " s";
        return neg ? "-" + r : r;
    }

    // Brutal.ImGui passes TextColored / TextWrapped / SetTooltip text to ImGui as a printf FORMAT string:
    // a stray '%' makes the C runtime abort the whole game. Always go through these escaping wrappers.
    public static string Esc(string? s) => string.IsNullOrEmpty(s) ? "" : s.Replace("%", "%%");

    public static void TextColored(in float4 color, string? text) => ImGui.TextColored(in color, Esc(Lang.S(text)));

    public static void TextWrapped(string? text) => ImGui.TextWrapped(Esc(Lang.S(text)));

    public static void SetTooltip(string? text) => ImGui.SetTooltip(Esc(Lang.S(text)));

    public static void Row(string label, string value)
    {
        Gui.TextColored(in Muted, label);
        ValueColumn(label);
        ImGui.Text(Lang.S(value));
    }

    public static void Row(string label, string value, in float4 color)
    {
        Gui.TextColored(in Muted, label);
        ValueColumn(label);
        Gui.TextColored(in color, value);
    }

    /// <summary>The values' column; a label too long for it pushes its value on (the Spanish ones are longer).</summary>
    private static void ValueColumn(string label) => ImGui.SameLine(Math.Max(170, ImGui.CalcTextSize(Lang.S(label)).X + 20));

    public static bool InputD(string label, ref double value, string format = "%.2f", double step = 0)
    {
        ImGui.SetNextItemWidth(130);
        bool changed = ImGui.InputDouble(Lang.S(label), ref value, step, step * 10, format);
        if (changed) MarkDirty();
        return changed;
    }

    /// <summary>Edits a settings property through getter/setter (settings classes expose properties).</summary>
    public static void Setting(string label, Func<double> get, Action<double> set, string format = "%.2f", double step = 0)
    {
        double v = get();
        if (InputD(label, ref v, format, step) && double.IsFinite(v)) set(v);
    }

    public static void Toggle(string label, Func<bool> get, Action<bool> set)
    {
        bool v = get();
        if (ImGui.Checkbox(Lang.S(label), ref v))
        {
            set(v);
            MarkDirty();
        }
    }

    public static void Tip(string text)
    {
        if (ImGui.IsItemHovered()) Gui.SetTooltip(text);
    }

    public static void MarkDirty()
    {
        if (!_dirty) _dirtySince = DateTime.UtcNow;
        _dirty = true;
    }

    /// <summary>Saves the settings a moment after the last edit.</summary>
    public static void SaveIfDirty()
    {
        if (_dirty && (DateTime.UtcNow - _dirtySince).TotalSeconds > 2)
        {
            _dirty = false;
            Config.Save();
        }
    }
}
