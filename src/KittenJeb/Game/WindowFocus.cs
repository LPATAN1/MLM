using System;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The game behind another window (user 12-16: "al tabular la camara en primera persona se bugea ... se gira sola mientras estoy en otra
/// ventana"). KSA's seat view turns with every move of the cursor, whatever window has the focus, and takes the cursor's jump on coming back
/// as a turn; a drag begun before Alt+Tab goes on in the orbit view. Here, with no focus and 0.3 s after it comes back: the seat view does not
/// turn, drags are dropped, and our first person does not look about.
/// </summary>
internal static class WindowFocus
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    private static bool _was = true;
    private static long _backAt;

    /// <summary>False with the game behind another window, and for a moment after it comes back: no camera turns by the mouse.</summary>
    public static bool MouseLooks { get; private set; } = true;

    public static void Apply(Harmony harmony)
    {
        try { harmony.Patch(AccessTools.Method(typeof(IVAController), nameof(IVAController.OnFrame)), prefix: new HarmonyMethod(typeof(WindowFocus), nameof(SeatPrefix))); }
        catch (Exception ex) { Log.Error("window focus: hooking failed", ex); }
    }

    /// <summary>Once a frame (Mod).</summary>
    public static void Update()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        bool on = pid == (uint)Environment.ProcessId;
        if (on != _was)
        {
            _was = on;
            if (on) _backAt = Environment.TickCount64;
            else try { ViewportRegistry.MainViewport.GetActiveController().CancelMouseDrag(); } catch { }
            Log.Debug($"window {(on ? "in front" : "behind another")}, camera {ViewportRegistry.MainViewport.Mode}{(HlsCrew.FirstPerson ? " (first person)" : "")}");
        }
        MouseLooks = on && Environment.TickCount64 - _backAt > 300;
    }

    private static void SeatPrefix(IVAController __instance)
    {
        if (MouseLooks) return;
        // the cursor where it is now counts as where it was: no turn this frame, and none left over in the smoothing
        for (int i = 0; i < __instance.LastCursorDiffs.Length; i++) __instance.LastCursorDiffs[i] = default;
        try { __instance.LastCursorPositionScreen = double2.Unpack(Cursor.GetPosition(ViewportRegistry.MainViewport)); } catch { }
    }
}
