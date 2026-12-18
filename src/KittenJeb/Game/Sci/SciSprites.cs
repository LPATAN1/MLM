using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The mini games' pictures (user 12-14: "visualmente más bonitos y currados ... no cuadraditos"): the kit's own models rendered in Blender
/// (tools/hls/blender/sci_sprites.py), textures KJ_SCISPR_&lt;name&gt; in the pack KJSCI. Drawn into an ImGui draw list: placed by an anchor
/// point, sized by height (or width), turned about the anchor, tinted. A picture that does not load draws nothing (logged once).
/// </summary>
internal static class SciSprites
{
    private static readonly Dictionary<string, ImTextureRef?> Tex = new();

    private static ImTextureRef? Get(string name)
    {
        if (Tex.TryGetValue(name, out ImTextureRef? t)) return t;
        ImTextureRef? r = null;
        try
        {
            TextureReference tr = ModLibrary.Get<TextureReference>("KJ_SCISPR_" + name);
            if (tr != null && tr.Texture != null)
            {
                if (!tr.ImguiTextureRef.HasValue) tr.BindToImgui(Program.LinearClampedSampler);
                r = tr.ImguiTextureRef;
            }
        }
        catch (Exception ex) { Log.Debug($"science picture {name}: {ex.Message}"); }
        if (r == null) Log.Info($"science picture '{name}' not loaded (KJ_SCISPR_{name})");
        Tex[name] = r;
        return r;
    }

    public static bool Has(string name) => SciSpriteSizes.Of.ContainsKey(name) && Get(name) != null;

    /// <summary>Width / height of a picture (1 if unknown).</summary>
    public static float Aspect(string name) => SciSpriteSizes.Of.TryGetValue(name, out var s) ? s.W / (float)s.H : 1f;

    /// <summary>A picture 'h' px tall, its point (ax, ay) - fractions of its width and height from the top left - at 'at', turned 'angle'
    /// (rad, clockwise on screen) about that point.</summary>
    public static bool Draw(ImDrawListPtr dl, string name, float2 at, float h, float ax = 0.5f, float ay = 0.5f, float angle = 0, ImColor8? tint = null)
    {
        if (Get(name) is not ImTextureRef t) return false;
        float w = h * Aspect(name);
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        float2 P(float u, float v)
        {
            float x = (u - ax) * w, y = (v - ay) * h;
            return new float2(at.X + x * c - y * s, at.Y + x * s + y * c);
        }
        dl.AddImageQuad(t, P(0, 0), P(1, 0), P(1, 1), P(0, 1), new float2(0, 0), new float2(1, 0), new float2(1, 1), new float2(0, 1),
                        tint ?? new ImColor8(255, 255, 255, 255));
        return true;
    }

    /// <summary>A picture stretched over a rectangle (backdrops), with an optional part of it (UVs).</summary>
    public static bool Fill(ImDrawListPtr dl, string name, float2 a, float2 b, ImColor8? tint = null, float2? uv0 = null, float2? uv1 = null)
    {
        if (Get(name) is not ImTextureRef t) return false;
        dl.AddImage(t, a, b, uv0 ?? new float2(0, 0), uv1 ?? new float2(1, 1), tint ?? new ImColor8(255, 255, 255, 255));
        return true;
    }

    /// <summary>A backdrop filling a rectangle without stretching: the picture's middle, cropped to the rectangle's shape.</summary>
    public static bool Cover(ImDrawListPtr dl, string name, float2 a, float2 b, ImColor8? tint = null, float shiftY = 0.5f)
    {
        float rw = b.X - a.X, rh = b.Y - a.Y, pa = Aspect(name), ra = rw / Math.Max(rh, 1);
        float2 uv0, uv1;
        if (pa > ra) { float f = ra / pa; uv0 = new float2((1 - f) / 2, 0); uv1 = new float2((1 + f) / 2, 1); }
        else { float f = pa / ra; uv0 = new float2(0, (1 - f) * shiftY); uv1 = new float2(1, (1 - f) * shiftY + f); }
        return Fill(dl, name, a, b, tint, uv0, uv1);
    }
}
