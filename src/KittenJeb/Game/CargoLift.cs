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
    private enum Auto { None, Fetch, Lowering, Back, Riders, Raising }

    /// <summary>What one cargo ship has left aboard and what its lift is doing. 12-24 (user: "imaginate que tengo 20 HLS 20 Cargo en una base"): it was one for
    /// the whole game - with the first ship's crates on the ground, a second one had "nothing left aboard".</summary>
    private sealed class Lift
    {
        public int Ants = CargoLiftGeo.AntsAboard;     // they travel under the first crate, from Earth (user 11-05). Those already out on a reload are counted off (Refresh)
        public bool AntsCounted, AntsFromSave;
        public int AntSerial;
        public Auto Auto;
        public readonly List<Vehicle> Boarding = new();
        public bool Boarded;
        public string Text = "";
        public int Out;                                // its crates let go (never less than it was: one opened or taken away is not aboard again)
        public double CheckAt;
        public bool Picked, Fetching;
        public float BaseKg;
        // the crate its units are taking off the lift by themselves
        public string? OffCrate;
        public readonly List<string> OffAnts = new();
        public int OffStep;
        public double OffSince;
    }

    private static System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Lift> _lifts = new();
    private static Lift Of(Vehicle v) => _lifts.GetOrCreateValue(v);

    /// <summary>Every cargo ship there is.</summary>
    public static List<Vehicle> Ships()
    {
        var l = new List<Vehicle>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (k is not KittenEva && !k.IsDisposed && Has(k)) l.Add(k);
        return l;
    }

    /// <summary>A lift, hoist or automatic unloading at work, on any ship.</summary>
    public static bool AnyBusy()
    {
        foreach (Vehicle v in Ships()) if (Moving(v) || Fetching(v) || AutoText(v).Length > 0) return true;
        return false;
    }

    public static int AntsAboard(Vehicle v) { Refresh(v); return Of(v).Ants; }
    public static string AutoText(Vehicle v) => Of(v) is { } l && l.Auto != Auto.None ? l.Text : "";

    /// <summary>UNLOAD: the next crate fetched if it hangs, doors, arms, lift to the ground, ramps; on the platform the crate and the units aboard become vehicles.</summary>
    public static string Unload(Vehicle v)
    {
        Lift l = Of(v);
        if (!KsaBridge.OnGround(v)) return "only once landed";
        if (l.Auto != Auto.None) return "busy: " + l.Text;
        if (CratesOut(v) >= 2 && AntsAboard(v) == 0) return "nothing left aboard";
        if (!OnPlatform(v) && CratesOut(v) < 2 && !CanFetch(v))
        {
            GoTo(v, CargoLiftGeo.DoorsOpen);
            l.Auto = Auto.Fetch;
            l.Text = "platform going in for the next crate";
            return "";
        }
        l.Auto = Auto.Fetch;
        l.Text = "getting the crate";
        return "";
    }

    public static bool CanRaise(Vehicle v) => Of(v).Auto == Auto.Riders;

    /// <summary>RAISE: with the units locked on the platform, it takes them up. When the player says.</summary>
    public static void Raise(Vehicle v)
    {
        Lift l = Of(v);
        if (l.Auto != Auto.Riders) return;
        // aboard from here, as they come down (user 11-06: no warp while four vehicles rode the lift up): the platform's own model of them goes up with it, at the lift's warp
        if (StarAntCarry.BoardingOf(v) is { } riders) StarAntCarry.EndBoarding(riders);
        foreach (Vehicle u in l.Boarding)
            if (!u.IsDisposed)
            {
                l.Ants++;
                VirtualConstellation.DestroySilently(u);
            }
        l.Boarding.Clear();
        Log.Info($"'{v.Id}': {l.Ants} StarAnt(s) aboard, going up");
        GoTo(v, CargoLiftGeo.ArmsOut);
        l.Auto = Auto.Raising;
        l.Text = "taking them up";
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
        Lift l = Of(v);
        if (l.Auto != Auto.None) return "busy: " + l.Text;
        Floor? own = _floors.FirstOrDefault(x => x.Ship == v);
        var list = units.Where(u => StarAntCarry.OfAnt(u) == null).Take(4).ToList();
        if (list.Count == 0) return "select the free units to take back";
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && IsCrate(k) && own != null && Over(own, StarAnt.CcfOf(k))) return "there is a crate on the platform: take it off first";
        l.Boarding.Clear();
        l.Boarding.AddRange(list);
        l.Auto = Auto.Back;
        l.Text = "lift going down for the units";
        GoTo(v, CargoLiftGeo.End);
        return "";
    }

    private static void AutoStep()
    {
        foreach (Vehicle v in Ships())
            if (Of(v) is { } l && l.Auto != Auto.None) AutoStep(v, l);
    }

    private static void AutoStep(Vehicle v, Lift l)
    {
        bool moving = Moving(v);
        switch (l.Auto)
        {
            case Auto.Fetch:
                if (OnPlatform(v) || CratesOut(v) >= 2)
                {
                    GoTo(v, CargoLiftGeo.End);
                    l.Auto = Auto.Lowering;
                    l.Text = "doors, arms, lift, ramps";
                }
                else if (!Fetching(v) && !moving && CanFetch(v)) Fetch(v);
                break;
            case Auto.Lowering:
                if (!moving && Time(v) >= CargoLiftGeo.End - 0.01)
                {
                    string msg = OnPlatform(v) && CratesOut(v) < 2 ? Release(v) : "none";
                    if (msg == "none") SpawnAnts(v);
                    else if (msg.Length > 0) Log.Warn($"cargo lift: {msg}");
                    l.Auto = Auto.None;
                }
                break;
            case Auto.Back:
                if (!moving && Time(v) >= CargoLiftGeo.End - 0.01)
                {
                    StarAntCarry.Job? job = StarAntCarry.BoardingOf(v);
                    if (job == null)
                    {
                        if (l.Boarded)
                        {
                            // the units could not get there: all stays as it is, nothing left half done
                            Log.Warn("cargo lift: the units did not board");
                            l.Boarding.Clear();
                            l.Boarded = false;
                            l.Auto = Auto.None;
                            break;
                        }
                        string msg = StarAntCarry.Board(v, l.Boarding);
                        if (msg.Length > 0) { Log.Warn($"cargo lift: {msg}"); l.Auto = Auto.None; break; }
                        l.Boarded = true;
                        l.Text = "units boarding";
                    }
                    else if (job.Stage == StarAntCarry.Stage.Rider)
                    {
                        l.Auto = Auto.Riders;
                        l.Boarded = false;
                        l.Text = "all on the platform: RAISE when you want";
                    }
                }
                break;
            case Auto.Raising:
                if (!moving && Time(v) <= CargoLiftGeo.ArmsOut + 0.01)
                {
                    GoTo(v, CargoLiftGeo.DoorsOpen);
                    l.Auto = Auto.None;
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

    private static bool Over(Floor f, double3 ccf)
    {
        double3 d = ccf - f.Centre;
        return Math.Abs(double3.Dot(d, f.Y)) <= PlatHalfY && Math.Abs(double3.Dot(d, f.Z)) <= PlatHalfZ;
    }

    private static bool OnFloor(Vehicle u) => FloorAt(StarAnt.CcfOf(u), out double _) && OutwardZ(StarAnt.CcfOf(u)) != null;

    private static void SpawnAnts(Vehicle v)
    {
        _lastSpawned.Clear();
        Lift l = Of(v);
        int aboard = AntsAboard(v);
        if (aboard <= 0 || v.Parent is not Celestial c) return;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(StarAntGeo.Part);
        Floor? f = _floors.FirstOrDefault(x => x.Ship == v);
        if (tpl == null || f == null) return;
        doubleQuat ccf2Cce = c.GetCcf2Cce(), cci2Cce = c.GetCci2Cce();
        int n = Math.Min(aboard, 4);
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
            string id;
            do id = $"{v.Id} StarAnt {++l.AntSerial}"; while (Universe.CurrentSystem!.All.TryGet(id, out Astronomical _));
            VirtualConstellation.Materializing.Add(id);
            _antsComing.Add(id);
            _lastSpawned.Add(id);
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = id, Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = Raised(st.Orbit, f.TopH), Root = tree.Root,
            });
        }
        l.Ants -= n;
        Log.Info($"'{v.Id}': {n} StarAnts on the platform, {l.Ants} left aboard");
    }

    private static readonly List<string> _lastSpawned = new();

    // ------------------------------------------------------------------ down with its units under it: they lift it and take it straight off the lift, and wait (user 11-06: one
    // click too early sent them off on their own; this part is not the player's)

    /// <summary>The crate the units are taking off the lift by themselves, if any.</summary>
    public static bool TakingOff(Vehicle crate)
    {
        foreach (var (_, l) in _lifts) if (l.OffCrate != null && crate.Id == l.OffCrate && l.OffStep < 3) return true;
        return false;
    }

    private static void AutoOffStep()
    {
        foreach (Vehicle v in Ships())
            if (Of(v) is { OffCrate: not null } l) AutoOffStep(l);
    }

    private static void AutoOffStep(Lift l)
    {
        double wall = Environment.TickCount64 / 1000.0;
        Vehicle? crate = null;
        var ants = new List<Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (k.IsDisposed) continue;
            if (k.Id == l.OffCrate) crate = k;
            else if (l.OffAnts.Contains(k.Id)) ants.Add(k);
        }
        if (crate == null || ants.Count < l.OffAnts.Count)
        {
            if (wall - l.OffSince > 30) { Log.Warn($"cargo lift: the crate or its units did not appear: no taking off the lift"); l.OffCrate = null; }
            return;
        }
        StarAntCarry.Job? job = StarAntCarry.OfCrate(crate);
        switch (l.OffStep)
        {
            case 0:
                if (wall - l.OffSince < 1.0) return;               // a moment for them to stand on the platform
                string msg = StarAntCarry.Start(crate, ants);
                Log.Info($"cargo lift: the units lift '{crate.Id}' by themselves{(msg.Length > 0 ? ": " + msg : "")}");
                l.OffStep = msg.Length > 0 ? 3 : 1;
                break;
            case 1:
                if (job == null) { l.OffStep = 3; break; }
                if (job.Stage == StarAntCarry.Stage.Carry && !job.HasGoal)
                {
                    StarAntCarry.MoveOut(job);
                    Log.Info($"cargo lift: '{crate.Id}' straight off the lift, past the ramps");
                    l.OffStep = 2;
                }
                break;
            case 2:
                // off it and waiting: the player's from here (a blueprint, or anything else they say)
                if (job == null || job.Stage == StarAntCarry.Stage.Carry && !job.HasGoal && OutwardZ(job.Pose) == null) { l.OffStep = 3; l.OffCrate = null; Log.Info("cargo lift: off the lift, waiting for its blueprint"); }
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

    /// <summary>One ship's, for the saved game (StarAntSave).</summary>
    internal sealed class SavedLift
    {
        public string? Id { get; set; }                // the ship (since 12-24; before, one record for the whole game)
        public int Out { get; set; } = -1;
        public bool Picked { get; set; }
        public int Aboard { get; set; } = -1;
        public float BaseKg { get; set; }
        public int Auto { get; set; }
        public string? Ship { get; set; }              // the old record: the ship unloading by itself then
        public string[] Boarding { get; set; } = Array.Empty<string>();
        public bool Boarded { get; set; }
        public string Text { get; set; } = "";
    }

    internal static List<SavedLift> SaveAll() => Ships().Select(v =>
    {
        int crates = CratesOut(v), ants = AntsAboard(v);
        Lift l = Of(v);
        return new SavedLift
        {
            Id = v.Id, Out = crates, Picked = l.Picked, Aboard = ants, BaseKg = l.BaseKg, Auto = (int)l.Auto, Ship = l.Auto != Auto.None ? v.Id : null,
            Boarding = l.Boarding.Where(b => !b.IsDisposed).Select(b => b.Id).ToArray(), Boarded = l.Boarded, Text = l.Text,
        };
    }).ToList();

    /// <summary>Back from a saved game, with its vehicles and sites already there. A game saved before 12-24 has one record: that of the ship
    /// unloading, else of the one with a crate out, else of the first; the others start from what is on the ground.</summary>
    internal static void LoadAll(List<SavedLift>? all, SavedLift? old, Func<string, Vehicle?> byId)
    {
        if (all != null) { foreach (SavedLift s in all) if (s.Id != null && byId(s.Id) is Vehicle v) Load(v, s, byId); return; }
        if (old == null) return;
        var ships = Ships();
        Vehicle? o = (old.Ship != null ? byId(old.Ship) : null) ?? ships.FirstOrDefault(s => CratesOut(s) > 0) ?? ships.FirstOrDefault();
        if (o == null) return;
        Load(o, old, byId);
        // the colony ship's second load is the supply container, a site and not a crate vehicle: out once it is on the ground
        Vehicle? st = IsStarterShip(o) ? o : ships.FirstOrDefault(IsStarterShip);
        if (st != null && Base.BaseWorld.Sites.Any(Base.ColonyKit.Is)) Of(st).Out = Math.Min(2, CratesOut(st) + 1);
    }

    private static void Load(Vehicle v, SavedLift s, Func<string, Vehicle?> byId)
    {
        Lift l = Of(v);
        l.Picked = s.Picked;
        if (s.Out > 0) l.Out = Math.Max(l.Out, Math.Min(2, s.Out));
        if (s.Aboard >= 0) { l.Ants = s.Aboard; l.AntsFromSave = true; }
        if (s.BaseKg > 0) l.BaseKg = s.BaseKg;
        l.Auto = (Auto)s.Auto;
        l.Boarding.Clear();
        foreach (string id in s.Boarding) if (byId(id) is Vehicle b) l.Boarding.Add(b);
        l.Boarded = s.Boarded;
        l.Text = s.Text;
        l.Fetching = false;
    }

    /// <summary>A game loaded: everything kept in here is from the old one.</summary>
    internal static void ResetForLoad()
    {
        _lifts = new();
        _supplies = new();
        _antsComing.Clear(); _lastSpawned.Clear(); _chargeAt = double.NaN;
    }

    /// <summary>Called once per frame.</summary>
    public static void FrameUpdate()
    {
        UpdateFloors();
        StarAntSave.ApplyPending();
        AutoStep();
        AutoOffStep();
        UnpackStep();
        ChargeStep();
        if (_antsComing.Count > 0 && Universe.CurrentSystem != null)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (_antsComing.Remove(k.Id)) VirtualConstellation.Materializing.Remove(k.Id);
    }

    // ------------------------------------------------------------------ the colony's starter cargo (user 12-22, the mission menu)
    /// <summary>The mission menu's "Cargo to Malapert" ship. Two loads, as the colony's first ship always had (user 12-22: "2 tipos de caja,
    /// una que tenia materiales etc... para poder empezar y la optimus"): the first UNLOAD is the Optimus crate, the second the supply crate
    /// (ColonyKit: every part of the first base, two prospectors, two excavators), taken off the lift and placed by the StarAnts as the first (12-23).</summary>
    public const string StarterId = "Colony Cargo";

    public static bool IsStarterShip(Vehicle v) => (v.Id.StartsWith(StarterId, StringComparison.Ordinal) || Econ.Money.S.Loads.ContainsKey(Econ.Fleet.LoadKey(v.Id))) && v is not KittenEva && !IsCrate(v);

    /// <summary>The colony ship's second crate: the supplies. Carried and put down as the Optimus crate is; where it is put down it opens (UnpackStep).</summary>
    public static bool IsSupply(Vehicle v) => IsCrate(v) && Econ.Cargo.IsSupply(v.Id);          // 12-25: any of the two, as its ship was loaded

    private sealed class Supply { public double Since = double.NaN; public bool Aside; }
    private static System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Supply> _supplies = new();

    /// <summary>The supply crate standing on the ground, let go by its team: the units out of its way, then it is the open container (ColonyKit), its long
    /// side along the crate's, open toward the side its blueprint's arrow showed.</summary>
    private static void UnpackStep()
    {
        if (Universe.CurrentSystem == null) return;
        foreach (Vehicle v in Base.BaseWorld.Vehicles().Where(v => !v.IsDisposed && IsSupply(v)).ToList()) UnpackStep(v, _supplies.GetOrCreateValue(v));
    }

    private static void UnpackStep(Vehicle k, Supply s)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (k.Parent is not Celestial c || StarAntCarry.OfCrate(k) != null || TakingOff(k) || OutwardZ(StarAnt.CcfOf(k)) != null || !KsaBridge.OnGround(k)) { s.Since = double.NaN; s.Aside = false; return; }
        if (double.IsNaN(s.Since)) { s.Since = wall; return; }
        if (wall - s.Since < 3) return;
        double3 at = StarAnt.CcfOf(k), up = double3.Normalize(at), y = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(k));
        y = double3.Normalize(y - up * double3.Dot(y, up));
        var close = Base.BaseWorld.Vehicles().Where(u => u is not KittenEva && !u.IsDisposed && StarAnt.Is(u) && (StarAnt.CcfOf(u) - at).Length() < 4.8).ToList();
        if (close.Count > 0 && wall - s.Since < 40)
        {
            if (s.Aside) return;
            s.Aside = true;
            int n = 0;
            foreach (Vehicle u in close)
            {
                double3 d = StarAnt.CcfOf(u) - at;
                d -= up * double3.Dot(d, up);
                StarAnt.Order(u, at + (d.Length() > 0.1 ? double3.Normalize(d) : y) * (7 + 2 * (n++ % 2)));
            }
            return;
        }
        s.Since = double.NaN;
        s.Aside = false;
        string said = Base.ColonyKit.LandAt(c, at, -double3.Cross(up, y), k.Id, out bool ok);
        Base.BaseUi.Say(said);
        Log.Info($"cargo lift: '{k.Id}' opened where it was put - {said}");
        if (ok) VirtualConstellation.DestroySilently(k); else s.Since = wall + 60;
    }

    // ------------------------------------------------------------------ the crate
    public static bool IsCrate(Vehicle k) => k.Id.EndsWith(" crate", StringComparison.Ordinal) || k.Id.EndsWith(" crate 2", StringComparison.Ordinal);

    public static int CratesOut(Vehicle v) { Refresh(v); return Of(v).Out; }
    public static bool OnPlatform(Vehicle v) { Refresh(v); return Of(v) is var l && (l.Out == 0 || (l.Out == 1 && l.Picked)); }
    public static bool Hanging(Vehicle v) { Refresh(v); return Of(v) is var l && (l.Out == 0 || (l.Out == 1 && !l.Picked)); }
    public static bool CanFetch(Vehicle v) => CratesOut(v) == 1 && !Of(v).Picked && !Of(v).Fetching && Time(v) <= CargoLiftGeo.DoorsOpen + 0.01 && !Moving(v);
    public static bool Fetching(Vehicle v) => Of(v).Fetching;

    /// <summary>What to press next, so that the panel never leaves the pilot guessing.</summary>
    public static string NextStep(Vehicle v)
    {
        double t = Time(v);
        if (Fetching(v)) return "wait: taking the next crate";
        if (Moving(v)) return "wait, or STOP";
        if (t < CargoLiftGeo.DoorsOpen - 0.01) return CanFetch(v) ? "LOAD NEXT CRATE" : "OPEN DOORS";
        if (t < CargoLiftGeo.ArmsOut - 0.01) return CanFetch(v) ? "LOAD NEXT CRATE" : OnPlatform(v) ? "ARMS OUT" : "CLOSE DOORS";
        if (t < CargoLiftGeo.Lowered - 0.01) return OnPlatform(v) ? "LOWER (only once landed)" : "ARMS IN";
        return OnPlatform(v) ? "RELEASE CRATE" : "RAISE";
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
        Of(v).Fetching = true;
        return "";
    }

    /// <summary>Each step of a cargo ship: the fetch's turns and the mass it has left.</summary>
    public static void Update(Vehicle v)
    {
        if (!Has(v)) return;
        Lift l = Of(v);
        if (l.Fetching && HoistTime(v) >= CargoLiftGeo.HoistEnd - 0.01)
        {
            // down on the platform: from here it is the platform's crate, in the same place; the hanging one and its cables stop being drawn
            l.Picked = true;
            l.Fetching = false;
            if (FindHoist(v) is { } h) h.TimeGoal = 0;
        }
        // the crates are in the nose's mass: each one let go comes off it
        foreach (Part p in v.Parts.Parts)
        {
            if (p.Template.Id != CargoLiftGeo.Nose) continue;
            foreach (InertMass im in p.Modules.Get<InertMass>())
            {
                if (l.BaseKg <= 0) l.BaseKg = im.MassPropertiesAsmb.Props.Mass;
                float want = l.BaseKg - (float)(CratesOut(v) * CargoLiftGeo.CrateKg + (CargoLiftGeo.AntsAboard - AntsAboard(v)) * CargoLiftGeo.AntKg);
                if (Math.Abs(im.MassPropertiesAsmb.Props.Mass - want) > 1)
                {
                    var mp = im.MassPropertiesAsmb;
                    mp.Props.Mass = want;
                    p.SetInertMassPropertiesAsmb(in mp);
                    v.UpdateVehicleConfiguration();
                    Log.Info($"'{v.Id}': nose mass now {want / 1000:0.0} t ({CratesOut(v)} crate(s) off)");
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
        Lift l = Of(v);
        int n = CratesOut(v);
        if (n >= 2) return "no crate left";
        if (n == 1 && !l.Picked) return "no crate on the platform: fetch the next one";
        if (v.Orbit.Parent is not Celestial c) return "no body here";
        Econ.Fleet.KeepLoad(v.Id);
        bool supply = Econ.Cargo.BayOf(v.Id, n) == Econ.Cargo.Bay.Supplies;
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
            if (_floors.FirstOrDefault(x => x.Ship == v) is Floor onFloor) at = onFloor.Centre.Transform(c.GetCcf2Cce()).Transform(cci2cce.Inverse());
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
                Body2Cce = st.Body2Cce, BodyRates = st.BodyRates, Orbit = _floors.FirstOrDefault(x => x.Ship == v) is Floor fl ? Raised(st.Orbit, fl.TopH) : st.Orbit, Root = tree.Root,
            });
            l.Out = n == 0 && Econ.Cargo.BayOf(v.Id, 1) == Econ.Cargo.Bay.Empty ? 2 : n + 1;        // nothing in the second place: none left
            if (l.Out == 2) l.Picked = false;
            Log.Info($"'{v.Id}': crate let go at {lat:0.00000},{lon:0.00000}");
            SpawnAnts(v);
            // the supply crate comes down after the units: the four nearest free ones go and take it off the lift (user 12-23: "que hagan como con la caja de Optimus")
            if (supply && _lastSpawned.Count == 0)
            {
                double3 here = StarAnt.CcfOf(v);
                var near = Base.BaseWorld.Vehicles().Where(u => u is not KittenEva && !u.IsDisposed && StarAnt.Is(u) && StarAntCarry.OfAnt(u) == null
                    && StarAnt.OrderOf(u) == null && (StarAnt.CcfOf(u) - here).Length() < 250).OrderBy(u => (StarAnt.CcfOf(u) - here).Length()).Take(4).ToList();
                if (near.Count == 4) _lastSpawned.AddRange(near.Select(u => u.Id));
                Base.BaseUi.Say(near.Count == 4 ? "supply crate down: 4 StarAnts take it off the lift, then choose where it goes" : "supply crate down: select 4 StarAnts and right click the ground where it goes");
            }
            if (_lastSpawned.Count > 0)
            {
                l.OffCrate = v.Id + (n == 0 ? " crate" : " crate 2");
                l.OffAnts.Clear();
                l.OffAnts.AddRange(_lastSpawned);
                l.OffStep = 0;
                l.OffSince = Environment.TickCount64 / 1000.0;
            }
            return "";
        }
        catch (Exception ex)
        {
            Log.Error("cargo lift: could not let the crate go", ex);
            return "failed, see the log";
        }
    }

    /// <summary>How many of this ship's crates are out, counted from the vehicles named after it (a game saved before 12-24 kept no count).</summary>
    private static void Refresh(Vehicle v)
    {
        Lift l = Of(v);
        double now = Environment.TickCount64 / 1000.0;
        if (now < l.CheckAt) return;
        l.CheckAt = now + 2;
        try
        {
            if (Universe.CurrentSystem == null) return;
            string crate = v.Id + " crate", ant = v.Id + " StarAnt ";
            int n = 0, outside = 0, top = 0;
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (!k.Id.StartsWith(v.Id, StringComparison.Ordinal)) continue;
                if (k.Id == crate) n = Math.Max(n, 1);
                else if (k.Id == crate + " 2") n = 2;
                else if (k.Id.StartsWith(ant, StringComparison.Ordinal))
                {
                    outside++;
                    if (int.TryParse(k.Id.AsSpan(ant.Length), out int num)) top = Math.Max(top, num);
                }
            }
            l.Out = Math.Max(l.Out, n);
            if (!l.AntsCounted)
            {
                l.AntsCounted = true;
                if (!l.AntsFromSave) l.Ants = Math.Max(0, CargoLiftGeo.AntsAboard - outside);
                // the next one after the highest in use: by the count, units 1 and 2 taken back left 3 and 4 out, and the next was another '3' (11-06)
                l.AntSerial = Math.Max(l.AntSerial, top);
            }
        }
        catch (Exception ex) { Log.Debug($"cargo lift: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ whose parts are being drawn: KSA composes one vehicle at a time (PartTree), main thread
    /// <summary>The vehicle KSA is drawing right now, or null (the editor, our own models).</summary>
    public static Vehicle? Drawn { get; private set; }

    private static void DrawPrefix(PartTree __instance, out Vehicle? __state) { __state = Drawn; Drawn = __instance.OwningVehicle; }
    private static void DrawFinalizer(Vehicle? __state) => Drawn = __state;

    public static void Apply(Harmony h)
    {
        try
        {
            var add = AccessTools.Method(typeof(PartModelDynamic), "AddInstance",
                new[] { typeof(PartModelDynamic.PerInstanceData), typeof(PerInstanceDent), typeof(IViewport), typeof(int) });
            if (add != null) h.Patch(add, prefix: new HarmonyMethod(typeof(CargoLift), nameof(CratePrefix)));
            int hooked = 0;
            foreach (string name in new[] { "UpdateRenderData", "ComposeRenderData" })
                if (AccessTools.Method(typeof(PartTree), name) is { } m)
                {
                    h.Patch(m, prefix: new HarmonyMethod(typeof(CargoLift), nameof(DrawPrefix)), finalizer: new HarmonyMethod(typeof(CargoLift), nameof(DrawFinalizer)));
                    hooked++;
                }
            Log.Info($"cargo lift: each ship drawn with its own load ({hooked} of 2 hooks)");
        }
        catch (Exception ex) { Log.Error("cargo lift: hook failed", ex); }
    }

    private static bool CratePrefix(PartModelDynamic __instance)
    {
        string? id = __instance.Template?.Key;   // KSA 6067: template Id became Key
        if (Drawn is not Vehicle v) return true;         // in the editor: a full ship
        if (id == CargoLiftGeo.CrateModel) return OnPlatform(v);
        if (id == CargoLiftGeo.AntsModel) return AntsAboard(v) > 0;
        if (id == CargoLiftGeo.ShelfModel || (id != null && id.StartsWith(CargoLiftGeo.HoistModelPrefix, StringComparison.Ordinal))) return Hanging(v);
        return true;
    }

    public static string Text(Vehicle v)
    {
        double t = Time(v);
        if (Fetching(v)) return "taking the next crate ...";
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
