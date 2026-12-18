using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>KSA 6067 diagnostic (12-12): the game closed itself 1 s after start-up twice. Logs who asks KSA to exit.</summary>
internal static class ExitTrace
{
    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(App), nameof(App.RequestExit), new[] { typeof(int) });
            if (m != null) h.Patch(m, prefix: new HarmonyMethod(typeof(ExitTrace), nameof(Prefix)));
            // an exception leaving the frame ends App.Run; Main's finally then dies in Dispose and the cause is lost
            foreach (string name in new[] { "OnFrame", "OnClose", "Exit" })
            {
                var f = AccessTools.Method(typeof(Program), name);
                if (f == null) continue;
                if (name == "OnFrame") h.Patch(f, finalizer: new HarmonyMethod(typeof(ExitTrace), nameof(FrameFinalizer)));
                else h.Patch(f, prefix: new HarmonyMethod(typeof(ExitTrace), nameof(ClosePrefix)));
            }
            var run = AccessTools.Method(typeof(App), "Run");
            if (run != null) h.Patch(run, finalizer: new HarmonyMethod(typeof(ExitTrace), nameof(FrameFinalizer)));
        }
        catch (Exception ex) { Log.Error("exit trace hook failed", ex); }
    }

    private static Exception? FrameFinalizer(Exception? __exception, System.Reflection.MethodBase __originalMethod)
    {
        if (__exception != null)
            try { Log.Error($"EXCEPTION leaving {__originalMethod.Name}: {__exception}"); } catch { }
        return __exception;
    }

    private static void ClosePrefix(System.Reflection.MethodBase __originalMethod)
    {
        try { Log.Warn($"EXIT via Program.{__originalMethod.Name} from:\n{Environment.StackTrace}"); } catch { }
    }

    private static void Prefix(int exitCode)
    {
        try { Log.Warn($"EXIT requested (code {exitCode}) from:\n{Environment.StackTrace}"); } catch { }
    }
}
