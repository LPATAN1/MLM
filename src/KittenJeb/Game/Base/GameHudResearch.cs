using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>The research in the HUD (docs/PROGRESION.md), v2 (user 11-18: "el menú es poco intuitivo, necesita mucha lectura"): read at a
/// glance - a line on top that always says what to do next; the cards show their effect as one big number and their state as an icon (done,
/// running with its bar, queued, available glowing, locked dimmed); hovering a card lights the researches it needs, with lines; the selected
/// one's card leads with what you get in big numbers and ONE button (START: in a free lab, else queued; FIRST: the research before it; BUILD
/// A LAB); the long texts only on hover. Debug: unlock the tiers, reset, labs x100.</summary>
internal static partial class GameHud
{
    private static bool _research;
    private static string _rBranch = "PROCESS", _rSel = "", _rHover = "";

    private static readonly Col RDone = new(90, 200, 120), RRun = new(250, 192, 64), RQueue = new(110, 190, 255), RAvail = new(235, 240, 248), RLock = new(110, 120, 135);
    private static Col BranchCol(string b) => b switch
    {
        "PROCESS" => new Col(244, 140, 40), "MINING" => new Col(200, 150, 100), "POWER" => new Col(250, 192, 64), "ROBOTICS" => new Col(110, 190, 255),
        "MATERIALS" => new Col(180, 160, 255), "SCIENCE" => new Col(120, 220, 160), "UPGRADES" => new Col(255, 120, 200), _ => new Col(240, 240, 250),
    };
    private static string BranchGlyph(string b) => b switch
    {
        "PROCESS" => "factory", "MINING" => "mine", "POWER" => "power", "ROBOTICS" => "robot", "MATERIALS" => "ingot", "SCIENCE" => "home", "UPGRADES" => "star", _ => "build",
    };

    private static List<Site> LabsOn(string id) => Sites.Where(s => Labs.IsLab(s) && s.Complete && Labs.ProjectOf(s) == id).ToList();

    private enum RState { Done, Running, Queued, Available, Locked }

    private static RState StateOf(ResearchNode n) =>
        Research.Done(n.Id) || Research.AtLimit(n) ? RState.Done : LabsOn(n.Id).Count > 0 ? RState.Running : Research.Queue.Contains(n.Id) ? RState.Queued
        : Research.Available(n) ? RState.Available : RState.Locked;

    private static Col StateCol(RState s) => s switch { RState.Done => RDone, RState.Running => RRun, RState.Queued => RQueue, RState.Available => RAvail, _ => RLock };

    /// <summary>A research's headline: its first effect as a big signed number and a short name, good in green (lower-better stats shown as a
    /// saving: energy -8 %), or what it unlocks, or the tier it opens.</summary>
    private static (string big, string label, Col col) Headline(ResearchNode n)
    {
        if (n.Gate > 0) return ($"T{n.Gate}", "opens the tier", RDone);
        if (n.Unlock.Length > 0) return ("NEW", Research.UnlockName(n.Unlock[0]), RRun);
        if (n.Fx.Length == 0) return ("", "", Muted);
        Fx f = n.Fx[0];
        double pct = (f.M - 1) * 100;
        return ($"{(pct >= 0 ? "+" : "")}{pct:0}%", ShortStat(f.S), RDone);
    }

    private static string ShortStat(Stat s) => s switch
    {
        Stat.MreEnergy => "O2 energy", Stat.CellCurrent => "O2 per cell", Stat.AnodeLife => "anode life", Stat.CellKeep => "cell heat loss", Stat.Liquefy => "LOX energy",
        Stat.Elevator => "refinery feed", Stat.BweRate => "excavator", Stat.TruckSpeed => "truck speed", Stat.TruckCap => "truck load", Stat.DrumLoad => "drum load",
        Stat.ScanSpeed => "prospecting", Stat.BuildTime => "build time", Stat.RobotDrain => "robot power", Stat.RobotBattery => "robot battery", Stat.PrintTime => "print time",
        Stat.Solar => "solar", Stat.BatteryCap => "batteries", Stat.ReactorEta => "reactor", Stat.Radiator => "radiators", Stat.FuelRecovery => "fuel recovery",
        Stat.FuelSlag => "fuel plant", Stat.LabSpeed => "research", Stat.T1Plant => "T1 plant", Stat.CastSpeed => "casting", Stat.FarmGrowth => "crops", _ => s.ToString(),
    };

    // ------------------------------------------------------------------ what to do next (the line on top)
    private static (string text, Col col, Action? act) NextStep()
    {
        var labs = Sites.Where(Labs.IsLab).ToList();
        if (labs.Count == 0) return ("1.  Build a research lab:  BUILD > SCIENCE > Process research lab  (two Optimus run it)   -  click here", RRun, () => { _open = "SCIENCE"; _research = false; });
        if (!labs.Any(s => s.Complete)) return ("Your lab is being built - meanwhile pick what it will research: click a glowing card, then START", RQueue, null);
        var idle = labs.Where(s => s.Complete && Labs.ProjectOf(s).Length == 0).ToList();
        if (idle.Count > 0) return ($"{idle[0].Name} is idle  -  click a glowing card, then START", RRun, null);
        Site w = labs.First(s => s.Complete);
        string p = Labs.ProjectOf(w);
        if (ResearchTree.All.TryGetValue(p, out ResearchNode? n))
            return ($"{w.Name}: {n.Name}  {Research.Fraction(n) * 100:0} %   -   START more to queue them (the labs take the queue in order)", RDone, () => { _rSel = n.Id; _rBranch = n.Branch; });
        return ("", Muted, null);
    }

    /// <summary>The one button: what it says and what it does for this research.</summary>
    private static (string label, Col col, bool enabled, Action act) Primary(ResearchNode n)
    {
        if (Research.Done(n.Id)) return ("DONE", RDone, false, () => { });
        if (Research.AtLimit(n)) return ("MAX: AT ITS PHYSICAL LIMIT", RDone, false, () => { });
        var kind = n.Lab == LabKind.Science ? "lab_science" : "lab_process";
        var labs = Sites.Where(s => s.Bp.Id == kind).ToList();
        if (!Research.PreDone(n))
        {
            ResearchNode first = n.Pre.Select(p => ResearchTree.All[p]).First(p => !Research.Done(p.Id));
            return ($"FIRST: {first.Name}", Warn, true, () => { _rSel = first.Id; _rBranch = first.Branch; });
        }
        if (!Research.MilestoneMet(n.Needs)) return ("REACH THE MILESTONES FIRST", Warn, false, () => { });
        if (labs.Count == 0) return (n.Lab == LabKind.Science ? "BUILD A SCIENCE MODULE" : "BUILD A PROCESS LAB", RRun, true, () => { _open = "SCIENCE"; _research = false; });
        if (LabsOn(n.Id).Count > 0) return ("RUNNING", RRun, false, () => { });
        Site? free = labs.FirstOrDefault(s => s.Complete && (Labs.ProjectOf(s).Length == 0 || !ResearchTree.All.TryGetValue(Labs.ProjectOf(s), out ResearchNode? cur) || !Research.Available(cur)));
        if (free != null) return ($"START  in {free.Name}", RDone, true, () => { Research.Enqueue(n.Id); Labs.Assign(free, n.Id); BaseUi.Say($"{free.Name}: {n.Name}"); });
        int q = Research.Queue.IndexOf(n.Id);
        if (q >= 0) return ($"QUEUED  #{q + 1}  (click: unqueue)", RQueue, true, () => Research.Dequeue(n.Id));
        return ("START  (queued: the labs are busy)", RQueue, true, () => { Research.Enqueue(n.Id); BaseUi.Say($"queued: {n.Name}"); });
    }

    // ------------------------------------------------------------------ the button under the resource bar
    private static bool ResearchButton(IGameViewport vp, ImDrawListPtr dl)
    {
        if (!Rects.TryGetValue(PResources, out var rr)) return false;
        int labs = Sites.Count(s => Labs.IsLab(s) && s.Complete), busy = Sites.Count(s => Labs.IsLab(s) && s.Complete && Labs.ProjectOf(s).Length > 0);
        string lab = $"RESEARCH   TIER {Research.Tier}";
        string sub = labs == 0 ? "no lab yet" : $"{busy}/{labs} labs working";
        float2 a = V(rr.a.X, rr.b.Y + 6), b = a + V(Math.Max(W(lab, 14), W(sub, 12)) + 54, 40);
        bool hov = In(a, b);
        bool idle = labs > busy && ResearchTree.List.Any(n => Research.Available(n));
        if (idle) CutFill(dl, a - V(3, 3), b + V(3, 3), 11, A(RRun, (byte)(20 + 50 * Pulse(0.9))));
        CutGrad(dl, a, b, 9, _research ? new Col(46, 70, 52, 245) : hov ? new Col(34, 50, 68, 245) : new Col(20, 29, 42, 238), new Col(9, 14, 22, 244));
        CutEdge(dl, a, b, 9, idle ? A(RRun, (byte)(140 + 115 * Pulse(0.9))) : _research ? RDone : A(RDone, hov ? (byte)230 : (byte)150), 1.5f);
        Icon(dl, "factory", a + V(20, 20), 9, RDone);
        Txt(dl, a + V(38, 4), Text, lab, 14);
        Txt(dl, a + V(38, 22), idle ? RRun : Muted, idle ? "a lab is idle: pick a research" : sub, 12);
        if (hov && Clickable) { _research = !_research; if (_research) { _machine = 0; _reactor = 0; _tank = 0; } }
        return hov;
    }

    // ------------------------------------------------------------------ the tree panel
    private static bool ResearchPanel(IGameViewport vp, ImDrawListPtr dl)
    {
        if (!_research) return false;
        float w = Math.Min(1200, VS.X - 24), h = Math.Min(720, VS.Y - 130);
        float2 a = Float("research", V(VP0.X + (VS.X - w) / 2, VP0.Y + Math.Max(56, (VS.Y - h) / 2 - 16)), V(w, h), 38), b = a + V(w, h);
        Glass(dl, a, b, 12, RDone);
        bool over = In(a, b);
        Caps(dl, a + V(16, 10), "RESEARCH", Text, 20, 2.5f);
        // the tiers as a strip: passed, current, ahead
        float tx0 = a.X + 130;
        for (int t = 1; t <= 5; t++)
        {
            bool reached = Research.Tier >= t, cur = Research.Tier == t;
            float2 ta = V(tx0 + (t - 1) * 62, a.Y + 12), tb = ta + V(56, 22);
            Box(dl, ta, tb, reached ? A(RDone, cur ? (byte)255 : (byte)170) : new Col(30, 40, 54, 230), 11);
            Txt(dl, V((ta.X + tb.X) / 2 - W($"TIER {t}", 12) / 2, ta.Y + 3), reached ? Bg : Muted, $"TIER {t}", 12);
            ResearchNode? gate = ResearchTree.List.FirstOrDefault(n => n.Gate == t);
            if (In(ta, tb)) _onBtn = true;
            if (In(ta, tb)) Tip(dl, V(ta.X, tb.Y + 6), $"TIER {t}", reached ? CG("reached") : gate != null ? $"its gate: {gate.Name}\nclick: go to it" : "");
            if (In(ta, tb) && Clickable && gate != null) { _rSel = gate.Id; _rBranch = gate.Branch; }
        }
        if (Btn(dl, V(b.X - 40, a.Y + 10), V(b.X - 12, a.Y + 34), "X", Muted)) { _research = false; return true; }
        // debug
        if (DebugFree || DebugInstant)
        {
            float dx = b.X - 52;
            foreach (var (lab, act) in new (string, Action)[] { ("x100", () => Research.DebugFast = !Research.DebugFast), ("RESET", Research.DebugReset), ("ALL", () => Research.DebugUnlockTier(99)),
                                                                 ("T5", () => Research.DebugUnlockTier(5)), ("T4", () => Research.DebugUnlockTier(4)), ("T3", () => Research.DebugUnlockTier(3)), ("T2", () => Research.DebugUnlockTier(2)) })
            {
                float bw = W(lab, 12) + 18;
                dx -= bw + 4;
                if (Btn(dl, V(dx, a.Y + 12), V(dx + bw, a.Y + 34), lab, Warn, lab == "x100" && Research.DebugFast, true, 12)) act();
            }
            Txt(dl, V(dx - 56, a.Y + 15), Warn, "DEBUG", 12);
        }
        // what to do next
        var (step, scol, sact) = NextStep();
        if (step.Length > 0)
        {
            float2 na = V(a.X + 14, a.Y + 42), nb = V(b.X - 14, a.Y + 68);
            bool nh = sact != null && In(na, nb);
            Box(dl, na, nb, nh ? new Col(40, 56, 74, 245) : new Col(24, 34, 48, 240), 8);
            Box(dl, na, V(na.X + 4, nb.Y), scol, 2);
            Txt(dl, na + V(14, 5), scol, step, 14);
            if (nh && Clickable) sact!();
        }
        // the branch tabs: icon, name, done/all
        float tx = a.X + 14, ty = a.Y + 76;
        foreach (string br in ResearchTree.Branches)
        {
            int done = ResearchTree.List.Count(n => n.Branch == br && Research.Done(n.Id)), all = ResearchTree.List.Count(n => n.Branch == br);
            bool avail = ResearchTree.List.Any(n => n.Branch == br && StateOf(n) == RState.Available);
            string lab = $"{br}  {done}/{all}";
            float tw = W(lab, 13) + 40;
            float2 ba = V(tx, ty), bb = V(tx + tw, ty + 28);
            bool sel = _rBranch == br, hv = In(ba, bb);
            Box(dl, ba, bb, sel ? A(BranchCol(br), 230) : hv ? new Col(36, 52, 72, 245) : new Col(20, 29, 42, 240), 14);
            Icon(dl, BranchGlyph(br), V(tx + 16, ty + 14), 7, sel ? Bg : BranchCol(br));
            Txt(dl, V(tx + 28, ty + 6), sel ? Bg : Text, lab, 13);
            if (avail && !sel) Dot(dl, V(bb.X - 6, ba.Y + 6), RRun, 4);
            if (hv && Clickable) _rBranch = br;
            tx += tw + 6;
        }
        // the cards: tier columns
        float detailW = 340;
        float gx0 = a.X + 14, gy0 = ty + 40, gw = w - detailW - 42, gh = b.Y - 96 - gy0;
        var nodes = ResearchTree.List.Where(n => n.Branch == _rBranch).ToList();
        float colW = gw / 5;
        var rects = new Dictionary<string, (float2 a, float2 b)>();
        _rHover = "";
        for (int t = 1; t <= 5; t++)
        {
            float cx = gx0 + (t - 1) * colW;
            bool reached = Research.Tier >= t;
            Txt(dl, V(cx + 6, gy0), reached ? Text : Muted, $"TIER {t}", 13);
            if (!reached) Txt(dl, V(cx + 60, gy0 + 1), Muted, "locked", 12);
            Box(dl, V(cx + 2, gy0 + 18), V(cx + colW - 6, gy0 + 19), A(Edge, 120), 0);
            var col = nodes.Where(n => n.Tier == t).ToList();
            float ch = Math.Clamp((gh - 26) / Math.Max(1, col.Count) - 6, 44, 74);
            float cy = gy0 + 26;
            foreach (ResearchNode n in col)
            {
                float2 ca = V(cx + 2, cy), cb = V(cx + colW - 6, cy + ch);
                rects[n.Id] = (ca, cb);
                if (In(ca, cb)) _rHover = n.Id;
                cy += ch + 6;
            }
        }
        // the lines from what the hovered (or selected) card needs to it
        string focus = _rHover.Length > 0 ? _rHover : _rSel;
        var needs = ResearchTree.All.TryGetValue(focus, out ResearchNode? fn) ? fn.Pre.ToHashSet() : new HashSet<string>();
        if (fn != null)
            foreach (string p in fn.Pre)
                if (rects.TryGetValue(p, out var pr) && rects.TryGetValue(fn.Id, out var fr))
                    dl.AddLine(V(pr.b.X, (pr.a.Y + pr.b.Y) / 2), V(fr.a.X, (fr.a.Y + fr.b.Y) / 2), A(Research.Done(p) ? RDone : Warn, 200), 2.5f);
        float pulse = (float)(0.5 + 0.5 * Math.Sin(Environment.TickCount64 / 260.0));
        foreach (ResearchNode n in nodes)
        {
            if (!rects.TryGetValue(n.Id, out var r)) continue;
            var (ca, cb) = r;
            RState st = StateOf(n);
            Col sc = StateCol(st);
            bool hov = _rHover == n.Id, sel = _rSel == n.Id, need = needs.Contains(n.Id);
            Col bg = st == RState.Locked ? new Col(14, 19, 27, 225) : sel ? new Col(36, 52, 72, 250) : hov ? new Col(28, 40, 56, 245) : new Col(18, 26, 38, 240);
            Box(dl, ca, cb, bg, 8);
            Box(dl, ca, V(ca.X + 5, cb.Y), sc, 2);
            Col frame = sel ? Accent : need ? Warn : st == RState.Available ? A(RAvail, (byte)(90 + 140 * pulse)) : A(sc, hov ? (byte)200 : (byte)70);
            Frame(dl, ca, cb, frame, 8, sel || need || st == RState.Available ? 2 : 1);
            // the name (two lines), the state icon at the right
            byte nameA = st == RState.Locked ? (byte)150 : (byte)255;
            var lines = Wrap(n.Name, cb.X - ca.X - 46);
            for (int i = 0; i < Math.Min(2, lines.Count); i++) Txt(dl, V(ca.X + 12, ca.Y + 4 + i * 15), A(Text, nameA), i == 1 && lines.Count > 2 ? lines[1] + "..." : lines[i], 12);
            float2 ic = V(cb.X - 16, ca.Y + 14);
            switch (st)
            {
                case RState.Done: dl.AddCircleFilled(ic, 9, RDone); dl.AddLine(ic + V(-4, 0), ic + V(-1, 4), Bg, 2); dl.AddLine(ic + V(-1, 4), ic + V(5, -4), Bg, 2); break;
                case RState.Running: dl.AddCircle(ic, 9, A(RRun, 90), 20, 3); dl.PathArcTo(ic, 9, -1.57f, -1.57f + 6.283f * (float)Research.Fraction(n), 20); dl.PathStroke(RRun, ImDrawFlags.None, 3); break;
                case RState.Queued: dl.AddCircleFilled(ic, 9, RQueue); Txt(dl, ic - V(W($"{Research.Queue.IndexOf(n.Id) + 1}", 12) / 2, 8), Bg, $"{Research.Queue.IndexOf(n.Id) + 1}", 12); break;
                case RState.Available: dl.AddTriangleFilled(ic + V(-4, -6), ic + V(-4, 6), ic + V(6, 0), A(RAvail, (byte)(150 + 100 * pulse))); break;
                default: Box(dl, ic + V(-5, -1), ic + V(5, 7), RLock, 2); dl.AddCircle(ic + V(0, -2), 4, RLock, 12, 2); break;
            }
            // the headline effect, big, and who runs it
            if (cb.Y - ca.Y >= 50)
            {
                var (big, label, hc) = Headline(n);
                Col hcc = st == RState.Locked ? A(hc, 140) : hc;
                Txt(dl, V(ca.X + 12, cb.Y - 22), hcc, big, 16);
                Txt(dl, V(ca.X + 16 + W(big, 16), cb.Y - 19), A(Muted, nameA), label.Length > 18 ? label[..17] + "." : label, 12);
                Icon(dl, n.Lab == LabKind.Science ? "home" : "robot", V(cb.X - 14, cb.Y - 12), 5, n.Lab == LabKind.Science ? BranchCol("SCIENCE") : Teal);
            }
            if (st == RState.Running || st != RState.Done && Research.Fraction(n) > 0) Bar(dl, V(ca.X + 12, cb.Y - 5), cb.X - ca.X - 24, 3, Research.Fraction(n), RRun);
            if (hov) Tip(dl, V(Math.Min(cb.X + 8, VP0.X + VS.X - 300), ca.Y), n.Name.ToUpperInvariant(), CardTip(n, st));
            if (hov && Clickable) _rSel = n.Id;
            if (hov && Clickable && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) { var pa = Primary(n); if (pa.enabled) pa.act(); }
        }
        // the selected research's card
        float dx0 = b.X - detailW - 14, dy0 = gy0;
        Box(dl, V(dx0, dy0), V(b.X - 14, b.Y - 92), new Col(12, 18, 27, 240), 10);
        if (ResearchTree.All.TryGetValue(_rSel, out ResearchNode? sn)) over |= Detail(dl, sn, dx0 + 14, dy0 + 12, detailW - 28, b.Y - 102);
        else
        {
            Txt(dl, V(dx0 + 14, dy0 + 14), Text, "CLICK A CARD", 16);
            float yy = dy0 + 40;
            foreach (var (c, t) in new[] { (RAvail, "glowing: you can start it"), (RRun, "ring: a lab is on it"), (RQueue, "number: its place in the queue"), (RDone, "tick: done"), (RLock, "padlock: needs another first") })
            { Dot(dl, V(dx0 + 22, yy + 8), c, 6); Txt(dl, V(dx0 + 36, yy), Muted, t, 13); yy += 22; }
            Txt(dl, V(dx0 + 14, yy + 10), Muted, "double click a card: START it", 12);
        }
        // the labs along the bottom
        float ly = b.Y - 84;
        Txt(dl, V(a.X + 16, ly + 2), Teal, "LABS", 13);
        float lx = a.X + 60;
        var labsAll = Sites.Where(Labs.IsLab).ToList();
        if (labsAll.Count == 0) Txt(dl, V(lx, ly + 2), Warn, "none yet: BUILD > SCIENCE", 13);
        foreach (Site s in labsAll.Take(6))
        {
            float2 la = V(lx, ly - 4), lb = V(lx + 182, ly + 68);
            bool lh = In(la, lb);
            Box(dl, la, lb, lh ? new Col(28, 40, 56, 245) : new Col(16, 23, 34, 235), 8);
            bool sci = s.Bp.Id == "lab_science";
            Icon(dl, sci ? "home" : "robot", la + V(14, 14), 6, sci ? BranchCol("SCIENCE") : Teal);
            Txt(dl, la + V(26, 5), Text, s.Name, 13);
            string p = Labs.ProjectOf(s);
            if (!s.Complete) Txt(dl, la + V(8, 26), Muted, "being built", 12);
            else if (ResearchTree.All.TryGetValue(p, out ResearchNode? ln))
            {
                Txt(dl, la + V(8, 24), RRun, ln.Name.Length > 26 ? ln.Name[..25] + "." : ln.Name, 12);
                Bar(dl, la + V(8, 44), 140, 7, Research.Fraction(ln), RRun);
                Txt(dl, la + V(152, 39), Muted, $"{Research.Fraction(ln) * 100:0}%", 12);
                if (lh && Clickable) { _rSel = ln.Id; _rBranch = ln.Branch; }
            }
            else Txt(dl, la + V(8, 26), RRun, "IDLE: pick a research", 12);
            if (lh) Tip(dl, V(la.X, la.Y - 70), s.Name.ToUpperInvariant(), string.Join("\n", Wrap(Labs.ProcOf(s)?.Status ?? Labs.SciOf(s)?.Status ?? "", 300)));
            lx += 190;
        }
        if (_free && ImGui.IsKeyPressed(ImGuiKey.Escape)) _research = false;
        return over;
    }

    /// <summary>A card's hover: its effects with numbers, what it needs, one line of why.</summary>
    private static string CardTip(ResearchNode n, RState st)
    {
        var l = new List<string>();
        foreach (Fx f in n.Fx) l.Add(CK(Research.StatName(f.S), $"{(f.M >= 1 ? "+" : "")}{(f.M - 1) * 100:0} %", (Research.LowerBetter(f.S) ? f.M < 1 : f.M > 1) ? Good : Bad));
        foreach (string u in n.Unlock) l.Add(CK("unlocks", Research.UnlockName(u), RRun));
        if (n.Gate > 0) l.Add(CK("opens", $"tier {n.Gate}", Good));
        if (n.Repeat) l.Add(CK("levels done", $"{Research.Level(n.Id)}  (so far: {Research.SoFar(n)})", RRun));
        l.Add(CK("time", $"{n.Days:0} lab-days ({(n.Lab == LabKind.Science ? "kittens" : "Optimus")})"));
        foreach (string p in n.Pre) if (ResearchTree.All.TryGetValue(p, out ResearchNode? pn)) l.Add(Research.Done(p) ? CG($"done: {pn.Name}") : CW($"first: {pn.Name}"));
        string first = n.Info.Split(". ")[0];
        l.Add(first.Length > 90 ? first[..89] + "." : first);
        l.Add(st == RState.Available ? "click: select   double click: START" : "click: select");
        return string.Join("\n", l);
    }

    /// <summary>The selected research: what you get (big numbers), the one button, what it needs and costs as chips; the long texts on hover.</summary>
    private static bool Detail(ImDrawListPtr dl, ResearchNode n, float x, float y, float w, float yMax)
    {
        RState st = StateOf(n);
        Icon(dl, BranchGlyph(n.Branch), V(x + 10, y + 11), 9, BranchCol(n.Branch));
        var title = Wrap(n.Name, w - 30);
        for (int i = 0; i < Math.Min(2, title.Count); i++) Txt(dl, V(x + 28, y + i * 20), Text, title[i], 16);
        y += Math.Min(2, title.Count) * 20 + 4;
        Txt(dl, V(x, y), Muted, $"tier {n.Tier}   -   {n.Days:0} lab-days   -   {(n.Lab == LabKind.Science ? "kittens (science module)" : "Optimus (process lab)")}", 12);
        y += 20;
        if (n.Repeat)
        {
            // an endless line (11-20): its levels so far, what they give in all
            int lv = Research.Level(n.Id);
            foreach (string t in Wrap(lv == 0 ? "One level each time you START it. There is no last level." : $"{lv} levels done: {Research.SoFar(n)}", w))
            {
                Txt(dl, V(x, y), A(BranchCol("UPGRADES"), 235), t, 12);
                y += 16;
            }
            y += 4;
        }
        if (st != RState.Done && Research.Fraction(n) > 0) { Bar(dl, V(x, y), w, 8, Research.Fraction(n), RRun); Txt(dl, V(x + w - W($"{Research.Fraction(n) * 100:0} %", 12), y + 10), RRun, $"{Research.Fraction(n) * 100:0} %", 12); y += 26; }
        // WHAT YOU GET
        Txt(dl, V(x, y), Teal, "YOU GET", 12); y += 18;
        foreach (Fx f in n.Fx)
        {
            double pct = (f.M - 1) * 100;
            bool good = Research.LowerBetter(f.S) ? f.M < 1 : f.M > 1;
            string big = $"{(pct >= 0 ? "+" : "")}{pct:0} %";
            Box(dl, V(x, y), V(x + w, y + 30), new Col(20, 30, 42, 240), 6);
            Txt(dl, V(x + 8, y + 5), good ? RDone : Bad, big, 18);
            Txt(dl, V(x + 16 + W(big, 18), y + 8), Text, Research.StatName(f.S), 13);
            y += 34;
        }
        foreach (string u in n.Unlock)
        {
            Box(dl, V(x, y), V(x + w, y + 30), new Col(38, 32, 18, 240), 6);
            Txt(dl, V(x + 8, y + 6), RRun, "NEW", 16);
            Txt(dl, V(x + 54, y + 8), Text, Research.UnlockName(u), 13);
            y += 34;
        }
        if (n.Gate > 0)
        {
            Box(dl, V(x, y), V(x + w, y + 30), new Col(20, 42, 28, 240), 6);
            Txt(dl, V(x + 8, y + 6), RDone, $"TIER {n.Gate}", 16);
            Txt(dl, V(x + 78, y + 8), Text, "the colony moves up", 13);
            y += 34;
        }
        y += 4;
        // the one button
        var (lab, col, en, act) = Primary(n);
        // 12-24: a running one can be stopped (what is done of it is kept, the lab goes on with the queue)
        bool runs = st == RState.Running;
        float2 pa = V(x, y), pb = V(x + w - (runs ? 96 : 0), y + 40);
        if (runs && Btn(dl, V(x + w - 88, y), V(x + w, y + 40), "STOP", Warn, false, true, 14))
        {
            Research.Dequeue(n.Id);
            foreach (Site ls in LabsOn(n.Id)) Labs.Assign(ls, "");
            BaseUi.Say($"stopped: {n.Name} ({Research.Fraction(n) * 100:0} % kept)");
        }
        bool ph = en && In(pa, pb);
        Box(dl, pa, pb, !en ? new Col(26, 32, 40, 230) : ph ? A(col, 255) : A(col, 210), 10);
        Txt(dl, V((pa.X + pb.X) / 2 - W(lab, 15) / 2, y + 11), en ? Bg : Muted, lab, 15);
        if (ph && Clickable) act();
        y += 50;
        // NEEDS: chips
        if (n.Pre.Length > 0 || n.Needs.Length > 0)
        {
            Txt(dl, V(x, y), Teal, "NEEDS", 12); y += 18;
            foreach (string p in n.Pre)
            {
                if (!ResearchTree.All.TryGetValue(p, out ResearchNode? pn)) continue;
                bool d = Research.Done(p);
                float2 ca = V(x, y), cb = V(x + w, y + 22);
                bool ch = In(ca, cb);
                Box(dl, ca, cb, ch ? new Col(36, 50, 68, 245) : new Col(20, 28, 40, 235), 11);
                Dot(dl, V(x + 12, y + 11), d ? RDone : Warn, 5);
                string t = (pn.Branch != n.Branch ? $"{pn.Branch}: " : "") + pn.Name;
                Txt(dl, V(x + 24, y + 3), d ? Muted : Text, t.Length > 40 ? t[..39] + "." : t, 12);
                if (ch && Clickable) { _rSel = p; _rBranch = pn.Branch; }
                y += 26;
            }
            foreach (var (label, have, need) in Research.Milestone(n.Needs))
            {
                bool ok = have >= need;
                Dot(dl, V(x + 12, y + 8), ok ? RDone : Warn, 5);
                Txt(dl, V(x + 24, y), ok ? Muted : Text, label, 12);
                string v = $"{Math.Min(have, need):#,0.#}/{need:#,0}";
                Txt(dl, V(x + w - W(v, 12), y), Muted, v, 12);
                Bar(dl, V(x + 24, y + 16), w - 24, 3, need > 0 ? have / need : 1, ok ? RDone : Warn);
                y += 24;
            }
            y += 2;
        }
        // COSTS: pictures and counts
        if (n.Cost.Length > 0 && y < yMax - 40)
        {
            Txt(dl, V(x, y), Teal, Research.Of(n.Id).Used > 0 ? "MATERIALS STILL TO BRING" : "MATERIALS (the Optimus bring them)", 12); y += 18;
            float cx = x;
            foreach (var (it, k) in Research.CostLeft(n))
            {
                if (k == 0) continue;
                int have = CountItem(it);
                Box(dl, V(cx, y), V(cx + 66, y + 30), new Col(20, 28, 40, 235), 6);
                ItemPic(dl, it, V(cx + 15, y + 15), 11);
                Txt(dl, V(cx + 30, y + 7), have >= k ? Good : Bad, $"x{k}", 14);
                if (In(V(cx, y), V(cx + 66, y + 30))) Tip(dl, V(cx, y + 34), BaseCatalog.Of(it).Name.ToUpperInvariant(), $"{have} in the stockpiles");
                cx += 72;
                if (cx > x + w - 66) { cx = x; y += 34; }
            }
            y += 38;
        }
        // the long texts: on hover only
        if (y < yMax - 20)
        {
            float2 ia = V(x, y), ib = V(x + w, y + 22);
            Box(dl, ia, ib, new Col(20, 28, 40, 200), 11);
            Txt(dl, V(x + 10, y + 3), Muted, "WHY IT IS REAL  /  WHAT YOU WILL SEE  (hover)", 12);
            if (In(ia, ib)) Tip(dl, V(x - 300, y), n.Name.ToUpperInvariant(), string.Join("\n", Wrap(n.Info, 300)) + "\n" + CH("IN THE LAB") + "\n" + string.Join("\n", Wrap(n.See, 300)));
        }
        if (DebugFree && st != RState.Done && Btn(dl, V(x + w - 96, yMax - 22), V(x + w, yMax), "DONE (debug)", Warn, false, true, 12)) Research.Complete(n);
        return false;
    }
}
