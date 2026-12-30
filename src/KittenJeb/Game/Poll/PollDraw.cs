using System;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Poll;

internal static class PollDraw
{
    /// <summary>Every frame, whatever window is open: one GO / NO GO beside the other. F2 hides them as the rest.</summary>
    public static void All()
    {
        Flaws.Tick(Environment.TickCount64 / 1000.0);
        if (Program.MainViewport is IGameViewport room) Control.ControlRoom.Frame(room);          // also with F2: they are the room's own screens
        if (Program.MainViewport is not IGameViewport vp || !Program.DrawUI && !Config.Current.KeepWindowsOnF2) return;
        try { LandingModule.DrawCalls(vp, LaunchPoll.Draw(vp, 0)); } catch (Exception ex) { Log.Debug($"go / no go: {ex.Message}"); }
    }
}
