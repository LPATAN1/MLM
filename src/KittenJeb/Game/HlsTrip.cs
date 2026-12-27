using System;
using System.Globalization;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS's trip from a parking orbit round the Earth to a low lunar orbit (docs/HLS.md, plan of the user 11-03): the burn
/// to the Moon on the 3 vacuum Raptors, mid-course corrections from the real state, capture at perilune into an
/// ellipse down to the low orbit's height, circularised at its low point. Every ignition goes through HlsPoll.
/// LAND then comes down from that orbit, as it always did.
/// </summary>
internal static class HlsTrip
{
    public enum Phase { Off, Tli, Mcc1, Mcc2, Arrival, Loi, Lower, Plane, Deorbit, Surface, Liftoff, Trim, Tei, Hcc1, Hcc2, Eoi, Done }
    private enum Sub { Prepare, Coast, ToPoll, Polling, Burning, Deorbit, Surface, Liftoff }

    private const double VacThrust = 3 * 3060e3;   // the 3 RVac (fix_ship_isp.py); only for the lead of the burns and the poll
    private const double VacExhaust = 694 * 9.80665;
    private const double PollLead = 330;           // the poll opens this long before the burn starts: answer + turn
    private const double AnswerMargin = 150;        // the turn needs this long after ACCEPT
    private const double AutoLead = 180;           // the burns without a poll: this long to turn before the ignition
    private const double MaxWarp = 7776000;
    private const double BurnWarpMax = 30;
    private const double AutoWarpMax = 100000;     // by itself no faster than this; the pilot may go up or down from it at any time (user 11-03)

    private static Vehicle? _v;
    private static Phase _phase;
    private static Sub _sub;
    private static double _burnT, _coastUntil, _wantPeri = double.NaN, _earliest, _lastLog;
    private static Vec3 _dv;
    private static string _status = "";
    private static string _detail = "";
    private static bool[]? _engineSet;
    private static bool _brakeGo, _landEngaged, _asked, _skipPass, _liftoffGo;
    private static double _homeExit, _homePeri;
    private static Vec3 _homeNormal;

    public static bool Active => _phase != Phase.Off && _phase != Phase.Done;
    public static Phase Current => _phase;
    public static string Status => _status;

    private static StarshipSettings Cfg => Config.Current.Starship;

    public static string Start(Vehicle v)
    {
        if (Active) return "already flying";
        if (!StarshipControl.IsHls(v)) return "only the HLS";
        if (KsaBridge.OnGround(v)) return "only in orbit";
        if (Moon() is Celestial mo && ReferenceEquals(v.Orbit.Parent, mo)) return StartLanding(v);
        if (v.Orbit.Parent is not Celestial c || c.Id != "Earth") return "only from an orbit round the Earth";
        if (Moon() == null) return "no Moon in this system";
        _v = v;
        _phase = Phase.Tli;
        _sub = Sub.Prepare;
        _earliest = 0;
        _wantPeri = double.NaN;
        _engineSet = null;
        Say("planning the burn to the Moon");
        return "";
    }

    /// <summary>From a lunar orbit, back to the landing at the site (user 12-13: after an aborted deorbit "ya no me ha dejado ir
    /// una vez abortado" - the trip had stopped with LAND and nothing started it again away from the Earth): the trip's own
    /// deorbit phase, its GO / NO-GO poll included.</summary>
    public static string StartLanding(Vehicle v)
    {
        if (Active) return "already flying";
        if (!StarshipControl.IsHls(v)) return "only the HLS";
        if (KsaBridge.OnGround(v)) return "only in orbit";
        if (Moon() is not Celestial mo || !ReferenceEquals(v.Orbit.Parent, mo)) return "only from a lunar orbit";
        if (v.Orbit.Periapsis - mo.MeanRadius < 12_000) return "the orbit is too low (periapsis under 12 km): raise it first";
        if (Autopilots.TryGet(v, out var ap0) && ap0 != null && ap0.DriverKind != DriverKind.None) ap0.Disengage("the trip lands at the site");
        _v = v;
        _phase = Phase.Plane;              // over the site first, whatever orbit it is in
        _sub = Sub.Prepare;
        _planeBurns = 0;
        _brakeGo = _landEngaged = _asked = _skipPass = false;
        _engineSet = null;
        Say(Inv($"in lunar orbit, {(v.Orbit.Periapsis - mo.MeanRadius) / 1000:0.0} x {(v.Orbit.Apoapsis - mo.MeanRadius) / 1000:0.0} km; going for the site again"));
        return "";
    }

    /// <summary>A loaded game's trip (OrderMemo).</summary>
    internal static void Resumed(System.Collections.Generic.List<string> on)
    {
        if (!Active) return;
        if (_v == null) { _phase = Phase.Off; _status = ""; return; }
        on.RemoveAll(x => x.StartsWith(_v.Id + " ", StringComparison.Ordinal));
        on.Add($"{_v.Id} goes on with its trip");
        Log.Info($"HLS trip: goes on after the load: {_phase}, {_sub}: {_status}");
    }

    public static void Stop(string why)
    {
        if (_phase == Phase.Off) return;
        HlsPoll.Close();
        if (_v != null && !_v.IsDisposed) { ManeuverModule.ClearNodes(_v); HlsRing.ReleaseCap(_v); }
        // a LAND still waiting for its ignition goes with the trip: left alone it lit the brake with no poll (11-04, 10:06:45)
        if (_phase == Phase.Deorbit && !_brakeGo && _v != null && !_v.IsDisposed && Autopilots.For(_v) is { DriverKind: DriverKind.Landing } lap)
            lap.Disengage("the trip was stopped before the deorbit");
        Log.Info($"HLS trip stopped: {why}");
        _status = "Stopped: " + why;
        _phase = Phase.Off;
    }

    private static void Say(string s)
    {
        _status = s;
        Log.Info("HLS trip: " + s);
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static IParentBody? Moon() =>
        Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet("Luna", out Astronomical? m) ? m as IParentBody : null;

    /// <summary>The solver's world in the Earth's CCI axes: the Moon's state and the site turning with it.</summary>
    private static TransferBodies Bodies(Vehicle v)
    {
        IParentBody moon = Moon()!;
        var earth = v.Orbit.Parent;
        IOrbiter mo = (IOrbiter)moon;
        double3 siteNow = KsaBridge.D(KsaBridge.SiteFromLatLon(moon, Cfg.HlsSiteLat, Cfg.HlsSiteLon));
        siteNow /= siteNow.Length();
        double3 spin = moon.GetAngularVelocityCci();
        double rate = spin.Length();
        Vec3 axis = KsaBridge.V(spin / rate);
        double now = KsaBridge.Now;
        doubleQuat moonToCce = moon.GetCce2Cci().Inverse(), cceToEarth = earth.GetCce2Cci();
        return new TransferBodies
        {
            MuParent = earth.Mu,
            MuBody = moon.Mu,
            Soi = mo.SphereOfInfluence,
            Body = t =>
            {
                var ut = new UniverseTime(t);
                return (KsaBridge.V(mo.GetPositionCci(ut)), KsaBridge.V(mo.GetVelocityCci(ut)));
            },
            SiteDir = t =>
            {
                Vec3 turned = KsaBridge.V(siteNow).RotateAbout(axis, rate * (t - now));
                return KsaBridge.V(KsaBridge.D(turned).Transform(moonToCce).Transform(cceToEarth)).Normalized();
            },
        };
    }

    private static (Vec3 r, Vec3 v) State(Vehicle v) =>
        (KsaBridge.V(v.Orbit.StateVectors.PositionCci), KsaBridge.V(v.Orbit.StateVectors.VelocityCci));

    /// <summary>Called once per frame from the mod's update.</summary>
    public static void Update()
    {
        if (!Active) return;
        Vehicle? v = _v;
        if (v == null || v.IsDisposed) { Stop("the vehicle is gone"); return; }
        if (FlightMemo.Waits(v)) return;                                  // just loaded: LAND takes a few steps to be flying again
        try
        {
            double now = KsaBridge.Now;
            // deploying is always the pilot's; bringing them in for a burn is not: the engines stay off while they are out, and
            // capture or circularising have no poll to stop at (arrays may be out in orbit since 11-04)
            // (12-13, user: the arrays may stay out while the Raptors burn, SL or vacuum - only the landing ring's thrusters
            // need them in: the deorbit and landing (LAND brings them in before its ignition) and the lunar liftoff)
            switch (_sub)
            {
                case Sub.Prepare: Prepare(v, now); break;
                case Sub.Coast: Coast(v, now); break;
                case Sub.ToPoll: ToPoll(v, now); break;
                case Sub.Polling: Polling(v, now); break;
                case Sub.Burning: Burning(v); break;
                case Sub.Deorbit: Deorbit(v, now); break;
                case Sub.Surface: break;
                case Sub.Liftoff: Liftoff(v, now); break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("HLS trip failed", ex);
            Stop("error: " + ex.Message);
        }
    }

    /// <summary>
    /// Burn + capture this size leaves enough for the rest of the trip home (user 11-03): the mass needed back from the dry ship
    /// through descent, ascent, the way home and the Earth orbit, 5 % on each and 20 t over. Dry = what the tanks
    /// do not hold; Isp and legs as in docs/HLS.md "perfil definitivo" (not measured yet).
    /// </summary>
    private static bool Payable(Vehicle v, double burnAndCapture)
    {
        const double g = 9.80665;
        (double dv, double isp)[] rest = { (1650, 558), (250, 348), (1900, 466), (834, 694), (3108, 694) };
        double m = (v.TotalMass - v.PropellantMass) + 20e3;
        foreach (var (dv, isp) in rest) m *= System.Math.Exp(1.05 * dv / (isp * g));
        return v.TotalMass * System.Math.Exp(-burnAndCapture / VacExhaust) >= m;
    }

    // a correction under this is left alone while the arrival stays safe: 1 m/s cost 32 t (11-03 16:27); the capture burn adapts to the real arrival
    /// <summary>The low orbit must pass this close to over the site (0.25 deg = 7.6 km on the Moon): the braking burn flies along the orbit.</summary>
    private const double PlaneTolDeg = 0.25;
    private static int _planeBurns;

    private const double MinCorrection = 5, MinPeriluneKm = 40, MinPerigeeKm = 150;

    /// <summary>Half the burn, the mass going down as it burns - as ManeuverLogic.BurnTime. At constant mass the 5582 m/s of 12-16 came out 170 s too
    /// long: the warp was at x1 three minutes before the ignition.</summary>
    private static double HalfBurn(Vehicle v, double dv) => 0.5 * v.TotalMass * (1 - System.Math.Exp(-dv / VacExhaust)) * VacExhaust / VacThrust;

    private static void SetBurn(Vehicle v, double time, Vec3 dv, string detail)
    {
        ManeuverModule.ClearNodes(v);
        if (!ManeuverModule.CreateNode(v, time, dv, out string msg)) { Stop(msg); return; }
        _burnT = time;
        _dv = dv;
        _detail = detail;
        WarpPilot.Reset();
        _sub = Sub.ToPoll;
        Say(Inv($"{_phase}: {dv.Length:0.0} m/s in {time - KsaBridge.Now:0} s. {detail}"));
    }

    private static void Prepare(Vehicle v, double now)
    {
        var (r, vel) = State(v);
        IParentBody moon = Moon()!;
        switch (_phase)
        {
            case Phase.Tli:
            {
                TransferBodies b = Bodies(v);
                double earthR = v.Orbit.Parent.MeanRadius;
                TransferPlan p = LunarTransfer.Plan(b, r, vel, now, moon.MeanRadius + Cfg.HlsTripPeriKm * 1000, earthR + 100e3, 30 * 86400, c => Payable(v, c), System.Math.Max(_earliest - now, 900));
                if (!p.Ok) { Stop("no plan: " + p.Message); return; }
                _wantPeri = p.Arrival.TimePeri;
                SetBurn(v, p.DepartureTime, p.DeltaV, Inv($"perilune {(p.Arrival.PeriRadius - moon.MeanRadius) / 1000:0} km, site {p.Arrival.SitePlaneAngle * 180 / System.Math.PI:0.00} deg off the plane, trip {(p.Arrival.TimePeri - p.DepartureTime) / 86400:0.0} days"));
                break;
            }
            case Phase.Mcc1:
            case Phase.Mcc2:
            {
                TransferBodies b = Bodies(v);
                double t = now + 900;
                var (rc, vc) = OrbitMath.Propagate(r, vel, b.MuParent, 900);
                TransferArrival coast = LunarTransfer.Predict(b, rc, vc, t, _wantPeri - t + 86400);
                Log.Info(Inv($"HLS trip {_phase}: coasting to perilune {(coast.Hit ? (coast.PeriRadius - moon.MeanRadius) / 1000 : double.NaN):0.0} km, site {coast.SitePlaneAngle * 180 / System.Math.PI:0.00} deg, {coast.TimePeri - _wantPeri:0} s from the plan"));
                // the arrival time is free: holding the planned one cost 182 m/s to undo 12 h of what the finite burn left (11-03 09:06)
                if (coast.Hit) _wantPeri = coast.TimePeri;
                TransferPlan c = LunarTransfer.Correct(b, rc, vc, t, moon.MeanRadius + Cfg.HlsTripPeriKm * 1000, _wantPeri);
                if (!c.Ok) { Stop("no correction: " + c.Message); return; }
                bool periOk = coast.Hit && coast.PeriRadius - moon.MeanRadius > MinPeriluneKm * 1000;
                // (12-16: 1.64 m/s left out as small, the site 1.7 deg off the plane: 50 km to one side of it in the low orbit, and the brake never came)
                bool planeOk = System.Math.Abs(coast.SitePlaneAngle) * 180 / System.Math.PI < PlaneTolDeg;
                if (c.DeltaV.Length < 0.5 || (c.DeltaV.Length < MinCorrection && periOk && planeOk)) { Say(Inv($"{_phase}: only {c.DeltaV.Length:0.00} m/s, not needed")); Next(v); return; }
                SetBurn(v, t, c.DeltaV, Inv($"perilune {(c.Arrival.PeriRadius - moon.MeanRadius) / 1000:0} km, site {c.Arrival.SitePlaneAngle * 180 / System.Math.PI:0.00} deg"));
                break;
            }
            case Phase.Arrival:
                if (v.Orbit.Parent != (IParentBody)moon)
                {
                    TransferBodies b = Bodies(v);
                    TransferArrival a = LunarTransfer.Predict(b, r, vel, now, System.Math.Max(_wantPeri - now, 0) + 86400);
                    _coastUntil = a.Hit ? a.TimeEntry + 60 : now + 3600;
                    WarpPilot.Reset();
                    _sub = Sub.Coast;
                    Say(Inv($"coasting to the Moon's sphere of influence, {_coastUntil - now:0} s"));
                    return;
                }
                _phase = Phase.Loi;
                goto case Phase.Loi;
            case Phase.Loi:
            {
                if (v.Orbit.Parent != (IParentBody)moon) { Stop("not round the Moon"); return; }
                var world = new TransferBodies { MuBody = moon.Mu, SiteDir = _ => KsaBridge.SiteFromLatLon(moon, Cfg.HlsSiteLat, Cfg.HlsSiteLon).Normalized() };
                TransferArrival a = LunarTransfer.FromBodyState(world, r, vel, now);
                if (!a.Hit) { Stop("not on a hyperbola round the Moon"); return; }
                Log.Info(Inv($"HLS trip: at the Moon: perilune {(a.PeriRadius - moon.MeanRadius) / 1000:0.0} km in {a.TimePeri - now:0} s ({a.TimePeri - _wantPeri:0} s from the plan), v-inf {a.VInf:0} m/s, site {a.SitePlaneAngle * 180 / System.Math.PI:0.00} deg off the plane"));
                if (a.TimePeri - now < 60) { Stop("too late for the capture"); return; }
                var (r1, v1) = OrbitMath.Propagate(r, vel, moon.Mu, a.TimePeri - now);
                Vec3 dv = OrbitMath.SetOppositeApsisDv(r1, v1, moon.Mu, moon.MeanRadius + Cfg.HlsTripLloKm * 1000);
                SetBurn(v, a.TimePeri, dv, Inv($"capture at {(a.PeriRadius - moon.MeanRadius) / 1000:0} km, low point {Cfg.HlsTripLloKm:0} km"));
                break;
            }
            case Phase.Trim:
            {
                var el = OrbitMath.Elements(r, vel, moon.Mu);
                if (!el.IsBound) { Stop("not in orbit after the liftoff"); return; }
                double pe = el.PeriapsisRadius - moon.MeanRadius, ap = el.SemiMajorAxis * (1 + el.Eccentricity) - moon.MeanRadius;
                Log.Info(Inv($"HLS trip: after the liftoff {pe / 1000:0.0} x {ap / 1000:0.0} km"));
                if (ap < 60000 && pe > 12000) { Say("in lunar orbit, no trim needed"); Next(v); return; }
                double dt = OrbitMath.TimeToApoapsis(r, vel, moon.Mu);
                var (r1, v1) = OrbitMath.Propagate(r, vel, moon.Mu, dt);
                SetBurn(v, now + System.Math.Max(dt, 60), OrbitMath.CircularizeDv(r1, v1, moon.Mu), "circular at the high point");
                break;
            }
            case Phase.Tei:
            {
                if (v.Orbit.Parent != moon) { Stop("not round the Moon"); return; }
                var (b, toEarth, _) = HomeWorld(v);
                IOrbiter mo = (IOrbiter)moon;
                Vec3 normal = Vec3.Cross(KsaBridge.V(mo.GetPositionCci()), KsaBridge.V(mo.GetVelocityCci())).Normalized();
                double earthR = mo.Parent.MeanRadius;
                double lead = System.Math.Max(_earliest - now, 420);
                ReturnPlan p = ReturnTransfer.Plan(b, toEarth(r), toEarth(vel), now, earthR + Cfg.HlsHomeKm * 1000, normal, dv => dv < 2500, 12, lead);
                if (!p.Ok) { Stop("no way home: " + p.Message); return; }
                _homeExit = p.Arrival.TimeExit;
                _homePeri = p.Arrival.TimePeri;
                _homeNormal = normal;
                SetBurn(v, p.Time, HomeWorld(v).back(p.DeltaV), Inv($"perigee {(p.Arrival.PeriRadius - earthR) / 1000:0} km, {Vec3.Angle(p.Arrival.Normal, normal) * 180 / System.Math.PI:0.0} deg off the plane of the Moon, trip {(p.Arrival.TimePeri - p.Time) / 86400:0.0} days"));
                break;
            }
            case Phase.Hcc1:
            case Phase.Hcc2:
            {
                if (v.Orbit.Parent == moon) { _coastUntil = now + 600; WarpPilot.Reset(); _sub = Sub.Coast; return; }
                var earth = v.Orbit.Parent;
                double earthR = earth.MeanRadius;
                var (rc, vc) = OrbitMath.Propagate(r, vel, earth.Mu, 900);
                var hb = new TransferBodies { MuParent = earth.Mu };
                ReturnArrival coast = ReturnTransfer.FromParentState(hb, rc, vc, now + 900);
                Log.Info(Inv($"HLS trip {_phase}: coasting to perigee {(coast.Hit ? (coast.PeriRadius - earthR) / 1000 : double.NaN):0.0} km in {coast.TimePeri - now:0} s"));
                ReturnPlan c = ReturnTransfer.Correct(hb, rc, vc, now + 900, earthR + Cfg.HlsHomeKm * 1000);
                if (!c.Ok) { Stop("no correction: " + c.Message); return; }
                _homePeri = c.Arrival.TimePeri;
                bool periOk = coast.Hit && coast.PeriRadius - earthR > MinPerigeeKm * 1000;
                if (c.DeltaV.Length < 0.5 || (c.DeltaV.Length < MinCorrection && periOk)) { Say(Inv($"{_phase}: only {c.DeltaV.Length:0.00} m/s, not needed")); Next(v); return; }
                SetBurn(v, now + 900, c.DeltaV, Inv($"perigee {(c.Arrival.PeriRadius - earthR) / 1000:0} km"));
                break;
            }
            case Phase.Eoi:
            {
                var earth = v.Orbit.Parent;
                double dt = OrbitMath.TimeToPeriapsis(r, vel, earth.Mu);
                var (r1, v1) = OrbitMath.Propagate(r, vel, earth.Mu, dt);
                SetBurn(v, now + dt, OrbitMath.CircularizeDv(r1, v1, earth.Mu), Inv($"into the orbit at {(r1.Length - earth.MeanRadius) / 1000:0} km"));
                break;
            }
            case Phase.Lower:
            {
                var el = OrbitMath.Elements(r, vel, moon.Mu);
                if (!el.IsBound) { Stop("not captured"); return; }
                double dt = OrbitMath.TimeToPeriapsis(r, vel, moon.Mu);
                var (r1, v1) = OrbitMath.Propagate(r, vel, moon.Mu, dt);
                Log.Info(Inv($"HLS trip: captured, {(el.PeriapsisRadius - moon.MeanRadius) / 1000:0.0} x {(el.SemiMajorAxis * (1 + el.Eccentricity) - moon.MeanRadius) / 1000:0.0} km"));
                SetBurn(v, now + dt, OrbitMath.CircularizeDv(r1, v1, moon.Mu), "the low orbit");
                break;
            }
            case Phase.Plane:
            {
                if (v.Orbit.Parent != (IParentBody)moon) { Stop("not round the Moon"); return; }
                Vec3 site = KsaBridge.SiteFromLatLon(moon, Cfg.HlsSiteLat, Cfg.HlsSiteLon).Normalized(), n = Vec3.Cross(r, vel).Normalized();
                double off = System.Math.Asin(MathUtil.Clamp(Vec3.Dot(n, site), -1, 1)), deg = System.Math.Abs(off) * 180 / System.Math.PI;
                if (deg < PlaneTolDeg || _planeBurns >= 3) { Say(Inv($"the orbit passes {deg * System.Math.PI / 180 * moon.MeanRadius / 1000:0.0} km from the site")); EnterDeorbit(v); return; }
                // turned about the line a quarter of an orbit from the site: there the whole of it goes into the plane
                Vec3 over = (site - n * Vec3.Dot(n, site)).Normalized(), ur = r.Normalized(), fwd = Vec3.Cross(n, ur), side = Vec3.Cross(n, over);
                double period = 2 * System.Math.PI * System.Math.Sqrt(System.Math.Pow(OrbitMath.Elements(r, vel, moon.Mu).SemiMajorAxis, 3) / moon.Mu), best = double.PositiveInfinity;
                foreach (Vec3 b in new[] { side, side * -1 })
                {
                    double th = System.Math.Atan2(Vec3.Dot(fwd, b), Vec3.Dot(ur, b));
                    if (th < 0) th += 2 * System.Math.PI;
                    double w = th / (2 * System.Math.PI) * period;
                    while (w < 600) w += period;
                    best = System.Math.Min(best, w);
                }
                var (rb, vb) = OrbitMath.Propagate(r, vel, moon.Mu, best);
                Vec3 a1 = vb.RotateAbout(rb.Normalized(), off), a2 = vb.RotateAbout(rb.Normalized(), -off);
                double Miss(Vec3 w) => System.Math.Abs(Vec3.Dot(Vec3.Cross(rb, w).Normalized(), site));
                Vec3 to = Miss(a1) < Miss(a2) ? a1 : a2;
                _planeBurns++;
                SetBurn(v, now + best, to - vb, Inv($"the orbit over the site: {deg:0.00} deg off, {deg * System.Math.PI / 180 * moon.MeanRadius / 1000:0} km to one side"));
                break;
            }
        }
    }

    /// <summary>
    /// Our own warp, not KSA's AutoWarpTo (it runs up to the top speed; 1st flight 11-03: the pilot saw it at the maximum and no
    /// poll came). The speed follows the time left, so it slows down by itself and lands on
    /// x1 at the target. The pilot may take the keys; the speed is then only capped so that the target is not overrun.
    /// </summary>
    private static void WarpTowards(double now, double target, string what)
    {
        double left = target - now;
        // as fast as it can stop on time (user 11-03 "demasiado lento ... warps perfectos al maximo"): 1 s of screen per e-fold
        double want = MathUtil.Clamp(left, 1, AutoWarpMax);
        double cap = MathUtil.Clamp(left * 2, 1, MaxWarp);   // pilot on the keys: only what would overrun the target
        WarpPilot.Apply(want, cap);
        _status = Inv($"{_phase}: {KittenJeb.Util.Dur.Of(left)} to {what}, warp x{Universe.GetSimulationSpeed():0}");
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _lastLog >= 5) { _lastLog = wall; Log.Info("HLS trip: " + _status); }
    }

    private static void EndWarp()
    {
        WarpPilot.Reset();
        if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
    }

    private static void Coast(Vehicle v, double now)
    {
        if (now >= _coastUntil)
        {
            EndWarp();
            _sub = Sub.Prepare;
            return;
        }
        WarpTowards(now, _coastUntil, "coast");
    }

    private static void ToPoll(Vehicle v, double now)
    {
        double half = HalfBurn(v, _dv.Length);
        bool asks = _phase is Phase.Tli or Phase.Tei;
        double openAt = _burnT - half - (asks ? PollLead : AutoLead);
        if (now < openAt)
        {
            WarpTowards(now, openAt, asks ? "the poll" : "the " + _phase + " burn");
            return;
        }
        EndWarp();
        if (!asks) { Accepted(v); return; }
        HlsPoll.Ask($"{Name(_phase)}", _detail, _burnT - half - AnswerMargin);
        _sub = Sub.Polling;
        Log.Info("HLS trip: poll open for " + _phase);
    }

    private static string Name(Phase p) => p switch
    {
        Phase.Tli => "BURN TO THE MOON",
        Phase.Mcc1 or Phase.Mcc2 => "MID-COURSE CORRECTION",
        Phase.Loi => "LUNAR ORBIT CAPTURE",
        Phase.Lower => "LOW LUNAR ORBIT",
        Phase.Plane => "ORBIT OVER THE SITE",
        Phase.Tei => "BURN TO THE EARTH",
        _ => p.ToString(),
    };

    private static void Polling(Vehicle v, double now)
    {
        // x1 while it is open: at the keys x120 the 3 minutes to answer were gone in 1.6 s (11-03 09:05)
        if (HlsPoll.Open && Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
        if (!HlsPoll.Open)
        {
            if (HlsPoll.Result == HlsPoll.Answer.Accepted) Accepted(v);
            else Refused(v, "aborted by the pilot", now);
            return;
        }
        if (now >= HlsPoll.Deadline)
        {
            HlsPoll.Close();
            Refused(v, "no answer in time", now);
            return;
        }
        double half = HalfBurn(v, _dv.Length);
        double prop = v.PropellantMass, mass = v.TotalMass;
        double have = VacExhaust * System.Math.Log(mass / System.Math.Max(mass - prop, 1));
        int vac = 0;
        foreach (EngineController c in v.Parts.Modules.Get<EngineController>())
        {
            string id = (c.TemplateId ?? "").ToUpperInvariant();
            if (id.Contains("_VAC")) vac++;
        }
        var items = HlsPoll.Items;
        items.Clear();
        items.Add(("Propellant", Inv($"{prop / 1000:0} t = {have:0} m/s, burn {_dv.Length:0.0} m/s"), have > _dv.Length * 1.02));
        items.Add(("Vacuum Raptors", $"{vac} of 3", vac >= 3));
        items.Add(("Solar arrays", HlsSolar.Stowed(v) ? "stowed" : "OUT", HlsSolar.Stowed(v)));
        items.Add(("Elevator", HlsElevator.Stowed(v) ? "stowed" : "OUT", HlsElevator.Stowed(v)));
        items.Add(("Maneuver node", Inv($"ignition in {_burnT - half - now:0} s ({2 * half:0} s long)"), v.FlightComputer.Burn != null));
        items.Add(("Autopilot", Autopilots.For(v).DriverKind == DriverKind.None ? "free" : Autopilots.For(v).DriverKind.ToString(), Autopilots.For(v).DriverKind == DriverKind.None));
    }

    private static void Accepted(Vehicle v)
    {
        // armed only here: an armed Raptor can fire by itself (11-02). Whatever the pilot chose stands (user 11-03: "se tiene
        // que adaptar"): armed now, or left armed at the end of the last burn; only with nothing chosen the 3 vacuum ones.
        ArmEngines(v);
        var ap = Autopilots.For(v);
        ap.Staging.Armed = false;
        if (!ap.Engage(DriverKind.Maneuver))
        {
            KsaBridge.ShutdownEngines(v);
            Stop("the maneuver autopilot refused: " + ap.Maneuver.Status);
            return;
        }
        _sub = Sub.Burning;
        WarpPilot.Reset();
        Say($"{_phase}: GO, burning at the node");
    }

    private static void Refused(Vehicle v, string why, double now)
    {
        ManeuverModule.ClearNodes(v);
        KsaBridge.ShutdownEngines(v);
        Say($"{_phase}: {why}");
        switch (_phase)
        {
            case Phase.Tli:   // the next opportunity, and asked again
            case Phase.Tei:
                _earliest = _burnT + 600;
                _sub = Sub.Prepare;
                break;
            case Phase.Mcc1:
            case Phase.Mcc2:  // the same correction an hour later, from where it is by then
                _coastUntil = now + 3600;
                WarpPilot.Reset();
                _sub = Sub.Coast;
                break;
            case Phase.Lower: // the next low point
                _coastUntil = now + 60;
                WarpPilot.Reset();
                _sub = Sub.Coast;
                break;
            default:          // no second chance for a capture: the ship flies by
                Stop("capture aborted: flying past the Moon");
                break;
        }
    }

    private static void ArmEngines(Vehicle v)
    {
        var span = v.Parts.Modules.Get<EngineController>();
        bool chosen = false;
        for (int i = 0; i < span.Length; i++) if (!HlsRing.IsRing(span[i]) && span[i].IsActive) chosen = true;
        if (chosen) return;
        if (_engineSet != null && _engineSet.Length == span.Length)
        {
            for (int i = 0; i < span.Length; i++) if (_engineSet[i]) { span[i].SetIsActive(v, true); chosen = true; }
            if (chosen) return;
        }
        KsaBridge.SetVacuumEngines(v, true);   // the 10 % of the SL cost 25 t on the TLI (11-03 16:11, 673.8 t against 648.5 t): vacuum ones only (user 11-03)
    }

    private static void Burning(Vehicle v)
    {
        var ap = Autopilots.For(v);
        if (ap.DriverKind == DriverKind.Maneuver)
        {
            // burns up to x30 (user 11-03; 09:07: at the keys x120 the burn gave 0.37 m/s2 of 11.6), less as the end nears so that
            // the cut-off still lands; waiting for the ignition, the same; turning, x1. The pilot may lower it.
            var ml = ap.Maneuver.Logic;
            double want = ml.State switch
            {
                Core.Guidance.ManeuverState.Burning => MathUtil.Clamp(ml.BurnTimeEstimate / 4, 1, BurnWarpMax),
                Core.Guidance.ManeuverState.Waiting => MathUtil.Clamp(ml.WarpFor / 2, 1, BurnWarpMax),        // to the turn, then to the ignition: both as the burn itself has them
                _ => 1,
            };
            WarpPilot.Apply(want, want);
            double wl = Environment.TickCount64 / 1000.0;
            if (wl - _lastLog >= 5)
            {
                _lastLog = wl;
                Log.Info(Inv($"HLS trip: {_phase} {ml.State} warp x{Universe.GetSimulationSpeed():0}, {ml.BurnTimeEstimate:0} s left, propellant {v.PropellantMass / 1000:0.0} t"));
            }
            return;
        }
        WarpPilot.Reset();
        HlsRing.ReleaseCap(v);
        if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
        var engines = v.Parts.Modules.Get<EngineController>();
        var set = new bool[engines.Length];
        bool anySet = false;
        for (int i = 0; i < engines.Length; i++) if (!HlsRing.IsRing(engines[i]) && engines[i].IsActive) { set[i] = true; anySet = true; }
        if (anySet) _engineSet = set;
        KsaBridge.ShutdownEngines(v);
        var (r, vel) = State(v);
        Log.Info(Inv($"HLS trip: {_phase} burn over, propellant {v.PropellantMass / 1000:0.0} t, |r| {r.Length / 1000:0} km, |v| {vel.Length:0} m/s"));
        Next(v);
    }

    /// <summary>The way home starts on the ground: any HLS standing on the Moon.</summary>
    public static string StartLiftoff(Vehicle v)
    {
        if (Active && _phase != Phase.Surface) return "already flying";
        if (!StarshipControl.IsHls(v)) return "only the HLS";
        if (!KsaBridge.OnGround(v)) return "only from the ground";
        if (Moon() == null || v.Orbit.Parent != Moon()) return "only on the Moon";
        _v = v;
        _phase = Phase.Liftoff;
        _sub = Sub.Liftoff;
        _engineSet = null;
        _asked = false;
        _liftoffGo = false;
        WarpPilot.Reset();
        if (!HlsSolar.Stowed(v)) HlsSolar.Retract(v, "liftoff requested");
        Say("liftoff: solar arrays in, then GO / NO-GO");
        return "";
    }

    private static void Liftoff(Vehicle v, double now)
    {
        var ap = Autopilots.For(v);
        if (_liftoffGo)
        {
            if (ap.DriverKind == DriverKind.HlsAscent)
            {
                // the climb up to x30 once clear of the ground, like every burn; the pilot may lower it
                double t = ap.HlsAscent.TimeLeft;
                double want = double.IsFinite(t) && ap.HlsAscent.HeightOverGround > 500 ? MathUtil.Clamp(t / 4, 1, BurnWarpMax) : 1;
                WarpPilot.Apply(want, want);
                return;
            }
            if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
            KsaBridge.ShutdownEngines(v);
            HlsRing.SetAllowed(v, false);
            _engineSet = null;
            _phase = Phase.Trim;
            _sub = Sub.Prepare;
            Say("liftoff over: " + ap.HlsAscent.Status);
            return;
        }
        if (HlsPoll.Open)
        {
            if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
            var items = HlsPoll.Items;
            items.Clear();
            double prop = v.PropellantMass, mass = v.TotalMass;
            double have = 466 * 9.80665 * System.Math.Log(mass / System.Math.Max(mass - prop, 1));
            items.Add(("Propellant", Inv($"{prop / 1000:0} t = {have:0} m/s, ascent about 1900 m/s"), have > 2100));
            items.Add(("Solar arrays", HlsSolar.Stowed(v) ? "stowed" : "coming in", HlsSolar.Stowed(v)));
            items.Add(("Elevator", HlsElevator.Stowed(v) ? "stowed" : "OUT", HlsElevator.Stowed(v)));
            items.Add(("On the ground", KsaBridge.OnGround(v) ? "yes" : "NO", KsaBridge.OnGround(v)));
            items.Add(("Autopilot", ap.DriverKind == DriverKind.None ? "free" : ap.DriverKind.ToString(), ap.DriverKind == DriverKind.None));
            return;
        }
        if (_asked)
        {
            _asked = false;
            if (HlsPoll.Result != HlsPoll.Answer.Accepted)
            {
                _phase = Phase.Surface;
                _sub = Sub.Surface;
                Say("liftoff aborted by the pilot");
                return;
            }
            // the plane: through here and towards the way out of the Moon, backwards along its orbit
            IParentBody moon = Moon()!;
            IOrbiter mo = (IOrbiter)moon;
            var (_, _, back) = HomeWorld(v);
            Vec3 outDir = back(-KsaBridge.V(mo.GetVelocityCci())).Normalized();
            Vec3 up = KsaBridge.V(v.Orbit.StateVectors.PositionCci).Normalized();
            ap.HlsAscent.PlaneNormal = Vec3.Cross(up, outDir).Normalized();
            if (!ap.Engage(DriverKind.HlsAscent)) { Stop("the ascent refused: " + ap.HlsAscent.Status); return; }
            ap.Staging.Armed = false;
            SatelliteControl.Lights(v, true);
            _liftoffGo = true;
            Say("liftoff: GO");
            return;
        }
        HlsPoll.Ask("LIFTOFF", "Ring to 50 m, then 3 SL and 3 VAC to the low orbit", now + 86400);
        _asked = true;
        Log.Info("HLS trip: poll open for Liftoff");
    }

    /// <summary>The way home in the Earth axes: the solver's world, and the Moon's CCI axes to the Earth's and back.</summary>
    private static (TransferBodies b, Func<Vec3, Vec3> toEarth, Func<Vec3, Vec3> back) HomeWorld(Vehicle v)
    {
        IParentBody moon = Moon()!;
        IOrbiter mo = (IOrbiter)moon;
        var earth = mo.Parent;
        doubleQuat moonToCce = moon.GetCce2Cci().Inverse(), cceToEarth = earth.GetCce2Cci();
        doubleQuat earthToCce = cceToEarth.Inverse(), cceToMoon = moon.GetCce2Cci();
        var b = new TransferBodies
        {
            MuParent = earth.Mu,
            MuBody = moon.Mu,
            Soi = mo.SphereOfInfluence,
            Body = t =>
            {
                var ut = new UniverseTime(t);
                return (KsaBridge.V(mo.GetPositionCci(ut)), KsaBridge.V(mo.GetVelocityCci(ut)));
            },
        };
        return (b, x => KsaBridge.V(KsaBridge.D(x).Transform(moonToCce).Transform(cceToEarth)),
                   x => KsaBridge.V(KsaBridge.D(x).Transform(earthToCce).Transform(cceToMoon)));
    }

    /// <summary>LunarBrake asks this at its ignition: only the trip's own deorbit waits for the poll.</summary>
    public static bool BrakeAllowed => _phase != Phase.Deorbit || _sub != Sub.Deorbit || _brakeGo;

    /// <summary>
    /// LAND from the low orbit: it waits for its ignition by itself, flies the brake, the 2 SL down to 50 m and the ring. Here the
    /// wait is warped, the poll opens 4 minutes before the ignition, and ABORT (or no answer) waits for the next pass.
    /// </summary>
    private static void Deorbit(Vehicle v, double now)
    {
        var ap = Autopilots.For(v);
        if (!_landEngaged)
        {
            // (12-16: the arrays were still out, LAND refused and the trip stopped there: no poll until the pilot had pressed the button again and again)
            if (!HlsSolar.Stowed(v))
            {
                HlsSolar.Retract(v, "the landing");
                _status = "Deorbit: solar arrays coming in, then the poll";
                WarpPilot.Apply(10, 30);
                return;
            }
            _landEngaged = true;
            ap.Landing.TargetMode = LandingTargetMode.Coordinates;
            ap.Landing.TargetLat = Cfg.HlsSiteLat;
            ap.Landing.TargetLon = Cfg.HlsSiteLon;
            if (!ap.Engage(DriverKind.Landing)) { Stop("LAND refused: " + ap.Landing.Status); return; }
            SatelliteControl.Lights(v, true);
            Say(Inv($"LAND engaged, site {Cfg.HlsSiteLat:0.000} {Cfg.HlsSiteLon:0.000}"));
            return;
        }
        if (_brakeGo)
        {
            if (ap.DriverKind != DriverKind.Landing)
            {
                _phase = Phase.Surface;
                _sub = Sub.Surface;
                Say("landing over: " + ap.Landing.Status);
                return;
            }
            // gone past without the brake: the GO was for that pass only (12-16: it waited on at x30 with the GO given, 104 km to one side of the site)
            if (ap.Landing.HlsBrakeState == 1 && ap.Landing.HlsBrakePassed)
            {
                _brakeGo = false;
                _landEngaged = false;
                ap.Disengage("the site went by without the braking burn");
                _phase = Phase.Plane;
                _sub = Sub.Prepare;
                _planeBurns = 0;
                WarpPilot.Reset();
                Say(Inv($"NO LANDING this pass: the site went by {ap.Landing.HlsBrakeMissKm:0} km to one side. Orbit checked, then asked again"));
                UI.MainWindow.Notify(_status);
                return;
            }
            BrakeWarp(ap, now);
            return;
        }
        if (ap.DriverKind != DriverKind.Landing) { Stop("LAND was disengaged - LAND AT THE SITE on the screens to go again"); return; }
        int state = ap.Landing.HlsBrakeState;
        if (state == 3) { _brakeGo = true; return; }
        if (state != 1) return;
        double brakeIn = ap.Landing.HlsBrakeIn;
        if (HlsPoll.Open)
        {
            if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false);
            if (now >= HlsPoll.Deadline) { HlsPoll.Close(); _asked = false; _skipPass = true; Say("Deorbit: no answer in time, next pass"); return; }
            DeorbitItems(v, brakeIn);
            return;
        }
        if (_asked)
        {
            _asked = false;
            if (HlsPoll.Result == HlsPoll.Answer.Accepted) { _brakeGo = true; WarpPilot.Reset(); Say("Deorbit: GO"); return; }
            _skipPass = true;
            Say("Deorbit: aborted by the pilot - no burn; asked again next pass (STOP THE TRIP to stay in orbit)");
            return;
        }
        if (_skipPass)
        {
            if (double.IsFinite(brakeIn) && brakeIn > 600) _skipPass = false;
            return;
        }
        if (!double.IsFinite(brakeIn) || brakeIn > PollLead)
        {
            double left = double.IsFinite(brakeIn) && brakeIn < 1e5 ? brakeIn - PollLead : 600;
            WarpTowards(now, now + left, "the deorbit poll");
            return;
        }
        EndWarp();
        HlsPoll.Ask("DEORBIT", "3 VAC + 2 SL at 10 %, then 2 SL to 50 m and the ring", now + brakeIn - AnswerMargin);
        _asked = true;
        Log.Info("HLS trip: poll open for Deorbit");
    }

    private static void DeorbitItems(Vehicle v, double brakeIn)
    {
        const double needed = 1900;
        double prop = v.PropellantMass, mass = v.TotalMass;
        double have = 558 * 9.80665 * System.Math.Log(mass / System.Math.Max(mass - prop, 1));
        int vac = 0, sl = 0;
        foreach (EngineController c in v.Parts.Modules.Get<EngineController>())
        {
            if (HlsRing.IsRing(c)) continue;
            if ((c.TemplateId ?? "").ToUpperInvariant().Contains("_VAC")) vac++; else sl++;
        }
        var items = HlsPoll.Items;
        items.Clear();
        items.Add(("Propellant", Inv($"{prop / 1000:0} t = {have:0} m/s, descent about {needed:0} m/s"), have > needed * 1.1));
        items.Add(("Raptors", $"{vac} VAC, {sl} SL", vac >= 3 && sl >= 2));
        items.Add(("Solar arrays", HlsSolar.Stowed(v) ? "stowed" : "OUT", HlsSolar.Stowed(v)));
        items.Add(("Elevator", HlsElevator.Stowed(v) ? "stowed" : "OUT", HlsElevator.Stowed(v)));
        items.Add(("Landing site", Inv($"{Cfg.HlsSiteLat:0.000} {Cfg.HlsSiteLon:0.000}"), true));
        items.Add(("Ignition", Inv($"in {brakeIn:0} s"), brakeIn > 0));
    }

    /// <summary>Waiting for the ignition, and the brake while it is fast: up to x30, the pilot may lower it. LAND caps the rest.</summary>
    private static void BrakeWarp(VehicleAutopilot ap, double now)
    {
        int st = ap.Landing.HlsBrakeState;
        if (st == 3) return;
        double want = st == 1
            ? MathUtil.Clamp(ap.Landing.HlsBrakeIn / 4, 1, BurnWarpMax)
            : ap.Landing.HlsBrakeSpeed > 300 ? BurnWarpMax : 1;
        WarpPilot.Apply(want, want);
    }

    /// <summary>The next phase, with its wait.</summary>
    private static void Next(Vehicle v)
    {
        double now = KsaBridge.Now;
        WarpPilot.Reset();
        switch (_phase)
        {
            case Phase.Tli:
                _phase = Phase.Mcc1;
                _coastUntil = now + 2 * 3600;   // well clear of the Earth: what the finite burn left
                _sub = Sub.Coast;
                break;
            case Phase.Mcc1:
                _phase = Phase.Mcc2;
                _coastUntil = System.Math.Max(now + 600, _wantPeri - 24 * 3600);
                _sub = Sub.Coast;
                break;
            case Phase.Mcc2:
                _phase = Phase.Arrival;
                _sub = Sub.Prepare;
                break;
            case Phase.Loi:
                _phase = Phase.Lower;
                _sub = Sub.Prepare;
                break;
            case Phase.Trim:
                _phase = Phase.Tei;
                _earliest = 0;
                _sub = Sub.Prepare;
                break;
            case Phase.Tei:
                _phase = Phase.Hcc1;
                _coastUntil = _homeExit + 600;     // out of the Moon's sphere: what the burn left
                _sub = Sub.Coast;
                break;
            case Phase.Hcc1:
                _phase = Phase.Hcc2;
                _coastUntil = System.Math.Max(now + 600, _homePeri - 12 * 3600);
                _sub = Sub.Coast;
                break;
            case Phase.Hcc2:
                _phase = Phase.Eoi;
                _sub = Sub.Prepare;
                break;
            case Phase.Eoi:
            {
                _phase = Phase.Done;
                var earth = v.Orbit.Parent;
                var home = OrbitMath.Elements(State(v).r, State(v).v, earth.Mu);
                Say(Inv($"in Earth orbit, {(home.PeriapsisRadius - earth.MeanRadius) / 1000:0.0} x {(home.SemiMajorAxis * (1 + home.Eccentricity) - earth.MeanRadius) / 1000:0.0} km, propellant {v.PropellantMass / 1000:0.0} t"));
                break;
            }
            case Phase.Lower:
                _phase = Phase.Plane;
                _sub = Sub.Prepare;
                _planeBurns = 0;
                var el = OrbitMath.Elements(State(v).r, State(v).v, Moon()!.Mu);
                Say(Inv($"in lunar orbit, {(el.PeriapsisRadius - Moon()!.MeanRadius) / 1000:0.0} x {(el.SemiMajorAxis * (1 + el.Eccentricity) - Moon()!.MeanRadius) / 1000:0.0} km; going for the site"));
                break;
            case Phase.Plane:              // measured again: what the burn left
                _sub = Sub.Prepare;
                break;
        }
    }

    private static void EnterDeorbit(Vehicle v)
    {
        _phase = Phase.Deorbit;
        _sub = Sub.Deorbit;
        _brakeGo = _landEngaged = _asked = _skipPass = false;
        WarpPilot.Reset();
    }
}
