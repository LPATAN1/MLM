using System;
using System.Reflection;
using HarmonyLib;
using KSA;
using StarMap.API;

namespace KittenIce;

/// <summary>StarMap entry point.</summary>
[StarMapMod]
public sealed class Mod
{
    private static Harmony? _harmony;

    [StarMapAllModsLoaded]
    public void OnAllModsLoaded()
    {
        try
        {
            Settings.Load();
            PartDefs.Load();
            Log.Info($"KittenIce {typeof(Mod).Assembly.GetName().Version} loading on KSA {VersionInfo.Current.VersionString}");
            _harmony = new Harmony("com.kittenice");
            // before KSA builds its renderer (mods load first): the part pipelines compile our shader
            bool shader = IceShader.Install(_harmony);
            bool render = IceRender.Install(_harmony);
            bool tanks = IceConvert.Install(_harmony);
            IceConvert.ConvertWorn();
            bool menu = TryPatch(AccessTools.Method(typeof(Program), "DrawProgramMenusHook", Type.EmptyTypes), postfix: nameof(MenuPostfix));
            bool fps = TryPatch(AccessTools.Method(typeof(Program), "DrawFps", Type.EmptyTypes), postfix: nameof(DrawFpsPostfix));
            bool mirror = TryPatch(AccessTools.Method(typeof(KSA.Rendering.VesselReflectionProbe), "Excludes"), postfix: nameof(ProbeExcludesPostfix));
            Log.Info($"hooks: mirror={mirror} shader={shader} render={render} tanks={tanks} menu={menu} no-hud={fps}");
        }
        catch (Exception ex)
        {
            Log.Error("start-up failed", ex);
        }
    }

    private static bool TryPatch(MethodInfo? target, string? prefix = null, string? postfix = null)
    {
        if (target == null) return false;
        try
        {
            _harmony!.Patch(target,
                prefix: prefix != null ? new HarmonyMethod(typeof(Mod), prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(typeof(Mod), postfix) : null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"hook {target.Name} failed", ex);
            return false;
        }
    }

    /// <summary>The cube the steel mirrors is filmed from the vessel's middle, as if all in it were far away. What stands beside the vessel came out
    /// in the wrong place: the caught booster's dome mirrored the chopsticks and the tower from below (user 12-23: "como si ese reflejo no fuera
    /// posible"). So vessels that close stay out of it; the sky, the clouds, the ground and what is farther off stay in.</summary>
    private static void ProbeExcludesPostfix(KSA.Rendering.VesselReflectionProbe __instance, IViewport inViewport, Vehicle inVehicle, ref bool __result)
    {
        try
        {
            if (__result || Settings.Current.SteelMirror <= 0 || __instance.Target is not { } target || !inViewport.Is(ViewportType.ReflectionProbe)) return;
            double near = 3.0 * target.BoundingSphereRadiusBody + inVehicle.BoundingSphereRadiusBody + 10;
            __result = (inVehicle.GetPositionEcl() - target.GetPositionEcl()).Length() < near;
        }
        catch (Exception ex) { Log.Debug($"mirror filter: {ex.Message}"); }
    }

    private static void MenuPostfix()
    {
        try { if (!Program.IsEditorOpen) Window.DrawMenu(); } catch (Exception ex) { Log.Debug($"menu: {ex.Message}"); }
    }

    /// <summary>F2 hides KSA's UI pass (where StarMap calls us); DrawFps still runs every frame.</summary>
    private static void DrawFpsPostfix()
    {
        if (Program.DrawUI) return;
        Frame(drawUi: false);
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt) => Frame(drawUi: true);

    private static void Frame(bool drawUi)
    {
        try
        {
            if (Program.IsEditorOpen) return;
            // exactly one of the two hooks runs per frame (StarMap's with the HUD shown, DrawFps without it)
            IceSystem.Update();
            if (drawUi) Window.Draw();
        }
        catch (Exception ex)
        {
            Log.Error("frame failed", ex);
        }
    }

    [StarMapUnload]
    public void OnUnload()
    {
        try
        {
            IceSystem.Clear();
            _harmony?.UnpatchAll("com.kittenice");
        }
        catch { }
        Log.Shutdown();
    }
}
