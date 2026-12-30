using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Brutal.ImGuiApi;
using KittenJeb.Util;
using KSA;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>
/// The pictures on mission control's screens: the game's own ships, booster, engines and tower, rendered from their models (tools/control/sprites.py, spritepack.py: KJCTRL/Sprites, art.json).
/// Each is measured in metres about an anchor, and comes in several sizes, each half the one before, so that a small one does not shimmer.
/// </summary>
internal static class ControlArt
{
    private sealed record Art(float X0, float Y0, float W, float H, float Ppm, int Levels);
    private static Dictionary<string, Art>? _all;
    private static readonly Dictionary<string, ImTextureRef?> _tex = new();
    /// <summary>The bench has its own.</summary>
    internal static Func<string, ImTextureRef?> Load = FromPack;
    internal static string? Folder;

    private static ImTextureRef? FromPack(string file)
    {
        TextureReference tr = ModLibrary.Get<TextureReference>("KJ_CTRL_" + file);
        if (tr == null || tr.Texture == null) return null;
        if (!tr.ImguiTextureRef.HasValue) tr.BindToImgui(Program.LinearClampedSampler);
        return tr.ImguiTextureRef;
    }

    private static Dictionary<string, Art> All()
    {
        if (_all != null) return _all;
        _all = new();
        try
        {
            string dir = Folder ?? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(typeof(ControlArt).Assembly.Location) ?? ".") ?? ".", "KittenJebParts", "KJCTRL", "Sprites");
            string f = Path.Combine(dir, "art.json");
            if (!File.Exists(f)) { Log.Info($"control room: no pictures of the crafts ({f})"); return _all; }
            using JsonDocument d = JsonDocument.Parse(File.ReadAllText(f));
            foreach (JsonProperty p in d.RootElement.EnumerateObject())
            {
                float V(string k) => p.Value.GetProperty(k).GetSingle();
                _all[p.Name] = new Art(V("x0"), V("y0"), V("w"), V("h"), V("ppm"), (int)V("levels"));
            }
            Log.Info($"control room: {_all.Count} pictures of the crafts and the tower");
        }
        catch (Exception ex) { Log.Error("control room: its pictures", ex); }
        return _all;
    }

    private static ImTextureRef? Get(string file)
    {
        if (_tex.TryGetValue(file, out ImTextureRef? t)) return t;
        ImTextureRef? r = null;
        try { r = Load(file); } catch (Exception ex) { Log.Debug($"control room picture {file}: {ex.Message}"); }
        if (r == null) Log.Info($"control room: picture '{file}' not loaded");
        return _tex[file] = r;
    }

    /// <summary>One whole picture by its file's name: the globe's.</summary>
    internal static ImTextureRef? Tex(string file) => Get(file);

    public static bool Has(string name) => All().TryGetValue(name, out Art? a) && Get(name + "_" + (a.Levels - 1)) != null;

    /// <summary>A picture by its anchor, k units to a metre, turned by so much clockwise about it. False: there is none.</summary>
    public static bool Draw(string name, float x, float y, float k, float turn = 0, Col? tint = null, float wide = 1)
    {
        float c = MathF.Cos(turn), s = MathF.Sin(turn);
        return Lay(name, k, (a, up) => (x + (a * wide * c + up * s) * k, y + (a * wide * s - up * c) * k), tint);
    }

    /// <summary>at: where a point of the picture, in metres, goes on the pane.</summary>
    public static bool Lay(string name, float k, Func<float, float, (float x, float y)> at, Col? tint = null)
    {
        if (!All().TryGetValue(name, out Art? a)) return false;
        int level = 0;
        for (float need = k * Glassboard.Px * 1.15f, has = a.Ppm / 2; level + 1 < a.Levels && has >= need; has /= 2) level++;
        if (Get(name + "_" + level) is not { } tex) return false;
        Col white = tint ?? new Col(255, 255, 255, 255);
        int nx = Math.Clamp((int)(a.W * k * Glassboard.Px / 90) + 1, 1, 4), ny = Math.Clamp((int)(a.H * k * Glassboard.Px / 90) + 1, 1, 6);
        Glassboard.Loose = true;
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                float u0 = (float)i / nx, u1 = (float)(i + 1) / nx, v0 = (float)j / ny, v1 = (float)(j + 1) / ny;
                float l = a.X0 + a.W * u0, r = a.X0 + a.W * u1, t = a.Y0 + a.H * (1 - v0), b = a.Y0 + a.H * (1 - v1);
                var (x0, y0) = at(l, t); var (x1, y1) = at(r, t); var (x2, y2) = at(r, b); var (x3, y3) = at(l, b);
                Glassboard.Patch(tex, x0, y0, x1, y1, x2, y2, x3, y3, u0, v0, u1, v1, white);
            }
        Glassboard.Loose = false;
        return true;
    }
}
