using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game.Poll;

/// <summary>One line of a poll. Level: -1 not looked at yet, 0 being looked at, 1 GO, 2 GO with something to know, 3 NO GO.</summary>
internal readonly record struct PollRow(string Label, string Value, int Level);

/// <summary>An engine in the picture of a poll: across the hull, how big its bell, and the same levels; 4, orange: it works, and something was found on it.</summary>
internal readonly record struct PollDot(float Y, float Z, float R, int Level);

/// <summary>
/// The window of a GO / NO GO (user 12-27), as our flight screen looks: what is asked, the engines from below, a line for each thing looked at, and the buttons. Several may be open, side by side,
/// next to the vehicle's own card; its title moves it.
/// </summary>
internal sealed class PollPanel
{
    internal const float Width = 400;
    private static readonly Col Ink = new(9, 11, 14, 236), Line = new(255, 255, 255, 34), LineHi = new(255, 255, 255, 90), White = new(236, 239, 242, 255), Grey = new(150, 157, 166, 255),
        Dim = new(112, 119, 128, 255), Blue = new(78, 160, 255, 255), Go = new(96, 222, 128, 255), No = new(244, 86, 72, 255), Mind = new(250, 192, 64, 255), Doubt = new(255, 150, 40, 255);
    internal static Col Of(int level) => level switch { 1 => Go, 2 => Mind, 3 => No, 4 => Doubt, 0 => Blue, _ => new Col(255, 255, 255, 60) };

    public string Title = "", Left = "";
    public string[] Text = Array.Empty<string>();
    public IReadOnlyList<PollRow> Rows = Array.Empty<PollRow>();
    public IReadOnlyList<PollDot> Dots = Array.Empty<PollDot>(), Dots2 = Array.Empty<PollDot>();
    /// <summary>What it says, in colour, above the buttons.</summary>
    public (string text, int level) Verdict;
    public readonly List<(string label, string key, int style)> Buttons = new();          // style 0 plain, 1 the one to press, 2 a risk, -1 not to be pressed yet
    private float2 _off;
    private bool _drag;

    private const float Pad = 16, RowH = 23, BtnH = 34;
    internal float Height() => Pad + 20 + 6 + Text.Length * 18 + 8 + (Dots.Count + Dots2.Count > 0 ? 122 : 0) + Rows.Count * RowH + 12 + 24 + (Buttons.Count + 1) / 2 * (BtnH + 8) + Pad - 8;

    /// <summary>The button pressed, "" none. place: how many are open to its left.</summary>
    public string Draw(IGameViewport vp, string id, int place)
    {
        float h = Height();
        float2 a = vp.Position + V(Math.Min(324 + place * (Width + 10), vp.Size.X - Width - 12), 52) + _off;
        float2 fix = V(Math.Clamp(a.X, vp.Position.X - Width + 120, vp.Position.X + vp.Size.X - 120) - a.X, Math.Clamp(a.Y, vp.Position.Y, vp.Position.Y + vp.Size.Y - 60) - a.Y);
        _off += fix; a += fix;
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(V(Width + 1, h + 1));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_poll_" + id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
                                       | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar(2);
        try
        {
            float2 m = ImGui.GetIO().MousePos;
            bool hover = ImGui.IsWindowHovered(), click = hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _drag = false;
            if (click && m.Y < a.Y + Pad + 24) _drag = true;
            if (_drag) _off += ImGui.GetIO().MouseDelta;
            return Paint(ImGui.GetWindowDrawList(), a, h, m, hover, click);
        }
        finally { ImGui.End(); }
    }

    internal string Paint(ImDrawListPtr dl, float2 a, float h, float2 m, bool hover, bool click)
    {
        float2 b = a + V(Width, h);
        float l = a.X + Pad, r = b.X - Pad, y = a.Y + Pad;
        string pressed = "";
        dl.AddRectFilled(a, b, Ink, 0);
        dl.AddRect(a, b, Line, 0, ImDrawFlags.None, 1);
        dl.AddRectFilled(a, V(a.X + 3, b.Y), Of(Verdict.level), 0);
        Txt(dl, V(l, y - 2), White, MissionMenu.Fit(Title, r - l - W(Left, 13) - 12, 18), 18);
        Txt(dl, V(r - W(Left, 13), y + 1), Grey, Left, 13);
        y += 26;
        foreach (string t in Text) { Txt(dl, V(l, y), Grey, MissionMenu.Fit(t, r - l, 13), 13); y += 18; }
        y += 2;
        dl.AddLine(V(l, y), V(r, y), Line, 1);
        y += 6;
        if (Dots.Count + Dots2.Count > 0)
        {
            bool both = Dots.Count > 0 && Dots2.Count > 0;
            if (Dots.Count > 0) Cluster(dl, V(both ? l + 92 : (l + r) / 2, y + 57), 54, Dots);
            if (Dots2.Count > 0) Cluster(dl, V(both ? r - 92 : (l + r) / 2, y + 57), 46, Dots2);
            y += 122;
        }
        foreach (PollRow o in Rows)
        {
            float cy = y + RowH / 2;
            Col c = Of(o.Level);
            if (o.Level < 0) dl.AddCircle(V(l + 5, cy), 4, c, 16, 1.5f); else dl.AddCircleFilled(V(l + 5, cy), 4.5f, c, 16);
            Txt(dl, V(l + 18, cy - 9), o.Level < 0 ? Dim : o.Level == 3 ? No : White, o.Label, 13);
            string v = MissionMenu.Fit(o.Value, r - l - 30 - W(o.Label, 13), 13);
            Txt(dl, V(r - W(v, 13), cy - 9), o.Level is 2 or 3 ? c : o.Level < 0 ? Dim : Grey, v, 13);
            y += RowH;
        }
        y += 8;
        Txt(dl, V(l, y), Of(Verdict.level), MissionMenu.Fit(Verdict.text, r - l, 14), 14);
        y += 26;
        for (int k = 0; k < Buttons.Count; k++)
        {
            var (label, key, style) = Buttons[k];
            bool alone = k == Buttons.Count - 1 && k % 2 == 0;
            float w = alone ? r - l : (r - l - 8) / 2;
            float2 p = V(k % 2 == 0 ? l : l + w + 8, y + k / 2 * (BtnH + 8)), q = p + V(w, BtnH);
            bool over = hover && m.X >= p.X && m.X <= q.X && m.Y >= p.Y && m.Y <= q.Y;
            if (style < 0) over = false;
            Col c = style == 2 ? No : style < 0 ? Dim : White;
            if (style == 1) dl.AddRectFilled(p, q, over ? new Col(110, 178, 255, 255) : Blue, 0);
            else { dl.AddRectFilled(p, q, style == 2 ? new Col(244, 86, 72, (byte)(over ? 60 : 22)) : new Col(255, 255, 255, (byte)(over ? 26 : 8)), 0); dl.AddRect(p, q, style == 2 ? No : over ? LineHi : Line, 0, ImDrawFlags.None, 1); }
            string s = MissionMenu.Fit(label, w - 12, 13);
            Txt(dl, V((p.X + q.X - W(s, 13)) / 2, p.Y + BtnH / 2 - 9), style == 1 ? new Col(6, 14, 26, 255) : c, s, 13);
            if (over && click) pressed = key;
        }
        return pressed;
    }

    private static void Cluster(ImDrawListPtr dl, float2 c, float size, IReadOnlyList<PollDot> dots)
    {
        float y0 = dots.Average(d => d.Y), z0 = dots.Average(d => d.Z), far = dots.Max(d => MathF.Sqrt((d.Y - y0) * (d.Y - y0) + (d.Z - z0) * (d.Z - z0)) + d.R), k = (size - 3) / far;
        dl.AddCircle(c, size, LineHi, 56, 1.5f);
        foreach (PollDot d in dots)
        {
            float2 p = c + V((d.Z - z0) * k, (d.Y - y0) * k);
            float r = Math.Max(d.R * k * 0.86f, 2.5f);
            Col q = Of(d.Level);
            if (d.Level < 0) { dl.AddCircle(p, r, q, 18, 1.2f); continue; }
            dl.AddCircleFilled(p, r, new Col(q.R, q.G, q.B, (byte)(d.Level == 1 ? 90 : d.Level == 4 ? 230 : 170)), 18);
            if (d.Level == 4) dl.AddCircle(p, r + 3, q, 20, 1.6f);
            dl.AddCircle(p, r, q, 18, 1.4f);
            if (d.Level == 3) { dl.AddLine(p - V(r, r) * 0.6f, p + V(r, r) * 0.6f, White, 1.5f); dl.AddLine(p + V(-r, r) * 0.6f, p + V(r, -r) * 0.6f, White, 1.5f); }
        }
    }
}
