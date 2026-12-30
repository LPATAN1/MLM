using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game;

/// <summary>The tests in the menu (user 12-28): sent off from the Gigabay page, started and stopped on the test stand's own box or on the bar over the view.</summary>
internal static partial class MissionMenu
{
    private static string Kind(TestJob j) => j.Fire ? "static fire" : "cryo test";

    /// <summary>How far this part of a test is, 0..1; -1 nothing to measure.</summary>
    private static double Far(TestJob j)
    {
        double level = TestOps.LevelOf(j), full = j.Fire ? TestLogic.FireLevel(j) : 1;
        return j.Stage switch
        {
            TestStage.Load => level / full, TestStage.Hold => j.T / TestLogic.HoldS, TestStage.Count => j.T / TestLogic.CountS, TestStage.Burn => j.Lit / TestLogic.BurnS(j),
            TestStage.Drain => 1 - level / full, TestStage.Repair => j.T / TestLogic.RepairS, _ => -1
        };
    }

    private static void Gauge(ImDrawListPtr dl, float2 a, float w, double part, Col c)
    {
        Rect(dl, a, a + V(w, 4), Line);
        Rect(dl, a, a + V((float)(w * Math.Clamp(part, 0, 1)), 4), c);
    }
    private static Col Tone(TestJob j) => j.Leaks || j.Result is "broke" or "leak" && j.Stage is TestStage.Drain or TestStage.Repair ? Warn : j.Stage is TestStage.Count or TestStage.Burn ? new Col(255, 150, 60, 255) : Blue;

    /// <summary>One test: what goes on, and what the player can do now. Gives where the next line would be.</summary>
    private static float TestPanel(ImDrawListPtr dl, TestJob j, float x, float yy, float wd)
    {
        float half = (wd - 8) / 2;
        Txt(dl, V(x, yy), White, Cap(Kind(j)), 15);
        string clock = TestLogic.Clock(j);
        if (clock.Length > 0) Txt(dl, V(x + wd - W(clock, 22), yy - 5), Tone(j), clock, 22);
        yy = Lines(dl, V(x, yy + 22), j.Leaks ? Warn : Grey, Cap(TestOps.Says(j)), wd, 3) + 4;
        if (Far(j) is >= 0 and var p) { Gauge(dl, V(x, yy), wd, p, Tone(j)); yy += 12; }
        yy += 4;
        if (j.Stage == TestStage.Ready && !j.Home)
        {
            if (!j.Fire) BigButton(dl, V(x, yy), V(x + wd, yy + 34), "Start the cryo test", true, true, () => j.Ask = "go");
            else
            {
                BigButton(dl, V(x, yy), V(x + half, yy + 34), "1 engine, 15 s", true, !j.Single, () => j.Ask = "go1");
                BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "All six, 1 min", true, j.Single, () => j.Ask = "go");
            }
            yy += 40;
        }
        if (j.Stage is TestStage.Load or TestStage.Hold or TestStage.Count or TestStage.Burn) { BigButton(dl, V(x, yy), V(x + wd, yy + 34), "Stop the test", true, false, () => j.Ask = "abort"); yy += 40; }
        else if (!j.Home && j.Pad < 0 && j.Stage is not (TestStage.Back or TestStage.Refit)) { BigButton(dl, V(x, yy), V(x + wd, yy + 34), j.Stage is TestStage.Strip or TestStage.Fetch ? "Call it off" : "Back to the Gigabay", true, false, () => TestOps.SendHome(j)); yy += 40; }
        return yy;
    }

    /// <summary>On the page of a vehicle in the Gigabay: its two tests, what they cost, and what it has passed.</summary>
    private static float TestButtons(ImDrawListPtr dl, int at, float x, float yy, float wd)
    {
        if (Starfactory.EngineBook.In(at) is not { } c) return yy;
        float half = (wd - 8) / 2;
        string cryo = TestOps.WhyNot(at, false), fire = c.Booster ? TestOps.WhyNotToPad(at) : TestOps.WhyNot(at, true);
        Txt(dl, V(x, yy), Dim, "TESTS AT MASSEY'S", 12);
        string has = c.Cryo && c.Fired ? "both passed" : c.Cryo ? "cryo passed" : c.Fired ? "static fire passed" : "none yet";
        Txt(dl, V(x + wd - W(has, 12), yy), c.Cryo || c.Fired ? Good : Grey, has, 12);
        yy += 17;
        BigButton(dl, V(x, yy), V(x + half, yy + 34), $"Cryo, {Money.Str(TestOps.Price(c, false))}", cryo.Length == 0, !c.Cryo, () => TestOps.Start(at, false));
        if (c.Booster) BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), "Static fire, on a pad", fire.Length == 0, c.Cryo && !c.Fired, () => TestOps.ToPad(at));
        else BigButton(dl, V(x + half + 8, yy), V(x + wd, yy + 34), $"Static fire, {Money.Str(TestOps.Price(c, true))}", fire.Length == 0, c.Cryo && !c.Fired, () => TestOps.Start(at, true));
        yy += 38;
        string no = fire.Length > 0 ? fire : cryo;
        if (no.Length > 0) yy = Lines(dl, V(x, yy), Grey, Cap(no), wd, 2, 12);
        return yy + 4;
    }

    // ------------------------------------------------------------------ over the view, while one is looked at
    private static void TestBar(IGameViewport vp)
    {
        if (TestOps.All.Count == 0) return;
        TestJob? j = TestOps.All.Where(t => t.Live || t.Stage == TestStage.Ready && GroundCam.On).OrderByDescending(t => t.Stage is TestStage.Count or TestStage.Burn).FirstOrDefault(t => t.Pad >= 0 || MasseySite.Seen);
        if (j == null) return;
        const float w = 620, h = 74;
        float2 a = vp.Position + V((float)Math.Round((vp.Size.X - w) / 2), vp.Size.Y - h - (GroundCam.On ? 128 : 190));
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(V(w, h));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.Begin("##kj_test_bar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking);
        ImGui.PopStyleVar(2);
        try
        {
            _m = ImGui.GetIO().MousePos;
            _hover = ImGui.IsWindowHovered();
            _clicked = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            TestStrip(ImGui.GetWindowDrawList(), j, a, a + V(w, h));
        }
        catch (Exception ex) { Log.Debug($"test bar: {ex.Message}"); }
        finally { ImGui.End(); }
        _hoverPanel |= _hover;
    }

    private static void TestStrip(ImDrawListPtr dl, TestJob j, float2 a, float2 b)
    {
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        Txt(dl, a + V(16, 12), White, j.Name, 22);
        float x = a.X + 28 + W(j.Name, 22);
        string clock = TestLogic.Clock(j);
        bool ready = j.Stage == TestStage.Ready;
        float right = b.X - 14 - (ready ? j.Fire ? 236 : 150 : j.Stage is TestStage.Drain or TestStage.Repair ? 0 : 84), end = clock.Length > 0 ? right - 20 - W(clock, 30) : right - 10;
        Txt(dl, V(x, a.Y + 10), Dim, Kind(j).ToUpperInvariant() + (j.Pad >= 0 ? ", " + GroundOps.PadName(j.Pad).ToUpperInvariant() : ", MASSEY'S"), 12);
        Txt(dl, V(x, a.Y + 27), j.Leaks ? Warn : White, Fit(Cap(TestOps.Says(j)), end - x, 14), 14);
        if (clock.Length > 0) Txt(dl, V(end + 10, a.Y + 10), Tone(j), clock, 30);
        if (Far(j) is >= 0 and var p) Gauge(dl, V(a.X + 16, b.Y - 14), b.X - a.X - 32, p, Tone(j));
        if (ready && j.Fire) { BigButton(dl, V(right, a.Y + 14), V(right + 114, a.Y + 46), "1 eng, 15 s", true, !j.Single, () => j.Ask = "go1"); BigButton(dl, V(right + 122, a.Y + 14), V(b.X - 14, a.Y + 46), "All six, 1 min", true, j.Single, () => j.Ask = "go"); }
        else if (ready) BigButton(dl, V(right, a.Y + 14), V(b.X - 14, a.Y + 46), "Start", true, true, () => j.Ask = "go");
        else if (j.Stage is TestStage.Load or TestStage.Hold or TestStage.Count or TestStage.Burn) BigButton(dl, V(right, a.Y + 14), V(b.X - 14, a.Y + 46), "Stop", true, false, () => j.Ask = "abort");
    }
}
