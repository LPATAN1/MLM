using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KittenJeb.Game.Base;

/// <summary>
/// The HUD's game look (user 11-19: "hagamos una UI super de videojuego y que le mole a la gente"): panels cut at two corners with bright bevels and
/// corner brackets, a header band in the panel's colour with its title in spaced capitals, segmented gauges with a lit leading cell, tags with a
/// status LED (pulsing when something is wrong), buttons that glow under the mouse and flash when pressed, panels that slide in. Every HUD panel
/// draws with these, so the whole HUD speaks one language: colour says the state (green working, blue moving, amber waiting, red a problem,
/// teal information), shape says what can be clicked.
/// </summary>
internal static partial class HudKit
{
    internal static double Clock => Environment.TickCount64 / 1000.0;

    /// <summary>0..1..0 at hz: for what must catch the eye (alarms, an idle lab).</summary>
    internal static float Pulse(double hz = 1.2) => (float)(0.5 + 0.5 * Math.Sin(Clock * Math.PI * 2 * hz));

    // ------------------------------------------------------------------ the cut-corner shape (top-left and bottom-right cut by c)
    private static readonly float2[] Pts = new float2[6];

    private static Span<float2> Cut(float2 a, float2 b, float c)
    {
        c = Math.Max(0, Math.Min(c, Math.Min(b.X - a.X, b.Y - a.Y) / 2));
        Pts[0] = V(a.X + c, a.Y); Pts[1] = V(b.X, a.Y); Pts[2] = V(b.X, b.Y - c); Pts[3] = V(b.X - c, b.Y); Pts[4] = V(a.X, b.Y); Pts[5] = V(a.X, a.Y + c);
        return Pts.AsSpan();
    }

    internal static void CutFill(ImDrawListPtr dl, float2 a, float2 b, float c, Col col)
    {
        if (b.X - a.X < 1 || b.Y - a.Y < 1) return;
        dl.AddConvexPolyFilled(Cut(a, b, c), col);
    }

    /// <summary>A cut-corner fill shaded from top to bottom (or left to right).</summary>
    internal static void CutGrad(ImDrawListPtr dl, float2 a, float2 b, float c, Col c0, Col c1, bool across = false)
    {
        if (b.X - a.X < 1 || b.Y - a.Y < 1) return;
        int v0 = dl.VtxBuffer.Count;
        dl.AddConvexPolyFilled(Cut(a, b, c), c0);
        int v1 = dl.VtxBuffer.Count;
        if (v1 > v0) ImGui.Internal.ShadeVertsLinearColorGradientKeepAlpha(dl, v0, v1, a, across ? V(b.X, a.Y) : V(a.X, b.Y), c0.U, c1.U);
    }

    internal static void CutEdge(ImDrawListPtr dl, float2 a, float2 b, float c, Col col, float t = 1)
    {
        if (b.X - a.X < 1 || b.Y - a.Y < 1) return;
        dl.AddPolyline(Cut(a, b, c), col, ImDrawFlags.Closed, t);
    }

    /// <summary>A game panel: soft shadow, dark glass shaded down, a thin edge in its colour, the cut corners' bevels lit, brackets on the
    /// square corners, a glow line along the top. glow: a halo round it (the panel that needs you).</summary>
    internal static void GamePanel(ImDrawListPtr dl, float2 a, float2 b, Col accent, float c = 12, float glow = 0)
    {
        Shadow(dl, a, b, 4, 95, 10, V(2, 5));
        if (glow > 0.01f)
            for (int i = 3; i >= 1; i--) CutFill(dl, a - V(i * 2.5f, i * 2.5f), b + V(i * 2.5f, i * 2.5f), c + i * 2.5f, A(accent, (byte)(26 * glow)));
        CutGrad(dl, a, b, c, new Col(22, 33, 50, 238), new Col(8, 12, 20, 246));
        // a faint grid in the glass (the screen's texture), every 4 px across the top band only: cheap and it reads as "a display"
        for (float y = a.Y + 3; y < Math.Min(b.Y - 2, a.Y + 30); y += 4) dl.AddLine(V(a.X + Math.Max(2, c - (y - a.Y)) + 1, y), V(b.X - 2, y), new Col(255, 255, 255, 5), 1);
        dl.AddLine(V(a.X + c, a.Y + 1), V(b.X - 1, a.Y + 1), new Col(255, 255, 255, 26), 1);
        CutEdge(dl, a, b, c, A(accent, 78), 1);
        dl.AddLine(V(a.X, a.Y + c), V(a.X + c, a.Y), accent, 2);
        dl.AddLine(V(b.X - c, b.Y), V(b.X, b.Y - c), A(accent, 210), 2);
        float k = Math.Min(14, Math.Min((b.X - a.X) / 5, (b.Y - a.Y) / 3));
        dl.AddLine(V(b.X - k, a.Y), V(b.X, a.Y), accent, 2);
        dl.AddLine(V(b.X, a.Y - 1), V(b.X, a.Y + k), accent, 2);
        dl.AddLine(V(a.X, b.Y - k), V(a.X, b.Y + 1), A(accent, 210), 2);
        dl.AddLine(V(a.X, b.Y), V(a.X + k, b.Y), A(accent, 210), 2);
        Grad(dl, V(a.X + c, a.Y), V(a.X + c + Math.Min(160, (b.X - a.X) * 0.45f), a.Y + 2), A(accent, 240), A(accent, 0), A(accent, 0), A(accent, 240));
    }

    /// <summary>A panel's header band: its colour fading across, an icon, the title in spaced capitals, a rule under it with a lit stub;
    /// something on the right (a count). Returns the y under it.</summary>
    internal static float Header(ImDrawListPtr dl, float2 a, float2 b, string title, Col accent, string icon = "", string right = "", float c = 12, float h = 28)
    {
        int v0 = dl.VtxBuffer.Count;
        float2 hb = V(b.X, a.Y + h);
        dl.AddConvexPolyFilled(HeadPts(a, hb, c), A(accent, 52));
        int v1 = dl.VtxBuffer.Count;
        if (v1 > v0) ImGui.Internal.ShadeVertsLinearColorGradientKeepAlpha(dl, v0, v1, a, V(b.X, a.Y), A(accent, 58).U, A(accent, 4).U);
        float x = a.X + 14;
        if (icon.Length > 0) { Icon(dl, icon, V(x + 7, a.Y + h / 2), 7, accent); x += 21; }
        Caps(dl, V(x, a.Y + h / 2 - 8), title, Text, 13);
        dl.AddLine(V(a.X + 1, a.Y + h), V(b.X - 1, a.Y + h), A(accent, 60), 1);
        Box(dl, V(a.X + 1, a.Y + h - 1), V(a.X + 54, a.Y + h + 1), accent, 0);
        if (right.Length > 0) Txt(dl, V(b.X - 16 - W(right, 12), a.Y + h / 2 - 7), Muted, right, 12);
        return a.Y + h;
    }

    private static Span<float2> HeadPts(float2 a, float2 b, float c)
    {
        c = Math.Max(0, Math.Min(c, (b.Y - a.Y) - 1));
        Pts[0] = V(a.X + c, a.Y); Pts[1] = V(b.X, a.Y); Pts[2] = V(b.X, b.Y); Pts[3] = V(a.X, b.Y); Pts[4] = V(a.X, a.Y + c);
        return Pts.AsSpan(0, 5);
    }

    // ------------------------------------------------------------------ spaced capitals (titles)
    private static readonly string[] Chars = Enumerable.Range(0, 128).Select(i => ((char)i).ToString()).ToArray();

    internal static void Caps(ImDrawListPtr dl, float2 p, string s, Col c, float size, float track = 1.4f)
    {
        float x = p.X;
        foreach (char ch in s)
        {
            string one = ch < 128 ? Chars[ch] : ch.ToString();
            if (ch != ' ') Txt(dl, V(x, p.Y), c, one, size);
            x += W(one, size) + track;
        }
    }

    internal static float CapsW(string s, float size, float track = 1.4f) => W(s, size) + track * Math.Max(0, s.Length - 1);

    // ------------------------------------------------------------------ gauges
    /// <summary>A gauge: segmented cells (the lit ones in its colour with a sheen, the leading one bright), continuous when too thin or short.</summary>
    internal static void Bar(ImDrawListPtr dl, float2 p, float w, float h, double f, Col col, string label = "")
    {
        f = double.IsFinite(f) ? Math.Clamp(f, 0, 1) : 0;
        Box(dl, p - V(1, 1), p + V(w + 1, h + 1), new Col(2, 5, 10, 210), 1);
        if (h < 5 || w < 36)
        {
            Box(dl, p, p + V(w, h), A(col, 34), 0);
            if (f > 0.001) { Box(dl, p, p + V((float)(w * f), h), col, 0); Box(dl, V(p.X + (float)(w * f) - 2, p.Y - 1), V(p.X + (float)(w * f), p.Y + h + 1), new Col(255, 255, 255, 200), 0); }
        }
        else
        {
            const float gap = 2;
            float seg0 = Math.Clamp(h * 0.75f, 4, 8);
            int n = Math.Max(1, (int)((w + gap) / (seg0 + gap)));
            float seg = (w - gap * (n - 1)) / n;
            double fill = f * n;
            int full = (int)fill;
            for (int i = 0; i < n; i++)
            {
                float x = p.X + i * (seg + gap);
                float2 sa = V(x, p.Y), sb = V(x + seg, p.Y + h);
                if (i < full)
                {
                    Box(dl, sa, sb, i == full - 1 && f < 0.999 ? Lighter(col) : col, 0);
                    Box(dl, sa, V(sb.X, p.Y + h * 0.38f), new Col(255, 255, 255, 46), 0);
                }
                else if (i == full && fill - full > 0.04)
                    Box(dl, sa, sb, A(col, (byte)(60 + 160 * (fill - full))), 0);
                else Box(dl, sa, sb, A(col, 26), 0);
            }
            if (f > 0.004 && f < 0.999)
            {
                float ex = p.X + (float)(w * f);
                Box(dl, V(ex - 5, p.Y - 2), V(ex + 2, p.Y + h + 2), A(col, 50), 1);
            }
        }
        if (label.Length > 0) Txt(dl, p + V(6, (h - DefaultSize) / 2), Text, label);
    }

    internal static Col Lighter(Col c) => new((byte)Math.Min(255, c.R + (255 - c.R) / 2), (byte)Math.Min(255, c.G + (255 - c.G) / 2), (byte)Math.Min(255, c.B + (255 - c.B) / 2), c.A);

    /// <summary>A state tag: a cut-corner plate in its colour with a square LED; red ones pulse.</summary>
    internal static void Pill(ImDrawListPtr dl, float2 p, string s, Col c)
    {
        float w = W(s, 12) + 24, h = 18;
        bool alarm = c.R > 230 && c.G < 110;
        float pu = alarm ? Pulse(1.6) : 0;
        CutFill(dl, p, p + V(w, h), 5, A(c, (byte)(40 + 60 * pu)));
        CutEdge(dl, p, p + V(w, h), 5, A(c, (byte)(170 + 85 * pu)), 1);
        Box(dl, V(p.X + 7, p.Y + 6), V(p.X + 12, p.Y + 11), c, 0);
        if (alarm) Box(dl, V(p.X + 5, p.Y + 4), V(p.X + 14, p.Y + 13), A(c, (byte)(90 * pu)), 1);
        Txt(dl, p + V(17, 2), Lighter(c), s, 12);
    }

    internal static float PillW(string s) => W(s, 12) + 24;

    /// <summary>A round LED with a ring that pulses outward (the eye goes to it).</summary>
    internal static void Beacon(ImDrawListPtr dl, float2 c, Col col, float r = 4)
    {
        float t = (float)(Clock * 1.3 % 1.0);
        dl.AddCircle(c, r + 2 + t * 8, A(col, (byte)(160 * (1 - t))), 20, 1.5f);
        Dot(dl, c, col, r);
    }
}
