using System;
using System.Reflection;
using HarmonyLib;
using KSA;
using StarMap.API;

namespace KittenCam;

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
            Log.Info($"KittenCam {typeof(Mod).Assembly.GetName().Version} loading on KSA {VersionInfo.Current.VersionString}");
            _harmony = new Harmony("com.kittencam");
            bool cam = TryPatch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }),
                prefix: nameof(FixedOnFramePrefix));
            bool win = TryPatch(AccessTools.Method(typeof(GameViewport), "DrawImGui", Type.EmptyTypes),
                prefix: nameof(DrawImGuiPrefix));
            bool menu = TryPatch(AccessTools.Method(typeof(Program), "DrawProgramMenusHook", Type.EmptyTypes),
                postfix: nameof(MenuPostfix));
            string kcSkip = System.Environment.GetEnvironmentVariable("KITTENCAM_SKIP") ?? "";
            bool terrain = !kcSkip.Contains("terrain") && Quality.Install(_harmony);
            bool plumes = !kcSkip.Contains("plumes") && Plumes.Install(_harmony);
            bool sky = !kcSkip.Contains("sky") && Scene.Install(_harmony);
            TryPatch(AccessTools.Method(typeof(Program), "DrawFps", Type.EmptyTypes), postfix: nameof(DrawFpsPostfix));
            Log.Info($"hooks: camera={cam} viewport-window={win} menu={menu} real-terrain={terrain} plumes={plumes} sky={sky}");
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

    /// <summary>
    /// Our cameras are posed by us and KSA's own Fixed code is skipped for them: with its default CameraRotation (zero)
    /// it normalises a zero vector and throws DivideByZero, which killed the game (10-04 16:47).
    /// </summary>
    private static bool FixedOnFramePrefix(FixedController __instance)
    {
        try
        {
            if (!Cameras.IsBound(__instance.Camera)) return !Feeds.PoseExternal(__instance.Camera);
            Cameras.Apply(__instance.Camera);
        }
        catch (Exception ex) { Log.Debug($"camera: {ex.Message}"); }
        return false;
    }

    /// <summary>Our feeds are drawn in our window: KSA must not open its own window for them.</summary>
    private static bool DrawImGuiPrefix(GameViewport __instance) => !Feeds.Owns(__instance);

    private static void MenuPostfix()
    {
        try { Window.DrawMenu(); } catch (Exception ex) { Log.Debug($"menu: {ex.Message}"); }
    }

    private static readonly System.Diagnostics.Stopwatch Watch = new();
    private static double _ms, _perfStart = double.NaN;
    private static int _frames, _maxExtraViews;

    /// <summary>F2 hides KSA's UI pass (where StarMap calls us); DrawFps still runs every frame, so with the HUD
    /// hidden we run from there and the windows and feeds stay.</summary>
    private static void DrawFpsPostfix()
    {
        if (Program.DrawUI) return;
        Frame(drawWindows: Settings.Current.KeepWindowsOnF2);
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt) => Frame(drawWindows: true);

    private static void Frame(bool drawWindows)
    {
        Watch.Restart();
        try
        {
            if (Program.IsEditorOpen) return;
            MainView.Update();
            var allCams = new System.Collections.Generic.List<CameraDef>();
            foreach (var (_, cams) in Window.AllCameras()) allCams.AddRange(cams);
            MainView.Keys(allCams);
            string? far = Virtuals.Update();
            if (far != null) Window.Message = far;
            if (drawWindows) Window.Draw();
            bool shown = drawWindows && (Settings.Current.WindowVisible || Feeds.Open.Exists(f => f.Detached));
            Feeds.Update(shown);
            Plumes.Prepare();
            Scene.Prepare();
        }
        catch (Exception ex)
        {
            Log.Error("frame failed", ex);
        }
        Perf();
    }

    /// <summary>Once a minute: our own cost per frame and how many extra views KSA is drawing (ours and its own
    /// "Add Camera" ones, which render at full quality every frame).</summary>
    private static void Perf()
    {
        _ms += Watch.Elapsed.TotalMilliseconds;
        _frames++;
        int ours = 0, theirs = 0;
        try
        {
            foreach (IGameViewport vp in ViewportRegistry.GameViews)
            {
                if (!vp.Is(ViewportType.Secondary) || !vp.Visible) continue;
                if (Feeds.Owns(vp)) ours++; else theirs++;
            }
        }
        catch { }
        _maxExtraViews = Math.Max(_maxExtraViews, ours + theirs);
        double now = Environment.TickCount64 / 1000.0;
        if (double.IsNaN(_perfStart)) _perfStart = now;
        if (now - _perfStart < 60) return;
        double fps = _frames / (now - _perfStart);
        Log.Info($"PERF: {fps:0.0} fps; KittenCam {_ms / _frames:0.00} ms/frame; feeds open {Feeds.Open.Count}; "
                 + $"extra views drawn now: KittenCam {ours}, KSA's own {theirs} (max {_maxExtraViews} this minute); "
                 + $"main view {(MainView.Def != null ? "camera " + MainView.Def.Name : "normal")}");
        Log.Info("PERF: " + Quality.TakeStats() + "; " + Plumes.TakeStats() + "; " + Scene.TakeStats() + History.TakeStats() + Quality.TakeStills());
        if (theirs > 0) Log.Warn($"KSA is drawing {theirs} of its own extra camera view(s) at full quality: close them (View menu > Add Camera windows)");
        _ms = 0; _frames = 0; _maxExtraViews = 0; _perfStart = now;
    }

    [StarMapUnload]
    public void OnUnload()
    {
        try
        {
            MainView.Exit();
            Feeds.CloseAll();
            Settings.Save();
            // no Plumes/Scene DisposeAll here: on KSA 5707 unload comes after the game freed its GPU allocator, so freeing our renderers
            // was an access violation at exit (11-03) that also skipped the settings and the other mods' unload. The process is ending
            _harmony?.UnpatchAll("com.kittencam");
            Log.Info("KittenCam unloaded");
        }
        catch (Exception ex)
        {
            Log.Error("unload failed", ex);
        }
        Log.Shutdown();
    }
}
