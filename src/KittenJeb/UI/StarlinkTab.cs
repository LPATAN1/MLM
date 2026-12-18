using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using HarmonyLib;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    private static SortedDictionary<int, List<Constellation.Sat>> _slGroups = new();
    private static double _slGroupsAt = double.NegativeInfinity;
    private sealed class GroupSum { public int Count, Ok, Folded, Opening, Open; public double PeMin, ApMax, Incl; }
    private static Dictionary<int, GroupSum> _slSum = new(), _nSum = new();
    private static Dictionary<string, int> _slPerShell = new(), _nPerShell = new();
    private static int _slTotal, _slInService, _nTotal, _nInService, _sumAt;
    private static List<int>? _sumKeys;
    private static Constellation.GroupScan? _slScan;
    private static readonly Dictionary<int, int> _slShellPick = new();
    private static readonly string[] ShellNames = Array.ConvertAll(Constellation.Shells, x => x.Name);

    private static List<ConstellationPlanner.Plane> _plPlanes = new();
    private static double _plAt = double.NegativeInfinity;
    private static int _plPick;
    private static double _plInsertKm = 300;
    private static List<ConstellationPlanner.Window> _plWins = new();
    private static string _plKey = "";
    private static readonly Dictionary<string, double> _plFirstRaan = new();

    private sealed record Target(string Label, Constellation.Shell Shell, double Raan, string? Anchor);

    /// <summary>Launch planner: what to launch next and when (continue a plane behind its tail, a new plane, a new shell).</summary>
    private static void DrawPlanner(Vehicle v)
    {
        ImGui.SeparatorText(Lang.S("Launch planner"));
        bool onGround = KsaBridge.OnGround(v);
        double plEvery = VirtualConstellation.All.Count > 100_000 ? 30 : 2;
        double plWall = Environment.TickCount64 / 1000.0;
        if (plWall - _plAt > plEvery || plWall < _plAt)
        {
            _plAt = plWall;
            try { _plPlanes = ConstellationPlanner.Planes(); } catch { _plPlanes = new(); }
        }
        // targets: every plane not full (continue it), then each shell's next new plane
        var targets = new List<Target>();
        foreach (var p in _plPlanes)
            if (p.RingFull < 0.999 && p.Tail != null)
                targets.Add(new Target($"Continue {p.Name}: {p.Sats.Count} sat, ring {p.RingFull * 100:0}%", p.Shell, p.RaanDeg, p.Tail));
        foreach (var sh in Constellation.Shells)
        {
            double raan = ConstellationPlanner.NewPlaneRaan(sh, _plPlanes);
            bool first = double.IsNaN(raan);
            // the first plane of a shell passes over the site in 30 min - chosen once per vehicle, then fixed in space:
            // recomputed every frame it turned with the Earth and its window stayed 30 min away (user 10-14: WARP TO
            // WINDOW "se esta todo el rato reseteando")
            if (first && onGround)
            {
                string fk = v.Id + "/" + sh.Name;
                if (!_plFirstRaan.TryGetValue(fk, out raan)) _plFirstRaan[fk] = raan = ConstellationPlanner.RaanThroughSite(v, sh.InclDeg, 1800, true);
            }
            if (double.IsNaN(raan)) continue;
            targets.Add(new Target($"New plane {sh.Name}, RAAN {raan:0.0} deg{(first ? " (first of the shell)" : "")}", sh, raan, null));
        }
        if (targets.Count == 0) { Gui.TextColored(in Gui.Muted, "Nothing to plan."); return; }
        _plPick = Math.Clamp(_plPick, 0, targets.Count - 1);
        string[] names = targets.Select(t => t.Label).ToArray();
        ImGui.SetNextItemWidth(420);
        ImGui.Combo(Lang.S("Target##plt"), ref _plPick, Lang.All(names), names.Length);
        var tg = targets[_plPick];
        Gui.Setting("Insertion orbit (km)", () => _plInsertKm, x => _plInsertKm = Math.Clamp(x, 200, tg.Shell.AltKm), "%.0f", 10);
        Gui.Tip("SpaceX deploys low and raises with the Hall thrusters; a failed satellite then falls back by itself.");
        if (!onGround)
        {
            Gui.TextColored(in Gui.Muted, "Windows are computed from the launch site: select the vehicle on the pad.");
        }
        else
        {
            string key = $"{tg.Raan:0.00}/{tg.Shell.InclDeg}/{v.Id}";
            if (key != _plKey || KsaBridge.Now - _plAt < 0.05)
            {
                _plKey = key;
                try { _plWins = ConstellationPlanner.Windows(v, tg.Raan, tg.Shell.InclDeg); } catch { _plWins = new(); }
            }
            if (Math.Abs(KsaBridge.LatLonOf(v.Orbit.Parent, KsaBridge.V(v.Orbit.StateVectors.PositionCci)).lat) > tg.Shell.InclDeg + 0.1)
                Gui.TextColored(in Gui.Red, "This site's latitude is above the shell's inclination: it cannot be reached from here.");
            double since = KsaBridge.Now - _plAt;
            for (int i = 0; i < _plWins.Count; i++)
            {
                var w = _plWins[i];
                double t = w.InSeconds - since;
                Gui.Row(i == 0 ? "Next windows" : "", $"{(t > 0 ? "in " + Gui.Time(t) : "now")}  {(w.Northbound ? "northbound" : "southbound")}, azimuth {w.AzimuthDeg:0} deg",
                    i == 0 ? Gui.Green : Gui.Muted);
            }
            if (_plWins.Count > 0)
            {
                var w0 = _plWins[0];
                if (ImGui.Button(Lang.S("SET ASCENT##pla")))
                    ConstellationPlanner.SetAscent(new ConstellationPlanner.Mission
                    {
                        Shell = tg.Shell, RaanDeg = tg.Raan, Anchor = tg.Anchor, InsertionKm = _plInsertKm,
                        Northbound = w0.Northbound, Label = tg.Label,
                    });
                Gui.Tip("Ascent autopilot: the shell's inclination, the window's direction, the insertion orbit. The next STARLINK launch flies this plan and goes to service by itself.");
                ImGui.SameLine();
                if (!ConstellationPlanner.WarpingToWindow) { if (ImGui.Button(Lang.S("WARP TO WINDOW##plw"))) ConstellationPlanner.WarpTo(w0.InSeconds - (KsaBridge.Now - _plAt)); }
                else if (ImGui.Button(Lang.S("STOP WARP##pls"))) ConstellationPlanner.StopWarp();
            }
        }
        if (ConstellationPlanner.Planned != null)
            Gui.Row("Planned", ConstellationPlanner.Planned.Label, Gui.Yellow);
    }

    /// <summary>STARLINK: the constellation - every launch (Starlink3-N) and its satellites, from wherever the pilot is.</summary>
    private static void DrawStarlink(Vehicle v)
    {
        using var __sw = new SlowWatch("tab.starlink");
        // a scan of every vehicle: once a second is plenty
        // a scan of every satellite: once a second, every 15 s above 100,000 (a million: the scan alone is a hitch)
        // in real seconds (sim time: x10 warp made it every 1.5 s, and a million satellites scanned = 1-2 s hitches, 12-13)
        double scanEvery = VirtualConstellation.All.Count > 50_000 ? 5 : 1;
        double wallNow = Environment.TickCount64 / 1000.0;
        if (wallNow - _slGroupsAt > scanEvery || wallNow < _slGroupsAt)
        {
            _slGroupsAt = wallNow;
            // big constellations: scanned a slice a frame (~2 ms), the last complete scan shown meanwhile
            if (VirtualConstellation.All.Count > 50_000)
            {
                _slScan ??= new Constellation.GroupScan();
                bool done;
                try { done = Constellation.Step(_slScan, 2.0); } catch { done = true; _slScan = null; }
                if (!done) { _slGroupsAt = double.NegativeInfinity; goto scanned; }   // keep working next frame
                if (_slScan != null) _slGroups = _slScan.G;
                _slScan = null;
            }
            else
            {
                try { _slGroups = Constellation.Groups(); } catch { _slGroups = new(); }
            }
            // every count the tab shows, worked out once per scan (12-13: a million satellites listed and counted on every
            // frame = hundreds of MB a frame, 1-2 s garbage collections); a big scan is summed a slice a frame too (summed in
            // one go after a million-satellite scan = a 0.9 s freeze, 12-13)
            _sumKeys = new List<int>(_slGroups.Keys); _sumAt = 0;
            _nSum.Clear(); _nTotal = 0; _nInService = 0; _nPerShell.Clear();
        }
        if (_sumKeys != null)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), lim = System.Diagnostics.Stopwatch.Frequency * 2 / 1000;
            while (_sumAt < _sumKeys.Count)
            {
                int g = _sumKeys[_sumAt++];
                if (!_slGroups.TryGetValue(g, out var sats)) continue;
                var sum = new GroupSum { Count = sats.Count, PeMin = double.MaxValue, ApMax = double.MinValue, Incl = sats.Count > 0 ? sats[0].InclDeg : 0 };
                foreach (var s in sats)
                {
                    switch (s.State)
                    {
                        case Constellation.State.InService: sum.Ok++; break;
                        case Constellation.State.Folded: sum.Folded++; break;
                        case Constellation.State.Opening: sum.Opening++; break;
                        case Constellation.State.Open: sum.Open++; break;
                    }
                    if (s.State == Constellation.State.InService && s.On is Constellation.Shell on) _nPerShell[on.Name] = (_nPerShell.TryGetValue(on.Name, out int c) ? c : 0) + 1;
                    sum.PeMin = Math.Min(sum.PeMin, s.PeKm); sum.ApMax = Math.Max(sum.ApMax, s.ApKm);
                }
                _nTotal += sum.Count; _nInService += sum.Ok;
                _nSum[g] = sum;
                if (System.Diagnostics.Stopwatch.GetTimestamp() - t0 > lim) break;
            }
            if (_sumAt >= _sumKeys.Count)
            {
                (_slSum, _nSum) = (_nSum, _slSum);
                (_slPerShell, _nPerShell) = (_nPerShell, _slPerShell);
                _slTotal = _nTotal; _slInService = _nInService;
                _sumKeys = null;
            }
        }
    scanned:
        int allCount = _slTotal;
        int inService = _slInService;

        ImGui.SeparatorText(Lang.S("Constellation"));
        // the laser mesh (user 12-13): the real links are 1550 nm infrared, invisible - this shows them
        bool lasers = Config.Current.Starship.StarlinkLasers;
        if (ImGui.Checkbox(Lang.S("Show laser links"), ref lasers)) { Config.Current.Starship.StarlinkLasers = lasers; Gui.MarkDirty(); }
        Gui.Tip("The optical inter-satellite links: each Starlink to its 4 nearest (2 in its plane, 2 in the planes beside it), and to the\n" +
                "Starlinks beside other vehicles. The real ones are 1550 nm infrared and cannot be seen: off is how they really look.");
        Gui.Row("In service", $"{inService}", inService > 0 ? Gui.Green : Gui.Muted);
        Gui.Tip("Open, settled and on a service shell (both apsides within 15 km of its altitude, inclination within 1 deg).");
        Gui.Row("In orbit", $"{allCount} in {_slGroups.Count} launch(es)");
        foreach (var shell in Constellation.Shells)
        {
            int n = _slPerShell.TryGetValue(shell.Name, out int ns) ? ns : 0;
            if (n > 0) Gui.Row($"  {shell.Name}", $"{n}", Gui.Green);
        }
        DrawPlanner(v);
        ImGui.SeparatorText(Lang.S("Launches in orbit"));
        Gui.Setting("Train spacing in service (km)", () => Config.Current.Starship.StarlinkTrainSpacingKm,
            x => Config.Current.Starship.StarlinkTrainSpacingKm = Math.Clamp(x, 1, 500), "%.0f", 1);
        Gui.Tip("Along the track between neighbours once on the shell. 15 km: ~2 s apart as the train crosses the sky.");
        Gui.Setting("Gap between trains (km)", () => Config.Current.Starship.StarlinkTrainGapKm,
            x => Config.Current.Starship.StarlinkTrainGapKm = Math.Clamp(x, 20, 2000), "%.0f", 10);
        Gui.Tip("A launch that continues a plane stops this far behind the previous train's tail: each launch is its own train in the sky, and they never share a physics bubble.");
        if (allCount == 0)
        {
            Gui.TextWrapped("No Starlink in orbit yet. The satellites of each launch are named Starlink3-N-01, -02... as they leave the PEZ; N is the next number free in this save (a reverted launch leaves its number free).");
            return;
        }

        int shown = 0;
        foreach (var (g, sats) in _slGroups)
        {
            if (++shown > 200) { Gui.TextColored(in Gui.Muted, $"... and {_slGroups.Count - 200} more launches (the first 200 listed)"); break; }
            if (!_slSum.TryGetValue(g, out var sm)) continue;
            int ok = sm.Ok;
            double peMin = sm.PeMin, apMax = sm.ApMax;
            string head = $"{Constellation.Prefix}{g}   {sats.Count} sat, {ok} in service   {peMin:0}-{apMax:0} km, {sats[0].InclDeg:0.0} deg###slg{g}";
            if (!ImGui.CollapsingHeader(Lang.Id(head))) continue;
            int folded = sm.Folded, opening = sm.Opening, open = sm.Open;
            Gui.TextColored(in Gui.Muted, $"folded {folded}, opening {opening}, open (not on a shell) {open}, in service {ok}");
            var mode = ConstellationControl.ModeOf(g);
            Gui.Row("Command", mode switch
            {
                ConstellationControl.Mode.Service => $"to service: {ConstellationControl.ShellOf(g)?.Name} (raising / keeping the train)",
                ConstellationControl.Mode.Deorbit => "deorbit (retrograde, burn up under 100 km)",
                _ => "none",
            }, mode == ConstellationControl.Mode.None ? Gui.Muted : Gui.Yellow);
            if (!_slShellPick.TryGetValue(g, out int pick))
            {
                // the shell closest in inclination (a plane change is far beyond the Hall thrusters)
                double incl = sats[0].InclDeg;
                pick = 0;
                for (int k = 1; k < Constellation.Shells.Length; k++)
                    if (Math.Abs(Constellation.Shells[k].InclDeg - incl) < Math.Abs(Constellation.Shells[pick].InclDeg - incl)) pick = k;
                _slShellPick[g] = pick;
            }
            if (ImGui.Combo(Lang.S($"Shell##slsh{g}"), ref pick, Lang.All(ShellNames), ShellNames.Length)) _slShellPick[g] = pick;
            var shell = Constellation.Shells[pick];
            if (Math.Abs(shell.InclDeg - sats[0].InclDeg) > Constellation.ShellInclTolDeg)
                Gui.TextColored(in Gui.Yellow, $"Inclination {sats[0].InclDeg:0.0} deg vs the shell's {shell.InclDeg:0.0}: they reach its altitude but count as in service only on its inclination (set at launch).");
            if (ImGui.Button(Lang.S($"TO SERVICE##slgo{g}"))) ConstellationControl.ToService(g, sats.Select(x => x.Id), shell);
            ImGui.SameLine();
            if (ImGui.Button(Lang.S($"DEORBIT GROUP##sldg{g}"))) ConstellationControl.DeorbitGroup(g, sats.Select(x => x.Id));
            ImGui.SameLine();
            if (ImGui.Button(Lang.S($"STOP##slst{g}"))) ConstellationControl.Stop(g, sats.Select(x => x.Id));
            if (ImGui.BeginTable($"slt{g}", 7, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit, (Brutal.Numerics.float2?)null))
            {
                ImGui.TableSetupColumn(Lang.S("Satellite"));
                ImGui.TableSetupColumn(Lang.S("State"));
                ImGui.TableSetupColumn(Lang.S("Pe x Ap km"));
                ImGui.TableSetupColumn(Lang.S("Incl"));
                ImGui.TableSetupColumn(Lang.S("Shell"));
                ImGui.TableSetupColumn("");
                ImGui.TableSetupColumn("");
                ImGui.TableHeadersRow();
                foreach (var s in sats)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text(Lang.S(s.Id));
                    if (s.VS != null) { ImGui.SameLine(); Gui.TextColored(in Gui.Muted, "(far)"); }
                    ImGui.TableNextColumn();
                    var col = s.State switch
                    {
                        Constellation.State.InService => Gui.Green,
                        Constellation.State.Open => Gui.Cyan,
                        Constellation.State.Opening => Gui.Yellow,
                        _ => Gui.Muted,
                    };
                    Gui.TextColored(in col, s.State switch
                    {
                        Constellation.State.InService => "in service",
                        Constellation.State.Open => "open",
                        Constellation.State.Opening => "opening",
                        _ => "folded",
                    });
                    ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{s.PeKm:0} x {s.ApKm:0}"));
                    ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{s.InclDeg:0.0}"));
                    ImGui.TableNextColumn(); ImGui.Text(Lang.S(s.On?.Name ?? "-"));
                    ImGui.TableNextColumn();
                    if (s.V != null && ReferenceEquals(s.V, v)) Gui.TextColored(in Gui.Green, "flying");
                    else if (ImGui.SmallButton(Lang.S($"FLY##slf{s.Id}"))) VirtualConstellation.Fly(s.Id);
                    ImGui.TableNextColumn();
                    if (ConstellationControl.Deorbiting(s.Id)) Gui.TextColored(in Gui.Yellow, "deorbiting");
                    else if (ImGui.SmallButton(Lang.S($"DEORBIT##sld{s.Id}"))) ConstellationControl.Deorbit(s.Id);
                }
                ImGui.EndTable();
            }
        }
    }
}
