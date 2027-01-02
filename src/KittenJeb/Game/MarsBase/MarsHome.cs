using System;
using System.Collections.Concurrent;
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
/// GO HOME (user 01-01-2027: "el codigo para el despegue, y ir hacia la tierra de vuelta ... y aterrizar en una de las torres"): a full ship on Mars waits for the window, lifts off at the hour that puts its orbit under the way out,
/// leaves, corrects, brakes with what it has over some minutes before the air and is caught by a tower. The decisions are PlanetTrip's with Mars as its home; flown whole in tools/MarsSim homes=1. docs/MARTE.md
/// </summary>
internal static partial class MarsTrip
{
    /// <summary>Propellant kept for the flip, the burn and the catch, kg: flown catches took 24 to 31 t.</summary>
    internal const double HomeKeep = 40e3;
    /// <summary>Kg on the ground for each kg that gets to a low orbit (S93 flown on 02-01-2027: 1732 t to 745 t, 2.33; its vacuum Raptors give 694 s on purpose, tools/ksp2ksa/fix_ship_isp.py).</summary>
    internal const double PerOrbitKg = 2.45;
    /// <summary>The share of its lift the fall is planned with: the landing computer's too (LandingSettings.BankCosPlan).</summary>
    internal const double HomeUp = 0.5;
    private const double Slowest = 8500, Fastest = 11300;

    private static bool OnMars(Vehicle v) => KsaBridge.OnGround(v) && v.Orbit?.Parent is Celestial { Id: "Mars" };

    /// <summary>Round Mars, standing on it, or between the planets.</summary>
    public static bool CanHome(Vehicle v)
    {
        try { return v.Parts != null && StarshipControl.IsShip(v) && !StarshipControl.IsHls(v) && !StarshipControl.IsDepot(v) && !StarshipControl.IsBooster(v) && Body("Earth") != null && Body("Mars") != null && (OnMars(v) || !KsaBridge.OnGround(v)) && Where(v, true, out _) is TripPlace.Home or TripPlace.Star; }
        catch { return false; }
    }

    private static TripPlace Where(Vehicle v, bool home, out IParentBody at) { var p = Where(v, out at); return !home ? p : p switch { TripPlace.Home => TripPlace.There, TripPlace.There => TripPlace.Home, _ => p }; }
    private static Vec3 Pole(Celestial c) => KsaBridge.V(new double3(0, 0, 1).Transform(c.GetCce2Cci().Inverse())).Normalized();

    // ------------------------------------------------------------------ the tower
    /// <summary>The tower it goes to: the pilot's, else the first free one of Starbase, else any. The landing takes the one beside it if it is taken by then.</summary>
    private static (Vehicle tower, string id)? TowerFor(Vehicle v, string id)
    {
        if (Body("Earth") is not { } e) return null; var all = Tower.CatchTowers(e); if (all.Count == 0) return null; string picked = Autopilots.TryGet(v, out var ap) && ap != null ? ap.Landing.CatchTowerId : "";
        foreach (string want in new[] { id, picked }) if (want.Length > 0 && all.Find(t => t.tower.Id == want) is { tower: not null } t0) return (t0.tower, t0.tower.Id);
        var best = all.OrderBy(t => (StarbasePad.PadOf(t.tower) >= 0 ? 0 : 2) + (Tower.IsBusy(t.tower, v) ? 1 : 0)).First(); return (best.tower, best.tower.Id);
    }
    private static (double lat, double lon) Spot(Vehicle tower) => KsaBridge.LatLonOf(tower.Orbit.Parent, KsaBridge.V(tower.Orbit.StateVectors.PositionCci));

    // ------------------------------------------------------------------ the world, seen from Mars
    /// <summary>The fall into the Earth's air for a ship that meets it at some speed. Everything is read here, on the game's thread; the function works on any.</summary>
    private static Func<double, StraightEntry> Entries(Vehicle v, Celestial earth, double lat, double lon)
    {
        var p = KsaBridge.Planet(earth); var air = new double[801]; for (int i = 0; i < air.Length; i++) air[i] = Math.Max(p.DensityAt(i * 250.0), 1e-14); double D(double h) { double x = MathUtil.Clamp(h / 250, 0, 799.999); int i = (int)x; return air[i] * Math.Pow(air[i + 1] / air[i], x - i); }
        double now = KsaBridge.Now, rate = p.RotationRate, ground = KsaBridge.SiteFromLatLon(earth, lat, lon).Length - p.Radius, cda = MarsLanding.Cda(v), mass = MarsLanding.Dry(v) + HomeKeep; var hull = Flaps.ShipHull(v); doubleQuat q = earth.GetCce2Cci().Inverse(); Vec3 u0 = KsaBridge.V(KsaBridge.D(KsaBridge.SiteFromLatLon(earth, lat, lon)).Transform(q)).Normalized(), pole = Pole(earth);
        var planet = new Core.Physics.PlanetModel { Mu = p.Mu, Radius = p.Radius, RotationRate = rate, AtmosphereHeight = Math.Min(p.AtmosphereHeight, 199_000), Density = D }; var low = new ConcurrentDictionary<int, double>(); var ls = Config.Current.Landing; double flat = ls.BellyAoALowSpeed, from = Math.Max(ls.BellyAoAHighSpeed, flat + 50);
        return edge => new StraightEntry { Planet = planet, Pole = pole, Mass = mass, Cda = cda, Hull = hull, Up = HomeUp, FlatBelow = flat, FlatFrom = from, Edge = edge, BrakeLead = 500, LowPoint = low.GetOrAdd((int)(edge / 25), k => StraightEntry.HighestLow(planet, hull, cda, mass, 51, k * 25.0)), Ground = ground, Site = t => u0.RotateAbout(pole, rate * (t - now)) };
    }

    private static PlanetWorld? HomeWorld(Vehicle v)
    {
        if (World() is not { } o || Body("Earth") is not { } e || Body("Mars") is not { } m) return null; bool ground = OnMars(v);
        return new PlanetWorld
        {
            MuSun = o.MuSun, MuHome = o.MuThere, MuThere = o.MuHome, SoiHome = o.SoiThere, SoiThere = o.SoiHome, HomeRadius = o.ThereRadius, ThereRadius = o.HomeRadius, LowOrbit = e.MeanRadius + Low, Home = o.There, There = o.Home, TherePole = Pole(e), HomePole = Pole(m), HomeClear = 150e3, Room = 8,
            ThereMoon = o.Moon, ThereMoonSoi = o.MoonSoi, GroundLat = ground ? Math.Asin(MathUtil.Clamp(Vec3.Dot(State(v, m).r.Normalized(), Pole(m)), -1, 1)) : double.NaN,
        };
    }

    /// <summary>Where the ship stands on Mars, its direction at any moment.</summary>
    private static Func<double, Vec3> Stands(Vehicle v) { var m = Body("Mars")!; double now = KsaBridge.Now, rate = KsaBridge.Planet(m).RotationRate; Vec3 u = State(v, m).r.Normalized(), k = Pole(m); return t => u.RotateAbout(k, rate * (t - now)); }

    /// <summary>A round low orbit to price the window from: the one it is in, or the one it will climb to.</summary>
    private static (Vec3 r, Vec3 v, double mass) Parked(Vehicle v, PlanetWorld w)
    {
        if (!OnMars(v)) { var (a, b) = State(v, Body("Mars")!); return (a, b, v.TotalMass); }
        double r0 = w.HomeRadius + ThinAirAscent.OrbitFor(KsaBridge.Planet(Body("Mars")!)); Vec3 r = w.HomePole.AnyPerpendicular().Normalized() * r0; return (r, Vec3.Cross(w.HomePole, r.Normalized()) * Math.Sqrt(w.MuHome / r0), v.TotalMass / PerOrbitKg);
    }
    private static double AffordHome(Vehicle v, double mass) => (Engine(v, null).Exhaust * Math.Log(Math.Max(mass, 1) / (MarsLanding.Dry(v) + HomeKeep)) - 60) / 1.015;

    // ------------------------------------------------------------------ what it costs
    private static readonly ConditionalWeakTable<Vehicle, Look> LooksHome = new();
    public static Look NextHome(Vehicle v)
    {
        var l = LooksHome.GetValue(v, _ => new Look()); double wall = Environment.TickCount64 / 1000.0;
        if (l.Job is { IsCompleted: true } j) { l.Job = null; l.Ready = true; l.Plan = j.IsCompletedSuccessfully ? j.Result : new WindowPlan { Message = j.Exception?.GetBaseException().Message ?? "error" }; if (!j.IsCompletedSuccessfully) Log.Warn($"Trip home '{v.Id}': window: {l.Plan.Message}"); PriceHome(v, l); }
        if (l.Job == null && (wall - l.Wall > 30 || l.Ready && l.Plan.Ok && l.Plan.Departure < KsaBridge.Now))
        {
            l.Wall = wall; l.At = KsaBridge.Now;
            if (Where(v, true, out _) == TripPlace.Home && HomeWorld(v) is { } w && TowerFor(v, "") is { } to)
            {
                var (la, lo) = Spot(to.tower); var at = Entries(v, Body("Earth")!, la, lo); var (r, u, m) = Parked(v, w); double t = l.At, most = Math.Max(AffordHome(v, m), 100);
                if (OrbitMath.Elements(r, u, w.MuHome).IsBound) { l.Job = Task.Run(() => PlanetTransfer.HomeWindow(w, at, r, u, t, most, out _)); return l; }
            }
            l.Plan = new WindowPlan { Ok = true, Departure = l.At, Arrival = l.At, Leave = 60, Brake = 0 }; l.Ready = true; PriceHome(v, l);
        }
        return l;
    }
    private static void PriceHome(Vehicle v, Look l)
    {
        l.Has = Vent.TankPropellant(v); if (!l.Plan.Ok) { l.Need = double.NaN; return; } double dry = MarsLanding.Dry(v), orbit = (dry + HomeKeep) * Math.Exp((l.Plan.Cost * 1.015 + 60) / Engine(v, null).Exhaust); l.Need = (OnMars(v) ? orbit * PerOrbitKg : orbit) - dry;
        // the price is known to a kilo only for what it was asked with: a window it can pay is never refused for a rounding
        if (l.Plan.Cost <= AffordHome(v, OnMars(v) ? v.TotalMass / PerOrbitKg : v.TotalMass) + 1) l.Need = Math.Min(l.Need, l.Has);
    }

    public static string WhyNotHome(Vehicle v)
    {
        if (!CanHome(v)) return "only a Starship on Mars, round it or on its way";
        if (Busy(v) is { Length: > 0 } b) return b;
        if (TowerFor(v, "") == null) return "no tower on the Earth to catch it";
        if (Config.Current.Starship.ShipRecovery != StarshipRecovery.Tower) return "ships are not set to come down to the tower (STARSHIP settings)";
        if (!Flaps.ShipHull(v).Valid) return "it needs the lift of its hull (STARSHIP settings)";
        if (!OnMars(v) && Where(v, true, out var at) == TripPlace.Home && (v.Orbit.Periapsis - at.MeanRadius < 150e3 || v.Orbit.Eccentricity > 0.1)) return v.Orbit.Eccentricity >= 1 ? "it is falling past Mars: into an orbit first" : "get into a round orbit first, 200 km or higher";
        var l = NextHome(v); if (!l.Ready) return "working out the window...";
        if (!l.Plan.Ok) return "no window: " + l.Plan.Message;
        if (l.Has < l.Need) return Inv($"{l.Has / 1000:0} t of propellant aboard, the way home takes {l.Need / 1000:0} t{(OnMars(v) ? "" : " from here: land and fill it up")}");
        return OnMars(v) ? MarsAscent.WhyNot(v) : "";
    }

    public static string OfferHome(Vehicle v)
    {
        var l = NextHome(v); if (!l.Ready || !l.Plan.Ok) return ""; return l.Plan.Cost > 1000 ? Inv($"leaves in {Dur.Of(l.Plan.Departure - KsaBridge.Now)}, {l.Plan.Days:0} days of flight, {l.Plan.Cost:0} m/s") : "goes on from where it is";
    }

    public static string GoHome(Vehicle v)
    {
        if (WhyNotHome(v) is { Length: > 0 } no) return "Not done: " + no; var to = TowerFor(v, "")!.Value;
        var t = new Trip { V = v, Home = true, S = Step.Plan, Straight = true, Found = true, Tower = to.id, Place = to.id, Edge = 10_500 }; if (HomeWorld(v) is not { } w) return "Not done: no Mars here";
        if (Where(v, true, out var body) != TripPlace.Home) { var (r, u) = State(v, body); w.Straight = EntriesOf(t)?.Invoke(t.Edge); t.Way.Join(w, TripPlace.Star, r, u, KsaBridge.Now); }
        t.Back = t.Way.Leg; Trips.Add(t); WarpPilot.Reset(); Say(t, "working out the way home"); Check(World()!); return "To the Earth: " + t.Status;
    }

    private static Func<double, StraightEntry>? EntriesOf(Trip t)
    {
        if (TowerFor(t.V, t.Tower) is not { } to) return null; if (to.id != t.Tower) { Log.Info($"Trip home '{t.V.Id}': it goes to '{to.id}' now (was '{t.Tower}')"); (t.Tower, t.Place) = (to.id, to.id); } var (la, lo) = Spot(to.tower); return Entries(t.V, Body("Earth")!, la, lo);
    }

    // ------------------------------------------------------------------ flying it
    /// <summary>The sums of the next leg, on another thread. What they find out about the trip comes back in `Found`.</summary>
    private sealed class HomeSums { public double Edge, LiftAt = double.NaN, Off; }
    private static Func<(PlanetTrip, TripOrder)>? HomeJob(Trip t, double now, Sums k, HomeSums o)
    {
        Vehicle v = t.V; if (HomeWorld(v) is not { } w || EntriesOf(t) is not { } at) return null; var place = Where(v, true, out var body); bool ground = OnMars(v); var (r, u) = State(v, body); var e = Engine(v, t); var way = t.Way.Copy(); double edge = t.Edge, dry = MarsLanding.Dry(v) + HomeKeep; o.Edge = edge;
        if (way.Leg == TripLeg.Window)
        {
            var (pr, pv, m) = Parked(v, w); double most = AffordHome(v, m); var stands = ground ? Stands(v) : null; double turn = ground ? 2 * Math.PI / KsaBridge.Planet(Body("Mars")!).RotationRate : 0;
            return () =>
            {
                var p = PlanetTransfer.HomeWindow(w, at, pr, pv, now, most, out double g, () => k.Stop, x => k.Part = x); if (!p.Ok) return (way, new TripOrder(TripDo.Fail, 0, default, "no window: " + p.Message)); if (p.Cost > most + 1) return (way, new TripOrder(TripDo.Fail, 0, default, Inv($"not enough propellant: the window takes {p.Cost:0} m/s, it has {most:0}")));
                way.Take(p); o.Edge = g; w.Straight = at(g); w.MostCost = double.PositiveInfinity; if (stands == null) return (way, way.Next(w, place, r, u, now, e));
                // from the ground: half a day to spare, and the turn by the high point if the plan has one
                double a = (pr.Length + p.Apogee) / 2, room = 3 * 3600 + (p.Apogee > 0 ? 6 * 3600 + 2 * Math.PI * Math.Sqrt(a * a * a / w.MuHome) : 0); o.LiftAt = PlanetTransfer.LiftOffAt(w, stands, turn, p.Departure, p.Arrival, room, out o.Off); if (o.LiftAt < now + 120) o.LiftAt = now + 120; return (way, new TripOrder(TripDo.Coast, o.LiftAt, default, "to the liftoff"));
            };
        }
        return () =>
        {
            // round the Earth, before its brake: as slow into the air as what it has over allows, and still within reach of the tower
            if (place == TripPlace.There && u.LengthSquared > 2 * w.MuThere / r.Length + 1) { var a = LunarTransfer.FromBodyState(new TransferBodies { MuBody = w.MuThere }, r, u, now); double g = StraightEntry.EdgeFor(at, a.VInf, e.Exhaust * Math.Log(Math.Max(e.Mass / dry, 1)) - 25, Slowest, Fastest, x => x.CanReach(a.Asymptote * a.VInf, a.TimePeri, 5)); o.Edge = edge = double.IsFinite(g) ? g : Fastest; }
            w.Straight = at(edge); return (way, way.Next(w, place, r, u, now, e));
        };
    }

    /// <summary>The sums of a leg found no way: the trip has only one, so it goes on with what it has. False: it is over.</summary>
    private static bool HomeFails(Trip t, string why)
    {
        var at = Where(t.V, true, out _); if (at == TripPlace.Home || ++t.Fails > 6) return false; var was = t.Way.Leg;
        t.Way.Leg = at != TripPlace.There ? TripLeg.Reach : t.V.Orbit.Eccentricity >= 1 && was != TripLeg.Slow ? TripLeg.Slow : TripLeg.Straight; t.Way.Tries = 0; if (t.Way.Leg == TripLeg.Straight && t.V.Orbit is { } o) t.Way.Arrival = Math.Min(t.Way.Arrival, KsaBridge.Now + 600);
        Log.Warn($"Trip home '{t.V.Id}': {was}: {why}: it goes on with {t.Way.Leg}"); Notices.Say($"{t.V.Id}: {why}; it goes on"); return true;
    }

    /// <summary>It stands on Mars and waits for its hour.</summary>
    private static void Stand(Trip t, double now)
    {
        Vehicle v = t.V; double left = t.LiftAt - now; if (!OnMars(v)) { if (KsaBridge.OnGround(v)) { End(t, "stopped: it is not on Mars"); return; } t.S = Step.Climb; return; }          // the pilot lifted off before the hour
        if (left > 30) { Until(t.LiftAt - 25, "the liftoff"); t.Status = $"lifts off in {Dur.Of(left)}"; if (left < 86400 && !t.Told && MarsAscent.WhyNot(v) is { Length: > 0 } early) { t.Told = true; Notices.Say($"{v.Id} lifts off for the Earth in {Dur.Of(left)}, but {early}"); } return; }
        _need = Math.Min(_need, 1); string no = MarsAscent.WhyNot(v); Vehicle? c = Program.ControlledVehicle; bool busy = c != null && c != v && !c.IsDisposed && Autopilots.TryGet(c, out var o) && o is { DriverKind: DriverKind.Ascent or DriverKind.Landing or DriverKind.Docking or DriverKind.MarsAscent or DriverKind.HlsAscent }; if (busy) no = "another craft is being flown";
        if (no.Length > 0)
        {
            t.Status = "it cannot lift off: " + no; if (left > -600) return;
            // a quarter of an hour late is a degree out of the plane: another day of the same window, or the next one
            t.Way.Leg = TripLeg.Window; t.S = Step.Plan; t.Told = false; Log.Info($"Trip home '{v.Id}': the liftoff was missed: {no}"); Notices.Say($"{v.Id} missed its liftoff: {no}"); return;
        }
        if (left > 0) { t.Status = $"lifts off in {Dur.Of(left)}"; return; }
        if (!ReferenceEquals(c, v)) { Program.ControlledVehicle = v; Notices.Say($"{v.Id}: liftoff for the Earth"); return; }
        WarpPilot.Reset(); string said = MarsAscent.LiftOff(v); if (Autopilots.For(v).DriverKind != DriverKind.MarsAscent) { End(t, "stopped: " + said); return; } t.S = Step.Climb; Say(t, "lifting off for the Earth");
    }

    private static void Climb(Trip t, DriverKind kind, double now)
    {
        Vehicle v = t.V; if (kind == DriverKind.MarsAscent) { t.Status = Autopilots.For(v).MarsAscent.Status; return; }
        if (v.Orbit?.Parent is not Celestial c || KsaBridge.OnGround(v) || v.Orbit.Periapsis - c.MeanRadius < 130e3) { End(t, "stopped: it did not get into orbit"); return; }
        KsaBridge.ShutdownEngines(v); WarpPilot.Reset(); double has = Vent.TankPropellant(v); Say(t, Inv($"in orbit round Mars with {has / 1000:0} t, off in {Dur.Of(t.Way.Departure - now)}")); t.Until = now + 5; t.Doing = "looking at the way"; t.S = Step.Coast;
    }

    /// <summary>It falls into the Earth's air: the landing computer has it, with the tower.</summary>
    private static void LandHome(Trip t)
    {
        Vehicle v = t.V; t.S = Step.Down; t.Until = KsaBridge.Now + 20; if (!ReferenceEquals(Program.ControlledVehicle, v)) Program.ControlledVehicle = v;
        var l = Autopilots.For(v).Landing; if (TowerFor(v, t.Tower) is { } to) t.Tower = to.id; l.CatchTowerId = t.Tower; l.TargetMode = LandingTargetMode.LaunchSite; bool on = Autopilots.For(v).Engage(DriverKind.Landing);
        if (!on && TowerFor(v, t.Tower) is { } by)
        {
            // no tower is free and it cannot wait up there: into the sea beside them
            string why = l.Status; var (la, lo) = Spot(by.tower); l.CatchTowerId = ""; l.TargetMode = LandingTargetMode.Coordinates; (l.TargetLat, l.TargetLon) = (la, lo + 0.12); on = Autopilots.For(v).Engage(DriverKind.Landing); t.Place = "the sea beside the tower"; Log.Warn($"Trip home '{v.Id}': {why}: it comes down in the sea"); Notices.Say($"{v.Id}: no tower is free, it comes down in the sea");
        }
        Say(t, on ? $"coming down to {t.Place}" : "falling into the Earth's air, but LAND was refused: " + l.Status); if (!on) End(t, "stopped: LAND was refused: " + l.Status);
    }
}
