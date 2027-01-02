using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Automated in-game landing/suspension test (development). With a file "legtest" next to the DLL (optional
/// lines "vehicle=XD1", "save=1212", "alt=300", "lat=..", "lon=..", "land=1"): load the save, spawn the vehicle
/// hovering 'alt' m above flat ground, take control, deploy the legs, fly LAND "below me" (or just drop with
/// land=0), and log the descent, touchdown and suspension at 10 Hz. A file "legtest-exit" quits the game after.
/// Results: KittenJeb.log, lines "LEGTEST".
/// </summary>
internal static partial class LegTest
{
    private enum Stage { Off, WaitWorld, LoadSave, Spawn, Fly, Done }

    private static Stage _stage = Stage.Off;
    private static double _t0, _stageAt;
    private static string _vehicleName = "XD1", _save = "";
    private static bool _starter, _starterDone;
    private static bool _photo, _crateCmd, _opTest;
    private static int _opStep;
    private static double _opAt, _opLog;
    private static string _partId = "";          // part=<template id>: spawn that single part and photograph it
    private static double _alt = 300, _lat = 28.6130, _lon = -80.6100;
    private static bool _land = true;
    private static string _bodyName = "";
    private static bool _addLegs;
    private static double _fill = -1;
    private static bool _batteryFull;
    private static double _batteryAt;
    private static double _batterySet = -1;      // batteryset=0.5: the batteries set to that fraction once, then left to run (user 12-14)
    private static bool _batterySetDone;
    private static bool _sunlit;
    private static bool _latLonGiven;
    // orbit=<km>: put in a circular orbit that km up, its plane over the site, a quarter turn before it; LAND then aims at
    // lat/lon from orbit (deorbit burn, coast, landing) - the HLS from low lunar orbit (user 10-28)
    private static double _orbitKm = double.NaN;
    private static bool _orbitPlaced;      // lat=/lon= given: sunlit=1 no longer moves the site (10-28: Malapert went to 1.5 S 31 E)
    private static bool _legsOut;
    private static bool _flatSite;
    // zone=1: the HLS landing zone (HlsSite.FindZone, as LAND picks it in orbit) chosen BEFORE the drop and the vehicle
    // released over it - a still drop cannot divert 100 m on 4 deg of tilt (10-26: touched down 99 m off the zone)
    private static bool _zone;
    // landhold=N: the test stays N s after the landing (the HLS solar arrays take 120 s), with photos on the way
    private static double _landHold = 30;
    // crew=1: a free kitten from the roster put aboard; eva=N: N s after the landing it goes out through the vehicle's
    // EVADoor (the STARSHIP tab's EVA button) and where it ends up is logged for 15 s (the HLS airlock, 10-26)
    private static bool _crew, _crewDone, _evaDone;
    private static string? _saveCraft;
    private static int _crewCount;
    // elev=1 (with crew=N): the HLS crew elevator end to end after the landing - deploy, EVA inside the airlock onto the
    // cage, down to the ground, kittens off and back on, up, boarding, stow (tools/hls/elevator.py, HlsElevator.cs)
    private static bool _elevTest;
    // manual=1: the test only lands; then the pilot has it - no time limit, no screenshots, it never finishes by itself
    // (user 10-26: the test closed the game under them after 300 s)
    private static bool _manual;
    // film=1: manual, and the flight filmed - HUD off, warps and KittenToolCam's shots by the stage (Film.cs, user 10-29)
    private static bool _film;
    private static int _elevStep;
    private static double _elevAt = double.NaN, _elevLog;
    private static double _evaAt = double.NaN, _evaStart = double.NaN;

    // lunar maria (the Apollo sites and big basins): flat, lit candidates for the HLS landing tests
    private static readonly (string name, double lat, double lon)[] LunarFlats =
    {
        ("Apollo 11, Mare Tranquillitatis", 0.674, 23.473), ("Apollo 12, Oceanus Procellarum", -3.012, -23.422),
        ("Apollo 15, Hadley plain", 26.132, 3.634), ("Apollo 17, Taurus-Littrow", 20.191, 30.772),
        ("Mare Imbrium", 32.8, -15.6), ("Mare Serenitatis", 28.0, 17.5), ("Mare Crisium", 17.0, 59.1),
    };
    private static PropTransfer.Job? _fillJob;
    private static bool _plan, _drag, _tanks, _stacks, _ascent;
    // shipcatch=1: tower (tower=KJTEST_TOWER) on the ground at lat/lon, then the ship (vehicle=KJTEST_SHIP) released 'alt' m up,
    // offn/offe metres north/east of it, flown by LAND to the tower catch (tools/make_catch_test_vehicles.py makes both)
    private static bool _shipCatch;
    // replay=t,rx,ry,rz,vrx,vry,vrz,qw,qx,qy,qz,wx,wy,wz (tools/replay/make_replay.py, a flight-recorder row): with
    // shipcatch=1 the ship is put back in that state - turned with the planet to now, so over the same ground point, with
    // the same surface velocity, attitude and body rates - and LAND flies it from there to the tower
    private static double[]? _replay;
    private static double _dropSpeed;
    // boosterfirst=KJTEST_BOOSTER (balt, boffn): before the ship, a booster dropped onto the same tower, caught, then
    // recovered (Vehicle.Recover, the pilot's button) - the tower's state in a real flight when the ship comes back
    private static string? _bfName;
    private static double _bfAlt = 3000, _bfOffN = 60, _bfAt = double.NaN;
    private static int _bfStage;
    private static Vehicle? _bfVeh;
    private static string _towerName = "KJTEST_TOWER";
    private static double _offN = 300, _offE = 0, _offOut = double.NaN, _offAcr = 0, _towerAt = double.NaN, _lastCatchLog, _ignAt = double.NaN;
    private static Vehicle? _tower;
    private static bool _towerFace;
    private static Core.Math.Vec3 _prevAxis;
    private static double _prevAxisT = double.NaN, _wobbleSum, _wobbleN, _errMax;
    private static double _lastDragLog;
    private static Vehicle? _veh;
    private static double _lastLog, _lastRadar = double.NaN, _lastRadarT, _landedAt = double.NaN;
    private static bool _checked, _loadRequested, _spawnRequested, _engaged;
    private static int _parts0;

    private static double Wall => Environment.TickCount64 / 1000.0;

    public static void Update()
    {
        try
        {
            if (!_checked)
            {
                _checked = true;
                string dir = Path.GetDirectoryName(typeof(LegTest).Assembly.Location) ?? ".";
                string f = Path.Combine(dir, "legtest");
                if (!File.Exists(f)) return;
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                foreach (string line in File.ReadAllLines(f))
                {
                    var kv = line.Split('=', 2);
                    if (kv.Length != 2) continue;
                    string k = kv[0].Trim().ToLowerInvariant(), v = kv[1].Trim();
                    if (k == "vehicle") _vehicleName = v;
                    else if (k == "part") { _partId = v; _vehicleName = v; }
                    else if (k == "photo") _photo = v != "0";   // the part photo session on a saved vehicle (vehicle=...)
                    else if (k == "asm") _asm = v;
                    else if (k == "asmname") { _asmName = v; _vehicleName = v; }
                    else if (k == "save") _save = v;
                    else if (k == "alt") _alt = double.Parse(v, inv);
                    else if (k == "lat") { _lat = double.Parse(v, inv); _latLonGiven = true; }
                    else if (k == "lon") { _lon = double.Parse(v, inv); _latLonGiven = true; }
                    else if (k == "land") _land = v != "0";
                    else if (k == "body") _bodyName = v;            // spawn over another body (body=Luna)
                    else if (k == "addlegs") _addLegs = v != "0";   // the HLS V3 landing legs added to the vehicle's tank
                    else if (k == "fill") _fill = double.Parse(v, inv);  // tanks set to this fraction before LAND
                    else if (k == "sunlit") _sunlit = v != "0";
                    else if (k == "legsout") _legsOut = v != "0";       // addlegs: legs spawned already deployed
                    else if (k == "zone") _zone = v != "0";
                    else if (k == "landhold") _landHold = double.Parse(v, inv);
                    else if (k == "landwarp") _landWarp = double.Parse(v, inv);   // time warp while landed (25 s after, to 10 s before the end)
                    else if (k == "crew") { _crewCount = int.Parse(v, inv); _crew = _crewCount > 0; }
                    else if (k == "eva") _evaAt = double.Parse(v, inv);
                    else if (k == "savecraft") _saveCraft = v;
                    else if (k == "elev") _elevTest = v != "0";
                    else if (k == "ropes") Config.Current.Starship.HlsElevatorRopes = v != "0";
                    else if (k == "orbit") _orbitKm = double.Parse(v, inv);   // the cage on real ropes (HlsRope)
                    else if (k == "manual") _manual = v != "0";
                    else if (k == "suits") { _suits = v != "0"; _suitLamps = v == "2"; }
                    else if (k == "shiporbit") { _soKm = double.Parse(v, inv); _manual = true; }   // the ship in orbit over Starbase, the user flies it home (LegTestOrbit)
                    else if (k == "shipt") _soTonnes = double.Parse(v, inv);
                    else if (k == "battery") _batteryFull = v != "0";     // the vehicle's batteries kept full all the test (user 12-14)
                    else if (k == "batteryset") { _batterySet = double.Parse(v, inv); _batterySetDone = false; }
                    else if (k == "starter") _starter = v != "0";
                    else if (k == "trailer") { Trailer.Arm(v); _manual = true; }   // the release video, filmed by itself (Trailer.cs, user 12-18)
                    else if (k == "trrow") Trailer.ShipRow = v.Split(',').Select(x => double.Parse(x, inv)).ToArray();
                    else if (k == "trship") Trailer.ShipCraft = v;
                    else if (k == "trlag") Trailer.ShipLag = double.Parse(v, inv);
                    else if (k == "trdrop") Trailer.DropAlt = double.Parse(v, inv);
                    else if (k == "trout") Trailer.DropOut = double.Parse(v, inv);
                    else if (k == "trailerpre") Trailer.PreRoll = double.Parse(v, inv);
                    else if (k == "film") { _film = v != "0"; _manual |= _film; }   // the landing filmed (Film.cs)
                    else if (k == "flatsite") _flatSite = v != "0";     // over the flattest sunlit lunar mare site (HlsSite)        // over the body's day side (30 deg from the subsolar point)
                    else if (k == "dp1") _dp1 = double.Parse(v, inv);
                    else if (k == "outer") _outerOff = v == "0";
                    else if (k == "dp2") _dp2 = double.Parse(v, inv);
                    else if (k == "plan") _plan = v != "0";
                    else if (k == "drag") _drag = v != "0";
                    else if (k == "tanks") _tanks = v != "0";
                    else if (k == "stacks") _stacks = v != "0";
                    else if (k == "ascent") _ascent = v != "0";
                    else if (k == "padhold") _padHold = v != "0";
                    else if (k == "padlaunch") { _padLaunch = v != "0"; _padOrbit = v == "2"; }
                    else if (k == "hsshots") _hsShots = v != "0";   // padlaunch=2: photos of the booster's dome after hot staging (KittenPlasma marks)
                    else if (k == "padcam") _padCam = v != "0";    // padlaunch=1: the camera stays on the pad (the tower) after the liftoff
                    else if (k == "padsecs") _padSecs = double.Parse(v, inv);   // padlaunch=1: seconds flown after liftoff
                    else if (k == "padwarp") { _padWarp = v != "0"; _pwClean = v == "2"; }
                    else if (k == "padplan") _padPlan = v != "0";
                    else if (k == "nowater") PadLaunch.NoWater = v != "0";
                    else if (k == "padhold") PadLaunch.HoldSeconds = double.Parse(v, inv);
                    else if (k == "plumefx") Util.Config.Current.Starship.PlumeGroundFx = v != "0";
                    else if (k == "kprof" && v != "0" && Patches.Instance != null) KsaProfiler.Start(Patches.Instance);
                    else if (k == "shipcatch") _shipCatch = v != "0";
                    else if (k == "boosterfirst") _bfName = v;
                    else if (k == "balt") _bfAlt = double.Parse(v, inv);
                    else if (k == "boffn") _bfOffN = double.Parse(v, inv);
                    else if (k == "dropspeed") _dropSpeed = double.Parse(v, inv);   // shipcatch: released already falling at this speed (m/s)
                    else if (k == "replay") _replay = v.Split(',').Select(x => double.Parse(x, inv)).ToArray();
                    else if (k == "payload") _payLoads = v.Split(';');   // the Starship V3 Cargo: its builder, then a release in orbit (LegTestPayload)
                    else if (k == "payviews") _payViews = v != "0";
                    else if (k == "payhome") _payHome = v != "0";
                    else if (k == "paymission") _payMission = v;      // the ship V3 Cargo with this payload set up through MISSIONS on Pad A; with padlaunch=2 flown to orbit
                    else if (k == "starlink") _starlink = v != "0";
                    else if (k == "slservice") { _slService = v != "0"; if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out double sv) && sv > 1) _slsShellAlt = sv; }
                    else if (k == "slincl") _slsIncl = double.Parse(v, inv);
                    else if (k == "slwarp") _slsReleaseWarp = double.Parse(v, inv);
                    else if (k == "slprof") _slsProf = v != "0";
                    else if (k == "slclean") _slsClean = v != "0";
                    else if (k == "slplan") _slPlan = v != "0";
                    else if (k == "scprof") _scProfAt = int.Parse(v, inv);
                    else if (k == "scwarp") _scWarp = double.Parse(v, inv);
                    else if (k == "slvirt") { _slVirt = true; _vtCount = int.Parse(v, inv); }
                    else if (k == "slorbit") _slOrbitOnly = v != "0";   // the ship on a circular orbit, then the user plays (12-13)
                    else if (k == "slhold") { _vtHold = v == "1" || v == "2"; _vtHoldDirect = v == "2"; }
                    else if (k == "slholdfly") _vtHoldFly = v;
                    else if (k == "slcam") { _slVirt = true; _vtCount = int.Parse(v, inv); _vtCam = true; }
                    else if (k == "slsso") { _slVirt = true; _vtCount = int.Parse(v, inv); _vtSso = true; }
                    else if (k == "slsave") { _slVirt = true; _vtCount = int.Parse(v, inv); _vtSave = true; }
                    else if (k == "antbatch") { _antPerf = true; _apBatch = true; ApCounts = System.Linq.Enumerable.Range(1, 10).Select(i => i * 100).ToArray(); }
                    else if (k == "antvirt") VirtualAnts.Enabled = v != "0";
                    else if (k == "cargotest") _cargoTest = v != "0";
                    else if (k == "ctreload") _ctReload = v != "0";
                    else if (k == "ctsweep") _ctSweep = v != "0";
                    else if (k == "ctwarp") _ctWarp = double.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
                    else if (k == "antspawn") { _antPerf = true; _apHold = true; ApCounts = new[] { int.Parse(v) }; }   // N units and nothing else, for the user to play; an ANTPERF line every 10 s
                    else if (k == "antperf") { _antPerf = v != "0"; if (int.TryParse(v, out int au) && au > 1) ApCounts = new[] { au }; }
                    else if (k == "slscale") { _slScale = v != "0"; if (int.TryParse(v, out int sb) && sb > 1) _scBatch = sb; }
                    else if (k == "elevprof") HlsWarpDiag.Armed = v != "0";   // profile once the cage stands on the ground
                    else if (k == "trip") { _tripTest = v != "0"; _tripPlane = v == "1"; }   // the HLS's trip to the Moon starts by itself (HlsTrip)
                    else if (k == "warpramp") { _warpRamp = v != "0"; _wrFromMoon = v == "2"; }   // fps at each warp step, parked in orbit (warp lag, user 11-02)
                    else if (k == "slperf") { _slPerf = v != "0"; if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out double sw) && sw > 1) _slWarp = sw; }
                    else if (k == "satctl") _satctl = v != "0";
                    else if (k == "reach") _reach = v != "0";
                    else if (k == "bay") { _bay = v != "0"; if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out double bt) && bt < 1) _bayTol = bt; }
                    else if (k == "hallburn") { _hallBurn = v != "0"; if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out double hw) && hw > 1) _hbWarp = hw; }
                    else if (k == "shots") _shotList = v.Split(';').Select(x => x.Split(',').Select(y => double.Parse(y, inv)).ToArray()).ToArray();
                    else if (k == "animhold") _animHold = double.Parse(v, inv);
                    else if (k == "optest") _opTest = v == "1";
                    else if (k == "padfx") _padFx = v.Split(',', StringSplitOptions.RemoveEmptyEntries);
                    else if (k == "slgap") Util.Config.Current.Starship.StarlinkPairGap = double.Parse(v, inv);
                    else if (k == "slint") Util.Config.Current.Starship.StarlinkPairInterval = double.Parse(v, inv);
                    else if (k == "tower") _towerName = v;
                    else if (k == "offn") _offN = double.Parse(v, inv);
                    else if (k == "offout") _offOut = double.Parse(v, inv);   // m out along the arms (overrides offn/offe)
                    else if (k == "offacr") _offAcr = double.Parse(v, inv);
                    else if (k == "letgo") _letGo = v != "0";
                    else if (k == "armopen") _armOpen = v != "0";
                    else if (k == "second") StarbaseTowers.NextStack = v;          // padlaunch=1: another whole stack on the other Starbase pad
                    else if (k == "armgap") { _armGap = v != "0"; _armGapMode = int.Parse(v, inv); }
                    else if (k == "bellyflat") _bellyFlat = v != "0";
                    else if (k == "towerface") _towerFace = v != "0";
                    // cfg.<Starship option>=value: this test only (legtest.sh restores config.json afterwards)
                    else if (DockOption(k, v, inv)) { }
                    else if (k.StartsWith("cfg.", StringComparison.Ordinal))
                    {
                        var pi = typeof(StarshipSettings).GetProperty(k.Substring(4), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
                        if (pi != null)
                        {
                            object val = pi.PropertyType == typeof(bool) ? v != "0" && v != "false"
                                : pi.PropertyType == typeof(int) ? int.Parse(v, inv) : double.Parse(v, inv);
                            pi.SetValue(Config.Current.Starship, val);
                            Log.Info($"LEGTEST: Starship.{pi.Name} = {val} for this test");
                        }
                        else Log.Warn($"LEGTEST: no Starship option '{k.Substring(4)}'");
                    }
                    else if (k == "offe") _offE = double.Parse(v, inv);
                    else if (k == "gimbal") Util.Config.Current.Gimbal.SmoothActuators = v != "0";
                    else if (k == "mode") Util.Config.Current.Ascent.Mode = (Core.Guidance.AscentMode)int.Parse(v);
                }
                _stage = Stage.WaitWorld;
                _t0 = _stageAt = Wall;
                Log.Info($"LEGTEST: start (vehicle {_vehicleName}, alt {_alt} m, land {_land})");
            }
            if (_cargoTest) CargoTestTick();
            if (_stage == Stage.Off || _stage == Stage.Done) return;
            double t = Wall - _stageAt;
            if (!Holding && !_manual && Wall - _t0 > (_warpRamp || _shipCatch || _starlink || _payLoads != null || _payMission.Length > 0 && !_padOrbit || _dock || RdvLaunchActive ? (_replay != null || _rdv || RdvLaunchActive ? 9500 : 900) : _padLaunch && !_padOrbit && _padSecs > 25 ? _padSecs + 400 : _slService || _slScale || _slVirt || _padOrbit ? _payHome ? 9500 : 4800 : _slPerf ? 1500 : 300)) { Finish("timeout"); return; }
            RenderFrame();

            switch (_stage)
            {
                case Stage.WaitWorld:
                    if (Program.ControlledVehicle != null && t > 5 && !_suits) Next(Stage.Spawn, "world ready");
                    else if (t > 15) Next(Stage.LoadSave, "no world after 15 s: loading a save");
                    break;
                case Stage.LoadSave:
                    if (_loadRequested && t > 4 && Universe.CurrentSystem != null) { Next(Stage.Spawn, "save loaded"); break; }
                    if (t > 0.1 && !_loadRequested)
                    {
                        _loadRequested = true;
                        string save = _save;
                        if (string.IsNullOrEmpty(save))
                        {
                            string saves = Path.Combine(KSA.Constants.DocumentsFolderPath, "saves");
                            save = Directory.Exists(saves) ? Directory.GetDirectories(saves).Select(Path.GetFileName).FirstOrDefault() ?? "" : "";
                        }
                        Log.Info($"LEGTEST: load '{save}'");
                        GameSaves.LoadSaveGame(save);
                    }
                    if (t > 60) Finish("save did not load");
                    break;
                case Stage.Spawn:
                    if (t < 2) break;
                    if (_suits) { SuitsTick(t); break; }
                    if (MakeCrafts()) break;
                    if (_payLoads != null && !_payBuilt) { PayloadBuild(t); break; }
                    if (_payMission.Length > 0) { PayloadMission(); break; }
                    if (!double.IsNaN(_soKm)) { ShipOrbitTick(t); break; }
                    if (_shipCatch) { ShipCatchSpawn(t); break; }
                    if (!_spawnRequested) { _spawnRequested = true; Spawn(); }
                    _veh = Find();
                    if (_veh == null) { if (t > 30) Finish("vehicle did not spawn"); break; }
                    AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _veh.Id });
                    _parts0 = _veh.Parts.Count;
                    RemoveStockRockets(_veh);
                    Next(Stage.Fly, $"'{_veh.Id}' spawned, {_parts0} parts");
                    break;
                case Stage.Fly:
                    var v = _veh!;
                    // starter=1 (user 11-20): a new colony from the first cargo ship only - the supply container and the machines beside the crate
                    if (_starter && !_starterDone && t > 6)
                    {
                        _starterDone = true;
                        if (Base.BaseWorld.Sites.Count > 0) Log.Info($"LEGTEST starter: the world already has {Base.BaseWorld.Sites.Count} site(s): no starter cargo");
                        else Log.Info("LEGTEST starter: " + Base.ColonyKit.Land());
                    }
                    if (Holding) { HoldWatch(); break; }
                    if (_vtSave && _vtStage >= 10) { SlSaveCheck(); break; }
                    if (_vtCam && _vtStage >= 20) { SlCamCheck(); break; }     // after the load the test vehicle is a new one     // slhold: the user plays, nothing more from the test
                    if (RdvLaunchActive) { RdvLaunchFly(v, t); break; }
                    if (_dock) { if (v.IsDisposed) DockAfterMerge(); else DockFly(v, t); break; }
                    if (v.IsDisposed) { Finish("vehicle destroyed"); break; }
                    if (_shipCatch) { ShipCatchFly(v, t); break; }
                    if (_payLoads != null) { PayloadFly(v, t); break; }
                    if (_starlink) { StarlinkFly(v, t); break; }
                    if (_warpRamp) { WarpRampFly(v, t); break; }
                    if (_slPerf) { SlPerfFly(v, t); break; }
                    if (_slOrbitOnly) { SlOrbitOnly(v); break; }
                    if (_slService) { SlServiceFly(v, t); break; }
                    if (_slScale) { SlScaleFly(v, t); break; }
                    if (_antPerf) { AntPerfFly(v); break; }
                    if (_slVirt) { SlVirtFly(v, t); break; }
                    if (_satctl) { SatCtlFly(v, t); break; }
                    if (_reach) { ReachFly(v, t); break; }
                    if (_bay) { BayProfile(v); Finish("bay done"); break; }
                    if (_hallBurn) { HallBurnFly(v, t); break; }
                    if (_padFx != null) { PadFxFly(v, t); break; }
                    if (_partId.Length > 0 || _asm != null || _photo)
                    {
                        // part photo session: rest pose, then every animation clip of the part at its end
                        if (_shots == 0 && t > 4) { LogSubparts(v); Shot(0.6, 1.2, _dp1); }
                        if (_shots == 1 && t > 5.5) Shot(2.4, 0.9, _dp1);
                        if (_shots == 2 && t > 7) Shot(-1.2, 1.45, _dp1);
                        if (_shots == 3 && t > 8.5) Shot(0.6, 0.6, _dp2);
                        if (_shots == 4 && t > 9 && !_crateCmd && OptimusCrate.Is(v))
                        {
                            // the Optimus crate: its own sequences (doors and ramps, tower and panels), not keyframe clips
                            _crateCmd = true;
                            Log.Info($"LEGTEST crate: doors {OptimusCrate.SetDoors(v, true)}, tower {OptimusCrate.SetTower(v, true)}");
                        }
                        if (_shots == 4 && t > 9) DriveAll(v, 1f);
                        if (_opTest && OptimusCrate.Is(v)) OptimusTest(v, t);
                        // long deploys (the Starlink's arrays: 60 s): one shot halfway, then the end from three sides
                        if (_shots == 4 && t > 9 + _animHold * 0.45) Shot(0.6, 0.9, _dp2);
                        if (_shots == 5 && t > 11 + _animHold) { LogSubparts(v); Shot(0.6, 1.2, _dp2); }
                        if (_shots == 6 && t > 12.5 + _animHold) Shot(2.4, 0.5, _dp2);
                        if (_shots == 7 && t > 14 + _animHold) Shot(-1.2, 1.45, _dp2);
                        if (_shots == 8 && t > 15.5 + _animHold) Shot(1.57, 0.05, _dp1);
                        if (_shots == 9 && t > 17 + _animHold) Finish("part photographed");
                        break;
                    }
                    if (_padLaunch) { PadLaunchFly(v, t); break; }
                    if (_payMission.Length > 0) { PayloadFly(v, t - _payFrom); break; }
                    if (_padWarp) { PadWarpFly(v, t); break; }
                    if (_padPlan) { PadPlanFly(v, t); break; }
                    if (_ascent)
                    {
                        var apA = Autopilots.For(v);
                        if (!_engaged && t > 1.0)
                        {
                            _engaged = true;
                            // (the ascent stages the first sequence itself: staging here too fired the next one at once - the
                            // engines only count as lit a frame later - and an HLS stack separated on the pad, 10-24)
                            Log.Info($"LEGTEST: ASCENT engage -> {apA.Engage(DriverKind.Ascent)} (mode {Util.Config.Current.Ascent.Mode}, smooth gimbal {Util.Config.Current.Gimbal.SmoothActuators})");
                        }
                        if (_engaged && Wall - _lastLog >= 0.5)
                        {
                            _lastLog = Wall;
                            var st = KsaBridge.Capture(v);
                            var fr = Core.Math.LocalFrame.At(st.Position);
                            double rate = 0;
                            if (!double.IsNaN(_prevAxisT) && KsaBridge.Now > _prevAxisT)
                                rate = Core.Math.Vec3.Angle(_prevAxis, st.ThrustAxis) / (KsaBridge.Now - _prevAxisT) * 57.2958;
                            _prevAxis = st.ThrustAxis;
                            _prevAxisT = KsaBridge.Now;
                            var d = apA.Ascent.Guidance.Diag;
                            double pitchNow = fr.PitchDeg(st.ThrustAxis), hdgNow = fr.HeadingDeg(st.ThrustAxis);
                            double err = System.Math.Abs(pitchNow - d.PitchCommand);
                            if (t > 20) { _wobbleSum += rate; _wobbleN++; _errMax = System.Math.Max(_errMax, err); }
                            Log.Info($"ASCTEST t {t:0.0} alt {st.Position.Length - KsaBridge.Planet(v.Orbit.Parent).Radius:0} pitch {pitchNow:0.0} (cmd {d.PitchCommand:0.0}) hdg {hdgNow:0.0} rate {rate:0.00} deg/s | {apA.Ascent.Guidance.Phase} {d.Status}");
                        }
                        if (t > 110 || (apA.DriverKind != DriverKind.Ascent && _engaged && t > 5))
                        {
                            Log.Info($"ASCTEST summary: mean attitude rate {(_wobbleN > 0 ? _wobbleSum / _wobbleN : 0):0.00} deg/s, max pitch error {_errMax:0.0} deg");
                            Finish("ascent done");
                        }
                        break;
                    }
                    if (_stacks)
                    {
                        if (t < 2) break;
                        Finish("stacks done");
                        break;
                    }
                    if (_tanks)
                    {
                        // what the VAB does when an engine is attached: unassigned tanks get the mix of the engines
                        // that can reach them through BulkFluid connectors
                        if (t < 2) break;
                        try
                        {
                            PartTree tree = v.Parts;
                            var tanks = tree.Modules.Get<Tank>();
                            int n = tanks.Length;
                            var before = new string[n];
                            for (int i = 0; i < n; i++) before[i] = tanks[i].AssignedMix?.Name ?? "-";
                            for (int i = 0; i < n; i++) tanks[i].Assign(null, isManual: false);
                            HarmonyLib.AccessTools.Method(typeof(PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
                            tree.ReconfigureTanks();
                            HarmonyLib.AccessTools.Method(typeof(PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
                            int empty = 0;
                            tanks = tree.Modules.Get<Tank>();
                            for (int i = 0; i < tanks.Length; i++)
                            {
                                string after = tanks[i].AssignedMix?.Name ?? "-";
                                if (after == "-") empty++;
                                Log.Info($"TANKTEST {tanks[i].Parent.FullPart.Template.Id}: before {(i < n ? before[i] : "?")} -> auto {after}");
                            }
                            Log.Info($"TANKTEST {tanks.Length} tanks, {empty} left without propellant after auto-assignment");
                        }
                        catch (Exception ex)
                        {
                            Log.Error("TANKTEST failed", ex);
                        }
                        Finish("tanks done");
                        break;
                    }
                    if (_drag)
                    {
                        // free fall: measured drag deceleration vs KSA's formula (bounding-box CdA + 0.1 x surface)
                        if (t > 3 && Wall - _lastDragLog > 0.5)
                        {
                            _lastDragLog = Wall;
                            var st = KsaBridge.Capture(v);
                            var planet = KsaBridge.Planet(v.Orbit.Parent);
                            var vRel = st.Velocity - planet.SurfaceVelocity(st.Position);
                            double rho = v.PhysicsEnvironment.AtmosphericDensity;
                            double q = 0.5 * rho * vRel.LengthSquared;
                            double along = st.MeasuredAccel.IsFinite && vRel.Length > 1 ? -Core.Math.Vec3.Dot(st.MeasuredAccel, vRel.Normalized()) : double.NaN;
                            double cdaBox = 0;
                            try { cdaBox = v.Props.AerodynamicCdABody.ComputeCdA((-double3.UnitX).Transform(v.Helm2Body)); } catch { }
                            Log.Info($"DRAGTEST t {t:0.0} alt {v.GetRadarAltitude():0} m v {vRel.Length:0.0} m/s q {q:0} Pa: measured {along:0.000} m/s2 -> CdA {along * st.Mass / System.Math.Max(q, 1e-3):0.0} m2 | prior {st.BallisticPrior * st.Mass:0.0} m2 (box {cdaBox:0.0} + 0.1 surf {0.1 * v.Props.TotalSurfaceArea:0.0}), mass {st.Mass / 1000:0.0} t");
                        }
                        if (t > 25 || v.GetRadarAltitude() < 300) Finish("drag done");
                        break;
                    }
                    if (_plan)
                    {
                        if (t < 4) break;
                        try
                        {
                            try { AeroCubes.Analyze(v, m => Log.Info(m)); } catch (Exception ex) { Log.Error("AERO analysis failed", ex); }
                            var stages = AscentPlan.BuildStages(v);
                            foreach (var st in stages)
                                Log.Info($"PLANTEST stage {st.Name}: wet {st.WetMass / 1000:0.0} t, burn {st.BurnMass / 1000:0.0} t, thrust SL {st.ThrustSeaLevel / 1000:0} / vac {st.ThrustVacuum / 1000:0} kN, flow {st.MassFlow:0.0} kg/s, ve {st.ExhaustVelocity:0}, dv {st.DeltaVVacuum:0}, CdA {st.DragArea:0.00}");
                            var planet = KsaBridge.Planet(v.Orbit.Parent);
                            var pos = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
                            var cfg = Util.Config.Current.Ascent.Clone();
                            var r = Core.Guidance.AscentPlanner.Simulate(planet, pos, cfg, stages, 0, cfg.PlanMargin);
                            Log.Info($"PLANTEST result (target {cfg.TargetAltitude / 1000:0} km, inc {cfg.TargetInclination}): {r.Summary()}; MECO {r.MecoAltitude / 1000:0} km {r.MecoHorizontalSpeed:0} m/s");
                            var (res, best) = Core.Guidance.AscentPlanner.MaxBoosterReserve(planet, pos, cfg, stages, cfg.PlanMargin);
                            Log.Info($"PLANTEST max reserve {res * 100:0.0}%: {best.Summary()}; booster {best.BoosterPropellant / 1000:0.0} t = {best.BoosterDeltaV:0} m/s (RTLS ~{best.RtlsDeltaVNeeded:0})");
                        }
                        catch (Exception ex)
                        {
                            Log.Error("PLANTEST failed", ex);
                        }
                        Finish("plan done");
                        break;
                    }
                    if (!double.IsNaN(_orbitKm) && !_orbitPlaced && t > 0.2) { _orbitPlaced = true; PlaceInOrbit(v); }
                    // the HLS lands with its own sequence: LAND deploys the legs (not this test at the start)
                    if (t > 0.3 && t < 1 && !_addLegs) LandingLegs.Deploy(v);
                    if (_batteryFull && t > 0.5 && t - _batteryAt > 5) { _batteryAt = t; HlsPower.FillBattery(v); }
                    // after the crew boarding's own fill (t > 0.5)
                    if (_batterySet >= 0 && !_batterySetDone && t > 2.0)
                    {
                        _batterySetDone = true;
                        HlsPower.FillBattery(v, _batterySet);
                        Log.Info($"LEGTEST: batteries set to {_batterySet * 100:0}%");
                    }
                    if (_fill >= 0 && _fillJob == null && t > 0.3)
                    {
                        _fillJob = PropTransfer.Fill(v, v.Parts.Modules.Get<Tank>().ToArray(), _fill, 1e7);
                        Log.Info($"LEGTEST: tanks to {_fill * 100:0}%");
                    }
                    if (_crew && !_crewDone && t > 0.5)
                    {
                        _crewDone = true;
                        if (StarshipControl.IsHls(v)) HlsPower.FillBattery(v);
                        int seated = 0;
                        foreach (var kit in Universe.KittenRoster.Kittens)
                        {
                            if (seated >= _crewCount) break;
                            if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
                            bool ok = v.AddCrewToFirstAvailableSeat(kit.NameHash) == CrewSeatResult.Seated;
                            if (ok) { kit.StartMission(v.Id); seated++; }
                            Log.Info($"LEGTEST crew: {kit.Name} aboard -> {ok} ({v.Parts.Modules.Get<IVASeat>().Length} seats)");
                        }
                    }
                    if (_tripTest && t > 5 && (_fill < 0 || (_fillJob?.Done ?? false)))
                    {
                        _tripTest = false;
                        string tripWhy = HlsTrip.Start(v);
                        Log.Info($"LEGTEST trip -> {(tripWhy.Length == 0 ? "started" : tripWhy)}");
                    }
                    if (_land && !_engaged && t > 1.0 && (_fill < 0 || (_fillJob?.Done ?? false)))
                    {
                        _engaged = true;
                        var ap = Autopilots.For(v);
                        if (_orbitPlaced)
                        {
                            ap.Landing.TargetMode = LandingTargetMode.Coordinates;
                            ap.Landing.TargetLat = _lat;
                            ap.Landing.TargetLon = _lon;
                        }
                        else ap.Landing.TargetMode = LandingTargetMode.BelowVehicle;
                        Log.Info($"LEGTEST: LAND engage -> {ap.Engage(DriverKind.Landing)} ({ap.Landing.Status})");
                        if (_film) Film.Arm();
                    }
                    if (Wall - _lastLog >= 0.1) { _lastLog = Wall; Sample(v, t); }
                    if (!_burnShot && Autopilots.TryGet(v, out var ab) && ab?.Landing.Guidance?.Phase == Core.Guidance.LandingPhase.LandingBurn)
                    {
                        if (double.IsNaN(_burnAt)) _burnAt = Wall;
                        if (_outerOff && Wall - _burnAt > 1.5 && !_outerDone) { _outerDone = true; Log.Info($"LEGTEST: outer ring off -> {KsaBridge.SetOuterEngines(v, false)} controllers"); }
                        if (Wall - _burnAt > 3) { _burnShot = true; if (!_manual) { Shot(0.8, -0.35, 2.0); _shots--; } }
                    }
                    bool landed = Autopilots.TryGet(v, out var a2) && a2 != null && a2.Landing.Guidance?.Phase == Core.Guidance.LandingPhase.Landed;
                    if ((landed || (!_land && t > 20)) && double.IsNaN(_landedAt)) _landedAt = Wall;
                    if (!double.IsNaN(_landedAt))
                    {
                        double since = Wall - _landedAt;
                        if (_manual) break;
                        if (since > 12 && _shots == 0) Shot(0.6, 0.06, _dp1);
                        if (since > 15 && _shots == 1) Shot(2.2, 0.03, _dp2);
                        if (since > 18 && _shots == 2) Shot(3.8, 0.10, _dp1);
                        if (_landHold > 30)
                        {
                            if (since > 75 && _shots == 3) Shot(0.6, 0.15, _dp2);
                            if (since > _landHold - 9 && _shots == 4) Shot(0.6, 0.10, _dp2);
                            if (since > _landHold - 6 && _shots == 5) Shot(2.2, 0.20, _dp2);
                            if (since > _landHold - 3 && _shots == 6) Shot(3.8, 0.10, _dp2);
                        }
                        if (!double.IsNaN(_evaAt) && !_evaDone && since > _evaAt)
                        {
                            _evaDone = true;
                            _evaStart = Wall;
                            IVASeat? seat = v.GetFirstOccupiedSeat();
                            Log.Info($"LEGTEST eva: seat {(seat == null ? "none" : seat.TemplateId)}, doors {v.Parts.EVADoors.Modules.Length} -> {(seat != null && (EVADoor.PerformEvaForSeat(v, seat) == EvaRequest.Queued))}");
                        }
                        if (!double.IsNaN(_evaStart) && Wall - _evaStart < 15 && Wall - _lastLog < 0.12 && Program.ControlledVehicle is KittenEva kev)
                        {
                            double3 rel = (kev.Orbit.StateVectors.PositionCci - v.Orbit.StateVectors.PositionCci).Transform(v.GetAsmb2Cci().Inverse());
                            Log.Info(FormattableString.Invariant($"LEGTEST eva t+{Wall - _evaStart:0.0}: '{kev.Id}' {System.Math.Sqrt(rel.Y * rel.Y + rel.Z * rel.Z):0.00} m from the axis at {System.Math.Atan2(rel.Z, rel.Y) * 57.2958:0} deg, {rel.X:0.00} m along it from the centre of mass, speed {(kev.Orbit.StateVectors.VelocityCci - v.Orbit.StateVectors.VelocityCci).Length():0.00} m/s"));
                        }
                        if (_elevTest && since > 6) { ElevatorTest(v); break; }
                        if (_landWarp > 1)
                        {
                            double want = since > 25 && since < _landHold - 10 ? _landWarp : 1;
                            if (System.Math.Abs(Universe.GetSimulationSpeed() - want) > 0.5) Universe.SetSimulationSpeed(want, false);
                        }
                        if (since > _landHold) Finish("done");
                    }
                    else if (t > 600) Finish("not landed after 600 s");   // (200 s cut an HLS translating to its zone, 10-28)
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("LEGTEST failed", ex);
            Finish("exception");
        }
    }

    /// <summary>What KSA's launch menu does (VehicleLaunchMenu.LaunchVehicle), 'alt' metres above the ground.</summary>
    private static void DriveAll(Vehicle v, float fraction)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            a.TimeGoal = fraction * a.Shared.Duration;
        Log.Info("LEGTEST: every animation driven to " + fraction);
    }

    /// <summary>optest=1 (user 11-06): the crate's doors open, robots 1 and 2 walk out; once out, 1 goes to its charger outside (backwards onto it), 2 back to its place.</summary>
    private static void OptimusTest(Vehicle crate, double t)
    {
        var bots = Optimus.BotsOf(crate);
        Optimus.Bot a = bots[0], b = bots[1];
        if (Wall - _opLog > 2)
        {
            _opLog = Wall;
            foreach (var x in new[] { a, b })
            {
                string at = x.Body != null ? $"ccf {Optimus.CcfOf(x.Body).Length():0.000}" : $"crate ({x.KinPos.X:0.00}, {x.KinPos.Y:0.00}, {x.KinPos.Z:0.00}) yaw {x.KinYaw:0.00}";
                Log.Info($"LEGTEST optimus {x.Name}: {x.At} {x.Task} batt {x.Battery * 100:0.0} % {at} loco {(x.Body != null ? x.Body.LocomotionState.Mode.ToString() : "-")}");
            }
        }
        switch (_opStep)
        {
            case 0:
                if (OptimusCrate.Of(crate).Doors < 0.999) return;
                Log.Info($"LEGTEST optimus: doors open, out: '{Optimus.DeployOne(crate, 0)}' '{Optimus.DeployOne(crate, 1)}'");
                a.Battery = 0.6;
                _opStep = 1;
                break;
            case 1:
                if (a.At == Optimus.Where.Out && a.Body != null && a.Goal == null) { Log.Info($"LEGTEST optimus: 1 to charge '{Optimus.GoCharge(a)}'"); _opStep = 2; _opAt = Wall; }
                break;
            case 2:
                if (b.At == Optimus.Where.Out && b.Body != null && b.Goal == null && Wall - _opAt > 8) { Log.Info($"LEGTEST optimus: 2 back to its place '{Optimus.Recall(b)}'"); _opStep = 3; }
                break;
        }
    }

    private static void LogSubparts(Vehicle v)
    {
        foreach (Part root in v.Parts.Parts)
        {
            void Walk(Part p, int depth)
            {
                foreach (Part sp in p.SubParts)
                {
                    var pos = sp.PositionVehicleAsmb;
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"LEGTEST sub {new string(' ', depth)}{sp.Id} pos {pos.X:0.00} {pos.Y:0.00} {pos.Z:0.00} scale {sp.Scale.X:0.00} parentPos {sp.PositionParentAsmb.X:0.00} {sp.PositionParentAsmb.Y:0.00} {sp.PositionParentAsmb.Z:0.00}"));
                    if (depth < 8) Walk(sp, depth + 1);
                }
            }
            Walk(root, 0);
        }
    }

    private static void Spawn() => Spawn(_vehicleName, _alt, _lat, _lon);

    internal static void Spawn(string name, double alt, double lat, double lon)
    {
        string savedName = _vehicleName;
        _vehicleName = name;
        try { SpawnCurrent(alt, lat, lon); }
        finally { _vehicleName = savedName; }
    }

    // "asm=part,connector,parentIndex,parentConnector,px,py,pz,qx,qy,qz,qw;..." (tools/f3gse/assemble_pose.py): parts
    // built at those vehicle-assembly poses, connected, saved as vehicle "asmname" (KSA's own writer) and spawned
    private static string? _asm;
    private static string _asmName = "KJ_ASSEMBLY";

    private static PartTree? Assemble()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var made = new List<Part>();
        PartTree? tree = null;
        foreach (string item in _asm!.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = item.Split(',');
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(f[0]);
            if (tpl == null) { Log.Warn($"LEGTEST asm: part template '{f[0]}' not found"); return null; }
            var part = new Part(tpl.Id, tpl);
            int parentIdx = int.Parse(f[2], inv);
            var pos = new double3(double.Parse(f[4], inv), double.Parse(f[5], inv), double.Parse(f[6], inv));
            var q = new doubleQuat(double.Parse(f[7], inv), double.Parse(f[8], inv), double.Parse(f[9], inv), double.Parse(f[10], inv));
            if (parentIdx < 0)
            {
                tree = part.CreateOwnTree();
            }
            else
            {
                part.CreateOwnTree();
                part.Asmb2ParentAsmb = q;
                part.PositionParentAsmb = pos;
                part.ResetCachedPosMatrixValues();
                Part parent = made[parentIdx];
                if (!parent.AddChild(part, true)) { Log.Warn($"LEGTEST asm: could not add {f[0]}"); return null; }
                try
                {
                    var pc = parent.GetConnectorInstance(f[3]);
                    var cc = part.GetConnectorInstance(f[1]);
                    pc.Connect(cc);
                }
                catch (Exception ex)
                {
                    Log.Warn($"LEGTEST asm: connectors {f[3]} / {f[1]}: {ex.Message}");
                }
            }
            made.Add(part);
        }
        if (tree == null) return null;
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        try
        {
            var save = UncompressedVehicleSave.FromRootPart(tree, _asmName);
            Log.Info(save != null ? $"LEGTEST asm: saved vehicle '{_asmName}' ({made.Count} parts)" : $"LEGTEST asm: could not save '{_asmName}'");
        }
        catch (Exception ex)
        {
            Log.Warn($"LEGTEST asm: save failed: {ex.Message}");
        }
        return tree;
    }

    private static void SpawnCurrent(double _alt, double _lat, double _lon)
    {
        PartTree? tree;
        if (_asm != null)
        {
            tree = Assemble();
        }
        else if (_partId.Length > 0)
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(_partId);
            if (tpl == null) { Finish($"part template '{_partId}' not found"); return; }
            var part = new Part(tpl.Id, tpl);
            tree = part.CreateOwnTree();
            tree.ReinitializeDerivedValues();
        }
        else
        {
            var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
            if (saves == null || !saves.TryGet(_vehicleName, out VehicleSave save)) { Finish($"vehicle save '{_vehicleName}' not found"); return; }
            tree = save.Load(Program.MainViewport);
        }
        if (tree == null) { Finish("vehicle save did not load"); return; }
        if (_payLoads != null) Log.Info($"PAYTEST: into the bay -> '{Payload.PayloadBook.Into(tree, PayName)}'");
        if (_dock && (_attachHw != null || _dockA == null) && !(_dockRaw && _attachHw == HwF)) AttachHardware(tree, _attachHw ?? HwM);
        if (_addLegs) AddHlsLegs(tree);
        if (_crew) AddInternals(tree);
        // savecraft=NAME: saved with those added, for flying it outside the tests
        if (_saveCraft != null)
            try { Log.Info($"LEGTEST savecraft '{_saveCraft}': {(UncompressedVehicleSave.FromRootPart(tree, _saveCraft) != null ? "saved" : "failed")}"); _saveCraft = null; }
            catch (Exception ex) { Log.Warn($"LEGTEST savecraft: {ex.Message}"); }
        Celestial? c = Program.ControlledVehicle?.Orbit?.Parent as Celestial;
        if (_bodyName.Length > 0)
        {
            if (Universe.CurrentSystem.All.TryGet(_bodyName, out Astronomical? b) && b is Celestial cb) c = cb;
            else { Finish($"body '{_bodyName}' not found"); return; }
        }
        if (c == null && Universe.CurrentSystem.All.TryGet("Earth", out Astronomical? earth)) c = earth as Celestial;
        if (c == null) { Finish("no celestial"); return; }
        if (_sunlit && _latLonGiven && !_flatSite) Log.Info("LEGTEST: sunlit ignored - lat/lon given (the site stays where asked)");
        else if (_sunlit && Universe.CurrentSystem.All.TryGet("Sol", out Astronomical? sol) && sol != null)
        {
            double3 sunCci = c.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(c.GetCce2Cci());
            var (slat, slon) = KsaBridge.LatLonOf(c, KsaBridge.V(sunCci));
            _lat = System.Math.Clamp(slat, -60, 60);
            _lon = slon - 30;
            Log.Info($"LEGTEST: day side - subsolar point {slat:0.0},{slon:0.0}, landing at {_lat:0.0},{_lon:0.0}");
            if (_flatSite)
            {
                var sunDir = KittenJeb.Core.Math.Geo.DirectionFromLatLon(slat, slon);
                double bestScore = double.MaxValue;
                foreach (var (name, la, lo) in LunarFlats)
                {
                    double sunAngle = KittenJeb.Core.Math.Vec3.Angle(KittenJeb.Core.Math.Geo.DirectionFromLatLon(la, lo), sunDir) * 57.2958;
                    if (sunAngle > 70) { Log.Info($"LEGTEST flatsite: {name} in the dark or low sun ({sunAngle:0} deg from the subsolar point)"); continue; }
                    var p = HlsSite.Search(c, la, lo, 1500, 75);
                    double sc = HlsSite.Score(p.Slope, p.Rough, 0);
                    Log.Info(FormattableString.Invariant($"LEGTEST flatsite: {name}: best {p.Lat:0.0000},{p.Lon:0.0000} slope {p.Slope:0.00} deg, roughness {p.Rough:0.00} m, sun {90 - sunAngle:0} deg up"));
                    if (sc < bestScore) { bestScore = sc; _lat = p.Lat; _lon = p.Lon; }
                }
                var f = HlsSite.Search(c, _lat, _lon, 100, 10);
                _lat = f.Lat; _lon = f.Lon;
                Log.Info(FormattableString.Invariant($"LEGTEST flatsite: landing at {_lat:0.00000},{_lon:0.00000}, slope {f.Slope:0.00} deg, roughness {f.Rough:0.00} m"));
            }
        }
        if (_zone)
        {
            var sc = Config.Current.Starship;
            var z = HlsSite.FindZone(c, _lat, _lon, sc.HlsZoneSearch, sc.HlsZoneRadius, sc.HlsZoneCell, sc.HlsSafeSlope, sc.HlsSafeRough);
            Log.Info(FormattableString.Invariant($"LEGTEST zone ({z.Kind}): centre {z.Dist:0} m from {_lat:0.0000},{_lon:0.0000}: slope {z.Slope:0.0} deg, whole {sc.HlsZoneRadius:0} m zone <= {z.ZoneSlope:0.0} deg, {z.ZoneRough:0.00} m - released over it"));
            _lat = z.Lat; _lon = z.Lon;
        }
        // a pad launch with no site given stands on the Starbase pad, over its trench cut (12-14: the default 28.61 -80.61 put the PADB
        // stack in Florida, off the cut: the tower stood on bare ground and toppled at liftoff - "no has fijado la torre al suelo")
        if (_padLaunch && !_latLonGiven)
        {
            _lat = StarbasePad.SiteLat;
            _lon = StarbasePad.SiteLon;
            Log.Info("LEGTEST: pad launch at Starbase OLM A (the trench cut)");
        }
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        min.X -= _alt;       // KSA puts the lowest bound on the terrain: a lower bound = released higher
        StarbasePad.Pending = tree;
        var st = Vehicle.GetInitialKinematicStateForLocation(c, Universe.GetNextSimStep().NextTime, _lat, _lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
        // bellyflat=1 (ship drops): released already flat on its belly, as it comes out of the entry - released standing,
        // the 30 s pitch-over (angle of attack 180 -> 90) pushed it 150-380 m along its nose before it could steer (10-13)
        if (_bellyFlat && _vehicleName != _towerName && StarshipControl.TryBellyAsmb(tree, out double3 belly))
        {
            double3 down = new double3(-1, 0, 0);                    // assembly X is up as it stands on the ground
            double3 ax = double3.Cross(belly, down);
            if (double3.Dot(ax, ax) > 1e-6)
            {
                doubleQuat r = doubleQuat.CreateFromAxisAngle(double3.Normalize(ax), System.Math.Acos(System.Math.Clamp(double3.Dot(belly, down), -1, 1)));
                st.Body2Cce = st.Body2Cce * r;
                st.BodyRates = st.BodyRates.Transform(r.Inverse());
                Log.Info("LEGTEST: released flat on its belly");
            }
        }
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = _vehicleName + "_LEGTEST" + (_dock && _attachHw == HwF ? "_B" : ""),
            Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = st.Orbit, Root = tree.Root,
        });
        Log.Info($"LEGTEST: spawning {_vehicleName}_LEGTEST at {_lat:0.0000},{_lon:0.0000}, {_alt} m up");
    }

    /// <summary>addlegs=1: four KJHLS_LEG on the HLS V3 tank, each in its painted bay (tools/hls/legs.py: 40/140/220/320
    /// deg round the axis, origin 4.0 m above the tank base on the 4.49 m hull, -Z of the leg pointing out).</summary>
    internal static void AddHlsLegs(PartTree tree)
    {
        Part? tank = null;
        foreach (Part p in tree.Parts) if (p.Template.Id == "KJHLS_TANK") { tank = p; break; }
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>("KJHLS_LEG");
        if (tank == null || tpl == null) { Log.Warn("LEGTEST addlegs: no KJHLS_TANK or KJHLS_LEG"); return; }
        const double baseX = -19.7207, mountH = 4.0, r = 4.49;
        int n = 0;
        foreach (double deg in new[] { 40.0, 140.0, 220.0, 320.0 })
        {
            double a = deg * System.Math.PI / 180, b = a + System.Math.PI / 2;
            var leg = new Part(tpl.Id, tpl);
            leg.CreateOwnTree();
            // on the tank wherever it is in the vehicle: on a stack it is not at the origin (11-04: the legs came out beside the tower)
            leg.Asmb2ParentAsmb = new doubleQuat(System.Math.Sin(b / 2), 0, 0, System.Math.Cos(b / 2)).Concatenate(tank.Asmb2VehicleAsmb);
            leg.PositionParentAsmb = tank.PositionVehicleAsmb + new double3(baseX + mountH, r * System.Math.Cos(a), r * System.Math.Sin(a)).Transform(tank.Asmb2VehicleAsmb);
            leg.ResetCachedPosMatrixValues();
            if (_legsOut)
                foreach (var m in leg.Modules.Get<KeyframeAnimationModule>())
                {
                    m.TimeGoal = m.Shared.Duration;
                    m.ApplyAnimationTransforms(m.TimeGoal);
                }
            if (tank.AddChild(leg, true)) { n++; leg.SetStage(tank.Stage); }
        }
        tree.ReinitializeDerivedValues();
        Log.Info($"LEGTEST addlegs: {n} HLS legs on the tank");
    }

    private static void ElevatorTest(Vehicle v)
    {
        double now = Wall;
        if (double.IsNaN(_elevAt)) _elevAt = now;
        double inStep = now - _elevAt;
        void Next(string what) { _elevStep++; _elevAt = now; Log.Info($"LEGTEST elev step {_elevStep}: {what} ({HlsElevator.Status(v)})"); }
        void Kittens(string tag)
        {
            double3? cp = HlsElevator.CageCci(v);
            IParentBody body = v.Orbit.Parent;
            foreach (Vehicle o in Program.VehiclesInFrame)
            {
                if (o is not KittenEva k || k.Orbit.Parent != v.Orbit.Parent) continue;
                double3 p = k.Orbit.StateVectors.PositionCci;
                var (la, lo) = KsaBridge.LatLonOf(body, KsaBridge.V(p));
                double agl = p.Length() - body.MeanRadius - KsaBridge.TerrainHeightAccurate(body, la, lo);
                double dc = cp == null ? double.NaN : (p - cp.Value).Length();
                Log.Info(FormattableString.Invariant($"LEGTEST elev {tag}: '{k.Id}' {agl:0.00} m above the ground, {dc:0.00} m from the cage, on a rail {(k.LadderHost != null)}, speed {(k.Orbit.StateVectors.VelocityCci - v.Orbit.StateVectors.VelocityCci).Length():0.00} m/s"));
            }
        }
        bool log = now - _elevLog > 2.0;
        if (log) _elevLog = now;
        switch (_elevStep)
        {
            case 0:
                Log.Info($"LEGTEST elev: deploy -> '{HlsElevator.Deploy(v)}'");
                Next("deploying");
                break;
            case 1:
                if (log) Log.Info($"LEGTEST elev: {HlsElevator.Status(v)}");
                if (HlsElevator.AtAirlock(v)) Next("at the airlock");
                else if (inStep > 60) Finish("elevator never reached the airlock");
                break;
            case 2:
            case 3:
                if (inStep > 3)
                {
                    IVASeat? seat = v.GetFirstOccupiedSeat();
                    Log.Info($"LEGTEST elev: EVA {(seat == null ? "no kitten aboard" : seat.TemplateId)} -> {(seat != null && (EVADoor.PerformEvaForSeat(v, seat) == EvaRequest.Queued))}");
                    Next("kitten out");
                }
                break;
            case 4:
                if (inStep > 4) { Kittens("at the airlock"); Log.Info($"LEGTEST elev: {HlsElevator.KittensOnCage(v)} on the cage; lower -> '{HlsElevator.Lower(v)}'"); Next("going down"); }
                break;
            case 5:
                if (log) { Log.Info(FormattableString.Invariant($"LEGTEST elev: {HlsElevator.Status(v)}, {HlsElevator.KittensOnCage(v)} on the cage")); Kittens("going down"); }
                if (inStep > 3 && !HlsElevator.Moving(v)) { Kittens("on the ground"); Next("down"); }
                else if (inStep > 200) Finish("elevator never got down");
                break;
            case 6:
                if (inStep > 2) Next("on the ground");
                break;
            case 7:
                if (log) Kittens("off the cage");
                if (inStep > 8) Next("waited");
                break;
            case 8:
                if (inStep > 4) { Kittens("back on"); Log.Info($"LEGTEST elev: {HlsElevator.KittensOnCage(v)} on the cage; raise -> '{HlsElevator.Raise(v)}'"); Next("going up"); }
                break;
            case 9:
                if (log) { Log.Info($"LEGTEST elev: {HlsElevator.Status(v)}"); Kittens("going up"); }
                if (inStep > 3 && HlsElevator.AtAirlock(v)) { Kittens("up"); Next("up"); }
                else if (inStep > 200) Finish("elevator never got up");
                break;
            case 10:
                if (inStep > 2)
                {
                    int boarded = 0;
                    var doors = v.Parts.EVADoors.Modules;
                    foreach (Vehicle o in Program.VehiclesInFrame.ToArray())
                        if (o is KittenEva k && doors.Length > 0 && BoardNow(k, v, doors[0])) boarded++;
                    int aboard = 0;
                    foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>()) if (s.AssignedKittenHash != KeyHash.Zero) aboard++;
                    Log.Info($"LEGTEST elev: boarded {boarded}, kittens aboard now {aboard}; stow -> '{HlsElevator.Stow(v)}'");
                    Next("stowing");
                }
                break;
            case 11:
                if (log) Log.Info($"LEGTEST elev: {HlsElevator.Status(v)}");
                if (HlsElevator.Stowed(v)) { Next("stowed"); Finish("elevator test done"); }
                else if (inStep > 60) Finish("elevator never stowed");
                break;
        }
    }

    /// <summary>crew=1: every part's attached internal (its crew space and seats) the vehicle lacks - the editor adds
    /// them, a vehicle built by the test has none (HLS_V3: 13 parts, no HLS_NOSE_CONE_IVA, no seat for a kitten, 10-26).</summary>
    internal static void AddInternals(PartTree tree)
    {
        int n = 0;
        foreach (Part p in tree.Parts.ToArray())
            foreach (AttachedInternal ai in p.Modules.Get<AttachedInternal>())
            {
                bool has = false;
                foreach (Part c in p.TreeChildren) if (c.Template.Id == ai.InstanceOf) { has = true; break; }
                if (has) continue;
                PartTemplate? tpl = ModLibrary.Get<PartTemplate>(ai.InstanceOf);
                if (tpl == null) { Log.Warn($"LEGTEST crew: no internal template '{ai.InstanceOf}'"); continue; }
                var ip = new Part(tpl.Id, tpl);
                ip.CreateOwnTree();
                ip.PositionParentAsmb = ai.PositionParentAsmb;
                ip.Asmb2ParentAsmb = ai.Asmb2ParentAsmb;
                ip.ResetCachedPosMatrixValues();
                if (p.AddChild(ip, true)) n++;
            }
        tree.ReinitializeDerivedValues();
        AttachedInternal.ResyncTransforms(tree);
        Log.Info($"LEGTEST crew: {n} attached internal(s) added");
    }

    private static Vehicle? Find() => Find(_vehicleName);

    internal static Vehicle? Find(string name)
    {
        foreach (var v in Program.VehiclesInFrame)
            if (v.Id != null && v.Id.StartsWith(name + "_LEGTEST", StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    // ---- ship catch drop test --------------------------------------------------------------------------------------

    private static void ShipCatchSpawn(double t)
    {
        if (!_spawnRequested)
        {
            _spawnRequested = true;
            Spawn(_towerName, 0, _lat, _lon);
            return;
        }
        if (_tower == null)
        {
            _tower = Find(_towerName);
            if (_tower == null) { if (t > 30) Finish("tower did not spawn"); return; }
            // the tower in the physics bubble so it settles on the ground and anchors; the arms rise 15 s after that
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _tower.Id });
            _towerAt = Wall;
            Log.Info($"LEGTEST: tower '{_tower.Id}' spawned, {_tower.Parts.Count} parts; waiting for anchoring + arms");
            return;
        }
        if (Wall - _towerAt < 30) return;
        // towerface=1: arms open and trolley at the ship's catch height, then how far the tower reaches toward a ship
        // in the arms at every height its body spans (no ship)
        if (_towerFace)
        {
            var tg = Tower.Nearest(KsaBridge.V(_tower.Orbit.StateVectors.PositionCci), 2000);
            if (tg == null) { Finish("towerface: no Mechazilla"); return; }
            if (_gapStep < 0) { _gapStep = 0; _gapAt = Wall; }
            Tower.Drive(tg.Value.mz, "ArmLeft", 0.313);
            Tower.Drive(tg.Value.mz, "ArmRight", 0.313);
            Tower.Drive(tg.Value.mz, "Lift", 0.426);
            Tower.Drive(tg.Value.mz, "Rails", 0);
            if (Wall - _gapAt < 40) return;
            foreach (double dz in new[] { -40.0, -36, -32, -28, -24, -20, -16, -12, -8, -4, -2, 0, 2, 4, 8, 12, 16, 20, 30, 40, 60 })
            {
                var sb = new System.Text.StringBuilder();
                foreach (double a in new[] { -9.0, -7, -5, -3, -1.5, 0, 1.5, 3, 5, 7, 9 })
                    sb.Append(FormattableString.Invariant($" {a:+0;-0}:{Tower.MeasureTowerFace(tg.Value.tower, tg.Value.mz, dz, a):0.0}"));
                Log.Info(FormattableString.Invariant($"LEGTEST towerface dz {dz:+0;-0} (trolley {Tower.Current(tg.Value.mz, "Lift"):0.000}, arms {Tower.Current(tg.Value.mz, "ArmLeft"):0.000}) m toward the tower at acr:{sb}"));
            }
            Finish("towerface done");
            return;
        }
        // armgap=1: sweep the chopsticks and measure the real gap at the catch height (no ship)
        if (_armGap)
        {
            var tg = Tower.Nearest(KsaBridge.V(_tower.Orbit.StateVectors.PositionCci), 2000);
            if (tg == null) { Finish("armgap: no Mechazilla"); return; }
            double[] fr = { 0.48, 0.50, 0.51, 0.52, 0.53, 0.54, 0.56 };
            if (_gapStep < 0) { _gapStep = 0; _gapAt = Wall; }
            if (_gapStep >= fr.Length) { Finish("armgap done"); return; }
            // armgap=2: only the LEFT clip moves (the right one stays at 0.40) - which side does it come in on?
            Tower.Drive(tg.Value.mz, "ArmLeft", fr[_gapStep]);
            Tower.Drive(tg.Value.mz, "ArmRight", _armGapMode == 2 ? 0.40 : fr[_gapStep]);
            Tower.Drive(tg.Value.mz, "Rails", 1);
            if (Wall - _gapAt > 3)
            {
                var sb = new System.Text.StringBuilder();
                foreach (double dz in new[] { -1.0, -0.5, 0.0, 0.5, 1.0, 1.5, 2.0, 2.5, 3.0 })
                {
                    var (l, r) = Tower.MeasureArmGap(tg.Value.tower, tg.Value.mz, dz);
                    sb.Append(FormattableString.Invariant($" | z{dz:+0.0;-0.0} L {l:0.00} R {r:0.00} gap {l + r:0.00}"));
                }
                var tb = new System.Text.StringBuilder();
                foreach (double sd in new[] { 3.5, 4.0, 4.5, 5.0, 5.5, 6.0, 7.0 })
                    tb.Append(FormattableString.Invariant($" {sd:0.0}:{Tower.MeasureTopAt(tg.Value.tower, tg.Value.mz, sd):0.00}/{Tower.MeasureTopAt(tg.Value.tower, tg.Value.mz, -sd):0.00}"));
                Log.Info(FormattableString.Invariant($"LEGTEST armtop f {fr[_gapStep]:0.00} rails {Tower.Current(tg.Value.mz, "Rails"):0.00} | top height at side L/R:{tb}"));
                Log.Info(FormattableString.Invariant($"LEGTEST armgap f {fr[_gapStep]:0.00} (at {Tower.Current(tg.Value.mz, "ArmLeft"):0.000}, table {Tower.GapAt(tg.Value.mz, fr[_gapStep]):0.00} m){sb}"));
                _gapStep++;
                _gapAt = Wall;
            }
            return;
        }
        if (_bfName != null && _bfStage < 4) { BoosterFirst(); return; }
        if (_veh == null)
        {
            if (!_engaged)
            {
                _engaged = true;   // (reused: ship spawn requested)
                double r = 6371000;
                double lat = _lat + _offN / r * 180 / System.Math.PI;
                double lon = _lon + _offE / (r * System.Math.Cos(_lat * System.Math.PI / 180)) * 180 / System.Math.PI;
                var tm = Tower.Nearest(KsaBridge.V(_tower.Orbit.StateVectors.PositionCci), 2000);
                if (tm != null && Tower.CatchPoint(tm.Value.tower, tm.Value.mz, 1, out var cp))
                {
                    Core.Math.Vec3 outAx = Tower.ArmsOutward(tm.Value.tower, cp);
                    Core.Math.Vec3 upv = cp.Normalized();
                    Core.Math.Vec3 acrAx = Core.Math.Vec3.Cross(upv, outAx).Normalized();
                    var body = _tower.Orbit.Parent;
                    var (cLat, cLon) = KsaBridge.LatLonOf(body, cp);
                    var (oLat, oLon) = KsaBridge.LatLonOf(body, cp + outAx * 100);
                    double outN = (oLat - cLat) * System.Math.PI / 180 * r / 100;
                    double outE = (oLon - cLon) * System.Math.PI / 180 * r * System.Math.Cos(cLat * System.Math.PI / 180) / 100;
                    Log.Info($"LEGTEST: tower arms point out to N {outN:+0.00;-0.00} / E {outE:+0.00;-0.00} (bearing {System.Math.Atan2(outE, outN) * 180 / System.Math.PI:0} deg); catch point {cLat:0.000000} {cLon:0.000000}");
                    if (!double.IsNaN(_offOut))
                    {
                        var (sLat, sLon) = KsaBridge.LatLonOf(body, cp + outAx * _offOut + acrAx * _offAcr);
                        lat = _lat + (sLat - cLat);
                        lon = _lon + (sLon - cLon);
                        Log.Info($"LEGTEST: release {_offOut:0} m out / {_offAcr:0} m across the arms");
                    }
                }
                Spawn(_vehicleName, _alt, lat, lon);
                return;
            }
            _veh = Find();
            if (_veh == null) { if (Wall - _towerAt > 60) Finish("ship did not spawn"); return; }
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _veh.Id });
            if (_replay != null) ReplayPlace(_veh);
            else if (_dropSpeed > 0)
            {
                // already falling straight down at dropspeed over the ground, attitude as spawned (a booster engines first)
                var parent = _veh.Orbit.Parent;
                double3 pos = _veh.Orbit.StateVectors.PositionCci;
                double3 om = parent.GetAngularVelocityCci();
                double3 upv = pos / pos.Length();
                double3 vel = double3.Cross(om, pos) - upv * _dropSpeed;
                _veh.Teleport(Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, _veh.Orbit.OrbitLineColor), null, null);
                Log.Info($"LEGTEST: released falling at {_dropSpeed:0} m/s");
            }
            var ap = Autopilots.For(_veh);
            ap.Landing.TargetMode = LandingTargetMode.Coordinates;
            ap.Landing.TargetLat = _lat;
            ap.Landing.TargetLon = _lon;
            Log.Info($"LEGTEST: ship '{_veh.Id}' released {_alt} m up, {_offN:0} m N / {_offE:0} m E of the tower; LAND engage -> {ap.Engage(DriverKind.Landing)} ({ap.Landing.Status})");
            _parts0 = _veh.Parts.Count;
            Next(Stage.Fly, "ship released");
        }
    }

    private static void BoosterFirst()
    {
        switch (_bfStage)
        {
            case 0:
            {
                double lat = _lat + _bfOffN / 6371000.0 * 180 / Math.PI;
                Spawn(_bfName!, _bfAlt, lat, _lon);
                _bfStage = 1;
                _bfAt = Wall;
                break;
            }
            case 1:
            {
                _bfVeh = Find(_bfName!);
                if (_bfVeh == null) { if (Wall - _bfAt > 30) Finish("booster did not spawn"); return; }
                AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _bfVeh.Id });
                var ap = Autopilots.For(_bfVeh);
                ap.Landing.TargetMode = LandingTargetMode.Coordinates;
                ap.Landing.TargetLat = _lat;
                ap.Landing.TargetLon = _lon;
                Log.Info($"LEGTEST boosterfirst: '{_bfVeh.Id}' released {_bfAlt:0} m up, {_bfOffN:0} m N of the tower; LAND engage -> {ap.Engage(DriverKind.Landing)}");
                _bfStage = 2;
                _bfAt = double.NaN;
                break;
            }
            case 2:
            {
                if (_bfVeh == null || _bfVeh.IsDisposed) { Finish("booster lost before the catch"); return; }
                Autopilots.TryGet(_bfVeh, out var ap);
                bool landed = ap?.Landing.Guidance?.Phase == Core.Guidance.LandingPhase.Landed;
                if (landed && double.IsNaN(_bfAt)) { _bfAt = Wall; Log.Info($"LEGTEST boosterfirst: booster landed/caught, tower: {Tower.SequenceStatus(_tower!)}"); }
                if (!double.IsNaN(_bfAt) && Wall - _bfAt > 6 && ap?.DriverKind != DriverKind.Landing)
                {
                    Log.Info($"LEGTEST boosterfirst: recovering '{_bfVeh.Id}' (tower: {Tower.SequenceStatus(_tower!)})");
                    _bfVeh.Recover();
                    _bfStage = 3;
                    _bfAt = Wall;
                }
                else if (ap != null && ap.DriverKind != DriverKind.Landing && double.IsNaN(_bfAt) && Wall - _towerAt > 400) Finish($"booster LAND released ({ap.Landing.Status})");
                break;
            }
            case 3:
                if (Wall - _bfAt < 20) return;
                Log.Info($"LEGTEST boosterfirst: booster gone {(_bfVeh == null || _bfVeh.IsDisposed)}, tower busy {Tower.Busy(_tower!)} ({Tower.SequenceStatus(_tower!)}) - now the ship");
                AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _tower!.Id });
                Tower.CensusRequested = true;
                _bfStage = 4;
                break;
        }
    }

    /// <summary>orbit=km: a circular orbit _orbitKm up whose plane holds the site and the body's spin axis (over the poles,
    /// so over any latitude), the vehicle a quarter turn before the site (time to plan the deorbit).</summary>
    private static void PlaceInOrbit(Vehicle v)
    {
        var parent = v.Orbit.Parent;
        // trip=1: in the plane of the orbit of the Moon, where a departure exists on every revolution (as the depot will be)
        if (_tripPlane && Universe.CurrentSystem!.All.TryGet("Luna", out Astronomical? lm) && lm is IOrbiter lo && lo.Parent == parent)
        {
            double3 mp = lo.GetPositionCci(), mv = lo.GetVelocityCci();
            double3 pn = double3.Cross(mp, mv);
            pn /= pn.Length();
            double3 pu = mp / mp.Length();
            double pr = parent.MeanRadius + _orbitKm * 1000;
            v.Teleport(Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pu * pr, double3.Cross(pn, pu) * Math.Sqrt(parent.Mu / pr), v.Orbit.OrbitLineColor), null, double3.Zero);
            Log.Info(FormattableString.Invariant($"LEGTEST: in a {_orbitKm:0} km circular orbit in the plane of the Moon"));
            return;
        }
        double3 site = v.Orbit.StateVectors.PositionCci;          // spawned straight over the site
        site /= site.Length();
        double3 spin = parent.GetAngularVelocityCci();
        double3 n = double3.Cross(spin.Length() > 0 ? spin / spin.Length() : new double3(0, 0, 1), site);
        if (n.Length() < 1e-6) n = double3.Cross(new double3(1, 0, 0), site);
        n /= n.Length();
        double3 d = double3.Cross(n, site);                         // the direction of travel over the site
        double r = parent.MeanRadius + _orbitKm * 1000;
        double phi = Math.PI / 2;
        double3 pos = (site * Math.Cos(phi) - d * Math.Sin(phi)) * r;
        double3 vel = (site * Math.Sin(phi) + d * Math.Cos(phi)) * Math.Sqrt(parent.Mu / r);
        v.Teleport(Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, v.Orbit.OrbitLineColor), null, double3.Zero);
        Log.Info(FormattableString.Invariant($"LEGTEST: in a {_orbitKm:0} km circular orbit over the poles, a quarter turn before {_lat:0.0000},{_lon:0.0000} ({Math.Sqrt(parent.Mu / r):0} m/s)"));
    }

    /// <summary>replay=...: the recorded state turned about the planet's spin axis by its rotation since the recording.</summary>
    private static void ReplayPlace(Vehicle v) => ReplayPlace(v, _replay!, default);

    /// <summary>A flight-recorder row put back over the same ground; shiftCcf moves it over the ground (Trailer: the same return
    /// to the other Starbase pad).</summary>
    internal static void ReplayPlace(Vehicle v, double[] a, double3 shiftCcf)
    {
        if (a.Length < 14) { Log.Warn($"LEGTEST replay: 14 numbers expected, got {a.Length}"); return; }
        var parent = v.Orbit.Parent;
        double now = KsaBridge.Now;   // the flight recorder's clock
        double3 om = parent.GetAngularVelocityCci();
        double wl = om.Length();
        double ang = wl * (now - a[0]);
        double3 k = om / wl;
        double3 Rot(double3 p)
        {
            double c = Math.Cos(ang), sn = Math.Sin(ang), kd = double3.Dot(k, p);
            return p * c + double3.Cross(k, p) * sn + k * kd * (1 - c);
        }
        double3 r0 = new(a[1], a[2], a[3]), vr0 = new(a[4], a[5], a[6]);
        double3 pos = Rot(r0), vel = Rot(vr0) + double3.Cross(om, pos);
        if (shiftCcf.LengthSquared() > 0)
        {
            double3 dCci = shiftCcf.Transform(parent.GetCcf2Cci(Universe.GetElapsedTime()));
            double3 vr = vel - double3.Cross(om, pos);
            pos += dCci;
            vel = vr + double3.Cross(om, pos);
        }
        // the same rotation as a quaternion; its sign convention checked against Rot on the position
        var rq = new doubleQuat(k.X * Math.Sin(ang / 2), k.Y * Math.Sin(ang / 2), k.Z * Math.Sin(ang / 2), Math.Cos(ang / 2));
        double3 posRot = Rot(r0);   // the check before any shift over the ground
        if ((r0.Transform(rq) - posRot).Length() > 1) rq = new doubleQuat(-rq.X, -rq.Y, -rq.Z, rq.W);
        double rqErr = (r0.Transform(rq) - posRot).Length();
        var b2ci0 = new doubleQuat(a[8], a[9], a[10], a[7]);
        doubleQuat b2ci = doubleQuat.Concatenate(b2ci0, rq);
        doubleQuat b2ce = doubleQuat.Concatenate(b2ci, parent.GetCce2Cci().Inverse());
        var o = Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, v.Orbit.OrbitLineColor);
        v.Teleport(o, b2ce, new double3(a[11], a[12], a[13]));
        double3 noseWant = double3.UnitX.Transform(b2ci), noseGot = double3.UnitX.Transform(v.GetBody2Cci());
        var body = parent;
        var (lat, lon) = KsaBridge.LatLonOf(body, KsaBridge.V(pos));
        Log.Info(FormattableString.Invariant($"LEGTEST replay: state of t {a[0]:0.0} put at t {now:0.0} (planet turned {ang * 180 / Math.PI:0.000} deg, quat check {rqErr:0.000} m): lat {lat:0.000000} lon {lon:0.000000} alt {pos.Length() - 6371000:0} m, surface speed {vr0.Length():0.0} m/s, attitude error {Math.Acos(Math.Clamp(double3.Dot(noseWant, noseGot), -1, 1)) * 180 / Math.PI:0.00} deg, mass {v.TotalMass / 1000:0.0} t, propellant {v.PropellantMass / 1000:0.0} t"));
    }

    private static void ShipCatchFly(Vehicle v, double t)
    {
        Autopilots.TryGet(v, out var ap);
        var g = ap?.Landing.Guidance;
        var phase = g?.Phase;
        if (Wall - _lastCatchLog >= 1.0)
        {
            _lastCatchLog = Wall;
            Log.Info(FormattableString.Invariant(
                $"LEGTEST catch t {t:0} {phase} radar {v.GetRadarAltitude():0} m parts {v.Parts.Count}/{_parts0} tower {(_tower == null || _tower.IsDisposed ? "GONE" : _tower.Parts.Count.ToString())} | {g?.Diag.Status}"));
        }
        if (phase == Core.Guidance.LandingPhase.LandingBurn && double.IsNaN(_ignAt)) _ignAt = Wall;
        // (no screenshots: moving the camera disturbed the pilot watching the drop)
        bool landed = phase == Core.Guidance.LandingPhase.Landed;
        if (landed && double.IsNaN(_landedAt)) _landedAt = Wall;
        if (!double.IsNaN(_landedAt))
        {
            double since = Wall - _landedAt;
            // letgo=1: the caught booster is let go 5 s after LAND finished - how far it drops onto the arms is the gap
            // it was held "flying" above them
            if (_letGo && since > 5)
            {
                double r = KsaBridge.V(v.Orbit.StateVectors.PositionCci).Length;
                if (double.IsNaN(_letGoR)) { _letGoR = r; Tower.LetGo(v); Log.Info("LEGTEST: letting the caught vehicle go"); }
                if (Wall - _letGoLog >= 0.25)
                {
                    _letGoLog = Wall;
                    Log.Info(FormattableString.Invariant($"LEGTEST letgo t {since - 5:0.00} s: dropped {_letGoR - r:0.000} m, parts {v.Parts.Count}/{_parts0}, tower {(_tower == null || _tower.IsDisposed ? "GONE" : _tower.Parts.Count.ToString())}"));
                }
            }
            // armopen=1: 10 s after the catch the carriage goes down 3 m and back with the vehicle, at 25 s the arms open
            if (_armOpen && _tower != null && Tower.MechazillaOf(_tower) is Part amz)
            {
                double tr = Tower.Current(amz, "Lift");
                if (double.IsNaN(_armOpenTr)) { _armOpenTr = tr; _armOpenR = KsaBridge.V(v.Orbit.StateVectors.PositionCci).Length; }
                if (since > 10 && since < 17) Tower.Drive(amz, "Lift", _armOpenTr + 3.0 / 65);
                else if (since >= 17 && since < 25) Tower.Drive(amz, "Lift", _armOpenTr);
                else if (since >= 25) { Tower.Drive(amz, "ArmLeft", 0.3); Tower.Drive(amz, "ArmRight", 0.3); }
                if (Wall - _letGoLog >= 0.5)
                {
                    _letGoLog = Wall;
                    Log.Info(FormattableString.Invariant($"LEGTEST armopen t {since:0.0} s: carriage {(tr - _armOpenTr) * 65:0.00} m down, vehicle {_armOpenR - KsaBridge.V(v.Orbit.StateVectors.PositionCci).Length:0.00} m down, arms {Tower.Current(amz, "ArmLeft"):0.000}/{Tower.Current(amz, "ArmRight"):0.000}, held {Tower.IsHeld(v)}, parts {v.Parts.Count}/{_parts0}"));
                }
                if (since > 33) Finish("arms opened");
                return;
            }
            if (since > 15) Finish("ship down");
        }
        else if (ap != null && ap.DriverKind != DriverKind.Landing && t > 10) Finish($"LAND released ({ap.Landing.Status})");
        else if (t > (_replay != null ? 2400 : 420)) Finish("no catch in time");
    }

    private static void Next(Stage s, string why)
    {
        Log.Info($"LEGTEST: {_stage} -> {s} ({why})");
        _stage = s;
        _stageAt = Wall;
    }

    /// <summary>KSA's own starter rocket(s) in the loaded save ("NewRocket..." on a pad): gone, recovered. They tipped over
    /// and lay in pieces on the pad, a lag spike now and then (user 10-30: "no quiero que metas otras builds").</summary>
    private static void RemoveStockRockets(Vehicle keep)
    {
        try
        {
            var gone = new List<string>();
            foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (!x.IsDisposed && x != keep && x.Id.StartsWith("NewRocket", StringComparison.Ordinal))
                {
                    gone.Add(x.Id);
                    InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = x, Recovered = true });
                }
            if (gone.Count > 0) Log.Info($"LEGTEST: removed KSA's starter rocket(s): {string.Join(", ", gone)}");
        }
        catch (Exception ex)
        {
            Log.Debug($"LEGTEST: stock rockets: {ex.Message}");
        }
    }

    private static void Sample(Vehicle v, double t)
    {
        var s = KsaBridge.Capture(v);
        var st = LegSuspension.Get(v);
        double now = KsaBridge.Now;
        double vup = double.IsNaN(_lastRadar) || now <= _lastRadarT ? double.NaN : (s.RadarAltitude - _lastRadar) / (now - _lastRadarT);
        _lastRadar = s.RadarAltitude;
        _lastRadarT = now;
        double ss = v.GetSurfaceSpeed();
        double3 ccf = v.Orbit.StateVectors.PositionCci.Transform(v.Orbit.Parent.GetCcf2Cci().Inverse());
        if (!double.IsNaN(_landedAt) && double.IsNaN(_landPos.X)) _landPos = ccf;
        double3 dp = double.IsNaN(_landPos.X) ? double3.Zero : ccf - _landPos;
        double3 upc = double3.Normalize(ccf);
        double horiz = (dp - upc * double3.Dot(dp, upc)).Length();
        double3 eastc = double3.Normalize(double3.Cross(new double3(0, 0, 1), upc));
        double dispE = double3.Dot(dp, eastc), dispN = double3.Dot(dp, double3.Cross(upc, eastc));
        double rate = v.BodyRates.Length() * 57.2958;
        if (!double.IsNaN(_landedAt))
        {
            if (!double.IsNaN(_lastDriftT)) _drift += ss * (now - _lastDriftT);
            _lastDriftT = now;
        }
        int firing = 0, nozzles = 0;
        try
        {
            var en = v.Parts.RocketNozzles.ModulesAndStates.GetEnumerator();
            while (en.MoveNext()) { nozzles++; if (en.Current.State.ThrustFraction > 0.02f) firing++; }
        }
        catch { }
        string phase = Autopilots.TryGet(v, out var ap) && ap != null && ap.Landing.Guidance != null ? ap.Landing.Guidance.Phase.ToString() : "-";
        var sb = new System.Text.StringBuilder();
        sb.Append(FormattableString.Invariant(
            $"LEGTEST t {t:0.0} {phase} h {s.RadarAltitude - s.BottomOffset:0.00} radar {s.RadarAltitude:0.00} bottom {s.BottomOffset:0.00} vup {vup:0.00} thr {s.CurrentThrottle:0.00} terrain {v.Situation.HasTerrainContact()} nozzles {firing}/{nozzles} parts {v.Parts.Count}/{_parts0} vsurf {ss:0.000} disp {horiz:0.000} (E {dispE:+0.000;-0.000} N {dispN:+0.000;-0.000}) rate {rate:0.00}dps forced {st?.WantConstrained} steps {st?.Step} grounded {st?.GroundedLast}"));
        if (st != null && !double.IsNaN(_landedAt))
        {
            // the physics' own idea of where the vehicle is on the planet (bubble origin + body) against the vehicle's
            // planet-fixed position: the HLS crept metres over the Moon under warp while its feet held still (10-30)
            double3 phys = st.OriginBubDiag + st.BodyPhysDiag;
            if (double.IsNaN(_landPhys.X)) _landPhys = phys;
            double3 dq = phys - _landPhys;
            sb.Append(FormattableString.Invariant($" | phys {st.FrameDiag} dE {double3.Dot(dq, eastc):+0.000;-0.000} dN {double3.Dot(dq, double3.Cross(upc, eastc)):+0.000;-0.000} originV {st.OriginVelDiag.Length():0.0000} warp {Universe.GetSimulationSpeed():0}"));
        }
        if (st != null)
            foreach (var f in st.Feet)
            {
                sb.Append(FormattableString.Invariant($" | {(f.Active ? "A" : "-")} c {f.Compression:0.00} F {f.Load / 1000:0} slip {f.Slip:0.000} rst {f.ResetLost}/{f.ResetSlide} j/jmax {f.FricRatio:0.00}"));
                // the drawn foot pad's centre over the true terrain (user 10-28: the pads hang in the air)
                try
                {
                    if (f.Moving.Length > 0)
                    {
                        Part pad = f.Moving[^1].Sub;
                        double3 pc = v.Orbit.StateVectors.PositionCci + (pad.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(v.GetAsmb2Cci());
                        IParentBody pb = v.Orbit.Parent;
                        var (lat, lon) = KsaBridge.LatLonOf(pb, KsaBridge.V(pc));
                        sb.Append(FormattableString.Invariant($" pad {pc.Length() - pb.MeanRadius - KsaBridge.TerrainHeightAccurate(pb, lat, lon):0.000} ray {f.RayHitT:0.00}"));
                    }
                }
                catch { }
            }
        Log.Info(sb.ToString());
    }

    private static int _shots;
    private static bool _burnShot, _outerOff, _outerDone;
    private static double _burnAt = double.NaN;
    private static double _dp1 = 1.9, _dp2 = 2.1;

    // starlink=1: the vehicle released 'alt' m up (in vacuum, falling freely: the satellites float as in orbit), the
    // STARLINK SEQUENCE started, every satellite's place relative to the ship logged each second, screenshots
    private static bool _starlink, _slStarted;
    private static double _slLog, _slShotAt = double.NaN;
    private static int _slShots, _slOut;
    private static bool _slFocus;
    private static double _animHold = 10;   // part photos: seconds the animations get to reach their end

    private static bool _slOrbit;
    private static double _slWarpAsked;

    private static void StarlinkFly(Vehicle v, double t)
    {
        if (!_slOrbit)
        {
            // on a circular orbit, as in a flight (it used to fall from the spawn height: 10-14 the pilot saw the ship
            // drop toward the Earth)
            _slOrbit = true;
            var sv = v.Orbit.StateVectors;
            double r = sv.PositionCci.Length();
            double3 up = sv.PositionCci / r;
            double3 east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            var o = Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, east * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor);
            v.Teleport(o, null, null);
            return;
        }
        if (!_slStarted && t > 3)
        {
            _slStarted = true;
            Log.Info($"SLTEST: start -> {Starlink.Start(v)}; {Starlink.Count(v)} aboard, pressure {v.PhysicsEnvironment.AtmosphericPressure:0.###} Pa");
            Shot(0.0, 0.2, 1.4);
        }
        if (!_slStarted) return;
        if (t > 4 && Math.Abs(Universe.GetSimulationSpeed() - _slsReleaseWarp) > 0.5 && Wall - _slWarpAsked > 1) { _slWarpAsked = Wall; Universe.SetSimulationSpeed(_slsReleaseWarp, false); }
        if (Wall - _slLog >= 1)
        {
            _slLog = Wall;
            doubleQuat toBody = v.GetBody2Cci().Inverse();
            double3 pv = v.Orbit.StateVectors.PositionCci, vv = v.Orbit.StateVectors.VelocityCci;
            // measured from the PEZ module (the bay), across the ship's axis
            double3 pezOff = double3.Zero, axis = double3.UnitX;
            foreach (Part p in v.Parts.Parts)
                if (!p.IsSubPart && p.Template.Id.Contains("_SHIP_PEZ"))
                {
                    pezOff = p.PositionVehicleAsmb - v.CenterOfMassAsmb;
                    axis = double3.Normalize(double3.UnitX.Transform(p.Asmb2VehicleAsmb));
                    break;
                }
            foreach (var (ship, sat) in Starlink.Out)
            {
                if (ship != v || sat.IsDisposed) continue;
                double3 r = (sat.Orbit.StateVectors.PositionCci - pv).Transform(toBody) - pezOff;
                double3 dv = (sat.Orbit.StateVectors.VelocityCci - vv).Transform(toBody);
                double along = double3.Dot(r, axis), off = (r - axis * along).Length();
                Log.Info($"SLTEST t {t:0} '{sat.Id}' from PEZ module ({r.X:0.00}, {r.Y:0.00}, {r.Z:0.00}) m: {along:0.00} m along the axis, {off:0.00} m off it; rel v ({dv.X:0.00}, {dv.Y:0.00}, {dv.Z:0.00}) m/s; rails {sat.Situation.IsOnRails()} ship rails {v.Situation.IsOnRails()}; sma vs ship {(sat.Orbit.SemiMajorAxis - v.Orbit.SemiMajorAxis):+0;-0} m");
            }
            Log.Info($"SLTEST t {t:0} ship '{v.Id}' {Starlink.Count(v)} aboard, sequence: {(Starlink.IsRunning(v) ? Starlink.Status(v) : "off")}; warp x{Universe.GetSimulationSpeed():0.#}, {_rfFrames:0} frames (worst {_rfWorst:0} ms), rails {v.Situation.IsOnRails()}, rates {v.BodyRates.Length() * 57.3:0.00} deg/s, RCS {v.FlightComputer.RCSMode}, attitude {v.FlightComputer.AttitudeMode}/{v.FlightComputer.AttitudeTrackTarget}, rcs auth {v.FlightComputer.RcsTorqueAuthority.X:0.###}/{v.FlightComputer.RcsTorqueAuthority.Y:0.###}/{v.FlightComputer.RcsTorqueAuthority.Z:0.###}, tvc auth {v.FlightComputer.TvcTorqueAuthority.X:0.###}/{v.FlightComputer.TvcTorqueAuthority.Y:0.###}/{v.FlightComputer.TvcTorqueAuthority.Z:0.###}, fc err {v.FlightComputer.ErrorAngles.X * 57.3f:0}/{v.FlightComputer.ErrorAngles.Y * 57.3f:0}/{v.FlightComputer.ErrorAngles.Z * 57.3f:0} deg, thrusters {v.FlightComputer.VehicleConfig?.Thrusters.Count ?? -1}");
            _rfFrames = 0; _rfWorst = 0;
        }
        int outNow = 0;
        foreach (var (ship, _) in Starlink.Out) if (ship == v) outNow++;
        if (outNow > _slOut) { _slOut = outNow; _slShotAt = Wall + 4; }
        if (!double.IsNaN(_slShotAt) && Wall > _slShotAt - 2.5 && _slShots < 8 && !_slFocus)
        {
            // look at the satellite just out of the slot, the ship behind it
            Vehicle? last = null;
            foreach (var (ship, sat) in Starlink.Out) if (ship == v && !sat.IsDisposed) last = sat;
            if (last != null) { AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { last.Id }); _slFocus = true; }
        }
        if (!double.IsNaN(_slShotAt) && Wall > _slShotAt && _slShots < 8)
        {
            _slShotAt = double.NaN;
            foreach (double az in new[] { 0.0, 1.57, 3.14, 4.71 }) Shot(az, 0.05, 1.0);
            _slShots += 4;
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { v.Id });
            _slFocus = false;
        }
        if (_slStarted && !Starlink.IsRunning(v) && t > 10) { Shot(3.14, 0.2, 1.6); Finish("starlink sequence over"); }
        else if (t > 700) Finish("starlink: timeout");
    }

    // slperf=N: the 58-Starlink performance case (user 10-14: fps fall while the panels open, and x30 warp must keep
    // 30 fps): the ship on a circular orbit, the STARLINK SEQUENCE (slint/slgap), every satellite opening on its own
    // (auto deploy); x1 until all are out and 40 s more, then warp xN (default 30) until all are ready + 30 s, then x1
    // 15 s. Every 2 s an SLPERF line: real screen fps (frames drawn), worst frame, warp, the satellites' states
    private static bool _slPerf, _slpOrbit, _slpStarted;
    private static double _slWarp = 30, _slpLog, _slpOutAt = double.NaN, _slpReadyAt = double.NaN;
    private static int _rfFrames;
    private static double _rfWorst;
    private static long _rfLast;

    private static void RenderFrame()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_rfLast != 0) _rfWorst = Math.Max(_rfWorst, (now - _rfLast) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        _rfLast = now;
        _rfFrames++;
    }

    // warpramp=1 orbit=KM: parked in orbit, nothing else running; each warp step held for 30 s, x1 again at the end. Every 5 s a
    // WARPRAMP line: warp asked and real, screen fps, worst frame. With kprof=1 the KPROF lines say where the frame goes.
    private static bool _warpRamp, _wrPlaced;
    private static double _wrLog, _wrStepAt;
    private static int _wrStep = -1;
    // outside (index < WrIvaFrom), then the same from the seat
    private static readonly double[] WrSteps = { 1, 1000, 86400, 604800, 2592000, 1, 1000, 86400, 604800, 2592000, 1 };
    private const int WrIvaFrom = 5;
    private static bool _wrIva;

    // warpramp=2 body=Luna: leaving the Moon backwards along its orbit, 700 m/s left at infinity (Earth perigee well above the
    // air): the trip home on which the warp lagged (user 11-02), an escape patch and then a long Earth ellipse.
    private static void WrLeaveMoon(Vehicle v)
    {
        var moon = v.Orbit.Parent;
        if (moon is not IOrbiter mo) { Finish("warpramp=2: the parent body has no orbit"); return; }
        double3 mv = mo.GetVelocityCci(), mp = mo.GetPositionCci();
        double3 back = -mv / mv.Length();
        double3 toEarth = -mp - back * double3.Dot(-mp, back);
        toEarth /= toEarth.Length();
        double r = moon.MeanRadius + 100000;
        double sp = Math.Sqrt(700.0 * 700.0 + 2 * moon.Mu / r);
        v.Teleport(Orbit.CreateFromStateCci(moon, Universe.GetElapsedTime(), toEarth * r, back * sp, v.Orbit.OrbitLineColor), null, double3.Zero);
        Log.Info(FormattableString.Invariant($"WARPRAMP leaving {moon.Id}: 100 km up at {sp:0} m/s"));
    }

    private static bool _wrFromMoon, _tripTest, _tripPlane;

    private static void WarpRampFly(Vehicle v, double t)
    {
        if (!_wrPlaced && t > 0.2) { _wrPlaced = true; if (_wrFromMoon) WrLeaveMoon(v); else PlaceInOrbit(v); return; }
        if (_crew && !_crewDone && t > 0.5)
        {
            _crewDone = true;
            int seated = 0;
            foreach (var kit in Universe.KittenRoster.Kittens)
            {
                if (seated >= _crewCount) break;
                if (kit.Kia || !string.IsNullOrEmpty(kit.AssignedVehicleId)) continue;
                if (v.AddCrewToFirstAvailableSeat(kit.NameHash) == CrewSeatResult.Seated) { kit.StartMission(v.Id); seated++; }
            }
            Log.Info($"WARPRAMP crew aboard: {seated}");
        }
        if (t < 15) return;                                     // the first frames after the spawn are not the warp's
        if (_wrStep < 0 || Wall - _wrStepAt >= 20)
        {
            if (++_wrStep >= WrSteps.Length) { Finish("warpramp done"); return; }
            _wrStepAt = Wall;
            if (_crew && _wrStep >= WrIvaFrom && !_wrIva) { _wrIva = true; HlsCrew.ToggleSeatView(v); }
            Universe.SetSimulationSpeed(WrSteps[_wrStep], false);
            Log.Info(FormattableString.Invariant($"WARPRAMP step x{WrSteps[_wrStep]:0}"));
            _wrLog = Wall; _rfFrames = 0; _rfWorst = 0;
            return;
        }
        if (Wall - _wrLog < 5) return;
        double dt = Wall - _wrLog;
        Log.Info(FormattableString.Invariant($"WARPRAMP {(_wrIva ? "seat" : "outside")} x{WrSteps[_wrStep]:0} real x{Universe.GetSimulationSpeed():0}: {_rfFrames / dt:0.0} fps ({dt * 1000 / Math.Max(_rfFrames, 1):0} ms), worst {_rfWorst:0} ms, around {v.Orbit.Parent.Id}, alt {(v.Orbit.StateVectors.PositionCci.Length() - v.Orbit.Parent.MeanRadius) / 1000:0} km"));
        _wrLog = Wall; _rfFrames = 0; _rfWorst = 0;
    }

    private static bool _slOrbitOnly, _slOrbitDone;

    /// <summary>slorbit=1: the ship put on a circular orbit where it is, once; then nothing (the user deploys by hand).</summary>
    private static void SlOrbitOnly(Vehicle v)
    {
        if (_slOrbitDone) return;
        _slOrbitDone = true;
        var sv = v.Orbit.StateVectors;
        double r = sv.PositionCci.Length();
        double3 up = sv.PositionCci / r;
        double3 east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        var o = Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, east * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor);
        v.Teleport(o, null, null);
        Log.Info($"SLORBIT circular at {(r - v.Orbit.Parent.MeanRadius) / 1000:0} km, {Starlink.Count(v)} Starlinks aboard: the user plays");
    }

    private static void SlPerfFly(Vehicle v, double t)
    {
        if (!_slpOrbit)
        {
            _slpOrbit = true;
            var sv = v.Orbit.StateVectors;
            double r = sv.PositionCci.Length();
            double3 up = sv.PositionCci / r;
            double3 east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            var o = Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, east * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor);
            v.Teleport(o, null, null);
            Util.Config.Current.Starship.StarlinkAutoDeploy = true;
            return;
        }
        if (!_slpStarted && t > 5)
        {
            _slpStarted = true;
            Log.Info($"SLPERF start -> {Starlink.Start(v)}; {Starlink.Count(v)} aboard; auto deploy after {Util.Config.Current.Starship.StarlinkDeployDelay:0} s / {Util.Config.Current.Starship.StarlinkDeployDistance:0} m, max unfolding {Util.Config.Current.Starship.StarlinkMaxUnfolding}");
        }
        if (!_slpStarted) return;
        string stats = SatelliteControl.DeployStats();
        bool allOut = !Starlink.IsRunning(v) && t > 15;
        if (allOut && double.IsNaN(_slpOutAt)) { _slpOutAt = Wall; Log.Info("SLPERF all out"); }
        bool allReady = stats.Contains("folded 0, orienting 0, unfolding 0, open <62 s 0,") && allOut;
        if (allReady && double.IsNaN(_slpReadyAt)) { _slpReadyAt = Wall; Log.Info("SLPERF all ready"); }
        string phase;
        double want;
        if (double.IsNaN(_slpOutAt)) { phase = "deploy x1"; want = 1; }
        else if (Wall - _slpOutAt < 40) { phase = "opening x1"; want = 1; }
        else if (double.IsNaN(_slpReadyAt) && Wall - _slpOutAt < 400) { phase = $"opening x{_slWarp:0}"; want = _slWarp; }
        else if (Wall - (double.IsNaN(_slpReadyAt) ? _slpOutAt + 400 : _slpReadyAt) < 30) { phase = $"ready x{_slWarp:0}"; want = _slWarp; }
        else if (Wall - (double.IsNaN(_slpReadyAt) ? _slpOutAt + 400 : _slpReadyAt) < 45) { phase = "ready x1"; want = 1; }
        else
        {
            foreach (var (g, sats) in Constellation.Groups())
            {
                Log.Info($"SLPERF group {Constellation.Prefix}{g}: {sats.Count} satellites, " + string.Join(", ",
                    sats.GroupBy(x => x.State).Select(k => $"{k.Key} {k.Count()}")));
                foreach (var x in sats.Take(3).Concat(sats.Skip(Math.Max(3, sats.Count - 2))))
                    Log.Info($"SLPERF   {x.Id}: {x.State}, {x.PeKm:0.0} x {x.ApKm:0.0} km, incl {x.InclDeg:0.00} deg, shell {x.On?.Name ?? "-"}");
            }
            Finish("slperf done");
            return;
        }
        if (Math.Abs(Universe.GetSimulationSpeed() - want) > 0.5) Universe.SetSimulationSpeed(want, false);
        if (Wall - _slpLog >= 2)
        {
            double dt = Wall - _slpLog;
            _slpLog = Wall;
            if (dt < 10)
                Log.Info($"SLPERF t {t:0} {phase}: {_rfFrames / dt:0.0} fps (worst frame {_rfWorst:0} ms); {Starlink.Count(v)} aboard; {stats}");
            _rfFrames = 0;
            _rfWorst = 0;
        }
    }

    // slservice=ALT (km, a service shell's altitude), slincl=DEG: constellation phase 2. The ship on a circular orbit of
    // that inclination, the 58 out (slint/slgap), then the group sent TO SERVICE at x1000; every 10 s a SLSVC line
    // (leader orbit, in service, firing, train: neighbour gaps min/median/max, fps); once all are in service and the
    // gaps settle, one satellite is deorbited (it must burn up), then done
    private static bool _slService, _slsOrbit, _slsStarted, _slsCommanded, _slsDeorbitAsked;
    private static double _slsReleaseWarp = 30;
    private static bool _slsProf, _slsProfStarted, _slsClean;
    // slplan=1: after the first train is in place, a second ship (KJTEST_SL58B) in the same plane at 300 km, 150 deg behind
    // the tail, flies the planner's mission "continue the plane": its group must park, climb and join behind the tail
    private static bool _slPlan, _sp2Spawned, _sp2Placed, _sp2Started;
    private static Vehicle? _sp2;
    private static string? _spTail;
    private static double _sp2At = double.NaN, _spLog, _spDoneAt = double.NaN;
    private static double _slsShellAlt = 480, _slsIncl = 53, _slsLog, _slsDoneAt = double.NaN, _slsDeorbitAt = double.NaN;
    private static string? _slsDeorbitSat;

    private static string PhysicsVehicles()
    {
        var ids = new List<string>();
        foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!x.IsDisposed && !x.Situation.IsOnRails()) ids.Add(x.Id);
        return ids.Count == 0 ? "none" : $"{ids.Count}: " + string.Join(",", ids.Take(6));
    }

    private static void SlServiceFly(Vehicle v, double t)
    {
        if (!_slsOrbit)
        {
            _slsOrbit = true;
            var sv = v.Orbit.StateVectors;
            double r = sv.PositionCci.Length();
            double3 up = sv.PositionCci / r;
            double3 axis = double3.Normalize(new double3(0, 0, 1).Transform(v.Orbit.Parent.GetCcf2Cci()));
            double3 east = double3.Normalize(double3.Cross(axis, up));
            double3 north = double3.Cross(up, east);
            double lat = Math.Asin(Math.Clamp(double3.Dot(up, axis), -1, 1));
            double sinAz = Math.Clamp(Math.Cos(_slsIncl * Math.PI / 180) / Math.Max(1e-6, Math.Cos(lat)), -1, 1);
            double az = Math.Asin(sinAz);
            double3 dir = east * Math.Sin(az) + north * Math.Cos(az);
            var o = Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, dir * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor);
            v.Teleport(o, null, null);
            Util.Config.Current.Starship.StarlinkAutoDeploy = true;
            return;
        }
        if (!_slsStarted && t > 5)
        {
            _slsStarted = true;
            var c = Util.Config.Current.Starship;
            Log.Info($"SLSVC start -> {Starlink.Start(v)}; incl {Constellation.InclinationDeg(v):0.00} deg, shell {_slsShellAlt:0} km; pairs {c.StarlinkPairGap:0}/{c.StarlinkPairInterval:0} s, train spacing {c.StarlinkTrainSpacingKm:0} km");
        }
        if (!_slsStarted) return;
        var groups = Constellation.Groups();
        if (groups.Count == 0) return;
        var (gid, sats) = groups.First();
        if (!_slsCommanded && !Starlink.IsRunning(v) && t > 15)
        {
            _slsCommanded = true;
            var shell = Constellation.Shells.OrderBy(x => Math.Abs(x.AltKm - _slsShellAlt) + Math.Abs(x.InclDeg - _slsIncl)).First();
            ConstellationControl.ToService(gid, sats.Select(x => x.Id), shell);
            if (_slsClean)
            {
                // test only: the save's other vehicles (old rocket stages) go, to see what they cost under warp
                var gone = new List<string>();
                foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                    if (!x.IsDisposed && x != v && !Constellation.TryParse(x.Id, out _, out _) && x is not KittenEva)
                    {
                        gone.Add(x.Id);
                        InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = x, Recovered = true });
                    }
                Log.Info($"SLSVC slclean: removed {gone.Count} other vehicle(s): {string.Join(", ", gone.Take(10))}");
            }
        }
        if (_slsProf && _slsCommanded && !_slsProfStarted && Universe.GetSimulationSpeed() > 999 && Patches.Instance != null)
        {
            _slsProfStarted = true;
            KsaProfiler.Start(Patches.Instance);
            KsaProfiler.Until = Environment.TickCount64 + 60_000;
            Log.Info("SLSVC profiler on for 60 s (raising at x1000)");
        }
        if (_slsCommanded && !(_slPlan && !double.IsNaN(_slsDoneAt)) && !Starlink.Deploying() && Universe.GetSimulationSpeed() < 999 && double.IsNaN(_slsDeorbitAt) && Wall - _slWarpAsked > 1) { _slWarpAsked = Wall; Universe.SetSimulationSpeed(1000, false); }
        // the release at slwarp (default x30, as the pilot flies it: 10-14 "todo debería poder funcionar a x30 o más");
        // the 20/40 s between satellites are game time
        if (!_slsCommanded && t > 6 && Math.Abs(Universe.GetSimulationSpeed() - _slsReleaseWarp) > 0.5 && Wall - _slWarpAsked > 1) { _slWarpAsked = Wall; Universe.SetSimulationSpeed(_slsReleaseWarp, false); }
        if (Wall - _slsLog >= 10)
        {
            double dt = Wall - _slsLog;
            _slsLog = Wall;
            int ok = sats.Count(x => x.State == Constellation.State.InService), firing = sats.Count(x => x.V != null ? SatelliteControl.HallOn(x.V) : x.VS?.Burn != 0);
            // neighbour gaps along the track (km), in the leader's plane
            var leadO = sats[0].Orbit;
            var tNow = Universe.GetElapsedTime();
            var sl = leadO.GetStateVectorsAt(tNow);
            double3 hN = double3.Normalize(double3.Cross(sl.PositionCci, sl.VelocityCci));
            double3 p = double3.Normalize(sl.PositionCci), q = double3.Cross(hN, p);
            double a0 = leadO.SemiMajorAxis;
            var u = sats.Select(x => { var r = x.Orbit.GetStateVectorsAt(tNow).PositionCci; return Math.Atan2(double3.Dot(r, q), double3.Dot(r, p)) * a0 / 1000; }).OrderByDescending(z => z).ToList();
            var gaps = u.Zip(u.Skip(1), (x, y) => x - y).OrderBy(z => z).ToList();
            string gs = gaps.Count > 0 ? $"{gaps[0]:0.0}/{gaps[gaps.Count / 2]:0.0}/{gaps[^1]:0.0}" : "-";
            double eMax = sats.Max(x => x.ApKm - x.PeKm);
            Log.Info($"SLSVC t {t:0} warp x{Universe.GetSimulationSpeed():0}: {_rfFrames / dt:0.0} fps; leader {sats[0].PeKm:0.0} x {sats[0].ApKm:0.0} km; in service {ok}/{sats.Count}, firing {firing}; train {u[0] - u[^1]:0} km, gaps min/med/max {gs} km; worst Ap-Pe {eMax:0.0} km; ship rails {v.Situation.IsOnRails()} ({v.Situation}), attitude {v.FlightComputer.AttitudeMode}/{v.FlightComputer.AttitudeTrackTarget}, rates {v.BodyRates.Length() * 57.3:0.000} deg/s; vehicles in physics: {PhysicsVehicles()}");
            _rfFrames = 0;
            double sp = Util.Config.Current.Starship.StarlinkTrainSpacingKm;
            if (ok == sats.Count && gaps.Count > 0 && gaps[gaps.Count / 2] > sp * 0.7 && gaps[gaps.Count / 2] < sp * 1.3 && gaps[^1] < sp * 2.5 && double.IsNaN(_slsDoneAt)) { _slsDoneAt = Wall; Log.Info("SLSVC all in service, train in place"); }
        }
        if (_slPlan && !double.IsNaN(_slsDoneAt)) { SlPlanStage(v); return; }
        if (!double.IsNaN(_slsDoneAt) && !_slsDeorbitAsked && Wall - _slsDoneAt > 20)
        {
            _slsDeorbitAsked = true;
            _slsDeorbitSat = sats[^1].Id;
            ConstellationControl.Deorbit(_slsDeorbitSat);
            _slsDeorbitAt = Wall;
        }
        if (_slsDeorbitAsked && _slsDeorbitSat != null)
        {
            if (Constellation.Real(_slsDeorbitSat) == null && VirtualConstellation.Find(_slsDeorbitSat) == null) { Log.Info($"SLSVC deorbited satellite gone after {Wall - _slsDeorbitAt:0} s wall"); Finish("slservice done"); }
            else if (Wall - _slsDeorbitAt > 240) Finish("slservice: deorbit not finished");
        }
    }

    private static void SlPlanStage(Vehicle ship1)
    {
        if (!_sp2Spawned)
        {
            _sp2Spawned = true;
            Universe.SetSimulationSpeed(1, false);
            var planes = ConstellationPlanner.Planes();
            var pl = planes.FirstOrDefault();
            if (pl?.Tail == null) { Finish("slplan: no plane in service"); return; }
            _spTail = pl.Tail;
            ConstellationPlanner.Planned = new ConstellationPlanner.Mission
            {
                Shell = pl.Shell, RaanDeg = pl.RaanDeg, Anchor = pl.Tail, InsertionKm = 300, Northbound = true, Label = $"test: continue {pl.Name}",
            };
            Log.Info($"SLPLAN plane {pl.Name}: {pl.Sats.Count} sat, ring {pl.RingFull * 100:0.0}%, tail '{pl.Tail}', head '{pl.Head}'");
            Spawn("KJTEST_SL58B", 300000, _lat, _lon);
            _sp2At = Wall;
            return;
        }
        _sp2 ??= Find("KJTEST_SL58B");
        if (_sp2 == null) { if (Wall - _sp2At > 30) Finish("slplan: ship 2 did not spawn"); return; }
        if (!_sp2Placed)
        {
            // in the tail's plane, 300 km, 150 deg behind it
            _sp2Placed = true;
            var now = Universe.GetElapsedTime();
            var tailOrbit = Constellation.OrbitOf(_spTail!)!;
            var st = tailOrbit.GetStateVectorsAt(now);
            double3 hN = double3.Normalize(double3.Cross(st.PositionCci, st.VelocityCci));
            double3 p = double3.Normalize(st.PositionCci), q = double3.Cross(hN, p);
            double ang = -150 * Math.PI / 180, mu = tailOrbit.Parent.Mu, r = tailOrbit.Parent.MeanRadius + 300_000;
            double3 dir = p * Math.Cos(ang) + q * Math.Sin(ang), vel = double3.Cross(hN, dir) * Math.Sqrt(mu / r);
            _sp2.Teleport(Orbit.CreateFromStateCci(tailOrbit.Parent, now, dir * r, vel, _sp2.Orbit.OrbitLineColor), null, null);
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _sp2.Id });
            _sp2At = Wall;
            Log.Info($"SLPLAN ship 2 '{_sp2.Id}' placed in the plane at 300 km, 150 deg behind the tail");
            return;
        }
        if (!_sp2Started && Wall - _sp2At > 5)
        {
            _sp2Started = true;
            Log.Info($"SLPLAN ship 2 start -> {Starlink.Start(_sp2)}");
        }
        if (!_sp2Started) return;
        double want = Starlink.Deploying() ? Math.Min(_slsReleaseWarp, Starlink.DeployMaxWarp) : 1000;
        if (Math.Abs(Universe.GetSimulationSpeed() - want) > 0.5 && Wall - _slWarpAsked > 1) { _slWarpAsked = Wall; Universe.SetSimulationSpeed(want, false); }
        if (Wall - _spLog < 10) return;
        _spLog = Wall;
        var groups = Constellation.Groups();
        if (!groups.TryGetValue(2, out var g2) || _spTail == null || Constellation.OrbitOf(_spTail) == null) { Log.Info("SLPLAN waiting for group 2"); return; }
        // group 2's front behind the tail, along the track (km)
        var tNow = Universe.GetElapsedTime();
        var tailO = Constellation.OrbitOf(_spTail)!;
        var sa = tailO.GetStateVectorsAt(tNow);
        double3 hA = double3.Normalize(double3.Cross(sa.PositionCci, sa.VelocityCci));
        double3 pA = double3.Normalize(sa.PositionCci), qA = double3.Cross(hA, pA);
        double aT = tailO.SemiMajorAxis;
        var behind = g2.Select(x => { var rr = x.Orbit.GetStateVectorsAt(tNow).PositionCci; return -Math.Atan2(double3.Dot(rr, qA), double3.Dot(rr, pA)) * aT / 1000; }).OrderBy(z => z).ToList();
        int ok2 = g2.Count(x => x.State == Constellation.State.InService);
        double sp = Util.Config.Current.Starship.StarlinkTrainSpacingKm;
        double gap = Util.Config.Current.Starship.StarlinkTrainGapKm;
        Log.Info($"SLPLAN t {Wall - _sp2At:0} warp x{Universe.GetSimulationSpeed():0}: group 2 {g2.Count} sat, in service {ok2}, alt {g2[0].PeKm:0}-{g2[0].ApKm:0} km; behind the tail: front {behind[0]:0} km, back {behind[^1]:0} km (want {gap:0}..{gap + sp * (g2.Count - 1):0}); {_rfFrames / 10.0:0} fps");
        _rfFrames = 0;
        if (ok2 == g2.Count && Math.Abs(behind[0] - gap) < 15 && Math.Abs(behind[^1] - (gap + sp * (g2.Count - 1))) < 60)
        {
            if (double.IsNaN(_spDoneAt)) { _spDoneAt = Wall; Log.Info("SLPLAN group 2 in place behind the tail; 60 s more for the fps"); }
            else if (Wall - _spDoneAt > 60) Finish("slplan done: group 2 joined behind the tail");
        }
    }

    // cargotest=1 (with KJ_CARGO landing, manual=1): the whole of it with no hands: once down UNLOAD, the 4 units take the crate, 15 m away, set it down, TAKE BACK. CARGOTEST lines
    // with the heights every 5 s, a screenshot at each stage, and the game ends by itself.
    private static bool _cargoTest;
    private static int _ctStage;
    private static double _ctAt, _ctLog, _ctStill = double.NaN;
    // the first crate goes by blueprint (11-06): turned 90 degrees, set down by the team itself; measured against it at the end
    private static double3 _ctPlaceAt, _ctPlaceY;
    private static Vehicle? _ctPlaced;
    private static double _ctWarp = 1;
    // ctreload=1: in the middle of the carry to the blueprint the game is saved and loaded again; the team must carry on and finish (user 11-06)
    private static bool _ctReload;
    // ctsweep=1: the first crate goes far (120 m) and its team is carried through x1 x2 x3 x4 x5, 4 real s each: how far they come off their places and how long KSA's steps are.
    // Stops at the first level that pulls a unit 0.6 m off: back to x1 (11-06: measure, do not guess)
    private static bool _ctSweep;
    private static int _swLevel = -1;
    private static double _swAt, _swOff, _swSunk;
    private static readonly double[] SwLevels = { 1, 2, 3, 4, 5 };

    private static void SweepTick(StarAntCarry.Job job, List<Vehicle> ants)
    {
        if (_swLevel >= SwLevels.Length) return;
        if (_swLevel < 0)
        {
            if (!(job.Stage == StarAntCarry.Stage.Carry && job.HasGoal && !job.HasWay)) return;
            _swLevel = 0; _swAt = Wall; _swOff = 0; _swSunk = 9; StarAnt.MaxDt = 0;
            Log.Info("CARGOTEST sweep: start, on open ground");
        }
        double level = SwLevels[_swLevel];
        StarAntRail.TestTeamCap = level;
        if (Math.Abs(Universe.GetSimulationSpeed() - level) > 0.5) Universe.SetSimulationSpeed(level, false);
        _swOff = Math.Max(_swOff, StarAntCarry.MaxOff(job));
        foreach (Vehicle a in ants)
            if (a.Parent is Celestial c)
            {
                double3 at = StarAnt.CcfOf(a);
                double over = at.Length() - c.MeanRadius - c.GetTerrainHeightFromDirCcf(double3.Normalize(at), true);
                _swSunk = Math.Min(_swSunk, over);
            }
        bool bad = _swOff > 0.6;
        if (Wall - _swAt < 4 && !bad && job.HasGoal) return;
        Log.Info(FormattableString.Invariant($"CARGOTEST sweep x{level:0}: worst off its place {_swOff:0.000} m, lowest centre over the ground {_swSunk:0.000} m, longest physics step {StarAnt.MaxDt:0.0000} s{(bad ? " - TOO FAR, stopped" : "")}{(!job.HasGoal ? " (arrived)" : "")}"));
        if (bad || !job.HasGoal)
        {
            _swLevel = SwLevels.Length;
            StarAntRail.TestTeamCap = double.NaN;
            Universe.SetSimulationSpeed(1, false);
            return;
        }
        _swLevel++;
        _swAt = Wall; _swOff = 0; _swSunk = 9; StarAnt.MaxDt = 0;
        if (_swLevel >= SwLevels.Length) { StarAntRail.TestTeamCap = double.NaN; Universe.SetSimulationSpeed(1, false); Log.Info("CARGOTEST sweep: done"); }
    }
    private static int _ctRl;
    private static double _ctRlAt;
    private static string _ctPlacedId = "";

    private static readonly HashSet<string> _ctShots = new();

    private static void CtShot(string name)
    {
        if (!_ctShots.Add(name)) return;
        try { AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" }); } catch { }
        Log.Info($"CARGOTEST screenshot: {name}");
    }

    private static readonly Dictionary<string, int> _ctFail = new();
    private static int _ctChecks;

    private static void CtCheck(bool ok, string what, string detail)
    {
        _ctChecks++;
        if (ok) return;
        _ctFail.TryGetValue(what, out int n);
        _ctFail[what] = n + 1;
        if (n == 0) Log.Warn($"CARGOTEST FAIL {what}: {detail}");
    }

    // no jumps (user 11-06: "sin tp ni cosas raras"): each unit and crate moves at most what its speed allows in the game time since the last frame
    private static readonly Dictionary<string, (double3 at, double t)> _ctLast = new();
    private const double CtJumpM = 0.5, CtMaxMs = 3.2;

    private static void CtNoJump(Vehicle k)
    {
        double now = KsaBridge.Now;
        double3 at = StarAnt.CcfOf(k);
        if (_ctLast.TryGetValue(k.Id, out var last) && now > last.t)
        {
            double moved = (at - last.at).Length(), allowed = CtMaxMs * (now - last.t) + CtJumpM;
            CtCheck(moved <= allowed, "a jump", FormattableString.Invariant($"'{k.Id}' {moved:0.00} m in {now - last.t:0.00} s of game time (rail {StarAntRail.Engaged}, warp x{Universe.GetSimulationSpeed():0})"));
        }
        _ctLast[k.Id] = (at, now);
    }

    /// <summary>Every frame: what the user has seen go wrong, measured.</summary>
    private static void CtWatch(Vehicle ship, List<Vehicle> ants)
    {
        foreach (Vehicle a in ants) CtNoJump(a);
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!k.IsDisposed && CargoLift.IsCrate(k)) CtNoJump(k);
        foreach (Vehicle a in ants)
        {
            if (a.Parent is not Celestial c) continue;
            double3 at = StarAnt.CcfOf(a);
            double r = at.Length();
            double terrain = c.GetTerrainHeightFromDirCcf(at / r, true);
            double ground = CargoLift.FloorAt(at, out double fl) ? Math.Max(fl, terrain) : terrain;
            double over = r - c.MeanRadius - ground;
            StarAntCarry.Job? job = StarAntCarry.OfAnt(a);
            bool rider = job?.Stage == StarAntCarry.Stage.Rider;
            // the centre of mass stands 0.125 m over the belly: under 0.10 m the belly is in the ground
            if (job?.Stage == StarAntCarry.Stage.Lift) continue;   // the first moments after being created, under the crate
            if (job == null && _ctStage is 1 or 7) continue;   // just created, under their crate, before LIFT
            if (!rider) CtCheck(over > 0.10, "sunk or under the platform", FormattableString.Invariant($"'{a.Id}' {over:0.00} m over the ground, stage {job?.Stage}"));
            if (!rider && job == null && CargoLift.Time(ship) < CargoLiftGeo.Lowered) continue;   // taken up: it goes aboard this very frame
            if (!rider) CtCheck(over < 0.75, "flying", FormattableString.Invariant($"'{a.Id}' {over:0.00} m over the ground, stage {job?.Stage}"));
        }
        for (int i = 0; i < ants.Count; i++)
        {
            if (StarAntCarry.OfAnt(ants[i]) is { } ji && ji.Stage != StarAntCarry.Stage.Approach) continue;
            double3 pi = StarAnt.CcfOf(ants[i]);
            for (int k = i + 1; k < ants.Count; k++)
            {
                if (StarAntCarry.OfAnt(ants[k]) is { } jk && jk.Stage != StarAntCarry.Stage.Approach) continue;
                CtCheck((pi - StarAnt.CcfOf(ants[k])).Length() > 1.05, "two units touching", FormattableString.Invariant($"'{ants[i].Id}' and '{ants[k].Id}' {(pi - StarAnt.CcfOf(ants[k])).Length():0.00} m"));
            }
            foreach (Vehicle cr in Universe.CurrentSystem!.All.OfType<Vehicle>())
            {
                if (cr.IsDisposed || !CargoLift.IsCrate(cr)) continue;
                doubleQuat q = StarAnt.Body2Ccf(cr);
                double3 d = pi - StarAnt.CcfOf(cr);
                double oy = Math.Abs(double3.Dot(d, new double3(0, 1, 0).Transform(q))), oz = Math.Abs(double3.Dot(d, new double3(0, 0, 1).Transform(q)));
                // standing under it is where they travel, and where they stay until LIFT: going in is the fault
                if (StarAnt.IsMoving(ants[i])) CtCheck(oy > 2.6 || oz > 1.35, "a free unit into a crate", FormattableString.Invariant($"'{ants[i].Id}' {oy:0.00} {oz:0.00} m from its middle"));
            }
        }
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!k.IsDisposed && CargoLift.IsCrate(k)) CtCheck(StarAntCarry.MovedSince(k) < 0.03, "a crate moved after being set down", FormattableString.Invariant($"'{k.Id}' {StarAntCarry.MovedSince(k):0.000} m"));
        foreach (StarAntCarry.Job j in StarAntCarry.Jobs)
        {
            bool locked = j.Stage is StarAntCarry.Stage.Carry or StarAntCarry.Stage.Rider or StarAntCarry.Stage.Lower;
            if (locked) CtCheck(StarAntCarry.MaxOff(j) < 0.5, "a unit off its place while locked", FormattableString.Invariant($"{StarAntCarry.MaxOff(j):0.00} m, stage {j.Stage}"));
            if (j.Stage == StarAntCarry.Stage.Rider) CtCheck(j.Ants.All(a => !a.Situation.IsOnRails()), "a rider parked", "");
            // a place on it is at most 1.25 and 0.6 m from its middle
            if (j.Stage == StarAntCarry.Stage.Rider) CtCheck(StarAntCarry.RiderFromPlatform(j) < 1.6, "a rider off the platform", FormattableString.Invariant($"{StarAntCarry.RiderFromPlatform(j):0.00} m from its middle"));
        }
    }

    private static void CtNext(int stage)
    {
        _ctStage = stage;
        _ctAt = Wall;
    }

    private static void CargoTestTick()
    {
        if (Universe.CurrentSystem == null) return;
        Vehicle? ship = null, crate = null;
        var ants = new List<Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (k is KittenEva || k.IsDisposed) continue;
            if (CargoLift.Has(k)) ship = k;
            else if (CargoLift.IsCrate(k)) { if (crate == null || StarAntCarry.OfCrate(k) != null || (StarAntCarry.OfCrate(crate) == null && k.Id.EndsWith("2", StringComparison.Ordinal))) crate = k; }
            else if (StarAnt.Is(k)) ants.Add(k);
        }
        if (ship == null) return;
        double since = Wall - _ctAt;
        if (_ctStage > 0 && !(_ctRl == 2 && Wall - _ctRlAt < 6)) CtWatch(ship, ants);
        // as a player pressing the warp key: as high as it is let go, no higher (the cap is the teams')
        double ctWant = Math.Min(_ctWarp, StarAntCarry.WarpCap);
        if (_ctStage > 0 && _ctStage < 9 && _ctWarp > 1 && Math.Abs(Universe.GetSimulationSpeed() - ctWant) > 0.5) Universe.SetSimulationSpeed(ctWant, false);
        StarAntCarry.Job? job = crate != null ? StarAntCarry.OfCrate(crate) : null;
        if (_ctStage > 0 && Wall >= _ctLog)
        {
            _ctLog = Wall + 5;
            StarAntCarry.Job? shown = job ?? StarAntCarry.BoardingOf(ship);
            string line = $"CARGOTEST stage {_ctStage} t {since:0} warp x{Universe.GetSimulationSpeed():0.0} lift dt {StarAnt.MaxDt:0.000}: lift {CargoLift.Text(ship)}, {CargoLift.AutoText(ship)}; aboard {CargoLift.AntsAboard(ship)}; out {ants.Count}; job {(shown != null ? shown.Stage.ToString() + FormattableString.Invariant($" line {shown.Line:0.00} off {StarAntCarry.MaxOff(shown):0.00} ") + StarAntCarry.Text(shown) : "none")}";
            if (crate != null) line += FormattableString.Invariant($"; crate radar {crate.GetRadarAltitude():0.00}");
            foreach (Vehicle a in ants)
                line += FormattableString.Invariant($" | {a.Id[^1]}: radar {a.GetRadarAltitude():0.00} ride {StarAnt.RideOf(a):0.00} rails {a.Situation.IsOnRails()} {StarAnt.WheelText(a)}");
            Log.Info(line);
        }
        switch (_ctStage)
        {
            case 0:     // landed
                if (KsaBridge.OnGround(ship) && ship.GetSurfaceSpeed() < 0.2)
                {
                    if (double.IsNaN(_ctStill)) _ctStill = Wall;
                    if (Wall - _ctStill > 5)
                    {
                        StarAntRts.TestView(ship);
                        Log.Info($"CARGOTEST unload: {CargoLift.Unload(ship)}");
                        Universe.SetSimulationSpeed(10, false);
                        CtNext(1);
                    }
                }
                else _ctStill = double.NaN;
                break;
            case 1:     // down, with crate and units on it: LIFT, and off by the ramp
            case 7:
                if (since > 60) CtShot($"lift on its way {_ctStage}");
                if (crate != null && job == null && ants.Count >= 4 && CargoLift.AutoText(ship).Length == 0 && since > 3)
                    Log.Info($"CARGOTEST lift: {StarAntCarry.Start(crate, ants)}");
                else if (crate != null && job is { Stage: StarAntCarry.Stage.Carry, HasGoal: false })
                {
                    CtShot($"lifted {_ctStage}");
                    if (_ctStage == 1)
                    {
                        // the blueprint: 12 m out, 6 m along, its long side across the way it was (90 degrees)
                        _ctPlaceAt = job.Pose + job.Z * (_ctSweep ? 120 : 12) + job.Y * 6;
                        _ctPlaceY = job.Z;
                        _ctPlaced = crate;
                        _ctPlacedId = crate.Id;
                        StarAntCarry.SendPlace(job, _ctPlaceAt, _ctPlaceY);
                        Log.Info("CARGOTEST blueprint given");
                    }
                    // like a right click: straight out, it turns, drives, waits
                    else StarAntCarry.Send(job, job.Pose + job.Z * 12 + job.Y * -6);
                    CtNext(_ctStage == 1 ? 2 : 8);
                }
                else if (since > 400) { CtCheck(false, "never came out", $"stage {_ctStage}"); CtShot("never came out"); CtNext(9); }
                break;
            case 2:     // there: SET DOWN
                if (since > 8) CtShot("carrying");
                if (_ctSweep && job != null) SweepTick(job, ants);
                if (_ctReload)
                {
                    if (_ctRl == 0 && since > 6 && job is { Stage: StarAntCarry.Stage.Carry, HasPlace: true, HasGoal: true })
                    {
                        GameSaves.MakeUncompressedSave("kjcargo_test");
                        Log.Info($"CARGOTEST reload: saved mid-carry ({StarAntCarry.Text(job)})");
                        _ctRl = 1; _ctRlAt = Wall;
                    }
                    else if (_ctRl == 1 && Wall - _ctRlAt > 2)
                    {
                        GameSaves.LoadSaveGame("kjcargo_test");
                        _ctLast.Clear();
                        Log.Info("CARGOTEST reload: loading");
                        _ctRl = 2; _ctRlAt = Wall;
                        break;
                    }
                    else if (_ctRl == 2)
                    {
                        if (Wall - _ctRlAt < 12) break;
                        _ctPlaced = crate != null && crate.Id == _ctPlacedId ? crate : null;
                        // still on its way with the blueprint, or already setting it down (it got there in the 12 s)
                        CtCheck(job is { HasPlace: true } or { Stage: >= StarAntCarry.Stage.Lower }, "the team lost on reload", job == null ? "no team" : $"stage {job.Stage}, blueprint {job.HasPlace}");
                        Log.Info($"CARGOTEST reload: back, team {(job == null ? "none" : job.Stage + (job.HasPlace ? " with its blueprint" : " NO blueprint"))}, units out {ants.Count}, aboard {CargoLift.AntsAboard(ship)}");
                        _ctRl = 3;
                    }
                    if (_ctRl is 1 or 2) break;
                }
                if (job is { Stage: StarAntCarry.Stage.Carry, HasGoal: false, HasPlace: false }) { CtCheck(false, "blueprint lost before the set-down", ""); StarAntCarry.SetDown(job); }
                if (job is { Aligning: true }) CtShot("turning onto the blueprint");
                if (job == null)
                {
                    CtShot("set down");
                    if (_ctPlaced is { IsDisposed: false } pc && pc.Parent is Celestial pcb)
                    {
                        // the middle of its base (its centre of mass is ~1.5 m up: tilted 3 degrees it reads 8 cm off)
                        double3 at0 = StarAnt.CcfOf(pc) - new double3(1, 0, 0).Transform(StarAnt.Body2Ccf(pc)) * pc.CenterOfMassAsmb.X, up0 = double3.Normalize(at0), d0 = at0 - _ctPlaceAt;
                        double off = (d0 - up0 * double3.Dot(d0, up0)).Length();
                        double3 y0 = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(pc));
                        double c0 = Math.Abs(double3.Dot(double3.Normalize(y0 - up0 * double3.Dot(y0, up0)), double3.Normalize(_ctPlaceY - up0 * double3.Dot(_ctPlaceY, up0))));
                        double deg = Math.Acos(Math.Clamp(c0, -1, 1)) * 180 / Math.PI;
                        Log.Info(FormattableString.Invariant($"CARGOTEST blueprint: crate {off * 100:0.0} cm and {deg:0.00} deg off it"));
                        CtCheck(off < 0.15, "crate off its blueprint", FormattableString.Invariant($"{off:0.000} m"));
                        CtCheck(deg < 2, "crate turned off its blueprint", FormattableString.Invariant($"{deg:0.00} deg"));
                    }
                    // the way round: to the far side of the crate they have just left, all four at once
                    double3 mid = ants.Aggregate(double3.Zero, (acc, u) => acc + StarAnt.CcfOf(u)) / ants.Count;
                    double3 at = StarAnt.CcfOf(crate!);
                    StarAntRts.Send(at + (at - mid) * 1.6, ants);
                    Log.Info("CARGOTEST round the crate");
                    CtNext(5);
                }
                else if (since > (_ctSweep ? 400 : 150)) { CtCheck(false, "never set it down", ""); CtShot("never set it down"); CtNext(9); }
                break;
            case 5:     // they get round it, not through it, not into each other
                if (since > 10) CtShot("going round");
                if (ants.All(u => StarAnt.OrderOf(u) == null))
                {
                    CtShot("round the crate");
                    Log.Info($"CARGOTEST round the crate in {since:0} s; take back: {CargoLift.Recover(ship, ants)}");
                    CtNext(3);
                }
                else if (since > 90) { CtCheck(false, "never got round the crate", ""); CtShot("never got round"); CtNext(9); }
                break;
            case 3:     // back aboard, by itself
                if (CargoLift.CanRaise(ship))
                {
                    CtShot("on the platform");
                    CargoLift.Raise(ship);
                }
                if (StarAntCarry.BoardingOf(ship)?.Stage == StarAntCarry.Stage.Rider && CargoLift.Time(ship) < CargoLiftGeo.End - 40) CtShot("going up");
                if (CargoLift.AntsAboard(ship) >= 4)
                {
                    CtShot("aboard");
                    Log.Info($"CARGOTEST aboard after {since:0} s");
                    CtNext(4);
                }
                else if (since > 400) { CtCheck(false, "never got back aboard", ""); CtShot("never got back aboard"); CtNext(9); }
                break;
            case 4:     // the lift back in, and the next one when the player says
                if (!CargoLift.Moving(ship))
                {
                    Log.Info($"CARGOTEST unload 2: {CargoLift.Unload(ship)}");
                    CtNext(7);
                }
                break;
            case 8:     // the second crate down: nothing left to fetch, the units stay out
                if (since > 8) CtShot("carrying 2");
                if (job is { Stage: StarAntCarry.Stage.Carry, HasGoal: false }) StarAntCarry.SetDown(job);
                if (job == null)
                {
                    CtShot("the end");
                    CtNext(9);
                }
                else if (since > 150) { CtCheck(false, "never set the second one down", ""); CtShot("never set the second one down"); CtNext(9); }
                break;
            case 9:
                if (since > 5)
                {
                    Log.Info(_ctFail.Count == 0
                        ? $"CARGOTEST RESULT: PASS, {_ctChecks} checks"
                        : $"CARGOTEST RESULT: FAIL, {_ctChecks} checks: {string.Join("; ", _ctFail.Select(kv => $"{kv.Key} x{kv.Value}"))}");
                    Log.Info("CARGOTEST done");
                    Environment.Exit(0);
                }
                break;
        }
    }

    // antperf=1 (with part=KJ_ANT on the Moon): real screen fps with 1, 5 and 20 StarAnts (antperf=N: only with N): 20 s to settle, 15 s parked, 15 s all driving. ANTPERF lines
    private static bool _antPerf, _apHold, _apBatch;   // antbatch=1: 100 more at a time up to 1000, each hundred left to park and measured parked; only the last one drives
    private static int[] ApCounts = { 1, 5, 20 };
    private static int _apLevel, _apStage, _apMade = 1;
    private static double _apAt;

    private static void AntPerfFly(Vehicle v)
    {
        VirtualAnts.Keep = v;
        double since = Wall - _apAt;
        switch (_apStage)
        {
            case 0:
                while (_apMade < ApCounts[_apLevel]) AntPerfSpawn(v, _apMade++);
                if (v.IsDisposed) { Finish("antperf: the test unit is gone"); return; }
                _apStage = 1; _apAt = Wall;
                break;
            case 1:
                if (since > 10)
                {
                    AntPerfLog(_apHold ? "playing" : "settling", since);
                    _apAt = Wall;
                    if (!_apHold) _apStage = 2;
                }
                break;
            case 2:
                if (since > 15)
                {
                    AntPerfLog("parked", since);
                    if (_apBatch && _apLevel < ApCounts.Length - 1) { _apLevel++; _apStage = 0; break; }
                    if (_apBatch) { _apLevel = ApCounts.Length; _apStage = 5; _apAt = Wall; break; }
                    StarAnt.TestAhead = 1; _apStage = 3; _apAt = Wall;
                }
                break;
            case 3:
                if (since > 5) { _apStage = 4; _apAt = Wall; _rfFrames = 0; _rfWorst = 0; }
                break;
            case 4:
                if (since > 15) { AntPerfLog("driving", since); StarAnt.TestAhead = 0; _apStage = 5; _apAt = Wall; }
                break;
            case 5:
                if (since > 8)
                {
                    if (++_apLevel < ApCounts.Length) { _apStage = 0; break; }
                    _apLevel = ApCounts.Length - 1;
                    AntPerfLog("stopped, before warp", since);
                    Universe.SetSimulationSpeed(100, false);
                    _apStage = 6; _apAt = Wall;
                }
                break;
            case 6:
                if (since > 15) { AntPerfLog($"warp x{Universe.GetSimulationSpeed():0}", since); Universe.SetSimulationSpeed(1, false); _apStage = 7; _apAt = Wall; }
                break;
            case 7:
                if (since > 6) { AntPerfLog("after warp", since); StarAnt.TestAhead = 1; _apStage = 8; _apAt = Wall; }
                break;
            default:
                if (since > 8) { AntPerfLog("driving after warp", since); StarAnt.TestAhead = 0; Finish("antperf done"); }
                break;
        }
    }

    private static void AntPerfLog(string phase, double since)
    {
        int n = 0, bubble = 0, rails = 0, moving = 0, contact = 0, asleep = 0, below = 0, wantPark = 0;
        double maxMotion = 0;
        double low = double.MaxValue, high = double.MinValue;
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (!StarAnt.Is(k)) continue;
            n++;
            if (k.HasPhysicsBubble) bubble++;
            if (k.Situation.IsOnRails()) rails++;
            if (k.GetSurfaceSpeed() > 1) moving++;
            if (k.Situation.HasTerrainContact()) contact++;
            if (HlsPark.IsParked(k) || k.Situation.IsOnRails()) asleep++;
            if (k.GetRadarAltitude() < 0.05) below++;
            var (asking, motion) = StarAnt.RestState(k);
            if (asking) wantPark++;
            maxMotion = Math.Max(maxMotion, motion);
            double alt = k.GetRadarAltitude();
            low = Math.Min(low, alt);
            high = Math.Max(high, alt);
        }
        Log.Info(FormattableString.Invariant($"ANTPERF {n} real + {VirtualAnts.Count} virtual {phase}: {_rfFrames / since:0.0} fps, worst frame {_rfWorst:0} ms; {bubble} with physics, {rails} on rails, {moving} moving over 1 m/s + {VirtualAnts.Moving} virtual moving; terrain contact {contact}, radar {low:0.00}..{high:0.00} m, {below} under 5 cm, {asleep} asleep, {wantPark} asking to park, most motion {maxMotion:0.000}, longest step {StarAnt.MaxDt:0.000} s"));
        StarAnt.MaxDt = 0;
        _rfFrames = 0; _rfWorst = 0;
    }

    private static void AntPerfSpawn(Vehicle v, int k)
    {
        if (v.Parent is not Celestial c) return;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(StarAntGeo.Part);
        if (tpl == null) { Finish("antperf: no part"); return; }
        var root = new Part(tpl.Id, tpl);
        PartTree tree = root.CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        var (min, max) = tree.ComputeBoundingBoxAsmb();
        // a grid to the unit's side, all pointing the same way: when they drive they do not meet
        int cols = (int)Math.Ceiling(Math.Sqrt(ApCounts[^1]));
        doubleQuat cci2cce = c.GetCci2Cce();
        double3 yCci = new double3(0, 1, 0).Transform(v.Body2Cce).Transform(cci2cce.Inverse());
        double3 zCci = new double3(0, 0, 1).Transform(v.Body2Cce).Transform(cci2cce.Inverse());
        double3 at = v.Orbit.StateVectors.PositionCci + zCci * (2.5 * ((k - 1) % cols + 1)) + yCci * (3.0 * ((k - 1) / cols));
        var (lat, lon) = KsaBridge.LatLonOf(c, KsaBridge.V(at));
        var st = Vehicle.GetInitialKinematicStateForLocation(c, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
        double3 wanted = new double3(0, 1, 0).Transform(v.Body2Cce).Transform(st.Body2Cce.Inverse());
        doubleQuat yaw = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(wanted.Z, wanted.Y));
        st.Body2Cce = st.Body2Cce * yaw;
        st.BodyRates = st.BodyRates.Transform(yaw.Inverse());
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = $"KJ_ANT unit {k}",
            Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = st.Orbit, Root = tree.Root,
        });
    }

    // slscale=N (default 100): how many Starlinks in orbit the game holds. Batches of N open satellites (KJTEST_SAT),
    // each batch a train in its own plane (480 km / 53 deg, 15 km apart, RAAN 30 deg apart), named Starlink3-90-kkk;
    // after each: 20 s at x1 and 20 s at x1000, real screen fps (SLSCALE line); ends when x1000 stays under 20 fps
    private static bool _slScale, _scOrbit, _scClean;
    private static int _scBatch = 100, _scCount, _scStage, _scProfAt = -1;
    private static double _scWarp = 1000;
    private static readonly HashSet<Vehicle> _scOpened = new();
    private static double _scAt, _scFps1, _scWorst1;

    private static void SlScaleFly(Vehicle v, double t)
    {
        if (!_scOrbit)
        {
            _scOrbit = true;
            ScalePlace(v, 0, 0);
            return;
        }
        if (!_scClean && t > 3)
        {
            _scClean = true;
            int n = 0;
            foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (!x.IsDisposed && x != v && x is not KittenEva) { n++; InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = x, Recovered = true }); }
            Log.Info($"SLSCALE removed {n} other vehicle(s) of the save");
            _scStage = 0;
            _scAt = Wall;
            return;
        }
        if (!_scClean) return;
        double since = Wall - _scAt;
        switch (_scStage)
        {
            case 0:   // spawn a batch at x1
                if (Math.Abs(Universe.GetSimulationSpeed() - 1) > 0.5) Universe.SetSimulationSpeed(1, false);
                ScaleSpawn(v, _scBatch);
                _scStage = 1; _scAt = Wall;
                break;
            case 1:   // they appear: set open at once (no unfolding), as a save loads an open satellite
                foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                    if (!x.IsDisposed && x.Id.StartsWith("Starlink3-90-", StringComparison.Ordinal) && _scOpened.Add(x))
                        foreach (KeyframeAnimationModule an in x.Parts.Modules.Get<KeyframeAnimationModule>())
                        {
                            float d = an.Shared.Duration;
                            an.ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = d, TimeCurrent = d }, x.Parts.States);
                        }
                if (since > 10) { _scStage = 2; _scAt = Wall; _rfFrames = 0; _rfWorst = 0; }
                break;
            case 2:   // 20 s at x1
                if (since > 20)
                {
                    _scFps1 = _rfFrames / since; _scWorst1 = _rfWorst;
                    Universe.SetSimulationSpeed(_scWarp, false);
                    _scStage = 3; _scAt = Wall;
                }
                break;
            case 3:   // settle at x1000
                if (Math.Abs(Universe.GetSimulationSpeed() - _scWarp) > 0.5 && since > 1) Universe.SetSimulationSpeed(_scWarp, false);
                if (since > 5) { _scStage = 4; _scAt = Wall; _rfFrames = 0; _rfWorst = 0; }
                break;
            case 4:   // 20 s at x1000
                if (_scProfAt > 0 && _scCount >= _scProfAt && !KsaProfiler.Active && Patches.Instance != null)
                {
                    KsaProfiler.Start(Patches.Instance);
                    KsaProfiler.Until = Environment.TickCount64 + 20_000;
                    Log.Info($"SLSCALE profiler on for 20 s at {_scCount} satellites, x1000");
                }
                if (since > 20)
                {
                    double f1000 = _rfFrames / since;
                    int open = 0, onRails = 0, n = 0;
                    foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                        if (!x.IsDisposed && x.Id.StartsWith("Starlink3-90-", StringComparison.Ordinal)) { n++; if (SatelliteControl.IsDeployed(x)) open++; if (x.Situation.IsOnRails()) onRails++; }
                    Log.Info($"SLSCALE {n} satellites ({open} open, {onRails} on rails): x1 {_scFps1:0.0} fps (worst frame {_scWorst1:0} ms), x{_scWarp:0} {f1000:0.0} fps (worst frame {_rfWorst:0} ms, warp held x{Universe.GetSimulationSpeed():0})");
                    if (f1000 < 20 && _scFps1 < 20) { Finish($"slscale done: under 20 fps at x1 and x{_scWarp:0} with {n} satellites"); return; }
                    if (_scCount >= 2000) { Finish("slscale done: 2000 satellites"); return; }
                    _scStage = 0; _scAt = Wall;
                }
                break;
        }
    }

    // slvirt=N: N virtual satellites (VirtualConstellation) in a 480 km / 53 deg shell, trains of 15 km in planes 5 deg apart;
    // the flown vehicle is a real open Starlink (its glint is the template). 20 s at x1, 20 s at x30, screenshots
    private static bool _slVirt;
    private static int _vtCount, _vtStage;
    /// <summary>slhold=1: after the measures the game stays open at x1 (the user takes pictures, then it is closed).</summary>
    private static bool _vtHold;
    /// <summary>slhold=2: straight to the hold once the satellites exist (no measures, pictures or map: the user plays).</summary>
    private static bool _vtHoldDirect;
    // slsave=N: N virtual satellites, the game saved ("kjvirt_test"), the list replaced by 3 wrong ones, the save loaded:
    // the same N names back, the same place at the same time, on the loaded system's planet, and FLY works on one
    private static bool _vtSave;
    private static double _svT;
    private static string _svId = "";
    private static double3 _svPos;
    private static List<string> _svIds = new();
    private static Astronomical? _svParentBefore;

    private static void SlSaveCheck()
    {
        double since = Wall - _vtAt;
        switch (_vtStage)
        {
            case 10:
                if (since < 3) break;
                var vs = VirtualConstellation.All[VirtualConstellation.All.Count / 2];
                _svId = vs.Id;
                var now = Universe.GetElapsedTime();
                _svT = now.Seconds();
                _svPos = vs.Orbit.GetStateVectorsAt(now).PositionCci;
                _svParentBefore = vs.Orbit.Parent as Astronomical;
                _svIds = VirtualConstellation.All.Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
                GameSaves.MakeUncompressedSave("kjvirt_test");
                Log.Info($"SLSAVE saved {_svIds.Count} virtual, sample '{_svId}' at t {_svT:0.0}");
                // something else in the list: the load must replace it, not add to it
                var o = vs.Orbit;
                VirtualConstellation.Clear();
                for (int i = 0; i < 3; i++)
                    VirtualConstellation.Add(new VirtualConstellation.VSat { Id = $"Starlink3-99-{i + 1:00}", Orbit = o });
                _vtStage = 11; _vtAt = Wall;
                break;
            case 11:
                if (since < 2) break;
                Log.Info($"SLSAVE before load: {VirtualConstellation.All.Count} virtual");
                GameSaves.LoadSaveGame("kjvirt_test");
                _vtStage = 12; _vtAt = Wall;
                break;
            case 12:
                if (since < 8) break;
                var ids = VirtualConstellation.All.Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
                bool same = ids.SequenceEqual(_svIds);
                var s2 = VirtualConstellation.Find(_svId);
                string where = "missing";
                if (s2 != null)
                {
                    double3 p2 = s2.Orbit.GetStateVectorsAt(UniverseTime.Zero + _svT).PositionCci;
                    var earth = Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(s2.Orbit.Parent.Id, out Astronomical? e) ? e : null;
                    where = $"position error {(p2 - _svPos).Length():0.000} m, parent '{s2.Orbit.Parent.Id}' is the loaded system's: {ReferenceEquals(earth, s2.Orbit.Parent)}, same object as before load: {ReferenceEquals(_svParentBefore, s2.Orbit.Parent)}";
                }
                Log.Info($"SLSAVE after load: {ids.Count} virtual (saved {_svIds.Count}), same names {same}, wrong ones gone {VirtualConstellation.Find("Starlink3-99-01") == null}; sample {where}; time now {Universe.GetElapsedTime().Seconds():0.0}");
                VirtualConstellation.Fly(_svId);
                _vtStage = 13; _vtAt = Wall;
                break;
            case 13:
                if (since < 5) break;
                Log.Info($"SLSAVE fly after load: controlled '{Program.ControlledVehicle?.Id}', camera on '{(Program.MainViewport.BaseCamera.Following as Astronomical)?.Id}'");
                Finish("slsave done");
                break;
        }
    }

    // slcam=N: N virtual V3C (with cameras); KittenCam (by reflection, as its window does) opens a feed on a far one:
    // made real, the feed opens, still open 20 s later; feed closed: the satellite turns virtual again
    private static bool _vtCam;
    /// <summary>slsso=N (12-13): the satellites as SpaceX's orbital AI data centres - dawn-dusk sun-synchronous shells.</summary>
    private static bool _vtSso;
    private static string _camId = "";

    private static object? KittenCam(string type, string method, params object[] args)
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = a.GetType("KittenCam." + type);
            if (t == null) continue;
            var m = t.GetMethod(method, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return m?.Invoke(null, args);
        }
        Log.Info($"SLCAM KittenCam.{type}.{method} not found");
        return null;
    }

    private static int OpenFeeds()
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = a.GetType("KittenCam.Feeds");
            if (t == null) continue;
            var f = t.GetField("Open", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return f?.GetValue(null) is System.Collections.ICollection c ? c.Count : -1;
        }
        return -1;
    }

    private static void SlCamCheck()
    {
        double since = Wall - _vtAt;
        string state() => Constellation.Real(_camId) != null ? "real" : VirtualConstellation.Find(_camId) != null ? "virtual" : "being made real";
        switch (_vtStage)
        {
            case 20:
                if (since < 3) break;
                var list = (List<string>?)KittenCam("Virtuals", "CameraSatellites") ?? new List<string>();
                _camId = list.Count > 0 ? list[list.Count / 2] : "";
                Log.Info($"SLCAM KittenCam lists {list.Count} far satellites with cameras; opening a feed on '{_camId}' ({state()})");
                KittenCam("Virtuals", "Open", _camId, false);
                _vtStage = 21; _vtAt = Wall;
                break;
            case 21:
                if (since < 5) break;
                Log.Info($"SLCAM after 5 s: '{_camId}' {state()}, feeds open {OpenFeeds()}");
                _vtStage = 22; _vtAt = Wall;
                break;
            case 22:
                if (since < 20) break;
                Log.Info($"SLCAM after 25 s: '{_camId}' {state()}, feeds open {OpenFeeds()} (the camera is far: only the feed keeps it real)");
                KittenCam("Feeds", "CloseAll");
                _vtStage = 23; _vtAt = Wall;
                break;
            case 23:
                if (since < 15) break;
                Log.Info($"SLCAM feed closed 15 s ago: '{_camId}' {state()}, feeds open {OpenFeeds()}");
                Finish("slcam done");
                break;
        }
    }

    private static bool Holding => _vtHold && _vtStage == 6;
    /// <summary>slholdfly=NAME: in the hold, FLY that satellite after 20 s (as the user did, 10-14), finish after 70 s.</summary>
    private static string? _vtHoldFly;
    private static double _holdAt = double.NaN, _holdLog;
    private static bool _holdFlown;
    private static int _holdSeeks;

    /// <summary>In the hold, once a second: what the main camera follows, its mode, distance and where it looks
    /// (10-14 the user saw the view jump to other angles all the time while holding).</summary>
    private static int RealVehicles()
    {
        int n = 0;
        if (Universe.CurrentSystem != null) foreach (Vehicle _ in Universe.CurrentSystem.All.OfType<Vehicle>()) n++;
        return n;
    }

    private static void HoldWatch()
    {
        if (double.IsNaN(_holdAt)) _holdAt = Wall;
        double since = Wall - _holdAt;
        if (_vtHoldFly != null && !_holdFlown && since > 20) { _holdFlown = true; Log.Info($"HOLDCAM FLY {_vtHoldFly}"); VirtualConstellation.Fly(_vtHoldFly); }
        if (_vtHoldFly != null && _holdSeeks == 0 && since > 35) { _holdSeeks++; Log.Info("HOLDCAM NEXT"); Universe.SeekNextVehicle(SeekDirection.Forward); }
        if (_vtHoldFly != null && _holdSeeks == 1 && since > 45) { _holdSeeks++; Log.Info("HOLDCAM PREVIOUS x2"); Universe.SeekNextVehicle(SeekDirection.Backward); }
        if (_vtHoldFly != null && _holdSeeks == 2 && since > 50) { _holdSeeks++; Universe.SeekNextVehicle(SeekDirection.Backward); }
        if (_vtHoldFly != null && since > 70) { Finish("slhold watch done"); return; }
        if (Wall - _holdLog < 1) return;
        _holdLog = Wall;
        try
        {
            var vp = Program.MainViewport;
            Camera cam = vp.BaseCamera;
            var f = cam.Following;
            double d = f != null ? (cam.PositionEcl - f.GetPositionEcl()).Length() : double.NaN;
            double3 fw = cam.GetForwardEcl();
            Log.Info($"HOLDCAM t {since:0} mode {vp.Mode} following '{(f as Astronomical)?.Id}' controlled '{Program.ControlledVehicle?.Id}' dist {d:0.0} fwd {fw.X:0.000} {fw.Y:0.000} {fw.Z:0.000} real {RealVehicles()} virtual {VirtualConstellation.All.Count}");
        }
        catch (Exception ex) { Log.Info($"HOLDCAM failed {ex.Message}"); }
    }
    private static double _vtAt, _vtFps1;

    private static void SlVirtFly(Vehicle v, double t)
    {
        double since = Wall - _vtAt;
        switch (_vtStage)
        {
            case 0:
                ScalePlace(v, 0, 0);
                _vtStage = 1; _vtAt = Wall;
                break;
            case 1:
                if (since < 4) break;
                foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                    if (!x.IsDisposed && x != v && x is not KittenEva) InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = x, Recovered = true });
                VirtualConstellation.CaptureTemplate(v);
                var parent = v.Orbit.Parent;
                double stepDeg = 15_000 / (parent.MeanRadius + 480_000) * 180 / Math.PI;
                int perPlane = 140, planes = (_vtCount + perPlane - 1) / perPlane;
                var rnd = new Random(7);
                if (_vtSso) { SsoConstellation(v, parent); goto built; }
                for (int i = 0; i < _vtCount; i++)
                {
                    int pl = i / perPlane, k = i % perPlane;
                    double raan = pl * 360.0 / Math.Max(planes, 1);
                    double start = pl == 0 ? 0.3 : rnd.NextDouble() * 360;     // plane 0: the train starts just ahead of the flown one
                    var (pos, vel) = ScaleState(parent, raan, start + k * stepDeg);
                    VirtualConstellation.Add(new VirtualConstellation.VSat
                    {
                        Id = $"Starlink3-91-{i + 1:00000}",
                        Orbit = Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, v.Orbit.OrbitLineColor),
                    });
                }
            built:
                Log.Info($"SLVIRT {VirtualConstellation.All.Count} virtual satellites in {(_vtSso ? SsoPlanes : planes)} planes; glint template {(VirtualConstellation.Glint != null ? "taken" : "MISSING")}, radius {VirtualConstellation.TemplateRadius:0.0} m");
                if (_vtCam) foreach (var x in VirtualConstellation.All) x.PartId = "KJ_STARLINK_V3C";
                _vtStage = _vtCam ? 20 : _vtSave ? 10 : _vtHoldDirect ? 6 : 2; _vtAt = Wall; _rfFrames = 0; _rfWorst = 0;
                if (_vtHoldDirect) Log.Info("SLVIRT hold: the game stays open");
                break;
            case 2:
                if (since > 6 && _shots == 0) { Shot(0.0, 0.05, 3.0); }
                if (since > 8 && _shots == 1) { Shot(1.57, 0.05, 3.0); }
                if (since > 20)
                {
                    _vtFps1 = _rfFrames / since;
                    Log.Info($"SLVIRT x1: {_vtFps1:0.0} fps (worst frame {_rfWorst:0} ms)");
                    Program.MainViewport.SetCameraMode(CameraMode.Map);
                    _vtStage = 5; _vtAt = Wall;
                }
                break;
            case 5:     // the map: markers and orbit lines of the virtual ones
                if (since > 4 && _shots == 2) { _shots++; AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" }); Log.Info("LEGTEST: screenshot map"); _rfFrames = 0; _rfWorst = 0; }
                if (since > 16)
                {
                    Log.Info($"SLVIRT map x1: {_rfFrames / (since - 4):0.0} fps (worst frame {_rfWorst:0} ms)");
                    Program.MainViewport.SetCameraMode(CameraMode.Orbit);
                    Universe.SetSimulationSpeed(30, false);
                    _vtStage = 3; _vtAt = Wall;
                }
                break;
            case 3:
                if (since > 5) { _vtStage = 4; _vtAt = Wall; _rfFrames = 0; _rfWorst = 0; }
                break;
            case 4:
                if (since > 20)
                {
                    Log.Info($"SLVIRT x30: {_rfFrames / since:0.0} fps (worst frame {_rfWorst:0} ms) with {VirtualConstellation.All.Count} virtual satellites");
                    if (_vtHold) { Universe.SetSimulationSpeed(1, false); Log.Info("SLVIRT hold: the game stays open"); _vtStage = 6; }
                    else Finish("slvirt done");
                }
                break;
        }
    }

    /// <summary>The flown test satellite on a 480 km / 53 deg orbit (where the batches are).</summary>
    private static void ScalePlace(Vehicle v, double raanDeg, double phaseDeg)
    {
        var parent = v.Orbit.Parent;
        var (pos, vel) = ScaleState(parent, raanDeg, phaseDeg);
        v.Teleport(Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, v.Orbit.OrbitLineColor), null, null);
    }

    private static int SsoPlanes;

    /// <summary>slsso: SpaceX's orbital data centre filing (up to a million satellites, 500-2,000 km, sun-synchronous):
    /// 30 thin shells 550-1,130 km, each at its sun-synchronous inclination (cos i = -(a / 12,352 km)^3.5), every plane
    /// within +-8 deg of the terminator (dawn-dusk: always in sunlight), a plane every 0.5 deg. KSA has no J2, so the planes
    /// do not follow the Sun - right at the start, ~1 deg a day off after.</summary>
    private static void SsoConstellation(Vehicle v, IParentBody parent)
    {
        // As SpaceX's FCC application for the orbital data centres (SAT-LOA-20260108-00016, accepted DA 26-113, 2026-02):
        // up to a million satellites, 500-2,000 km, narrow shells up to 50 km thick with satellites at discrete altitudes
        // inside, 30 deg and sun-synchronous inclinations, as much sunlight as possible. Not given (my assumptions, user
        // 12-13 "como si fuera real"): 16 shells of 50 km every 100 km (500-2,000), 5 altitudes 10 km apart inside each;
        // 60 % sun-synchronous dawn-dusk (planes within +-8 deg of the terminator, one every 0.8 deg), 40 % at 30 deg
        // (planes all round, one every 10 deg). KSA has no J2: the sun-synchronous planes do not follow the Sun.
        var sun = Universe.WorldSun;
        double3 sunDir = sun != null && parent is IPosition pp
            ? double3.Normalize(sun.GetPositionEcl() - pp.GetPositionEcl()).Transform(parent.GetCci2Cce().Inverse())
            : double3.UnitX;
        double raan0 = 0, bestDot = -1;
        for (int d = 0; d < 360; d++)
        {
            double dot = Math.Abs(double3.Dot(ConstellationPlanner.PlaneNormal(parent, d, 97.6), sunDir));
            if (dot > bestDot) { bestDot = dot; raan0 = d; }
        }
        const int shells = 16, levels = 5, ssoPlanes = 20, lowPlanes = 36;
        int ssoCount = (int)(_vtCount * 0.6), lowCount = _vtCount - ssoCount;
        int ssoPlanesAll = shells * levels * ssoPlanes, lowPlanesAll = shells * levels * lowPlanes;
        SsoPlanes = ssoPlanesAll + lowPlanesAll;
        int perSso = Math.Max(1, (ssoCount + ssoPlanesAll - 1) / ssoPlanesAll);
        int perLow = Math.Max(1, (lowCount + lowPlanesAll - 1) / lowPlanesAll);
        var rnd = new Random(11);
        int n = 0, plane = 0, nSso = 0, nLow = 0;
        for (int sh = 0; sh < shells; sh++)
        for (int lv = 0; lv < levels; lv++)
        {
            double alt = 500_000 + sh * 100_000 + lv * 10_000, a = parent.MeanRadius + alt;
            double ssoInc = Math.Acos(Math.Clamp(-Math.Pow(a / 12_352_000.0, 3.5), -1, 1)) * 180 / Math.PI;
            // sun-synchronous dawn-dusk planes
            for (int pl = 0; pl < ssoPlanes; pl++, plane++)
            {
                double raan = raan0 - 8 + pl * 0.8 + lv * 0.16;      // the levels interleave their planes
                double phase0 = rnd.NextDouble() * 360;
                for (int k = 0; k < perSso && nSso < ssoCount; k++, n++, nSso++)
                    AddFiling(v, parent, alt, ssoInc, raan, phase0 + k * 360.0 / perSso, 1000 + plane, k);
            }
            // 30 deg planes all round
            for (int pl = 0; pl < lowPlanes; pl++, plane++)
            {
                double raan = pl * 10.0 + lv * 2.0 + sh * 0.6;
                double phase0 = rnd.NextDouble() * 360;
                for (int k = 0; k < perLow && nLow < lowCount; k++, n++, nLow++)
                    AddFiling(v, parent, alt, 30.0, raan, phase0 + k * 360.0 / perLow, 1000 + plane, k);
            }
        }
        Log.Info($"SLSSO (FCC filing) terminator RAAN {raan0:0} deg (. Sun {bestDot:0.000}): {nSso} sun-synchronous in {ssoPlanesAll} planes ({perSso} a plane), " +
                 $"{nLow} at 30 deg in {lowPlanesAll} planes ({perLow} a plane), {shells} shells x {levels} altitudes, 500-{500 + (shells - 1) * 100 + (levels - 1) * 10} km");
    }

    private static void AddFiling(Vehicle v, IParentBody parent, double alt, double inc, double raan, double phaseDeg, int group, int k)
    {
        var (pos, vel) = OrbitState(parent, alt, inc, raan, phaseDeg);
        VirtualConstellation.Add(new VirtualConstellation.VSat
        {
            Id = $"Starlink3-{group}-{k + 1:0000}",   // one launch group a plane: the STARLINK tab and the tools know them
            Orbit = Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, v.Orbit.OrbitLineColor),
        });
    }

    private static (double3 pos, double3 vel) OrbitState(IParentBody parent, double alt, double incDeg, double raanDeg, double phaseDeg)
    {
        double r = parent.MeanRadius + alt, mu = parent.Mu;
        double3 h = ConstellationPlanner.PlaneNormal(parent, raanDeg, incDeg);
        double3 north = ConstellationPlanner.North(parent);
        double3 node = double3.Normalize(double3.Cross(north, h));
        double3 q = double3.Cross(h, node);
        double ph = phaseDeg * Math.PI / 180;
        double3 dir = node * Math.Cos(ph) + q * Math.Sin(ph);
        return (dir * r, double3.Cross(h, dir) * Math.Sqrt(mu / r));
    }

    private static (double3 pos, double3 vel) ScaleState(IParentBody parent, double raanDeg, double phaseDeg)
    {
        double r = parent.MeanRadius + 480_000, mu = parent.Mu;
        double3 h = ConstellationPlanner.PlaneNormal(parent, raanDeg, 53);
        double3 north = ConstellationPlanner.North(parent);
        double3 node = double3.Normalize(double3.Cross(north, h));
        double3 q = double3.Cross(h, node);
        double ph = phaseDeg * Math.PI / 180;
        double3 dir = node * Math.Cos(ph) + q * Math.Sin(ph);
        return (dir * r, double3.Cross(h, dir) * Math.Sqrt(mu / r));
    }

    private static void ScaleSpawn(Vehicle flown, int count)
    {
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet("KJTEST_SAT_OPEN", out VehicleSave save)) { Finish("slscale: vehicle save KJTEST_SAT_OPEN not found"); return; }
        var parent = flown.Orbit.Parent;
        int batch = _scCount / count;
        double raan = (batch * 30) % 360;
        double stepDeg = 15_000 / (parent.MeanRadius + 480_000) * 180 / Math.PI;
        for (int k = 0; k < count; k++)
        {
            PartTree? tree = save.Load(Program.MainViewport);
            if (tree == null) continue;
            var (pos, vel) = ScaleState(parent, raan, 20 + k * stepDeg);
            var orbit = Orbit.CreateFromStateCci(parent, Universe.GetElapsedTime(), pos, vel, flown.Orbit.OrbitLineColor);
            _scCount++;
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = parent, Id = $"Starlink3-90-{_scCount:0000}",
                Body2Cce = flown.Body2Cce, BodyRates = double3.Zero, Orbit = orbit, Root = tree.Root,
            });
        }
        Log.Info($"SLSCALE spawned batch {batch + 1}: {count} satellites in the plane RAAN {raan:0} deg (total {_scCount})");
    }

    // satctl=1: a lone Starlink: pitch key 3-7 s, released (the wheels must stop it), engine on 14-24 s
    private static bool _satctl, _satDeployAsked, _reach, _hallBurn, _bay;
    private static double _bayTol;
    private static double[][]? _shotList;
    private static bool _letGo, _armGap, _bellyFlat, _armOpen;
    private static double _armOpenTr = double.NaN, _armOpenR;
    private static int _gapStep = -1, _armGapMode;
    private static double _gapAt;
    private static double _letGoR = double.NaN, _letGoLog;
    private static double _satLog;
    private static double3 _satV0 = new(double.NaN, 0, 0);

    // reach=1: which rocket chambers (engines, RCS) reach their propellant, then the RCS pitch authority both ways
    // (pitch up/down, yaw left/right, roll left/right, 3 s each; the ship's manual wheel is off so only the RCS act)
    private static double _reachLog;

    // hallburn=1: a lone Starlink, Hall switch on (prograde, free attitude), 10 s at x1, then 40 s at x100 warp (on
    // rails: the Persistent-Thrust path); logs semi-major axis, speed and argon
    private static double _hbLog, _hbA0 = double.NaN;

    private static bool _hbOrbit;
    private static double _hbWarp = 100;

    private static void HallBurnFly(Vehicle v, double t)
    {
        if (!_hbOrbit)
        {
            // the test spawn hangs still over the ground: put it on a circular orbit first (test only)
            _hbOrbit = true;
            var sv = v.Orbit.StateVectors;
            double r = sv.PositionCci.Length();
            double3 up = sv.PositionCci / r;
            double3 east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
            var o = Orbit.CreateFromStateCci(v.Orbit.Parent, Universe.GetElapsedTime(), sv.PositionCci, east * Math.Sqrt(v.Orbit.Parent.Mu / r), v.Orbit.OrbitLineColor);
            v.Teleport(o, null, null);
            return;
        }
        if (t < 2) return;
        SatelliteControl.SetDirection(v, SatelliteControl.BurnDir.Prograde);
        SatelliteControl.SetHall(v, t < 54);
        if (t > 12 && t < 52) { if (Universe.GetSimulationSpeed() < _hbWarp - 1) Universe.SetSimulationSpeed(_hbWarp, false); }
        else if (Universe.GetSimulationSpeed() > 1.5) Universe.SetSimulationSpeed(1.0, false);
        if (Wall - _hbLog >= 2)
        {
            _hbLog = Wall;
            double a = v.Orbit.SemiMajorAxis;
            if (double.IsNaN(_hbA0)) _hbA0 = a;
            Log.Info($"HALLBURN t {t:0} warp x{Universe.GetSimulationSpeed():0} rails {v.Situation.IsOnRails()} fire {SatelliteControl.FireLevel(v):0.00} sma {a:0.0} m (+{a - _hbA0:0.00} m) speed {v.Orbit.StateVectors.VelocityCci.Length():0.000} argon used {SatelliteControl.ArgonUsed(v) * 1000:0.0} g dv left {SatelliteControl.DvLeft(v):0.0}");
        }
        if (t > 58) Finish("hallburn done");
    }

    // bay=1 (on the user's STARLINK craft): how long a stack of Starlinks fits in the PEZ bay. Every mesh vertex of the
    // vehicle except the satellites and the dispenser is an obstacle (hull, doors, tanks, flaps...); along the ship's
    // axis (0.05 m slices) a slice is free when no obstacle vertex falls inside the footprint of the two satellite
    // columns (taken from the satellites on board: their extent across the axis + 3 cm). The free run around the stack
    // on board / 0.40 m (V3) or 0.2066 m (simulator) = satellites per column.
    private static void BayProfile(Vehicle v)
    {
        var obstacles = new List<double3>();
        var owner = new List<string>();
        var sats = new List<double3>();
        var satRoots = new List<double>();
        foreach (Part fp in v.Parts.Parts)
        {
            string id = fp.Template?.Id ?? "";
            bool sat = id.Contains("STARLINK", StringComparison.OrdinalIgnoreCase);
            bool disp = id.StartsWith("KJV3_PEZ_DISPENSER", StringComparison.Ordinal);
            if (sat) satRoots.Add(fp.MatrixAsmb2VehicleAsmb.Translation.X);
            var list = new List<Part> { fp };
            foreach (Part sub in fp.SubParts) list.Add(sub);
            foreach (Part sp in list)
            {
                var meshes = new List<MeshReference>();
                foreach (PartModelModule m in sp.Modules.Get<PartModelModule>()) if (m.PartModel?.Template?.Mesh?.Get() is { } ma) meshes.Add(ma);
                foreach (PartModelDynamicModule m in sp.Modules.Get<PartModelDynamicModule>()) if (m.PartModelDynamic?.Template?.Mesh?.Get() is { } mb) meshes.Add(mb);
                double4x4 mat = sp.MatrixAsmb2VehicleAsmb;
                foreach (MeshReference mesh in meshes)
                    if (mesh.PositionsCompare != null)
                        foreach (double3[] prim in mesh.PositionsCompare)
                            foreach (double3 q in prim)
                            {
                                double3 w = q.Transform(mat);
                                if (sat) sats.Add(w);
                                else if (!disp) { obstacles.Add(w); owner.Add(sp.Template?.Id ?? "?"); }
                            }
            }
        }
        if (sats.Count == 0) { Log.Info("BAY no satellites on board"); return; }
        double yMin = double.MaxValue, yMax = double.MinValue, zMin = double.MaxValue, zMax = double.MinValue, xMin = double.MaxValue, xMax = double.MinValue;
        foreach (var q in sats)
        {
            yMin = Math.Min(yMin, q.Y); yMax = Math.Max(yMax, q.Y); zMin = Math.Min(zMin, q.Z); zMax = Math.Max(zMax, q.Z);
            xMin = Math.Min(xMin, q.X); xMax = Math.Max(xMax, q.X);
        }
        // the buses only (V3 x0.93 since 10-14: 2.40 x 6.14 m, two columns 2.42 m apart; camera pods and dishes left
        // out), centred on the stack
        double yc = 0.5 * (yMin + yMax), zc = 0.5 * (zMin + zMax);
        bool wingAlongY = (yMax - yMin) < (zMax - zMin);
        double tol = _bayTol;   // corners may graze the hull this much
        const double across = (2.42 + 2.40) / 2, along = 6.14 / 2;
        double hy = (wingAlongY ? across : along) + 0.03 - tol, hz = (wingAlongY ? along : across) + 0.03 - tol;
        yMin = yc - hy; yMax = yc + hy; zMin = zc - hz; zMax = zc + hz;
        satRoots.Sort();
        Log.Info($"BAY {satRoots.Count} satellites, roots X {string.Join(", ", satRoots.ConvertAll(x => x.ToString("0.00")))}; stack X {xMin:0.00}..{xMax:0.00}, footprint Y {yMin:0.00}..{yMax:0.00} Z {zMin:0.00}..{zMax:0.00}; {obstacles.Count} obstacle vertices");
        double x0 = -40, x1 = 90, dx = 0.05;
        int n = (int)((x1 - x0) / dx);
        var blocked = new bool[n];
        var who = new int[n];
        var names = new Dictionary<int, Dictionary<string, int>>();
        for (int oi = 0; oi < obstacles.Count; oi++)
        {
            var q = obstacles[oi];
            if (q.Y < yMin || q.Y > yMax || q.Z < zMin || q.Z > zMax) continue;
            int k = (int)((q.X - x0) / dx);
            if (k < 0 || k >= n) continue;
            blocked[k] = true; who[k]++;
            if (!names.TryGetValue(k, out var d)) names[k] = d = new Dictionary<string, int>();
            d[owner[oi]] = d.TryGetValue(owner[oi], out int c0) ? c0 + 1 : 1;
        }
        // any obstacle vertex inside the stack's own volume (footprint x the stack's length): it would show through
        int inside = 0; var insideBy = new Dictionary<string, int>(); double inLo = double.MaxValue, inHi = double.MinValue;
        for (int oi = 0; oi < obstacles.Count; oi++)
        {
            var q = obstacles[oi];
            if (q.X < xMin || q.X > xMax || q.Y < yMin || q.Y > yMax || q.Z < zMin || q.Z > zMax) continue;
            inside++; inLo = Math.Min(inLo, q.X); inHi = Math.Max(inHi, q.X);
            insideBy[owner[oi]] = insideBy.TryGetValue(owner[oi], out int ci) ? ci + 1 : 1;
        }
        Log.Info(inside == 0 ? "BAY stack clear: no obstacle vertex inside the satellites' volume"
            : $"BAY stack NOT clear: {inside} obstacle vertices inside it, X {inLo:0.00}..{inHi:0.00} ({string.Join(", ", insideBy.Select(kv => kv.Key + " " + kv.Value))})");
        int kMid = (int)((0.5 * (xMin + xMax) - x0) / dx);
        if (blocked[kMid]) Log.Info("BAY the stack on board itself overlaps an obstacle (centre slice blocked)");
        int a = kMid, b = kMid;
        while (a > 0 && !blocked[a - 1]) a--;
        while (b < n - 1 && !blocked[b + 1]) b++;
        double lo = x0 + a * dx, hi = x0 + (b + 1) * dx, len = hi - lo;
        Log.Info($"BAY free run X {lo:0.00}..{hi:0.00} = {len:0.00} m (below: {who[Math.Max(a - 1, 0)]} vertices at {lo - dx:0.00}, above: {who[Math.Min(b + 1, n - 1)]} vertices at {hi:0.00})");
        Log.Info($"BAY per column: {Math.Floor(len / 0.2604)} Starlink V3 (0.2604 m) -> {2 * Math.Floor(len / 0.2604)} in all; {Math.Floor(len / 0.2066)} simulators (0.2066 m) -> {2 * Math.Floor(len / 0.2066)} in all");
        // what stops it, both ends: which slices nearby are blocked
        for (int k = Math.Max(0, a - 20); k <= Math.Min(n - 1, b + 20); k++)
            if (blocked[k] && (k < a || k > b)) Log.Info($"BAY blocked X {x0 + k * dx:0.00} ({who[k]} vertices: {string.Join(", ", names[k].Select(e => e.Key + " " + e.Value))})");
    }

    private static void ReachFly(Vehicle v, double t)
    {
        var inputs = AccessTools.FieldRefAccess<Vehicle, ManualControlInputs>("_manualControlInputs");
        ref ManualControlInputs mi = ref inputs(v);
        SatelliteControl.ShipWheelsOff = true;
        if (t < 1) return;
        if (_shots == 0)
        {
            _shots = 1;
            v.FlightComputer.RCSMode = FlightComputerRCSMode.Enabled;
            var moles = v.Parts.Moles.States;
            var dry = new System.Collections.Generic.Dictionary<string, int>();
            var wet = new System.Collections.Generic.Dictionary<string, int>();
            foreach (KSA.Rocket rk in v.Parts.Modules.Get<KSA.Rocket>())
            foreach (KSA.RocketCore rcore in rk.Cores)
            {
                if (rcore is not KSA.Combustor c) continue;
                string id = c.Parent.FullPart.Template.Id;
                var d = c.ResourceManager != null && c.ResourceManager.ResourceAvailable(moles) ? wet : dry;
                d[id] = d.TryGetValue(id, out int n) ? n + 1 : 1;
            }
            foreach (var kv in wet) Log.Info($"REACH {kv.Key}: {kv.Value} chambers fed");
            foreach (var kv in dry) Log.Info($"REACH {kv.Key}: {kv.Value} chambers DRY");
        }
        mi.ThrusterCommandFlags = t > 3 && t < 6 ? ThrusterMapFlags.PitchUp : t > 9 && t < 12 ? ThrusterMapFlags.PitchDown
            : t > 15 && t < 18 ? ThrusterMapFlags.YawLeft : t > 21 && t < 24 ? ThrusterMapFlags.YawRight
            : t > 27 && t < 30 ? ThrusterMapFlags.RollLeft : t > 33 && t < 36 ? ThrusterMapFlags.RollRight : ThrusterMapFlags.None;
        if (Wall - _reachLog >= 0.5)
        {
            _reachLog = Wall;
            var k = v.GetPhysicsStatesMutable().Kinematic;
            double3 w = k.AngularVelocityPhys.Transform(k.Body2Phys.Inverse()) * (180 / Math.PI);
            Log.Info($"REACH t {t:0.0} flags {mi.ThrusterCommandFlags} rate body ({w.X:0.000}, {w.Y:0.000}, {w.Z:0.000}) deg/s");
        }
        if (t > 38) { SatelliteControl.ShipWheelsOff = false; Finish("reach done"); }
    }

    private static void SatCtlFly(Vehicle v, double t)
    {
        var inputs = AccessTools.FieldRefAccess<Vehicle, ManualControlInputs>("_manualControlInputs");
        ref ManualControlInputs mi = ref inputs(v);
        SatelliteControl.Debug = true;
        if (_animHold > 10)
        {
            // deployed first, then pitched ~25 deg: the dishes must keep looking at the Earth
            if (t > 2 && !_satDeployAsked) { _satDeployAsked = true; SatelliteControl.DeployNow(v); }
            mi.ThrusterCommandFlags = t > _animHold + 4 && t < _animHold + 14 ? ThrusterMapFlags.PitchUp : ThrusterMapFlags.None;
            bool burn = t > _animHold + 16 && t < _animHold + 34;
            mi.EngineOn = burn;
            mi.EngineThrottle = burn ? 1f : 0f;
            if (_shots == 0 && t > _animHold + 2) Shot(0.4, 0.15, _dp1);
            if (_shots == 1 && t > _animHold + 22) Shot(0.4, 0.15, _dp1);
            if (_shots == 2 && t > _animHold + 23.5) Shot(1.9, 0.3, _dp2);
            if (_shots == 3 && t > _animHold + 25) Shot(3.3, 0.25, _dp1);
            if (_shots == 4 && t > _animHold + 26.5) Shot(-1.6, 0.25, _dp1);
            if (_shots == 5 && t > _animHold + 28) Shot(2.6, -0.3, _dp1);
            if (t > _animHold + 36) Finish("satctl done");
            if (Wall - _satLog >= 1) { _satLog = Wall; Log.Info($"SATCTL t {t:0} flags {mi.ThrusterCommandFlags}"); }
            return;
        }
        mi.ThrusterCommandFlags = t > 3 && t < 7 ? ThrusterMapFlags.PitchUp : ThrusterMapFlags.None;
        bool eng = t > 14 && t < 24;
        // plume / lights photos while the thrusters fire
        if (_shotList != null)
        {
            // shots=az,el,dp;az,el,dp... from 16.5 s, one each 1.2 s
            if (_shots < _shotList.Length && t > 16.5 + 1.2 * _shots) { var s = _shotList[_shots]; Shot(s[0], s[1], s.Length > 2 ? s[2] : _dp1); }
        }
        else
        {
            if (_shots == 0 && t > 17) Shot(0.0, 0.1, _dp1);
            if (_shots == 1 && t > 18.5) Shot(1.57, 0.1, _dp1);
            if (_shots == 2 && t > 20) Shot(3.14, 0.1, _dp1);
            if (_shots == 3 && t > 21.5) Shot(4.71, 0.1, _dp1);
        }
        mi.EngineOn = eng;
        mi.EngineThrottle = eng ? 1f : 0f;
        if (Wall - _satLog < 0.5) return;
        _satLog = Wall;
        var k = v.GetPhysicsStatesMutable().Kinematic;
        double3 w = k.AngularVelocityPhys.Transform(k.Body2Phys.Inverse()) * (180 / Math.PI);
        double3 vel = v.Orbit.StateVectors.VelocityCci;
        if (double.IsNaN(_satV0.X) && t > 13) _satV0 = vel;
        double dv = double.IsNaN(_satV0.X) ? 0 : (vel - _satV0).Length();
        Log.Info($"SATCTL t {t:0.0} satellite {SatelliteControl.IsSatellite(v)} flags {mi.ThrusterCommandFlags} engine {eng} rate body ({w.X:0.000}, {w.Y:0.000}, {w.Z:0.000}) deg/s, |dv| since 13 s {dv * 1000:0.00} mm/s, argon {SatelliteControl.ArgonUsed(v) * 1000:0.000} g, left {SatelliteControl.ArgonLeft(v):0.000} kg");
        if (t > 26) Finish("satctl done");
    }

    private static string[]? _padFx;
    private static bool _padFxOn, _fxFpsLogged;
    private static int _fxFrames;

    private static void PadFxFly(Vehicle v, double t)
    {
        if (!_padFxOn && t > 3)
        {
            _padFxOn = true;
            Perf.ReportEvery = 10;
            PadEffects.Diag = true;
            foreach (Part p in v.Parts.Parts)
                foreach (string fx in _padFx!)
                    if (PadEffects.EffectsOf(p).Exists(e => e.name == fx)) { PadEffects.Set(p, fx, true); Log.Info($"LEGTEST: {p.Template.Id} {fx} on"); }
        }
        // frame rate with the water running (5..8 s: every layer at full rate)
        if (t > 5 && t < 8) _fxFrames++;
        if (t >= 8 && !_fxFpsLogged) { _fxFpsLogged = true; Log.Info($"LEGTEST: pad fx fps {_fxFrames / 3.0:0.0} (water on)"); }
        var list = _shotList ?? new[] { new[] { 0.6, 0.35, _dp1 }, new[] { 2.2, 0.25, _dp1 }, new[] { 3.8, 0.5, _dp1 }, new[] { 0.6, 1.2, _dp2 } };
        if (_shots < list.Length && t > 8 + 1.5 * _shots) { var s = list[_shots]; Shot(s[0], s[1], s.Length > 2 ? s[2] : _dp1); }
        if (_shots >= list.Length && t > 10 + 1.5 * list.Length) Finish("pad effects photographed");
    }

    // "padlaunch=1": the PADB countdown from 2 s after the spawn, photos through it (shots=... at T-x: az,el,dp,tminus),
    // finished 25 s after liftoff
    private static bool _padLaunch, _padStarted, _padCam, _padCamSet;
    private static Vehicle? PadNear(Vehicle v)
    {
        Vehicle? best = null; double d = 2000;
        foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!x.IsDisposed && !ReferenceEquals(x, v) && HasPad(x) && (x.GetPositionEcl() - v.GetPositionEcl()).Length() is var e && e < d) { d = e; best = x; }
        return best;
    }
    private static double _padShotAt; private static bool HasPad(Vehicle x) { foreach (Part q in x.Parts.Parts) if (q.Template.Id.StartsWith("KJGSE_PAD")) return true; return false; }
    // "padhold=1" with padlaunch (12-17): the stack on the pad and nothing else - the pilot launches when they want
    private static bool _padHold;
    private static double _padSecs = 25;
    // "padlaunch=2" (10-15, RVac Isp x1.75): the PADB launch flown on to orbit, then the ship's propellant there
    private static bool _padOrbit;

    // "hsshots=1" (12-23, KittenPlasma's hot-staging marks): once the booster flies apart from the ship, the camera follows it and photographs
    // its forward dome from above while the ship's jets still hit it, then the marks they left; the test ends after the last photo
    private static bool _hsShots;
    private static double _hsAt = double.NaN;
    private static int _hsN;
    // (t after the split s, azimuth, elevation, distance): side views of the ring while the jets still hit the dome (12-23: the first try,
    // close in, put the camera inside the booster's engine bay)
    private static readonly double[][] HsList =
    {
        new[] { 0.3, 0.6, 0.0, 0.55 }, new[] { 0.9, 0.9, -0.1, 1.1 }, new[] { 1.5, 2.2, 0.1, 1.0 }, new[] { 2.1, 3.8, -0.2, 1.2 },
        new[] { 2.7, 5.2, 0.0, 1.0 }, new[] { 3.4, 0.9, -0.15, 1.1 }, new[] { 4.4, 2.6, 0.35, 1.3 }, new[] { 6.0, 1.5, 0.3, 1.6 },
    };

    private static bool HotStageShots()
    {
        Vehicle? booster = null, ship = null;
        foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (x.IsDisposed || x is KittenEva) continue;
            bool b = StarshipControl.IsBooster(x), sh = StarshipControl.IsShipStage(x);
            if (b && !sh) booster = x;
            else if (sh && !b) ship = x;
        }
        if (booster == null || ship == null) return false;
        if (double.IsNaN(_hsAt))
        {
            _hsAt = Wall;
            Log.Info($"LEGTEST hsshots: booster '{booster.Id}' apart from ship '{ship.Id}', {(ship.GetPositionCce() - booster.GetPositionCce()).Length():0.0} m - camera on the booster");
        }
        double dt = Wall - _hsAt;
        if (_hsN < HsList.Length && dt >= HsList[_hsN][0])
        {
            // (the ship: its aft end sits on the ring, and its centre is not in the booster's empty engine end)
            try { Program.GetMainCamera().SetFollow(ship, tidalLocking: true, changeControl: false); } catch (Exception ex) { Log.Info($"LEGTEST hsshots: follow failed {ex.Message}"); }
            var sh = HsList[_hsN++];
            Log.Info($"LEGTEST hsshots t+{dt:0.0} s: ship {(ship.GetPositionCce() - booster.GetPositionCce()).Length():0.0} m away");
            Shot(sh[1], sh[2], sh[3]);
        }
        if (_hsN >= HsList.Length && dt > HsList[^1][0] + 2) Finish("hot staging photographed");
        return true;
    }
    private static double _padLiftoffAt = double.NaN;

    private static void PadLaunchFly(Vehicle v, double t)
    {
        if (_padHold)
        {
            if (_padStarted || t <= 2) return;
            _padStarted = true;
            Log.Info($"LEGTEST: on the pad, PADB detected {PadLaunch.Detect(v)}: no countdown, the launch is the pilot's");
            Finish("stack on the pad, left to the pilot");
            return;
        }
        if (!_padStarted && t > 2)
        {
            _padStarted = true;
            Log.Info($"LEGTEST: PADB detected {PadLaunch.Detect(v)}");
            Perf.ReportEvery = 10;
            PadLaunch.Start(v);
        }
        if (!_padStarted) return;
        double tm = PadLaunch.TMinus(v);
        var list = _shotList ?? new[] { new[] { 0.6, 0.25, 0.75, 22 }, new[] { 2.2, 0.3, 0.6, 12 }, new[] { 0.6, 0.2, 0.75, 4 },
                                        new[] { 0.6, 0.2, 0.8, -2 }, new[] { 3.8, 0.3, 0.8, -6 } };
        if (_padCam && !_padCamSet && tm < -0.4 && PadNear(v) is { } pad)
        {
            _padCamSet = true;
            try { Program.GetMainCamera().SetFollow(pad, tidalLocking: true, changeControl: false); Log.Info($"LEGTEST padcam: camera on '{pad.Id}'"); }
            catch (Exception ex) { Log.Info($"LEGTEST padcam: {ex.Message}"); }
        }
        if (_shots < list.Length && list[_shots].Length > 3 && tm <= list[_shots][3] && Wall - _padShotAt > 0.7) { _padShotAt = Wall; var s = list[_shots]; Shot(s[0], s[1], s[2]); }
        if (Wall - _lastLog >= 1)
        {
            _lastLog = Wall;
            var st = KsaBridge.Capture(v);
            Log.Info($"PADTEST T{-tm:+0.0;-0.0} alt {st.Position.Length - KsaBridge.Planet(v.Orbit.Parent).Radius:0.0} v {st.Velocity.Length:0.0} parts {v.Parts.Parts.Length} | {PadLaunch.Status(v)}");
        }
        if (double.IsNaN(_padLiftoffAt) && PadLaunch.Status(v) == "liftoff") _padLiftoffAt = t;
        if (_hsShots && HotStageShots()) return;
        if (_padOrbit)
        {
            var ap = Autopilots.For(v);
            if (!double.IsNaN(_padLiftoffAt) && t > _padLiftoffAt + 30 && ap.DriverKind != DriverKind.Ascent)
            {
                var o = v.Orbit;
                Log.Info($"PADORBIT t {t:0}: propellant {v.PropellantMass / 1000:0.0} t, mass {v.TotalMass / 1000:0.0} t, Ap {o.ApoapsisAltitude / 1000:0} km, Pe {o.PeriapsisAltitude / 1000:0} km, incl {Constellation.InclinationDeg(v):0.0} deg");
                if (_payMission.Length > 0) { _padLaunch = false; _payOrbit = true; _payFrom = t; return; }
                Finish("PADB launch to orbit done");
            }
            if (t > 1500) Finish("PADB orbit timeout");
            return;
        }
        if (!double.IsNaN(_padLiftoffAt) && t > _padLiftoffAt + _padSecs) Finish("PADB launch done");
        if (t > Math.Max(120, _padSecs + 95)) Finish("PADB launch timeout");
    }

    // "padwarp=1" (user 10-14: on the pad, not launched, time warp makes the fps fall a lot; WARP TO WINDOW keeps
    // resetting): the vehicle on the pad, 20 s x1, then 20 s each at x10, x100, x1000, back to x1 15 s. Every second a
    // PADWARP line: real fps, worst frame, warp asked / had, KSA situation, on ground, on rails
    private static bool _padWarp, _pwClean;
    private static int _pwStep = -1;
    private static double _pwAt, _pwLog;
    private static int _pwListed = -1;
    private static readonly double[] PwWarps = { 1, 10, 100, 1000, 10000, 100000, 1 };

    // probe (padwarp): why KSA's single-vehicle warp still runs full physics - its own wake conditions, once a second
    private static double _probeAt;
    private static Situation _probeSit;
    private static void ProbePre(VehicleUpdateState vehicleState) { try { _probeSit = vehicleState.GetReadOnlyProps().Situation; } catch { } }
    private static void ProbePost(PhysicsBubble __instance, VehicleUpdateState vehicleState, ref SimStep window)
    {
        try
        {
            double now = Environment.TickCount64 / 1000.0;
            if (now - _probeAt < 1) return;
            _probeAt = now;
            var o = vehicleState.FlightComputerOutput;
            Log.Info($"PADWARP probe dt {window.DeltaTime:0.###} s: before {_probeSit} after {vehicleState.GetReadOnlyProps().Situation}; wakeup {o.NextWakeupDeltaTime:0.###} s, commanded {o.AnyActuatorCommanded}, firing {vehicleState.AnyActuatorActive()}, forceOffRails {PhysicsBubble._forceOffRails}, vehicles {__instance.NumVehicles}");
        }
        catch (Exception ex) { Log.Info($"PADWARP probe: {ex.Message}"); }
    }

    private static void PadWarpFly(Vehicle v, double t)
    {
        if (_pwStep < 0)
        {
            _pwStep = 0; _pwAt = Wall; _pwLog = Wall; _rfFrames = 0; _rfWorst = 0; Perf.ReportEvery = 5;
            try
            {
                var m = AccessTools.Method(typeof(PhysicsBubble), "ApplySingleVehicleMotion");
                if (m != null && Patches.Instance != null)
                    Patches.Instance.Patch(m, prefix: new HarmonyMethod(typeof(LegTest), nameof(ProbePre)), postfix: new HarmonyMethod(typeof(LegTest), nameof(ProbePost)));
                Log.Info($"PADWARP probe on ApplySingleVehicleMotion: {m != null}");
            }
            catch (Exception ex) { Log.Info($"PADWARP probe failed: {ex.Message}"); }
            // padwarp=2: a clean pad (the player's new game): the test save's old wrecks near the pad removed
            if (_pwClean)
                foreach (Vehicle x in Universe.CurrentSystem!.All.OfType<Vehicle>())
                    if (!x.IsDisposed && x != v && x is not KittenEva) InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = x, Recovered = true });
        }
        double want = PwWarps[_pwStep];
        if (Math.Abs(Universe.GetSimulationSpeed() - want) > 0.5) Universe.SetSimulationSpeed(want, false);
        if (Wall - _pwLog >= 1)
        {
            double dt = Wall - _pwLog;
            _pwLog = Wall;
            string sit;
            try { sit = $"{v.Situation} ground {KsaBridge.OnGround(v)} rails {v.Situation.IsOnRails()}"; } catch (Exception ex) { sit = ex.Message; }
            var ll = KsaBridge.LatLonOf(v.Orbit.Parent, KsaBridge.V(v.Orbit.StateVectors.PositionCci));
            Log.Info($"PADWARP x{want:0} (has x{Universe.GetSimulationSpeed():0}): {_rfFrames / dt:0.0} fps, worst {_rfWorst:0} ms | {sit} | radar {v.GetRadarAltitude():0.00} m, lat {ll.lat:0.000000} lon {ll.lon:0.000000}, game day {KsaBridge.Now / 86400:0.00}");
            _rfFrames = 0; _rfWorst = 0;
            if (_pwStep != _pwListed)
            {
                // every vehicle near the pad: one awake keeps KSA's whole bubble in full physics
                _pwListed = _pwStep;
                var me = v.GetPositionEcl();
                var near = new List<string>();
                foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
                {
                    if (o.IsDisposed) continue;
                    double d = (o.GetPositionEcl() - me).Length();
                    if (d < 30_000) near.Add($"{o.Id} {d:0}m {o.Situation}{(o == v ? "*" : "")}");
                }
                Log.Info($"PADWARP near ({near.Count}): {string.Join("; ", near)}");
                // what keeps KSA's single-vehicle warp in full physics: animations not at their goal, engines firing
                var anim = new List<string>();
                try
                {
                    if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
                        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
                        {
                            float cur = al.GetModuleAndState(a).State.TimeCurrent;
                            if (a.TimeGoal != cur) anim.Add($"{a.Parent?.Template.Id}/{a.TemplateId} goal {a.TimeGoal:0.###} cur {cur:0.###}");
                        }
                }
                catch (Exception ex) { anim.Add(ex.Message); }
                Log.Info($"PADWARP animating {KeyframeAnimationModule.AnyAnimating(v.Parts.States)} ({anim.Count}): {string.Join("; ", anim.Take(12))}; engine {KsaBridge.EngineThrusting(v)}");
            }
        }
        if (Wall - _pwAt > (_pwStep == PwWarps.Length - 1 ? 15 : 20))
        {
            _pwStep++; _pwAt = Wall;
            if (_pwStep >= PwWarps.Length) Finish("padwarp done");
        }
    }

    // "padplan=1" (user 10-14: WARP TO WINDOW kept resetting): on the pad, the first plane of the 53 deg shell chosen
    // ONCE (as the STARLINK tab now does), WARP TO WINDOW as its button does; every second the window left (must fall)
    // and the warp; done when the warp stops at T-3 min
    private static bool _padPlan;
    private static double _ppRaan = double.NaN, _ppLog, _ppStart;

    private static void PadPlanFly(Vehicle v, double t)
    {
        if (t < 5) return;
        if (double.IsNaN(_ppRaan))
        {
            _ppRaan = ConstellationPlanner.RaanThroughSite(v, 53, 1800, true);
            var w = ConstellationPlanner.Windows(v, _ppRaan, 53);
            Log.Info($"PADPLAN RAAN {_ppRaan:0.00} deg; next window in {w[0].InSeconds:0} s; WARP TO WINDOW");
            ConstellationPlanner.WarpTo(w[0].InSeconds);
            _ppLog = Wall; _ppStart = KsaBridge.Now; _rfFrames = 0;
            return;
        }
        if (Wall - _ppLog >= 1)
        {
            double dt = Wall - _ppLog;
            _ppLog = Wall;
            var w = ConstellationPlanner.Windows(v, _ppRaan, 53);
            Log.Info($"PADPLAN game time +{KsaBridge.Now - _ppStart:0} s, window in {(w.Count > 0 ? w[0].InSeconds : double.NaN):0} s, warp x{Universe.GetSimulationSpeed():0}, {_rfFrames / dt:0.0} fps");
            _rfFrames = 0;
            if (!ConstellationPlanner.WarpingToWindow) Finish("padplan: warp stopped");
        }
    }

    private static void Shot(double az, double el, double dp)
    {
        _shots++;
        try
        {
            AccessTools.Method(typeof(Program), "SetOrbitCamera")?.Invoke(null, new object[] { az, el, dp });
            AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" });
            Log.Info($"LEGTEST: screenshot az {az} el {el} dp {dp}");
        }
        catch (Exception ex) { Log.Info($"LEGTEST: screenshot failed {ex.Message}"); }
    }

    private static double _drift, _lastDriftT = double.NaN;
    private static double3 _landPos = new(double.NaN, 0, 0);
    private static double3 _landPhys = new(double.NaN, 0, 0);
    private static double _landWarp = 0;

    private static void Finish(string why)
    {
        Log.Info($"LEGTEST: finished ({why})");
        _stage = Stage.Done;
        // manual: the user closes the game (10-28) - a time limit or a failure only ends the test
        if (_manual) { Log.Info("LEGTEST: manual - the game stays open"); return; }
        try
        {
            string dir = Path.GetDirectoryName(typeof(LegTest).Assembly.Location) ?? ".";
            if (File.Exists(Path.Combine(dir, "legtest-exit")))
                AccessTools.Method(typeof(Program), "RequestExit", new[] { typeof(int) })?.Invoke(Program.Instance, new object[] { 0 });
        }
        catch (Exception ex)
        {
            Log.Debug($"LEGTEST exit failed: {ex.Message}");
        }
    }

    /// <summary>Builds a stack part by part (each connects its "in" connector to the previous part's "out"), then lets
    /// KSA auto-assign the tanks as the VAB does and logs whether the first part's tank got propellant.</summary>
    private static void StackTest((string id, string inConn, string outConn)[] chain)
    {
        string name = string.Join(" + ", chain.Select(c => c.id));
        try
        {
            var all = AccessTools.Field(typeof(ModLibrary), "AllParts")?.GetValue(null) as SerializedCollection<PartTemplate>;
            PartTemplate Tpl(string id) => all!.GetList().First(x => x.Id == id);
            Part? prev = null;
            string prevOut = chain[0].inConn;
            Part first = null!;
            foreach (var (id, inConn, outConn) in chain)
            {
                var part = new Part(id + "_stack", Tpl(id));
                part.CreateOwnTree();
                if (prev == null) { first = part; prev = part; prevOut = inConn; continue; }
                var a = prev.Connectors.First(c => c.Id == prevOut);
                var b = part.Connectors.First(c => c.Id == inConn);
                bool ok = a.ConnectAndMerge(b, out _);
                if (!ok) Log.Info($"STACKTEST {name}: connecting {prev.Template.Id}.{prevOut} -> {id}.{inConn} FAILED");
                prev = part;
                prevOut = outConn;
            }
            PartTree tree = first.Tree!;
            foreach (Tank tk in tree.Modules.Get<Tank>()) tk.Assign(null, isManual: false);
            AccessTools.Method(typeof(PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
            tree.ReconfigureTanks();
            foreach (Tank tk in tree.Modules.Get<Tank>())
                Log.Info($"STACKTEST {name}: tank of {tk.Parent.FullPart.Template.Id} -> {tk.AssignedMix?.Name ?? "EMPTY (engine cannot reach it)"}");
            tree.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"STACKTEST {name} failed", ex);
        }
    }

    private static bool BoardNow(KittenEva k, Vehicle v, EVADoor door)
    {
        HlsCrew.BoardFreely = true;
        try { return k.BoardVehicle(v, door) == CrewSeatResult.Seated; }
        finally { HlsCrew.BoardFreely = false; }
    }
}
