using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The first base's tutorial on the screen (Tutorial: its steps): a card where OBJECTIVES goes, and a pulsing frame with an arrow on what to press.
/// Outside the base view only the card, under the RTS button.</summary>
internal static partial class GameHud
{
    /// <summary>The RTS view's own buttons as drawn this frame, by their text (screen pixels).</summary>
    internal static readonly Dictionary<string, (float2 a, float2 b)> RtsMarks = new();
    private static readonly Dictionary<string, (float2 a, float2 b)> HudMarks = new();     // the build bar's and its cards (design pixels)
    private static Tutorial.View? _tut;
    private static bool _alone;
    private static int _tutAt = -1;
    private static double _tutNew = -10, _tutLeft;

    /// <summary>With the base view closed: the card alone, at the start, and for a moment after leaving the view half way.</summary>
    public static void DrawAlone(IGameViewport vp, ImDrawListPtr worldDl, float2 mouse)
    {
        if (Config.Current.TutorialOff) return;
        _alone = true;
        try { Draw(vp, worldDl, mouse); }
        finally { _alone = false; }
    }

    private static void TutorialStep()
    {
        _tut = Config.Current.TutorialOff ? null : Tutorial.Next(Tutorial.Read(_open), Clock);
        if (_tut == null) { _tutAt = -1; return; }
        if (Tutorial.At != _tutAt) { if (_tutAt >= 0) _tutNew = Clock; _tutAt = Tutorial.At; }
        if (!_alone) _tutLeft = Clock;
        else if (Tutorial.At > 0 && Clock - _tutLeft > 12) _tut = null;
    }

    private static bool TutorialPanel(ImDrawListPtr dl)
    {
        if (_tut is not { } v) return false;
        const float w = 350;
        var lines = new List<string>();
        foreach (string part in v.Text.Split('\n')) lines.AddRange(Wrap(part, w - 32));
        float h = 34 + 30 + lines.Count * 19 + 14 + 36;
        float x0 = VP0.X + VS.X / 2 - w / 2, y0 = VP0.Y + 172;
        if (!_alone && Rects.TryGetValue(PResources, out var rr)) { x0 = rr.a.X; y0 = rr.b.Y + 54; }
        float2 a = Float(_alone ? "tutorial0" : "tutorial", V(x0, y0), V(w, h), 28), b = a + V(w, h);
        if (!_alone) _goalsRect = (a, b);
        bool fresh = Clock - _tutNew < 1.6;
        Col col = Tutorial.Over || fresh ? Good : Accent;
        Glass(dl, a, b, 10, col, fresh ? 1 - (float)((Clock - _tutNew) / 1.6) : 0);
        Header(dl, a, b, "YOUR FIRST BASE", col, "star", Tutorial.Over ? "" : $"{Tutorial.At + 1}/{Tutorial.Count}", 12, 28);
        float y = a.Y + 38;
        if (fresh && !Tutorial.Over) { Icon(dl, "check", V(b.X - 24, y + 9), 8, Good); }
        Txt(dl, V(a.X + 16, y), Text, v.Title, 17);
        y += 26;
        foreach (string s in lines)
        {
            if (s[0] is '+' or '-')
            {
                bool on = s[0] == '+';
                if (on) Icon(dl, "check", V(a.X + 23, y + 9), 6, Good); else Frame(dl, V(a.X + 18, y + 4), V(a.X + 28, y + 14), Muted, 1);
                Txt(dl, V(a.X + 38, y), on ? Good : A(Text, 220), s[1..]);
            }
            else Txt(dl, V(a.X + 16, y), A(Text, 220), s);
            y += 19;
        }
        Bar(dl, V(a.X + 16, y + 5), w - 32, 4, v.Need > 0 ? v.Have / v.Need : 0, col);
        string end = Tutorial.Over ? "GOT IT" : "SKIP TUTORIAL";
        float bw = W(end, 12) + 24;
        if (Btn(dl, V(b.X - 14 - bw, b.Y - 32), V(b.X - 14, b.Y - 9), end, Tutorial.Over ? Good : Muted))
        {
            if (!Tutorial.Over) BaseUi.Say("tutorial off: the BASE * window brings it back");
            Tutorial.Finish();
        }
        return In(a, b);
    }

    /// <summary>The frame and the arrow on the thing to press, over everything.</summary>
    private static void TutorialMark(ImDrawListPtr dl)
    {
        if (_tut is not { Mark.Length: > 0 } v || _menu.Length > 0) return;
        float2 a, b;
        if (HudMarks.TryGetValue(v.Mark, out var hm)) (a, b) = hm;
        else
        {
            if (RtsMarks.TryGetValue(v.Mark, out var rm)) (a, b) = rm;
            else if (!v.Mark.StartsWith("crate") || !StarAntRts.CrateMark(v.Mark, out a, out b)) return;
            float sc = HudKit.TextScale;
            a = VP0 + (a - VP0) * (1 / sc); b = VP0 + (b - VP0) * (1 / sc);
        }
        // never off the screen: at its edge, toward what is out of sight
        float cx = Math.Clamp((a.X + b.X) / 2, VP0.X + 40, VP0.X + VS.X - 40), p = Pulse(1.1), hop = 7 * Pulse(1.6);
        Frame(dl, a - V(4 + 2 * p, 4 + 2 * p), b + V(4 + 2 * p, 4 + 2 * p), A(Accent, (byte)(150 + 105 * p)), 7, 2.5f);
        bool below = a.Y - VP0.Y < 150;                // no room over it: from under, pointing up
        float tip = Math.Clamp(below ? b.Y + 10 + hop : a.Y - 10 - hop, VP0.Y + 60, VP0.Y + VS.Y - 60), d = below ? 1 : -1;
        void Arrow(float grow, Col c)
        {
            dl.AddTriangleFilled(V(cx, tip - d * grow * 1.5f), V(cx - 15 - grow, tip + d * (18 + grow)), V(cx + 15 + grow, tip + d * (18 + grow)), c.U);
            float y0 = tip + d * (17 + grow), y1 = tip + d * (36 + grow);
            dl.AddRectFilled(V(cx - 6 - grow, Math.Min(y0, y1)), V(cx + 6 + grow, Math.Max(y0, y1)), c);
        }
        Arrow(2.5f, new Col(8, 12, 18, 230));
        Arrow(0, Accent);
    }
}
