using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// dock=1: ship-to-ship docking in orbit. Two copies of 'dockbase' (default KJTEST_SHIP) get the the old ship parts docking hardware
/// on the ship core's node_Docking (A: an old ship part, active; B: _F, passive), both are saved as
/// vehicles KJTEST_DOCKA / KJTEST_DOCKB, put in a 300 km circular orbit with B 'dockdist' m (default 30) out of A's
/// port, turned 'dockerr' deg (default 10) off the mating attitude; A targets B's port and its DOCKING autopilot
/// flies the approach. Ends when KSA has merged the two (DOCK lines + screenshots).
/// </summary>
internal static partial class LegTest
{
    private static bool _dock;
    private static string _dockBase = "KJTEST_SHIP";
    private static double _dockDist = 30, _dockErr = 10, _dockAt = double.NaN, _dockLog;
    private static int _dockStage;
    private static Vehicle? _dockB;
    private static double3 _dockWantComB, _dockLead, _dockRatesB;
    // propellant: A (the active, the donor) and B (the passive, to be refilled) set to these fill fractions before the
    // docking; after it A's tanks go into B's at xferrate kg/s (PropTransfer)
    private static double _fillA = 1.0, _fillB = 0.05, _xferRate = 20000;
    private static bool _xferBack, _dockHands;
    private static Tank[] _tanksA = Array.Empty<Tank>(), _tanksB = Array.Empty<Tank>();
    private static PropTransfer.Job? _fillJobA, _fillJobB, _xfer;
    private static int _dockFix;
    private static string? _attachHw, _dockA;
    private const string HwM = ShipParts.V3 + "SHIP_DOCKING_HARDWARE_M", HwF = ShipParts.V3 + "SHIP_DOCKING_HARDWARE_F";

    private static bool DockOption(string k, string v, IFormatProvider inv)
    {
        if (k == "dock") { _dock = v != "0"; if (_dock) _vehicleName = _dockA ?? _dockBase; return true; }
        // docka=VEHICLE: A is this saved vehicle as it is, with its own active hardware (HLS_V3: built into its tank)
        if (k == "docka") { _dockA = v; if (_dock) _vehicleName = v; return true; }
        if (k == "dockbase") { _dockBase = v; if (_dock) _vehicleName = v; return true; }
        if (k == "dockdist") { _dockDist = double.Parse(v, inv); return true; }
        if (k == "dockerr") { _dockErr = double.Parse(v, inv); return true; }
        if (k == "jetprobe") { _jetProbe = v != "0"; return true; }
        if (k == "jppulse") { JpPulse = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture); return true; }
        if (k == "rdv") { _rdv = v != "0"; return true; }
        // makecraft=SOURCE;HARDWARE;NAME[|...]: the saved vehicle SOURCE with the docking hardware (M or F) on its ship
        // core, saved as NAME (the pilot's crafts, ready to fly); the test then ends
        if (k == "makecraft") { _makeCraft = v; return true; }
        // buildcraft=NAME=ROOT,CHILD:CONN@PARENT:CONN,...: a vehicle built part by part with KSA's own mating (as in the
        // VAB), its tanks assigned as the VAB does, saved as NAME (new parts without a craft yet: the HLS); then the test ends
        if (k == "buildcraft") { _buildCraft = v; return true; }
        // rdvlaunch=TARGET_VEHICLE: the vehicle on the pad (with ACTIVE hardware) launched to a rendezvous with TARGET put in
        // a 300 km, 53 deg orbit whose plane passes over the pad in ~30 min (RendezvousLaunch does the rest, docking)
        if (k == "rdvlaunch") { _rdvLaunch = v; return true; }
        // rdvdirect=1 (with rdvlaunch): the target in a 270 km, 27 deg orbit placed where PREPARE MEETING would leave it -
        // DirectLeadM ahead of where the ascent will end on a window ~15 min away: the direct launch, to the second
        if (k == "rdvdirect") { _rdvDirect = v != "0"; return true; }
        // rdvmoon=1 (with rdvlaunch): the target in a 300 km orbit in the plane of the Moon; rdvhands=1: then nothing, the pilot
        // chooses, aligns and launches from the MEET page
        if (k == "rdvmoon") { _rdvMoon = v != "0"; return true; }
        if (k == "rdvhands") { _rdvHands = v != "0"; return true; }
        // rdvfill=0.05 (with rdvlaunch): the target's tanks at this fraction (a nearly empty depot for a ship to fill)
        if (k == "rdvfill") { _rdvFill = double.Parse(v, inv); return true; }
        // rdvasc=DEG,S: the pad craft's ascent as measured by an earlier test (the test restores the config on exit)
        if (k == "rdvasc") { _rdvAsc = Array.ConvertAll(v.Split(','), x => double.Parse(x, inv)); return true; }
        if (k == "rdvphase") { _rdvPhaseDeg = double.Parse(v, inv); return true; }
        if (k == "rdvdh") { _rdvDhKm = double.Parse(v, inv); return true; }
        if (k == "rdvincl") { _rdvInclDeg = double.Parse(v, inv); return true; }
        if (k == "dockfilla") { _fillA = double.Parse(v, inv); return true; }
        if (k == "dockfillb") { _fillB = double.Parse(v, inv); return true; }
        if (k == "xferrate") { _xferRate = double.Parse(v, inv); return true; }
        // xferback=1: the passive is the donor (the depot fills the HLS that docked to it)
        if (k == "xferback") { _xferBack = v != "0"; return true; }
        // dockhands=1: the two ships placed and filled, then nothing: the pilot docks and transfers from the screens
        if (k == "dockhands") { _dockHands = v != "0"; return true; }
        return false;
    }

    /// <summary>The docking hardware on the ship core's node_Docking, at the core's own pose (the the old ship parts model is drawn in
    /// the ship's frame: both node_Docking connectors sit at the same point).</summary>
    public static string? _makeCraft;
    private static string? _rdvLaunch;
    private static bool _rdvDirect, _rdvMoon, _rdvHands;
    private static double[]? _rdvAsc;
    private static double _rdvFill = double.NaN;
    private static int _rlStage;
    private static Vehicle? _rlTarget;
    private static double _rlAt;

    public static bool RdvLaunchActive => _rdvLaunch != null;

    /// <summary>rdvlaunch: the whole flight from the pad to the docking, by RendezvousLaunch.</summary>
    public static void RdvLaunchFly(Vehicle pad, double t)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (_crew && !_crewDone && t > 0.5)
        {
            _crewDone = true;
            int seated = 0;
            foreach (var kit in Universe.KittenRoster.Kittens)
            {
                if (seated >= _crewCount) break;
                if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
                if (pad.AddCrewToFirstAvailableSeat(kit.NameHash) == CrewSeatResult.Seated) { kit.StartMission(pad.Id); seated++; }
            }
            Log.Info($"LEGTEST rdvlaunch: {seated} kitten(s) aboard '{pad.Id}'");
        }
        if (_rlStage == 9) return;
        if (_rlStage == 0 && t > 3)
        {
            _rlStage = 1;
            Spawn(_rdvLaunch!, 300000, _lat, _lon + 0.01);
            _rlAt = Wall;
            return;
        }
        if (_rlStage == 1)
        {
            _rlTarget ??= Find(_rdvLaunch!);
            if (_rlTarget == null) { if (Wall - _rlAt > 30) Finish("rdvlaunch: target did not spawn"); return; }
            if (Wall - _rlAt < 3) return;
            var parent = pad.Orbit.Parent;
            if (_rdvDirect) { RdvDirectPlace(pad); return; }
            if (_rdvMoon && Universe.CurrentSystem!.All.TryGet("Luna", out Astronomical? lm) && lm is IOrbiter lo && lo.Parent == parent)
            {
                if (_rdvAsc != null) Config.Current.Starship.RdvAscents[RendezvousLaunch.CraftKey(pad.Id)] = _rdvAsc;
                double3 mp = lo.GetPositionCci(), mv = lo.GetVelocityCci();
                double3 pn = double3.Normalize(double3.Cross(mp, mv)), pu = double3.Normalize(mp);
                double rm = parent.MeanRadius + 300_000, vcm = Math.Sqrt(parent.Mu / rm), nm = vcm / rm;
                var nowM = Universe.GetElapsedTime();
                // where the depot "already is": at the first window it is DirectLeadM ahead of where this craft's ascent ends, so the
                // liftoff of that window arrives beside it with no burn of the depot's and no waiting orbits (user 11-04)
                var o0 = Orbit.CreateFromStateCci(parent, nowM, pu * rm, double3.Cross(pn, pu) * vcm, _rlTarget.Orbit.OrbitLineColor);
                double raanM = ConstellationPlanner.RaanDeg(o0);
                double inclM = Math.Acos(Math.Clamp(double3.Dot(pn, ConstellationPlanner.North(parent)), -1, 1)) * 180 / Math.PI;
                string craft = RendezvousLaunch.CraftKey(pad.Id);
                var a0 = RendezvousLaunch.AscentOf(craft, 300, inclM);
                double3 siteM = pad.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(nowM).Inverse());
                var wm = ConstellationPlanner.Windows(parent, siteM, raanM - a0.DR, inclM, 8, 2, 0.035).Find(w => w.Northbound && w.InSeconds > PadLaunch.CountdownSeconds + 600);   // the way rdvasc was measured
                if (wm != null)
                {
                    var am = RendezvousLaunch.AscentOf(craft, 300, inclM, wm.Northbound);
                    double3 sAt = siteM.Transform(parent.GetCcf2Cci(nowM + wm.InSeconds));
                    double3 inP = double3.Normalize(sAt - pn * double3.Dot(sAt, pn));
                    double3 ins = inP.Transform(doubleQuat.CreateFromAxisAngle(pn, am.Deg * Math.PI / 180));
                    double angM = RendezvousLaunch.PlanLeadM / rm - nm * (wm.InSeconds + am.S);
                    double3 posM = ins.Transform(doubleQuat.CreateFromAxisAngle(pn, angM)) * rm;
                    o0 = Orbit.CreateFromStateCci(parent, nowM, posM, double3.Normalize(double3.Cross(pn, posM)) * vcm, _rlTarget.Orbit.OrbitLineColor);
                    Log.Info(string.Create(inv, $"LEGTEST rdvlaunch: depot placed for the window in {KittenJeb.Util.Dur.Of(wm.InSeconds)} ({(wm.Northbound ? "N" : "S")}bound), ascent {am.Deg:0.000} deg {am.S:0.0} s"));
                }
                _rlTarget.Teleport(o0, null, double3.Zero);
                _rlStage = 2;
                _rlAt = Wall;
                Log.Info($"LEGTEST rdvlaunch: target '{_rlTarget.Id}' in a 300 km orbit in the plane of the Moon");
                return;
            }
            double raan = ConstellationPlanner.RaanThroughSite(pad, 53, 1800, true);
            double3 nrm = ConstellationPlanner.PlaneNormal(parent, raan, 53);
            double3 north = ConstellationPlanner.North(parent);
            double3 node = double3.Normalize(double3.Cross(north, nrm));
            double r = parent.MeanRadius + 300_000, vc = Math.Sqrt(parent.Mu / r);
            // somewhere along that orbit (40 deg past its node): any phase, the planner picks the day
            double3 pos = node.Transform(doubleQuat.CreateFromAxisAngle(nrm, 40 * Math.PI / 180)) * r;
            double3 vel = double3.Normalize(double3.Cross(nrm, pos)) * vc;
            var now = Universe.GetElapsedTime();
            _rlTarget.Teleport(Orbit.CreateFromStateCci(parent, now, pos, vel, _rlTarget.Orbit.OrbitLineColor), null, double3.Zero);
            _rlStage = 2;
            _rlAt = Wall;
            Log.Info(string.Create(inv, $"LEGTEST rdvlaunch: target '{_rlTarget.Id}' in a 300 km, 53 deg orbit, RAAN {raan:0.0}"));
            return;
        }
        if (_rlStage == 2)
        {
            if (Wall - _rlAt < 5) return;
            if (double.IsFinite(_rdvFill) && _rlTarget != null) { PropTransfer.Fill(_rlTarget, _rlTarget.Parts.Modules.Get<Tank>().ToArray(), _rdvFill, 200000); Log.Info($"LEGTEST rdvlaunch: target tanks to {_rdvFill:P0}"); }
            if (_rdvHands) { Log.Info("LEGTEST rdvlaunch: yours from here (MEET page on the screens)"); _rlStage = 9; return; }
            foreach (var o in RendezvousLaunch.Options(pad, _rlTarget!)) Log.Info($"LEGTEST rdvlaunch option: {o.Text}");
            Log.Info($"LEGTEST rdvlaunch: {RendezvousLaunch.Start(pad, _rlTarget!)}");
            _rlStage = 3;
            _rlAt = Wall;
            return;
        }
        if (_rlStage == 3)
        {
            if (Wall - _rlLog > 20) { _rlLog = Wall; Log.Info($"LEGTEST rdvlaunch: {RendezvousLaunch.State}: {RendezvousLaunch.Status}"); }
            if (RendezvousLaunch.State == RendezvousLaunch.Stage.Off) { Finish("rdvlaunch: cancelled - " + RendezvousLaunch.Status); return; }
            if (RendezvousLaunch.State == RendezvousLaunch.Stage.Done)
            {
                bool docked = false;
                if (_rlTarget != null && !_rlTarget.IsDisposed) foreach (DockingPort d in _rlTarget.Parts.DockingPorts.Modules) if (d.Docked) docked = true;
                Finish(docked ? "rdvlaunch: launched, met and docked" : "rdvlaunch: rendezvous over without a docking - " + RendezvousLaunch.Status);
            }
            if (Wall - _rlAt > 9000) Finish("rdvlaunch: timeout");
        }
    }

    private static double _rlLog;

    /// <summary>rdvdirect: the target where a prepared tanker would be.</summary>
    private static void RdvDirectPlace(Vehicle pad)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var parent = pad.Orbit.Parent;
        var cfg = Config.Current.Starship;
        const double incl = 27, tW = 900;
        double raan = ConstellationPlanner.RaanThroughSite(pad, incl, tW, true);
        double3 nrm;
        double r = parent.MeanRadius + 270_000, vc = Math.Sqrt(parent.Mu / r), n = vc / r;
        var now = Universe.GetElapsedTime();
        double3 siteCcf = pad.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(now).Inverse());
        double3 site = siteCcf.Transform(parent.GetCcf2Cci(now + tW));
        if (_rdvAsc != null) Config.Current.Starship.RdvAscents[RendezvousLaunch.CraftKey(pad.Id)] = _rdvAsc;
        var asc = RendezvousLaunch.AscentOf(RendezvousLaunch.CraftKey(pad.Id));
        // the target's plane: the one this craft's ascent ends in when launched with the pad in the plane at tW
        raan += asc.DR;
        nrm = ConstellationPlanner.PlaneNormal(parent, raan, incl);
        double3 inPlane = double3.Normalize(site - nrm * double3.Dot(site, nrm));
        double3 ins = inPlane.Transform(doubleQuat.CreateFromAxisAngle(nrm, asc.Deg * Math.PI / 180));
        double tIns = tW + asc.S;
        // at tIns it is DirectLeadM ahead of the insertion: now it is n tIns behind that
        double ang = RendezvousLaunch.PlanLeadM / r - n * tIns;
        double3 pos = ins.Transform(doubleQuat.CreateFromAxisAngle(nrm, ang)) * r;
        double3 vel = double3.Normalize(double3.Cross(nrm, pos)) * vc;
        _rlTarget!.Teleport(Orbit.CreateFromStateCci(parent, now, pos, vel, _rlTarget.Orbit.OrbitLineColor), null, double3.Zero);
        _rlStage = 2;
        _rlAt = Wall;
        Log.Info(string.Create(inv, $"LEGTEST rdvdirect: target '{_rlTarget.Id}' in a 270 km, 27 deg orbit over the pad in {tW:0} s, {RendezvousLaunch.DirectLeadM:0} m ahead of the ascent's end ({asc.Deg:0.000} deg, {asc.S:0.0} s, {(asc.Own ? "this craft's measurement" : "NOT this craft's")})"));
    }

    /// <summary>makecraft: each SOURCE;HW;NAME built and saved (then Finish).</summary>
    public static bool MakeCrafts()
    {
        if (_buildCraft != null) { BuildCraft(_buildCraft); Finish("buildcraft done"); return true; }
        if (_makeCraft == null) return false;
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        foreach (string job in _makeCraft.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = job.Split(';');
            if (f.Length != 3) continue;
            if (saves == null || !saves.TryGet(f[0].Trim(), out VehicleSave save)) { Log.Warn($"LEGTEST makecraft: no vehicle '{f[0]}'"); continue; }
            PartTree? tree = save.Load(Program.MainViewport);
            if (tree == null) continue;
            string hw = f[1].Trim().ToUpperInvariant() == "F" ? HwF : HwM;
            AttachHardware(tree, hw, f[2].Trim());
        }
        Finish("makecraft done");
        return true;
    }

    private static string? _buildCraft;

    private static void BuildCraft(string spec)
    {
        string[] top = spec.Split('=', 2);
        if (top.Length != 2) { Log.Warn($"LEGTEST buildcraft: '{spec}' is not NAME=ROOT,..."); return; }
        string name = top[0].Trim();
        string[] items = top[1].Split(',', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            Part NewPart(string id)
            {
                PartTemplate tpl = ModLibrary.Get<PartTemplate>(id) ?? throw new InvalidOperationException($"no part template '{id}'");
                var p = new Part(id, tpl);
                p.CreateOwnTree();
                return p;
            }
            var placed = new List<Part> { NewPart(items[0].Trim()) };
            for (int i = 1; i < items.Length; i++)
            {
                string[] sides = items[i].Split('@');
                string[] c = sides[0].Split(':'), pa = sides[1].Split(':');
                Part child = NewPart(c[0].Trim());
                Part parent = placed.Last(p => p.Template?.Id == pa[0].Trim());
                var a = parent.Connectors.First(x => x.Id == pa[1].Trim());
                var b = child.Connectors.First(x => x.Id == c[1].Trim());
                bool ok = a.ConnectAndMerge(b, out _);
                Log.Info($"LEGTEST buildcraft: {child.Template?.Id}.{c[1]} on {parent.Template?.Id}.{pa[1]} {(ok ? "ok" : "FAILED")}");
                placed.Add(child);
            }
            PartTree tree = placed[0].Tree!;
            foreach (Tank tk in tree.Modules.Get<Tank>()) tk.Assign(null, isManual: false);
            AccessTools.Method(typeof(PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
            tree.ReconfigureTanks();
            tree.ResetCachedPosMatrixValues();
            tree.ReinitializeDerivedValues();
            foreach (Tank tk in tree.Modules.Get<Tank>())
                Log.Info($"LEGTEST buildcraft: tank of {tk.Parent.FullPart.Template.Id} -> {tk.AssignedMix?.Name ?? "EMPTY"}");
            var save = UncompressedVehicleSave.FromRootPart(tree, name);
            Log.Info($"LEGTEST buildcraft: '{name}' saved ({(save != null ? "ok" : "failed")}), {placed.Count} parts");
        }
        catch (Exception ex) { Log.Error($"LEGTEST buildcraft {name} failed", ex); }
    }

    private static void AttachHardware(PartTree tree, string hwId, string? saveAs = null)
    {
        Part? core = null;
        foreach (Part p in tree.Parts) if (p.Template?.Id == ShipParts.V3 + "SHIP_CORE") core = p;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(hwId);
        if (core == null || tpl == null) { Log.Warn($"LEGTEST dock: no ship core or no template {hwId}"); return; }
        var part = new Part(tpl.Id, tpl);
        part.CreateOwnTree();
        part.Asmb2ParentAsmb = core.Asmb2ParentAsmb;
        part.PositionParentAsmb = core.PositionParentAsmb;
        part.ResetCachedPosMatrixValues();
        if (!core.AddChild(part, true)) { Log.Warn("LEGTEST dock: AddChild failed"); return; }
        try { core.GetConnectorInstance("_c5_node_Docking").Connect(part.GetConnectorInstance("_c1_node_Docking")); }
        catch (Exception ex) { Log.Warn($"LEGTEST dock: connectors: {ex.Message}"); }
        part.SetStage(core.Stage);
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        string name = saveAs ?? (hwId == HwM ? "KJTEST_DOCKA" : "KJTEST_DOCKB");
        try
        {
            var save = UncompressedVehicleSave.FromRootPart(tree, name);
            Log.Info($"LEGTEST dock: {hwId} attached to the ship core, saved as '{name}' ({(save != null ? "ok" : "failed")})");
        }
        catch (Exception ex) { Log.Warn($"LEGTEST dock: save {name}: {ex.Message}"); }
    }

    private static DockingPort? FreePort(Vehicle v)
    {
        foreach (DockingPort d in v.Parts.DockingPorts.Modules) if (!d.Docked) return d;
        return null;
    }

    // jetprobe=1 (with dock=1): one ship in orbit; each thruster group fired alone (JetPulses), the measured change of
    // velocity (gravity taken off) and of body rate against the exact model's prediction
    private static bool _jetProbe;
    // rdv=1: the whole rendezvous instead of a start beside the target: B (passive, radial out) in A's 300 km orbit
    // rdvphase deg ahead, A rdvdh km lower in a plane rdvincl deg off; RendezvousMission flies it up to the docking
    private static bool _rdv;
    private static double _rdvPhaseDeg = 20, _rdvDhKm = 50, _rdvInclDeg = 0.02;
    private static int _jpIdx = -1;
    private static double _jpAt, _jpT0;
    private static double3 _jpV0, _jpW0, _jpR0;
    private static List<JetPulses.Jet>? _jpJets;
    private static Dictionary<string, double> _jpProp0 = new(), _rdvProp0 = new();

    private static string PropText(Dictionary<string, double> p) => string.Join(", ", p.Select(kv => System.FormattableString.Invariant($"{kv.Key} {kv.Value / 1000:0.000} t")));

    /// <summary>kg per substance in all the vehicle's tanks.</summary>
    private static Dictionary<string, double> PropMasses(Vehicle v)
    {
        var res = new Dictionary<string, double>();
        var st = v.Parts.Moles.States;
        foreach (Tank t in v.Parts.Modules.Get<Tank>())
            foreach (Mole m in t.Moles)
            {
                if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= st.Length) continue;
                res[m.SubstancePhase.Name] = res.GetValueOrDefault(m.SubstancePhase.Name) + st[m.StatesIdx].Mass;
            }
        return res;
    }
    // jppulse=SECONDS: each jet fires this long (default 0.25 s; 1.5 to watch them one by one), then a 1 s gap
    private static double JpPulse = 0.25;
    private static double JpWindow => JpPulse + 0.55 + (JpPulse > 0.5 ? 1.0 : 0);

    private static void JetProbeFly(Vehicle a)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (_jpIdx < 0)
        {
            if (Wall - _dockAt < 4) return;
            FlightComputer fc = a.FlightComputer;
            Autopilots.For(a).Control.Acquire();
            fc.AttitudeMode = FlightComputerAttitudeMode.Manual;
            fc.RCSMode = FlightComputerRCSMode.Enabled;
            _jpJets = JetPulses.Model(a);
            JetPulses.LogModel(a, _jpJets);
            Log.Info(string.Create(inv, $"LEGTEST jetprobe: physics step {Universe.GetNextSimStep().DeltaTime * 1000:0.00} ms"));
            _jpIdx = 0; _jpAt = double.NaN;
            _jpProp0 = PropMasses(a);
            return;
        }
        if (_jpJets == null) return;
        double now = KsaBridge.Now;
        if (_jpIdx >= _jpJets.Count)
        {
            JetPulses.Stop(a);
            // what the RCS alone burnt, per substance (the rendezvous showed O/F ~2 against the engines' 3.6, 10-17)
            var p1 = PropMasses(a);
            double ch4 = 0, lox = 0;
            foreach (var (k, m0) in _jpProp0)
            {
                double used = m0 - p1.GetValueOrDefault(k);
                if (k.Contains("Methane")) ch4 += used; else if (k.Contains("Oxygen")) lox += used;
                Log.Info(string.Create(inv, $"LEGTEST jetprobe RCS burnt {k}: {used:0.00} kg"));
            }
            Log.Info(string.Create(inv, $"LEGTEST jetprobe RCS mixture: LOX {lox:0.00} kg / CH4 {ch4:0.00} kg = O/F {(ch4 > 0 ? lox / ch4 : 0):0.000} ({_jpJets.Count} jets x {JpPulse:0.00} s)"));
            Finish("jetprobe done");
            return;
        }
        if (double.IsNaN(_jpAt))
        {
            var pulse = new double[_jpJets.Count];
            pulse[_jpIdx] = JpPulse;
            _jpV0 = a.GetVelocityCci(); _jpR0 = a.GetPositionCci(); _jpW0 = a.BodyRates; _jpT0 = now;
            JetPulses.Fire(a, pulse, 0.05);
            if (JpPulse > 0.5) Log.Info(string.Create(inv, $"LEGTEST jetprobe: JET {_jpIdx} firing {JpPulse:0.0} s"));
            _jpAt = now;
            return;
        }
        if (now - _jpAt < JpWindow) return;
        double dt = now - _jpT0, mu = a.Orbit.Parent.Mu;
        double3 r = (a.GetPositionCci() + _jpR0) * 0.5;
        double3 g = -r * (mu / Math.Pow(r.Length(), 3));
        double3 dv = (a.GetVelocityCci() - _jpV0 - g * dt).Transform(a.GetBody2Cci().Inverse());
        double3 dw = a.BodyRates - _jpW0;
        var j = _jpJets[_jpIdx];
        double3 pv = j.Lin * JpPulse, pw = j.Ang * JpPulse;
        Log.Info(string.Create(inv,
            $"LEGTEST jetprobe JET {_jpIdx}: dv meas {dv.X * 1000:0.0} {dv.Y * 1000:0.0} {dv.Z * 1000:0.0} pred {pv.X * 1000:0.0} {pv.Y * 1000:0.0} {pv.Z * 1000:0.0} mm/s; dw meas {dw.X * 57295.8:0.0} {dw.Y * 57295.8:0.0} {dw.Z * 57295.8:0.0} pred {pw.X * 57295.8:0.0} {pw.Y * 57295.8:0.0} {pw.Z * 57295.8:0.0} mdeg/s; burn ratio {(pv.Length() > 1e-9 ? dv.Length() / pv.Length() : 0):0.000}"));
        _jpIdx++;
        _jpAt = double.NaN;
        // fire the next one from a fresh plan (an empty one first so the finished pulse is closed)
        JetPulses.Fire(a, new double[_jpJets.Count], 0.05);
    }

    private static void RdvPlace(Vehicle a, DockingPort pa, DockingPort pb)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var now = Universe.GetElapsedTime();
        var st = a.Orbit.GetStateVectorsAt(now);
        var parent = a.Orbit.Parent;
        double3 r = st.PositionCci, v = st.VelocityCci;
        double3 h = double3.Normalize(double3.Cross(r, v));
        doubleQuat rotPh = doubleQuat.CreateFromAxisAngle(h, _rdvPhaseDeg * Math.PI / 180);
        double3 rB = r.Transform(rotPh), vB = v.Transform(rotPh);
        double nB = Math.Sqrt(parent.Mu / Math.Pow(rB.Length(), 3));
        double3 rh = double3.Normalize(rB);
        doubleQuat bB = DockJets.FromAxes(rh, -h, double3.Cross(rh, -h));
        doubleQuat cceI = parent.GetCce2Cci();
        _dockB!.Teleport(Orbit.CreateFromStateCci(parent, now, rB, vB, _dockB.Orbit.OrbitLineColor), bB.Concatenate(cceI.Inverse()), (h * nB).Transform(bB.Inverse()));
        // A lower, its plane tipped about its radius
        double rA = r.Length() - _rdvDhKm * 1000;
        double3 rAh = double3.Normalize(r);
        double3 vdir = double3.Normalize(v).Transform(doubleQuat.CreateFromAxisAngle(rAh, _rdvInclDeg * Math.PI / 180));
        a.Teleport(Orbit.CreateFromStateCci(parent, now, rAh * rA, vdir * Math.Sqrt(parent.Mu / rA), a.Orbit.OrbitLineColor), null, double3.Zero);
        _dockStage = 2;
        _dockAt = Wall;
        Log.Info(string.Create(inv, $"LEGTEST rdv: B radial out {_rdvPhaseDeg:0.0} deg ahead at {(rB.Length() - parent.MeanRadius) / 1000:0} km, A {_rdvDhKm:0} km lower, plane {_rdvInclDeg:0.000} deg off"));
    }

    private static bool _rdvStarted;

    private static void RdvFly(Vehicle a)
    {
        if (_fillJobA == null)
        {
            _tanksA = a.Parts.Modules.Get<Tank>().ToArray();
            _tanksB = _dockB!.Parts.Modules.Get<Tank>().ToArray();
            _fillJobA = PropTransfer.Fill(a, _tanksA, _fillA, 200000);
            _fillJobB = PropTransfer.Fill(_dockB, _tanksB, _fillB, 200000);
            return;
        }
        if (!_fillJobA.Done || !_fillJobB!.Done) return;
        if (!_rdvStarted)
        {
            _rdvStarted = true;
            _rdvProp0 = PropMasses(a);
            Log.Info($"LEGTEST rdv: {RendezvousMission.Start(a, _dockB!)}; propellant {PropText(_rdvProp0)}");
            _dockStage = 4;
            _dockAt = Wall;
        }
    }

    private static void DockFly(Vehicle a, double t)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (_crew && !_crewDone && t > 0.5)
        {
            _crewDone = true;
            if (StarshipControl.IsHls(a)) HlsPower.FillBattery(a);
            int seated = 0;
            foreach (var kit in Universe.KittenRoster.Kittens)
            {
                if (seated >= _crewCount) break;
                if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
                if (a.AddCrewToFirstAvailableSeat(kit.NameHash) == CrewSeatResult.Seated) { kit.StartMission(a.Id); seated++; }
            }
            Log.Info($"LEGTEST dock: {seated} kitten(s) aboard '{a.Id}'");
        }
        if (_dockStage == 0)
        {
            // A into a 300 km circular orbit above where it stands, same attitude (not in its first frame: KSA
            // overrode a teleport made right after the spawn)
            if (t < 3) return;
            _dockStage = 1;
            var c = a.Orbit.Parent;
            var now = Universe.GetElapsedTime();
            double r = c.MeanRadius + 300_000;
            double3 rhat = double3.Normalize(a.GetPositionCci());
            double3 east = double3.Normalize(double3.Cross(double3.UnitZ, rhat));
            a.Teleport(Orbit.CreateFromStateCci(c, now, rhat * r, east * Math.Sqrt(c.Mu / r), a.Orbit.OrbitLineColor), null, double3.Zero);
            if (_jetProbe) { _dockStage = 50; _dockAt = Wall; Log.Info("LEGTEST jetprobe: A in orbit"); return; }
            _attachHw = HwF;
            Spawn(_dockBase, 300000, _lat, _lon + 0.01);
            _dockAt = Wall;
            Log.Info("LEGTEST dock: A in orbit, spawning B");
            return;
        }
        if (_dockStage == 50) { JetProbeFly(a); return; }
        if (_dockStage == 1)
        {
            _dockB ??= FindOther(a);
            if (_dockB == null) { if (Wall - _dockAt > 30) Finish("dock: B did not spawn"); return; }
            if (Wall - _dockAt < 4) return;
            double altKm = (a.GetPositionCci().Length() - a.Orbit.Parent.MeanRadius) / 1000;
            if (Math.Abs(altKm - 300) > 5) { Log.Info(string.Create(inv, $"LEGTEST dock: A at {altKm:0.0} km, not in orbit yet")); _dockAt = Wall; return; }
            DockingPort? pa = FreePort(a), pb = FreePort(_dockB);
            if (pa == null || pb == null) { Finish($"dock: docking port missing (A {pa != null}, B {pb != null})"); return; }
            if (_rdv) { RdvPlace(a, pa, pb); return; }
            // B radial out (nose away from the planet, user 10-15), its port towards the orbit normal, turning with the
            // orbital frame; A at the mating attitude turned by 'dockerr', B's port 'dockdist' m out of A's
            doubleQuat cceI = a.Orbit.Parent.GetCce2Cci();
            double3 rh = double3.Normalize(a.GetPositionCci()), hh = double3.Normalize(double3.Cross(a.GetPositionCci(), a.GetVelocityCci()));
            double nOrb = Math.Sqrt(a.Orbit.Parent.Mu / Math.Pow(a.GetPositionCci().Length(), 3));
            doubleQuat bB = DockJets.FromAxes(rh, -hh, double3.Cross(rh, -hh));             // body -Y (the port side) along +h
            doubleQuat rBp = pb.Connector.Asmb2VehicleAsmb.Concatenate(bB);
            double3 outB = double3.UnitX.Transform(rBp);
            if (double3.Dot(outB, (pb.Connector.PositionVehicleAsmb - _dockB.CenterOfMassAsmb).Transform(bB)) < 0) outB = -outB;
            doubleQuat rz = doubleQuat.CreateFromAxisAngle(double3.UnitZ, Math.PI);
            doubleQuat bA = pa.Connector.Asmb2VehicleAsmb.Inverse().Concatenate(rz.Concatenate(rBp));
            bA = bA.Concatenate(doubleQuat.CreateFromAxisAngle(double3.Normalize(rh + hh), _dockErr * Math.PI / 180));
            double3 comA = a.GetPositionCci();
            var nowA = Universe.GetElapsedTime();
            var stA = a.Orbit.GetStateVectorsAt(nowA);
            a.Teleport(Orbit.CreateFromStateCci(a.Orbit.Parent, nowA, stA.PositionCci, stA.VelocityCci, a.Orbit.OrbitLineColor),
                bA.Concatenate(cceI.Inverse()), (hh * nOrb).Transform(bA.Inverse()));
            double3 portA = comA + (pa.Connector.PositionVehicleAsmb - a.CenterOfMassAsmb).Transform(bA);
            double3 portB = portA - outB * _dockDist + double3.Cross(hh, rh) * 4;
            double3 comB = portB - (pb.Connector.PositionVehicleAsmb - _dockB.CenterOfMassAsmb).Transform(bB);
            _dockRatesB = (hh * nOrb).Transform(bB.Inverse());
            var now = Universe.GetElapsedTime();
            doubleQuat cce2Cci = a.Orbit.Parent.GetCce2Cci();
            // A's live position and its orbit at 'now' are one sim step apart (157 m at 7.7 km/s): B from A's orbit at 'now'
            var st = a.Orbit.GetStateVectorsAt(now);
            _dockB.Teleport(Orbit.CreateFromStateCci(a.Orbit.Parent, now, st.PositionCci + (comB - comA), st.VelocityCci + double3.Cross(hh * nOrb, comB - comA), _dockB.Orbit.OrbitLineColor),
                bB.Concatenate(cce2Cci.Inverse()), _dockRatesB);
            _dockStage = 2;
            _dockAt = Wall;
            _dockWantComB = comB - comA;
            Log.Info(string.Create(inv, $"LEGTEST dock: placement A com {comA.X:0.0} {comA.Y:0.0} {comA.Z:0.0}, orbit-at-now {st.PositionCci.X:0.0} {st.PositionCci.Y:0.0} {st.PositionCci.Z:0.0}, want B-A {_dockWantComB.Length():0.0} m; A com asmb {a.CenterOfMassAsmb.X:0.0} {a.CenterOfMassAsmb.Y:0.0} {a.CenterOfMassAsmb.Z:0.0}, port asmb {pa.Connector.PositionVehicleAsmb.X:0.0} {pa.Connector.PositionVehicleAsmb.Y:0.0} {pa.Connector.PositionVehicleAsmb.Z:0.0}"));
            Log.Info(string.Create(inv, $"LEGTEST dock: B '{_dockB.Id}' placed {_dockDist:0} m out of A's port, {_dockErr:0} deg off"));
            return;
        }
        if (_dockStage == 2)
        {
            if (Wall - _dockAt < 3) return;
            if (_rdv) { RdvFly(a); return; }
            if (_fillJobA == null)
            {
                _tanksA = a.Parts.Modules.Get<Tank>().ToArray();
                _tanksB = _dockB!.Parts.Modules.Get<Tank>().ToArray();
                _fillJobA = PropTransfer.Fill(a, _tanksA, _fillA, 200000);
                _fillJobB = PropTransfer.Fill(_dockB, _tanksB, _fillB, 200000);
                Log.Info(string.Create(inv, $"LEGTEST dock: filling A to {_fillA * 100:0}% and B to {_fillB * 100:0}%"));
            }
            if (!_fillJobA.Done || !_fillJobB!.Done) { _dockAt = Wall - 2.5; return; }
            {
                // KSA's teleport lands B about a sim step along the track off (130 m): measure and move it again
                double3 d = _dockB!.GetPositionCci() - a.GetPositionCci();
                double3 dv = _dockB.GetVelocityCci() - a.GetVelocityCci();
                double3 e = d - _dockWantComB;
                Log.Info(string.Create(inv, $"LEGTEST dock: after teleport B-A {d.Length():0.0} m (wanted {_dockWantComB.Length():0.0}), error {e.Length():0.00} m, rel v {dv.Length():0.000} m/s"));
                if (e.Length() > 2 && _dockFix < 4)
                {
                    _dockFix++;
                    _dockLead -= e;
                    var now = Universe.GetElapsedTime();
                    var st = a.Orbit.GetStateVectorsAt(now);
                    double3 hN = double3.Normalize(double3.Cross(st.PositionCci, st.VelocityCci)) * Math.Sqrt(a.Orbit.Parent.Mu / Math.Pow(st.PositionCci.Length(), 3));
                    _dockB.Teleport(Orbit.CreateFromStateCci(a.Orbit.Parent, now, st.PositionCci + _dockWantComB + _dockLead, st.VelocityCci + double3.Cross(hN, _dockWantComB), _dockB.Orbit.OrbitLineColor),
                        _dockB.GetBody2Cci().Concatenate(a.Orbit.Parent.GetCce2Cci().Inverse()), _dockRatesB);
                    _dockAt = Wall;
                    return;
                }
            }
            DockingPort? pb = FreePort(_dockB!);
            InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = a, Target = _dockB, TargetPart = pb?.Parent.FullPart });
            _dockStage = 3;
            _dockAt = Wall;
            Shot(0.6, 0.5, 2.6);
            return;
        }
        if (_dockStage == 30) return;
        if (_dockStage == 3)
        {
            if (Wall - _dockAt < 2) return;
            if (_dockHands) { Log.Info("LEGTEST dock: yours from here (DOCK page on the screens)"); _dockStage = 30; return; }
            bool ok = Autopilots.For(a).Engage(DriverKind.Docking);
            Log.Info($"LEGTEST dock: DOCKING engaged on A: {ok} ({Autopilots.For(a).Docking.Status})");
            if (!ok) { Finish("dock: autopilot refused"); return; }
            _dockStage = 4;
            _dockAt = Wall;
            return;
        }
        if (_dockStage == 4)
        {
            if (Wall - _dockLog > 20) { _dockLog = Wall; Shot(0.6, 0.5, 2.6); }
            if (_rdv)
            {
                var mi = RendezvousMission.Get(a);
                if (mi == null && !a.IsDisposed) { Finish("rdv: mission ended without a docking"); return; }
                if (Wall - _dockAt > 6000) Finish("rdv: no docking in 6000 s");
                return;
            }
            if (Wall - _dockAt > 600) Finish("dock: no capture in 600 s");
        }
    }

    /// <summary>After the merge A is gone (KSA folds the chaser into the target): B carries both hardware parts.</summary>
    private static void DockAfterMerge()
    {
        if (_dockB == null || _dockB.IsDisposed) { Finish("dock: both vehicles gone"); return; }
        if (_dockHands) return;
        if (_dockStage < 10)
        {
            _dockStage = 10;
            _dockAt = Wall;
            int ports = 0, docked = 0;
            foreach (DockingPort d in _dockB.Parts.DockingPorts.Modules) { ports++; if (d.Docked) docked++; }
            Log.Info($"LEGTEST dock: MERGED into '{_dockB.Id}': {_dockB.Parts.Count} parts, {ports} ports ({docked} docked), mass {_dockB.TotalMass / 1000:0.0} t");
            if (_rdvProp0.Count > 0)
            {
                // the active's own tanks (the donor side): what the rendezvous really burnt, in kg (percentages move
                // with the propellant's density - temperature - and misled, 10-17)
                var donor = new Dictionary<string, double>();
                var stM = _dockB.Parts.Moles.States;
                foreach (Tank t in _tanksA) foreach (Mole m in t.Moles)
                    if ((m.IsLiquid || m.IsSolid) && m.StatesIdx >= 0 && m.StatesIdx < stM.Length) donor[m.SubstancePhase.Name] = donor.GetValueOrDefault(m.SubstancePhase.Name) + stM[m.StatesIdx].Mass;
                double ch4 = 0, lox = 0;
                foreach (var (k, m0) in _rdvProp0) { double u = m0 - donor.GetValueOrDefault(k); if (k.Contains("Methane")) ch4 += u; else if (k.Contains("Oxygen")) lox += u; }
                Log.Info(System.FormattableString.Invariant($"LEGTEST rdv propellant burnt: LOX {lox / 1000:0.00} t, CH4 {ch4 / 1000:0.00} t, O/F {(ch4 > 0 ? lox / ch4 : 0):0.000}"));
            }
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _dockB.Id });
            // the panel's way (PropTransfer.Sides, the TRANSFER button), checked against each ship's own tanks
            bool sides = PropTransfer.Sides(_dockB, out Tank[] sa, out Tank[] sp, out _);
            bool same = sides && new HashSet<Tank>(sa).SetEquals(_tanksA) && new HashSet<Tank>(sp).SetEquals(_tanksB);
            Log.Info($"LEGTEST dock: panel sides {(sides ? $"active {sa.Length} tank(s), passive {sp.Length}" : "NOT FOUND")}, {(same ? "same as the ships' own tanks" : "DIFFERENT from the ships' own tanks")}");
            // A's tanks (now parts of B) into B's own
            if (_crew) try { if (Program.MainViewport.Mode != CameraMode.IVA) HlsCrew.ToggleSeatView(_dockB); } catch (Exception ex) { Log.Warn($"LEGTEST dock: seat view: {ex.Message}"); }
            if (_xferBack) _xfer = PropTransfer.Start(_dockB, _tanksB, _tanksA, _xferRate);
            else _xfer = same ? PropTransfer.Start(_dockB, sa, sp, _xferRate) : PropTransfer.Start(_dockB, _tanksA, _tanksB, _xferRate);
            return;
        }
        if (_xfer != null && _dockStage >= 10 && _dockStage < 20)
        {
            if (Wall - _dockLog > 15) { _dockLog = Wall; Shot(_dockStage % 2 == 0 ? 0.6 : 2.2, 0.4, 2.4); _dockStage = _dockStage == 10 ? 11 : 10; }
            if (!_xfer.Done) return;
            _dockStage = 20;
            _dockAt = Wall;
            Log.Info($"LEGTEST dock: transfer over ({_xfer.Status}); receiver {PropTransfer.Fills(_dockB, _tanksB)}; donor {PropTransfer.Fills(_dockB, _tanksA)}");
            return;
        }
        if (_dockStage == 20 && Wall - _dockAt > 4) { _dockStage = 21; Shot(0.6, 0.5, 2.6); }
        if (_dockStage == 21 && Wall - _dockAt > 7) { _dockStage = 22; Shot(2.2, 0.3, 2.4); }
        if (_dockStage == 22 && Wall - _dockAt > 10) { _dockStage = 23; Shot(-1.0, 1.2, 2.4); }
        if (_dockStage == 23 && Wall - _dockAt > 14)
        {
            Finish($"dock: docked, '{_dockB.Id}' {_dockB.Parts.Count} parts");
        }
    }

    private static Vehicle? FindOther(Vehicle a)
    {
        foreach (var v in Program.VehiclesInFrame)
            if (v != a && v.Id != null && v.Id.StartsWith(_dockBase + "_LEGTEST", StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }
}
