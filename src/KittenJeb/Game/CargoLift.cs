using System;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using System.Collections.Generic;
using KSA.Deformation;
using KSA;

namespace KittenJeb.Game;

/// <summary>The lunar cargo ship's doors, arms, lift and ramps (tools/hls/build_cargo.py): one keyframe clip, in that order, driven by its time
/// goal. Times in CargoLiftGeo, generated with the clip.</summary>
internal static class CargoLift
{
    private static KeyframeAnimationModule? Find(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.TemplateId == CargoLiftGeo.ModuleId) return a;
        return null;
    }

    public static bool Has(Vehicle v) => Find(v) != null;

    public static double Time(Vehicle v)
    {
        var a = Find(v);
        if (a == null) return 0;
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            return al.GetModuleAndState(a).State.TimeCurrent;
        return a.TimeGoal;
    }

    public static double Goal(Vehicle v) => Find(v)?.TimeGoal ?? 0;

    public static bool Moving(Vehicle v) => System.Math.Abs(Goal(v) - Time(v)) > 1e-2;

    public static void GoTo(Vehicle v, double t)
    {
        if (Find(v) is { } a) a.TimeGoal = (float)System.Math.Clamp(t, 0, CargoLiftGeo.End);
    }

    public static void Stop(Vehicle v) => GoTo(v, Time(v));

    /// <summary>Metres the platform is below its height on the arms.</summary>
    public static double Down(Vehicle v) =>
        CargoLiftGeo.Drop * System.Math.Clamp((Time(v) - CargoLiftGeo.ArmsOut) / (CargoLiftGeo.Lowered - CargoLiftGeo.ArmsOut), 0, 1);

    // ------------------------------------------------------------------ the platform as ground for the StarAnts (it has no collider: they stand on what StarAnt.Step reads)
    private sealed class Floor
    {
        public double3 Centre, Y, Z, Up;
        public double GroundR, TopH;
        public bool Down, Ramps;
        public Vehicle Ship = null!;
    }

    private static volatile Floor[] _floors = Array.Empty<Floor>();
    private static bool _floorLogged;
    private const double PlatHalfY = 2.6, PlatHalfZ = 2.25, PlatThick = 0.42, RampRun = CargoLiftGeo.RampRun;

    /// <summary>Height over the body's mean radius of the platform or ramp at this point (body-fixed). Read by the physics workers.</summary>
    public static bool FloorAt(double3 ccf, out double height)
    {
        height = 0;
        foreach (Floor f in _floors)
        {
            if (!f.Down) continue;
            double3 d = ccf - f.Centre;
            double y = Math.Abs(double3.Dot(d, f.Y)), z = Math.Abs(double3.Dot(d, f.Z));
            if (y <= PlatHalfY && z <= PlatHalfZ) { height = f.GroundR + f.TopH; return true; }
            if (!f.Ramps) continue;
            double over = Math.Max(y - PlatHalfY, z - PlatHalfZ);
            if (over > 0 && over < RampRun && Math.Min(y - PlatHalfY, z - PlatHalfZ) <= 0) { height = f.GroundR + f.TopH * (1 - over / RampRun); return true; }
        }
        return false;
    }

    /// <summary>Where the platform of this ship is now, in the clip: the middle of its floor and its axes (Z away from the ship). False before the arms are out.</summary>
    public static bool PlatformPose(Vehicle ship, out double3 centre, out double3 y, out double3 z, out double3 up)
    {
        foreach (Floor f in _floors)
            if (f.Ship == ship)
            {
                centre = f.Centre;
                y = f.Y;
                z = f.Z;
                up = f.Up;
                return true;
            }
        centre = y = z = up = default;
        return false;
    }

    /// <summary>From a platform, the way away from its ship. Null off the platforms.</summary>
    public static double3? OutwardZ(double3 ccf)
    {
        foreach (Floor f in _floors)
        {
            double3 d = ccf - f.Centre;
            if (Math.Abs(double3.Dot(d, f.Y)) <= PlatHalfY && Math.Abs(double3.Dot(d, f.Z)) <= PlatHalfZ) return f.Z;
        }
        return null;
    }

    private static void UpdateFloors()
    {
        var list = new List<Floor>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v is KittenEva || !Has(v) || v.Parent is not Celestial c) continue;
                double t = Time(v);
                if (t < CargoLiftGeo.ArmsOut - 0.01) continue;
                doubleQuat q = StarAnt.Body2Ccf(v);
                double3 x = new double3(1, 0, 0).Transform(q), y = new double3(0, 1, 0).Transform(q), z = new double3(0, 0, 1).Transform(q);
                // where the clip has really put it: the subpart's origin is the middle of its floor (tools/hls/build_cargo.py)
                double3 inAsmb = default;
                bool found = false;
                foreach (Part p in v.Parts.Parts)
                {
                    foreach (Part sp in p.SubParts)
                        if (sp.Id == CargoLiftGeo.Nose + "_Platform1")
                        {
                            double4x4 m = sp.ComputeMatrixAsmb2VehicleAsmb();
                            inAsmb = new double3(m.M41, m.M42, m.M43);
                            found = true;
                            break;
                        }
                    if (found) break;
                }
                if (!found)
                {
                    if (!_floorLogged) { _floorLogged = true; Log.Warn($"'{v.Id}': the lift's platform subpart was not found: no floor for the StarAnts"); }
                    continue;
                }
                double3 centre = StarAnt.CcfOf(v) + (inAsmb - v.CenterOfMassAsmb).Transform(q);
                double r = centre.Length();
                double terrain = c.GetTerrainHeightFromDirCcf(centre / r, true);
                bool ramps = t >= CargoLiftGeo.End - 0.5;
                list.Add(new Floor
                {
                    Centre = centre, Y = y, Z = z, Up = x, GroundR = terrain, TopH = r - c.MeanRadius - terrain, Ramps = ramps, Ship = v, Down = t >= CargoLiftGeo.Lowered - 0.01,
                });
                if (ramps && !_floorLogged)
                {
                    _floorLogged = true;
                    Log.Info(FormattableString.Invariant($"'{v.Id}': platform floor {r - c.MeanRadius - terrain:0.00} m over the terrain under it (asmb {inAsmb.X:0.00} {inAsmb.Y:0.00} {inAsmb.Z:0.00}), ship up {double3.Dot(x, centre / r):0.0000}"));
                }
            }
        _floors = list.ToArray();
    }

    // ------------------------------------------------------------------ the whole unloading and taking back, by itself (user 11-05)
    /// <summary>They travel under the first crate, from Earth (user 11-05). Those already out on a reload are counted off (Refresh).</summary>
    public static int AntsAboard = CargoLiftGeo.AntsAboard;
    private static bool _antsCounted, _aboardFromSave;
    private enum Auto { None, Fetch, Lowering, Back, Riders, Raising }
    private static Auto _auto;
    private static readonly List<Vehicle> _boarding = new();
    private static Vehicle? _autoShip;
    private static bool _boarded;
    private static string _autoText = "";

    public static string AutoText => _auto == Auto.None ? "" : _autoText;

    /// <summary>UNLOAD: the next crate fetched if it hangs, doors, arms, lift to the ground, ramps; on the platform the crate and the units aboard become vehicles.</summary>
    public static string Unload(Vehicle v)
    {
        if (!KsaBridge.OnGround(v)) return "only once landed";
        if (_auto != Auto.None) return "busy: " + _autoText;
        if (CratesOut() >= 2 && AntsAboard == 0) return "nothing left aboard";
        if (!OnPlatform() && CratesOut() < 2 && !CanFetch(v))
        {
            GoTo(v, CargoLiftGeo.DoorsOpen);
            _autoShip = v;
            _auto = Auto.Fetch;
            _autoText = "platform going in for the next crate";
            return "";
        }
        _autoShip = v;
        _auto = Auto.Fetch;
        _autoText = "getting the crate";
        return "";
    }

    public static bool CanRaise => _auto == Auto.Riders;

    /// <summary>RAISE: with the units locked on the platform, it takes them up. When the player says.</summary>
    public static void Raise(Vehicle v)
    {
        if (_auto != Auto.Riders) return;
        // aboard from here, as they come down (user 11-06: no warp while four vehicles rode the lift up): the platform's own model of them goes up with it, at the lift's warp
        if (StarAntCarry.BoardingOf(v) is { } riders) StarAntCarry.EndBoarding(riders);
        foreach (Vehicle u in _boarding)
            if (!u.IsDisposed)
            {
                AntsAboard++;
                VirtualConstellation.DestroySilently(u);
            }
        _boarding.Clear();
        Log.Info($"'{v.Id}': {AntsAboard} StarAnt(s) aboard, going up");
        GoTo(v, CargoLiftGeo.ArmsOut);
        _auto = Auto.Raising;
        _autoText = "taking them up";
    }

    /// <summary>The platform and its ramps, when it is down: for planning a way round it.</summary>
    public static bool PlatformFootprint(Vehicle ship, out double3 centre, out double3 y, out double3 z, out double halfY, out double halfZ)
    {
        foreach (Floor f in _floors)
            if (f.Ship == ship && f.Down)
            {
                centre = f.Centre;
                y = f.Y;
                z = f.Z;
                halfY = PlatHalfY + (f.Ramps ? RampRun : 0);
                halfZ = PlatHalfZ + (f.Ramps ? RampRun : 0);
                return true;
            }
        centre = y = z = default;
        halfY = halfZ = 0;
        return false;
    }

    /// <summary>TAKE BACK: the lift down, these units in a line off its ramp, straight onto the platform, locked to it, and up. Not with a crate on it.</summary>
    public static string Recover(Vehicle v, IEnumerable<Vehicle> units)
    {
        if (_auto != Auto.None) return "busy: " + _autoText;
        var list = units.Where(u => StarAntCarry.OfAnt(u) == null).Take(4).ToList();
        if (list.Count == 0) return "select the free units to take back";
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && IsCrate(k) && OutwardZ(StarAnt.CcfOf(k)) != null) return "there is a crate on the platform: take it off first";
        _autoShip = v;
        _boarding.Clear();
        _boarding.AddRange(list);
        _auto = Auto.Back;
        _autoText = "lift going down for the units";
        GoTo(v, CargoLiftGeo.End);
        return "";
    }

    private static void AutoStep()
    {
        if (_auto == Auto.None) return;
        Vehicle? v = _autoShip;
        if (v == null || v.IsDisposed) { _auto = Auto.None; return; }
        bool moving = Moving(v);
        switch (_auto)
        {
            case Auto.Fetch:
                if (OnPlatform() || CratesOut() >= 2)
                {
                    GoTo(v, CargoLiftGeo.End);
                    _auto = Auto.Lowering;
                    _autoText = "doors, arms, lift, ramps";
                }
                else if (!Fetching && !moving && CanFetch(v)) Fetch(v);
                break;
            case Auto.Lowering:
                if (!moving && Time(v) >= CargoLiftGeo.End - 0.01)
                {
                    string msg = OnPlatform() && CratesOut() < 2 ? Release(v) : "none";
                    if (msg == "none") SpawnAnts(v);
                    else if (msg.Length > 0) Log.Warn($"cargo lift: {msg}");
                    _auto = Auto.None;
                }
                break;
            case Auto.Back:
                if (!moving && Time(v) >= CargoLiftGeo.End - 0.01)
                {
                    StarAntCarry.Job? job = StarAntCarry.BoardingOf(v);
                    if (job == null)
                    {
                        if (_boarded)
                        {
                            // the units could not get there: all stays as it is, nothing left half done
                            Log.Warn("cargo lift: the units did not board");
                            _boarding.Clear();
                            _boarded = false;
                            _auto = Auto.None;
                            break;
                        }
                        string msg = StarAntCarry.Board(v, _boarding);
                        if (msg.Length > 0) { Log.Warn($"cargo lift: {msg}"); _auto = Auto.None; break; }
                        _boarded = true;
                        _autoText = "units boarding";
                    }
                    else if (job.Stage == StarAntCarry.Stage.Rider)
                    {
                        _auto = Auto.Riders;
                        _boarded = false;
                        _autoText = "all on the platform: RAISE when you want";
                    }
                }
                break;
            case Auto.Raising:
                if (!moving && Time(v) <= CargoLiftGeo.ArmsOut + 0.01)
                {
                    GoTo(v, CargoLiftGeo.DoorsOpen);
                    _auto = Auto.None;
                }
                break;
        }
    }

    /// <summary>The point straight off the platform's ramp on this side, clear of it by this much.</summary>
    public static double3 RampOut(double3 from, double3 outward, double clear)
    {
        foreach (Floor f in _floors)
        {
            double3 d = from - f.Centre;
            if (Math.Abs(double3.Dot(d, f.Y)) > PlatHalfY || Math.Abs(double3.Dot(d, f.Z)) > PlatHalfZ) continue;
            return f.Centre + f.Y * double3.Dot(d, f.Y) + outward * (PlatHalfZ + RampRun + clear);
        }
        return from;
    }

    /// <summary>A new vehicle's place, up by this much: KSA puts them on the terrain, and the platform is 0.48 m over it (11-05: they started under it).</summary>
    private static Orbit Raised(Orbit o, double rise)
    {
        var sv = o.StateVectors;
        double3 up = sv.PositionCci / sv.PositionCci.Length();
        return Orbit.CreateFromStateCci(o.Parent, sv.StateTime, sv.PositionCci + up * rise, sv.VelocityCci, o.OrbitLineColor);
    }

    private static bool OnFloor(Vehicle u) => FloorAt(StarAnt.CcfOf(u), out double _) && OutwardZ(StarAnt.CcfOf(u)) != null;

    private static void SpawnAnts(Vehicle v)
    {
        _lastSpawned.Clear();
        if (AntsAboard <= 0 || v.Parent is not Celestial c) return;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(StarAntGeo.Part);
        Floor? f = _floors.FirstOrDefault();
        if (tpl == null || f == null) return;
        doubleQuat ccf2Cce = c.GetCcf2Cce(), cci2Cce = c.GetCci2Cce();
        int n = Math.Min(AntsAboard, 4);
        for (int i = 0; i < n; i++)
        {
            var root = new Part(tpl.Id, tpl);
            PartTree tree = root.CreateOwnTree();
            tree.ResetCachedPosMatrixValues();
            tree.ReinitializeDerivedValues();
            var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
            var (min, max) = tree.ComputeBoundingBoxAsmb();
            double3 at = f.Centre + f.Y * ((i < 2 ? -1 : 1) * 1.25) + f.Z * ((i % 2 == 0 ? 1 : -1) * 0.6);
            double3 atCci = at.Transform(ccf2Cce).Transform(cci2Cce.Inverse());
            var (lat, lon) = KsaBridge.LatLonOf(c, KsaBridge.V(atCci));
            var st = Vehicle.GetInitialKinematicStateForLocation(c, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
            double3 wanted = f.Y.Transform(ccf2Cce).Transform(st.Body2Cce.Inverse());
            doubleQuat yaw = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(wanted.Z, wanted.Y));
            st.Body2Cce = st.Body2Cce * yaw;
            st.BodyRates = st.BodyRates.Transform(yaw.Inverse());
            string id = $"{v.Id} StarAnt {++_antSerial}";
            VirtualConstellation.Materializing.Add(id);
            _antsComing.Add(id);
            _lastSpawned.Add(id);
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = id, Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = Raised(st.Orbit, f.TopH), Root = tree.Root,
            });
        }
        AntsAboard -= n;
        Log.Info($"'{v.Id}': {n} StarAnts on the platform, {AntsAboard} left aboard");
    }

    private static int _antSerial;
    private static readonly List<string> _lastSpawned = new();

    // ------------------------------------------------------------------ down with its units under it: they lift it and take it straight off the lift, and wait (user 11-06: one
    // click too early sent them off on their own; this part is not the player's)
    private static string? _autoCrate;
    private static readonly List<string> _autoAnts = new();
    private static int _autoStep;
    private static double _autoSince;

    /// <summary>The crate the units are taking off the lift by themselves, if any.</summary>
    public static bool TakingOff(Vehicle crate) => _autoCrate != null && crate.Id == _autoCrate && _autoStep < 3;

    private static void AutoOffStep()
    {
        if (_autoCrate == null || Universe.CurrentSystem == null) return;
        double wall = Environment.TickCount64 / 1000.0;
        Vehicle? crate = null;
        var ants = new List<Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (k.IsDisposed) continue;
            if (k.Id == _autoCrate) crate = k;
            else if (_autoAnts.Contains(k.Id)) ants.Add(k);
        }
        if (crate == null || ants.Count < _autoAnts.Count)
        {
            if (wall - _autoSince > 30) { Log.Warn($"cargo lift: the crate or its units did not appear: no taking off the lift"); _autoCrate = null; }
            return;
        }
        StarAntCarry.Job? job = StarAntCarry.OfCrate(crate);
        switch (_autoStep)
        {
            case 0:
                if (wall - _autoSince < 1.0) return;               // a moment for them to stand on the platform
                string msg = StarAntCarry.Start(crate, ants);
                Log.Info($"cargo lift: the units lift '{crate.Id}' by themselves{(msg.Length > 0 ? ": " + msg : "")}");
                _autoStep = msg.Length > 0 ? 3 : 1;
                break;
            case 1:
                if (job == null) { _autoStep = 3; break; }
                if (job.Stage == StarAntCarry.Stage.Carry && !job.HasGoal)
                {
                    StarAntCarry.MoveOut(job);
                    Log.Info($"cargo lift: '{crate.Id}' straight off the lift, past the ramps");
                    _autoStep = 2;
                }
                break;
            case 2:
                // off it and waiting: the player's from here (a blueprint, or anything else they say)
                if (job == null || job.Stage == StarAntCarry.Stage.Carry && !job.HasGoal && OutwardZ(job.Pose) == null) { _autoStep = 3; _autoCrate = null; Log.Info("cargo lift: off the lift, waiting for its blueprint"); }
                break;
        }
    }
    private static readonly HashSet<string> _antsComing = new();

    // ------------------------------------------------------------------ the platform's inductive pad (user 11-06: on the lift itself, for now, till the Optimus build pads on the ground)
    /// <summary>Charging power per unit on the platform (W): a flat battery full in 30 min (docs/OPTIMUS_CRATE.md: the same time as the Optimus). Taken from the ship's batteries.</summary>
    public const double PadWatts = StarAnt.BatteryCapacityJ / 1800;
    private static double _chargeAt = double.NaN;
    public static int Charging { get; private set; }
    public static bool ShipBatteryFlat { get; private set; }

    private static void ChargeStep()
    {
        double now = KsaBridge.Now;
        if (double.IsNaN(_chargeAt) || now < _chargeAt) { if (double.IsNaN(_chargeAt) || now < _chargeAt - 60) _chargeAt = now; return; }
        double dt = now - _chargeAt;
        if (dt < 0.5) return;
        _chargeAt = now;
        dt = Math.Min(dt, 3600);
        int n = 0;
        bool flat = false;
        if (Universe.CurrentSystem != null && _floors.Length > 0)
            foreach (Vehicle u in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (u is KittenEva || u.IsDisposed || !StarAnt.Is(u)) continue;
                double3 at = StarAnt.CcfOf(u);
                Floor? f = _floors.FirstOrDefault(fl => Math.Abs(double3.Dot(at - fl.Centre, fl.Y)) <= PlatHalfY && Math.Abs(double3.Dot(at - fl.Centre, fl.Z)) <= PlatHalfZ
                    && Math.Abs(double3.Dot(at - fl.Centre, fl.Up)) < 1.5);
                if (f == null || f.Ship.IsDisposed) continue;
                double want = Math.Min(PadWatts * dt, (1 - StarAnt.BatteryFraction(u)) * StarAnt.BatteryCapacityJ);
                if (want <= 1) continue;
                double got = HlsPower.Draw(f.Ship, want);
                if (got < want * 0.5) flat = true;
                StarAnt.Charge(u, got);
                n++;
            }
        if (n != Charging) Log.Info($"cargo lift: {n} StarAnt(s) charging on the platform's pad");
        Charging = n;
        ShipBatteryFlat = flat;
    }

    /// <summary>For the saved game (StarAntSave).</summary>
    internal sealed class SavedLift
    {
        public bool Picked { get; set; }
        public int Aboard { get; set; } = -1;
        public float BaseKg { get; set; }
        public int Auto { get; set; }
        public string? Ship { get; set; }
        public string[] Boarding { get; set; } = Array.Empty<string>();
        public bool Boarded { get; set; }
        public string Text { get; set; } = "";
    }

    internal static SavedLift SaveState() => new()
    {
        Picked = _picked, Aboard = AntsAboard, BaseKg = _baseKg, Auto = (int)_auto, Ship = _autoShip?.Id, Boarding = _boarding.Where(b => !b.IsDisposed).Select(b => b.Id).ToArray(),
        Boarded = _boarded, Text = _autoText,
    };

    /// <summary>Back from a saved game, with its vehicles already there (the ship and the units by their ids).</summary>
    internal static void LoadState(SavedLift s, Func<string, Vehicle?> byId)
    {
        _picked = s.Picked;
        if (s.Aboard >= 0) { AntsAboard = s.Aboard; _aboardFromSave = true; }
        if (s.BaseKg > 0) _baseKg = s.BaseKg;
        _autoShip = s.Ship != null ? byId(s.Ship) : null;
        _auto = _autoShip == null ? Auto.None : (Auto)s.Auto;
        _boarding.Clear();
        foreach (string id in s.Boarding) if (byId(id) is Vehicle b) _boarding.Add(b);
        _boarded = s.Boarded;
        _autoText = s.Text;
        _fetching = false;
    }

    /// <summary>A game loaded: everything kept in here is from the old one.</summary>
    internal static void ResetForLoad()
    {
        _picked = false; _fetching = false; _antsCounted = false; _aboardFromSave = false; _baseKg = 0; _auto = Auto.None; _autoShip = null; _boarding.Clear(); _boarded = false; _autoText = "";
        AntsAboard = CargoLiftGeo.AntsAboard; _antsComing.Clear(); _crateCheck = 0; _chargeAt = double.NaN;
    }

    /// <summary>Called once per frame.</summary>
    public static void FrameUpdate()
    {
        UpdateFloors();
        StarAntSave.ApplyPending();
        AutoStep();
        AutoOffStep();
        ChargeStep();
        if (_antsComing.Count > 0 && Universe.CurrentSystem != null)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (_antsComing.Remove(k.Id)) VirtualConstellation.Materializing.Remove(k.Id);
    }

    // ------------------------------------------------------------------ the crate
    private static int _out;                           // crates of a cargo ship on the ground
    private static double _crateCheck;
    private static bool _picked, _fetching;
    private static float _baseKg;

    public static bool IsCrate(Vehicle k) => k.Id.EndsWith(" crate", StringComparison.Ordinal) || k.Id.EndsWith(" crate 2", StringComparison.Ordinal);

    public static int CratesOut() { Refresh(); return _out; }
    public static bool OnPlatform() { Refresh(); return _out == 0 || (_out == 1 && _picked); }
    public static bool Hanging() { Refresh(); return _out == 0 || (_out == 1 && !_picked); }
    public static bool CanFetch(Vehicle v) => CratesOut() == 1 && !_picked && !_fetching && Time(v) <= CargoLiftGeo.DoorsOpen + 0.01 && !Moving(v);
    public static bool Fetching => _fetching;

    /// <summary>What to press next, so that the panel never leaves the pilot guessing.</summary>
    public static string NextStep(Vehicle v)
    {
        double t = Time(v);
        if (Fetching) return "wait: taking the next crate";
        if (Moving(v)) return "wait, or STOP";
        if (t < CargoLiftGeo.DoorsOpen - 0.01) return CanFetch(v) ? "LOAD NEXT CRATE" : "OPEN DOORS";
        if (t < CargoLiftGeo.ArmsOut - 0.01) return CanFetch(v) ? "LOAD NEXT CRATE" : OnPlatform() ? "ARMS OUT" : "CLOSE DOORS";
        if (t < CargoLiftGeo.Lowered - 0.01) return OnPlatform() ? "LOWER (only once landed)" : "ARMS IN";
        return OnPlatform() ? "RELEASE CRATE" : "RAISE";
    }

    private static KeyframeAnimationModule? FindHoist(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.TemplateId == CargoLiftGeo.HoistModule) return a;
        return null;
    }

    private static double HoistTime(Vehicle v)
    {
        var a = FindHoist(v);
        if (a == null) return 0;
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            return al.GetModuleAndState(a).State.TimeCurrent;
        return a.TimeGoal;
    }

    /// <summary>The cables let the hanging crate down onto the platform, which is inside and empty (user 11-05: no jumps). Doors open or closed:
    /// it all stays in the bay. A clip of its own: the lift's does not move.</summary>
    public static string Fetch(Vehicle v)
    {
        if (!CanFetch(v)) return "the platform must be back inside, arms in";
        if (FindHoist(v) is not { } h) return "no hoist on this ship";
        h.TimeGoal = (float)CargoLiftGeo.HoistEnd;
        _fetching = true;
        return "";
    }

    /// <summary>Each step of a cargo ship: the fetch's turns and the mass it has left.</summary>
    public static void Update(Vehicle v)
    {
        if (!Has(v)) return;
        if (_fetching && HoistTime(v) >= CargoLiftGeo.HoistEnd - 0.01)
        {
            // down on the platform: from here it is the platform's crate, in the same place; the hanging one and its cables stop being drawn
            _picked = true;
            _fetching = false;
            if (FindHoist(v) is { } h) h.TimeGoal = 0;
        }
        // the crates are in the nose's mass: each one let go comes off it
        foreach (Part p in v.Parts.Parts)
        {
            if (p.Template.Id != CargoLiftGeo.Nose) continue;
            foreach (InertMass im in p.Modules.Get<InertMass>())
            {
                if (_baseKg <= 0) _baseKg = im.MassPropertiesAsmb.Props.Mass;
                float want = _baseKg - (float)(CratesOut() * CargoLiftGeo.CrateKg + (CargoLiftGeo.AntsAboard - AntsAboard) * CargoLiftGeo.AntKg);
                if (Math.Abs(im.MassPropertiesAsmb.Props.Mass - want) > 1)
                {
                    var mp = im.MassPropertiesAsmb;
                    mp.Props.Mass = want;
                    p.SetInertMassPropertiesAsmb(in mp);
                    v.UpdateVehicleConfiguration();
                    Log.Info($"'{v.Id}': nose mass now {want / 1000:0.0} t ({CratesOut()} crate(s) off)");
                }
                break;
            }
            break;
        }
    }

    /// <summary>Let go: the crate on the platform becomes a vehicle of its own on the ground. Only the look on the platform goes away: the
    /// nose's mass does not count it yet.</summary>
    public static string Release(Vehicle v)
    {
        if (!KsaBridge.OnGround(v)) return "only once landed";
        if (Time(v) < CargoLiftGeo.Lowered - 0.01) return "the platform is not on the ground";
        int n = CratesOut();
        if (n >= 2) return "no crate left";
        if (n == 1 && !_picked) return "no crate on the platform: fetch the next one";
        if (v.Orbit.Parent is not Celestial c) return "no body here";
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(CargoLiftGeo.CratePart);
        if (tpl == null) return "crate part not found";
        try
        {
            var root = new Part(tpl.Id, tpl);
            PartTree tree = root.CreateOwnTree();
            tree.ResetCachedPosMatrixValues();
            tree.ReinitializeDerivedValues();
            var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
            var (min, max) = tree.ComputeBoundingBoxAsmb();
            // straight under the platform: the nose's +Z from the ship's axis, in the world
            doubleQuat cci2cce = c.GetCci2Cce();
            double3 zCci = new double3(0, 0, 1).Transform(v.Body2Cce).Transform(cci2cce.Inverse());
            double3 at = v.Orbit.StateVectors.PositionCci + zCci * CargoLiftGeo.OutZ;
            // on the platform as it is: straight down from a ship leaning 2.3 degrees, the centre of mass 20 m up, it was 0.8 m off (11-05)
            if (_floors.FirstOrDefault() is Floor onFloor) at = onFloor.Centre.Transform(c.GetCcf2Cce()).Transform(cci2cce.Inverse());
            var (lat, lon) = KsaBridge.LatLonOf(c, KsaBridge.V(at));
            var st = Vehicle.GetInitialKinematicStateForLocation(c, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(255, 200, 0, 255));
            // squared with the ship: its long side (Y) along the ship's Y
            double3 wanted = new double3(0, 1, 0).Transform(v.Body2Cce).Transform(st.Body2Cce.Inverse());
            doubleQuat yaw = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(wanted.Z, wanted.Y));
            st.Body2Cce = st.Body2Cce * yaw;
            st.BodyRates = st.BodyRates.Transform(yaw.Inverse());
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = v.Id + (n == 0 ? " crate" : " crate 2"),
                Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = _floors.FirstOrDefault() is Floor fl ? Raised(st.Orbit, fl.TopH) : st.Orbit, Root = tree.Root,
            });
            _out = n + 1;
            if (_out == 2) _picked = false;
            Log.Info($"'{v.Id}': crate let go at {lat:0.00000},{lon:0.00000}");
            SpawnAnts(v);
            if (_lastSpawned.Count > 0)
            {
                _autoCrate = v.Id + (n == 0 ? " crate" : " crate 2");
                _autoAnts.Clear();
                _autoAnts.AddRange(_lastSpawned);
                _autoStep = 0;
                _autoSince = Environment.TickCount64 / 1000.0;
            }
            return "";
        }
        catch (Exception ex)
        {
            Log.Error("cargo lift: could not let the crate go", ex);
            return "failed, see the log";
        }
    }

    /// <summary>How many crates are on the ground, counted from the vehicles (so it survives a reload). By model, so with two cargo ships at once
    /// their looks go together.</summary>
    private static void Refresh()
    {
        double now = Environment.TickCount64 / 1000.0;
        if (now < _crateCheck) return;
        _crateCheck = now + 2;
        try
        {
            int n = 0;
            if (Universe.CurrentSystem != null)
                foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                    if (IsCrate(k)) n++;
            _out = n;
            if (!_antsCounted && Universe.CurrentSystem != null)
            {
                _antsCounted = true;
                int outside = 0, top = 0;
                foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                {
                    int at = k.Id.IndexOf(" StarAnt ", StringComparison.Ordinal);
                    if (at < 0) continue;
                    outside++;
                    if (int.TryParse(k.Id.AsSpan(at + 9), out int num)) top = Math.Max(top, num);
                }
                if (!_aboardFromSave) AntsAboard = Math.Max(0, CargoLiftGeo.AntsAboard - outside);
                // the next one after the highest in use: by the count, units 1 and 2 taken back left 3 and 4 out, and the next was another '3' (11-06)
                _antSerial = top;
            }
        }
        catch { }
    }

    public static void Apply(Harmony h)
    {
        try
        {
            var add = AccessTools.Method(typeof(PartModelDynamic), "AddInstance",
                new[] { typeof(PartModelDynamic.PerInstanceData), typeof(PerInstanceDent), typeof(IViewport), typeof(int) });
            if (add != null) h.Patch(add, prefix: new HarmonyMethod(typeof(CargoLift), nameof(CratePrefix)));
        }
        catch (Exception ex) { Log.Error("cargo lift: hook failed", ex); }
    }

    private static bool CratePrefix(PartModelDynamic __instance)
    {
        string? id = __instance.Template?.Key;   // KSA 6067: template Id became Key
        if (id == CargoLiftGeo.CrateModel) return OnPlatform();
        if (id == CargoLiftGeo.AntsModel) return AntsAboard > 0;
        if (id == CargoLiftGeo.ShelfModel || (id != null && id.StartsWith(CargoLiftGeo.HoistModelPrefix, StringComparison.Ordinal))) return Hanging();
        return true;
    }

    public static string Text(Vehicle v)
    {
        double t = Time(v);
        if (Fetching) return "taking the next crate ...";
        string s = t <= 1e-2 ? "stowed, doors closed"
            : t < CargoLiftGeo.DoorsOpen - 1e-2 ? "doors moving"
            : t <= CargoLiftGeo.DoorsOpen + 1e-2 ? "doors open"
            : t < CargoLiftGeo.ArmsOut - 1e-2 ? "arms moving"
            : t <= CargoLiftGeo.ArmsOut + 1e-2 ? "arms out, platform up"
            : t < CargoLiftGeo.Lowered - 1e-2 ? $"platform {Down(v):0.0} m down"
            : t <= CargoLiftGeo.Lowered + 1e-2 ? "platform on the ground"
            : t < CargoLiftGeo.End - 1e-2 ? "ramps moving"
            : "ramps down";
        return Moving(v) ? s + " ..." : s;
    }
}
