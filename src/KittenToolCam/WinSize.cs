using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KittenToolCam;

/// <summary>
/// The windows' size kept through F2 (user 12-22: after F2 the windows came back squashed to their title bar - a window
/// outside the game, on a second monitor, gets a new OS window when it comes back and that one started 32 px tall).
/// Called right after ImGui.Begin (it returns true, so "Begin(..) &amp; WinSize.Keep(..)" leaves the if as it was): for a
/// second after a window comes back, a size under half the one it had is put back; otherwise its size is remembered.
/// 12-23: imgui.ini also keeps a window folded to its title bar, so it looked shrunk at every start: the first time it shows in a
/// session it is unfolded. Folded by the user while playing it stays folded, also after F2.
/// </summary>
internal static class WinSize
{
    private static readonly Dictionary<string, (float2 Size, int Seen, int Back, bool Folded)> Known = new();

    public static bool Keep(string id)
    {
        try
        {
            int f = ImGui.GetFrameCount();
            float2 cur = ImGui.GetWindowSize();
            bool collapsed = ImGui.IsWindowCollapsed();
            Known.TryGetValue(id, out var k);
            int back = k.Seen < f - 1 ? f : k.Back;
            float2 keep = k.Size;
            // back from the last session or from F2 folded, and not by the user in this one
            if (collapsed && f - back < 2 && !k.Folded) { ImGui.SetWindowCollapsed(false); Known[id] = (keep, f, back, false); return true; }
            // saved squashed by an earlier session (no size known yet): a readable one
            if (!collapsed && k.Size.Y <= 60 && cur.Y <= 60) { ImGui.SetWindowSize(new float2(System.Math.Max(cur.X, 480), 560)); Known[id] = (keep, f, back, false); return true; }
            if (!collapsed && f - back < 60 && k.Size.Y > 60 && cur.Y < k.Size.Y * 0.5f) ImGui.SetWindowSize(k.Size);
            else if (!collapsed && cur.Y > 60 && f - back >= 60) keep = cur;
            Known[id] = (keep, f, back, collapsed);
        }
        catch { }
        return true;
    }
}
