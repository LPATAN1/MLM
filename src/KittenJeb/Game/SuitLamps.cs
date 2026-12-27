using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;

namespace KittenJeb.Game;

/// <summary>
/// The lunar helmet's four lamps (user 12-26: "molaria poderlas encender para poder iluminar"): switched per kitten with U (KSA's own key for a
/// vehicle's lights, which does nothing on a kitten) or from the menu, and kept. One beam between the pods lights the ground ahead, where the head
/// looks; KSA draws no emissive texture on a kitten's suit, so each lit lens is one of our glowing models laid over the glass.
/// </summary>
internal static class SuitLamps
{
    // printed by tools/hls/blender/suit_export.py: the lenses' middle, their way out and their radius, in the helmet's own frame (cm: X its side, Y up, Z ahead)
    private static readonly (double3 At, double3 Out, double R)[] Lens =
    {
        new(new double3(-19.787, 57.023, 9.753), new double3(0.14270, 0.44478, 0.88420), 1.763),
        new(new double3(-31.044, 47.451, 11.226), new double3(-0.43713, 0.00709, 0.89937), 1.763),
        new(new double3(19.787, 57.023, 9.753), new double3(-0.14269, 0.44480, 0.88419), 1.763),
        new(new double3(31.044, 47.451, 11.226), new double3(0.43713, 0.00709, 0.89937), 1.763),
    };
    private const double GlassW = 0.1775, GlassH = 0.1175, GlassY = -0.0355;          // the glowing pane of the flood light (sci_gear._flood_glow), lit side to -Y
    private const double GlassUp = 0.50;                                              // cm from a lens' middle: clear of its dome, inside its steel ring

    private static readonly double3 BeamAt = new(0, 52, 16), BeamDir = new(0, -0.16, 1);
    private const float Range = 45f, Outer = 0.80f, Inner = 0.30f, Power = 60f;
    private const double FarM = 150;                                                  // m from the camera: farther off no light (KSA lights the ground with 16 at most)
    private static readonly float3 White = new(1.0f, 0.97f, 0.92f);

    public static bool On(string kitten) => Config.Current.KittenLampsOn.Contains(kitten);

    /// <summary>Lamps only on the lunar helmet, and only while it is on the head.</summary>
    public static bool Has(KittenEva k) => Config.Current.KittenSuits && !Optimus.Is(k) && !HlsHelmet.InCabinSuit(k) && HlsHelmet.HasHelmet(k);

    public static void Switch(KittenEva k)
    {
        if (!Config.Current.KittenLampsOn.Remove(k.Id)) Config.Current.KittenLampsOn.Add(k.Id);
        Config.Save();
        Log.Info($"suits: '{k.Id}' helmet lamps {(On(k.Id) ? "on" : "off")}");
    }

    /// <summary>Once a frame, from HlsCrew.Update: the key.</summary>
    public static void Key(Vehicle? controlled)
    {
        if (controlled is KittenEva k && ImGui.IsKeyPressed(ImGuiKey.U, repeat: false) && Has(k)) Switch(k);
    }

    /// <summary>Where a kitten's helmet was when KSA last drew it, in the kitten's own body frame.</summary>
    private readonly record struct Place(double4x4 Helmet, bool OwnEyes, ulong Frame);
    private static readonly Dictionary<KittenEva, Place> Places = new();
    private static bool _failed;

    /// <summary>KSA draws the kittens after it has closed the frame's lists of lights and part models (Program: UpdateRenderResources, then the kittens),
    /// so a lamp lit from there reaches nothing but the glass. The helmet's place is only noted there, and used at the right moment of the next picture.</summary>
    public static void Note(KittenEva k, in float4x4 helmet, bool ownEyes, IViewport viewport)
    {
        if (!On(k.Id)) { Places.Remove(k); return; }
        if (!viewport.IsMain()) return;
        doubleQuat back = ((doubleQuat)k.Body2Cce).Inverse();
        double3 X = new double3(helmet.M11, helmet.M12, helmet.M13).Transform(back), Y = new double3(helmet.M21, helmet.M22, helmet.M23).Transform(back), Z = new double3(helmet.M31, helmet.M32, helmet.M33).Transform(back);
        double3 T = (new double3(helmet.M41, helmet.M42, helmet.M43) - viewport.GetCamera().GetPositionEgo(k)).Transform(back);
        Places[k] = new Place(new double4x4(X.X, X.Y, X.Z, 0, Y.X, Y.Y, Y.Z, 0, Z.X, Z.Y, Z.Z, 0, T.X, T.Y, T.Z, 1), ownEyes, Program.FrameNumber);
    }

    /// <summary>With the ground's models of each view (SciDraw.DrawPostfix): the light and the lit lenses.</summary>
    public static void Frame(IViewport viewport, int frame)
    {
        if (_failed || Places.Count == 0) return;
        try
        {
            foreach (var (k, p) in Places)
            {
                if (k.IsDisposed || Program.FrameNumber > p.Frame + 3) { Places.Remove(k); continue; }        // gone, changed or without its helmet
                Camera cam = viewport.GetCamera();
                Draw(p.Helmet * double4x4.CreateFromQuaternion(k.Body2Cce) * double4x4.CreateTranslation(cam.GetPositionEgo(k)), p.OwnEyes && viewport.IsMain(), viewport, frame);
            }
        }
        catch (Exception ex) { _failed = true; Log.Error("suits: the helmet lamps stopped", ex); }
    }

    private static void Draw(double4x4 h, bool ownEyes, IViewport viewport, int frame)
    {
        double3 at = double3.Transform(BeamAt, h);
        if (!(at.Length() < FarM)) return;
        double3 dir = double3.Normalize(double3.Transform(BeamAt + BeamDir, h) - at);
        Program.LightSystem.CreateLightInstance(Light.CreateSpotLight(at, dir, Range, Outer, Inner, White, Power, ELightFlags.CastsShadows | ELightFlags.SoftShadows), viewport);
        if (ownEyes) return;
        foreach (var (c, n, r) in Lens)
        {
            double3 a = double3.Normalize(double3.Cross(n, Math.Abs(n.Y) < 0.9 ? new double3(0, 1, 0) : new double3(1, 0, 0))), b = double3.Cross(n, a);
            double half = r * 1.19 / Math.Sqrt(2);                                    // corners under the steel ring, sides out to its inner edge
            for (int i = 0; i < 4; i++)                                               // four square panes turned round fill the ring's circle
            {
                double t = i * Math.PI / 8;
                double3 x = a * Math.Cos(t) + b * Math.Sin(t), y = -n, z = double3.Cross(x, y);
                double3 sx = x * (2 * half / GlassW), sy = y * 12.0, sz = z * (2 * half / GlassH), o = c + n * (GlassUp + i * 0.004) - sy * GlassY;
                SciDraw.Glow(SciGeo.FloodGlow, new double4x4(sx.X, sx.Y, sx.Z, 0, sy.X, sy.Y, sy.Z, 0, sz.X, sz.Y, sz.Z, 0, o.X, o.Y, o.Z, 1) * h, viewport, frame);
            }
        }
    }
}
