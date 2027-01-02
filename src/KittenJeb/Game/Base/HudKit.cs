using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>A colour with its channels readable (ImColor8's are not), passed to ImGui as ImColor8 (or packed, for gradients).</summary>
internal readonly record struct Col(byte R, byte G, byte B, byte A = 255)
{
    public static implicit operator ImColor8(Col c) => new(c.R, c.G, c.B, c.A);
    public uint U => (uint)(A << 24 | B << 16 | G << 8 | R);
}

/// <summary>The game HUD's drawing kit (GameHud): its palette, panels, bars, status lights, glyph icons (vector, drawn with ImGui's draw lists)
/// and the items' colours and icons.</summary>
internal static partial class HudKit
{
    // ------------------------------------------------------------------ the look
    internal static readonly Col Bg = new(10, 15, 24, 240), Panel = new(20, 29, 42, 235), PanelHi = new(30, 44, 62, 240), PanelLo = new(14, 20, 30, 235),
        Edge = new(52, 72, 96, 255), Accent = new(244, 140, 40, 255), AccentDim = new(150, 86, 28, 255), Teal = new(70, 200, 230, 255), TealDim = new(36, 96, 118, 255),
        Text = new(232, 238, 244, 255), Muted = new(140, 156, 174, 255), Good = new(96, 222, 128, 255), Bad = new(244, 86, 72, 255), Warn = new(250, 192, 64, 255),
        Raw = new(176, 128, 80, 255), Proc = new(84, 196, 120, 255), Parts = new(90, 140, 240, 255), Black = new(0, 0, 0, 255);
    internal static readonly float4 TextF = new(0.91f, 0.93f, 0.96f, 1f);


    internal static float2 V(float x, float y) => new(x, y);
    internal static ImFontPtr Font => ImGui.GetFont();

    internal static void Grad(ImDrawListPtr dl, float2 a, float2 b, Col ul, Col ur, Col br, Col bl) => dl.AddRectFilledMultiColor(a, b, ul.U, ur.U, br.U, bl.U);
    /// <summary>A filled box. Rounded ones (r 5 and up) are drawn cut at two corners (11-19: the game look, every panel alike).</summary>
    internal static void Box(ImDrawListPtr dl, float2 a, float2 b, Col c, float r = 6)
    {
        if (r >= 5 && b.X - a.X > 12 && b.Y - a.Y > 8) CutFill(dl, a, b, Math.Min(r, 10), c);
        else dl.AddRectFilled(a, b, c, r);
    }
    /// <summary>A rounded box shaded from top to bottom (11-12: the square gradient stuck out past the rounded frame - "bien recortaditos, bordes suaves"):
    /// ImGui's own rounded, anti-aliased fill, its vertices then shaded (their alpha kept: the soft edge stays soft).</summary>
    internal static void GradR(ImDrawListPtr dl, float2 a, float2 b, Col top, Col bottom, float r)
    {
        if (r >= 5 && b.X - a.X > 12 && b.Y - a.Y > 8) { CutGrad(dl, a, b, Math.Min(r, 10), top, bottom); return; }
        int v0 = dl.VtxBuffer.Count;
        dl.AddRectFilled(a, b, top, r);
        int v1 = dl.VtxBuffer.Count;
        if (v1 > v0) ImGui.Internal.ShadeVertsLinearColorGradientKeepAlpha(dl, v0, v1, a, new float2(a.X, b.Y), top.U, bottom.U);
    }

    /// <summary>A soft drop shadow under a rounded box: rounded layers, each a little larger and fainter.</summary>
    internal static void Shadow(ImDrawListPtr dl, float2 a, float2 b, float r, byte alpha = 70, float spread = 8, float2? offset = null)
    {
        float2 o = offset ?? new float2(2, 4);
        const int n = 6;
        for (int i = n; i >= 1; i--)
        {
            float g = spread * i / n;
            dl.AddRectFilled(a + o - new float2(g, g), b + o + new float2(g, g), new Col(0, 0, 0, (byte)(alpha / n)), r + g);
        }
    }
    internal static void Frame(ImDrawListPtr dl, float2 a, float2 b, Col c, float r = 6, float t = 1)
    {
        if (r >= 5 && b.X - a.X > 12 && b.Y - a.Y > 8) CutEdge(dl, a, b, Math.Min(r, 10), c, t);
        else dl.AddRect(a, b, c, r, ImDrawFlags.None, t);
    }
    /// <summary>The HUD's scale while it draws (GameHud: everything drawn at design size, then scaled up as a whole). Text is drawn at the final size
    /// and shrunk back here, so after the scaling its glyphs are the font's own at that size - sharp, not stretched.</summary>
    internal static float TextScale = 1;

    internal static void Txt(ImDrawListPtr dl, float2 p, Col c, string s, float size = 0)
    {
        float sz = Readable(size > 0 ? size : DefaultSize);
        if (TextScale == 1) { dl.AddText(Font, sz, p, c, s); return; }
        int v0 = dl.VtxBuffer.Count;
        dl.AddText(Font, sz * TextScale, p, c, s);
        Span<ImDrawVert> vs = dl.VtxBuffer.Span;
        float k = 1 / TextScale;
        for (int i = v0; i < vs.Length; i++) vs[i].pos = p + (vs[i].pos - p) * k;
    }
    internal static float W(string s, float size = 0) => ImGui.CalcTextSize(s).X * Readable(size > 0 ? size : DefaultSize) / ImGui.GetFontSize();

    /// <summary>The size of a HUD text given none: fixed (11-12: "the current font size" is the game's big UI font inside the HUD's own window - every text
    /// without a size came out huge, the hints over the titles).</summary>
    internal const float DefaultSize = 14f;

    /// <summary>No HUD text under 12 design px (user 11-12: "no puede ser que un menú sea enanísimo y tenga que ponerme a 10 cm de la pantalla"): drawn and
    /// measured alike, so the layout keeps its room.</summary>
    internal static float Readable(float size) => Math.Max(size, 12f);
    internal static Col A(Col c, byte a) => new(c.R, c.G, c.B, a);

    internal static void Dot(ImDrawListPtr dl, float2 c, Col col, float r = 5)
    {
        dl.AddCircleFilled(c, r + 2.5f, A(col, 50), 16);
        dl.AddCircleFilled(c, r, col, 16);
    }

    // ------------------------------------------------------------------ the glyph icons
    /// <summary>A small vector icon centred at c, r its half size.</summary>
    public static void Icon(ImDrawListPtr dl, string k, float2 c, float r, Col col)
    {
        float2 P(float x, float y) => c + V(x * r, y * r);
        switch (k)
        {
            case "power":
                dl.AddTriangleFilled(P(0.15f, -1f), P(-0.55f, 0.15f), P(0.05f, 0.15f), col);
                dl.AddTriangleFilled(P(-0.05f, -0.15f), P(0.55f, -0.15f), P(-0.15f, 1f), col);
                break;
            case "robot":
                Box(dl, P(-0.45f, -0.95f), P(0.45f, -0.25f), col, r * 0.2f);
                Box(dl, P(-0.25f, -0.70f), P(0.25f, -0.55f), Black, 1);
                Box(dl, P(-0.6f, -0.15f), P(0.6f, 0.6f), col, r * 0.15f);
                Box(dl, P(-0.5f, 0.65f), P(-0.15f, 1f), col, 1);
                Box(dl, P(0.15f, 0.65f), P(0.5f, 1f), col, 1);
                break;
            case "crew":
                Icon(dl, "robot", c + V(-r * 0.45f, r * 0.1f), r * 0.6f, col);
                Icon(dl, "robot", c + V(r * 0.45f, r * 0.1f), r * 0.6f, col);
                break;
            case "o2": case "h2": case "h2o":
                dl.AddCircle(c, r * 0.95f, col, 20, Math.Max(1.5f, r * 0.15f));
                string t = k == "o2" ? "O2" : k == "h2" ? "H2" : "W";
                Txt(dl, c - V(W(t, r * 1.0f) / 2, r * 0.52f), col, t, r * 1.0f);
                break;
            case "drop":
                dl.AddCircleFilled(P(0, 0.3f), r * 0.6f, col, 20);
                dl.AddTriangleFilled(P(0, -1f), P(-0.52f, 0.0f), P(0.52f, 0.0f), col);
                break;
            case "ingot":
                dl.AddQuadFilled(P(-0.95f, 0.55f), P(0.95f, 0.55f), P(0.7f, -0.25f), P(-0.7f, -0.25f), col);
                dl.AddQuadFilled(P(-0.7f, -0.25f), P(0.7f, -0.25f), P(0.45f, -0.55f), P(-0.45f, -0.55f), A(col, 170));
                break;
            case "beam":
                Box(dl, P(-1f, -0.25f), P(1f, 0.25f), col, 1);
                Box(dl, P(-1f, -0.45f), P(-0.8f, 0.45f), col, 1);
                Box(dl, P(0.8f, -0.45f), P(1f, 0.45f), col, 1);
                break;
            case "plate":
                dl.AddQuadFilled(P(-0.9f, 0.5f), P(0.9f, 0.5f), P(0.6f, -0.5f), P(-0.6f, -0.5f), col);
                break;
            case "box": case "crate":
                Box(dl, P(-0.85f, -0.55f), P(0.85f, 0.85f), col, 2);
                Box(dl, P(-0.95f, -0.85f), P(0.95f, -0.45f), A(col, 200), 2);
                Box(dl, P(-0.2f, -0.2f), P(0.2f, 0.1f), Black, 1);
                break;
            case "tiles":
                for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) Box(dl, P(-0.9f + i * 0.95f, -0.9f + j * 0.95f), P(-0.05f + i * 0.95f, -0.05f + j * 0.95f), col, 1);
                break;
            case "block":
                Box(dl, P(-0.8f, -0.6f), P(0.8f, 0.8f), col, 2);
                Box(dl, P(-0.35f, -0.85f), P(0.35f, -0.6f), A(col, 200), 1);
                break;
            case "reel":
                dl.AddCircle(c, r * 0.85f, col, 20, r * 0.3f);
                dl.AddCircleFilled(c, r * 0.2f, col, 10);
                break;
            case "battery":
                Frame(dl, P(-0.6f, -0.75f), P(0.6f, 1f), col, 2, Math.Max(1.5f, r * 0.15f));
                Box(dl, P(-0.25f, -1f), P(0.25f, -0.75f), col, 1);
                Box(dl, P(-0.4f, 0.1f), P(0.4f, 0.8f), col, 1);
                break;
            case "solar":
                dl.AddQuadFilled(P(-1f, 0.3f), P(0.6f, 0.3f), P(1f, -0.6f), P(-0.6f, -0.6f), col);
                dl.AddLine(P(-0.2f, 0.3f), P(0.2f, -0.6f), Black, 1.5f);
                dl.AddLine(P(-0.8f, -0.15f), P(0.8f, -0.15f), Black, 1.5f);
                Box(dl, P(-0.08f, 0.3f), P(0.08f, 1f), col, 1);
                break;
            case "home":
                dl.AddTriangleFilled(P(0, -1f), P(-1f, -0.05f), P(1f, -0.05f), col);
                Box(dl, P(-0.7f, -0.1f), P(0.7f, 0.95f), col, 1);
                Box(dl, P(-0.2f, 0.35f), P(0.2f, 0.95f), Black, 1);
                break;
            case "pad":
                dl.AddCircle(c, r * 0.95f, col, 24, Math.Max(1.5f, r * 0.15f));
                Box(dl, P(-0.45f, -0.5f), P(-0.25f, 0.5f), col, 1);
                Box(dl, P(0.25f, -0.5f), P(0.45f, 0.5f), col, 1);
                Box(dl, P(-0.3f, -0.1f), P(0.3f, 0.1f), col, 1);
                break;
            case "factory":
                Box(dl, P(-1f, 0f), P(1f, 0.95f), col, 1);
                dl.AddTriangleFilled(P(-1f, 0f), P(-0.35f, -0.5f), P(-0.35f, 0f), col);
                dl.AddTriangleFilled(P(-0.35f, 0f), P(0.3f, -0.5f), P(0.3f, 0f), col);
                Box(dl, P(0.5f, -1f), P(0.8f, 0f), col, 1);
                Box(dl, P(-0.7f, 0.35f), P(-0.35f, 0.6f), Black, 1);
                Box(dl, P(0.0f, 0.35f), P(0.35f, 0.6f), Black, 1);
                break;
            case "printer":
                Frame(dl, P(-0.95f, -0.95f), P(0.95f, 0.95f), col, 2, Math.Max(1.5f, r * 0.14f));
                Box(dl, P(-0.95f, -0.6f), P(0.95f, -0.42f), col, 1);
                dl.AddTriangleFilled(P(-0.22f, -0.42f), P(0.22f, -0.42f), P(0, -0.05f), col);
                Box(dl, P(-0.6f, 0.45f), P(0.6f, 0.7f), col, 1);
                Box(dl, P(-0.35f, 0.2f), P(0.35f, 0.45f), A(col, 170), 1);
                break;
            case "charger":
                Box(dl, P(-0.9f, 0.55f), P(0.9f, 0.95f), col, 2);
                Icon(dl, "power", c + V(0, -r * 0.25f), r * 0.65f, col);
                break;
            case "build":
                dl.AddQuadFilled(P(-0.15f, -0.2f), P(0.15f, -0.2f), P(0.15f, 1f), P(-0.15f, 1f), col);
                Box(dl, P(-0.85f, -0.85f), P(0.6f, -0.25f), col, 2);
                Box(dl, P(0.6f, -0.75f), P(0.95f, -0.35f), A(col, 200), 1);
                break;
            case "mine":
                dl.AddLine(P(-0.8f, 0.9f), P(0.5f, -0.5f), col, Math.Max(2f, r * 0.22f));
                dl.AddTriangleFilled(P(-0.2f, -0.95f), P(0.95f, 0.25f), P(0.55f, -0.55f), col);
                break;
            case "stock":
                Icon(dl, "box", c + V(-r * 0.45f, r * 0.4f), r * 0.5f, col);
                Icon(dl, "box", c + V(r * 0.45f, r * 0.4f), r * 0.5f, col);
                Icon(dl, "box", c + V(0, -r * 0.45f), r * 0.5f, col);
                break;
            case "overview":
                for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) Box(dl, P(-0.95f + i * 1.0f, -0.95f + j * 1.0f), P(-0.1f + i * 1.0f, -0.1f + j * 1.0f), col, 2);
                break;
            case "debug":
                dl.AddCircleFilled(P(0, 0.15f), r * 0.6f, col, 16);
                dl.AddCircleFilled(P(0, -0.6f), r * 0.3f, col, 12);
                for (int i = -1; i <= 1; i++) { dl.AddLine(P(-0.5f, 0.15f + i * 0.35f), P(-0.95f, 0.05f + i * 0.45f), col, 2); dl.AddLine(P(0.5f, 0.15f + i * 0.35f), P(0.95f, 0.05f + i * 0.45f), col, 2); }
                break;
            case "zone":
                Frame(dl, P(-0.95f, -0.7f), P(0.95f, 0.8f), col, 1, Math.Max(1.5f, r * 0.12f));
                for (int i = 0; i < 4; i++) dl.AddCircleFilled(P(i < 2 ? -0.95f : 0.95f, i % 2 == 0 ? -0.7f : 0.8f), r * 0.16f, col, 8);
                break;
            case "star":
                for (int i = 0; i < 5; i++)
                {
                    double a0 = -Math.PI / 2 + i * Math.PI * 2 / 5, a1 = a0 + Math.PI / 5, am = a0 - Math.PI / 5;
                    dl.AddTriangleFilled(c, P((float)Math.Cos(a0), (float)Math.Sin(a0)), P(0.42f * (float)Math.Cos(a1), 0.42f * (float)Math.Sin(a1)), col);
                    dl.AddTriangleFilled(c, P(0.42f * (float)Math.Cos(am), 0.42f * (float)Math.Sin(am)), P((float)Math.Cos(a0), (float)Math.Sin(a0)), col);
                }
                break;
            case "dozer":
                // a bulldozer (11-20, the demolish tool): tracks, body, cab, the blade in front
                Box(dl, P(-0.75f, 0.35f), P(0.55f, 0.85f), col, r * 0.25f);
                Box(dl, P(-0.6f, 0.48f), P(0.4f, 0.72f), Black, r * 0.1f);
                Box(dl, P(-0.65f, -0.15f), P(0.45f, 0.35f), col, 0);
                Box(dl, P(-0.55f, -0.8f), P(0.05f, -0.15f), col, 0);
                Box(dl, P(-0.42f, -0.66f), P(-0.08f, -0.32f), Black, 0);
                dl.AddLine(P(0.45f, 0.05f), P(0.78f, 0.15f), col, Math.Max(1.5f, r * 0.14f));
                dl.AddQuadFilled(P(0.72f, -0.45f), P(0.98f, -0.25f), P(0.98f, 0.85f), P(0.72f, 0.75f), col);
                break;
            case "warn":
                dl.AddTriangleFilled(P(0, -1f), P(-1f, 0.85f), P(1f, 0.85f), col);
                Box(dl, P(-0.1f, -0.4f), P(0.1f, 0.3f), Black, 0);
                Box(dl, P(-0.1f, 0.45f), P(0.1f, 0.65f), Black, 0);
                break;
            case "info":
                dl.AddCircleFilled(c, r * 0.95f, col, 20);
                Box(dl, P(-0.12f, -0.15f), P(0.12f, 0.6f), Black, 0);
                Box(dl, P(-0.12f, -0.6f), P(0.12f, -0.36f), Black, 0);
                break;
            case "check":
                dl.AddLine(P(-0.8f, 0f), P(-0.25f, 0.6f), col, Math.Max(2f, r * 0.3f));
                dl.AddLine(P(-0.25f, 0.6f), P(0.85f, -0.6f), col, Math.Max(2f, r * 0.3f));
                break;
            case "ship":
                dl.AddTriangleFilled(P(0, -1f), P(-0.35f, -0.35f), P(0.35f, -0.35f), col);
                Box(dl, P(-0.35f, -0.35f), P(0.35f, 0.75f), col, 1);
                dl.AddTriangleFilled(P(-0.35f, 0.3f), P(-0.75f, 1f), P(-0.35f, 0.75f), col);
                dl.AddTriangleFilled(P(0.35f, 0.3f), P(0.75f, 1f), P(0.35f, 0.75f), col);
                break;
            default:
                dl.AddCircleFilled(c, r * 0.7f, col, 16);
                break;
        }
    }

    public static string IconOf(Item i) => i switch
    {
        Item.Beam => "beam", Item.Plate => "plate", Item.Footing => "block", Item.PadTiles => "tiles", Item.Cable => "reel", Item.Battery or Item.BatteryT2 or Item.BatteryT3 => "battery", Item.PvModule => "solar",
        Item.KitSolar => "solar", Item.KitAirlock or Item.KitSystems or Item.KitInterior => "box",
        Item.IngotFe or Item.IngotAl or Item.IngotTi or Item.IngotSi or Item.IngotAlSi or Item.IngotCu => "ingot", Item.O2Bottle => "o2", Item.H2Bottle => "h2", Item.WaterBottle => "drop",
        _ => "crate",
    };

    public static Col ColourOf(Item i) => i switch
    {
        Item.IngotFe => new Col(150, 150, 158, 255), Item.IngotAl => new Col(210, 214, 222, 255), Item.IngotTi => new Col(150, 170, 210, 255),
        Item.IngotCu => new Col(214, 128, 82, 255), Item.IngotSi => new Col(110, 130, 180, 255), Item.IngotAlSi => new Col(180, 196, 206, 255), Item.O2Bottle => new Col(235, 240, 250, 255), Item.H2Bottle => new Col(240, 90, 80, 255),
        Item.WaterBottle => new Col(80, 160, 250, 255), Item.FeedCrate => new Col(176, 128, 80, 255), Item.IronCrate => new Col(220, 80, 70, 255),
        Item.TiO2Crate => new Col(235, 235, 240, 255), Item.AnorthiteCrate => new Col(90, 140, 240, 255), Item.FoodCrate => new Col(120, 214, 110, 255),
        _ => BaseCatalog.Of(i).Zone switch { ZoneKind.Raw => Raw, ZoneKind.Processed => Proc, _ => Parts },
    };

    internal static string Short(string name) { int k = name.IndexOf(" ("); return k > 0 ? name[..k] : name; }
    internal static string Sub(string name) { int k = name.IndexOf(" ("); return k > 0 ? name[(k + 2)..].TrimEnd(')') : ""; }

    internal static string IconOfBp(string id) => id switch
    {
        "asm_prospector" or "asm_excavator" or "asm_truck" or "asm_bwe" => "mine",
        "habitat" => "home", "solar" or "solar_t2" => "solar", "battery" or "battery_t2" or "battery_t3" => "battery", "nuke_mini" => "power", "lamp" or "crate_link" => "power", "pad" => "pad", "plant" => "factory", "printer" => "printer", "drill_t1" or "drill_t2" => "mine", "splitter" => "drop", "mars_plant" or MarsBase.MarsWorks.FarmId => "factory", "mars_sqd" => "charger", "mars_pad" => "pad", "mars_rtg" => "power", "charger" or "robot_charger" => "charger", "cells" => "factory", "refinery_t2" => "factory", "tank_sphere" => "drop", "pipe" => "drop", "solar_t3" => "solar", "lab_process" => "robot", "lab_science" => "home", "farm" => "drop", "fridge" => "stock", "robot_factory" => "robot", _ => "build",
    };
}
