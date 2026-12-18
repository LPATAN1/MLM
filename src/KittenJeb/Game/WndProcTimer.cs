using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using KittenJeb.Util;

namespace KittenJeb.Game;

/// <summary>
/// Development only (LegTest "kprof=1"): times every Windows message the game window handles (its window procedure
/// subclassed). The ~0.7 s stutters every few seconds are inside Glfw.PollEvents (10-30: not the GPU, the jobs, the
/// mods, the RGB tools, the overlays or OBS); per stutter this says which messages came in and how long each took -
/// or that none did and Windows itself held the call.
/// </summary>
internal static class WndProcTimer
{
    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern IntPtr CallWindowProc(IntPtr prev, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private const int GWLP_WNDPROC = -4;
    private static WndProc? _hook;                    // kept alive: the native side only holds a function pointer
    private static IntPtr _prev, _hwnd;
    private static long _inWndProc;                   // ticks spent in the window procedure since the last frame mark
    private static readonly List<(uint msg, long wp, double ms)> _msgs = new();
    private static readonly Dictionary<uint, int> _counts = new();

    public static void Start()
    {
        try
        {
            _hwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (_hwnd == IntPtr.Zero) { Log.Warn("WNDPROC: no main window"); return; }
            _hook = Hook;
            _prev = SetWindowLongPtr(_hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(_hook));
            Log.Info($"WNDPROC: timing the game window's messages (hwnd 0x{_hwnd.ToInt64():X})");
        }
        catch (Exception ex)
        {
            Log.Warn($"WNDPROC: {ex.Message}");
        }
    }

    private static IntPtr Hook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        long t0 = Stopwatch.GetTimestamp();
        IntPtr r = CallWindowProc(_prev, hWnd, msg, wParam, lParam);
        long dt = Stopwatch.GetTimestamp() - t0;
        _inWndProc += dt;
        double ms = dt * 1000.0 / Stopwatch.Frequency;
        lock (_msgs)
        {
            _counts[msg] = _counts.TryGetValue(msg, out int c) ? c + 1 : 1;
            if (ms > 5 && _msgs.Count < 200) _msgs.Add((msg, wParam.ToInt64(), ms));
        }
        return r;
    }

    /// <summary>A PollEvents gap from KsaProfiler: when long, what the window procedure did in it.</summary>
    public static void Gap(double gapMs)
    {
        double inProc = _inWndProc * 1000.0 / Stopwatch.Frequency;
        _inWndProc = 0;
        List<(uint msg, long wp, double ms)> slow;
        Dictionary<uint, int> counts;
        lock (_msgs)
        {
            slow = new List<(uint, long, double)>(_msgs);
            counts = new Dictionary<uint, int>(_counts);
            _msgs.Clear();
            _counts.Clear();
        }
        if (gapMs < 200) return;
        string s = string.Join(", ", slow.OrderByDescending(m => m.ms).Take(6).Select(m => $"{Name(m.msg)} wp 0x{m.wp:X} {m.ms:0} ms"));
        string c = string.Join(", ", counts.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{Name(kv.Key)} x{kv.Value}"));
        Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"WNDPROC stutter: PollEvents {gapMs:0} ms, of it in the window procedure {inProc:0} ms; slow messages: {(s.Length > 0 ? s : "none")}; messages: {c}"));
    }

    private static string Name(uint m) => m switch
    {
        0x0001 => "CREATE", 0x0005 => "SIZE", 0x0006 => "ACTIVATE", 0x0007 => "SETFOCUS", 0x0008 => "KILLFOCUS",
        0x000F => "PAINT", 0x0014 => "ERASEBKGND", 0x001A => "SETTINGCHANGE", 0x001C => "ACTIVATEAPP", 0x0020 => "SETCURSOR",
        0x0024 => "GETMINMAXINFO", 0x003D => "GETOBJECT", 0x0046 => "WINDOWPOSCHANGING", 0x0047 => "WINDOWPOSCHANGED",
        0x007E => "DISPLAYCHANGE", 0x0084 => "NCHITTEST", 0x0086 => "NCACTIVATE", 0x00A0 => "NCMOUSEMOVE", 0x00FE => "INPUT_DEVICE_CHANGE",
        0x00FF => "INPUT", 0x0100 => "KEYDOWN", 0x0101 => "KEYUP", 0x0102 => "CHAR", 0x0104 => "SYSKEYDOWN", 0x0112 => "SYSCOMMAND",
        0x0113 => "TIMER", 0x0200 => "MOUSEMOVE", 0x0201 => "LBUTTONDOWN", 0x0202 => "LBUTTONUP", 0x020A => "MOUSEWHEEL",
        0x0218 => "POWERBROADCAST", 0x0219 => "DEVICECHANGE", 0x0281 => "IME_SETCONTEXT", 0x0282 => "IME_NOTIFY",
        0x02A3 => "MOUSELEAVE", 0x02E0 => "DPICHANGED", 0x031A => "THEMECHANGED", 0x0320 => "DWMCOLORIZATIONCHANGED",
        0x031E => "DWMCOMPOSITIONCHANGED", 0x0400 => "USER",
        _ => $"0x{m:X4}"
    };
}
