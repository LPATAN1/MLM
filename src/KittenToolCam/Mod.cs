using System;
using System.Reflection;
using HarmonyLib;
using KSA;
using StarMap.API;

namespace KittenToolCam;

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
            Log.Info($"KittenToolCam {typeof(Mod).Assembly.GetName().Version} loading on KSA {VersionInfo.Current.VersionString}");
            _harmony = new Harmony("com.kittentoolcam");
            bool cam = TryPatch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }), prefix: nameof(FixedOnFramePrefix));
            bool menu = TryPatch(AccessTools.Method(typeof(Program), "DrawProgramMenusHook", Type.EmptyTypes), postfix: nameof(MenuPostfix));
            bool hud = TryPatch(AccessTools.Method(typeof(Program), "DrawFps", Type.EmptyTypes), postfix: nameof(DrawFpsPostfix));
            bool doppler = TryPatch(AccessTools.Method(typeof(Camera), nameof(Camera.GetVelocityEgo), new[] { typeof(IVelocity) }),
                prefix: nameof(Sound.VelocityEgoPrefix), owner: typeof(Sound));
            Log.Info($"hooks: camera={cam} menu={menu} hud={hud} doppler={doppler}");
        }
        catch (Exception ex)
        {
            Log.Error("start-up failed", ex);
        }
    }

    private static bool TryPatch(MethodInfo? target, string? prefix = null, string? postfix = null, Type? owner = null)
    {
        if (target == null) return false;
        owner ??= typeof(Mod);
        try
        {
            _harmony!.Patch(target,
                prefix: prefix != null ? new HarmonyMethod(owner, prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(owner, postfix) : null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"hook {target.Name} failed", ex);
            return false;
        }
    }

    /// <summary>Our camera is posed by us; KSA's own Fixed code is skipped for it (it would fight us, and with a zero
    /// CameraRotation it divides by zero). Any other camera runs KSA's code (or KittenCam's).</summary>
    private static bool FixedOnFramePrefix(FixedController __instance)
    {
        try { return !Director.Pose(__instance.Camera); }
        catch (Exception ex) { Log.Debug($"camera: {ex.Message}"); return true; }
    }

    private static void MenuPostfix()
    {
        try { Window.DrawMenu(); } catch (Exception ex) { Log.Debug($"menu: {ex.Message}"); }
    }

    /// <summary>F2 hides KSA's UI pass (where StarMap calls us); DrawFps still runs every frame.</summary>
    private static void DrawFpsPostfix()
    {
        if (Program.DrawUI) return;
        Frame(drawWindow: Settings.Current.KeepWindowsOnF2);
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt) => Frame(drawWindow: true);

    private static void Frame(bool drawWindow)
    {
        try
        {
            if (Program.IsEditorOpen) return;
            Director.Update();
            SelfTest.Update();
            Film.Update();
            if (drawWindow && !Film.On) Window.Draw();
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
            Director.Stop();
            _harmony?.UnpatchAll("com.kittentoolcam");
            Settings.Save();
            Log.Info("KittenToolCam unloaded");
        }
        catch (Exception ex)
        {
            Log.Error("unload failed", ex);
        }
        Log.Shutdown();
    }
}
