using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// GO TO MARS (user 01-01-2027: "desde que esta repostada en orbita hasta llegar a Marte y su aterrizaje", always the best way, by itself): a refuelled ship waits for the cheapest window, leaves, corrects,
/// brakes into a low orbit and comes down at the best place of Arcadia Planitia, or on a free pad of ours. The decisions are PlanetTrip's (flown whole in tools/MarsSim); here they are flown in the game.
/// One trip per ship, as many at once as wanted. KSA turns and burns only the craft that has the controls: a ship takes them some minutes before each of its burns. docs/MARTE.md
/// </summary>
internal static partial class MarsTrip
{
    internal enum Step { Plan, Coast, ToBurn, Burning, Down, Ground, Climb }          // saved by number: new ones at the end

    internal sealed class Trip
    {
        public Vehicle V = null!;
        public PlanetTrip Way = new();
        public Step S;
        /// <summary>The leg the burn in hand belongs to: planned again from there if it cannot be flown.</summary>
        public TripLeg Back;
        public double Until, BurnT, Half, Thrust, Flow;
        public Vec3 Dv;
        public string Status = "", Place = "", Doing = "";
        /// <summary>Straight into the air (half the propellant), or into a low orbit first. The zone it lands in (MarsLanding.Zones) and the place found there.</summary>
        public bool Straight, Found; public int Zone; public double Lat, Lon;
        /// <summary>No flight longer than this, days (the short trip, 423); 0: the cheapest.</summary>
        public double Days;
        /// <summary>From Mars to a tower of the Earth (435): which one, the speed it means to meet the air with, when it lifts off.</summary>
        public bool Home, Told; public string Tower = ""; public double Edge, LiftAt; public int Fails;
        internal string To => Home ? "the Earth" : "Mars";
    }

    private static readonly List<Trip> Trips = new();
    /// <summary>The sums of a trip on another thread: never saved, asked again after a load.</summary>
    private sealed class Sums { public ZoneSearch? Look; public Task<(PlanetTrip way, TripOrder order)>? Job; public bool Stop; public double Part; public HomeSums? Home; }
    private static readonly ConditionalWeakTable<Trip, Sums> Working = new();
    private static double _logWall;

    /// <summary>What the pilot chose for the next trip: how it arrives, and the zone.</summary>
    public static bool StraightIn = true, Fast; public static int ZoneAt;

    private const double TakeLead = 200, WarpTop = 1e6, BurnWarp = 30, Low = 300e3;
    private static string Inv(FormattableString s) => FormattableString.Invariant(s);

    public static Trip? Get(Vehicle v) => Trips.Find(t => t.V == v);
    public static string Status(Vehicle v) => Get(v)?.Status ?? "";

    // ------------------------------------------------------------------ the world, in the axes all its bodies share
    private static Celestial? Body(string id) => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(id, out Astronomical? a) ? a as Celestial : null;

    private static TripPlace Where(Vehicle v, out IParentBody at)
    {
        at = v.Orbit.Parent; Celestial? e = Body("Earth");
        return at is Celestial { Id: "Earth" } ? TripPlace.Home : at is Celestial { Id: "Mars" } ? TripPlace.There : e != null && ReferenceEquals(at, ((IOrbiter)e).Parent) ? TripPlace.Star : TripPlace.Else;
    }

    /// <summary>The planets as KSA moves them: an orbit each, from where they are now.</summary>
    private static PlanetWorld? World(Vehicle? v = null, double lat = 0, double lon = 0)
    {
        Celestial? e = Body("Earth"), m = Body("Mars"), l = Body("Luna"); if (e == null || m == null || ((IOrbiter)e).Parent is not { } sun) return null;
        double now = KsaBridge.Now; var ut = new UniverseTime(now);
        BodyState Of(Celestial c, double mu) { var o = (IOrbiter)c; return PlanetWorld.Kepler(KsaBridge.V(o.GetPositionCce(ut)), KsaBridge.V(o.GetVelocityCce(ut)), mu, now); }
        return new PlanetWorld
        {
            Straight = v != null ? Straight(v, m, lat, lon) : null,
            MuSun = sun.Mu, MuHome = ((IParentBody)e).Mu, MuThere = ((IParentBody)m).Mu, SoiHome = e.SphereOfInfluence, SoiThere = m.SphereOfInfluence, HomeRadius = e.MeanRadius, ThereRadius = m.MeanRadius, LowOrbit = m.MeanRadius + Low,
            Home = Of(e, sun.Mu), There = Of(m, sun.Mu), Moon = l != null ? Of(l, ((IParentBody)e).Mu) : _ => (Vec3.Zero, Vec3.Zero), MoonSoi = l?.SphereOfInfluence ?? 0,
            TherePole = KsaBridge.V(new double3(0, 0, 1).Transform(m.GetCce2Cci().Inverse())).Normalized(),
        };
    }

    /// <summary>The fall straight into the air, as this ship will make it: with the propellant it keeps for the landing (what is over goes out before it), over a place that turns with the planet.</summary>
    private static StraightEntry? Straight(Vehicle v, Celestial mars, double lat, double lon)
    {
        var p = KsaBridge.Planet(mars); var air = new double[801]; for (int i = 0; i < air.Length; i++) air[i] = Math.Max(p.DensityAt(i * 250.0), 1e-14);          // a table: the sums run on another thread
        double D(double h) { double x = MathUtil.Clamp(h / 250, 0, 799.999); int i = (int)x; return air[i] * Math.Pow(air[i + 1] / air[i], x - i); }
        double now = KsaBridge.Now, rate = p.RotationRate, ground = KsaBridge.SiteFromLatLon(mars, lat, lon).Length - p.Radius, cda = MarsLanding.Cda(v), dry = MarsLanding.Dry(v), keep = MarsLanding.KeepStraight(p, dry, cda, ground); doubleQuat q = mars.GetCce2Cci().Inverse(); if (!double.IsFinite(keep)) keep = 120_000;
        Vec3 u0 = KsaBridge.V(KsaBridge.D(KsaBridge.SiteFromLatLon(mars, lat, lon)).Transform(q)).Normalized(), pole = KsaBridge.V(new double3(0, 0, 1).Transform(q)).Normalized();
        return new StraightEntry { Planet = new Core.Physics.PlanetModel { Mu = p.Mu, Radius = p.Radius, RotationRate = rate, AtmosphereHeight = Math.Min(p.AtmosphereHeight, 199_000), Density = D }, Pole = pole, Mass = Math.Min(v.TotalMass, dry + keep), Cda = cda, Hull = Flaps.ShipHull(v), Ground = ground, Site = t => u0.RotateAbout(pole, rate * (t - now)) };
    }

    private static PlanetWorld? World(Trip t)
    {
        PlanetWorld? w; if (t.Home) { w = HomeWorld(t.V); if (w != null) w.Straight = EntriesOf(t)?.Invoke(t.Edge); return w; } if (!t.Straight) w = World(); else { var (la, lo, _, _) = Target(t); w = World(t.V, la, lo); }
        if (w != null && t.Days > 0) w.MostDays = t.Days; return w;
    }

    private static (Vec3 r, Vec3 v) State(Vehicle v, IParentBody at)
    {
        doubleQuat q = at.GetCce2Cci().Inverse(); var s = v.Orbit.StateVectors; return (KsaBridge.V(s.PositionCci.Transform(q)), KsaBridge.V(s.VelocityCci.Transform(q)));
    }
    private static BurnEngine Engine(Vehicle v, Trip? t) { var (f, m) = KsaBridge.VacuumEngines(v); if (!(f > 0) || !(m > 0)) (f, m) = t is { Thrust: > 0 } ? (t.Thrust, t.Flow) : (8.94e6, 8.94e6 / (349 * 9.80665)); if (t != null) (t.Thrust, t.Flow) = (f, m); return new BurnEngine(f, m, v.TotalMass); }

    // ------------------------------------------------------------------ may it go, and what it costs
    public static bool Can(Vehicle v)
    {
        try { return v.Parts != null && StarshipControl.IsShip(v) && !StarshipControl.IsHls(v) && !StarshipControl.IsDepot(v) && !StarshipControl.IsBooster(v) && !KsaBridge.OnGround(v) && Body("Mars") != null && Where(v, out _) != TripPlace.Else; }
        catch { return false; }
    }

    /// <summary>What the next window is for this ship: worked out on another thread, looked at again every half minute.</summary>
    internal sealed class Look { public int Zone = -1; public Task<WindowPlan>? Job; public WindowPlan Plan; public double Wall = -1e9, At, Need = double.NaN, Has; public bool Ready; }
    private static readonly ConditionalWeakTable<Vehicle, Look> Looks = new(), LooksStraight = new(), LooksFast = new();

    /// <summary>What the trip may cost and still leave the landing's propellant, m/s.</summary>
    private static double Afford(Vehicle v, double keep) => (Engine(v, null).Exhaust * Math.Log(v.TotalMass / (MarsLanding.Dry(v) + keep)) - 60) / 1.015;

    public static Look Next(Vehicle v) => Next(v, StraightIn, Fast);
    public static Look Next(Vehicle v, bool straight, bool fast = false)
    {
        fast &= straight;
        var zone = MarsLanding.Zones[Math.Clamp(ZoneAt, 0, MarsLanding.Zones.Length - 1)]; var l = (fast ? LooksFast : straight ? LooksStraight : Looks).GetValue(v, _ => new Look()); double wall = Environment.TickCount64 / 1000.0; if (straight && l.Zone != ZoneAt && l.Job == null) { l.Zone = ZoneAt; l.Ready = false; l.Wall = -1e9; }
        if (l.Job is { IsCompleted: true } j) { l.Job = null; if (j.IsCompletedSuccessfully) { l.Plan = j.Result; l.Ready = true; } else { l.Plan = new WindowPlan { Message = j.Exception?.GetBaseException().Message ?? "error" }; l.Ready = true; Log.Warn($"Mars trip '{v.Id}': window: {l.Plan.Message}"); } Price(v, l, straight); }
        if (l.Job == null && (wall - l.Wall > 30 || l.Ready && l.Plan.Ok && l.Plan.Departure < KsaBridge.Now))
        {
            l.Wall = wall; l.At = KsaBridge.Now;
            if (Where(v, out var at) == TripPlace.Home && (straight ? World(v, zone.Lat, zone.Lon) : World()) is { } w) { var (r, u) = State(v, at); double t = l.At; if (OrbitMath.Elements(r, u, w.MuHome).IsBound) { double most = fast && w.Straight != null ? Afford(v, Math.Max(w.Straight.Mass - MarsLanding.Dry(v), 30e3)) : 0; l.Job = Task.Run(() => fast ? PlanetTransfer.QuickWindow(w, r, u, t, most) : PlanetTransfer.Window(w, r, u, t)); } else { l.Plan = new WindowPlan { Ok = true, Departure = t, Arrival = t, Brake = straight ? 60 : 2150 }; l.Ready = true; } }
            else { l.Plan = new WindowPlan { Ok = true, Departure = l.At, Arrival = l.At, Brake = straight ? 60 : Where(v, out _) == TripPlace.Star ? 2150 : 60 }; l.Ready = true; }
            if (l.Job == null) Price(v, l, straight);
        }
        return l;
    }

    /// <summary>An orbit round Mars holds it already: it comes down from there, whatever was chosen.</summary>
    private static bool Orbits(Vehicle v) => Where(v, out _) == TripPlace.There && !MarsLanding.Falls(v);

    private static void Price(Vehicle v, Look l, bool straight)
    {
        l.Has = Vent.TankPropellant(v); if (!l.Plan.Ok) { l.Need = double.NaN; return; }
        if (straight && !Orbits(v))
        {
            // what it must have at the start to arrive with the landing's propellant and nothing else: with more it arrives heavier, and lets it out
            var body = Body("Mars")!; var z = MarsLanding.Zones[Math.Clamp(ZoneAt, 0, MarsLanding.Zones.Length - 1)]; double d = MarsLanding.Dry(v), keep = MarsLanding.KeepStraight(KsaBridge.Planet(body), d, MarsLanding.Cda(v), KsaBridge.SiteFromLatLon(body, z.Lat, z.Lon).Length - body.MeanRadius);
            l.Need = (d + keep) * Math.Exp((l.Plan.Cost * 1.015 + 60) / Engine(v, null).Exhaust) - d; return;
        }
        var e = Engine(v, null); double dv = l.Plan.Cost * 1.015 + 60, left = e.After(dv).Mass, dry = v.TotalMass - l.Has; var mars = Body("Mars")!; var p = MarsLanding.Places[0]; double ground = KsaBridge.SiteFromLatLon(mars, p.Lat, p.Lon).Length - mars.MeanRadius, land = MarsLanding.NeedAt(v, mars, Math.Max(left, dry + 60e3), ground);
        l.Need = double.IsFinite(land) ? v.TotalMass - left + 1.2 * land : double.PositiveInfinity;
    }

    /// <summary>What keeps it from any trip now.</summary>
    private static string Busy(Vehicle v)
    {
        if (Get(v) != null) return "it is on its way already";
        foreach (DockingPort d in v.Parts.DockingPorts.Modules) if (d.Docked) return "it is docked: undock it first";
        if (Autopilots.TryGet(v, out var ap) && ap is { DriverKind: not DriverKind.None }) return "it is being flown: wait for the end";
        if (RendezvousMission.Get(v) != null) return "it is on its way to meet another craft";
        if (PropTransfer.Get(v) != null) return "it is being refuelled";
        if (Starlink.IsRunning(v) || Payload.PayloadDeploy.IsRunning(v)) return "it is letting its payload out";
        if (Payload.PayloadBay.Is(v) && (Payload.PayloadBay.DoorsOpen(v) || Payload.PayloadBay.DoorAt(v) > 0.01)) return "its bay doors are open";
        return "";
    }

    /// <summary>Why not now; "" it can.</summary>
    public static string WhyNot(Vehicle v) => WhyNot(v, StraightIn, Fast);
    public static string WhyNot(Vehicle v, bool straight, bool fast = false)
    {
        if (!Can(v)) return "only a Starship in flight, round the Earth, the Sun or Mars";
        if (Busy(v) is { Length: > 0 } b) return b;
        if (Where(v, out var at) == TripPlace.Home && v.Orbit.Periapsis - at.MeanRadius < 150e3) return "get into a round orbit first, 200 km or higher";
        if (Where(v, out _) == TripPlace.Home && v.Orbit.Eccentricity > 0.1) return "make the orbit round first";
        var l = Next(v, straight, fast); if (!l.Ready) return "working out the window...";
        if (!l.Plan.Ok) return "no window: " + l.Plan.Message;
        if (straight && !Orbits(v) && !Flaps.ShipHull(v).Valid) return "straight in needs the lift of its hull (STARSHIP settings)";
        if (!double.IsFinite(l.Need)) return straight && !Orbits(v) ? "too heavy to go straight in: with less cargo, or into an orbit first" : "too heavy to land on Mars";
        return l.Has < l.Need ? Inv($"{l.Has / 1000:0} t of propellant aboard, the trip and the landing take {l.Need / 1000:0} t: refuel it at the depot") : "";
    }

    /// <summary>One line: when, how long, where.</summary>
    public static string Offer(Vehicle v) => Offer(v, StraightIn, Fast);
    public static string Offer(Vehicle v, bool straight, bool fast = false)
    {
        var l = Next(v, straight, fast); if (!l.Ready || !l.Plan.Ok) return ""; double now = KsaBridge.Now;
        return Where(v, out _) == TripPlace.Home && l.Plan.Cost > 2500 ? Inv($"leaves in {Dur.Of(l.Plan.Departure - now)}, {l.Plan.Days:0} days of flight, {l.Plan.Cost:0} m/s") : "goes on from where it is";
    }

    public static string Go(Vehicle v, bool straight, bool fast = false) { StraightIn = straight; Fast = fast && straight; return Go(v); }
    public static string Go(Vehicle v)
    {
        if (WhyNot(v) is { Length: > 0 } no) return "Not done: " + no;
        var t = new Trip { V = v, S = Step.Plan, Straight = StraightIn && !Orbits(v), Zone = Math.Clamp(ZoneAt, 0, MarsLanding.Zones.Length - 1) }; var z = MarsLanding.Zones[t.Zone]; (t.Lat, t.Lon, t.Place) = (z.Lat, z.Lon, z.Name);
        if (Fast && t.Straight && Next(v) is { Ready: true, Plan: { Ok: true, Cost: > 100 } quick }) t.Days = Math.Max(Math.Ceiling(quick.Days), PlanetTransfer.Quick[0]);
        if (World(t) is not { } w) return "Not done: no Mars here";
        var at = Where(v, out var body); var (r, u) = State(v, body);
        if (!t.Way.Join(w, at, r, u, KsaBridge.Now)) { var l = Next(v); if (l.Plan.Ok && l.Plan.Departure > KsaBridge.Now + 7200) t.Way.Take(l.Plan); }
        t.Back = t.Way.Leg; Trips.Add(t); WarpPilot.Reset(); Say(t, t.Way.Plan.Ok ? Inv($"off in {Dur.Of(t.Way.Departure - KsaBridge.Now)}, {t.Way.Plan.Days:0} days of flight") : "working out the way"); Check(w);
        return "To Mars: " + t.Status;
    }

    /// <summary>Once per trip, in the log: our planets against the game's own on the day of the arrival.</summary>
    private static void Check(PlanetWorld w)
    {
        try { var ut = new UniverseTime(KsaBridge.Now + 300 * 86400.0); double E(string id, BodyState b) => (KsaBridge.V(((IOrbiter)Body(id)!).GetPositionCce(ut)) - b(KsaBridge.Now + 300 * 86400.0).r).Length / 1000; Log.Info(Inv($"Mars trip: the planets in 300 days, ours and the game's: Earth {E("Earth", w.Home):0.0} km, Mars {E("Mars", w.There):0.0} km, Moon {E("Luna", w.Moon):0.0} km apart")); }
        catch (Exception ex) { Log.Warn("Mars trip: " + ex.Message); }
    }

    public static void Stop(Vehicle v, string why)
    {
        if (Get(v) is not { } t) return; End(t, "stopped: " + why);
        if (!v.IsDisposed && Autopilots.TryGet(v, out var ap) && ap is { DriverKind: DriverKind.Maneuver or DriverKind.Landing } && (t.S is Step.Burning or Step.Down)) { ap.Disengage(why); if (t.S == Step.Burning) KsaBridge.ShutdownEngines(v); }
    }
    private static void End(Trip t, string why)
    {
        if (Working.TryGetValue(t, out var k)) k.Stop = true; Trips.Remove(t); if (t.V is { IsDisposed: false } && t.S != Step.Down) ManeuverModule.ClearNodes(t.V);
        Log.Info($"Mars trip '{t.V?.Id}': {why}"); if (ReferenceEquals(Program.ControlledVehicle, t.V)) { WarpPilot.Reset(); if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false); }
        try { TimedAlert.CreateWarning($"{t.V?.Id}: trip to {t.To} {why}", 8); } catch { }
    }
    private static void Say(Trip t, string s) { t.Status = s; Log.Info($"Mars trip '{t.V.Id}': {s}"); }

    internal static void Resumed(List<string> on)
    {
        Trips.RemoveAll(t => t.V == null || t.Way == null);
        foreach (var t in Trips) { on.RemoveAll(x => x.StartsWith(t.V.Id + " ", StringComparison.Ordinal)); on.Add($"{t.V.Id} goes on to {t.To}"); Log.Info($"Mars trip '{t.V.Id}': goes on after the load: {t.Way.Leg}, {t.S}: {t.Status}"); }
    }

    // ------------------------------------------------------------------ flying it
    private static double _target, _need; private static string _what = "";          // this frame: the next moment at which a trip has something to do
    private static void Until(double when, string what) { if (when < _target) (_target, _what) = (when, what); }

    /// <summary>Once a frame.</summary>
    public static void Update()
    {
        if (Trips.Count == 0) return;
        _target = double.PositiveInfinity; _need = double.PositiveInfinity; _what = ""; double now = KsaBridge.Now;
        foreach (var t in Trips.ToArray())
        {
            if (t.V == null || t.V.IsDisposed) { Trips.Remove(t); Log.Warn("Mars trip: the ship is gone"); continue; }
            if (FlightMemo.Waits(t.V)) { _need = 1; continue; }
            try { Scan(t); Fly(t, now); }
            catch (Exception ex) { Log.Error($"Mars trip '{t.V.Id}'", ex); End(t, "stopped: " + ex.Message); }
        }
        if (Trips.Count == 0) return;
        bool mine = Trips.Any(t => ReferenceEquals(t.V, Program.ControlledVehicle) && t.S != Step.Climb && (t.S != Step.Down || t.Straight && Falls(t, out _))); double left = _target - now, want = Math.Min(double.IsFinite(left) ? MathUtil.Clamp(left * 0.8, 1, WarpTop) : 1, _need), cap = Math.Min(double.IsFinite(left) ? Math.Max(left * 2, 1) : double.PositiveInfinity, _need);
        if (mine && !HlsTrip.Active) WarpPilot.Apply(want, cap); else if (Universe.GetSimulationSpeed() > cap) WarpPilot.Set(Math.Max(cap, 1));
        double wall = Environment.TickCount64 / 1000.0; if (wall - _logWall > 10) { _logWall = wall; foreach (var t in Trips) Log.Info(Inv($"Mars trip '{t.V.Id}': {t.Way.Leg} {t.S}: {t.Status} (x{Universe.GetSimulationSpeed():0})")); }
    }

    private static void Fly(Trip t, double now)
    {
        Vehicle v = t.V; Autopilots.TryGet(v, out var has); var kind = has?.DriverKind ?? DriverKind.None;
        if (t.S is not (Step.Down or Step.Burning) && kind is DriverKind.Ascent or DriverKind.Docking or DriverKind.Rendezvous or DriverKind.Landing) { End(t, "stopped: the ship was given another order"); return; }
        switch (t.S)
        {
            case Step.Plan: Plan(t, now); break;
            case Step.Coast:
                if (now >= t.Until) { t.S = Step.Plan; WarpPilot.Reset(); break; }
                Until(t.Until, t.Doing); t.Status = $"{t.Doing}: {Dur.Of(t.Until - now)}"; break;
            case Step.ToBurn: ToBurn(t, now); break;
            case Step.Burning: Burning(t, now); break;
            case Step.Down: Down(t, kind); break;
            case Step.Ground: Stand(t, now); break;
            case Step.Climb: Climb(t, kind, now); break;
        }
    }

    private static void Plan(Trip t, double now)
    {
        _need = Math.Min(_need, 1); if (Universe.GetSimulationSpeed() > 1.01) return;      // the sums start from a clock that stands nearly still
        var k = Working.GetValue(t, _ => new Sums());
        if (k.Job == null)
        {
            if (t.Straight && t.Way.Leg is TripLeg.Mid1 or TripLeg.Mid2 or TripLeg.Mid3 or TripLeg.Trim && Target(t).pad == null && Looking(t) is { Length: > 0 } look) { t.Status = look; return; }
            if (t.Home) { k.Home = new HomeSums(); t.Back = t.Way.Leg; k.Part = 0; if (HomeJob(t, now, k, k.Home) is not { } run) { End(t, "stopped: no tower on the Earth to go to"); return; } k.Job = Task.Run(run); t.Status = "working out the way home"; return; }
            if (World(t) is not { } w) { End(t, "stopped: no Mars here"); return; }
            Vehicle v = t.V; var at = Where(v, out var body); var (r, u) = State(v, body); var e = Engine(v, t); var way = t.Way.Copy(); t.Back = way.Leg; k.Part = 0;
            k.Job = Task.Run(() =>
            {
                if (way.Leg == TripLeg.Window) { var p = PlanetTransfer.Window(w, r, u, now, stop: () => k.Stop, keep: x => k.Part = x); if (!p.Ok) return (way, new TripOrder(TripDo.Fail, 0, default, "no window: " + p.Message)); way.Take(p); }
                return (way, way.Next(w, at, r, u, now, e));
            });
            t.Status = "working out the way"; return;
        }
        if (!k.Job.IsCompleted) return;
        var job = k.Job; k.Job = null; if (!job.IsCompletedSuccessfully) { End(t, "stopped: " + job.Exception?.GetBaseException().Message); return; }
        var (got, o) = job.Result; t.Way = got;
        if (t.Home && k.Home is { } h)
        {
            if (o.Do != TripDo.Fail && Math.Abs(h.Edge - t.Edge) > 20) Log.Info(Inv($"Trip home '{t.V.Id}': it will meet the air at {h.Edge / 1000:0.00} km/s")); t.Edge = h.Edge;
            if (o.Do == TripDo.Coast && double.IsFinite(h.LiftAt)) { t.LiftAt = h.LiftAt; t.S = Step.Ground; Say(t, Inv($"lifts off in {Dur.Of(t.LiftAt - now)} ({h.Off * 57.2958:0.0} deg from the plane), leaves {Dur.Of(t.Way.Departure - t.LiftAt)} later: {t.Way.Plan.Leave:0} m/s and {t.Way.Plan.Brake:0} m/s before the air, {t.Way.Plan.Days:0} days of flight")); return; }
            if (o.Do == TripDo.Fail && HomeFails(t, o.Say)) { t.Until = now + 5; t.Doing = "going on"; t.S = Step.Coast; return; }
        }
        switch (o.Do)
        {
            case TripDo.Fail:
                // no way straight to the place: into an orbit first, if it still can
                if (!t.Home && t.Straight && Where(t.V, out _) is TripPlace.Star or TripPlace.There) { t.Straight = false; t.Way.Leg = Where(t.V, out _) == TripPlace.There ? TripLeg.Trim : TripLeg.Mid2; t.Way.Tries = 0; Say(t, $"not straight in ({o.Say}): into an orbit first"); Notices.Say($"{t.V.Id}: it cannot go straight in, it brakes into an orbit first"); return; }
                End(t, "stopped: " + o.Say); return;
            case TripDo.Coast: t.Until = Math.Max(o.Time, now + 1); t.Doing = Legs(o.Say); t.S = Step.Coast; Say(t, $"{t.Doing}: {Dur.Of(t.Until - now)}"); return;
            case TripDo.Arrived: Say(t, o.Say); if (t.Home) LandHome(t); else Land(t); return;
        }
        Where(t.V, out var parent); t.Dv = KsaBridge.V(KsaBridge.D(o.DeltaV).Transform(parent.GetCce2Cci())); t.BurnT = o.Time; t.Half = Engine(t.V, t).Seconds(t.Dv.Length) / 2; t.Doing = o.Say; WarpPilot.Reset();
        ManeuverModule.ClearNodes(t.V); if (!ManeuverModule.CreateNode(t.V, t.BurnT, t.Dv, out string msg)) { End(t, "stopped: " + msg); return; }
        t.S = Step.ToBurn; Say(t, Inv($"{t.Back} burn of {t.Dv.Length:0.0} m/s in {Dur.Of(t.BurnT - now)}: {o.Say}"));
    }
    private static string Legs(string s) => s.Length == 0 ? "on its way" : s;

    private static void ToBurn(Trip t, double now)
    {
        Vehicle v = t.V; double open = t.BurnT - t.Half - TakeLead;
        if (now < open) { Until(open, "the burn"); t.Status = Inv($"{t.Doing}, {t.Dv.Length:0} m/s in {Dur.Of(t.BurnT - t.Half - now)}"); return; }
        _need = Math.Min(_need, 1);
        // one craft burns at a time: behind another trip's burn, or behind a launch or a landing that is being flown, this one is planned again after it - but never the brake at Mars, which comes once
        bool once = t.Back is TripLeg.Brake or TripLeg.Trim or TripLeg.Slow; Vehicle? c = Program.ControlledVehicle;
        bool busy = Trips.Any(x => x != t && x.S == Step.Burning) || !once && c != null && c != v && !c.IsDisposed && Autopilots.TryGet(c, out var o) && o is { DriverKind: DriverKind.Ascent or DriverKind.Landing or DriverKind.Docking or DriverKind.MarsAscent or DriverKind.HlsAscent };
        if (busy) { if (now > t.BurnT - t.Half - 45) { ManeuverModule.ClearNodes(v); t.Way.Leg = t.Back; t.S = Step.Coast; t.Until = now + 300; t.Doing = "the controls are busy, it waits for them"; Say(t, t.Doing); } return; }
        if (!ReferenceEquals(c, v)) { Log.Info($"Mars trip: '{v.Id}' takes the controls from '{c?.Id}' for its burn"); Program.ControlledVehicle = v; Notices.Say($"{v.Id}: burn on its way to {t.To}"); return; }
        KsaBridge.SetSeaLevelEngines(v, false); KsaBridge.SetVacuumEngines(v, true);
        var ap = Autopilots.For(v); ap.Staging.Armed = false;
        if (v.FlightComputer.Burn == null && now > open + 3) { ManeuverModule.ClearNodes(v); ManeuverModule.CreateNode(v, t.BurnT, t.Dv, out _); }      // a loaded game may have lost it
        if (v.FlightComputer.Burn != null && ap.Engage(DriverKind.Maneuver)) { ap.Staging.Armed = false; t.S = Step.Burning; WarpPilot.Reset(); Say(t, Inv($"{t.Doing}: turning, {t.Dv.Length:0} m/s")); return; }
        if (now > open + 60) { KsaBridge.ShutdownEngines(v); End(t, "stopped: the burn was refused: " + ap.Maneuver.Status); }
    }

    private static void Burning(Trip t, double now)
    {
        var ap = Autopilots.For(t.V);
        if (ap.DriverKind == DriverKind.Maneuver)
        {
            var l = ap.Maneuver.Logic; t.Status = l.State == Core.Guidance.ManeuverState.Burning ? Inv($"{t.Doing}: burning, {l.BurnTimeEstimate:0} s left") : Inv($"{t.Doing}: in {Dur.Of(Math.Max(t.BurnT - t.Half - now, 0))}");
            _need = Math.Min(_need, l.State switch { Core.Guidance.ManeuverState.Burning => MathUtil.Clamp(l.BurnTimeEstimate / 4, 1, BurnWarp), Core.Guidance.ManeuverState.Waiting => MathUtil.Clamp(l.WarpFor / 2, 1, BurnWarp), _ => 1 }); Until(now + 1e5, ""); return;
        }
        KsaBridge.ShutdownEngines(t.V); WarpPilot.Reset(); _need = 1; var (r, u) = State(t.V, t.V.Orbit.Parent);
        Say(t, Inv($"burn over, {Vent.TankPropellant(t.V) / 1000:0.0} t left, {r.Length / 1000:0} km from the centre at {u.Length:0} m/s")); t.Until = now + 5; t.Doing = "looking at the new way"; t.S = Step.Coast;
    }

    // ------------------------------------------------------------------ where: a free pad of ours, or the best place of the zone
    private static (double lat, double lon, string name, Base.BaseWorld.Site? pad) Target(Trip t)
    {
        var pad = Base.BasePads.Pads.FirstOrDefault(p => p.Body == "Mars" && Base.BasePads.Free(p, t.V)); if (pad == null) return (t.Lat, t.Lon, t.Place, null); var (la, lo) = Base.BasePads.LatLon(pad); return (la, lo, pad.PadName, pad);
    }

    /// <summary>Looks at the zone a little every frame, from anywhere (the ground does not change), until it has the flattest place with nothing near it.</summary>
    private static void Scan(Trip t)
    {
        if (t.Found || t.S == Step.Down || Body("Mars") is not { } mars) return; var k = Working.GetValue(t, _ => new Sums()); var z = MarsLanding.Zones[Math.Clamp(t.Zone, 0, MarsLanding.Zones.Length - 1)];
        if (k.Look == null) { var taken = Taken(mars, t.V); k.Look = new ZoneSearch((la, lo) => KsaBridge.TerrainHeightAccurate(mars, la, lo), (la, lo) => Clear(mars, taken, la, lo), z.Lat, z.Lon, z.Radius, mars.MeanRadius); }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(); if (!k.Look.Step(() => System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 4)) return;
        var b = k.Look.Best; t.Found = true; if (k.Look.Ok) { (t.Lat, t.Lon) = (b.Lat, b.Lon); t.Place = Inv($"{z.Name} {b.Lat:0.00}, {b.Lon:0.00}"); }
        Log.Info(Inv($"Mars trip '{t.V.Id}': {z.Name} looked at, {k.Look.Looked} heights in {z.Radius / 1000:0} km: {(k.Look.Ok ? "the best place" : "nothing found, its middle")} {t.Lat:0.0000}, {t.Lon:0.0000}, {b.Slope:0.00} deg, {b.Rough:0.00} m rough")); k.Look = null;
        Notices.Say(Inv($"{t.V.Id}: landing place found in {z.Name}, {b.Slope:0.0} deg of slope"));
    }
    /// <summary>"" when the place is known; the looking, in words, while it goes on. A place somebody has come down on meanwhile is looked for again.</summary>
    private static string Looking(Trip t)
    {
        if (t.Found && Body("Mars") is { } mars && !Clear(mars, Taken(mars, t.V), t.Lat, t.Lon)) { t.Found = false; Log.Info($"Mars trip '{t.V.Id}': something stands at {t.Place} now: looking for another place"); }
        return t.Found ? "" : Inv($"looking for the best place in {MarsLanding.Zones[Math.Clamp(t.Zone, 0, MarsLanding.Zones.Length - 1)].Name}: {100 * (Working.TryGetValue(t, out var k) ? k.Look?.Part ?? 0 : 0):0} %");
    }

    private static List<Vec3> Taken(Celestial mars, Vehicle v)
    {
        var taken = new List<Vec3>(); foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (o != v && !o.IsDisposed && o.Orbit?.Parent == mars && KsaBridge.OnGround(o)) taken.Add(KsaBridge.V(o.GetPositionCci()));
        foreach (var t in Trips) if (t.V != v && t.Found) taken.Add(KsaBridge.SiteFromLatLon(mars, t.Lat, t.Lon));
        foreach (var s in Base.BaseWorld.Sites) if (s.Body == mars.Id) { var (la, lo) = Base.BasePads.LatLon(s); taken.Add(KsaBridge.SiteFromLatLon(mars, la, lo)); }
        return taken;
    }
    private static bool Clear(Celestial mars, List<Vec3> taken, double lat, double lon) { if (taken.Count == 0) return true; Vec3 q = Core.Math.Geo.DirectionFromLatLon(lat, lon); q = KsaBridge.V(KsaBridge.D(q).Transform(mars.GetCcf2Cci())).Normalized(); foreach (var x in taken) if (Vec3.Angle(x, q) * mars.MeanRadius < 300) return false; return true; }

    // ------------------------------------------------------------------ the landing
    private static void Land(Trip t)
    {
        Vehicle v = t.V; var (lat, lon, name, pad) = Target(t); if (pad == null && Looking(t) is { Length: > 0 } look) { t.S = Step.Coast; t.Until = KsaBridge.Now + 2; t.Doing = look; return; }
        t.S = Step.Down; t.Until = KsaBridge.Now + 20; if (!ReferenceEquals(Program.ControlledVehicle, v)) Program.ControlledVehicle = v;
        t.Place = name; string said = pad != null ? MarsLanding.LandOn(v, pad) : MarsLanding.Land(v, lat, lon, name);
        Say(t, said); if (Autopilots.For(v).DriverKind != DriverKind.Landing) End(t, (t.Straight ? "falling into Mars, but " : "in orbit round Mars, but ") + said);
    }

    /// <summary>On its way into the air, with so many seconds left before it gets there.</summary>
    private static bool Falls(Trip t, out double left)
    {
        left = 0; if (t.V.Orbit?.Parent is not Celestial c || !MarsLanding.Falls(t.V)) return false; var s = t.V.Orbit.StateVectors; double r = s.PositionCci.Length(), down = -double3.Dot(s.PositionCci, s.VelocityCci) / Math.Max(r, 1), h = r - c.MeanRadius - KsaBridge.Planet(c).AtmosphereHeight - 60e3;
        if (down < 100 || h <= 0) return false; left = h / down; return true;
    }

    private static void Down(Trip t, DriverKind kind)
    {
        if (kind == DriverKind.Landing)
        {
            var l = Autopilots.For(t.V).Landing; t.Status = $"landing at {t.Place}: {l.Status}";
            // straight in: the last half hour to the air goes by faster, once it has let out what it does not need and lies as it has to
            if (t.Straight && Falls(t, out double left)) { bool still = l.Guidance.EntryAttitudeBusy || l.Guidance.Phase != LandingPhase.Coast || KsaBridge.Now < t.Until; Until(KsaBridge.Now + left, "the air"); 
                // the turn takes some five minutes: x10, as from an orbit (user 01-01-2027: "no me iba el warp"); only the jets' trim and the burns at x1
                bool turns = l.Guidance.EntryAttitudeBusy && !l.Guidance.EntryTrimActive && l.Guidance.Phase == LandingPhase.Coast && KsaBridge.Now >= t.Until;
                _need = Math.Min(_need, turns || !still && Vent.Active(t.V) ? Config.Current.MaxWarpHold : still ? 1 : 50);
            }
            return;
        }
        if (t.Home && (KsaBridge.OnGround(t.V) || Autopilots.For(t.V).Landing.Guidance.Phase == LandingPhase.Landed)) { Trips.Remove(t); Log.Info($"Trip home '{t.V.Id}': it is at {t.Place}"); Notices.Say($"{t.V.Id} is back from Mars"); return; }
        if (KsaBridge.OnGround(t.V)) { Trips.Remove(t); Log.Info($"Mars trip '{t.V.Id}': landed at {t.Place}"); Notices.Say($"{t.V.Id} is on Mars, at {t.Place}"); return; }
        End(t, "stopped: the landing was stopped; LAND THERE in its tab takes it up again");
    }
}
