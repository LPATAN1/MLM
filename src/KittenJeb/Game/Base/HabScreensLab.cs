using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using L = KittenJeb.Game.Base.LabLayout;

namespace KittenJeb.Game.Base;

/// <summary>The labs' working screens (user 11-18: "pantallas funcionales"), drawn and touched as the habitat's: a canvas mapped onto the
/// glass in perspective, clicked where the mouse touches it (within reach), only from the side it faces. The science module: the screen wall
/// (the research and its RUN buttons, the colony's tier and milestones, the crew), the laptop on the microscope desk (the experiment), the
/// glovebox's purifier (its atmosphere), the airlock's panel (the crew outside). The process lab's console: the cycle, the researches with
/// RUN, the rigs. Positions from tools/hls/blender/lab_props.py as BaseCatalogLabs places the models (site frame).</summary>
internal static partial class HabScreens
{
    private static Glass G(string kind, double3 c, double3 r, double3 u, double3 n, double wm, double hm, float vw, float vh)
        => new() { Kind = kind, C = c + n * 0.004, R = r, U = u, N = n, Wm = wm, Hm = hm, VW = vw, VH = vh };

    private static readonly double LapTilt = 0.2;

    /// <summary>The science module's glasses. The screen wall turned +90 deg at (-5.7, 1.7): its screens face +X; the laptop on the desk at
    /// (-0.6, 4.4) tilted back 0.2 rad; the purifier on the glovebox at (-3.6, 4.4); the airlock panel on the +X end wall facing -X.</summary>
    private static readonly Glass[] SciGlasses =
    {
        G("sci_research", new(-5.673, 1.7 - 0.88, L.FloorZ + 1.6), new(0, 1, 0), new(0, 0, 1), new(1, 0, 0), 0.8, 1.2, 400, 600),
        G("sci_colony", new(-5.673, 1.7, L.FloorZ + 1.6), new(0, 1, 0), new(0, 0, 1), new(1, 0, 0), 0.8, 1.2, 400, 600),
        G("sci_crew", new(-5.673, 1.7 + 0.88, L.FloorZ + 1.6), new(0, 1, 0), new(0, 0, 1), new(1, 0, 0), 0.8, 1.2, 400, 600),
        G("sci_laptop", new(-0.25, 4.4 + 0.07 - 0.0075 * Math.Cos(LapTilt), L.FloorZ + 0.96 + 0.0075 * Math.Sin(LapTilt)), new(1, 0, 0), new(0, Math.Sin(LapTilt), Math.Cos(LapTilt)),
          new(0, -Math.Cos(LapTilt), Math.Sin(LapTilt)), 0.32, 0.2, 480, 300),
        G("sci_glovebox", new(-3.6 - 0.95, 4.4 - 0.228, L.FloorZ + 1.0), new(1, 0, 0), new(0, 0, 1), new(0, -1, 0), 0.2, 0.12, 300, 180),
        G("sci_airlock", new(5.812, L.Module.Y + 0.8, L.FloorZ + 1.38), new(0, -1, 0), new(0, 0, 1), new(-1, 0, 0), 0.2, 0.14, 300, 210),
    };

    /// <summary>The process lab's console (turned 180 deg at (6.0, 0.8)): its three screens face +Y, the leftmost (as seen) at the larger X.</summary>
    private static readonly Glass[] ProcGlasses =
    {
        G("proc_cycle", new(6.0 + 0.7, 0.643, 1.35), new(-1, 0, 0), new(0, 0, 1), new(0, 1, 0), 0.6, 0.36, 600, 360),
        G("proc_research", new(6.0, 0.643, 1.35), new(-1, 0, 0), new(0, 0, 1), new(0, 1, 0), 0.6, 0.36, 600, 360),
        G("proc_rigs", new(6.0 - 0.7, 0.643, 1.35), new(-1, 0, 0), new(0, 0, 1), new(0, 1, 0), 0.6, 0.36, 600, 360),
    };

    private static void LabScreens(Camera cam, float2 origin, float2 mouse, bool clickRaw, ref bool fontReady)
    {
        foreach (Site s in Sites)
        {
            if (!Labs.IsLab(s) || !s.Complete || BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w || !double4x4.Invert(w, out double4x4 inv)) continue;
            double3 camL = double3.Transform(double3.Zero, inv);
            bool sci = s.Bp.Id == "lab_science";
            if (camL.Length() > 30) continue;
            // the module's screens only from inside it (its walls hold the view), the console's from the hall
            bool inModule = Math.Abs(camL.X - L.Module.X) < L.ModHx && Math.Abs(camL.Y - L.Module.Y) < L.ModHy && camL.Z < L.ModH;
            foreach (Glass g in sci ? SciGlasses : ProcGlasses)
            {
                if (sci && !inModule && g.Kind != "sci_airlock") continue;
                if (double3.Dot(camL - g.C, g.N) < 0.03 || (camL - g.C).Length() > 7) continue;
                if (!fontReady) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; fontReady = true; }
                if (!MapGlass(g, w, cam, origin, mouse, clickRaw, camL)) continue;
                Fill(-6, -6, g.VW + 12, g.VH + 12, Bezel);
                Fill(0, 0, g.VW, g.VH, Bg);
                try
                {
                    switch (g.Kind)
                    {
                        case "sci_research": ResearchScreen(s, g, LabKind.Science); break;
                        case "sci_colony": ColonyScreen(g); break;
                        case "sci_crew": CrewScreen(s, g); break;
                        case "sci_laptop": LaptopScreen(s, g); break;
                        case "sci_glovebox": GloveboxScreen(g); break;
                        case "sci_airlock": SciAirlockScreen(s, g); break;
                        case "proc_cycle": CycleScreen(s, g); break;
                        case "proc_research": ResearchScreen(s, g, LabKind.Process); break;
                        case "proc_rigs": RigsScreen(s, g); break;
                    }
                }
                catch (Exception ex) { KittenJeb.Util.Log.Debug($"lab screen {g.Kind}: {ex.Message}"); }
            }
        }
    }

    private static void Header(Glass g, string title, string right, ImColor8 rc)
    {
        Fill(0, 0, g.VW, 42, Card);
        Text(14, 11, 19, title, White);
        if (right.Length > 0) Text(g.VW - 14, 13, 15, right, rc, 1);
    }

    private static string Cut(string t, int n) => t.Length > n ? t[..(n - 1)] + "." : t;

    /// <summary>The research this lab is on, its bar; the researches of its kind it can start now, each with RUN; the queue.</summary>
    private static void ResearchScreen(Site s, Glass g, LabKind kind)
    {
        bool tall = g.VH > g.VW;
        string cur = Labs.ProjectOf(s);
        Header(g, "RESEARCH", $"TIER {Research.Tier}", Green);
        float y = 54;
        if (ResearchTree.All.TryGetValue(cur, out ResearchNode? n))
        {
            Text(14, y, 13, "NOW", Grey); y += 18;
            Text(14, y, tall ? 18 : 17, Cut(n.Name, tall ? 30 : 46), White); y += 26;
            Bar(14, y, g.VW - 28, 10, Research.Fraction(n), Amber); y += 16;
            double left = Math.Max(0, n.Days - Research.Of(n.Id).Days) / Math.Max(0.01, Research.M(Stat.LabSpeed));
            Text(14, y, 13, $"{Research.Fraction(n) * 100:0} %   ~{left:0} lab-days left   materials {Research.Of(n.Id).Used}/{Research.CostItems(n)}", Grey); y += 22;
        }
        else { Text(14, y, 16, "IDLE: pick one below", Amber); y += 28; }
        Fill(14, y, g.VW - 28, 1, Rule); y += 8;
        Text(14, y, 13, "AVAILABLE NOW", Grey); y += 20;
        var avail = ResearchTree.List.Where(x => x.Lab == kind && Research.Available(x)).OrderBy(x => x.Tier).ThenBy(x => x.Days).Take(tall ? 10 : 5).ToList();
        if (avail.Count == 0) { Text(14, y, 14, "nothing: finish the researches before them", Grey); y += 20; }
        float bh = tall ? 40 : 34;
        foreach (ResearchNode a in avail)
        {
            bool on = a.Id == cur;
            Fill(14, y, g.VW - 28, bh - 4, on ? new ImColor8(22, 52, 34, 255) : Card);
            Text(22, y + 4, 14, Cut(a.Name, tall ? 26 : 44), on ? Green : White);
            Text(22, y + (bh - 4) / 2 + 2, 12, $"T{a.Tier}  {a.Days:0} d  {(a.Fx.Length > 0 ? Research.Describe(a.Fx[0]) : a.Unlock.Length > 0 ? "unlocks " + Research.UnlockName(a.Unlock[0]) : "")}", Grey);
            if (!on && Button(g.VW - 90, y + 4, 70, bh - 12, "RUN", true, false, 15)) { Labs.Assign(s, a.Id); Toast($"{s.Name}: {a.Name}"); }
            y += bh;
            if (y > g.VH - 46) break;
        }
        Text(14, g.VH - 24, 13, Fresh ? _toast : $"queued {Research.Queue.Count}  -  done {Research.Finished.Count}/{ResearchTree.List.Count}", Fresh ? Amber : Grey);
    }

    /// <summary>The colony: its tier, the next gate and its milestones, the researches done by branch.</summary>
    private static void ColonyScreen(Glass g)
    {
        Header(g, "THE COLONY", $"TIER {Research.Tier}", Green);
        if (Econ.Money.On && Button(14, g.VH - 44, g.VW - 28, 34, Econ.Findings.Label, Econ.Findings.Waiting >= 1, false, 14)) Toast($"results sent: +{Econ.Money.Str(Econ.Findings.Send("laboratory"))}");
        float y = 56;
        ResearchNode? gate = ResearchTree.List.FirstOrDefault(n => n.Gate > 0 && !Research.Done(n.Id));
        if (gate != null)
        {
            Text(14, y, 13, $"NEXT: TIER {gate.Gate}", Grey); y += 18;
            Text(14, y, 17, Cut(gate.Name, 30), White); y += 26;
            Bar(14, y, g.VW - 28, 8, Research.Fraction(gate), Amber); y += 18;
            foreach (var (label, have, need) in Research.Milestone(gate.Needs))
            {
                Text(14, y, 13, label, have >= need ? Green : White);
                Text(g.VW - 14, y, 13, $"{Math.Min(have, need):#,0.#} / {need:#,0}", Grey, 1); y += 17;
                Bar(14, y, g.VW - 28, 5, need > 0 ? have / need : 1, have >= need ? Green : Blue); y += 14;
            }
        }
        else { Text(14, y, 17, "ALL GATES PASSED", Green); y += 26; }
        Fill(14, y, g.VW - 28, 1, Rule); y += 10;
        Text(14, y, 13, "DONE BY BRANCH", Grey); y += 22;
        foreach (string br in ResearchTree.Branches)
        {
            int d = ResearchTree.List.Count(n => n.Branch == br && Research.Done(n.Id)), all = ResearchTree.List.Count(n => n.Branch == br);
            Text(14, y, 14, br, White);
            Text(g.VW - 14, y, 14, $"{d}/{all}", Grey, 1); y += 18;
            Bar(14, y, g.VW - 28, 5, all > 0 ? (double)d / all : 0, Green); y += 14;
        }
        double o2 = MiningWorld.T2s.Values.Sum(t => t.O2RateKgH) * 24 / 1000;
        Fill(14, y, g.VW - 28, 1, Rule); y += 10;
        Text(14, y, 13, "OXYGEN NOW", Grey);
        Text(g.VW - 14, y, 17, $"{o2:0.0} t/day", o2 > 1 ? Green : Grey, 1);
    }

    /// <summary>The crew: each kitten, where it is, its helmet, what it does; the module's power and air.</summary>
    private static void CrewScreen(Site s, Glass g)
    {
        Header(g, "CREW", s.Name.ToUpperInvariant(), Grey);
        float y = 56;
        if (Labs.SciOf(s) is not ScienceLab sl) return;
        foreach (ScienceLab.Sci k in sl.Crew)
        {
            bool inside = Math.Abs(k.Pos.X - L.Module.X) < L.ModHx && Math.Abs(k.Pos.Y - L.Module.Y) < L.ModHy;
            Fill(14, y, g.VW - 28, 120, Card);
            Text(24, y + 8, 20, k.Name.ToUpperInvariant(), White);
            Text(g.VW - 24, y + 12, 14, inside ? "INSIDE" : k.Out ? "OUTSIDE" : "AIRLOCK", inside ? Green : Amber, 1);
            Text(24, y + 40, 13, $"helmet {(k.Helmet ? "ON" : "on its hook")}", k.Helmet ? Amber : Grey);
            Text(24, y + 60, 13, Cut(k.Task, 34), White);
            double dist = Math.Sqrt(k.Pos.X * k.Pos.X + k.Pos.Y * k.Pos.Y);
            Text(24, y + 82, 13, k.Out ? $"{dist:0} m from the module   suit O2 98 %" : "suit stowed", Grey);
            y += 130;
        }
        Fill(14, y, g.VW - 28, 1, Rule); y += 10;
        Text(14, y, 13, "MODULE", Grey); y += 20;
        Text(14, y, 15, $"power {sl.Supply * 100:0} %   {sl.DemandW / 1000:0} kW", sl.Supply > 0.3 ? Green : Red); y += 22;
        Text(14, y, 15, "cabin 70 kPa  21 C  O2 30 %", White); y += 22;
        Text(14, y, 15, sl.Habitat ? "habitat: on the colony's life support" : "NO HABITAT: the crew cannot stay", sl.Habitat ? Green : Red); y += 22;
        Text(14, y, 13, $"instruments set out: {sl.Deployed.Count}", Grey);
    }

    /// <summary>The laptop: the experiment running (its log, what is measured).</summary>
    private static void LaptopScreen(Site s, Glass g)
    {
        Header(g, "EXPERIMENT", DateTime.Now.ToString("HH:mm"), Grey);
        float y = 54;
        if (Labs.SciOf(s) is not ScienceLab sl || sl.Node is not ResearchNode n) { Text(14, y, 16, "no experiment: RUN one on the screen wall", Amber); return; }
        Text(14, y, 17, Cut(n.Name, 40), White); y += 26;
        Bar(14, y, g.VW - 28, 8, Research.Fraction(n), Amber); y += 18;
        foreach (string ln in WrapLines(n.See, 52).Take(3)) { Text(14, y, 13, ln, Grey); y += 17; }
        y += 6;
        Text(14, y, 13, "LOG", Blue); y += 18;
        int cyc = (int)(Research.Of(n.Id).Days * 4);
        for (int k = 0; k < 3; k++)
        {
            int c = Math.Max(0, cyc - k);
            Text(14, y, 13, $"run {c + 1}: {(k == 0 ? "in progress" : "logged")}  sample {(char)('A' + c % 26)}{c % 7 + 1}", k == 0 ? Amber : Grey); y += 17;
        }
    }

    private static IEnumerable<string> WrapLines(string t, int n)
    {
        var line = "";
        foreach (string word in t.Split(' '))
        {
            if (line.Length + word.Length + 1 > n) { yield return line; line = word; }
            else line = line.Length == 0 ? word : line + " " + word;
        }
        if (line.Length > 0) yield return line;
    }

    /// <summary>The glovebox's purifier: argon at a little over the cabin's pressure, oxygen and water below 1 ppm (the regolith samples never
    /// see air or water).</summary>
    private static void GloveboxScreen(Glass g)
    {
        double t = Environment.TickCount64 / 1000.0;
        Fill(0, 0, g.VW, 34, Card);
        Text(10, 8, 15, "GLOVEBOX  Ar", White);
        Text(10, 46, 14, "O2", Grey); Text(g.VW - 10, 44, 18, $"{0.4 + 0.05 * Math.Sin(t * 0.3):0.00} ppm", Green, 1);
        Text(10, 76, 14, "H2O", Grey); Text(g.VW - 10, 74, 18, $"{0.7 + 0.08 * Math.Sin(t * 0.21):0.00} ppm", Green, 1);
        Text(10, 106, 14, "dP", Grey); Text(g.VW - 10, 104, 18, $"+{2.1 + 0.1 * Math.Sin(t * 0.5):0.0} mbar", White, 1);
        Text(10, g.VH - 26, 13, "purifier: circulating", Grey);
    }

    /// <summary>The airlock's panel by the inner hatch: who is outside, the chamber.</summary>
    private static void SciAirlockScreen(Site s, Glass g)
    {
        Fill(0, 0, g.VW, 34, Card);
        Text(10, 8, 15, "AIRLOCK", White);
        if (Labs.SciOf(s) is not ScienceLab sl) return;
        int outN = sl.Crew.Count(k => k.Out), inLock = sl.Crew.Count(k => !k.Out && !(Math.Abs(k.Pos.X - L.Module.X) < L.ModHx && Math.Abs(k.Pos.Y - L.Module.Y) < L.ModHy));
        Text(10, 46, 16, inLock > 0 ? "CYCLING" : outN > 0 ? "OUTER SIDE" : "CABIN SIDE", inLock > 0 ? Amber : Green);
        Text(10, 76, 14, $"crew outside: {outN}", outN > 0 ? Amber : Grey);
        foreach (var (k, i) in sl.Crew.Select((k, i) => (k, i)).Where(x => x.k.Out))
            Text(10, 100 + i * 22, 13, $"{k.Name}: {Cut(k.Task, 22)}", White);
        Text(10, g.VH - 26, 13, "chamber 0 / 70 kPa", Grey);
    }

    // ---- the process lab's console
    private static readonly string[] PhaseNames = { "next cycle", "material from the rack", "loading the rig", "starting the rig", "RUNNING", "unloading", "results" };

    private static void CycleScreen(Site s, Glass g)
    {
        if (Labs.ProcOf(s) is not ProcessLab pl) return;
        Header(g, "LAB CYCLE", pl.Running ? "RUNNING" : pl.Node != null ? "PREPARING" : "IDLE", pl.Running ? Green : Amber);
        float y = 54;
        if (pl.Node is not ResearchNode n) { Text(14, y, 16, Cut(pl.Status, 60), Amber); return; }
        Text(14, y, 17, Cut(n.Name, 50), White); y += 26;
        Bar(14, y, g.VW - 28, 9, Research.Fraction(n), Amber); y += 18;
        Text(14, y, 14, $"cycle {pl.Cycle + 1}   {PhaseNames[Math.Clamp(pl.Phase, 0, 6)]}", White); y += 22;
        Text(14, y, 14, $"rig: {LabLayout.Place(pl.Rig).Name}", Grey); y += 20;
        Text(14, y, 14, $"sample: {pl.Sample}", Grey); y += 20;
        if (pl.Phase == 4 && pl.RunH > 0) { Text(14, y, 13, $"run {pl.RunT * 60:0} / {pl.RunH * 60:0} min", Grey); y += 16; Bar(14, y, g.VW - 28, 6, pl.RunT / pl.RunH, Green); y += 14; }
        Text(14, g.VH - 26, 13, $"crew {pl.Present}/2   power {pl.Supply * 100:0} %   {pl.DemandW / 1000:0} kW", pl.Present >= 2 ? Green : Amber);
    }

    private static void RigsScreen(Site s, Glass g)
    {
        if (Labs.ProcOf(s) is not ProcessLab pl) return;
        Header(g, "RIGS", "", Grey);
        float y = 52;
        Rig[] mine = pl.Node?.Rigs ?? Array.Empty<Rig>();
        int col = 0;
        foreach (LabLayout.RigPlace rp in LabLayout.Rigs)
        {
            bool now = pl.Rig == rp.Rig && pl.Node != null, used = mine.Contains(rp.Rig);
            float x = 14 + col * (g.VW - 28) / 2;
            Fill(x, y, (g.VW - 28) / 2 - 6, 22, now ? new ImColor8(22, 52, 34, 255) : Card);
            Text(x + 8, y + 3, 13, Cut(rp.Name[4..], 26), now ? Green : used ? White : Grey);
            if (now) Text(x + (g.VW - 28) / 2 - 14, y + 3, 13, pl.Running ? "ON" : "SET UP", Green, 1);
            col++;
            if (col == 2) { col = 0; y += 26; }
        }
        Text(14, g.VH - 26, 13, "white: this research's rigs", Grey);
    }
}
