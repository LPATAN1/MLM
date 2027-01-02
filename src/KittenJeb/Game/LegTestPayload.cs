using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static partial class LegTest
{
    // payload=SAVE;SAVE: the builder opened, each saved vehicle put on the adapter and measured, the first kept as "Paytest"; then the vehicle spawned with it aboard, on a circular orbit, and DEPLOY PAYLOAD: where the
    // payload is in the bay each half second, its least room, screenshots
    private static string _payMission = "";
    private static int _pmStep;
    private static double _pmAt = double.NaN;
    private static void PayloadMission()
    {
        if (double.IsNaN(_pmAt)) _pmAt = Wall + 8;
        if (Wall < _pmAt) return;
        _pmAt = Wall + 3;
        if (_pmStep < 8)
        {
            // 0 chosen, 1 seen, 2 list, 3 seen, 4 payload, 5 seen, 6 start, 7 till it stands there
            string? s = _pmStep switch { 0 => MissionMenu.MissionForTest(0, ""), 2 => MissionMenu.MissionForTest(1, ""), 4 => MissionMenu.MissionForTest(2, _payMission), 6 => MissionMenu.MissionForTest(3, ""), _ => null };
            if (s != null) Log.Info($"PAYTEST mission {_pmStep}: {s}");
            else if (_pmStep < 7) Log.Info($"PAYTEST: photo, mission {_pmStep}");
            if (_pmStep != 7) { _pmStep++; return; }
            if (MissionMenu.Busy) return;
            _pmStep++; _pmAt = Wall + 6;
            return;
        }
        Log.Info($"PAYTEST mission: {MissionMenu.MissionForTest(9, "")}");
        Vehicle? v = null;
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (PayloadBay.Is(o)) v = o;
        if (v == null) { Finish("no ship V3 Cargo on the pad"); return; }
        var root = PayloadBay.Payload(v);
        Log.Info($"PAYTEST: '{v.Id}' {v.Parts.Parts.Length} parts, {v.TotalMass / 1000:0.0} t, aboard {root?.Template.Id} {(root == null ? 0 : PayloadBay.MassOf(root).Kg / 1000):0.00} t '{PayloadBook.NameOf(v)}', sequences {string.Join(",", v.Parts.SequenceList.Sequences.ToArray().Select(s => s.Number))}, why not deploy: '{PayloadDeploy.Why(v)}', doors: '{PayloadDeploy.Doors(v, true)}'");
        MissionMenu.Visible = false;
        AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { v.Id });
        _veh = v;
        if (_padLaunch) Next(Stage.Fly, "the mission stands on its pad"); else Finish("mission set up");
    }

    private static string[]? _payLoads;
    private static bool _payBuilt, _payOrbit, _payAsked;
    private static int _payStep, _payLoad;
    private static double _payAt = double.NaN, _payLog, _payEnd = double.NaN;
    private static string _payPhase = "";
    private const string PayName = "Paytest";
    private static Vehicle? _payOut;

    private static void PayStep(double wait) { _payStep++; _payAt = Wall + wait; }
    private static void Photo(string what) { try { AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" }); Log.Info($"PAYTEST: photo, {what}"); } catch (Exception ex) { Log.Info($"PAYTEST: no photo ({ex.Message})"); } }

    private static void PayloadBuild(double t)
    {
        if (double.IsNaN(_payAt)) _payAt = Wall + 3;
        if (Wall < _payAt) return;
        switch (_payStep)
        {
            case 0: MissionMenu.PayloadEditorForTest(); Log.Info($"PAYTEST: builder open {Program.IsEditorOpen}"); PayStep(4); break;
            case 1:
                Info("empty"); Photo("the empty bay, doors shut");
                PayStep(10); break;
            case 2: Info("doors open"); Photo("the empty bay, doors open"); PayStep(2); break;
            case 3:
                if (_payLoads![_payLoad] == "KJTEST_PAYLOAD") MakePayload();
                PayloadEditor.LoadIn(_payLoads![_payLoad]); PayStep(3); break;
            case 4:
                Info(_payLoads![_payLoad]); Photo($"{_payLoads[_payLoad]} on the adapter");
                PayStep(2); break;
            case 5:
                if (_payLoad == 0) { PayloadEditor.NameBuf = new Brutal.ImGuiApi.ImInputString(48, PayName); bool ok = PayloadEditor.Save(out var e); Log.Info($"PAYTEST: kept {ok}: {e?.Name} {e?.Kg / 1000:0.00} t, {e?.Size}, {e?.Usd / 1e6:0.0} M$, wrong '{e?.Wrong}'; said '{PayloadEditor.Said}'"); }
                if (++_payLoad < _payLoads!.Length)
                {
                    // the next one: the one there taken off
                    if (Program.Editor?.EditingSpace?.Parts is { } tree && PayloadBay.Payload(tree) is { } old) { if (PayloadBay.Node(PayloadBay.NoseOf(tree)!)?.Connection is { } j) j.Disconnect(); tree.Split(old); }
                    _payStep = 3; _payAt = Wall + 1; break;
                }
                PayStep(1); break;
            case 6: PayloadEditor.List = true; PayStep(1.5); break;
            case 7: Photo("the list of saved builds"); PayStep(1.5); break;
            case 8: Program.Editor?.EditingSpace?.Parts?.MarkSaved(); PayloadEditor.Leave(); PayStep(3); break;
            case 9: Log.Info($"PAYTEST: builder shut {!Program.IsEditorOpen}, session {PayloadEditor.Session}"); _payBuilt = true; _stageAt = Wall; break;
        }
    }

    /// <summary>A satellite with all that must sleep aboard: a computer, a battery, a tank, a decoupler and an engine.</summary>
    private static void MakePayload()
    {
        Part.Connector? End(Part p, int way) { Part.Connector? best = null; foreach (Part.Connector c in p.Connectors) if (c.Connection == null && double3.UnitX.Transform(c.Asmb2VehicleAsmb).X * way > 0.9 && (best == null || (c.PositionVehicleAsmb.X - best.PositionVehicleAsmb.X) * way > 0)) best = c; return best; }
        Part? last = null; PartTree? tree = null;
        foreach (string id in new[] { "CoreCommandC_Prefab_ProbeCoreLargeA", "CoreElectricalA_Prefab_InlineBattery1WBankV1A", "CoreFuelTankA_Prefab_LF1W1HA", "CoreCouplingA_Prefab_Decoupler1WA", "CoreFuelTankA_Prefab_LF1WHalfHA", "CorePropulsionA_Prefab_EngineA5" })
        {
            if (ModLibrary.Get<PartTemplate>(id) is not { } tpl) { Log.Info($"PAYTEST: no part {id}"); continue; }
            var p = new Part(tpl.Id, tpl);
            PartTree own = p.CreateOwnTree();
            own.ReinitializeDerivedValues();
            if (last == null) { last = p; tree = own; continue; }
            Part.Connector? a = End(last, -1), b = End(p, 1);
            Log.Info($"PAYTEST: {id}: {a?.Id} - {b?.Id}: {(a != null && b != null ? a.ConnectAndMerge(b, out _).ToString() : "no connector")}");
            if (p.Tree == tree) last = p;
        }
        tree!.ApplyTankAssignments();
        tree.ReinitializeDerivedValues();
        Log.Info($"PAYTEST: satellite of {tree.Parts.Length} parts saved: {UncompressedVehicleSave.FromRootPart(tree, "KJTEST_PAYLOAD") != null}; sequences {string.Join(",", tree.SequenceList.Sequences.ToArray().Select(q => q.Number))}");
        VehicleSaves.Refresh();
    }

    private static void Info(string what)
    {
        var s = PayloadEditor.State;
        Log.Info($"PAYTEST {what}: shows {PayloadEditor.Shows}, any {s.Any}, {s.Mass.Kg / 1000:0.000} t of {(Program.Editor?.EditingSpace?.Parts is { } tr ? (tr.ComputeInertMassPropertiesAsmb() + tr.ComputePropellantMassPropertiesAsmb()).Props.Mass / 1000 : 0):0.000}, doors {s.DoorsOpen}, scale {ImGuiHelper.InterfaceScale:0.00}, {s.Bill.Usd / 1e6:0.0} M$, size {s.Room?.Height:0.00} x {s.Room?.Width:0.00} x {s.Room?.Depth:0.00} m, points {s.Room?.Points}, left {s.Room?.Left:0.00}, verdict '{s.Verdict}', notes {string.Join(" | ", s.Notes.Select(n => n.text))}; said '{PayloadEditor.Said}'");
    }

    private static void PayloadFly(Vehicle v, double t)
    {
        if (!_payOrbit)
        {
            _payOrbit = true;
            var sv = v.Orbit.StateVectors;
            double r = sv.PositionCci.Length();
            double3 up = sv.PositionCci / r, east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            v.Teleport(Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, east * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor), null, null);
            Log.Info($"PAYTEST: in orbit, bay {PayloadBay.Is(v)}, aboard {PayloadBay.Payload(v)?.Template.Id}, sequences {string.Join(",", v.Parts.SequenceList.Sequences.ToArray().Select(s => s.Number))}, why '{PayloadDeploy.Why(v)}'");
            return;
        }
        if (t < 8) return;
        if (_payViews && _payView < 7) { PayloadViews(); return; }
        if (!_payAsked)
        {
            _payAsked = true;
            var root = PayloadBay.Payload(v);
            Log.Info($"PAYTEST: own engines {v.Parts.Own<EngineController>().Length} of {v.Parts.Modules.Get<EngineController>().Length}, payload {(root == null ? 0 : PayloadBay.MassOf(root).Kg / 1000):0.00} t; start -> {PayloadDeploy.Start(v)}");
            if (_payMission.Length == 0) v.Parts.SequenceList.ActivateNextSequence(v);
            Log.Info($"PAYTEST: the ship's next sequence: payload engines lit {(root == null ? 0 : PayloadBay.All<EngineController>(root).Count(e => e.IsActive))}, all sequences {string.Join(",", v.Parts.SequenceList.Sequences.ToArray().Select(q => q.Number))}, still aboard {PayloadBay.Payload(v) != null}");
        }
        string ph = PayloadDeploy.Status(v);
        if (ph.Split(' ')[0] != _payPhase) { _payPhase = ph.Split(' ')[0]; if (ph.Contains("open") || ph.Contains("goes") || ph.Contains("thrust")) foreach (double az in new[] { 0.0, 1.57, 3.14, 4.71 }) Shot(az, 0.3, 1.5); }
        if (_payOut == null && Universe.CurrentSystem.All.OfType<Vehicle>() is { } all) foreach (Vehicle o in all) if (o != v && PayName.Length > 0 && o.Id.StartsWith(PayName, StringComparison.Ordinal)) _payOut = o;
        if (_payDiag < 2 && t > 8 + 6 + 3 * _payDiag)
        {
            _payDiag++;
            Log.Info($"PAYTEST diag: engine on {VehicleControl.EngineOn(v)}, throttle {VehicleControl.Throttle(v):0.00}, mode {v.FlightComputer.AttitudeMode}, target {v.FlightComputer.AttitudeTrackTarget}, own engines active {v.Parts.Own<EngineController>().ToArray().Count(e => e.IsActive)}, thrusters active {v.Parts.Modules.Get<ThrusterController>().ToArray().Count(e => e.IsActive)} of {v.Parts.Modules.Get<ThrusterController>().Length}, propellant {v.PropellantMass:0} kg");
            if (_payDiag == 2 && v.BodyRates.Length() * 57.3 < 0.5) Log.Info($"PAYTEST: it does not turn: {KsaBridge.ShutdownEngines(v)} engine(s) shut");
        }
        if (Wall - _payLog > 0.5)
        {
            _payLog = Wall;
            string where = "";
            if (_payOut is { IsDisposed: false } p && PayloadBay.NoseOf(v.Parts) is { } nose)
            {
                doubleQuat toBody = v.GetBody2Cci().Inverse(), toNose = doubleQuat.Inverse(nose.Asmb2VehicleAsmb);
                double3 r = ((p.Orbit.StateVectors.PositionCci - v.Orbit.StateVectors.PositionCci).Transform(toBody) - (nose.PositionVehicleAsmb - v.CenterOfMassAsmb)).Transform(toNose);
                double3 dv = (p.Orbit.StateVectors.VelocityCci - v.Orbit.StateVectors.VelocityCci).Transform(toBody).Transform(toNose);
                where = $"; '{p.Id}' at ({r.X:0.00}, {r.Y:0.00}, {r.Z:0.00}) m from the nose, rel v ({dv.X:0.000}, {dv.Y:0.000}, {dv.Z:0.000}), engines {p.Parts.Modules.Get<EngineController>().Length}, sequences {string.Join(",", p.Parts.SequenceList.Sequences.ToArray().Select(s => s.Number))}";
            }
            Log.Info($"PAYTEST t {t:0.0} '{ph}', doors {PayloadBay.DoorsOpen(v)}, rates {v.BodyRates.Length() * 57.3:0.000} deg/s{where}");
        }
        if (!PayloadDeploy.IsRunning(v) && _payAsked && t > 12)
        {
            if (double.IsNaN(_payEnd)) { _payEnd = Wall + 6; Shot(1.57, 0.3, 1.4); }
            if (Wall > _payEnd && !_payWoke)
            {
                // the payload alone: its engine answers again
                _payWoke = true; _payEnd = Wall + 5;
                if (_payOut is { IsDisposed: false } p) { p.Parts.SequenceList.ActivateNextSequence(p); Log.Info($"PAYTEST: '{p.Id}' next sequence: engines lit {p.Parts.Modules.Get<EngineController>().ToArray().Count(e => e.IsActive)}, sequences then {string.Join(",", p.Parts.SequenceList.Sequences.ToArray().Select(q => q.Number))}"); }
            }
            else if (Wall > _payEnd && _payHome) { PayloadHome(v); }
            else if (Wall > _payEnd) Finish("payload sequence over");
        }
    }
    private static int _payShots;
    private static bool _payWoke;
    private static int _payDiag;
    private static bool _payViews, _payHome;
    private static double _payHomeAt = double.NaN, _payWarpAt, _payHomeLog, _payHomeFree = double.NaN;

    /// <summary>"payhome=1": the empty ship is told to come back, as from the control room, and is watched until it hangs in the arms.</summary>
    private static void PayloadHome(Vehicle v)
    {
        var ap = Modules.Autopilots.For(v);
        if (double.IsNaN(_payHomeAt)) { _payHomeAt = Wall; Util.Config.Current.AutoWarpToDeorbit = true; Log.Info($"PAYTEST home: '{Control.CraftOrders.Press(v, false, "land on")}', doors {PayloadBay.DoorsOpen(v)}, {v.TotalMass / 1000:0.0} t, propellant {v.PropellantMass / 1000:0.0} t"); return; }
        // the player's time warp: to the window, and down to the air (LandingModule holds it where the flight is decided)
        var g = ap.Landing.Guidance;
        if (g.Phase == Core.Guidance.LandingPhase.Deorbit && g.DeorbitDrifting && g.DeorbitWindowIn is > 200 and < 1300 || KsaBridge.ActiveEngineCount(v) == 0 && g.Phase != Core.Guidance.LandingPhase.Deorbit && v.Orbit.StateVectors.PositionCci.Length() - KsaBridge.Planet(v.Orbit.Parent).Radius > 160e3)
        { if (Universe.GetSimulationSpeed() is > 0 and < 10 && Wall - _payWarpAt > 10) { _payWarpAt = Wall; Universe.SetSimulationSpeed(10, false); } }
        if (Wall - _payHomeLog > 5)
        {
            _payHomeLog = Wall;
            var st = KsaBridge.Capture(v);
            Log.Info($"PAYTEST home {Wall - _payHomeAt:0} s: alt {(st.Position.Length - KsaBridge.Planet(v.Orbit.Parent).Radius) / 1000:0.00} km, v {st.Velocity.Length:0} m/s, x{Universe.GetSimulationSpeed():0}, {ap.DriverKind}, parts {v.Parts.Parts.Length}, state {string.Join("+", Econ.Fleet.In(v.Id).Select(c => c.Name + " " + c.State))}, '{ap.Driver?.Status}'");
        }
        if (ap.DriverKind != Modules.DriverKind.None) { _payHomeFree = double.NaN; if (Wall - _payHomeAt > 7200) Finish("home: too long"); return; }
        if (double.IsNaN(_payHomeFree)) _payHomeFree = Wall;
        if (Wall - _payHomeFree < 25) return;
        Log.Info("PAYTEST: photo, home");
        Finish($"home: {string.Join("+", Econ.Fleet.In(v.Id).Select(c => c.Name + " " + c.State))}, {v.Parts.Parts.Length} parts");
    }

    private static int _payView;
    private static double _payViewAt;

    /// <summary>"payviews=1": the menus that have the payload in them, photographed one after the other.</summary>
    private static void PayloadViews()
    {
        if (Wall < _payViewAt) return;
        _payViewAt = Wall + 3;
        switch (_payView++)
        {
            case 0: Util.Config.Current.WindowVisible = false; Log.Info("PAYTEST: photo, the flight screen"); break;
            case 1: Util.Config.Current.WindowVisible = true; UI.MainWindow.TestStarship = true; break;
            case 2: UI.MainWindow.TestWhere = true; Log.Info("PAYTEST: photo, the STARSHIP tab"); break;
            case 3: Util.Config.Current.WindowVisible = false; UI.MainWindow.TestStarship = false; Control.Pages.TestTab = "PAYLOAD"; Control.ControlRoom.Enter(); Control.ControlRoom.Go("desk"); _payViewAt = Wall + 8; break;
            case 4: Log.Info($"PAYTEST: photo, the control room {Control.ControlRoom.On} {Control.ControlRoom.WhyNot}"); break;
            case 5: Control.Pages.TestTab = ""; GroundCrew.GroundCam.Close(); break;
            default: break;
        }
    }

    private static double _payFrom;
}
