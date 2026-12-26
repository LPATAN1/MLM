using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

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

    // ------------------------------------------------------------------ the panel (user 12-22: "una ventana cutre" -> our style)
    // the mission menu's look: black glass, hairlines, white type, one blue for the thing to press. Docked on the right by default,
    // out of the way but readable; its title row moves it, the corner grip makes it wider (and its type bigger with it).
    private static float _w = 400;                 // panel width; the type scales with it (400 = 1)
    private static float2 _off;                    // where the pilot dragged it, from its place on the right
    private static bool _drag, _grip;
    private static readonly Col Ink = new(9, 11, 14, 238), Line = new(255, 255, 255, 34), LineHi = new(255, 255, 255, 90),
        White = new(236, 239, 242, 255), Grey = new(150, 157, 166, 255), Dim = new(110, 116, 124, 255), Blue = new(78, 160, 255, 255),
        GoC = new(96, 222, 128, 255), NoC = new(244, 86, 72, 255), Amber = new(250, 192, 64, 255);

    /// <summary>The panel, every frame. Not inside the flight computer's window: that one may be hidden.</summary>
    public static void DrawWindow()
    {
        if (!Open || Program.MainViewport is not IGameViewport vp) return;
        float k = System.Math.Clamp(_w / 400f, 0.85f, 1.9f), pad = 18 * k, rowH = 26 * k;
        float tSize = 17 * k, sSize = 13 * k, iSize = 13.5f * k;
        // the detail, wrapped to the panel
        var lines = Wrap(Detail, _w - 2 * pad, sSize);
        float h = pad + tSize + 8 * k + lines.Count * (sSize + 5 * k) + 12 * k + Items.Count * rowH + 14 * k + 22 * k + 44 * k + pad;
        float2 home = vp.Position + V(vp.Size.X - _w - 24, (float)System.Math.Round(vp.Size.Y * 0.26f));
        float2 a = home + _off;
        // never off the screen
        float2 lo = vp.Position + V(-_w + 120, 0), hi = vp.Position + V(vp.Size.X - 120, vp.Size.Y - 60);
        float2 fix = V(System.Math.Clamp(a.X, lo.X, hi.X) - a.X, System.Math.Clamp(a.Y, lo.Y, hi.Y) - a.Y);
        _off += fix; a += fix;
        float2 b = a + V(_w, h);
        ImGui.SetNextWindowPos(a - V(6, 6));
        ImGui.SetNextWindowSize(V(_w + 12, h + 12));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_gonogo", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
                                   | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing);
        ImGui.PopStyleVar(2);
        try
        {
            var dl = ImGui.GetWindowDrawList();
            float2 m = ImGui.GetIO().MousePos;
            bool hover = ImGui.IsWindowHovered(), click = hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left), down = ImGui.IsMouseDown(ImGuiMouseButton.Left);
            bool In(float2 p, float2 q) => hover && m.X >= p.X && m.X <= q.X && m.Y >= p.Y && m.Y <= q.Y;
            Box(dl, a, b, Ink, 0);
            Frame(dl, a, b, Line, 0);
            bool allGo = AllGo;
            dl.AddRectFilled(a, V(a.X + 3, b.Y), allGo ? GoC : Amber, 0);
            // title row: what is asked, the time left; it moves the panel
            float y = a.Y + pad;
            Txt(dl, V(a.X + pad, y), White, "GO / NO-GO", tSize);
            string left = Util.Dur.Of(System.Math.Max(Deadline - KsaBridge.Now, 0));
            Txt(dl, V(b.X - pad - W(left, sSize), y + 3 * k), Deadline - KsaBridge.Now < 60 ? Amber : Grey, left, sSize);
            if (click && In(a, V(b.X, y + tSize + 4 * k))) _drag = true;
            y += tSize + 8 * k;
            Txt(dl, V(a.X + pad, y), Amber, Title, sSize + 1);
            y += sSize + 6 * k;
            foreach (string l in lines) { Txt(dl, V(a.X + pad, y), Dim, l, sSize); y += sSize + 5 * k; }
            y += 6 * k;
            dl.AddLine(V(a.X + pad, y), V(b.X - pad, y), Line, 1);
            y += 6 * k;
            // the checks: a light, the name, its value on the right
            foreach (var (label, value, go) in Items)
            {
                float cy = y + rowH / 2;
                dl.AddCircleFilled(V(a.X + pad + 5 * k, cy), 4.5f * k, go ? GoC : NoC, 16);
                Txt(dl, V(a.X + pad + 16 * k, cy - iSize * 0.62f), go ? White : NoC, label, iSize);
                float vw = W(value, iSize - 1), room = _w - 2 * pad - 16 * k - W(label, iSize) - 14 * k;
                string v = vw <= room ? value : Fit(value, room, iSize - 1);
                Txt(dl, V(b.X - pad - W(v, iSize - 1), cy - iSize * 0.58f), go ? Grey : NoC, v, iSize - 1);
                y += rowH;
            }
            y += 8 * k;
            string state = allGo ? "ALL GO" : $"{Items.FindAll(i => !i.Go).Count} NO-GO";
            Txt(dl, V(a.X + pad, y), allGo ? GoC : NoC, state, sSize);
            y += 22 * k;
            // ACCEPT (only with every line green) and ABORT
            float bw = (_w - 2 * pad - 10 * k) / 2, bh = 38 * k;
            float2 aa = V(a.X + pad, y), ab = aa + V(bw, bh), xa = V(ab.X + 10 * k, y), xb = xa + V(bw, bh);
            bool ao = allGo && In(aa, ab), xo = In(xa, xb);
            if (allGo) dl.AddRectFilled(aa, ab, ao ? new Col(110, 178, 255, 255) : Blue, 0);
            else dl.AddRect(aa, ab, Line, 0, ImDrawFlags.None, 1);
            Txt(dl, V((aa.X + ab.X - W("ACCEPT", iSize + 1)) / 2, aa.Y + bh / 2 - (iSize + 1) * 0.6f), allGo ? new Col(6, 12, 22, 255) : Dim, "ACCEPT", iSize + 1);
            if (xo) dl.AddRectFilled(xa, xb, new Col(244, 86, 72, 40), 0);
            dl.AddRect(xa, xb, xo ? NoC : LineHi, 0, ImDrawFlags.None, 1);
            Txt(dl, V((xa.X + xb.X - W("ABORT", iSize + 1)) / 2, xa.Y + bh / 2 - (iSize + 1) * 0.6f), xo ? NoC : White, "ABORT", iSize + 1);
            if (click && ao) Reply(true);
            else if (click && xo) Reply(false);
            // the grip (bottom right): wider or narrower, the type with it
            float2 ga = b - V(16, 16);
            bool go2 = In(ga, b);
            for (int i = 1; i <= 3; i++) dl.AddLine(V(b.X - 4 * i - 2, b.Y - 3), V(b.X - 3, b.Y - 4 * i - 2), go2 || _grip ? White : Dim, 1);
            if (click && go2) _grip = true;
            if (!down) { _drag = false; _grip = false; }
            if (_drag) _off += ImGui.GetIO().MouseDelta;
            if (_grip) { float nw = System.Math.Clamp(m.X - a.X, 320, 760); _off.X -= nw - _w; _w = nw; }
        }
        catch (System.Exception ex) { Util.Log.Debug($"go / no-go draw: {ex.Message}"); }
        finally { ImGui.End(); }
    }

    private static List<string> Wrap(string s, float w, float size)
    {
        var o = new List<string>();
        if (string.IsNullOrEmpty(s)) return o;
        foreach (string para in s.Split('\n'))
        {
        string cur = "";
        foreach (string word in para.Split(' '))
        {
            string t = cur.Length == 0 ? word : cur + " " + word;
            if (W(t, size) > w && cur.Length > 0) { o.Add(cur); cur = word; }
            else cur = t;
        }
        if (cur.Length > 0) o.Add(cur);
        }
        return o;
    }

    private static string Fit(string s, float w, float size)
    {
        while (s.Length > 4 && W(s + "...", size) > w) s = s[..^1];
        return s + "...";
    }
}
