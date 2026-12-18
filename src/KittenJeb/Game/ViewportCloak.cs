using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.ImGuiApi;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Black flashes on a second monitor (user 12-13): a KSA window dragged out of the game becomes its own OS window
/// (ImGui multi-viewport, KSA's own). A tooltip, menu or combo that does not fit inside that window gets ANOTHER new OS
/// window, and ImGui shows it (Platform_ShowWindow) inside UpdatePlatformWindows, before RenderPlatformWindowsDefault has
/// drawn anything into it: for a frame Windows composes an empty black window. KSA's ShowWindow is wrapped: the new
/// window is cloaked (DWM, invisible but alive) before it is shown and uncloaked after two of its frames were presented.
/// </summary>
internal static unsafe class ViewportCloak
{
    private static nint _origShow;
    private static readonly Dictionary<nint, int> Cloaked = new();
    private static bool _failed;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    private const int DWMWA_CLOAK = 13;

    public static void Apply(Harmony h)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var post = AccessTools.Method(typeof(Program), "PostRender");
            if (post == null) { Log.Info("viewport cloak: Program.PostRender not found"); return; }
            h.Patch(post, prefix: new HarmonyMethod(typeof(ViewportCloak), nameof(PostRenderPrefix)),
                postfix: new HarmonyMethod(typeof(ViewportCloak), nameof(PostRenderPostfix)));
            Log.Info("viewport cloak: windows outside the game stay hidden until their first frames are drawn");
        }
        catch (Exception ex) { Log.Error("viewport cloak: hook failed", ex); }
    }

    /// <summary>Wraps KSA's ShowWindow once ImGui's platform backend is up (and again if KSA re-installs its own).</summary>
    private static void PostRenderPrefix()
    {
        if (_failed) return;
        try
        {
            if (ImGui.GetCurrentContext().Ptr == null) return;
            var pio = ImGui.GetPlatformIO();
            nint ours = (nint)(delegate* unmanaged[Cdecl]<ImGuiViewportPtr, void>)&ShowWindow;
            nint cur = pio.Platform_ShowWindow;
            if (cur == 0 || cur == ours) return;
            _origShow = cur;
            pio.Platform_ShowWindow = ours;
        }
        catch (Exception ex) { _failed = true; Log.Error("viewport cloak: install failed", ex); }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void ShowWindow(ImGuiViewportPtr viewport)
    {
        try
        {
            nint hwnd = viewport.PlatformHandleRaw;
            if (hwnd != 0)
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref on, sizeof(int)) == 0) Cloaked[hwnd] = 0;
            }
        }
        catch { }
        if (_origShow != 0) ((delegate* unmanaged[Cdecl]<ImGuiViewportPtr, void>)_origShow)(viewport);
    }

    /// <summary>After the frame (RenderPlatformWindowsDefault ran): uncloak windows that have presented twice.</summary>
    private static void PostRenderPostfix()
    {
        if (Cloaked.Count == 0) return;
        try
        {
            var live = new HashSet<nint>();
            foreach (ImGuiViewportPtr vp in ImGui.GetPlatformIO().Viewports) live.Add(vp.PlatformHandleRaw);
            foreach (var hwnd in new List<nint>(Cloaked.Keys))
            {
                if (!live.Contains(hwnd)) { Cloaked.Remove(hwnd); continue; }   // closed before it was shown
                int n = Cloaked[hwnd] + 1;
                if (n < 2) { Cloaked[hwnd] = n; continue; }
                int off = 0;
                DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref off, sizeof(int));
                Cloaked.Remove(hwnd);
            }
        }
        catch
        {
            // never leave a window invisible: uncloak everything we hold
            foreach (var hwnd in Cloaked.Keys) { int off = 0; try { DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref off, sizeof(int)); } catch { } }
            Cloaked.Clear();
        }
    }
}
