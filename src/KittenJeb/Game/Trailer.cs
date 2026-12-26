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
/// LegTest trailer=launch (user 12-18): the release video's first take, the double Starbase launch filmed by itself - "you program
/// it, I only record". Both stacks stand (padlaunch=1 padhold=1 second=STARLINK 58), drone shots round Starbase for PreRoll real
/// seconds, both countdowns started in the same frame, then the flight's moments published as cues in "Kitten.FilmCue" for
/// KittenToolCam's shot lists (no reference between the mods): tr.pad, tr.count, tr.liftoff, tr.climb, tr.hotstage, tr.boostback,
/// tr.btower, tr.wait (the ships in orbit: normal view, HUD back), tr.shiptower, done. Who is who goes in "Kitten.FilmTargets",
/// a Func&lt;string, object?&gt;: pad0 / pad1 (ECL point of each stack as it stood), ship0 / ship1, booster0 / booster1 (the vehicle
/// holding that pad's ship or booster: the stack itself before staging).
/// </summary>
internal static class Trailer
{
    private const string CueKey = "Kitten.FilmCue", TargetsKey = "Kitten.FilmTargets";

    public static string Scene = "";
    public static bool On => Scene != "" && _cue != "done" && _cue != "tr.wait";
    /// <summary>Real seconds of drone shots over the two standing stacks before the countdowns.</summary>
    public static double PreRoll = 70;

    private static string _cue = "";
    private static double _armedAt = double.NaN, _cueAt, _stagedAt = double.NaN, _allCaughtAt = double.NaN;
    private static readonly Dictionary<Vehicle, int> PadOfVehicle = new(ReferenceEqualityComparer.Instance);
    private static readonly double3[] PadCcf = new double3[2];
    private static readonly Dictionary<Vehicle, double> StillSince = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<Vehicle, (double3 ccf, double t)> LastCcf = new(ReferenceEqualityComparer.Instance);
    private static readonly HashSet<Vehicle> Caught = new(ReferenceEqualityComparer.Instance);
    private static bool _countStarted;
    private static double _alt0 = double.NaN;

    private static double Wall => Environment.TickCount64 / 1000.0;

    public static void Arm(string scene)
    {
        Scene = scene;
        _armedAt = Wall;
        AppDomain.CurrentDomain.SetData(TargetsKey, (Func<string, object?>)Target);
        Log.Info($"TRAILER: armed '{scene}', {PreRoll:0} s of drone shots before the countdowns");
    }

    /// <summary>A stage split: the new vehicle belongs to the same pad as the one it came from.</summary>
    public static void OnSplit(Vehicle original, Vehicle created)
    {
        if (Scene == "" || !PadOfVehicle.TryGetValue(original, out int pad)) return;
        PadOfVehicle[created] = pad;
    }

    public static void Update()
    {
        if (Scene == "") return;
        try { if (Scene == "launch") UpdateLaunch(); else if (Scene == "ships") UpdateShips(); else if (Scene == "dock") UpdateDock(); }
        catch (Exception ex) { Log.Debug($"trailer: {ex.Message}"); }
    }

    private static void UpdateLaunch()
    {
        if (_cue == "done") return;
        var all = Vehicles();
        if (!_countStarted)
        {
            Vehicle? a = Stack(all, 0), b = Stack(all, 1);
            if (a == null || b == null) return;
            if (_cue == "")
            {
                for (int i = 0; i < 2; i++)
                {
                    Vehicle s = i == 0 ? a : b;
                    PadOfVehicle[s] = i;
                    PadCcf[i] = ToCcf(s, s.GetPositionEcl());
                    if (i == 0) _alt0 = Alt(s);
                }
                Cue("tr.pad");
                Film.Hud(false);
            }
            if (Wall - _cueAt < PreRoll) return;
            PadLaunch.Start(a);
            PadLaunch.Start(b);
            _countStarted = true;
            Cue("tr.count");
            return;
        }
        // every vehicle that came from a stack carries its pad (OnSplit); the towers stay behind on the mounts
        Vehicle? s0 = Find(all, 0, ship: true), b0 = Find(all, 0, ship: false), b1 = Find(all, 1, ship: false);
        double alt0 = s0 != null && !double.IsNaN(_alt0) ? Alt(s0) - _alt0 : 0;   // metres climbed from the pad
        bool staged = b0 != null && s0 != null && !ReferenceEquals(b0, s0);
        if (staged && double.IsNaN(_stagedAt)) { _stagedAt = Wall; Log.Info("TRAILER: hot staging seen"); }
        switch (_cue)
        {
            case "tr.count":
                if (s0 != null && PadLaunch.Status(s0) == "liftoff" || alt0 > 30) Cue("tr.liftoff");
                break;
            case "tr.liftoff":
                if (alt0 > 2500) Cue("tr.climb");
                break;
            case "tr.climb":
                double f = s0 != null ? StarshipControl.BoosterPropellantFraction(s0) : double.NaN;
                if (staged || f <= Config.Current.Starship.BoosterStagingReserve + 0.04) Cue("tr.hotstage");
                break;
            case "tr.hotstage":
                if (staged && Wall - _stagedAt > 14) Cue("tr.boostback");
                break;
            case "tr.boostback":
                if (Low(b0, 9000) || Low(b1, 9000)) Cue("tr.btower");
                break;
            case "tr.btower":
                if (Held(b0) && Held(b1))
                {
                    if (double.IsNaN(_allCaughtAt)) { _allCaughtAt = Wall; Log.Info("TRAILER: both boosters held by the arms"); }
                    if (Wall - _allCaughtAt > 25) { Cue("tr.wait"); Film.Hud(true); _allCaughtAt = double.NaN; }
                }
                break;
            case "tr.wait":
                Vehicle? s1 = Find(all, 1, ship: true);
                if (Low(s0, 9000) || Low(s1, 9000)) { Cue("tr.shiptower"); Film.Hud(false); }
                break;
            case "tr.shiptower":
                Vehicle? t0 = Find(all, 0, ship: true), t1 = Find(all, 1, ship: true);
                if ((t0 == null || Held(t0)) && (t1 == null || Held(t1)))
                {
                    if (double.IsNaN(_allCaughtAt)) { _allCaughtAt = Wall; Log.Info("TRAILER: both ships held by the arms"); }
                    if (Wall - _allCaughtAt > 30) { Cue("done"); Film.Hud(true); Log.Info("TRAILER: done"); }
                }
                break;
        }
    }

    // ------------------------------------------------------------------ trailer=ships: the two ships coming home

    /// <summary>The flight-recorder row the ships start from (tools/replay/make_replay.py; 12-17 18:14 return at the real place, 45 km).</summary>
    public static double[]? ShipRow;
    public static string ShipCraft = "KJTRAILER_SHIP";
    /// <summary>Real seconds between the two ships (12-17 double flight: caught 42 s apart).</summary>
    public static double ShipLag = 40;
    private static double _towersAt = double.NaN, _shipAAt = double.NaN;
    private static Vehicle? _shipA, _shipB;

    private static void UpdateShips()
    {
        if (_cue == "done") return;
        var all = Vehicles();
        if (_shipA == null)
        {
            // both towers standing (the legtest's own on Pad 2, StarbaseTowers puts the other on Pad 1), then 15 s for the arms
            Vehicle? t0 = StarbaseTowers.At(0), t1 = StarbaseTowers.At(1);
            if (t0 == null || t1 == null || !Tower.IsAnchored(t0) || !Tower.IsAnchored(t1)) return;
            if (double.IsNaN(_towersAt))
            {
                _towersAt = Wall;
                for (int i = 0; i < 2; i++) PadCcf[i] = ToCcf(t0, PadPoint((Celestial)t0.Parent, i));
                Log.Info("TRAILER: both towers stand - the ships in 15 s");
                return;
            }
            if (Wall - _towersAt < 15) return;
            _shipA = LaunchShip(0);
            if (_shipA == null) return;
            _shipAAt = Wall;
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { _shipA.Id });
            Film.Hud(false);
            Cue("tr.entry");
            return;
        }
        if (_shipB == null && Wall - _shipAAt > ShipLag) _shipB = LaunchShip(1);   // null until it is there
        Vehicle? a = _shipA.IsDisposed ? null : _shipA, b = _shipB == null || _shipB.IsDisposed ? null : _shipB;
        double altA = a != null ? Agl(a) : 0;
        switch (_cue)
        {
            case "tr.entry":
                if (altA < 7000) Cue("tr.approach");
                break;
            case "tr.approach":
                if (altA < 2500) Cue("tr.flips");
                break;
            case "tr.flips":
                if (_shipB != null && (a == null || Held(a)) && (b == null || Held(b)))
                {
                    if (double.IsNaN(_allCaughtAt)) { _allCaughtAt = Wall; Log.Info("TRAILER: both ships held by the arms"); }
                    if (Wall - _allCaughtAt > 30) { Cue("done"); Film.Hud(true); Log.Info("TRAILER: done"); }
                }
                break;
        }
    }

    /// <summary>Drop height of the ships (the 12 km drop recipe, docs/SHIP_CATCH_REFERENCE.md), metres out along the arms.</summary>
    public static double DropAlt = 12000, DropOut = 150;
    private static readonly double[] _askedAt = { double.NaN, double.NaN };

    /// <summary>The ship of this pad dropped as in the proven catch tests (user 12-18: "como hemos probado"): spawned DropAlt m up,
    /// DropOut m out along its tower's arms, LAND to the pad's tower. Craft ShipCraft for Pad 2, ShipCraft + "_B" for Pad 1 (two
    /// names: the test spawns are found by name). Called each frame until the vehicle is there.</summary>
    private static Vehicle? LaunchShip(int pad)
    {
        string craft = pad == 0 ? ShipCraft : ShipCraft + "_B";
        if (double.IsNaN(_askedAt[pad]))
        {
            _askedAt[pad] = Wall;
            var (lat, lon) = StarbasePad.PadLatLon(pad);
            Vehicle? tower = StarbaseTowers.At(pad);
            if (tower != null)
            {
                var tm = Tower.Nearest(KsaBridge.V(tower.Orbit.StateVectors.PositionCci), 2000);
                if (tm != null && Tower.CatchPoint(tm.Value.tower, tm.Value.mz, 1, out var cp))
                {
                    var outAx = Tower.ArmsOutward(tm.Value.tower, cp);
                    var (cLat, cLon) = KsaBridge.LatLonOf(tower.Orbit.Parent, cp);
                    var (sLat, sLon) = KsaBridge.LatLonOf(tower.Orbit.Parent, cp + outAx * DropOut);
                    lat += sLat - cLat;
                    lon += sLon - cLon;
                }
            }
            LegTest.Spawn(craft, DropAlt, lat, lon);
            Log.Info(FormattableString.Invariant($"TRAILER: '{craft}' asked {DropAlt:0} m over {(pad == 0 ? "Pad 2" : "Pad 1")}, {DropOut:0} m out along the arms"));
            return null;
        }
        Vehicle? v = LegTest.Find(craft);
        if (v == null) { if (Wall - _askedAt[pad] > 60) { Log.Warn($"TRAILER: '{craft}' did not spawn"); _askedAt[pad] = double.NaN; } return null; }
        PadOfVehicle[v] = pad;
        var ap = Autopilots.For(v);
        var (plat, plon) = StarbasePad.PadLatLon(pad);
        ap.Landing.TargetMode = LandingTargetMode.Coordinates;
        ap.Landing.TargetLat = plat;
        ap.Landing.TargetLon = plon;
        Log.Info($"TRAILER: '{v.Id}' dropped for the tower of {(pad == 0 ? "Pad 2" : "Pad 1")}; LAND engage -> {ap.Engage(DriverKind.Landing)} ({ap.Landing.Status})");
        return v;
    }

    /// <summary>A pad's centre on the ground (Ecl, or its ground-fixed vector).</summary>
    private static double3 PadPoint(Celestial earth, int pad, bool ccf = false)
    {
        var (lat, lon) = StarbasePad.PadLatLon(pad);
        double3 c = earth.GetDirCcfFromLatLon(lat, lon) * earth.MeanRadius;
        return ccf ? c : earth.GetPositionEcl() + c.Transform(earth.GetCcf2Cce());
    }

    private static double Agl(Vehicle v) { try { return v.GetRadarAltitude(); } catch { return Alt(v); } }

    // ------------------------------------------------------------------ trailer=dock: the HLS meets the depot (outside shots)

    private static Vehicle? _hls, _depot;
    private static double _dockedAt = double.NaN;
    private static double3 _lastAxis;

    private static void UpdateDock()
    {
        if (_cue == "done") return;
        Vehicle? me = Program.ControlledVehicle;
        if (me == null) return;
        if (_hls == null)
        {
            // the HLS (A, flown) and the depot (B) the dock test put 300 m apart; both in orbit
            if (Alt(me) < 100_000) return;
            Vehicle? other = Vehicles().Where(v => !ReferenceEquals(v, me) && v.Parent == me.Parent && (v.GetPositionEcl() - me.GetPositionEcl()).Length() < 5000)
                                       .OrderBy(v => (v.GetPositionEcl() - me.GetPositionEcl()).Length()).FirstOrDefault();
            if (other == null) return;
            bool meIsDepot = (me.Id ?? "").Contains("DEPOT", StringComparison.OrdinalIgnoreCase);
            _hls = meIsDepot ? other : me; _depot = meIsDepot ? me : other;
            Film.Hud(false);
            Cue("tr.dockfar");
            Log.Info($"TRAILER: '{_hls.Id}' and '{_depot.Id}' {(other.GetPositionEcl() - me.GetPositionEcl()).Length():0} m apart");
            return;
        }
        if (_hls.IsDisposed) _hls = me;
        // the GO / NO-GO hold at ~100 m: its window is hidden while filming, the director answers GO (12-18 take: it waited)
        if (HlsPoll.Open && Wall - _cueAt > 6) { HlsPoll.Reply(true); Log.Info("TRAILER: GO given for the docking"); }
        bool merged = _depot == null || _depot.IsDisposed || ReferenceEquals(_depot, _hls);
        double d = merged ? 0 : (_depot!.GetPositionEcl() - _hls.GetPositionEcl()).Length();
        if (!merged) _lastAxis = (_depot!.GetPositionEcl() - _hls.GetPositionEcl()).Normalized();
        switch (_cue)
        {
            case "tr.dockfar": if (merged || d < 120) Cue("tr.docknear"); break;
            case "tr.docknear":
                if (merged)
                {
                    if (double.IsNaN(_dockedAt)) { _dockedAt = Wall; Cue("tr.docked"); Log.Info("TRAILER: docked"); }
                }
                break;
            case "tr.docked":
                if (Wall - _dockedAt > 90) { Cue("done"); Film.Hud(true); Log.Info("TRAILER: done"); }
                break;
        }
    }

    // ------------------------------------------------------------------ who is who

    private static object? Target(string name)
    {
        try
        {
            if (name == "sun") return Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) && sol != null ? sol.GetPositionEcl() : null;
            if (name == "hls") return _hls != null && !_hls.IsDisposed ? _hls : Program.ControlledVehicle;
            if (name == "depot") return _depot != null && !_depot.IsDisposed ? _depot : (_hls != null && !_hls.IsDisposed ? _hls : null);
            if (name == "axis") return _lastAxis;
            if (name.Length < 2 || !char.IsDigit(name[^1])) return null;
            int pad = name[^1] - '0';
            string kind = name[..^1];
            if (pad > 1) return null;
            if (kind == "pad") return FromCcf(PadCcf[pad]);
            if (kind == "ship" && Scene == "ships") { Vehicle? s = pad == 0 ? _shipA : _shipB; return s != null && !s.IsDisposed ? s : null; }
            var all = Vehicles();
            return kind switch
            {
                "ship" => Find(all, pad, ship: true),
                "booster" => Find(all, pad, ship: false),
                "tower" => StarbaseTowers.At(pad),
                _ => null,
            };
        }
        catch { return null; }
    }

    /// <summary>The standing stack on a pad (mount + booster + ship).</summary>
    private static Vehicle? Stack(List<Vehicle> all, int pad) =>
        all.FirstOrDefault(v => StarbasePad.PadOf(v) == pad && PadLaunch.Detect(v) && StarshipControl.IsBooster(v) && StarshipControl.IsShipStage(v));

    /// <summary>The vehicle of a pad holding its ship (ship=true) or its booster; a tower (mount) never counts.</summary>
    private static Vehicle? Find(List<Vehicle> all, int pad, bool ship)
    {
        foreach (Vehicle v in all)
        {
            if (!PadOfVehicle.TryGetValue(v, out int p) || p != pad) continue;
            if (ship ? StarshipControl.IsShipStage(v) : StarshipControl.IsBooster(v)) return v;
        }
        return null;
    }

    private static List<Vehicle> Vehicles()
    {
        var list = new List<Vehicle>();
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
                if (!v.IsDisposed && v is not KittenEva) list.Add(v);
        foreach (Vehicle gone in PadOfVehicle.Keys.Where(k => k.IsDisposed).ToList()) PadOfVehicle.Remove(gone);
        return list;
    }

    private static double Alt(Vehicle v) => v.Parent is Celestial c ? v.GetPositionCci().Length() - c.MeanRadius : 0;

    /// <summary>Below this height and within 40 km of Starbase, coming down.</summary>
    private static bool Low(Vehicle? v, double alt)
    {
        if (v == null || Alt(v) > alt) return false;
        double3 d = v.GetPositionEcl() - FromCcf(PadCcf[0]);
        return d.Length() < 40_000;
    }

    /// <summary>Hanging in the arms: within 60 m of its pad, 40-250 m up, still (under 0.6 m/s) for 3 real seconds.</summary>
    private static bool Held(Vehicle? v)
    {
        if (v == null) return false;
        if (Caught.Contains(v)) return true;
        if (!PadOfVehicle.TryGetValue(v, out int pad)) return false;
        double3 p = v.GetPositionEcl(), site = FromCcf(PadCcf[pad]);
        double3 up = (site - Body(v).GetPositionEcl()).Normalized();
        double3 d = p - site;
        double h = double3.Dot(d, up), side = (d - up * h).Length();
        // speed against the turning ground: the change of its ground-fixed position between frames (real time)
        double3 ccf = ToCcf(v, p);
        double speed = LastCcf.TryGetValue(v, out var last) && Wall - last.t > 0.05 && Wall - last.t < 1 ? (ccf - last.ccf).Length() / ((Wall - last.t) * Math.Max(Universe.SimulationSpeed, 1e-3)) : 99;
        if (!LastCcf.TryGetValue(v, out last) || Wall - last.t >= 0.25) LastCcf[v] = (ccf, Wall);
        bool still = side < 60 && h > -40 && h < 250 && speed < 0.6;
        if (!still) { StillSince.Remove(v); return false; }
        if (!StillSince.TryGetValue(v, out double since)) { StillSince[v] = Wall; return false; }
        if (Wall - since < 3) return false;
        Caught.Add(v);
        Log.Info($"TRAILER: '{v.Id}' held at its tower ({side:0.0} m off the pad centre, {h:0} m up)");
        return true;
    }

    // ------------------------------------------------------------------ frames

    private static Celestial Body(Vehicle v) => (Celestial)v.Parent;
    private static Celestial? _earth;

    private static double3 ToCcf(Vehicle v, double3 ecl)
    {
        _earth = Body(v);
        return (ecl - _earth.GetPositionEcl()).Transform(_earth.GetCcf2Cce().Inverse());
    }

    private static double3 FromCcf(double3 ccf) => _earth == null ? default : _earth.GetPositionEcl() + ccf.Transform(_earth.GetCcf2Cce());

    private static void Cue(string cue)
    {
        if (cue == _cue) return;
        _cue = cue;
        _cueAt = Wall;
        AppDomain.CurrentDomain.SetData(CueKey, cue);
        Log.Info(FormattableString.Invariant($"TRAILER: cue {cue} at {DateTime.Now:HH:mm:ss.fff}"));
    }
}
