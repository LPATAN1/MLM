using System;
using System.Reflection;
using HarmonyLib;
using KSA;
using StarMap.API;

namespace KittenPlasma;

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
            Log.Info($"KittenPlasma {typeof(Mod).Assembly.GetName().Version} loading on KSA {VersionInfo.Current.VersionString}");
            _harmony = new Harmony("com.kittenplasma");
            // before KSA builds its renderer (mods load first): the part pipelines compile our shader
            bool shader = PlasmaShader.Install(_harmony);
            PlasmaShader.RecompileIfLoaded();
            PlumeShader.Install(_harmony);
            bool render = Plasma.Install(_harmony);
            bool fx = FxRenderer.Install(_harmony);
            bool menu = TryPatch(AccessTools.Method(typeof(Program), "DrawProgramMenusHook", Type.EmptyTypes), postfix: nameof(MenuPostfix));
            bool fps = TryPatch(AccessTools.Method(typeof(Program), "DrawFps", Type.EmptyTypes), postfix: nameof(DrawFpsPostfix));
            Log.Info($"hooks: shader={shader} volumes={render} mesh-fx={fx} menu={menu} no-hud={fps}");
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
            Plasma.Update();
            Vapor.Update();
            EngineGlow.Update();
            PadFx.Update();
            VaporTest.Update();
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
            Plasma.Clear();
            _harmony?.UnpatchAll("com.kittenplasma");
        }
        catch { }
        Log.Shutdown();
    }
}
