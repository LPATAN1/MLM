using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;

namespace KittenJeb.Game;

/// <summary>
/// The GO / NO-GO poll before every engine start but the landing (user 11-02): every line green, then ACCEPT or ABORT.
/// Drawn on the HLS screens (HlsScreens.PollPage) and in a window of its own, so that it is seen from outside too.
/// </summary>
internal static class HlsPoll
{
    public enum Answer { None, Accepted, Aborted }

    public static bool Open { get; private set; }
    public static string Title { get; private set; } = "";
    public static string Detail { get; private set; } = "";
    public static double Deadline { get; private set; }
    public static Answer Result { get; private set; }
    public static readonly List<(string Label, string Value, bool Go)> Items = new();

    public static bool AllGo
    {
        get
        {
            foreach (var i in Items) if (!i.Go) return false;
            return Items.Count > 0;
        }
    }

    public static void Ask(string title, string detail, double deadline)
    {
        Title = title;
        Detail = detail;
        Deadline = deadline;
        Result = Answer.None;
        Items.Clear();
        Open = true;
    }

    public static void Reply(bool accept)
    {
        if (!Open) return;
        if (accept && !AllGo) return;
        Result = accept ? Answer.Accepted : Answer.Aborted;
        Open = false;
    }

    public static void Close() => Open = false;

    /// <summary>The window, every frame. Not inside the flight computer's: that one may be hidden.</summary>
    public static void DrawWindow()
    {
        if (!Open) return;
        ImGui.SetNextWindowSize(new float2(430, 0), ImGuiCond.Appearing);
        bool stay = true;
        if (ImGui.Begin("GO / NO-GO", ref stay))
        {
            Gui.TextColored(in Gui.Yellow, Title);
            ImGui.TextDisabled(Detail);
            ImGui.Separator();
            foreach (var (label, value, go) in Items)
            {
                if (go) Gui.TextColored(in Gui.Green, $"GO      {label}: {value}");
                else Gui.TextColored(in Gui.Red, $"NO-GO   {label}: {value}");
            }
            ImGui.Separator();
            ImGui.TextDisabled(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{System.Math.Max(Deadline - KsaBridge.Now, 0):0} s to answer"));
            if (AllGo)
            {
                if (ImGui.Button("ACCEPT", new float2(190, 34))) Reply(true);
                ImGui.SameLine();
            }
            if (ImGui.Button("ABORT", new float2(190, 34))) Reply(false);
        }
        ImGui.End();
    }
}
