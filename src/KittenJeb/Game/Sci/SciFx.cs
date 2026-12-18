using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The mini games' look (user 12-14: "muy currados visualmente, no full IA y cuadraditos"): soft glows, sparks and dust, a progress ring,
/// a glass gauge, rounded buttons with a lit edge, the step chips - drawn into ImGui's draw list over the Blender pictures (SciSprites).
/// </summary>
internal static class SciFx
{
    public static readonly ImColor8 Ink = new(16, 20, 26, 255), Paper = new(236, 240, 246, 255), Muted = new(150, 162, 178, 255);
    public static readonly ImColor8 Accent = new(96, 190, 255, 255), Ok = new(110, 230, 140, 255), Hot = new(255, 140, 50, 255), Alarm = new(255, 86, 70, 255);

    public static float2 V(double x, double y) => new((float)x, (float)y);
    /// <summary>The colour with another alpha (ImColor8 packs r, g, b, a from the low byte up).</summary>
    public static ImColor8 A(ImColor8 c, double alpha)
    {
        uint v = c;
        return new ImColor8((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)Math.Clamp(alpha * 255, 0, 255));
    }

    /// <summary>A soft round glow: rings of falling alpha.</summary>
    public static void Glow(ImDrawListPtr dl, float2 c, float r, ImColor8 col, double strength = 1)
    {
        for (int i = 6; i >= 1; i--)
        {
            float rr = r * i / 6f;
            dl.AddCircleFilled(c, rr, A(col, 0.10 * strength * (7 - i) / 6.0), 40);
        }
    }

    /// <summary>A soft glow along a rectangle (a hot part, a lit slot).</summary>
    public static void GlowRect(ImDrawListPtr dl, float2 a, float2 b, float spread, ImColor8 col, double strength = 1)
    {
        for (int i = 5; i >= 1; i--)
        {
            float s = spread * i / 5f;
            dl.AddRectFilled(a - V(s, s), b + V(s, s), A(col, 0.08 * strength * (6 - i) / 5.0), s + 4);
        }
    }

    /// <summary>A darkening of the canvas' edges.</summary>
    public static void Vignette(ImDrawListPtr dl, float2 o, float2 sz, double strength = 0.55)
    {
        ImColor8 clear = new(0, 0, 0, 0), dark = new(0, 0, 0, (byte)(255 * strength));
        float e = sz.X * 0.22f, f = sz.Y * 0.28f;
        dl.AddRectFilledMultiColor(o, o + V(e, sz.Y), dark, clear, clear, dark);
        dl.AddRectFilledMultiColor(o + V(sz.X - e, 0), o + sz, clear, dark, dark, clear);
        dl.AddRectFilledMultiColor(o, o + V(sz.X, f), dark, dark, clear, clear);
        dl.AddRectFilledMultiColor(o + V(0, sz.Y - f), o + sz, clear, clear, dark, dark);
    }

    /// <summary>A progress ring round a point, filling clockwise from the top.</summary>
    public static void Ring(ImDrawListPtr dl, float2 c, float r, double f, ImColor8 col, float thick = 7)
    {
        dl.PathArcTo(c, r, 0, 2 * MathF.PI, 64);
        dl.PathStroke(A(Ink, 0.55), ImDrawFlags.None, thick + 4);
        if (f <= 0.001) return;
        float a0 = -MathF.PI / 2, a1 = a0 + (float)(Math.Clamp(f, 0, 1) * 2 * Math.PI);
        dl.PathArcTo(c, r, a0, a1, 64);
        dl.PathStroke(col, ImDrawFlags.None, thick);
        float2 tip = c + V(Math.Cos(a1) * r, Math.Sin(a1) * r);
        Glow(dl, tip, thick * 2.2f, col);
        dl.AddCircleFilled(tip, thick * 0.65f, Paper, 16);
    }

    /// <summary>A glass gauge (vertical or horizontal) with a label above.</summary>
    public static void Gauge(ImDrawListPtr dl, float2 a, float2 size, double f, ImColor8 col, string label, bool vertical = false)
    {
        float2 b = a + size;
        dl.AddRectFilled(a - V(2, 2), b + V(2, 2), A(Ink, 0.75), 7);
        dl.AddRectFilled(a, b, new ImColor8(26, 32, 40, 230), 6);
        f = Math.Clamp(f, 0, 1);
        if (f > 0.005)
        {
            float2 fa = vertical ? V(a.X, b.Y - size.Y * (float)f) : a, fb = vertical ? b : V(a.X + size.X * (float)f, b.Y);
            dl.AddRectFilledMultiColor(fa, fb, A(col, 0.95), A(col, 0.95), A(col, 0.55), A(col, 0.55));
        }
        dl.AddRectFilledMultiColor(a + V(2, 2), V(b.X - 2, a.Y + size.Y * 0.35f), A(Paper, 0.18), A(Paper, 0.18), A(Paper, 0.0), A(Paper, 0.0));
        dl.AddRect(a, b, A(Paper, 0.35), 6, ImDrawFlags.None, 1.2f);
        if (label.Length > 0) dl.AddText(a + V(2, -19), Paper, label);
    }

    /// <summary>A rounded button with a lit top edge; true on click.</summary>
    public static bool Button(ImDrawListPtr dl, float2 a, float2 size, string label, float2 m, bool click, ImColor8? tone = null, bool pulse = false, double clock = 0)
    {
        float2 b = a + size;
        bool over = m.X >= a.X && m.Y >= a.Y && m.X <= b.X && m.Y <= b.Y;
        ImColor8 t = tone ?? Accent;
        if (pulse) GlowRect(dl, a, b, 10, t, 0.6 + 0.4 * Math.Sin(clock * 5));
        dl.AddRectFilled(a + V(0, 3), b + V(0, 3), A(Ink, 0.6), 9);
        ImColor8 top = over ? A(t, 1) : A(t, 0.85), bot = over ? A(t, 0.75) : A(t, 0.55);
        dl.AddRectFilledMultiColor(a + V(1, 1), b - V(1, 1), top, top, bot, bot);
        dl.AddRect(a, b, A(Paper, over ? 0.9 : 0.5), 9, ImDrawFlags.None, 1.5f);
        float2 ts = ImGui.CalcTextSize(label);
        dl.AddText(a + (size - ts) * 0.5f + V(1, 1), A(Ink, 0.7), label);
        dl.AddText(a + (size - ts) * 0.5f, Paper, label);
        return over && click;
    }

    /// <summary>Text with a dark shadow, readable over any picture.</summary>
    public static void Label(ImDrawListPtr dl, float2 at, string s, ImColor8? col = null)
    {
        dl.AddText(at + V(1, 1), A(Ink, 0.9), s);
        dl.AddText(at, col ?? Paper, s);
    }

    /// <summary>A text chip (rounded label on a dark glass).</summary>
    public static void Chip(ImDrawListPtr dl, float2 at, string s, ImColor8 col)
    {
        float2 ts = ImGui.CalcTextSize(s);
        dl.AddRectFilled(at, at + ts + V(16, 8), A(Ink, 0.72), 10);
        dl.AddRect(at, at + ts + V(16, 8), A(col, 0.8), 10, ImDrawFlags.None, 1.2f);
        dl.AddText(at + V(8, 4), col, s);
    }

    /// <summary>The step chips of a mini game (done green, now lit, to come dim).</summary>
    public static void Steps(ImDrawListPtr dl, float2 at, string[] names, int now)
    {
        float x = at.X;
        for (int i = 0; i < names.Length; i++)
        {
            string s = $"{i + 1}  {names[i]}";
            float2 ts = ImGui.CalcTextSize(s);
            ImColor8 c = i < now ? Ok : i == now ? Accent : Muted;
            dl.AddRectFilled(V(x, at.Y), V(x + ts.X + 18, at.Y + ts.Y + 8), A(i == now ? Accent : Ink, i == now ? 0.25 : 0.6), 11);
            dl.AddRect(V(x, at.Y), V(x + ts.X + 18, at.Y + ts.Y + 8), A(c, 0.9), 11, ImDrawFlags.None, 1.2f);
            dl.AddText(V(x + 9, at.Y + 4), c, s);
            x += ts.X + 26;
        }
    }

    // ------------------------------------------------------------------ particles
    public sealed class Particles
    {
        private readonly List<(float2 p, float2 v, double life, double life0, float size, ImColor8 c, float g)> _p = new();
        private readonly Random _r = new();

        public void Sparks(float2 at, int n, float speed = 260)
        {
            for (int i = 0; i < n; i++)
            {
                double a = -Math.PI / 2 + (_r.NextDouble() - 0.5) * 2.4, s = speed * (0.4 + _r.NextDouble() * 0.8), l = 0.35 + _r.NextDouble() * 0.45;
                _p.Add((at, V(Math.Cos(a) * s, Math.Sin(a) * s), l, l, 2.2f + (float)_r.NextDouble() * 1.6f, new ImColor8(255, (byte)(190 + _r.Next(60)), 90, 255), 520));
            }
        }

        /// <summary>Lunar dust: slow grey puffs that fall without air (straight arcs, no drift).</summary>
        public void Dust(float2 at, int n, float speed = 120)
        {
            for (int i = 0; i < n; i++)
            {
                double a = -Math.PI / 2 + (_r.NextDouble() - 0.5) * 2.0, s = speed * (0.3 + _r.NextDouble()), l = 0.7 + _r.NextDouble() * 0.6;
                byte g = (byte)(120 + _r.Next(60));
                _p.Add((at, V(Math.Cos(a) * s, Math.Sin(a) * s), l, l, 2f + (float)_r.NextDouble() * 2.5f, new ImColor8(g, g, (byte)(g - 6), 255), 160));
            }
        }

        /// <summary>Rising heat motes (orange, slow, fading).</summary>
        public void Motes(float2 at, float spreadX, int n)
        {
            for (int i = 0; i < n; i++)
            {
                double l = 0.8 + _r.NextDouble() * 0.8;
                _p.Add((at + V((_r.NextDouble() - 0.5) * spreadX, 0), V((_r.NextDouble() - 0.5) * 14, -30 - _r.NextDouble() * 30), l, l, 1.5f + (float)_r.NextDouble() * 2,
                        new ImColor8(255, (byte)(120 + _r.Next(80)), 40, 255), -6));
            }
        }

        public void Draw(ImDrawListPtr dl, float dt)
        {
            for (int i = _p.Count - 1; i >= 0; i--)
            {
                var q = _p[i];
                q.life -= dt;
                if (q.life <= 0) { _p.RemoveAt(i); continue; }
                q.v += V(0, q.g * dt);
                q.p += q.v * dt;
                _p[i] = q;
                double f = q.life / q.life0;
                dl.AddCircleFilled(q.p, q.size * 2.2f, A(q.c, 0.18 * f), 10);
                dl.AddCircleFilled(q.p, q.size, A(q.c, Math.Min(1, f * 1.6)), 8);
            }
        }
    }
}
