using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// How a rover gets there: as the first load of a cargo ship, folded on its lift's platform (drawn there until it is let go), then it comes off the platform by itself, sideways on its six
/// wheels; or ordered from the colony's menu. A new one brings a small kit for stones and a first experiment. And what is saved of each.
/// </summary>
internal static class RoverCargo
{
    public const double Usd = 60e6;
    /// <summary>How far from the platform's middle it stops: clear of the ramp by half a metre.</summary>
    public const double OffM = 2.25 + CargoLiftGeo.RampRun + RoverGeo.Half + 0.6;

    private static readonly Dictionary<string, string> Off = new();                                            // rover -> the ship whose platform it is on
    private static readonly HashSet<string> Kitted = new();
    private static readonly Dictionary<string, double> Since = new();
    private static double _at;

    public static void Apply(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) }), postfix: new HarmonyMethod(typeof(RoverCargo), nameof(DrawPostfix)));
    }

    // ------------------------------------------------------------------ let go
    /// <summary>Its first load is a rover and it has not been let go.</summary>
    public static bool Carries(Vehicle ship) => Econ.Cargo.BayOf(ship.Id, 0) == Econ.Cargo.Bay.Rover && CargoLift.CratesOut(ship) == 0;

    public static string NewName()
    {
        for (int n = 1; ; n++) if (!RoverOps.Vehicles().Any(v => v.Id == $"Nomad {n}")) return $"Nomad {n}";
    }

    /// <summary>A rover on the ground there (the inertial frame), its nose along y (ecliptic axes), up by this much.</summary>
    public static string Spawn(Celestial c, double3 atCci, double3 yCce, double up)
    {
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(RoverGeo.Part);
        if (tpl == null) return "";
        var root = new Part(tpl.Id, tpl); PartTree tree = root.CreateOwnTree();
        tree.ResetCachedPosMatrixValues(); tree.ReinitializeDerivedValues();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb(); var (min, max) = tree.ComputeBoundingBoxAsmb(); min.X = Math.Min(min.X, 0);          // (its wheels are no colliders: never under the ground)
        var (lat, lon) = KsaBridge.LatLonOf(c, KsaBridge.V(atCci));
        var st = Vehicle.GetInitialKinematicStateForLocation(c, Universe.GetNextSimStep().NextTime, lat, lon, min, max, double3.Unpack(in mp.Offset), new byte4(214, 190, 150, 255));
        double3 w = yCce.Transform(st.Body2Cce.Inverse()); doubleQuat yaw = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.Atan2(w.Z, w.Y));
        string id = NewName();
        InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
        {
            System = Universe.CurrentSystem, Parent = st.Orbit.Parent, Id = id, Body2Cce = st.Body2Cce * yaw, BodyRates = st.BodyRates.Transform(yaw.Inverse()), Orbit = CargoLift.Raised(st.Orbit, up + 0.02), Root = tree.Root,
        });
        Log.Info($"rover '{id}' at {lat:0.00000},{lon:0.00000}, {up:0.00} m over the ground");
        return id;
    }

    /// <summary>CargoLift.Release, when the load on the platform is a rover.</summary>
    public static string LetGo(Vehicle ship)
    {
        if (ship.Orbit.Parent is not Celestial c || !CargoLift.PlatformPose(ship, out double3 mid, out double3 y, out _, out _)) return "the platform is not out";
        doubleQuat toCce = c.GetCcf2Cce(); double3 at = mid.Transform(toCce).Transform(c.GetCci2Cce().Inverse());
        string id = Spawn(c, at, y.Transform(toCce), CargoLift.TopOf(ship));
        if (id.Length == 0) return "the rover's part is not installed";
        Off[id] = ship.Id;
        Base.BaseUi.Say($"{id} is down: it comes off the lift by itself");
        return "";
    }

    /// <summary>A rover stands on this ship's platform or ramps: the lift does not move.</summary>
    public static bool On(Vehicle ship)
    {
        if (Universe.CurrentSystem == null || Off.Count > 0 && Off.ContainsValue(ship.Id)) return Universe.CurrentSystem != null;
        if (!CargoLift.PlatformFootprint(ship, out double3 mid, out double3 y, out double3 z, out double hy, out double hz)) return false;
        foreach (Vehicle v in RoverOps.All())
        {
            if (v.Parent != ship.Parent) continue;
            double3 d = RoverOps.CcfOf(v) - mid;
            if (Math.Abs(double3.Dot(d, y)) < hy + RoverGeo.Half && Math.Abs(double3.Dot(d, z)) < hz + RoverGeo.Half && d.Length() < 12) return true;
        }
        return false;
    }

    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _at < 0.5 || Universe.CurrentSystem == null) return;
        _at = wall;
        ApplyPending();
        foreach (Vehicle v in RoverOps.All()) if (RoverOps.Grounded(v) && _pending == null && Kitted.Add(v.Id)) GiveKit(v);
        foreach (var (id, shipId) in Off.ToList())
        {
            var all = RoverOps.Vehicles().ToList(); Vehicle? r = all.FirstOrDefault(v => v.Id == id), ship = all.FirstOrDefault(v => v.Id == shipId);
            if (r == null)
            {
                if (!Since.TryGetValue(id, out double since)) Since[id] = since = wall;
                if (wall - since > 60) { Off.Remove(id); Since.Remove(id); }
                continue;      // KSA makes it in its next step; a minute without it: it never came
            }
            if (ship == null || !CargoLift.PlatformFootprint(ship, out double3 mid, out double3 y, out double3 z, out double hy, out _)) { Off.Remove(id); continue; }
            double out_ = double3.Dot(RoverOps.CcfOf(r) - mid, z);
            if (out_ > OffM - 0.5 || Math.Abs(double3.Dot(RoverOps.CcfOf(r) - mid, y)) > hy + RoverGeo.Half) { Off.Remove(id); Base.BaseUi.Say($"{id} is on the ground: Y beside its door to get in.{(CargoLift.AntsAboard(ship) > 0 ? CargoLift.CratesOut(ship) < 2 ? " UNLOAD again for the next crate and the StarAnts" : " UNLOAD again for the StarAnts" : "")}"); Log.Info($"rover '{id}' is off the lift"); continue; }
            if (CargoLift.Time(ship) < CargoLiftGeo.End - 0.01) { if (!CargoLift.Moving(ship)) CargoLift.GoTo(ship, CargoLiftGeo.End); continue; }      // the ramps first
            if (RoverOps.Of(r).Order == null && !RoverOps.Moving(r)) RoverOps.Go(r, mid + z * OffM + y * double3.Dot(RoverOps.CcfOf(r) - mid, y), true, 120);
        }
    }

    // ------------------------------------------------------------------ ordered from the colony's menu
    public static string Order(out bool ok)
    {
        ok = false;
        Vehicle? crate = Base.BaseWorld.Vehicles().FirstOrDefault(v => !v.IsDisposed && OptimusCrate.Is(v) && v.Parent is Celestial);
        double3 c; Celestial body;
        if (crate != null) { body = (Celestial)crate.Parent!; c = Optimus.CcfOf(crate); }
        else if (Base.BaseWorld.Sites.FirstOrDefault(x => x.Complete) is { } s && Universe.CurrentSystem!.All.TryGet(s.Body, out Astronomical? a) && a is Celestial b) { body = b; c = s.Origin; }
        else return "no base on the ground yet: bring it as a cargo ship's load";
        double3 up = double3.Normalize(c), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), n = double3.Cross(up, e);
        var taken = Base.BaseWorld.Sites.Where(x => x.Body == body.Id).Select(x => x.Origin).Concat(Base.BaseWorld.Vehicles().Where(v => !v.IsDisposed && v.Parent == body && v is not KittenEva).Select(StarAnt.CcfOf)).ToList();
        for (int ring = 0; ring < 12; ring++)
            for (int i = 0; i < 12; i++)
            {
                double w = i * Math.PI / 6; double3 p = c + (e * Math.Cos(w) + n * Math.Sin(w)) * (22 + 7 * ring);
                if (taken.Any(t => (t - p).Length() < 16)) continue;
                double H(double3 q) => body.GetTerrainHeightFromDirCcf(double3.Normalize(q), true); double h0 = H(p);
                if (new[] { e, -e, n, -n }.Any(d => Math.Abs(H(p + d * 3) - h0) > 0.5)) continue;
                double3 cci = (double3.Normalize(p) * (body.MeanRadius + h0)).Transform(body.GetCcf2Cce()).Transform(body.GetCci2Cce().Inverse());
                string id = Spawn(body, cci, n.Transform(body.GetCcf2Cce()), 0);
                if (id.Length == 0) return "the rover's part is not installed";
                ok = true;
                return $"{id} set down {22 + 7 * ring} m from the {(crate != null ? "Optimus crate" : "base")}";
            }
        return "no flat free ground near the base for it";
    }

    /// <summary>What a new one brings: for stones, and a first experiment.</summary>
    internal static readonly Kind[] Kit = { Kind.Tongs, Kind.Hammer, Kind.Scoop, Kind.SampleBox, Kind.Retro, Kind.Seismo, Kind.Lamp, Kind.Gnomon };
    private static void GiveKit(Vehicle v)
    {
        if (v.Parent is not Celestial body || SciWorld.Things.Any(t => t.Host == v.Id)) return;
        int n = 0;
        foreach (Kind k in Kit)
        {
            Thing t = SciWorld.Make(k, body, RoverOps.CcfOf(v), 1);
            if (RoverStow.Stow(v, t)) n++; else SciWorld.Things.Remove(t);
        }
        Log.Info($"rover '{v.Id}': {n} things in its lockers");
    }

    // ------------------------------------------------------------------ folded on the platform, until it is let go
    private static List<(PartModelDynamic m, double4x4 at)>? _models; private static bool _failed;
    private static List<(PartModelDynamic m, double4x4 at)>? Models()
    {
        if (_models != null || _failed) return _models;
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(RoverGeo.Part);
            if (tpl == null) { _failed = true; return null; }
            var root = new Part(tpl.Id, tpl); PartTree tree = root.CreateOwnTree(); tree.ReinitializeDerivedValues();
            var l = new List<(PartModelDynamic, double4x4)>();
            foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>())
                if (!(m.Parent.Id ?? "").Contains("_SLEEP", StringComparison.Ordinal)) l.Add((m.PartModelDynamic, m.Parent.ComputeMatrixAsmb2VehicleAsmb()));
            _models = l; Log.Info($"rover on the lift: {l.Count} models ready");
        }
        catch (Exception ex) { _failed = true; Log.Error("rover on the lift: models", ex); }
        return _models;
    }

    private static bool _said;
    private static void DrawPostfix(IViewport viewport, int frameIndex)
    {
        try
        {
            if (Universe.CurrentSystem == null) return;
            foreach (Vehicle v in CargoLift.Ships())
            {
                if (v.IsDisposed || !Carries(v)) continue;
                Camera cam = viewport.GetCamera(); double3 ego = cam.GetPositionEgo(v);
                if (ego.Length() > 600 || CargoLift.Time(v) < 0.02 || Models() is not { } l) continue;         // (the doors shut: nobody sees it)
                if (CargoLift.PlatformMatrix(v) is not double4x4 p) continue;
                double4x4 m = p * double4x4.CreateTranslation(-v.CenterOfMassAsmb) * double4x4.CreateFromQuaternion(v.Asmb2Ego) * double4x4.CreateTranslation(ego);
                foreach (var (model, at) in l) { double4x4 w = at * m; model.AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in w), Temperature = 250f }, viewport, frameIndex); }
            }
        }
        catch (Exception ex) { if (!_said) { _said = true; Log.Error("rover on the lift", ex); } }
    }

    // ------------------------------------------------------------------ saved with the game (StarAntSave)
    public sealed class Row
    {
        public string Id { get; set; } = ""; public Dictionary<string, double[]> Clips { get; set; } = new(); public double CellsJ { get; set; } public double Odo { get; set; } public double GroundPts { get; set; }
        public List<string> Ground { get; set; } = new(); public List<string> Standing { get; set; } = new(); public bool Lamps { get; set; } = true; public bool Cabin { get; set; } = true; public bool Crab { get; set; } public int Beam { get; set; } = -1; public bool Work { get; set; } public bool Hazard { get; set; } public double Lock { get; set; } = RoverLock.CabinKPa; public bool Full { get; set; } = true; public string? Off { get; set; } public List<float> Chart { get; set; } = new();
    }
    public sealed class Saved { public List<Row> Rovers { get; set; } = new(); public List<string> Kitted { get; set; } = new(); public List<int> Looked { get; set; } = new(); }

    public static Saved Save()
    {
        if (_pending is { } waiting) return waiting;                                                             // saved again before its vehicles were there
        var s = new Saved { Kitted = Kitted.ToList(), Looked = RoverStow.Looked.ToList() };
        foreach (Vehicle v in RoverOps.All()) { Row r = Pack(v.Id, RoverOps.Of(v)); r.Standing = RoverHouse.Save(v); s.Rovers.Add(r); }
        return s;
    }
    internal static Row Pack(string id, RoverOps.State s) => new()
    {
        Id = id, Clips = s.Clips.ToDictionary(c => c.Key, c => new[] { c.Value.T, c.Value.Out ? 1.0 : 0 }), CellsJ = s.Life.CellsJ, Odo = s.Life.OdoWas + s.Drive.Travelled, GroundPts = s.Life.GroundPts, Ground = s.Life.Ground.ToList(),
        Lamps = s.Lamps, Beam = s.Light.Beam, Work = s.Light.Work, Hazard = s.Light.Hazard, Lock = s.Air.Lock, Full = s.Air.Full, Cabin = s.Cabin, Crab = s.Drive.Crab, Off = Off.GetValueOrDefault(id), Chart = s.Life.Chart.ToList(),
    };
    internal static void Unpack(Row r, RoverOps.State s)
    {
        foreach (var (k, a) in r.Clips) if (s.Clips.TryGetValue(k, out var c) && a.Length == 2) { c.T = Math.Clamp(a[0], 0, 1); c.Out = a[1] > 0; }
        s.Life.CellsJ = Math.Clamp(r.CellsJ, 0, RoverLife.CellsCapJ); s.Life.OdoWas = r.Odo - s.Drive.Travelled; s.Life.GroundPts = r.GroundPts; s.Life.Ground.Clear(); foreach (string g in r.Ground) s.Life.Ground.Add(g);
        s.Life.Chart.Clear(); s.Life.Chart.AddRange(r.Chart); s.Lamps = r.Lamps; if (r.Beam >= 0) s.Light.Beam = Math.Clamp(r.Beam, RoverLamps.Off, RoverLamps.High); s.Light.Work = r.Work; s.Light.Hazard = r.Hazard; s.Air.Lock = Math.Clamp(r.Lock, 0, 200); s.Air.Full = r.Full; s.Cabin = r.Cabin; s.Drive.Crab = r.Crab;
        if (r.Off != null) Off[r.Id] = r.Off;
    }

    private static Saved? _pending; private static double _pendingAt;
    public static void ResetForLoad() { Off.Clear(); Kitted.Clear(); RoverStow.Looked.Clear(); RoverStow.Now = -1; _pending = null; RoverWalk.EndAll(); RoverHouse.Forget(); }
    public static void Load(Saved? s)
    {
        if (s == null) return;
        foreach (string k in s.Kitted) Kitted.Add(k);
        foreach (int n in s.Looked) RoverStow.Looked.Add(n);
        _pending = s; _pendingAt = Environment.TickCount64 / 1000.0; ApplyPending();
    }
    private static void ApplyPending()
    {
        if (_pending is not { } p || Universe.CurrentSystem == null) return;
        var all = RoverOps.All().ToDictionary(v => v.Id);
        if (p.Rovers.Any(r => !all.ContainsKey(r.Id)) && Environment.TickCount64 / 1000.0 - _pendingAt < 15) return;
        _pending = null; int n = 0;
        foreach (Row r in p.Rovers) if (all.TryGetValue(r.Id, out Vehicle? v)) { Unpack(r, RoverOps.Of(v)); RoverHouse.Load(v, r.Standing); n++; }
        if (p.Rovers.Count > 0) Log.Info($"rovers: {n} of {p.Rovers.Count} back as saved");
    }
}
