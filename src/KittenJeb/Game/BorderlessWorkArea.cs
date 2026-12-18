using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// User 12-13: "es como si estuviera en pantalla completa y tiene que ser en borderless". KSA 5707's Borderless (without
/// Always on top) sized the window to the monitor's WORK AREA (2560x1380 here: the taskbar stays visible, the October
/// screenshots are that size). 6067 always sizes it to the whole monitor (2560x1440, over the taskbar), which Windows
/// treats like exclusive fullscreen. After KSA applies its display settings, a Borderless window without Always on top
/// is put back on the work area, as in 5707.
/// </summary>
internal static class BorderlessWorkArea
{
    public static void Apply(Harmony h)
    {
        try
        {
            MethodInfo? apply = typeof(GameSettings).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .Prepend(typeof(GameSettings))
                .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                .FirstOrDefault(m => m.Name == "ApplyTo" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "GlfwWindow");
            if (apply == null) { Log.Info("borderless: display ApplyTo not found - KSA's own size stays"); return; }
            h.Patch(apply, postfix: new HarmonyMethod(typeof(BorderlessWorkArea), nameof(Postfix)));
            Log.Info("borderless: the window keeps to the monitor's work area (taskbar visible), as in KSA 5707");
        }
        catch (Exception ex) { Log.Error("borderless: hook failed", ex); }
    }

    private static void Postfix(object __instance, object inWindow)
    {
        try
        {
            var t = __instance.GetType();
            object? mode = AccessTools.Field(t, "ScreenDisplayMode")?.GetValue(__instance);
            if (mode?.ToString() != "Borderless") return;
            if (AccessTools.Field(t, "AlwaysOnTop")?.GetValue(__instance) is true) return;
            if (Brutal.GlfwApi.Glfw.GetPlatform() == Brutal.GlfwApi.GlfwPlatform.Wayland) return;
            object? monitor = AccessTools.Method(t, "GetSelectedMonitor")?.Invoke(__instance, null);
            if (monitor == null) return;
            var work = AccessTools.Method(monitor.GetType(), "GetMonitorWorkArea");
            if (work == null) return;
            object?[] args = { null, null };
            work.Invoke(monitor, args);
            if (args[0] == null || args[1] == null) return;
            var setWindowed = AccessTools.Method(inWindow.GetType(), "SetWindowed");
            setWindowed?.Invoke(inWindow, new[] { args[0], args[1] });
            Log.Info($"borderless: window on the work area {args[1]} at {args[0]}");
        }
        catch (Exception ex) { Log.Debug($"borderless: {ex.Message}"); }
    }
}
