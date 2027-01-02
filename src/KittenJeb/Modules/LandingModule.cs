using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Game;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Modules;

internal enum LandingTargetMode
{
    /// <summary>Where the vehicle (or its parent rocket) lifted off: return-to-launch-site.</summary>
    LaunchSite,

    /// <summary>A latitude/longitude typed in or picked by the pilot.</summary>
    Coordinates,

    /// <summary>The point the current trajectory hits the ground (frozen when LAND is pressed).</summary>
    PredictedImpact,

    /// <summary>Next to the selected target (landing pad vessel, another lander...).</summary>
    TargetVessel,

    /// <summary>Straight below the vehicle now.</summary>
    BelowVehicle,
}

/// <summary>Remembers where vehicles were last sitting on the ground (for return-to-launch-site).</summary>
internal static class LaunchSites
{
    internal sealed class Site
    {
        public IParentBody Body = null!;
        public double Lat;
        public double Lon;
    }

    private static readonly ConditionalWeakTable<Vehicle, Site> Sites = new();
    private static double _lastUpdate = double.NegativeInfinity;

    public static void Record(Vehicle v)
    {
        var body = v.Orbit.Parent;
        var (lat, lon) = KsaBridge.LatLonOf(body, KsaBridge.V(v.Orbit.StateVectors.PositionCci));
        Set(v, body, lat, lon);
    }

    public static void Set(Vehicle v, IParentBody body, double lat, double lon)
    {
        var site = Sites.GetOrCreateValue(v);
        site.Body = body;
        site.Lat = lat;
        site.Lon = lon;
        foreach (KSA.Part p in v.Parts.Parts) if (IsCore(p)) ByCore.AddOrUpdate(p, site);
    }

    // docked to a depot the ship is no vehicle of its own, and free again it is a new one: its site is kept with its hull too
    private static readonly ConditionalWeakTable<KSA.Part, Site> ByCore = new();
    private static bool IsCore(KSA.Part p) => p.Template.Id.StartsWith("KJV3_SHIP_CORE", System.StringComparison.Ordinal) || p.Template.Id.StartsWith("KJV3_BOOSTER_CORE", System.StringComparison.Ordinal);

    /// <summary>Called for the controlled vehicle: record its position while it sits on the ground.</summary>
    public static void UpdateIfLanded(Vehicle v)
    {
        double now = KsaBridge.Now;
        if (now - _lastUpdate < 1.0 && now >= _lastUpdate) return;
        _lastUpdate = now;
        try
        {
            if (KsaBridge.OnGround(v) && v.GetSurfaceSpeed() < 1.0) Record(v);
        }
        catch { }
    }

    public static bool TryGet(Vehicle v, out Site? site)
    {
        if (Sites.TryGetValue(v, out site)) return true;
        try { foreach (KSA.Part p in v.Parts.Parts) if (IsCore(p) && ByCore.TryGetValue(p, out site)) return true; }
        catch { }
        site = null;
        return false;
    }

    public static void Inherit(Vehicle from, Vehicle to)
    {
        if (Sites.TryGetValue(from, out var s))
        {
            var copy = Sites.GetOrCreateValue(to);
            copy.Body = s.Body;
            copy.Lat = s.Lat;
            copy.Lon = s.Lon;
        }
    }
}

internal sealed partial class LandingModule : AutopilotModule
{
    public LandingModule(VehicleAutopilot owner) : base(owner)
    {
        Guidance = new LandingGuidance(Config.Current.Landing);
    }

    public override DriverKind Kind => DriverKind.Landing;

    public override bool RestoreAttitudeOnRelease =>
        Guidance.Phase is not (LandingPhase.Landed or LandingPhase.Touchdown);

    public LandingGuidance Guidance { get; }

    public LandingTargetMode TargetMode { get; set; } = LandingTargetMode.LaunchSite;
    public double TargetLat;
    public double TargetLon;
    public string TargetDescription { get; private set; } = "";

    /// <summary>
    /// Armed on a rocket: when a stage with engines separates, that stage automatically flies LAND
    /// back to this module's target (launch site by default).
    /// </summary>
    public bool RecoverBoosterOnSeparation { get; set; }
    /// <summary>The pilot unticked the recovery on this vehicle: the default (RecoverBoosterByDefault) no longer applies.</summary>
    public bool RecoverOptOut { get; set; }
    /// <summary>What the recovery checkbox shows and what a separation does: the pilot's choice, or the default on a Starship stack.</summary>
    public bool RecoverArmed(Vehicle v, Vehicle? splitFrom = null) => RecoverBoosterOnSeparation || (!RecoverOptOut && Config.Current.Starship.RecoverBoosterByDefault && StarshipControl.HasBoosterBelow(v, splitFrom));
    public void SetRecover(bool on) { RecoverBoosterOnSeparation = on; RecoverOptOut = !on; }

    /// <summary>Seconds after separation before the recovered booster starts its guidance.</summary>
    public double SeparationDelay { get; set; } = 3.0;

    /// <summary>Scheduled engagement time (sim seconds), NaN when nothing is pending.</summary>
    public double PendingEngageAt = double.NaN;

    private Telemetry? _telemetry;
    private double _landedAt = double.NaN;
    private bool _legsDeployed;
    private bool _hls, _ringOn;
    private bool _hlsFineSite, _hlsSettled, _hlsHolding, _hlsOnPad;
    private double _hlsRcsTime;
    private double _hlsContactAt = double.NaN, _hlsStableSince = double.NaN;
    private IParentBody? _body;

    // Impact preview (shown in the UI while not landing).
    private readonly TrajectoryPredictor _previewPredictor = new() { MaxTime = 3 * 3600 };
    private double _previewTime = double.NegativeInfinity;
    public ImpactPrediction Preview;
    public bool PreviewValid;

    public bool ResolveTarget(in VehicleState s, out string error)
    {
        IParentBody body = Vehicle.Orbit.Parent;
        _body = body;
        error = "";
        switch (TargetMode)
        {
            case LandingTargetMode.LaunchSite:
                if (!LaunchSites.TryGet(Vehicle, out var site) || site == null)
                {
                    error = "No launch site recorded for this vehicle";
                    return false;
                }
                if (site.Body != body)
                {
                    error = "Launch site is on another body";
                    return false;
                }
                TargetLat = site.Lat;
                TargetLon = site.Lon;
                TargetDescription = "launch site";
                return true;
            case LandingTargetMode.Coordinates:
                TargetDescription = "coordinates";
                return true;
            case LandingTargetMode.PredictedImpact:
            {
                var planet = KsaBridge.Planet(body);
                var p = _previewPredictor.Predict(planet, s.Position, s.Velocity, Guidance.BallisticCoefficient);
                if (!p.Hit)
                {
                    error = "Trajectory does not hit the ground: pick a site (coordinates / launch site)";
                    return false;
                }
                (TargetLat, TargetLon) = KsaBridge.LatLonOf(body, p.PositionEpoch);
                TargetDescription = "predicted impact point";
                return true;
            }
            case LandingTargetMode.TargetVessel:
            {
                IOrbiter? t = Vehicle.Target;
                if (t == null || t.Parent != body)
                {
                    error = "Select a target on this body";
                    return false;
                }
                (TargetLat, TargetLon) = KsaBridge.LatLonOf(body, KsaBridge.V(t.GetPositionCci()));
                TargetDescription = "target vessel";
                return true;
            }
            case LandingTargetMode.BelowVehicle:
                (TargetLat, TargetLon) = KsaBridge.LatLonOf(body, s.Position);
                TargetDescription = "below vehicle";
                return true;
        }
        return false;
    }

    /// <summary>
    /// HLS on the Moon: a prepared pad near the target (lunar base) is landed on as it is; otherwise the landing ZONE
    /// detector: the centre within radius (m) whose whole circle of zoneR (m) is flat under the legs (HlsSite.FindZone).
    /// A flat point alone was not enough: it touched down 25 m off it (10-26). On a slope two legs could not reach the
    /// ground, it stood on the other two, slid downhill and tipped over (user 10-25). Moves the target there.
    /// </summary>
    private void HlsPickFlatSite(double radius, double zoneR, double cell)
    {
        try
        {
            IParentBody body = _body ?? Vehicle.Orbit.Parent;
            var sc = Config.Current.Starship;
            string bodyId = (body as Celestial)?.Id ?? "";
            Vec3 tgt = Geo.DirectionFromLatLon(TargetLat, TargetLon) * body.MeanRadius;
            // the NEAREST pad within reach (11-12: the first in the list was taken - asked for PAD 1, it landed on PAD 2 108 m away)
            HlsPad? best = null;
            double bestD = double.MaxValue;
            foreach (var cand in sc.HlsLandingPads)
            {
                if (cand.Body != bodyId) continue;
                double dc = (Geo.DirectionFromLatLon(cand.Lat, cand.Lon) * body.MeanRadius - tgt).Length;
                if (dc <= sc.HlsPadCapture && dc < bestD) { best = cand; bestD = dc; }
            }
            if (best is HlsPad pad)
            {
                double dPad = bestD;
                TargetLat = pad.Lat;
                TargetLon = pad.Lon;
                _hlsOnPad = true;
                Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': HLS landing on pad '{pad.Name}' ({dPad:0} m from the target), no hazard search"));
                return;
            }
            if (_hlsOnPad) return;
            var here = HlsSite.Judge(body, TargetLat, TargetLon);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var z = HlsSite.FindZone(body, TargetLat, TargetLon, radius, zoneR, cell, sc.HlsSafeSlope, sc.HlsSafeRough);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': HLS landing zone within {radius:0} m ({z.Kind}, safe <= {sc.HlsSafeSlope:0.#} deg / {sc.HlsSafeRough:0.##} m): centre {z.Dist:0} m away, slope {z.Slope:0.0} deg, roughness {z.Rough:0.00} m; whole {zoneR:0} m zone <= {z.ZoneSlope:0.0} deg, {z.ZoneRough:0.00} m (target was {here.slope:0.0} deg, {here.rough:0.00} m; {ms:0} ms)"));
            TargetLat = z.Lat;
            TargetLon = z.Lon;
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS flat site: {ex.Message}");
        }
    }

    /// <summary>
    /// HLS on the Moon, the last metres: a finer flat-site search at the gate; steady before contact (hover on the ring
    /// while it still drifts sideways); after contact upright on the ring at 60 % of its weight until all the legs stand
    /// on the ground, only then the engines off (user 10-25: "estabiliza primero", "mantenla estabilizada").
    /// </summary>
    /// <summary>HLS on the Moon: 4 deg leans (0.11 m/s2 sideways in lunar gravity) left it 58 m off its zone, unable to
    /// come back in the hover time (Malapert 10-28) - 10 deg in the terminal phase while high, 4 deg near the ring's
    /// handover and in every other phase (the burn's end swung at 10).</summary>
    // ---- HLS braking from a low lunar orbit (user 10-28: from 20 km LAND coasted round "already low", then fired a
    // "best effort" burn 27 km past the site - the landing burn's solver is flat-ground, constant-g and tilt-limited to
    // 8 deg, it cannot take 1.7 km/s of orbital speed off). Apollo-like: ignite where the braking distance at ~75 % of the
    // thrust equals the range to the site, brake along the track (the decel that stops over the site), null the
    // cross-track, hold a height profile from the orbit down to LbEndHeight over the site's ground (curvature counted:
    // up = g - v^2/r); nearly stopped over the site, hand over to the landing guidance (a drop from ~3 km, tested).
    private int _lbState;                    // 0 not decided, 1 waiting in orbit, 2 braking, 3 done / not used
    private double _lbRange0, _lbH0, _lbLog = double.NegativeInfinity, _lbStart;
    private const double LbEndHeight = 3000, LbPlanAccel = 0.75, LbHandoverSpeed = 12;

    /// <summary>The HLS lunar braking: 0 not decided, 1 waiting in orbit, 2 braking, 3 done / not used; and while waiting,
    /// the seconds to its ignition (LegTest film=1 warps and cuts its cameras by them).</summary>
    public int HlsBrakeState => _lbState;
    public double HlsBrakeIn { get; private set; } = double.NaN;

    /// <summary>While it waits for the brake: the site is behind, and by how much it was missed sideways.</summary>
    public bool HlsBrakePassed { get; private set; }
    public double HlsBrakeMissKm { get; private set; }
    public double HlsBrakeSpeed { get; private set; } = double.NaN;

    private bool LunarBrake(in VehicleState s, PlanetModel planet, Vec3 siteNow, out GuidanceCommand cmd)
    {
        cmd = default;
        if (_lbState == 3) return false;
        Vec3 r = s.Position, up = r.Normalized();
        Vec3 v = s.Velocity - planet.SurfaceVelocity(r);
        double vUp = Vec3.Dot(v, up);
        Vec3 vh = v - up * vUp;
        Vec3 siteDir = siteNow.Normalized();
        double siteGround = siteNow.Length - planet.Radius;
        double ang = Vec3.Angle(up, siteDir);
        double range = ang * planet.Radius;
        Vec3 d = (siteDir - up * Vec3.Dot(siteDir, up));
        d = d.Length > 1e-9 ? d.Normalized() : vh.Normalized();
        double vAlong = Vec3.Dot(vh, d);
        Vec3 vCross = vh - d * vAlong;
        double g = planet.Gravity(r).Length;
        double aMax = s.MaxThrust / System.Math.Max(s.Mass, 1);
        double h = r.Length - planet.Radius - siteGround;                    // over the site's ground
        HlsBrakeSpeed = vh.Length;
        if (_lbState == 2) aMax = HlsRing.BrakeThrust / System.Math.Max(s.Mass, 1);   // KSA reports the 2 SL at full, they fly at 10 %
        if (_lbState == 0)
        {
            // only from orbit-like speeds: a drop or a hop is the landing guidance's
            _lbState = vh.Length > 300 ? 1 : 3;
            if (_lbState == 1)
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS lunar braking planned: {range / 1000:0} km to the site, {vh.Length:0} m/s, {h / 1000:0.0} km over its ground"));
            if (_lbState == 3) return false;
        }
        double now = s.Time;
        if (_lbState == 1)
        {
            // planned on what the burn will have, not on what is armed while waiting
            aMax = HlsRing.BrakeThrust / System.Math.Max(s.Mass, 1);
            double aPlan = LbPlanAccel * aMax;
            double dStop = vAlong * vAlong / (2 * System.Math.Max(aPlan, 0.1));
            double lead = 120 * System.Math.Max(vAlong, 0);                      // turning retrograde before
            HlsBrakeIn = (range - dStop) / System.Math.Max(vAlong, 1);
            Diag("waiting", range, h, vAlong, vCross.Length, vUp, 0, now, $"burn in {HlsBrakeIn:0} s");
            HlsBrakePassed = vAlong < 0 && range < 600_000;
            if (HlsBrakePassed) HlsBrakeMissKm = System.Math.Asin(MathUtil.Clamp(System.Math.Abs(Vec3.Dot(Vec3.Cross(r, vh).Normalized(), siteDir)), 0, 1)) * planet.Radius / 1000;
            // letting go of the attitude without Drift left KSA's flight computer on with its last target: at x30 it kept the RCS open, 69 deg/s
            // and 180 t gone into the ground (12-16). Drift = its MANUAL mode, nothing fires.
            // (A guard that stopped any rotation over 6 deg/s was here for one flight, 12-16: the turn to retrograde itself goes faster, the guard and the
            // pointing fought every frame, x1 against x30, and rolled the ship to 91 deg/s. The turn needs no guard: it always settled by itself.)
            if (range > dStop + lead || vAlong < 0)
            {
                cmd = new GuidanceCommand { EngineOn = false, Throttle = 0, HoldAttitude = false, Drift = true };
                if (vAlong > 0 && range < dStop + 3 * lead) cmd = new GuidanceCommand { EngineOn = false, Throttle = 0, HoldAttitude = true, Direction = (-vh).Normalized() };
                return true;
            }
            if (range > dStop)
            {
                cmd = new GuidanceCommand { EngineOn = false, Throttle = 0, HoldAttitude = true, Direction = (-vh).Normalized() };
                return true;
            }
            // the pilot's GO on the trip (HlsPoll); without it the ship flies on and comes round again
            if (!HlsTrip.BrakeAllowed)
            {
                // the trip's GO / NO-GO is the only switch (12-13, user: two controls, "tengo que hacer disengage porque sino sigue
                // y hace el aterrizaje" - it never burns without the GO: said here, where the pilot looks)
                Status = "Waiting for GO on the HLS screens: without it no burn - it flies on and asks again next pass";
                cmd = new GuidanceCommand { EngineOn = false, Throttle = 0, HoldAttitude = true, Direction = (-vh).Normalized() };
                return true;
            }
            Log.Info($"'{Vehicle.Id}': HLS deorbit burn on {HlsRing.LightBrakeEngines(Vehicle)} Raptors (3 VAC + 2 SL at {HlsRing.BrakeSlThrottle * 100:0} %)");
            _lbState = 2;
            _lbRange0 = range;
            _lbH0 = h;
            _lbStart = now;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS lunar braking burn: {range / 1000:0.0} km to the site, {vAlong:0} m/s along, {vCross.Length:0.0} m/s across, {h / 1000:0.0} km up"));
        }
        // braking
        bool passed = vAlong < 0 || range < 50;
        if (vh.Length < LbHandoverSpeed && range < 400 || passed && vh.Length < 60)
        {
            _lbState = 3;
            HlsRing.LightRaptors(Vehicle);    // on down on the 2 sea-level Raptors, as it always landed
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS lunar braking done in {now - _lbStart:0} s: {range:0} m from the site, {vh.Length:0.0} m/s sideways, {vUp:0.0} m/s up, {h:0} m over its ground - landing guidance"));
            return false;
        }
        // horizontal: E-guidance to the site's position with no velocity left (zero-effort miss and velocity), time to go
        // from a steady decel over the range. A plain decel along the line to the site plus a weak damping of the
        // sideways speed let the sideways speed grow from 3.5 to 25 m/s as the line turned (first flight 10-28: 104 m off)
        double tGo = System.Math.Max(2 * range / System.Math.Max(vh.Length, 1), 8);
        Vec3 rToSite = d * range;                                           // over the site, horizontally
        Vec3 aHor = rToSite * (6 / (tGo * tGo)) - vh * (4 / tGo);           // 6 ZEM/T^2 - 2 ZEV/T, ZEM = r - v T, ZEV = -v
        double aAlong = Vec3.Dot(aHor, -d);
        Vec3 aCross = aHor - d * Vec3.Dot(aHor, d);
        // height: a straight line in range from the burn's start down to LbEndHeight, followed with a PD on the climb rate
        double frac = MathUtil.Clamp(range / System.Math.Max(_lbRange0, 1), 0, 1);
        double hDes = LbEndHeight + (_lbH0 - LbEndHeight) * frac;
        double vUpDes = -vAlong * (_lbH0 - LbEndHeight) / System.Math.Max(_lbRange0, 1) + 0.02 * (hDes - h);
        // never closer to the ground than 1.5 km on the radar while still fast
        if (s.RadarAltitude > 0 && s.RadarAltitude < 1500 && vh.Length > 50) vUpDes = System.Math.Max(vUpDes, 5);
        vUpDes = MathUtil.Clamp(vUpDes, -80, 40);
        double aUp = g - vh.LengthSquared / r.Length + 0.4 * (vUpDes - vUp);
        aUp = MathUtil.Clamp(aUp, 0, aMax);
        // the vertical first, the horizontal gets what is left
        double hLeft = System.Math.Sqrt(System.Math.Max(aMax * aMax - aUp * aUp, 0));
        Vec3 aH = aHor;
        if (aH.Length > hLeft) aH = aH.Normalized() * hLeft;
        Vec3 a = up * aUp + aH;
        double thr = MathUtil.Clamp(a.Length / System.Math.Max(aMax, 0.1), 0, 1);
        Diag("braking", range, h, vAlong, vCross.Length, vUp, thr, now, $"want {aAlong:0.00} along, {aUp:0.00} up, h {hDes:0}");
        cmd = new GuidanceCommand { EngineOn = true, Throttle = thr, HoldAttitude = true, Direction = a.Normalized() };
        return true;
    }

    private void Diag(string what, double range, double h, double vAlong, double vCross, double vUp, double thr, double now, string more)
    {
        Status = string.Create(CultureInfo.InvariantCulture, $"Lunar braking ({what}): {range / 1000:0.0} km to go, {vAlong:0} m/s, {h / 1000:0.0} km up");
        if (now - _lbLog < 2) return;
        _lbLog = now;
        Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"'{Vehicle.Id}': LUNARBRAKE {what}: range {range / 1000:0.00} km, h {h:0} m, along {vAlong:0.0} m/s, across {vCross:0.00} m/s, up {vUp:0.0} m/s, thr {thr:0.00} | {more}"));
    }

    private void HlsTerminalTilt()
    {
        bool high = Guidance.Diag.HeightAboveGround > Config.Current.Starship.HlsRingHeight + 15;
        // walking over to a zone the landing burn missed (10-31: 98 m off, it crept there at 1 m/s on 4 deg for 80 s
        // at 55 m - user "se queda demasiado rato buscando el sitio"): the 10 deg lean and 4 m/s while it is well away,
        // the guidance's braking profile slows it into the zone; near it the calm 4 deg and 2 m/s again
        bool walking = Guidance.Phase is LandingPhase.Terminal or LandingPhase.Hover && Guidance.Diag.LateralDistance > 15
                       && Guidance.Diag.HeightAboveGround > 12;
        Guidance.Settings.MaxTiltDeg = Guidance.Phase is LandingPhase.Terminal or LandingPhase.Hover && (high || walking) ? 10.0 : 4.0;
        Guidance.Settings.ApproachLateralSpeed = walking ? 4.0 : 2.0;
    }

    /// <summary>Down on the legs of a Martian ship (their springs feel the ground).</summary>
    private bool OnMarsLegs => _legsDeployed && Guidance.Phase is LandingPhase.Touchdown or LandingPhase.Landed && Game.MarsBase.MarsLegs.Standing(Vehicle);

    /// <summary>Standing on her legs: engines off and no jets, as the lunar ship. The rate hold of every landing until now fought the feet with the RCS: S93 was turned at 29 degrees
    /// a second, rocked to 16, used up what it had left and fell over two minutes after a touch at 0.5 m/s (01-01-2027).</summary>
    private void MarsSteady(ref GuidanceCommand cmd)
    {
        cmd = GuidanceCommand.Free;
        if (_hlsSettled) return;
        _hlsSettled = true;
        int off = KsaBridge.ShutdownEngines(Vehicle);
        Log.Info($"'{Vehicle.Id}': on its legs: {LegSuspension.Get(Vehicle)?.GroundedLast ?? 0} feet on the ground, {off} engine controller(s) off, no jets from here on");
    }

    private void HlsSteady(in VehicleState s, PlanetModel planet, ref GuidanceCommand cmd)
    {
        var d = Guidance.Diag;
        if (!_hlsFineSite && Guidance.Phase is LandingPhase.Terminal or LandingPhase.Hover)
        {
            _hlsFineSite = true;
            HlsPickFlatSite(15, 10, 2.5);
        }
        double g = planet.Gravity(s.Position).Length;
        double aMax = s.MaxThrust / System.Math.Max(s.Mass, 1);
        if (aMax <= 0) return;
        Vec3 up = s.Position.Normalized();
        // before contact: do not put it down while it still drifts sideways - hover until it is steady
        if (Guidance.Phase == LandingPhase.Terminal && d.HeightAboveGround < 4 && d.LateralSpeed > 0.2)
        {
            cmd.EngineOn = true;
            cmd.Throttle = MathUtil.Clamp(g / aMax, 0, 1);
            _hlsStableSince = double.NaN;
            return;
        }
        if (Guidance.Phase is not (LandingPhase.Touchdown or LandingPhase.Landed)) return;
        if (_hlsSettled)
        {
            cmd = GuidanceCommand.Idle;          // standing on its legs: no attitude control, no RCS, until LAND lets go
            return;
        }
        if (double.IsNaN(_hlsContactAt))
        {
            _hlsContactAt = s.Time;
            // where it really touched down: the ground under its legs and the miss from the chosen centre
            try
            {
                IParentBody body = _body ?? Vehicle.Orbit.Parent;
                var (la, lo) = KsaBridge.LatLonOf(body, s.Position);
                var (sl, ro) = HlsSite.Judge(body, la, lo);
                Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': HLS contact ground: slope {sl:0.0} deg, roughness {ro:0.00} m, {(s.Position - SiteNow()).RejectFrom(up).Length:0.0} m from the chosen centre"));
            }
            catch (Exception ex) { Log.Debug($"HLS contact ground: {ex.Message}"); }
        }
        int legs = LandingLegs.Count(Vehicle);
        int grounded = LegSuspension.Get(Vehicle)?.GroundedLast ?? 0;
        double since = s.Time - _hlsContactAt;
        // the ring's share handed to the legs slowly (8 s), the attitude left free: on a slope it leans onto the downhill
        // legs as they take the weight. Held upright and then let go it fell those degrees at once, rocked between pairs
        // of legs and tipped over (lunar tests 10-25)
        const double rampTime = 2.0;            // engines off soon after contact (user 10-25)
        double ramp = 1 - since / rampTime;
        // let go once it stands on 2 legs (2 s) or after 5 s: held upright on a slope the other two never touch, so waiting for all 4
        // kept the RCS on for the whole timeout, and they tipped it over (Malapert 2.2 deg, 11-03). Released, it leans onto all 4
        bool allDown = legs > 0 && grounded >= System.Math.Min(2, legs);
        if (allDown && double.IsNaN(_hlsStableSince)) _hlsStableSince = s.Time;
        if (!allDown) _hlsStableSince = double.NaN;
        if (ramp <= 0 && ((allDown && s.Time - _hlsStableSince > 2.0) || since > 5))
        {
            _hlsSettled = true;
            _hlsHolding = false;
            int off = KsaBridge.ShutdownEngines(Vehicle);
            Log.Info($"'{Vehicle.Id}': HLS settled - {grounded}/{legs} legs on the ground after {since:0.0} s, {off} engine controller(s) off; RCS trim fired {_hlsRcsTime:0} s");
            return;
        }
        _hlsHolding = true;
        cmd = GuidanceCommand.Point(up);         // kept upright on the RCS until it stands on all four (user 10-25)
        cmd.EngineOn = ramp > 0;
        cmd.Throttle = MathUtil.Clamp(0.6 * g / aMax * System.Math.Max(ramp, 0), 0, 1);
    }

    public Vec3 SiteNow() => KsaBridge.SiteFromLatLon(_body ?? Vehicle.Orbit.Parent, TargetLat, TargetLon);

    private bool Refuse(string why)
    {
        Status = why;
        Log.Warn($"'{Vehicle.Id}': LAND refused: {why}");
        Game.Econ.Money.Say($"{Vehicle.Id} stays up there. {why}.", false);
        return false;
    }

    /// <summary>What of this module's own goes with a saved game: what it knows of this landing. Not here: what is looked up again or put right by itself in the next steps
    /// (the arms, which engines are on, the engines that are out).</summary>
    private static readonly HashSet<string> Kept = new()
    {
        nameof(_landStartTime), nameof(_rolledFor), nameof(_shipRolled), nameof(_boosterSet), nameof(_burn), nameof(_hand), nameof(_onThree), nameof(_flipDescent), nameof(_beyondAtCut), nameof(_cutFallTime),
        nameof(_cutAt), nameof(_lbState), nameof(_lbRange0), nameof(_lbH0), nameof(_lbStart), nameof(_hlsFineSite), nameof(_hlsSettled), nameof(_hlsHolding), nameof(_hlsOnPad), nameof(_hlsRcsTime),
        nameof(_hlsContactAt), nameof(_hlsStableSince),
        nameof(_call), nameof(_sea), nameof(_seaDown), nameof(_armsBad), nameof(_armsReal), nameof(_armsJam), nameof(_onItsOwn), nameof(_armLazy), nameof(_armsStick), nameof(_armRight), nameof(_armAt), nameof(_awayHigh), nameof(_seaLat), nameof(_seaLon), nameof(_seaFar), nameof(_lastCall),
        nameof(_seaTouch), nameof(_seaOut), nameof(_seaCatch), nameof(_callReds),
    };

    /// <summary>A landing that FlightMemo saves. One that is over (caught, just down) is kept as it stands by OrderMemo for its last seconds.</summary>
    internal bool UnderWay => Guidance.IsActive && !_caught && Guidance.Phase is not (LandingPhase.Landed or LandingPhase.Aborted or LandingPhase.Idle);

    public override bool Resumed() { Guidance.Settings = Config.Current.Landing; return _caught || Guidance.Phase == LandingPhase.Landed; }

    /// <summary>The game is being saved with this landing under way.</summary>
    internal void Remember(FlightMemo.Row r)
    {
        if (!UnderWay) return;
        r.Landing = true;
        r.Mode = TargetMode.ToString();
        r.Ring = _ringOn;
        r.Sea = _sea || _onItsOwn;
        (r.Lat, r.Lon, r.Target, r.Picked) = (TargetLat, TargetLon, TargetDescription, CatchTowerId);
        if (_catch is { } c) (r.Tower, r.Pad) = (c.tower.Id, StarbasePad.PadOf(c.tower));
        r.Guidance = System.Text.Json.JsonSerializer.SerializeToElement(StateMemo.Take(Guidance));
        var own = StateMemo.Take(this, Kept.Contains);
        if (_shipOff is { } off && !EngineModes.Dead(off)) own["shipOff"] = System.Array.IndexOf(Vehicle.Parts.Own<EngineController>().ToArray(), off);
        r.Module = System.Text.Json.JsonSerializer.SerializeToElement(own);
    }

    /// <summary>The tower it was coming to when the game was saved. False: it is not there, or a ship may not go to it any more; picked anew then.</summary>
    private bool SameTower(FlightMemo.Row r, out (Vehicle tower, Part mz) pick)
    {
        pick = default;
        if (r.Tower.Length == 0) return false;
        var towers = Tower.CatchTowers(Vehicle.Orbit.Parent);
        int i = r.Pad >= 0 ? towers.FindIndex(t => StarbasePad.PadOf(t.tower) == r.Pad) : -1;
        if (i < 0) i = towers.FindIndex(t => t.tower.Id == r.Tower);
        if (i < 0 || _ship && TowerBlocked(towers[i], true)) return false;
        pick = towers[i];
        return true;
    }

    private void Recall(FlightMemo.Row r, double now)
    {
        if (!r.Fresh(now) || r.Guidance is not { } head) { Log.Info($"'{Vehicle.Id}': the landing begins anew, its memory is of another moment"); return; }
        int n = StateMemo.Give(Guidance, head), m = 0;
        if (r.Module is { } own)
        {
            m = StateMemo.Give(this, own);
            if (own.TryGetProperty("shipOff", out var k) && Vehicle.Parts.Own<EngineController>() is var all && k.GetInt32() is >= 0 and var at && at < all.Length) _shipOff = all[at];
        }
        if (_boosterSet is { } set && StarshipControl.IsBooster(Vehicle)) EngineModes.Set(Vehicle, set, light: true);
        Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': goes on where it was: {Guidance.Phase}, {Guidance.Diag.HeightBottom:0} m above its place, {now - r.Time:0.00} s after the save ({n} + {m} things remembered)"));
    }

    public override bool OnEngage(in VehicleState s)
    {
        // arrays out: the engines are kept off, so no landing until they are in (they may be out in orbit since 11-04)
        if (StarshipControl.IsHls(Vehicle) && !HlsSolar.Stowed(Vehicle))
        {
            HlsSolar.Retract(Vehicle, "LAND requested");
            Log.Warn($"'{Vehicle.Id}': LAND refused - the HLS solar arrays are still out (retracting); engage again once stowed");
            return false;
        }
        // the HLS lands on the Moon only (no flaps or heat shield for Earth; user 10-24: "sin poder aterrizarla")
        if (StarshipControl.IsHls(Vehicle) && (Vehicle.Orbit.Parent as Celestial)?.Id != "Luna")
        {
            Log.Warn($"'{Vehicle.Id}': LAND refused - a Starship HLS lands on the Moon only");
            return false;
        }
        var memo = FlightMemo.Claim(Vehicle);          // it was landing when this game was saved
        if (memo != null)
        {
            if (System.Enum.TryParse(memo.Mode, out LandingTargetMode mode)) TargetMode = mode;
            if (memo.Picked.Length > 0) CatchTowerId = memo.Picked;
        }
        _ship = StarshipControl.IsShip(Vehicle);
        _recovery = _ship ? Config.Current.Starship.ShipRecovery
            : StarshipControl.IsBooster(Vehicle) ? Config.Current.Starship.BoosterRecovery : StarshipRecovery.Pad;
        // a Super Heavy splashing down falls where its trajectory goes (no boostback)
        if (_recovery == StarshipRecovery.Ocean && !_ship) TargetMode = LandingTargetMode.PredictedImpact;
        _catchPreset = null;
        (Vehicle tower, Part mz) pick = default;
        string pickWhy = "";
        bool same = memo != null && (_recovery != StarshipRecovery.Tower || memo.Tower.Length == 0 || SameTower(memo, out pick));
        bool picked = same ? pick.tower != null : _recovery == StarshipRecovery.Tower && PickCatchTower(out pick, out pickWhy);
        if (!picked && _ship && pickWhy.Length > 0) return Refuse(pickWhy);
        if (picked) _catchPreset = pick;
        // the tower at the launch site: the target stays the site as in every proven catch
        if (same)
        {
            (TargetLat, TargetLon, TargetDescription) = (memo!.Lat, memo.Lon, memo.Target);
            _body = Vehicle.Orbit.Parent;
        }
        else if (picked && pickWhy != "at the launch site")
        {
            (TargetLat, TargetLon) = KsaBridge.LatLonOf(Vehicle.Orbit.Parent, KsaBridge.V(pick.tower.Orbit.StateVectors.PositionCci));
            TargetDescription = $"tower '{pick.tower.Id}' ({pickWhy})";
            _body = Vehicle.Orbit.Parent;
        }
        else if (!ResolveTarget(s, out var err))
        {
            Status = err;
            Log.Warn($"'{Vehicle.Id}': LAND refused: {err}");
            return false;
        }
        else if (_ship && _recovery == StarshipRecovery.Tower && !picked && Tower.Nearest(SiteNow(), 5_000) is { } there)
        {
            // coordinates beside a tower: the same rule
            var to = there;
            if (!FreeTower(Tower.CatchTowers(Vehicle.Orbit.Parent), ref to, ref pickWhy, true, true)) return Refuse(pickWhy);
            if (!ReferenceEquals(to.mz, there.mz))
            {
                _catchPreset = to;
                (TargetLat, TargetLon) = KsaBridge.LatLonOf(Vehicle.Orbit.Parent, KsaBridge.V(to.tower.Orbit.StateVectors.PositionCci));
                TargetDescription = $"tower '{to.tower.Id}' ({pickWhy})";
                _body = Vehicle.Orbit.Parent;
            }
        }
        if (s.MaxThrust <= 0 && KsaBridge.EngineCount(Vehicle) == 0)
        {
            Status = "No engines";
            return false;
        }
        Guidance.Settings = Config.Current.Landing;
        if (StarshipControl.IsHls(Vehicle))
        {
            // the lunar landing: through the gate slow, just above the ring's handover height, then a gentle descent on
            // the ring; low gravity - a light cushion at contact (the legs bounced it up 1.5 m and it tipped over, 10-25)
            var hs = Guidance.Settings.Clone();
            hs.GateHeight = Config.Current.Starship.HlsRingHeight + 5;
            hs.GateSpeed = 3.0;
            hs.TerminalDescentSlope = 0.06;
            hs.TouchdownSpeed = 0.8;
            hs.TouchdownCushionTwr = 0.4;
            hs.TouchdownCushionTime = 3.0;
            hs.MaxLateralSpeed = 2.0;
            // calm attitude: small leans (12 deg swings at the ring handover, 10-25). The landing burn keeps 4 deg: at 10
            // its end swung to 27 deg at 110 m and threw the HLS 8 m/s away from the zone (Malapert 10-28, 166 m off);
            // only the terminal phase up high gets 10 deg (HlsTerminalTilt, below) to come back to the zone
            hs.MaxTiltDeg = 4.0;
            hs.HoverMaxTime = 60.0;
            hs.BurnMaxTiltDeg = 8.0;             // the 3 Raptors swayed it from side to side (user 10-25)
            hs.ApproachLateralSpeed = 2.0;
            Guidance.Settings = hs;
        }
        if (_recovery == StarshipRecovery.Ocean && !_ship)
        {
            var os = Config.Current.Landing.Clone();
            os.AutoBoostback = false;
            Guidance.Settings = os;
            Log.Info($"'{Vehicle.Id}': Super Heavy splashdown where it falls (no boostback)");
        }
        if (!_ship && StarshipControl.IsBooster(Vehicle) && Config.Current.Starship.EngineFlip)
        {
            var bs = Guidance.Settings.Clone();
            bs.EngineFlip = true;
            bs.EngineFlipThrottle = Config.Current.Starship.FlipThrottle;
            bs.AutoEntryBurn = Config.Current.Starship.BoosterEntryBurn;
            bs.WalkToTarget = _recovery == StarshipRecovery.Tower;
            bs.IgnitionMaxDragG = 2.0;                            // no landing burn inside the entry pulse
            // the real Super Heavy flies its grid fins hard all the way down (fairly sideways): never give them up
            bs.FinGlideMinEfficiency = 0;
            bs.FinMaxTiltDeg = Config.Current.Starship.BoosterFinMaxAoA;
            bs.FinSteeringGain = Config.Current.Starship.BoosterFinGain;
            bs.RcsCorrections = Config.Current.Starship.RcsTrims;
            bs.HoldEntryAttitudeInVacuum = true;
            // never set down beside the tower while there is propellant to get over to it (25 s ran out 111 m off)
            bs.HoverMaxTime = System.Math.Max(bs.HoverMaxTime, Config.Current.Starship.BoosterTranslateSeconds);
            bs.FinGlideSlopeGain = Config.Current.Starship.BoosterGlideSlopeGain;
            bs.FinTerminalHeight = Config.Current.Starship.BoosterFinTerminalHeight;
            bs.FinUprightLead = 6;             // light upright: the glide leans the nose away from the tower
            // tower catch: the closing arms centre the booster - no need to creep down like onto legs (13:39: the last
            // 12 m took 14 s at 0.4-1 m/s)
            if (_recovery == StarshipRecovery.Tower)
            {
                bs.TouchdownSpeed = Config.Current.Starship.CatchTouchdownSpeed;
                bs.TerminalDescentSlope = Config.Current.Starship.CatchDescentSlope;
            }
            // no engine burns to redirect it inside the atmosphere: fins (and RCS) do that, like the real one
            // after the boostback the next engine start is the landing burn: no correction burns (the pilot's rule)
            bs.CoastCorrections = Config.Current.Starship.BoosterCorrectionBurns;
            bs.CorrectionMinHeight = System.Math.Max(bs.CorrectionMinHeight, Config.Current.Starship.BoosterNoBurnBelow);
            // a long, gentle landing burn lit high (kOS booster: 1-3.7 km, ~7 m/s2 at the end), not a last-second slam
            bs.MaxBrakingG = Config.Current.Starship.BoosterLandingBurnG;
            // caught: the centre 3 throttle down from holding the booster to their minimum, then shut down
            bs.TouchdownCushionTwr = 0.95;
            bs.TouchdownCushionTime = Config.Current.Starship.CatchThrottleDownSeconds;
            // left to the physics on the rails (BoosterFreeAfterCatch): engines out at once - fading over 4 s, the thrust
            // and the rails' push bounced it 1.5 m up (10-13 drop test, user: "pega un salto")
            if (Config.Current.Starship.BoosterFreeAfterCatch) bs.TouchdownCushionTime = 0;
            Guidance.Settings = bs;
            Log.Info($"'{Vehicle.Id}': Super Heavy: boostback flip on {EngineModes.Name(Config.Current.Starship.FlipEngines)} at {Config.Current.Starship.FlipThrottle * 100:0}%, no entry burn: {!bs.AutoEntryBurn}");
        }
        if (_ship)
        {
            // Starship ship: belly-first through the air on its flaps, flip and landing burn on the sea-level Raptors
            var ss = Config.Current.Landing.Clone();
            ss.BellyFlop = true;
            ss.WalkToTarget = _recovery == StarshipRecovery.Tower;
            ss.AutoEntryBurn = false;
            ss.BellyFlopAoADeg = Config.Current.Starship.BellyFlopAoADeg;
            ss.EntryAoADeg = Config.Current.Starship.EntryAoADeg;
            ss.FlipLeadTime = Config.Current.Starship.FlipLeadTime;
            // the engines never idle below one Raptor's floor: the gimbals need thrust to flip the ship
            ss.MinThrottle = System.Math.Max(ss.MinThrottle, Config.Current.Starship.ShipMinThrottle);
            // tower catch, as the real one (flight 11 return simulation): no creeping onto the arms - it keeps coming down
            // at ~4 m/s (15 km/h) into the chopsticks and they stop it. The LANDING tab's touchdown speed is for legs
            // (0.6 m/s in the pilot's config: the ship crept the last metres)
            if (_recovery == StarshipRecovery.Tower)
            {
                // slow sideways moves near the arms: at 6 m/s it overshot the centre by 10 m and swung back (17:22 drop)
                ss.ApproachLateralSpeed = Config.Current.Starship.ShipCatchLateralSpeed;
                // more tilt in the burn: brake the flip's ~10 m/s sideways kick at once (at 20 deg it dragged the ship ~74 m,
                // so it had to start behind the tower and crashed into it when the belly flop came up short, 17:59)
                ss.MaxTiltDeg = Config.Current.Starship.ShipBurnMaxTiltDeg;
                ss.TouchdownSpeed = Config.Current.Starship.ShipCatchTouchdownSpeed;
                ss.TerminalDescentSlope = Config.Current.Starship.ShipCatchDescentSlope;
            }
            if (_catchPreset == null) Game.MarsBase.MarsLanding.Tune(Vehicle, ss, s.Mass, SiteNow().Length);
            Game.MarsBase.MarsLanding.TuneFast(Vehicle, ss);
            Guidance.Settings = ss;
            Log.Info($"'{Vehicle.Id}': Starship ship: belly flop on {Flaps.Get(Vehicle)?.Units.Length ?? 0} flaps, flip + landing burn");
            // KSA has no lift: a ballistic entry peaks at a ~ v^2 sin(g) / (2 e H) whatever the mass, and q = a m / CdA -
            // a heavy ship (full tanks) takes a crushing dynamic pressure
            if (StarshipControl.TryBelly(Vehicle, out Vec3 bb))
            {
                double cda = KsaBridge.KsaDragArea(Vehicle, KsaBridge.D(bb));
                double aPeak = 7800.0 * 7800.0 * System.Math.Sin(1.5 * MathUtil.Deg2Rad) / (2 * System.Math.E * 7000);
                double qPeak = cda > 0 ? aPeak * s.Mass / cda : 0;
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': entry estimate from orbit: {s.Mass / 1000:0} t, belly drag {cda:0} m2 -> peak ~{aPeak / 9.81:0.0} g, ~{qPeak / 1000:0} kPa"));
                if (qPeak > 60_000)
                {
                    Status = $"Heavy for entry: {s.Mass / 1000:0} t -> ~{qPeak / 1000:0} kPa peak. Burn off propellant first (real ship returns ~150 t).";
                    Log.Warn($"'{Vehicle.Id}': {Status}");
                }
            }
        }
        PendingEngageAt = double.NaN;
        _landedAt = double.NaN;
        _legsDeployed = false;
        _hls = StarshipControl.IsHls(Vehicle);
        _ringOn = false;
        _hlsFineSite = _hlsSettled = _hlsHolding = _hlsOnPad = false;
        _hlsRcsTime = 0;
        _lbState = 0;
        _hlsContactAt = _hlsStableSince = double.NaN;
        if (_hls)
        {
            if (!HlsSolar.Stowed(Vehicle)) HlsSolar.Retract(Vehicle, "LAND engaged: the engines need them in");
            bool low = memo != null && memo.Fresh(s.Time) && memo.Ring;
            if (memo == null) HlsPickFlatSite(Config.Current.Starship.HlsZoneSearch, Config.Current.Starship.HlsZoneRadius, Config.Current.Starship.HlsZoneCell);
            int lit = low ? 0 : HlsRing.LightRaptors(Vehicle);
            Log.Info($"'{Vehicle.Id}': HLS lunar landing: {lit} Raptor controller(s) lit, landing ring locked until {Config.Current.Starship.HlsRingHeight:0} m");
        }
        _armsClosing = false;
        _armsWaitSince = double.NaN;
        _armGoalL = _armGoalR = _armOffsetLatched = double.NaN;
        _armLatchedAtCatch = false;
        _armProbeDone = _censusLowDone = _railsCycled = false;
        _railsCycleAt = double.NaN;
        _caught = false;
        _slOn = false;
        _vacOn = null;
        int legs = LandingLegs.Count(Vehicle);
        if (legs == 0) Log.Warn($"'{Vehicle.Id}': no landing legs found - the vehicle will touch down on its engines");
        Owner.Staging.Armed = false; // never stage the booster away while landing
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Vec3 site = SiteNow();
        Log.Info(string.Create(CultureInfo.InvariantCulture,
            $"'{Vehicle.Id}': LAND -> {TargetDescription} lat {TargetLat:0.00000} lon {TargetLon:0.00000}, site radius {site.Length:0.0} m, bottom offset {s.BottomOffset:0.00} m, mass {s.Mass:0} kg, thrust {s.MaxThrust / 1000:0.0} kN, min throttle {s.MinThrottle:0.00}"));
        var fins = GridFins.Get(Vehicle);
        if (fins != null && fins.HasFins)
        {
            fins.Deployed = true;
            Log.Info($"'{Vehicle.Id}': {fins.Fins.Length} grid fins deployed (physics {(GridFins.PhysicsHooked ? "active" : "INACTIVE")})");
        }
        ForgetCall();
        _catch = _catchPreset;
        _catchPreset = null;
        _burn.Reset(); _boosterSet = null; _good = -1; _rolledFor = null; _shipOff = null; _hand = new(); _onThree = false; _slOut = 0; _vacOut = false; _shipRolled = false; Guidance.FirstBrakeAccel = 0;
        _guard.Forget();          // not where an earlier LAND thought it was (12-27)
        _frozenLogged = false;
        _catchSearch = site;
        bool sea = memo is { Sea: true };                  // it was on its way to the sea: no tower any more
        if (_recovery == StarshipRecovery.Tower && !sea && TryCatchSite(s, planet, out Vec3 catchSite, out _))
        {
            site = catchSite;
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': tower catch: Mechazilla on '{_catch!.Value.tower.Id}', pins {_catchPinDrop:0.0} m above the bottom, hull {_catchDiameter:0.00} m, arms gap {_catchDiameter + ArmClearance:0.00} m, virtual pad {_padAboveTerrain:0} m above the ground"));
        }
        if (sea && !_ship) { var g = Guidance.Settings.Clone(); g.AutoBoostback = g.CoastCorrections = false; Guidance.Settings = g; }          // loaded on its way to the sea: it glides there
        Guidance.Start(CatchState(s, planet, site), planet, site);
        _landStartTime = s.Time;
        if (memo != null) Recall(memo, s.Time);
        if (_sea) SeaSettings(); else if (_onItsOwn) OwnSettings();
        // from orbit: vent the propellant above the proven return reserve first (as the real ship), then deorbit
        if (_ship && (Guidance.Phase == LandingPhase.Deorbit || Game.MarsBase.MarsLanding.FastIn(Vehicle) || Guidance.Settings.BurnAhead && Game.MarsBase.MarsLanding.Falls(Vehicle)) && Config.Current.Starship.ShipVentOnDeorbit)
        {
            if (Vent.Begin(Vehicle, out string why, Guidance.Settings.BurnAhead ? Game.MarsBase.MarsLanding.Keep(Vehicle, SiteNow().Length) : 0)) Status = Vent.Status(Vehicle);
            else Log.Info($"'{Vehicle.Id}': {why}");
        }
        DrainEvents();
        _telemetry?.Dispose();
        _telemetry = new Telemetry($"landing_{Vehicle.Id}",
            "t,phase,alt,h_pad,h_bottom,h_ground,v_up,v_lat,air_speed,lat_dist,miss,impact_t,stop_h,t_go,req_acc,avail_acc,throttle,tilt,mass,dv_left,dv_reserve,beta,q,diverted,fins,fin_tilt,fin_defl_max,aero_cmd,aero_achieved,aero_eff,glide_reach,outer_on,agility_deg_s2,track_lag,seen_late,seen_push,status");
        return Guidance.Phase != LandingPhase.Aborted;
    }

    public override void OnDisengage()
    {
        HlsRcsOff();
        if (Guidance.IsActive) Guidance.Abort(KsaBridge.Now);
        var (cc, co, coOn) = KsaBridge.ClusterCores(Vehicle);
        if (cc > 0 && co > 0 && !coOn && Guidance.Phase != LandingPhase.Landed)
            KsaBridge.SetOuterEngines(Vehicle, true); // hand the pilot the whole cluster back
        DrainEvents();
        CloseTelemetry();
    }

    public void CloseTelemetry()
    {
        if (_telemetry?.Path != null) Log.Info($"'{Vehicle.Id}': landing telemetry saved to {_telemetry.Path}");
        _telemetry?.Dispose();
        _telemetry = null;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        // venting before the deorbit: nothing planned or burnt until the tanks are down to the return reserve
        if (_ship && Vent.Active(Vehicle))
        {
            Status = "Venting propellant before the deorbit: " + Vent.Status(Vehicle);
            return true;
        }
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Vec3 site = SiteNow();
        if (_catch != null && TryCatchSite(s, planet, out Vec3 catchSite, out _)) site = catchSite;
        CatchCall(s, planet);
        if (_sea) site = SiteNow();
        ManageClusterEngines(s, planet);
        var gs = _sea ? SeaState(CatchState(s, planet, site), site) : CatchState(s, planet, site);
        // Super Heavy: the reserve for the landing is worked out on the 13 engines that will land it, not on the
        // centre 3 it flips on (with those, "reserve 5006 m/s" left no boostback at all)
        var eg = EngineModes.Read(Vehicle);
        // (only until the landing burn: from there on guidance flies the engines that are really lit - 13, then 3)
        if (!_ship && eg.Middle > 0 && Guidance.Phase is not (LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover
                or LandingPhase.Touchdown or LandingPhase.Landed))
        {
            int lit = eg.Lit;
            int landing = Config.Current.Starship.LandingBurnEngines switch { ClusterSet.Center3 => eg.Center, ClusterSet.Inner13 => eg.Center + eg.Middle, _ => eg.Center + eg.Middle + eg.Outer };
            // each engine's whole thrust: 33 at the hull's limit are far from it (that made the 13 look a third as strong)
            double whole = s.ThrustCap > 0.001 ? s.MaxThrust / s.ThrustCap : s.MaxThrust;
            if (lit > 0) gs.LandingThrust = s.ThrustCap < 0.999 ? System.Math.Min(whole / lit * landing, s.MaxThrust) : s.MaxThrust / lit * landing;
        }
        // a Super Heavy is predicted with the drag of the attitude it will fall in (engines first), not the one it
        // happens to show on its way over the top
        if (!_ship && Guidance.Settings.HoldEntryAttitudeInVacuum)
        {
            double b = KsaBridge.EnginesFirstBallistic(Vehicle) * Config.Current.Starship.BoosterDragPriorScale;
            if (b > 0)
            {
                gs.BallisticPrior = b;
                if (!_betaLogged)
                {
                    _betaLogged = true;
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': Super Heavy drag prior engines first: {b:0.000000} m2/kg"));
                }
            }
        }
        long stepT0 = System.Diagnostics.Stopwatch.GetTimestamp();
        long p0 = KittenJeb.Core.Physics.TrajectoryPredictor.TotalPredicts, st0 = KittenJeb.Core.Physics.TrajectoryPredictor.TotalSteps;
        long dc0 = KsaBridge.DensityCalls, dt0 = KsaBridge.DensityTicks, tc0 = KsaBridge.TerrainCalls, tt0 = KsaBridge.TerrainTicks;
        if (_hls) HlsTerminalTilt();
        // HLS from a low lunar orbit: its own braking burn down to a near hover over the site (LunarBrake), then the
        // landing guidance as from a drop
        if (_hls && !planet.HasAtmosphere && LunarBrake(s, planet, ApproachSite(site), out GuidanceCommand lb))
        {
            StepTiming(stepT0, p0, st0, dc0, dt0, tc0, tt0);
            HlsRcsOff();
            LimitWarpLunarBrake(lb);
            Control.Apply(lb);
            Control.TranslationFlags = KsaBridge.TranslationFor(Vehicle, Vec3.Zero);
            return true;
        }
        if (_ship) ShipEnginesOut(s);
        if (_ship && _hand.Begun) gs.ThrustAxis = FromBody(_hand.Nose(s.Time)).Normalized();
        var cmd = Guidance.Step(gs, planet, ApproachSite(site));
        StepTiming(stepT0, p0, st0, dc0, dt0, tc0, tt0);
        if (_ship)
        {
            ManageShipEngines(s, planet);
            if (!StarshipControl.Fly(Vehicle, Guidance, ref cmd, s)) SteerWithFins(s, ref cmd, dt);
            ShipOnTwo(s, planet, site, ref cmd);
        }
        else
        {
            SteerWithFins(s, ref cmd, dt);
        }
        AlignFinsWithArms(s, ref cmd);
        if (_hls) HlsSteady(s, planet, ref cmd);
        else if (OnMarsLegs) MarsSteady(ref cmd);
        Control.Apply(cmd);
        Control.TranslationFlags = KsaBridge.TranslationFor(Vehicle, cmd.Translate);
        // over a base pad, on the ring: the cargo door turned to the pad's opening (Game/Base/BasePads)
        if (_hls) Control.TranslationFlags |= Game.Base.BasePads.PadRollFlags(Vehicle, Guidance.Diag.HeightAboveGround);
        if (_ship) Control.TranslationFlags |= StarshipControl.RollFlags(Vehicle);
        // ship catch: the last metres to the centre of the chopsticks on the RCS (sideways without tilting: no sway).
        // It came into the arms 2-3 m off in every drop test; the pilot: "use the RCS if needed"
        // priority: the roll first. Translating on this ship's RCS also rolls it and took the jets from the roll control
        // (17:12 drop: 23 -> 65 deg); so it only translates while the pins are within the roll tolerance and the roll
        // control is not firing
        double rollErrC = _ship ? StarshipControl.RollErrorDeg(Vehicle) : double.NaN;
        bool rollOk = double.IsFinite(rollErrC) && System.Math.Abs(rollErrC) < Config.Current.Starship.ShipCatchRollTolerance
                      && StarshipControl.RollFlags(Vehicle) == ThrusterMapFlags.None;
        if (_ship && _catch != null && !_caught && Config.Current.Starship.ShipRcsCentering && rollOk
            && Guidance.Phase is LandingPhase.Terminal or LandingPhase.LandingBurn)
        {
            Vec3 upC = site.Normalized();
            double hB = Guidance.Diag.HeightBottom;
            if (double.IsFinite(hB) && hB < Config.Current.Starship.ShipRcsCenterHeight)
            {
                Vec3 relC = (s.Position - site).RejectFrom(upC);
                Vec3 vLatC = (s.Velocity - planet.SurfaceVelocity(s.Position)).RejectFrom(upC);
                // the pilot: centred on the two chopsticks as exactly as possible, the RCS flat out through the burn
                Vec3 vDes = relC * -Config.Current.Starship.ShipRcsCenterGain;
                double vMaxC = Config.Current.Starship.ShipRcsCenterMaxSpeed;
                if (vDes.Length > vMaxC) vDes = vDes.Normalized() * vMaxC;
                Vec3 dv = vDes - vLatC;
                // sign: the RCS centring pushed it ~5 m further out in every drop (the booster's RCS trims also made the
                // miss grow): KSA's translation flags may act the other way round on these vehicles
                double sgn = Config.Current.Starship.ShipRcsCenterSign >= 0 ? 1 : -1;
                if (dv.Length > 0.2) Control.TranslationFlags |= KsaBridge.TranslationFor(Vehicle, dv * sgn, 0.3);
            }
        }
        // HLS on the Moon: the RCS trim the sideways speed all the way down to contact, towards the chosen site
        // (user 10-26); never after contact (the nose RCS tipped it over on its legs, 10-25)
        bool hlsDescent = _hls && !_hlsHolding && !_hlsSettled
                          && Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover;
        if (hlsDescent && Config.Current.Starship.HlsRcsTranslate) HlsRcsTranslate(s, planet, site);
        else HlsRcsOff();
        if (hlsDescent && !Config.Current.Starship.HlsRcsTranslate && Config.Current.Starship.HlsRcsTrim)
        {
            var hsc = Config.Current.Starship;
            Vec3 upH = s.Position.Normalized();
            Vec3 relH = (s.Position - site).RejectFrom(upH);
            Vec3 vLatH = (s.Velocity - planet.SurfaceVelocity(s.Position)).RejectFrom(upH);
            Vec3 vDesH = relH * -hsc.HlsRcsGain;
            if (vDesH.Length > hsc.HlsRcsMaxSpeed) vDesH = vDesH.Normalized() * hsc.HlsRcsMaxSpeed;
            Vec3 dvH = vDesH - vLatH;
            if (dvH.Length > 0.1)
            {
                Control.TranslationFlags |= KsaBridge.TranslationFor(Vehicle, dvH * (hsc.HlsRcsSign >= 0 ? 1 : -1), 0.3);
                _hlsRcsTime += dt;
            }
        }
        if (Guidance.Phase == LandingPhase.Deorbit && !Guidance.DeorbitDrifting) RcsOnForTurn();
        LimitWarp(s, planet);
        WarpToDeorbitWindow();
        LastCommand = cmd;
        LastSite = site;
        Status = Guidance.Diag.Status ?? "";

        // Legs out for the final descent (after the hypersonic part, before the ground).
        bool marsLegs = !_legsDeployed && Game.MarsBase.MarsLegs.Has(Vehicle);
        if (!_legsDeployed && Config.Current.AutoDeployLegs
            && (marsLegs ? Game.MarsBase.MarsLegs.Out(_catch != null, _sea, Guidance.Phase, Guidance.TimeToTouch, Guidance.Diag.HeightAboveGround) : Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover
                || Guidance.Diag.HeightAboveGround < Config.Current.LegDeployHeight && Guidance.Diag.AirSpeed < 400))
        {
            int n = LandingLegs.Deploy(Vehicle);
            _legsDeployed = true;
            Log.Info($"'{Vehicle.Id}': landing legs deployed ({n}) at {Guidance.Diag.HeightAboveGround:0} m");
        }
        // HLS on the Moon: the Raptors brake down to the handover height, then the landing-thruster ring takes over and
        // the Raptors shut down (they would dig the regolith; user 10-25: "la secuencia real, de los 50 m")
        var sc = Config.Current.Starship;
        if (_hls && !_ringOn && Guidance.Diag.HeightAboveGround < sc.HlsRingHeight
            && (-Guidance.Diag.VerticalSpeed < sc.HlsRingMaxSpeed || Guidance.Diag.HeightAboveGround < sc.HlsRingLastHeight)
            && Guidance.Phase is not LandingPhase.Landed)
        {
            _ringOn = true;
            var (lit, off) = HlsRing.TakeOver(Vehicle);
            Log.Info($"'{Vehicle.Id}': HLS ring takes over at {Guidance.Diag.HeightAboveGround:0.0} m, {Guidance.Diag.VerticalSpeed:0.0} m/s: {lit} ring controller(s) lit, {off} Raptor controller(s) off");
        }
        DrainEvents();
        WriteTelemetry(s, planet);
        if ((_sea || _onItsOwn) && SeaOver(s, planet)) return false;

        switch (Guidance.Phase)
        {
            case LandingPhase.Landed:
                if (!_hlsHolding) Control.SetEngine(false, 0);
                if (double.IsNaN(_landedAt))
                {
                    _landedAt = s.Time;
                    // caught and the thrust faded out: engines off for good - the booster is recovered
                    if (_caught)
                    {
                        int off = KsaBridge.ShutdownEngines(Vehicle);
                        // propellant left after the catch = margin for a lower staging reserve (more payload for the ship)
                        Log.Info($"'{Vehicle.Id}': RECOVERED - held by the chopsticks, {off} engine controller(s) shut down; " +
                                 $"propellant left {Vehicle.PropellantMass / 1000:0.0} t, mass {Vehicle.TotalMass / 1000:0.0} t");
                    }
                }
                // the HLS on the Moon: held upright until it stands on all its legs, then let go at once with no attitude
                // control (MANUAL: no RCS - user 10-25 "cuando las 4 patas esten asentadas dejar de usar RCS")
                if (_hls)
                {
                    Control.ManualOnRelease = _hlsSettled;
                    return !_hlsSettled;
                }
                // in the chopsticks: no attitude control once released (the rate hold fought the arms with its RCS, 41 t gone in 275 s, 12-17)
                Control.ManualOnRelease = _caught || OnMarsLegs;
                return s.Time - _landedAt < (_caught ? Config.Current.Starship.CaughtRcsSeconds : 3.0); // hold upright briefly, then hand back
            case LandingPhase.Aborted:
            case LandingPhase.Idle:
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// No time warp where the flight is decided: the entry with real dynamic pressure, burns and the landing. Under
    /// warp the attitude loops and the flaps ran on seconds-long steps and the pilot's V3 tumbled and broke up.
    /// </summary>
    private double _warpWindowTarget = double.NaN;

    /// <summary>Waiting in orbit for a deorbit pass that is hours away: warp there (KSA's auto-warp), stopping 10 min before
    /// the burn so the ship has time to turn. Re-aimed when the predicted pass moves.</summary>
    private void WarpToDeorbitWindow()
    {
        if (!Config.Current.AutoWarpToDeorbit) return;
        try
        {
            if (Guidance.Phase != LandingPhase.Deorbit || !Guidance.DeorbitDrifting) return;
            double win = Guidance.DeorbitWindowIn;
            bool his = Game.WarpPilot.PilotHasIt && double.IsFinite(_warpWindowTarget);      // the pilot's warp is held to the same stop, 10 min before
            if (!double.IsFinite(win) || win < (his ? 600 : 1200)) return;
            double now = KsaBridge.Now;
            double target = now + win - 600;
            // (12-16 user: "aunque quiera bajar el warp no me deja y sigue a tope": his key stopped KSA's auto-warp and the next frame
            // started it again.) His key wins now: his speed, up to what still stops on time; faster at that limit = automatic again.
            if (!double.IsFinite(_warpWindowTarget)) Game.WarpPilot.Reset();        // keys from before this wait do not count
            if (Game.WarpPilot.PilotHasIt)
            {
                double most = System.Math.Max((win - 600) / 2, 1);
                Game.WarpPilot.Apply(most, most);
                return;
            }
            if (KSA.Universe.IsAutoWarpActive && double.IsFinite(_warpWindowTarget) && System.Math.Abs(_warpWindowTarget - target) < 300) return;
            _warpWindowTarget = target;
            KSA.Universe.AutoWarpTo(KSA.Universe.GetElapsedTime() + (win - 600));
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': warping to the deorbit window ({(int)(win / 3600)}h {(int)(win % 3600 / 60):00}m away, stopping 10 min before)"));
        }
        catch (Exception ex)
        {
            Log.Debug($"deorbit warp: {ex.Message}");
        }
    }

    private DockJets? _hlsJets;
    private bool _hlsRcsOn;
    private double _hlsRcsNext = double.NegativeInfinity, _hlsRcsLog = double.NegativeInfinity;

    /// <summary>HLS sideways on the RCS without turning it (user 10-29: "RCS para traslaciones y frenar
    /// horizontalmente, en combinación con inclinar el cohete o el gimbal"): the tilt and the gimbal do the big part
    /// (guidance), the RCS the fine sideways speed toward the site. KSA's own translation fires every jet that pushes that
    /// way whatever turn it gives - on the HLS (24 tank jets, 12 in the nose 11 m higher) it spun it 25 deg/s (10-26).
    /// Here each period the exact jet model picks the groups whose pushes give the velocity change and no rate change,
    /// fired on top of KSA's pointing; nothing above HlsRcsMaxRateDeg of spin.</summary>
    private void HlsRcsTranslate(in VehicleState s, PlanetModel planet, Vec3 site)
    {
        var hsc = Config.Current.Starship;
        double now = s.Time;
        if (now < _hlsRcsNext) return;
        _hlsRcsNext = now + DockJets.Period;
        try
        {
            _hlsJets ??= new DockJets(Vehicle);
            _hlsJets.Refresh(now);
            Vec3 upH = s.Position.Normalized();
            Vec3 relH = (s.Position - site).RejectFrom(upH);
            Vec3 vLatH = (s.Velocity - planet.SurfaceVelocity(s.Position)).RejectFrom(upH);
            Vec3 vDesH = relH * -hsc.HlsRcsGain;
            // far from the zone (the landing burn missed it) the walk goes faster, on a braking profile so it can still
            // stop in it (0.08 m/s2: the 10 deg lean's 0.3 share in Moon gravity) - the jets held it to 1 m/s against the
            // guidance's 4 and it crept 63 m in 100 s (10-31 10:25)
            double vMaxH = hsc.HlsRcsMaxSpeed;
            if (Guidance.Diag.LateralDistance > 15)
                vMaxH = System.Math.Max(vMaxH, System.Math.Min(Guidance.Settings.ApproachLateralSpeed, System.Math.Sqrt(2 * 0.08 * relH.Length)));
            if (vDesH.Length > vMaxH) vDesH = vDesH.Normalized() * vMaxH;
            Vec3 dvH = vDesH - vLatH;
            double spin = Vehicle.BodyRates.Length() * 180 / System.Math.PI;
            bool fire = dvH.Length > 0.05 && spin < hsc.HlsRcsMaxRateDeg;
            double3 got = double3.Zero, dw = double3.Zero;
            if (fire)
            {
                DockJets.Solve(_hlsJets, null, KsaBridge.D(dvH), hsc.HlsRcsLinWeight, double3.Zero, double3.Zero);
                _hlsJets.FireOverlay();
                _hlsRcsOn = true;
                (got, dw) = _hlsJets.Effect(_hlsJets.Pulse);
                foreach (double p in _hlsJets.Pulse) if (p > 0) { _hlsRcsTime += DockJets.Period; break; }
            }
            else HlsRcsOff();
            if (now - _hlsRcsLog >= 2.0)
            {
                _hlsRcsLog = now;
                int n = 0;
                foreach (double p in _hlsJets.Pulse) if (p > 0) n++;
                Vec3 gotH = KsaBridge.V(got).RejectFrom(upH);
                Log.Info(FormattableString.Invariant(
                    $"'{Vehicle.Id}': HLSRCS {(fire ? "on" : spin >= hsc.HlsRcsMaxRateDeg ? "off (spin)" : "idle")}: {relH.Length:0.0} m off, side {vLatH.Length:0.00} m/s, want {dvH.Length:0.00} m/s, per period {gotH.Length * 1000:0.0} mm/s along {(dvH.Length > 1e-6 && gotH.Length > 1e-9 ? Vec3.Dot(gotH.Normalized(), dvH.Normalized()) : 0):0.00}, turn {dw.Length() * 180 / System.Math.PI * 1000:0.0} mdeg/s, spin {spin:0.00} deg/s, {n} group(s)"));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS RCS: {ex.Message}");
            HlsRcsOff();
        }
    }

    private void HlsRcsOff()
    {
        if (!_hlsRcsOn) return;
        _hlsRcsOn = false;
        try { _hlsJets?.Stop(); } catch { }
    }

    /// <summary>The HLS's lunar braking: the pilot's time warp comes down by itself - x30 at most while it turns for the
    /// burn, x10 at most from 80 s before the ignition and through the burn (user 10-30: with the engines running x10
    /// flies fine, x1 is minutes of waiting). The landing guidance's own limit (LimitWarp) is not
    /// reached on this path: a braking burn flown at a high warp went mad (10-30: 1670 m/s, up to 300 km over the Moon).</summary>
    private void LimitWarpLunarBrake(in GuidanceCommand cmd)
    {
        if (!Config.Current.LimitWarpInFlight) return;
        try
        {
            double speed = KSA.Universe.SimulationSpeed;
            if (speed <= 1.0001) return;
            bool burn = _lbState == 2 || cmd.EngineOn || (double.IsFinite(HlsBrakeIn) && HlsBrakeIn < 80);
            // x30 while it is still fast (user 11-03: every burn), x10 near the hand-over
            double cap = burn ? (HlsBrakeSpeed > 300 ? 30.0 : 10.0) : cmd.HoldAttitude ? 30.0 : double.PositiveInfinity;
            if (speed <= cap + 0.01) return;
            if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
            KSA.Universe.SetNearestSimulationSpeed(cap);
            if (KSA.Universe.SimulationSpeed > cap + 0.01) KSA.Universe.SetNearestSimulationSpeed(1.0);
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': time warp x{speed:0} -> x{KSA.Universe.SimulationSpeed:0} (HLS lunar braking: {(burn ? "burn" : "turning for the burn")}, burn in {HlsBrakeIn:0} s)"));
        }
        catch (Exception ex)
        {
            Log.Debug($"warp limit (lunar brake): {ex.Message}");
        }
    }

    /// <summary>The turn to the deorbit burn needs the thrusters (12-16: left off after the satellites' release, the ship never turned).</summary>
    private void RcsOnForTurn()
    {
        var fc = Vehicle.FlightComputer;
        if (fc.RCSMode == FlightComputerRCSMode.Enabled) return;
        fc.RCSMode = FlightComputerRCSMode.Enabled;
        Log.Info($"'{Vehicle.Id}': the RCS was off: switched on to turn for the deorbit burn");
    }

    private void LimitWarp(in VehicleState s, PlanetModel planet)
    {
        if (!Config.Current.LimitWarpInFlight) return;
        try
        {
            double speed = KSA.Universe.SimulationSpeed;
            if (speed <= 1.0001) return;
            var d = Guidance.Diag;
            // The pilot waits minutes at 1x for every test: in the air a moderate warp is allowed during the glide
            // (Config.MaxWarpInAir); only the burns, the last kilometres and fast warps in thick air are stopped.
            bool burning = Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover
                               or LandingPhase.EntryBurn or LandingPhase.Boostback or LandingPhase.Correction
                           || s.EngineThrusting;
            bool low = double.IsFinite(d.HeightBottom) && d.HeightBottom < Config.Current.WarpStopHeight;
            // too fast a warp in the air drops to MaxWarpInAir, not to x1 (14:34: x10 at 24 km went to x1 and the pilot
            // had to step it up again); x1 only for the burns and the last kilometres
            // the RCS entry trim too: 12-13 10:57 it ran at x10 (the pilot asked x30, the hold cap left x10), the pulses
            // came out far short of what was counted (6 m/s "used", impact -879 -> -857 km) and the main-engine
            // corrections that followed overshot back and forth (+-100 km per m/s) and kept turning the ship
            bool critical = burning || d.DynamicPressure > 20 && low || Guidance.EntryTrimActive;
            // KSA runs full physics (not rails) inside the atmosphere radius, even in its thinnest top layer, and while
            // any actuator is commanded (holding the deorbit attitude). At x600 those seconds-long steps threw the
            // orbit off (2026-09-30: Pe 148 -> -49 km in 500 s at ~0.4 m/s2 radial, with 0.03-5 Pa, no propellant used)
            // and spun the ship (9 rad/s spikes, 9 t of RCS burnt, Pe 180 -> 164 km). There only a moderate warp.
            double alt = s.Position.Length - planet.Radius;
            // inside KSA's atmosphere radius (+ the ship's size): full physics. In its thinnest top (< 1 Pa, an orbit's
            // perigee) a moderate x50 is fine; x600 there threw the orbit off (entry 70), x4 all orbit long was unusable
            bool inAtmosphere = planet.HasAtmosphere && alt < planet.AtmosphereHeight + 2_000;
            // falling to it: slower and slower before it, as one long step inside is enough to miss the tower (WarpGuard)
            if (planet.HasAtmosphere && !inAtmosphere && Guidance.Phase == LandingPhase.Coast)
            {
                double most = WarpGuard.BeforeTheAir(alt - planet.AtmosphereHeight - 2_000, Vec3.Dot(s.Velocity, s.Position.Normalized()), Config.Current.MaxWarpThinAir);
                if (speed > most + 0.01)
                {
                    if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
                    double to = KSA.Universe.GetNearestQuickSpeed(most);
                    if (to > most + 0.01) to = KSA.Universe.GetNearestQuickSpeed(most / 2.5);
                    KSA.Universe.SetSimulationSpeed(to, false);
                    speed = to;
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': time warp down to x{to:0} before the air ({alt / 1000:0} km, atmosphere top {planet.AtmosphereHeight / 1000:0} km)"));
                }
            }
            // the vacuum attitude hold only counts out of the air: once in it the entry flies (14:15-14:34: a turn that never
            // settled kept "holding the deorbit attitude" down to 24 km, x4 instead of x50 in the thin top)
            bool holdingForDeorbit = Guidance.Phase == LandingPhase.Deorbit && !Guidance.DeorbitDrifting
                                     || Guidance.EntryAttitudeBusy && d.DynamicPressure < 0.01;
            double cap = holdingForDeorbit ? Config.Current.MaxWarpHold
                : d.DynamicPressure < 1 ? Config.Current.MaxWarpThinAir
                : d.DynamicPressure < Config.Current.MaxWarpUpperAirQ ? Config.Current.MaxWarpHold
                : Config.Current.MaxWarpInAir;
            if (!critical && !((inAtmosphere || holdingForDeorbit) && speed > cap + 0.01)) return;
            if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
            if (!critical) KSA.Universe.SetNearestSimulationSpeed(cap);
            if (critical || KSA.Universe.SimulationSpeed > cap + 0.01) KSA.Universe.SetNearestSimulationSpeed(1.0);
            Log.Info($"'{Vehicle.Id}': time warp x{speed:0} -> x{KSA.Universe.SimulationSpeed:0} ({Guidance.Phase}, q {d.DynamicPressure:0.##} Pa, {alt / 1000:0} km"
                     + (inAtmosphere ? $", atmosphere top {planet.AtmosphereHeight / 1000:0} km" : "") + (holdingForDeorbit ? ", holding the deorbit attitude" : "") + ")");
        }
        catch (Exception ex)
        {
            Log.Debug($"warp limit: {ex.Message}");
        }
    }

    /// <summary>Last command sent and site flown to (the flight recorder logs them).</summary>
    public GuidanceCommand LastCommand;
    public Vec3 LastSite;

    private bool _ship;
    private bool? _vacOn;
    private bool _slOn;

    private (Vehicle tower, Part mz)? _catch, _catchPreset;

    /// <summary>The tower the pilot picked for the catch (its vehicle id), "" = automatic: the one at the launch site,
    /// else the nearest one on this body.</summary>
    public string CatchTowerId
    {
        get => _towerId;
        set
        {
            _towerId = value;
            _towerPart = value.Length > 0 && Tower.CatchTower(Vehicle.Orbit.Parent, value) is { } t ? t.mz : null;
        }
    }
    private string _towerId = "";
    private Part? _towerPart;           // the tower itself: its vehicle's name changes when the stack on it takes off

    /// <summary>LAND is bringing this vehicle to that Mechazilla.</summary>
    public bool ComesTo(Part mz) => !_caught && _catch is { } c && ReferenceEquals(c.mz, mz);

    /// <summary>Not a tower to come to: somebody in its arms, a stage or a stack on its mount, or another one on its way to it.</summary>
    private bool TowerTaken((Vehicle tower, Part mz) t)
    {
        if (Tower.IsBusy(t.tower, Vehicle) || PadLaunch.Detect(t.tower)) return true;
        int pad = StarbasePad.PadOf(t.tower);
        if (pad >= 0 && KittenJeb.Game.GroundCrew.GroundOps.Uses(pad)) return true;
        foreach (var ap in Autopilots.Driving())
            if (!ReferenceEquals(ap.Vehicle, Vehicle) && ap.DriverKind == DriverKind.Landing && ap.Landing.ComesTo(t.mz)) return true;
        return false;
    }

    /// <summary>...or a booster that nobody has written down stands on its mount.</summary>
    private bool TowerBlocked((Vehicle tower, Part mz) t, bool ship)
    {
        if (TowerTaken(t)) return true;
        if (!ship || Universe.CurrentSystem == null) return false;
        Vec3 at = KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci), up = at.Normalized();
        if (Tower.CatchPoint(t.tower, t.mz, 0.5, out Vec3 c)) at = c;
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (!v.IsDisposed && !ReferenceEquals(v, Vehicle) && !ReferenceEquals(v, t.tower) && ReferenceEquals(v.Orbit?.Parent, Vehicle.Orbit.Parent) && StarshipControl.IsBooster(v)
                && (KsaBridge.V(v.Orbit!.StateVectors.PositionCci) - at) is var d && d.Length < 300 && d.RejectFrom(up).Length < 14 && v.GetSurfaceSpeed() < 3) return true;
        return false;
    }

    /// <summary>What keeps a tower from catching a ship, for the pilot.</summary>
    private string WhyBlocked((Vehicle tower, Part mz) t)
    {
        if (Tower.IsBusy(t.tower, Vehicle)) return "its arms hold another vehicle";
        foreach (var ap in Autopilots.Driving())
            if (!ReferenceEquals(ap.Vehicle, Vehicle) && ap.DriverKind == DriverKind.Landing && ap.Landing.ComesTo(t.mz)) return $"'{ap.Vehicle.Id}' is coming to it";
        return "its launch mount is not free";
    }

    /// <summary>This tower, or the free one beside it if it is taken. A ship never comes to one with a booster on its mount (user 12-27): false, `why` says it. A booster keeps to its own.</summary>
    private bool FreeTower(List<(Vehicle tower, Part mz)> towers, ref (Vehicle tower, Part mz) pick, ref string why, bool ship, bool log)
    {
        var mz = pick.mz;
        int first = towers.FindIndex(t => ReferenceEquals(t.mz, mz));
        if (first < 0) return true;
        Vec3 at = KsaBridge.V(pick.tower.Orbit.StateVectors.PositionCci);
        var apart = towers.ConvertAll(t => (KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci) - at).Length).ToArray();
        var taken = towers.ConvertAll(t => TowerBlocked(t, ship)).ToArray();
        int k = CatchChoice.Pick(first, apart, taken, ship);
        if (k == first) return true;
        if (k < 0)
        {
            why = "No free tower for a ship: " + string.Join("; ", towers.FindAll(t => (KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci) - at).Length < 5_000).ConvertAll(t => $"'{t.tower.Id}': {WhyBlocked(t)}"));
            return false;
        }
        if (log) Log.Info($"'{Vehicle.Id}': catch tower '{towers[k].tower.Id}': '{pick.tower.Id}' is taken ({WhyBlocked(pick)})");
        pick = towers[k];
        why = "the free tower of the launch site";
        return true;
    }

    /// <summary>Which tower catches this vehicle: the pilot's pick; else the one within 5 km of the launch site (the
    /// old rule); else - no site recorded (a loaded save) or no tower there (the ship of another build, or a site
    /// recorded off the pad) - the nearest catch tower on this body to the site, or to the vehicle.</summary>
    public bool PickCatchTower(out (Vehicle tower, Part mz) pick, out string why, bool log = true)
    {
        pick = default;
        why = "";
        var body = Vehicle.Orbit.Parent;
        bool ship = StarshipControl.IsShip(Vehicle);
        if (CatchTowerId.Length > 0)
        {
            var chosen = _towerPart != null ? Tower.Holding(body, _towerPart) : null;
            chosen ??= Tower.CatchTower(body, CatchTowerId);
            if (chosen != null) { pick = chosen.Value; why = "picked by the pilot"; return !ship || FreeTower(Tower.CatchTowers(body), ref pick, ref why, true, log); }
            Log.Warn($"'{Vehicle.Id}': the catch tower '{CatchTowerId}' is not on this body any more: automatic");
        }
        if (TargetMode != LandingTargetMode.LaunchSite) return false;     // coordinates etc.: the tower at that point
        var towers = Tower.CatchTowers(body);
        if (towers.Count == 0) return false;
        bool hasSite = LaunchSites.TryGet(Vehicle, out var site) && site != null && site.Body == body;
        Vec3 from = hasSite ? KsaBridge.SiteFromLatLon(body, site!.Lat, site.Lon) : KsaBridge.V(Vehicle.Orbit.StateVectors.PositionCci);
        double best = double.PositiveInfinity;
        foreach (var t in towers)
        {
            double d = (KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci) - from).Length;
            if (d < best) { best = d; pick = t; }
        }
        // its own tower is taken: the other one of the same site (12-17: Starbase has two). A ship from a loaded game, with no launch site recorded, too: S61 was sent into B33 (12-27)
        if (ship || hasSite && best < 5_000)
        {
            var own = pick.mz;
            if (!FreeTower(towers, ref pick, ref why, ship, log)) return false;
            if (!ReferenceEquals(pick.mz, own)) return true;
        }
        if (hasSite && best < 5_000) { why = "at the launch site"; return true; }
        why = hasSite ? $"nearest to the launch site, {best / 1000:0.0} km from it" : "no launch site recorded: the nearest one";
        if (log) Log.Info($"'{Vehicle.Id}': catch tower '{pick.tower.Id}': {why}");
        return true;
    }
    private Vec3 _catchSearch;
    private StarshipRecovery _recovery;
    private double _catchDiameter, _catchPinDrop, _padAboveTerrain;
    private double _caughtAt = double.NaN;
    private double _armsWaitSince = double.NaN;
    private bool _armsClosing, _armsPreClose, _caught, _pinsLogged, _betaLogged, _trolleyLogged, _rollLogged;
    private Vec3 _catchSite;
    private readonly SiteGuard _guard = new();
    private bool _frozenLogged;
    private double _rollRef = double.NaN, _rollRefAt = double.NaN;
    private bool _finAligning, _rollSettled;
    private double _finRoll = double.NaN;      // best roll: angle of control +Y from the arms' gap axis (rad)
    private double _restSince = double.NaN;

    /// <summary>
    /// Virtual landing pad of a tower catch: the point under the chopsticks where the vehicle's BOTTOM is when its
    /// catch pins (a few metres below its top) rest on the closed arms. The chopsticks are moved here too: open
    /// on the approach, closed to the vehicle's diameter in the last metres.
    /// </summary>
    private bool TryCatchSite(in VehicleState s, PlanetModel planet, out Vec3 site, out Vec3 armsPoint)
    {
        site = armsPoint = Vec3.Zero;
        _catch ??= Tower.Nearest(_catchSearch, 5_000);
        if (_catch == null) return false;
        if (!Tower.Has(_catch.Value.tower, _catch.Value.mz) && Tower.Follow(Vehicle.Orbit.Parent, _catch.Value.mz, _guard.Known ? _guard.At(planet, s.Time) : _catchSearch) is { } now)
        {
            // the stack on it took off, or was joined there: the tower is another vehicle since (12-27: S55 flew after S56)
            Log.Info($"'{Vehicle.Id}': its tower is '{now.tower.Id}' now (was '{_catch.Value.tower.Id}')");
            _catch = now;
        }
        var (tower, mz) = _catch.Value;
        Vec3 h = KsaBridge.V(Vehicle.BoundingBoxHalfExtentsAsmb);
        Vec3 axisB = KsaBridge.V(Brutal.Numerics.double3.UnitX.Transform(Vehicle.Helm2Body)).Normalized();
        double length = 2 * (System.Math.Abs(axisB.X) * h.X + System.Math.Abs(axisB.Y) * h.Y + System.Math.Abs(axisB.Z) * h.Z);
        // diameter: the smaller cross extent (grid fins / flaps stick out of the box)
        double cross = 2 * System.Math.Min(System.Math.Abs(axisB.X) > 0.7 ? h.Y : h.X, System.Math.Abs(axisB.Z) > 0.7 ? h.Y : h.Z);
        _catchDiameter = System.Math.Clamp(cross, 3, 12);
        // the real hull: the box counts the grid fins (13 m of gap for a 9 m booster left 2 m each side)
        double tank = KsaBridge.TankDiameter(Vehicle);
        if (tank > 3 && tank < 15) _catchDiameter = tank;
        if (_ship && Config.Current.Starship.ShipHullDiameterAtPins > _catchDiameter) _catchDiameter = Config.Current.Starship.ShipHullDiameterAtPins;
        _catchPinDrop = System.Math.Max(length - System.Math.Max(4.0, 0.08 * length), 1);
        // a Super Heavy's catch pins sit just under its grid fins: the fins must pass ABOVE the closed arms (with the
        // pins guessed at 8 % of the length a fin sat on the arms 2.7 m before the "pins" got there, never caught)
        var gf = GridFins.Get(Vehicle);
        if (gf != null && gf.HasFins && gf.Body.Axis.LengthSquared > 0.5)
        {
            Vec3 ax = gf.Body.Axis.Normalized();
            double top = Vec3.Dot(KsaBridge.V(Vehicle.MassToGeometryAsmb), ax) + length / 2;
            double low = double.PositiveInfinity;
            foreach (var f in gf.Fins) low = System.Math.Min(low, Vec3.Dot(f.Position, ax) - 0.5 * System.Math.Sqrt(System.Math.Max(f.Area, 0)));
            double fromTop = top - low + 0.3;
            if (double.IsFinite(fromTop) && fromTop > 1 && fromTop < 0.35 * length)
            {
                double pins = System.Math.Max(length - fromTop, 1);
                if (System.Math.Abs(pins - _catchPinDrop) > 0.1 && !_pinsLogged)
                {
                    _pinsLogged = true;
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': catch pins under the grid fins, {fromTop:0.0} m below the top ({pins:0.0} m above the bottom)"));
                }
                _catchPinDrop = pins;
            }
        }
        if (_ship && Config.Current.Starship.ShipCatchPinsFromTop > 0)
        {
            double pins = System.Math.Max(length - Config.Current.Starship.ShipCatchPinsFromTop, 1);
            if (!_pinsLogged)
            {
                _pinsLogged = true;
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': ship catch pins {Config.Current.Starship.ShipCatchPinsFromTop:0.0} m below the nose ({pins:0.0} m above the bottom of {length:0.0} m)"));
            }
            _catchPinDrop = pins;
        }
        double closed = Tower.ArmsForGap(mz, _catchDiameter + ArmClearance);
        if (!Tower.CatchPoint(tower, mz, closed, out armsPoint)) return false;
        Vec3 up = armsPoint.Normalized();
        site = armsPoint - up * _catchPinDrop;
        if (_ship) site += up * Config.Current.Starship.ShipSeatAboveCatchPoint;
        // The tower is anchored to the ground: keep its catch point in planet-fixed coordinates. In the 04:01 flight the
        // tower's state vectors stopped following the ground 50 m above the catch (the target ran off at the Earth's
        // rotation speed, 360 m/s) - a position that jumps sideways is ignored, the ground-fixed one is used.
        site = _guard.Take(site, planet, s.Time);
        if (_guard.Off > 0)
        {
            armsPoint = site + up * _catchPinDrop;
            if (!_frozenLogged)
            {
                _frozenLogged = true;
                Log.Warn(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': the catch point of '{tower.Id}' is {_guard.Off:0} m from its place on the ground - flying to its ground-fixed catch point"));
            }
        }
        try
        {
            Vec3 towerPos = KsaBridge.V(tower.Orbit.StateVectors.PositionCci);
            _padAboveTerrain = Vec3.Dot(site - towerPos, up) + tower.GetRadarAltitude();
        }
        catch
        {
            _padAboveTerrain = 0;
        }
        if (!_armsPreClose && !_caught)
        {
            double above = _ship ? Config.Current.Starship.ShipCatchHeightAboveMount : Config.Current.Starship.CatchHeightAboveMount;
            double goal = Tower.TrolleyForClearance(tower, mz, site, above);
            if (double.IsFinite(goal))
            {
                Tower.Drive(mz, "Lift", goal);
                if (!_trolleyLogged)
                {
                    _trolleyLogged = true;
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': chopsticks to the catch height: {(_ship ? "ship" : "booster")} bottom {above:0} m above the launch mount (trolley {goal:0.000})"));
                }
            }
        }
        DriveArms(s, planet, site, closed);
        _catchSite = site;
        // the precise terminal phase starts ABOVE the arms (its body below the pins passes between them): a booster still
        // off-centre then walks over with its whole body above the chopsticks and comes down between them (13:31: terminal
        // at 66 m, 13.9 m off, onto a chopstick). No holding / climbing rule: that broke a working catch (entry 43).
        // a ship: lower, more like the booster's direct descent - stopping with its whole 51 m body above the arms (50 m)
        // left ~13 s of slow creeping down (the pilot: "too much hover, almost a suicide burn"); the open arms let its
        // lower body in
        double gateAbove = _ship ? Config.Current.Starship.ShipCatchGateAboveArms : Config.Current.Starship.CatchGateAboveArms;
        if (_catchPinDrop > 1 && (_ship ? System.Math.Abs(Guidance.Settings.GateHeight - (_catchPinDrop + gateAbove)) > 0.5
                                        : Guidance.Settings.GateHeight < _catchPinDrop + gateAbove - 0.5))
        {
            var gs2 = Guidance.Settings.Clone();
            gs2.GateHeight = System.Math.Max(_catchPinDrop + gateAbove, 8);
            Guidance.Settings = gs2;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': terminal phase from {gs2.GateHeight:0} m above the catch (booster fully above the arms)"));
        }
        // a ship checks before it goes in, like the booster: closing on a ship 2.5-4 m off the arms hit it and turned it
        // 80-90 deg (10-03 drops). Above the arms it stops and centres (engines + RCS) until within the tolerance, then
        // comes down; the arms only shut on a centred ship
        if (_ship && Config.Current.Starship.ShipCatchEntryGate && Guidance.Settings.CatchEntryHeight <= 0 && _catchPinDrop > 1)
        {
            var cs = Guidance.Settings.Clone();
            // the gate is just above the arms: off-centre below it the lower body already hits an arm (17:17 drop)
            cs.CatchEntryHeight = _catchPinDrop + Config.Current.Starship.ShipCatchEntryHeight;
            cs.CatchLateralTolerance = Config.Current.Starship.ShipCatchEntryTolerance;
            Guidance.Settings = cs;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': ship catch gate: centred within {cs.CatchLateralTolerance:0.0} m before going below {cs.CatchEntryHeight + 3:0} m above the catch; the arms shut only then"));
        }
        // steered from where it will be (it went 5 - 6 m too far in on every catch, 12-27), and nothing of it below the top of the arms until it is over the gap between them
        if (!_ship && Config.Current.Starship.BoosterSteerAhead && !Guidance.Settings.SteerAhead && _catchPinDrop > 1)
        {
            var cs = Guidance.Settings.Clone();
            cs.SteerAhead = true;
            cs.CatchEntryHeight = _catchPinDrop + 5;
            cs.CatchLateralTolerance = Config.Current.Starship.BoosterOverTheGap;
            cs.GateHeight = System.Math.Max(cs.GateHeight, _catchPinDrop + 15);
            Guidance.Settings = cs;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': steered ahead of itself into the arms; from {cs.CatchEntryHeight + 3:0} m above the catch only within {cs.CatchLateralTolerance:0.0} m of the middle; its middle is thrown {KsaBridge.SwingArm(Vehicle, s.BottomOffset):0.0} m a radian"));
        }
        if (Guidance.Settings.SteerAhead) Guidance.Settings.SwingArm = KsaBridge.SwingArm(Vehicle, s.BottomOffset);          // as heavy as it is now
        // optional (off): the catches that worked (03:24, 03:41) came down 2-3 m off and let the closing arms centre it
        if (!_ship && Config.Current.Starship.CatchEntryGate && Guidance.Settings.CatchEntryHeight <= 0 && _catchPinDrop > 1)
        {
            // the booster's body below the pins passes between the arms: the precise (terminal) phase starts above that
            var cs = Guidance.Settings.Clone();
            cs.CatchEntryHeight = _catchPinDrop + 5;
            cs.CatchLateralTolerance = Config.Current.Starship.CatchEntryTolerance;
            cs.GateHeight = System.Math.Max(cs.GateHeight, _catchPinDrop + 15);
            Guidance.Settings = cs;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': between the arms from {cs.CatchEntryHeight:0} m above the catch: centred within {cs.CatchLateralTolerance:0.0} m first, terminal phase from {cs.GateHeight:0} m"));
        }
        return true;
    }

    private void DriveArms(in VehicleState s, PlanetModel planet, Vec3 site, double closed)
    {
        if (_catch == null) return;
        var mz = _catch.Value.mz;
        Vec3 up = site.Normalized();
        double hBottom = Vec3.Dot(s.Position - site, up) - s.BottomOffset;
        double lateral = (s.Position - site).RejectFrom(up).Length;
        // what can hit an arm is the offset ACROSS the gap (from one chopstick towards the other); along the arms
        // (towards / away from the tower) the pins just land further in or out (12:08: 4-6 m off along them, the arms
        // never shut and it was not caught)
        Vec3 toTowerA = Tower.TowardsTower(_catch.Value.tower, mz, site);
        double across = lateral, along = 0;
        if (toTowerA.LengthSquared > 0.5)
        {
            Vec3 rel = (s.Position - site).RejectFrom(up);
            along = System.Math.Abs(Vec3.Dot(rel, toTowerA));
            across = System.Math.Abs(Vec3.Dot(rel, Vec3.Cross(up, toTowerA).Normalized()));
        }
        bool armsFit = across < (Config.Current.Starship.CatchEntryGate ? 1.0 : 3.0) && along < 8.0;
        var cfg = Config.Current.Starship;
        if (_ship)
        {
            double railsGoal = 0;
            double openNow = Tower.ArmsForGap(mz, _catchDiameter + Config.Current.Starship.ShipCatchOpenGap);
            bool armsOpen = System.Math.Abs(Tower.Current(mz, "ArmLeft") - openNow) < 0.01 && System.Math.Abs(Tower.Current(mz, "ArmRight") - openNow) < 0.01;
            if (!_railsCycled && armsOpen && !_armsPreClose)
            {
                if (double.IsNaN(_railsCycleAt)) { _railsCycleAt = s.Time; Log.Info($"'{Vehicle.Id}': landing rails up and down once on the open arms"); }
                if (s.Time - _railsCycleAt < 1.5) railsGoal = 1;
                else { _railsCycled = true; Tower.ReapplyClips(mz); }
            }
            if (_caught && Tower.Seated(Vehicle)) { var (left, right, _) = Game.GroundCrew.ArmsLogic.Bearing(false); Tower.DriveRails(mz, left, right); }          // up under its pins, each arm's by itself
            else Tower.Drive(mz, "Rails", railsGoal);
        }
        bool descending = Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover;
        // 1) early: close in round the booster while it is still coming down (a few metres of room each side)
        // a ship: not before its aft flaps are below the arms (closing in at 30 m the arms met the aft flaps and twisted
        // the ship 50 deg, belly onto an arm - 10-03 drop test); its forward flaps sit above the pins
        double preCloseHeight = _ship ? cfg.ShipCatchPreCloseHeight : cfg.CatchPreCloseHeight;
        double Open() => Tower.ArmsForGap(mz, _catchDiameter + (_ship ? cfg.ShipCatchOpenGap : 14));
        double Pre() => Tower.ArmsForGap(mz, _catchDiameter + (_ship ? cfg.ShipCatchPreCloseGap : cfg.CatchPreCloseGap));
        if (_armsJam && ArmsJammed(hBottom, s, site, Open(), Pre())) return;
        if (!_armsPreClose && descending && hBottom < preCloseHeight && lateral < (cfg.CatchEntryGate ? 1.5 : 5.0))
        {
            if (ArmsJammed(hBottom, s, site, Open(), Pre())) return;
            _armsPreClose = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': chopsticks closing in ({hBottom:0.0} m above the catch, {lateral:0.0} m off)"));
        }
        // 2) the last metres: shut them to the hull, as tight as the real ones (they touch the booster)
        double closeHeight = _ship ? cfg.ShipCatchCloseHeight : cfg.CatchCloseHeight;
        // a ship: they shut at the close height whatever the offset - closing, they push it to the centre
        double rollErrNow = _ship ? StarshipControl.RollErrorDeg(Vehicle) : double.NaN;
        // centred ACROSS the gap only: along the arms the pins just sit further out (10-05 17:10: 5.4-6.5 m out, 0.6-1 m
        // across, the arms waited for the total offset and shut 8.5 m below the catch - on the nose)
        // ... and within ShipCatchCloseAcross: closing at 1.5-1.8 m across (0.8 m of room each side) the arm hit the hull, bounced
        // it up, out and 9 deg round (10-08 19:34 drop); the clean catches shut at 0.0-0.6 m
        bool shipCentred = across < System.Math.Min(cfg.ShipCatchEntryTolerance * 1.2, cfg.ShipCatchCloseAcross);
        double alongSigned = toTowerA.LengthSquared > 0.5 ? -Vec3.Dot((s.Position - site).RejectFrom(up), toTowerA) : 0;   // + = out
        // ...but not on the tower side: the closing arms shoved a ship 6.2 m in towards the tower on to -16 m, its sideways
        // control frozen (10-08 17:34 drop test). Out along the arms they still shut up to 8 m (10-05 17:10).
        bool shipAlongOk = alongSigned > -cfg.ShipCatchArmsInwardTolerance && along < 8.0;
        if (!_armsClosing && descending && hBottom < closeHeight && (_ship ? (!cfg.ShipCatchEntryGate || shipCentred) && shipAlongOk : armsFit))
        {
            _armsClosing = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': chopsticks closing to the hull ({hBottom:0.0} m above the catch, {across:0.0} m across the gap, {along:0.0} m along the arms; {alongSigned:+0.0;-0.0} m outwards)"));
            // where the landing rails are against the catch point (user 10-13: it lands well in towards the tower, not
            // between the rails)
            if (toTowerA.LengthSquared > 0.5)
            {
                var rails = Tower.RailPoints(_catch.Value.tower, mz);
                if (rails.Count > 0)
                {
                    Vec3 acr = Vec3.Cross(up, toTowerA).Normalized();
                    var sb = new System.Text.StringBuilder();
                    foreach (Vec3 r in rails)
                    {
                        Vec3 d = r - site;
                        sb.Append(string.Create(CultureInfo.InvariantCulture, $" ({-Vec3.Dot(d, toTowerA):0.0} out, {Vec3.Dot(d, acr):0.0} acr, {Vec3.Dot(d, up) - _catchPinDrop:0.0} up)"));
                    }
                    Log.Info($"'{Vehicle.Id}': RAILS vs catch point:{sb}");
                }
            }
        }
        // a ship centred across the gap but a little too far in towards the tower for the arms: it hovers at the close
        // height while the centring takes it out, instead of sinking on - the arms waited at 3.1 m in (tolerance 3) while
        // it went 2 m below the catch point, and they caught it 3 m up the hull, near the nose (10-20 23:47)
        bool waitArms = _ship && descending && !_armsClosing && !_caught && hBottom < closeHeight + 1
                        && (!cfg.ShipCatchEntryGate || shipCentred) && !shipAlongOk && along < 8.0;
        if (waitArms && double.IsNaN(_armsWaitSince))
        {
            _armsWaitSince = s.Time;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': holding at the arms ({hBottom:0.0} m above the catch): {-alongSigned:0.0} m in towards the tower, the arms shut within {cfg.ShipCatchArmsInwardTolerance:0.0} m"));
        }
        Guidance.HoldForArms = waitArms && s.Time - _armsWaitSince < 20;
        if (_ship) CatchDiag(s, planet, site, up, toTowerA, hBottom, mz);
        // the burn's sideways law, every term, from ignition (10-06 04:28: it braked the walk from 1.5 s after ignition and
        // the logs could not say which term asked for it)
        if (_ship && Guidance.Phase == LandingPhase.LandingBurn && (s.Time - _burnDiagAt >= 0.25 || s.Time < _burnDiagAt))
        {
            _burnDiagAt = s.Time;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': BURNDIAG h {hBottom:0} | {Guidance.BurnLawDiag}"));
        }
        // a ship: wide open while its aft flaps pass the arms (ShipCatchOpenGap)
        double open = Open();
        // a ship comes in 2-3 m off: with 3 m of room its hull caught on a closing arm 6 m up and hung there (test 11)
        double pre = Pre();
        // the ship between the closing arms: no more corrections, the arms centre it (the pilot: it kept correcting there)
        Guidance.FreezeLateral = _ship && _armsClosing && !_caught && Config.Current.Starship.ShipFreezeLateralInArms;
        // the pilot: every catch pin exactly on its chopstick - not in before the pins face the arms
        double rollErr = _ship ? StarshipControl.RollErrorDeg(Vehicle) : double.NaN;
        Guidance.CatchAlignHold = _ship && cfg.ShipCatchEntryGate && cfg.ShipCatchRollHold && !_caught && double.IsFinite(rollErr) && System.Math.Abs(rollErr) > cfg.ShipCatchRollTolerance;
        double goal = _armsClosing ? closed : _armsPreClose ? pre : open;
        if (_ship && _armsPreClose && !_armsClosing && cfg.ShipProgressiveArms)
        {
            double f = MathUtil.Clamp(hBottom / System.Math.Max(preCloseHeight, 1), 0, 1);
            goal = Tower.ArmsForGap(mz, _catchDiameter + ArmClearance + (cfg.ShipCatchPreCloseGap - ArmClearance) * f);
        }
        // caught ship: the arms finish closing round the hull (not touching: shut onto it they crushed a ship, test 9)
        if (_caught && _ship) goal = Tower.ArmsForGap(mz, _catchDiameter + cfg.ShipCaughtArmClearance);

        bool follow = _ship ? cfg.ShipArmsFollowShip : cfg.BoosterArmsFollow;
        // caught booster: the arms stay where they shut - moving under the pinned booster they rammed a grid fin
        if (follow && !_ship && _caught && !double.IsNaN(_armGoalL) && !double.IsNaN(_armGoalR))
        {
            Tower.Drive(mz, "ArmLeft", _armGoalL);
            Tower.Drive(mz, "ArmRight", _armGoalR);
            return;
        }
        if (follow && (_armsPreClose || _caught))
        {
            Vec3 acrossAx = Vec3.Cross(up, toTowerA.LengthSquared > 0.5 ? toTowerA : Vec3.Zero);
            Vec3 leftPos = Tower.ArmPosition(_catch.Value.tower, mz, "ArmLeft");
            if (acrossAx.LengthSquared > 0.5 && leftPos.IsFinite)
            {
                acrossAx = acrossAx.Normalized();
                double sideL = System.Math.Sign(Vec3.Dot((leftPos - site).RejectFrom(up), acrossAx));
                double d = MathUtil.Clamp(Vec3.Dot((s.Position - site).RejectFrom(up), acrossAx), -3, 3) * (sideL == 0 ? 1 : sideL);
                // once shutting, each arm keeps the offset the ship had then: chasing it, the arm that touched it pushed it
                // further and followed again - 4 m sideways and a bounce at the pins (10-13 08:31 drop)
                // (the ship only: the booster keeps centring itself after the arms start shutting - latched 2.3 m off, the
                // far arm stood 2.3 m inside its hull once it had centred and crushed it, 10-13 09:12 flight)
                double dNow = d;
                if (_ship && (_armsClosing || _caught))
                {
                    // ...and again where it is held once caught (it no longer moves): the arms then shut round it, each on
                    // its own side - set while still descending it had drifted 0.5-0.8 m (10-13 08:46 drop)
                    if (double.IsNaN(_armOffsetLatched) || _caught && !_armLatchedAtCatch)
                    {
                        _armOffsetLatched = d;
                        _armLatchedAtCatch = _caught;
                    }
                    if (_caught && Tower.Seating(Vehicle)) _armOffsetLatched = dNow;          // it comes to the middle by itself: each arm keeps by its side
                    d = _armOffsetLatched;
                }
                double gapNow = GapOf(goal, mz);
                if (double.IsFinite(gapNow) && sideL != 0)
                {
                    // each arm half the gap from the SHIP's axis (d = how far the ship sits towards the left arm), never
                    // closer to the hull than 0.1 m. The limit was measured from the catch point: an arm on the far side of
                    // an off-centre ship could not come in to it and stood 1 m off the hull (user 10-13: "no abrazan bien")
                    double half = System.Math.Max(gapNow / 2, _catchDiameter / 2 + (_ship ? 0.1 : 0.5));
                    // never closer than 0.1 m to the hull where it is NOW: the latched offset only stops the arms chasing it
                    // in; if it moves towards an arm, that arm opens (a booster centring itself after a latched 2.3 m was
                    // crushed by the far arm, 10-13 09:12 flight)
                    double minArm = _catchDiameter / 2 + 0.1;
                    double distL = System.Math.Max(half + d, minArm + dNow), distR = System.Math.Max(half - d, minArm - dNow);
                    double fL = Tower.ArmsForGap(mz, 2 * System.Math.Max(distL, 0.5));
                    double fR = Tower.ArmsForGap(mz, 2 * System.Math.Max(distR, 0.5));
                    fL = LazyArm(false, fL, open, s.Time);
                    fR = LazyArm(true, fR, open, s.Time);
                    Tower.Drive(mz, "ArmLeft", fL);
                    Tower.Drive(mz, "ArmRight", fR);
                    _armGoalL = fL;
                    _armGoalR = fR;
                    return;
                }
            }
        }
        Tower.Drive(mz, "ArmLeft", LazyArm(false, goal, open, s.Time));
        Tower.Drive(mz, "ArmRight", LazyArm(true, goal, open, s.Time));
        _armGoalL = _armGoalR = goal;
    }
    /// <summary>Where each chopstick was last sent (clip fraction).</summary>
    private double _armGoalL = double.NaN, _armGoalR = double.NaN, _armOffsetLatched = double.NaN;
    private bool _armLatchedAtCatch, _armProbeDone, _censusLowDone, _railsCycled;
    private double _railsCycleAt = double.NaN;

    private double _catchDiagAt = double.NegativeInfinity;
    private long _slowLogAt, _stepSummaryAt;
    private double _stepMaxMs;
    private int _stepSlowCount;

    /// <summary>Guidance steps long enough to be felt as a hitch (re-entry stutter, 10-06): logged with what the step
    /// predicted and how long KSA's atmosphere and terrain calls took inside it; a summary every 10 s.</summary>
    private void StepTiming(long t0, long p0, long st0, long dc0, long dt0, long tc0, long tt0)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double ms = (now - t0) * f;
        _stepMaxMs = System.Math.Max(_stepMaxMs, ms);
        if (ms > 12) _stepSlowCount++;
        if (ms > 12 && (now - _slowLogAt) * f > 500)
        {
            _slowLogAt = now;
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': SLOWSTEP {ms:0.0} ms in {Guidance.Phase}: {KittenJeb.Core.Physics.TrajectoryPredictor.TotalPredicts - p0} predictions, {KittenJeb.Core.Physics.TrajectoryPredictor.TotalSteps - st0} steps, density {KsaBridge.DensityCalls - dc0} calls {(KsaBridge.DensityTicks - dt0) * f:0.0} ms, terrain {KsaBridge.TerrainCalls - tc0} calls {(KsaBridge.TerrainTicks - tt0) * f:0.0} ms"));
        }
        if (_stepSummaryAt == 0) _stepSummaryAt = now;
        if ((now - _stepSummaryAt) * f > 10000)
        {
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': STEPTIME last 10 s: slowest {_stepMaxMs:0.0} ms, {_stepSlowCount} steps over 12 ms ({Guidance.Phase})"));
            _stepSummaryAt = now;
            _stepMaxMs = 0;
            _stepSlowCount = 0;
        }
    }
    private double _burnDiagAt = double.NegativeInfinity;

    /// <summary>Ship catch diagnosis, 4 Hz in the last 150 m: where the ship is against the catch point in the arms' frame
    /// (out = away from the tower, across = from one chopstick to the other), how it moves and leans, its roll, what the
    /// guidance commands and where each arm stands against the hull.</summary>
    private void CatchDiag(in VehicleState s, PlanetModel planet, Vec3 site, Vec3 up, Vec3 toTower, double hBottom, Part mz)
    {
        // (only near the tower: from orbit hBottom is hugely negative and it logged every tick under time warp, 10-04)
        if (hBottom > 150 || hBottom < -60 || toTower.LengthSquared < 0.5 || (s.Position - site).RejectFrom(up).Length > 2000) return;
        // what the ship touches near the tower, and where the arms REALLY are (render meshes, not the clip value): the
        // 10-15 flight's ship stopped dead at 37.9 m with the arms "open" by the log, the replay on a clean tower did not
        if (hBottom < 100)
        {
            PartFailureLog.Watch(Vehicle);
            PartFailureLog.Watch(_catch!.Value.tower);
        }
        if (!_censusLowDone && hBottom < 39.5)
        {
            _censusLowDone = true;
            Tower.CensusRequested = true;     // at the height where the 10-15 ships stopped dead
        }
        if (!_armProbeDone && hBottom < 60)
        {
            _armProbeDone = true;
            try
            {
                var tw = _catch!.Value.tower;
                Tower.CensusRequested = true;
                // before the ship goes down into the arms: every collision shape of the tower where its part is now
                // (the census on this step still shows them as they were)
                int nc = Tower.ReapplyClips(mz), nr = Tower.ForceColliderRefresh(tw);
                Log.Info($"'{Vehicle.Id}': chopstick clips re-posed ({nc}) and tower collision shapes re-placed ({nr}) before the arms");
                var (gl, gr) = Tower.MeasureArmGap(tw, mz, 0);
                var sb = new System.Text.StringBuilder();
                foreach (double sd in new[] { 0.0, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12 })
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $" {sd:0}:{Tower.MeasureTopAt(tw, mz, sd):0.00}/{Tower.MeasureTopAt(tw, mz, -sd):0.00}"));
                Log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"'{Vehicle.Id}': ARMPROBE h {hBottom:0} | clips arms L {Tower.Current(mz, "ArmLeft"):0.000} R {Tower.Current(mz, "ArmRight"):0.000} trolley {Tower.Current(mz, "Lift"):0.000} rails {Tower.Current(mz, "Rails"):0.00} | table gap {Tower.GapAt(mz, Tower.Current(mz, "ArmLeft")):0.00} m | rays from the catch point: to L {gl:0.00} R {gr:0.00} m | first surface below (m above the catch point) at side +L/-R:{sb} | tower busy {Tower.Busy(tw)} ({Tower.SequenceStatus(tw)})"));
            }
            catch (Exception ex) { Log.Debug($"arm probe: {ex.Message}"); }
        }
        if (s.Time - _catchDiagAt < 0.25 && s.Time >= _catchDiagAt) return;
        _catchDiagAt = s.Time;
        try
        {
            Vec3 outAx = (-toTower).RejectFrom(up).Normalized();
            Vec3 acrAx = Vec3.Cross(up, outAx).Normalized();
            Vec3 rel = (s.Position - site).RejectFrom(up);
            Vec3 vRel = s.Velocity - planet.SurfaceVelocity(s.Position);
            Vec3 ax = s.ThrustAxis.IsFinite && s.ThrustAxis.LengthSquared > 0.5 ? s.ThrustAxis.Normalized() : up;
            double tilt = Vec3.Angle(ax, up) * MathUtil.Rad2Deg;
            // room between the hull and each arm's inner face (m; < 0 = pressing on it), from each arm's own gap
            // (the arms close separately, centred on the ship) and the side it stands on (its pivot)
            double aL = Tower.Current(mz, "ArmLeft"), aR = Tower.Current(mz, "ArmRight");
            Vec3 pivL = Tower.ArmPosition(_catch.Value.tower, mz, "ArmLeft");
            double sideL = pivL.IsFinite ? System.Math.Sign(Vec3.Dot((pivL - site).RejectFrom(up), acrAx)) : 0;
            double shipAcr = Vec3.Dot(rel, acrAx), r = _catchDiameter / 2;
            double clrL = sideL == 0 ? double.NaN : GapOf(aL, mz) / 2 - sideL * shipAcr - r;
            double clrR = sideL == 0 ? double.NaN : GapOf(aR, mz) / 2 + sideL * shipAcr - r;
            string arms = _caught ? "caught" : _armsClosing ? "closing" : _armsPreClose ? "pre" : "open";
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': CATCHDIAG {Guidance.Phase} h {hBottom:0.0} m, vUp {Vec3.Dot(vRel, up):0.0}, out {Vec3.Dot(rel, outAx):+0.00;-0.00} acr {Vec3.Dot(rel, acrAx):+0.00;-0.00} m, vOut {Vec3.Dot(vRel, outAx):+0.00;-0.00} vAcr {Vec3.Dot(vRel, acrAx):+0.00;-0.00}, "
                + $"tilt {tilt:0.0} deg (out {Vec3.Dot(ax, outAx) * MathUtil.Rad2Deg:+0.0;-0.0} acr {Vec3.Dot(ax, acrAx) * MathUtil.Rad2Deg:+0.0;-0.0}), thr {s.CurrentThrottle:0.00} cmd {Guidance.Diag.CommandThrottle:0.00}/{Guidance.Diag.CommandTiltDeg:0.0} deg, "
                + $"roll {StarshipControl.RollErrorDeg(Vehicle):0.0} deg, arms {arms} L {aL:0.000} R {aR:0.000} (room L {clrL:0.00} R {clrR:0.00} m, left arm on {(sideL > 0 ? "+acr" : sideL < 0 ? "-acr" : "?")}), "
                + $"RCS {Control.TranslationFlags}, hold {Guidance.CatchAlignHold}/{Guidance.FreezeLateral}, status {Guidance.Diag.Status}"));
        }
        catch { }
    }

    /// <summary>The gap (m) an arm position stands for, by search over ArmsForGap (closing branch); NaN if unknown.</summary>
    private double GapOf(double armFrac, Part mz)
    {
        double lo = _catchDiameter * 0.5, hi = _catchDiameter + 30;
        double flo = Tower.ArmsForGap(mz, lo), fhi = Tower.ArmsForGap(mz, hi);
        if (!double.IsFinite(flo) || !double.IsFinite(fhi) || System.Math.Abs(fhi - flo) < 1e-6) return double.NaN;
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + hi), fm = Tower.ArmsForGap(mz, mid);
            if ((fm - armFrac) * (flo - armFrac) > 0) { lo = mid; flo = fm; } else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>The state the guidance sees on a tower catch: heights relative to the virtual pad, contact when
    /// the pins sit on the closed arms.</summary>
    private VehicleState CatchState(in VehicleState s, PlanetModel planet, Vec3 site)
    {
        var t = s;
        // a ship falls belly-first: its drag prior is the belly-on drag, whatever it points at in vacuum
        if (_ship && StarshipControl.TryBelly(Vehicle, out Vec3 bellyBody) && s.Mass > 0)
        {
            // x ShipDragPriorScale: with the box frozen (87) KSA's real drag came out 10-15 % under the box x measured curve
            // (18:52 flight: 1060-1080 m2 at 53 deg for 1247 expected, 1271 at 67.6 for 1411): the entry was planned short
            // of drag and flew 62 km long
            try { t.BallisticPrior = KsaBridge.KsaDragArea(Vehicle, KsaBridge.D(bellyBody)) / s.Mass * Config.Current.Starship.ShipDragPriorScale; }
            catch { }
        }
        // the ship plans and flies its burn with one Raptor's floor (the simulator's MinThrottle): KSA's 0.5 % idle left the
        // flip without gimbal thrust
        if (_ship) t.MinThrottle = System.Math.Max(t.MinThrottle, Config.Current.Starship.ShipMinThrottle);
        if (_catch == null) return t;
        t.RadarAltitude = s.RadarAltitude - _padAboveTerrain;
        Vec3 up = site.Normalized();
        double hBottom = Vec3.Dot(s.Position - site, up) - s.BottomOffset;
        double arms = Tower.Current(_catch.Value.mz, "ArmLeft");
        double closed = Tower.ArmsForGap(_catch.Value.mz, _catchDiameter + ArmClearance);
        Vec3 vRel = s.Velocity - planet.SurfaceVelocity(s.Position);
        bool armsShut = !double.IsNaN(arms) && System.Math.Abs(arms - closed) < 0.03;
        // a booster's arms each stop at its hull (BoosterArmsFollow): shut = both closing and where they were sent
        // (a ship too: with each arm on its own side of an off-centre ship the left arm alone never matched the symmetric
        // fraction and a ship fell 19 m between the arms before "caught", 10-13 drop)
        if ((_ship ? Config.Current.Starship.ShipArmsFollowShip : Config.Current.Starship.BoosterArmsFollow) && _armsClosing && !double.IsNaN(_armGoalL))
        {
            double armR = Tower.Current(_catch.Value.mz, "ArmRight");
            armsShut = !double.IsNaN(arms) && !double.IsNaN(armR) && System.Math.Abs(arms - _armGoalL) < 0.03 && System.Math.Abs(armR - _armGoalR) < 0.03;
        }
        // held up by the arms (something of it sits on them): not moving on less thrust than its weight
        double g = planet.Gravity(s.Position).Length;
        bool supported = armsShut && hBottom < 4 && vRel.Length < 0.4 && s.CurrentThrottle * s.MaxThrust < 0.85 * s.Mass * g;
        if (!supported) _restSince = double.NaN;
        else if (double.IsNaN(_restSince)) _restSince = s.Time;
        bool resting = supported && s.Time - _restSince > 1.5;
        // the ship comes down onto the arms at ~4 m/s as the real one (they stop it): its pins at the arms = caught
        // a ship: caught at the first touch on the arms' top (it stopped at 0.6 m, the guidance kept pushing, it slid 1.3 m
        // sideways off one arm and the other swept 2.7 m in after it - 10-13 09:27 drop)
        double caughtBelow = _ship ? Config.Current.Starship.ShipCaughtBelow : 0.4;
        if (_caught || armsShut && hBottom < caughtBelow && vRel.Length < (_ship ? 6.0 : 2.5) || resting)
        {
            if (!_caught)
            {
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': CAUGHT by the tower ({hBottom:0.00} m, {vRel.Length:0.0} m/s)"));
                Tower.OnCaught(_catch.Value.tower, _catch.Value.mz, Vehicle, s.BottomOffset, _catchDiameter, hBottom);
                Game.Econ.Fleet.Caught(Vehicle.Id, StarshipControl.IsBooster(Vehicle));
            }
            if (!_caught) _caughtAt = s.Time;
            _caught = true;
            t.Contact = true;
            // a ship settles onto the arms: lowered a little more after its pins reach them, then held still
            if (_ship)
            {
                var cs2 = Config.Current.Starship;
                Tower.SetHeldSpeed(Vehicle, s.Time - _caughtAt < cs2.ShipCatchSettleTime ? -cs2.ShipCatchSettleSpeed : 0);
            }
        }
        else
        {
            t.Contact = false;      // standing on the arms is the only contact that counts
        }
        return t;
    }

    private bool _vacOut;                    // a vacuum Raptor of the ship does not work
    private int _slOut;                      // so many of its sea-level ones
    private bool _shipRolled;

    /// <summary>
    /// Raptors of the ship that are out for good (user 12-27: it should be able to land on two, with more risk). The two left push off the middle and KSA leans the ship for it by itself:
    /// the guidance must not take that lean for a push aside, as in the hand-over before the catch. One shut on purpose for the catch is lit again when another fails.
    /// </summary>
    private void ShipEnginesOut(in VehicleState s)
    {
        if (_hls || _caught) return;
        try
        {
            bool landing = Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover;
            if (landing && !_shipRolled) { _shipRolled = true; EngineModes.Fail(Vehicle, EngineRisk.Dice, r => Game.Poll.Flaws.Chance(Vehicle, r, EngineRisk.ShipLanding, true)); }
            var sl = new System.Collections.Generic.List<EngineController>();
            bool vacOut = false;
            foreach (EngineController e in Vehicle.Parts.Own<EngineController>())
            {
                if (e.Parent?.FullPart?.Template.Id is not { } id || !id.StartsWith("KJV3_R3", StringComparison.Ordinal) || e.Rockets.Length != 1) continue;
                if (id.Contains("_VAC", StringComparison.Ordinal)) vacOut |= EngineModes.Dead(e); else sl.Add(e);
            }
            _vacOut = vacOut;
            if (!landing || sl.Count != 3) return;
            int dead = sl.FindAll(EngineModes.Dead).Count;
            if (dead == _slOut || dead == 3) return;
            _slOut = dead;
            foreach (EngineController e in sl) if (!e.IsActive && !EngineModes.Dead(e)) { EngineModes.Trim(e, 1); e.SetIsActive(Vehicle, true); }
            double3 mid = default, stay = default, com = Vehicle.CenterOfMassAsmb;
            foreach (EngineController e in sl) { double3 p = Pivot(e) - com; mid += p / 3; if (!EngineModes.Dead(e)) stay += p / (3 - dead); }
            _shipOff = sl.Find(EngineModes.Dead);
            _hand = new();
            _hand.Without(s.Time, (stay.Y, stay.Z), (mid.Y, mid.Z), -mid.X);
            Log.Warn(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': {dead} of 3 sea-level Raptors out in {Guidance.Phase}, {Guidance.Diag.HeightBottom:0} m above the catch: it goes on with {3 - dead}, leaning {Vec3.Angle(_hand.Push(1), _hand.Push(0)) * MathUtil.Rad2Deg:0.0} deg for it"));
        }
        catch (Exception ex) { Log.Debug($"ship engines out: {ex.Message}"); }
    }

    private EngineController? _shipOff;
    private EngineHandover _hand = new();
    private bool _onThree;                   // told once that it stays on three

    private Vec3 FromBody(Vec3 b) => KsaBridge.V(new double3(b.X, b.Y, b.Z).Transform(Vehicle.GetBody2Cci()));

    /// <summary>The ship's last metres into the chopsticks on two engines, as the real one (user 12-27): once it stands over the catch and two can hold it well, the third fades
    /// out while the others take over. The one along the arms goes, never one that leaves the push off to a chopstick. See EngineHandover: KSA leans the ship for it by itself.</summary>
    private void ShipOnTwo(in VehicleState s, PlanetModel planet, Vec3 site, ref GuidanceCommand cmd)
    {
        var cfg = Config.Current.Starship;
        if (!cfg.RealEngineSequence || _hls || _catch == null && !_sea && !_onItsOwn || _caught) return;
        try
        {
            if (_shipOff == null)
            {
                double h = Guidance.Diag.HeightBottom;
                if (_onThree || Guidance.Phase != LandingPhase.Terminal || !(h < cfg.ShipHandoverHeight)) return;
                Vec3 up = s.Position.Normalized(), v = s.Velocity - planet.SurfaceVelocity(s.Position);
                double down = System.Math.Max(-Vec3.Dot(v, up), 0), side = v.RejectFrom(up).Length, g = planet.Gravity(s.Position).Length;
                if (h < cfg.ShipHandoverLowest)
                {
                    _onThree = true;
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': on three Raptors to the catch: not steady in time for two ({Guidance.Diag.LateralDistance:0.0} m off, {side:0.0} m/s aside, {down:0.0} m/s down)"));
                    return;
                }
                double full = s.ThrustCap > 0.05 ? s.MaxThrust / s.ThrustCap : s.MaxThrust, two = full * 2 / 3 / System.Math.Max(s.Mass, 1);
                if (!(Guidance.Diag.LateralDistance < 2.5) || side > 1.5 || two < 1.6 * g || g + down * down / (2 * System.Math.Max(h, 1)) > 0.7 * two) return;
                var lit = new System.Collections.Generic.List<EngineController>();
                foreach (EngineController e in Vehicle.Parts.Own<EngineController>()) if (e.IsActive && e.Rockets.Length == 1) lit.Add(e);
                if (lit.Count != 3) return;
                var at = lit.ConvertAll(Pivot);
                double3 mid = (at[0] + at[1] + at[2]) / 3, com = Vehicle.CenterOfMassAsmb;
                double3 o = KsaBridge.D(Outward(site)).Transform(Vehicle.GetBody2Cci().Inverse());
                int pick = 0; double most = -1;
                for (int i = 0; i < 3; i++) { double along = System.Math.Abs(double3.Dot(at[i] - mid, o)); if (along > most) { most = along; pick = i; } }
                double arm = com.X - mid.X;
                if (arm < 3) return;
                double3 stay = (mid * 3 - at[pick]) / 2 - com, goes = at[pick] - com;
                _hand.Begin(s.Time, (stay.Y, stay.Z), (goes.Y, goes.Z), arm);
                _shipOff = lit[pick];
                Vec3 a = _hand.Push(1), b = _hand.Push(0);
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': one Raptor hands over to the other two: {h:0} m above the catch, {down:0.0} m/s down, {side:0.0} m/s aside, {Guidance.Diag.LateralDistance:0.0} m off; the ship leans {Vec3.Angle(a, b) * MathUtil.Rad2Deg:0.0} deg more for it (engines {arm:0.0} m behind the centre of mass)"));
            }
            if (_shipOff.IsActive && !EngineModes.Dead(_shipOff))
            {
                double share = _hand.Share(s.Time);
                EngineModes.Trim(_shipOff, share);
                if (share <= 0)
                {
                    _shipOff.SetIsActive(Vehicle, false);
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': that Raptor is out, two to the catch: {Guidance.Diag.HeightBottom:0} m above it, {Guidance.Diag.LateralDistance:0.0} m off"));
                }
            }
            if (cmd.EngineOn && cmd.Direction.LengthSquared > 0.5)
                cmd.Direction = (cmd.Direction.Normalized() + FromBody(_hand.Early(s.Time))).Normalized();
        }
        catch (Exception ex) { Log.Debug($"ship on two: {ex.Message}"); }
    }

    /// <summary>Where an engine of one rocket swings (vehicle axes).</summary>
    private double3 Pivot(EngineController e)
    {
        foreach (GimbalController g in Vehicle.Parts.Modules.Get<GimbalController>())
            foreach (RocketNozzle n in g.Data.Nozzles)
                if (ReferenceEquals(n.Rocket, e.Rockets[0])) return double3.Unpack(in g.Data.PivotPosVehicleAsmb);
        return e.Rockets[0].Parent.PositionVehicleAsmb;
    }

    /// <summary>Starship: the Raptor Vacuums only burn in near-vacuum (deorbit); in the air the flip and the landing
    /// burn use the sea-level engines, like the real ship.</summary>
    private void ManageShipEngines(in VehicleState s, PlanetModel planet)
    {
        double alt = s.Position.Length - planet.Radius;
        double rho = planet.DensityAt(alt), rho0 = planet.DensityAt(0);
        bool want = !(rho0 > 0 && rho / rho0 > 0.001) && Guidance.Phase is LandingPhase.Deorbit or LandingPhase.Boostback or LandingPhase.Correction;
        // the sea-level Raptors must be live for the flip and the landing burn (a ship parked in orbit often has them
        // off: LAND then saw dv 0), but not for the deorbit burn: vacuum Raptors only there
        bool slWanted = Guidance.Phase != LandingPhase.Deorbit
                        && (rho0 <= 0 || rho / rho0 > 1e-4 || Guidance.Phase is LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover);
        // a vacuum Raptor out: two of them push aside and nothing gimbals; the sea-level ones do it
        if (want && _vacOut) { want = false; slWanted = true; }
        if (slWanted != _slOn)
        {
            int m = KsaBridge.SetSeaLevelEngines(Vehicle, slWanted);
            _slOn = slWanted;
            if (m > 0) Log.Info($"'{Vehicle.Id}': {m} sea-level engine(s) {(slWanted ? "on" : "off")} for {Guidance.Phase}");
        }
        if (_vacOn == want) return;
        int n = KsaBridge.SetVacuumEngines(Vehicle, want);
        _vacOn = want;
        if (n > 0) Log.Info($"'{Vehicle.Id}': {n} vacuum engine(s) {(want ? "on" : "off")} for {Guidance.Phase}");
    }

    /// <summary>
    /// Falcon-style engine selection on converted clusters: the whole cluster for deorbit/boostback/entry
    /// burns, the centre engine(s) alone for everything after (corrections, landing burn, hover), as long as
    /// they can still hold the booster up with margin. The guidance reads thrust from the engines that are
    /// lit, so its ignition timing follows automatically.
    /// </summary>
    private ClusterSet? _boosterSet;
    private readonly KittenJeb.Core.Guidance.BoosterBurn _burn = new();
    private int _good = -1;
    private LandingPhase? _rolledFor;

    /// <summary>Super Heavy (a cluster with an inner ring): the flip on the centre 3, the boostback on the set chosen
    /// (13), the landing burn lit on its set (13) and finished on the centre 3 once they can hold the booster.</summary>
    private bool ManageSuperHeavyEngines(in VehicleState s, PlanetModel planet)
    {
        var g = EngineModes.Read(Vehicle);
        if (g.Middle == 0 || _ship) return false;
        var cfg = Config.Current.Starship;
        ClusterSet want;
        bool real = cfg.RealEngineSequence;
        Guidance.FirstBrakeAccel = 0;
        switch (Guidance.Phase)
        {
            case LandingPhase.Boostback:
                // V3: the centre 3 carry on through the separation; a moment later the other 10 light WHILE it is still
                // turning (the flip on 3 alone took 34 s), and the boostback burns on 13
                Guidance.Settings.EngineFlipThrottle = real ? cfg.FlipThrottle : System.Math.Min(0.25, cfg.FlipThrottle);
                if (!real) want = Guidance.EngineFlipping && s.Time - _landStartTime < cfg.FlipCenterSeconds ? ClusterSet.Center3 : ClusterSet.Inner13;
                // the real one: the 5 of the separation go on, no harder while the ship is still over it, 5 at low power to turn, 33 to go back, 3 for the last of it
                else if ((_boosterSet == null || _boosterSet == EngineModes.Parting(0.25).set) && !_burn.Trimming && s.Time - _landStartTime < cfg.FlipCenterSeconds)
                {
                    (want, double soft) = EngineModes.Parting(0.25);
                    Guidance.Settings.EngineFlipThrottle = System.Math.Min(soft, cfg.FlipThrottle);
                }
                else if (Guidance.EngineFlipping && !_burn.Trimming && _boosterSet != cfg.BoostbackEngines) want = cfg.FlipEngines;
                else
                {
                    _burn.TrimDv = cfg.BoostbackTrimDv;
                    want = _burn.Boostback(Guidance.Diag.BoostbackDv, _boosterSet == cfg.BoostbackEngines && Guidance.Diag.BoostbackDv > 0) == 3 ? ClusterSet.Center3 : cfg.BoostbackEngines;
                }
                break;
            case LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover:
            {
                // V3: the landing burn lights on 13 and goes to the centre 3 for the last metres (the catch). Per-engine
                // thrust without the structural cap (it made 3 look too weak: the switch never happened), speed over
                // the ground (the inertial one includes the Earth's rotation: "< 120 m/s" was never true)
                double g0 = planet.Gravity(s.Position).Length;
                int lit = g.Lit;
                double full = s.ThrustCap > 0.05 ? s.MaxThrust / s.ThrustCap : s.MaxThrust;
                double perEngine = lit > 0 ? full / lit : 0;
                bool centreEnough = perEngine * g.Center > 1.25 * s.Mass * g0;
                double vAir = (s.Velocity - planet.SurfaceVelocity(s.Position)).Length;
                double h = Guidance.Diag.HeightBottom;
                // both: slow AND low (at ignition 75 m/s, 350 m it went to 3 at once and could not walk to the tower)
                // and never in the middle of a walk (at 34 m/s sideways the 3 could not brake it: 200 m past the tower)
                // and only over the target: at 36 m beside the tower the 3 could not walk it over (hit the tower)
                // terminal phase too: only once settled over the target. 12-13 07:21: it reached the terminal phase at 2.5 m/s
                // sideways (the burn was still walking off 5 m), went to 3 there and the 3 could not stop the drift: through
                // the target and 8 m along the arms toward the tower (caught, but far off the middle of the rails)
                Vec3 upN = s.Position.Normalized();
                Vec3 vRel = s.Velocity - planet.SurfaceVelocity(s.Position);
                double vSide = (vRel - upN * Vec3.Dot(vRel, upN)).Length;
                bool settled = vSide < cfg.CenterSwitchSideSpeed && Guidance.Diag.LateralDistance < cfg.CenterSwitchSettledLateral;
                bool lastMetres = Guidance.Phase != LandingPhase.LandingBurn
                                  ? settled
                                  : !Guidance.Walking && vAir < cfg.CenterSwitchSpeed && double.IsFinite(h) && h < cfg.CenterSwitchHeight
                                     && Guidance.Diag.LateralDistance < cfg.CenterSwitchLateral && settled;
                // ...and only if the 3 can still stop the fall with a reserve: at 102 m and 36 m/s down they needed 19 of
                // their 21 m/s2 and the booster hit the tower (10-13 09:46 flight)
                double vDn3 = System.Math.Max(-Vec3.Dot(s.Velocity - planet.SurfaceVelocity(s.Position), s.Position.Normalized()), 0);
                // room to stop: in the burn down to the gate; in the terminal phase (already below the gate) down to the
                // catch - measured from the gate there it was 1 m, so the 3 only took over at 8 m above the catch once
                // the descent had slowed to 2 m/s (10-15 05:50 flight, user: "casi ya cuando estaba casi cazado")
                double h3 = System.Math.Max(Guidance.Phase == LandingPhase.LandingBurn ? h - Guidance.Settings.GateHeight : h, 1);
                double aStop3 = g0 + vDn3 * vDn3 / (2 * h3);
                // 12-13 (user: "pasar a 3 motores 5-7 s antes"): at 0.6 the 13-06 catch waited for the booster to burn light - the
                // terminal phase began at 41 m / 9.5 m/s needing 62 % of the 3 (10.8 of 17.4 m/s2) and the switch came 2.6 s
                // before the catch, at 5 m; at 0.7 it comes as the terminal phase starts, ~8 s before. The 10-13 crash case
                // (19 of 21 m/s2 = 90 %) stays blocked.
                bool centreCanStop = !double.IsFinite(h) || aStop3 < cfg.CenterSwitchReserve * perEngine * g.Center / System.Math.Max(s.Mass, 1);
                bool three = centreEnough && lastMetres && centreCanStop;
                if (real && cfg.LandingBurnEngines == ClusterSet.Inner13)
                {
                    int n5 = _burn.Step(new KittenJeb.Core.Guidance.BoosterBurn.Descent(s.Time, double.IsFinite(h) ? h : 1e6, Guidance.Settings.GateHeight, Guidance.Phase != LandingPhase.LandingBurn,
                        vDn3, vSide, Guidance.Walking, three, g0, perEngine / System.Math.Max(s.Mass, 1), g.Good));
                    want = n5 == 3 ? ClusterSet.Center3 : n5 == 5 ? ClusterSet.Best5 : ClusterSet.Inner13;
                    Guidance.FirstBrakeAccel = _burn.FirstBrake;
                }
                else want = _boosterSet == ClusterSet.Center3 || three ? ClusterSet.Center3 : cfg.LandingBurnEngines;
                break;
            }
            case LandingPhase.Correction or LandingPhase.EntryBurn or LandingPhase.Deorbit:
                want = real ? ClusterSet.Inner13 : cfg.BoostbackEngines;
                break;
            case LandingPhase.Coast when real:
                // nothing burns, but the landing burn is timed on the engines that are ready: the 13, not the 3 that ended the boostback
                if (s.EngineThrusting && _boosterSet == ClusterSet.Center3) return true;          // that burn's tail
                want = cfg.LandingBurnEngines;
                break;
            default:
                return true;                       // coasting: the set lit last stays (nothing burns)
        }
        bool burns = Guidance.Phase != LandingPhase.Coast;
        // some of them may not light; the choice is made again with those that did
        if (burns && (_boosterSet != want || _rolledFor != Guidance.Phase) && want is ClusterSet.Inner13 or ClusterSet.All33)
        {
            _rolledFor = Guidance.Phase;
            EngineModes.Set(Vehicle, want, light: true);
            bool home = want == ClusterSet.All33;
            if (EngineModes.Fail(Vehicle, EngineRisk.Dice, r => Game.Poll.Flaws.Chance(Vehicle, r, home ? EngineRisk.Boostback : EngineRisk.Landing, !home)) > 0) g = EngineModes.Read(Vehicle);
        }
        if (_boosterSet != want || burns && g.Good != _good)
        {
            if (_boosterSet == want && _good >= 0)
                Log.Warn($"'{Vehicle.Id}': a Raptor is out ({g.Good} of {g.Center + g.Middle} left that steer): the others make up for it");
            if (_good >= 0 && g.Good != _good) Guidance.EnginesChanged();       // they push another way now: seen anew
            _good = g.Good;
            int n = EngineModes.Set(Vehicle, want, light: true);
            _boosterSet = want;
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': Super Heavy {Guidance.Phase}: {EngineModes.Name(want)} ({n} controller(s) switched; {(s.Velocity - planet.SurfaceVelocity(s.Position)).Length:0} m/s, {Guidance.Diag.HeightBottom:0} m above the catch)"));
        }
        return true;
    }

    private void ManageClusterEngines(in VehicleState s, PlanetModel planet)
    {
        if (ManageSuperHeavyEngines(s, planet)) return;
        var (center, outer, outerActive) = KsaBridge.ClusterCores(Vehicle);
        if (center == 0 || outer == 0 || !Config.Current.LandOnCenterEngines) return;
        bool want = Guidance.Phase is LandingPhase.Deorbit or LandingPhase.Boostback or LandingPhase.EntryBurn or LandingPhase.Idle;
        if (Guidance.EngineFlipping) want = false;             // the flip: centre engines only, the ring lights once lined up
        if (!want)
        {
            double centerThrust = outerActive ? s.MaxThrust * center / (center + outer) : s.MaxThrust;
            double g = planet.Gravity(s.Position).Length;
            want = centerThrust < 1.6 * s.Mass * g; // centre alone too weak: keep the ring
        }
        // structural safety: when even the minimum throttle of the whole cluster is beyond the g limit (light,
        // almost empty booster), the ring goes out and the centre engines do the burn at the most they may.
        if (want && outerActive && s.MinThrottle >= 0.999 && s.ThrustCap < 0.999)
        {
            double centerFull = s.MaxThrust / s.ThrustCap * center / (center + outer);
            double g = planet.Gravity(s.Position).Length;
            if (centerFull > 1.05 * s.Mass * g) want = false;
        }
        if (want == outerActive || Guidance.Phase is LandingPhase.Landed or LandingPhase.Aborted) return;
        int n = KsaBridge.SetOuterEngines(Vehicle, want);
        if (n > 0) Log.Info($"'{Vehicle.Id}': outer engines {(want ? "lit" : "shut down")} for {Guidance.Phase} ({center} centre / {outer} outer)");
    }

    /// <summary>
    /// Grid fins: during the unpowered descent they trim the booster to an angle of attack whose body lift
    /// walks the impact point onto the target (no propellant used); in every phase they help hold the attitude
    /// guidance asks for.
    /// </summary>
    private void SteerWithFins(in VehicleState s, ref GuidanceCommand cmd, double dt)
    {
        var fins = GridFins.Get(Vehicle);
        if (fins != null) GridFins.MarkAutopilot(fins);   // LAND flies: body lift on, manual fin control stands by
        if (fins != null && fins.HasFins)
        {
            fins.Deployed = fins.DeployOverride ?? true;
        }
        bool hasFins = fins != null && fins.HasFins && fins.Deployed;
        bool usable = GridFins.AeroActive(fins) && (hasFins || Config.Current.AeroSteeringWithoutFins && Config.Current.BodyLift);
        Guidance.AeroSteeringAvailable = usable;
        if (!usable) return;
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Vec3 vRel = s.Velocity - planet.SurfaceVelocity(s.Position);
        double q = 0.5 * planet.DensityAt(s.Position.Length - planet.Radius) * vRel.LengthSquared;
        var d = Guidance.Diag;
        double maxTilt = Guidance.Settings.FinMaxTiltDeg * MathUtil.Deg2Rad;
        double authority = GridFins.Authority(Vehicle, fins!, maxTilt);
        Guidance.AeroAuthority = authority;
        Guidance.Diag.FinAuthority = authority;
        if (!Guidance.AeroSteeringActive) Guidance.Diag.FinTiltDeg = 0;   // a Super Heavy lean is set by the guidance

        Vec3 axis = cmd.HoldAttitude ? cmd.Direction : s.ThrustAxis;
        if (!cmd.EngineOn && cmd.AeroAccel.LengthSquared > 1e-8)
        {
            axis = GridFins.SteeringAxis(Vehicle, fins!, (-vRel).Normalized(), cmd.AeroAccel, maxTilt, out double tilt);
            Guidance.Diag.FinTiltDeg = tilt * MathUtil.Rad2Deg;
            cmd.Direction = axis;
            cmd.HoldAttitude = true;
        }
        // Fins help hold the attitude; without fins the flight computer's RCS does it (cmd.Direction).
        if (hasFins) GridFins.HoldAxis(Vehicle, fins!, axis, dt);
    }

    /// <summary>
    /// Tower catch: roll the booster so its grid fins come down ON the chopsticks - one fin over each arm, as close
    /// to the gap axis as the fin layout allows, the others pointing away from the tower. The roll is found once from
    /// the real fin positions (3 fins at 120 deg: two at +-30 deg of the gap axis, the third away from the tower).
    /// </summary>
    private void AlignFinsWithArms(in VehicleState s, ref GuidanceCommand cmd)
    {
        if (_ship || _catch == null || !Config.Current.Starship.AlignFinsWithArms || _catchSite.LengthSquared < 1) return;
        if (Guidance.Phase is not (LandingPhase.Coast or LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover)) return;
        if (!cmd.HoldAttitude || cmd.Direction.LengthSquared < 0.5) return;
        // As soon as the turn after the boostback is over: up there nothing pushes it and the RCS hold the roll to 0.01 deg/s. Waiting
        // for 8 km, a booster coming from outside leans the other way and the air held it 157 deg off; it rolled round at 35 deg/s with
        // the engines lit, went 19 m sideways and sat down on a chopstick (12-15 16:17).
        if (Guidance.Diag.HeightBottom > Config.Current.Starship.FinAlignBelow
            && !(Config.Current.Starship.FinAlignInVacuum && Guidance.Phase == LandingPhase.Coast
                 && (_finAligning || Vec3.Angle(s.ThrustAxis, cmd.Direction) < 6 * MathUtil.Deg2Rad))) return;
        _finAligning = true;
        Vec3 up = _catchSite.Normalized();
        Vec3 toTower = Tower.TowardsTower(_catch.Value.tower, _catch.Value.mz, _catchSite);
        if (toTower.LengthSquared < 0.5) return;
        Vec3 gap = Vec3.Cross(up, toTower).Normalized();           // the arms close along this axis
        Vec3 away = Vec3.Cross(up, gap).Normalized();              // = -toTower (right-handed with X = up)
        if (double.IsNaN(_finRoll))
        {
            var fins = GridFins.Get(Vehicle);
            if (fins == null || !fins.HasFins) return;
            var psi = new double[fins.Fins.Length];
            var inv = Vehicle.Helm2Body.Inverse();
            for (int i = 0; i < psi.Length; i++)
            {
                Vec3 pc = KsaBridge.V(KsaBridge.D(fins.Fins[i].Position).Transform(inv));
                psi[i] = System.Math.Atan2(pc.Z, pc.Y);               // azimuth from control +Y towards +Z
            }
            double best = double.NegativeInfinity;
            for (int d = 0; d < 360; d++)
            {
                double rho = d * MathUtil.Deg2Rad;
                double right = double.NegativeInfinity, left = double.NegativeInfinity;
                int ri = -1, li = -1;
                for (int i = 0; i < psi.Length; i++)
                {
                    double c = System.Math.Cos(rho + psi[i]);
                    if (c > right) { right = c; ri = i; }
                    if (-c > left) { left = -c; li = i; }
                }
                double sc = right + left;
                for (int i = 0; i < psi.Length; i++)
                    if (i != ri && i != li) sc += 0.3 * System.Math.Sin(rho + psi[i]);   // others away from the tower
                if (sc > best) { best = sc; _finRoll = rho; }
            }
            if (!_rollLogged)
            {
                _rollLogged = true;
                var az = new System.Text.StringBuilder();
                foreach (double p in psi) az.Append(string.Create(CultureInfo.InvariantCulture, $"{((_finRoll + p) * MathUtil.Rad2Deg + 360) % 360:0} "));
                Log.Info($"'{Vehicle.Id}': grid fins lined up with the chopsticks: fins at {az}deg from the arms' gap axis (0/180 = on an arm, 90 = away from the tower)");
            }
        }
        // the reference walks to the arms' roll at a gentle rate, never far ahead of where the booster really is
        Vec3 yNow = KsaBridge.V(Brutal.Numerics.double3.UnitY.Transform(Vehicle.GetHelm2Cci()));
        double actual = System.Math.Atan2(Vec3.Dot(yNow, away), Vec3.Dot(yNow, gap));
        double stepDt = double.IsFinite(_rollRefAt) ? MathUtil.Clamp(s.Time - _rollRefAt, 0, 1) : 0;
        _rollRefAt = s.Time;
        _rollRef = RollSlew.Next(double.IsFinite(_rollRef) ? _rollRef : actual, _finRoll, actual, Config.Current.Starship.FinAlignRateDeg * MathUtil.Deg2Rad * stepDt, 40 * MathUtil.Deg2Rad);
        double offDeg = System.Math.Abs(RollSlew.Wrap(actual - _finRoll)) * MathUtil.Rad2Deg;
        if (!_rollSettled && offDeg < 4)
        {
            _rollSettled = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': grid fins on the arms' axis ({offDeg:0.0} deg off) at {Guidance.Diag.HeightBottom / 1000:0.0} km"));
        }
        else if (_rollSettled && offDeg > 15)
        {
            _rollSettled = false;
            Log.Warn(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': grid fins pushed {offDeg:0} deg off the arms' axis at {Guidance.Diag.HeightBottom / 1000:0.0} km"));
        }
        cmd.RollReference = gap * System.Math.Cos(_rollRef) + away * System.Math.Sin(_rollRef);
        // report where the fins really are (the recorder has no roll for a booster): every 10 s low down, and at the catch
        if (s.Time - _rollReportAt > 10 && Guidance.Diag.HeightBottom < 2000 || _caught && !_rollReported)
        {
            _rollReportAt = s.Time;
            if (_caught) _rollReported = true;
            var fins = GridFins.Get(Vehicle);
            if (fins != null && fins.HasFins)
            {
                var sb = new System.Text.StringBuilder();
                var b2c = Vehicle.GetBody2Cci();
                foreach (var f in fins.Fins)
                {
                    // the fin's offset ACROSS the booster (its height above the centre of mass, ~30 m, projected sideways
                    // on a leaning booster and swamped the angle)
                    Vec3 axisW = KsaBridge.V(KsaBridge.D(fins.Body.Axis).Transform(b2c)).Normalized();
                    Vec3 w = KsaBridge.V(KsaBridge.D(f.Position).Transform(b2c)).RejectFrom(axisW).RejectFrom(up);
                    double ang = System.Math.Atan2(Vec3.Dot(w, away), Vec3.Dot(w, gap)) * MathUtil.Rad2Deg;
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $"{(ang + 360) % 360:0} "));
                }
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': grid fins now at {sb}deg from the gap axis{(_caught ? " (caught)" : "")}, h {Guidance.Diag.HeightBottom:0} m"));
            }
        }
    }
    private double _rollReportAt = double.NegativeInfinity;
    private bool _rollReported;

    /// <summary>
    /// Tower catch approach, as the real one: until the landing burn the booster is flown to a point IN FRONT of the
    /// chopsticks (their open end, on the arms' axis, away from the tower); the landing burn then brings it in along the
    /// arms into the catch point. Before, it came down on whatever side it arrived, hovered beside the tower and crept
    /// over (11:43 flight). CatchApproachOffset 0 = straight down onto the catch point.
    /// </summary>
    private Vec3 ApproachSite(Vec3 site)
    {
        if ((_catch != null || _sea) && _ship && !_caught) return ShipApproachSite(site);
        if (_catch == null || _ship || _caught) return site;
        var cs = Config.Current.Starship;
        if (!cs.CatchFromOutside) return site;
        // Always come in on the OPEN side of the chopsticks, never over the tower: the aim point is out along the arms'
        // axis, by an amount that shrinks with height (full at CatchApproachHeight, nothing below ~100 m). Whatever error is
        // left then lies on the open side and the last metres are a diagonal entry along the arms (13:14: 11.6 m off on
        // the tower side 66 m up - into the tower).
        double h = Guidance.Diag.HeightBottom;
        if (!double.IsFinite(h) || Guidance.Phase is LandingPhase.Terminal or LandingPhase.Hover or LandingPhase.Touchdown or LandingPhase.Landed)
            return site;
        // The boostback aims short of the tower, out at sea, by the push the turn after it gives plus a margin: 27 of 28 flights
        // came down past the tower and were flown back over it (12-15: 395 m on the tower side at 3 km)
        if (cs.BoosterAimOutside && Guidance.Phase == LandingPhase.Boostback)
        {
            Vec3 o = -Tower.TowardsTower(_catch.Value.tower, _catch.Value.mz, site);
            if (o.LengthSquared < 0.5) return site;
            Vec3 aim = BoosterAim.Boostback(site, KsaBridge.V(Vehicle.GetPositionCci()), o, cs.BoosterTurnPush, cs.BoosterOutsideMargin, Guidance.Diag.ImpactTime);
            if (!_outsideLogged)
            {
                _outsideLogged = true;
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': boostback aimed {(aim - site).Length:0} m short of the tower ({Vec3.Dot(aim - site, o):0} m out on the arms' axis): expected push of the turn {cs.BoosterTurnPush:0.0} m/s, margin {cs.BoosterOutsideMargin:0} m"));
            }
            double beyond = BoosterAim.Beyond(Guidance.Diag.MissVector, aim, site, KsaBridge.V(Vehicle.GetPositionCci()));
            if (double.IsFinite(beyond)) { _beyondAtCut = beyond; _cutFallTime = Guidance.Diag.ImpactTime; _cutAt = KsaBridge.Now; }
            return aim;
        }
        double off = BoosterAim.GlideOffset(h, cs.CatchOutsideOffset, cs.CatchApproachHeight);
        if (off <= 0.1) return site;
        // out along the chopsticks, from the tower's column (flight 5: the booster comes in from beyond the arm tips, from
        // above, and the landing burn carries it diagonally in along the arms)
        // the direction the grid-fin roll alignment uses (towards the Mechazilla carriage): proven in flight, the fins sat on
        // the arms (11:43 catch); the tower-column direction is only logged for comparison
        Vec3 outward = -Tower.TowardsTower(_catch.Value.tower, _catch.Value.mz, site);
        if (outward.LengthSquared < 0.5) return site;
        if (!_approachLogged)
        {
            _approachLogged = true;
            Vec3 alt = Tower.ArmsOutward(_catch.Value.tower, site);
            if (alt.LengthSquared > 0.5)
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': arms' axis check: carriage vs tower-column direction {Vec3.Angle(outward, alt) * MathUtil.Rad2Deg:0} deg apart"));
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': approach from the open side of the chopsticks: aim point {cs.CatchOutsideOffset:0} m out on the arms' axis at {cs.CatchApproachHeight:0} m, shrinking to 0 at 100 m"));
        }
        LearnTurnPush(site, site + outward * off);
        return site + outward * off;
    }
    private bool _approachLogged, _flipScaleLogged, _outsideLogged;
    private double _beyondAtCut = double.NaN, _cutFallTime = double.NaN, _cutAt = double.NaN;

    /// <summary>Once the turn after the boostback is over (its push ends ~25 s after the cut) and still above the air: how much
    /// further towards the tower the fall now ends - kept for the next flight's aim.</summary>
    private void LearnTurnPush(Vec3 site, Vec3 aim)
    {
        if (!double.IsFinite(_beyondAtCut) || Guidance.Phase != LandingPhase.Coast || KsaBridge.Now - _cutAt < 80) return;      // (the turn, then the roll onto the arms' axis)
        double cut = _beyondAtCut, fall = _cutFallTime;
        _beyondAtCut = double.NaN;
        Vec3 r = KsaBridge.V(Vehicle.GetPositionCci());
        double now = BoosterAim.Beyond(Guidance.Diag.MissVector, aim, site, r);
        if (!double.IsFinite(now) || !(fall > 60) || Guidance.Diag.HeightBottom < 60_000) return;
        double push = (now - cut) / fall, old = Config.Current.Starship.BoosterTurnPush;
        if (System.Math.Abs(push) < 12) Config.Current.Starship.BoosterTurnPush = BoosterAim.Learn(old, push);
        Config.Save();
        Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': the turn after the boostback pushed it {push:0.00} m/s towards the tower ({now - cut:0} m): it now falls {-now:0} m {(now < 0 ? "SHORT, on the open side" : "PAST, on the tower side")}; push kept for the next flight {old:0.00} -> {Config.Current.Starship.BoosterTurnPush:0.00} m/s"));
    }

    /// <summary>Gap left round the hull when the arms shut (m). The booster: touching, as the real ones. The ship: a little
    /// room, less than its catch pins stick out - shut onto the hull the arms pinched it 9 m above its pins and it hung
    /// there (drop test 10-03 08:46); with room it slides down until the pins are on the arms.</summary>
    private double ArmClearance => _ship ? Config.Current.Starship.ShipCatchArmClearance : Config.Current.Starship.CatchArmClearance;

    /// <summary>
    /// Ship tower catch, flip planned: the flip on the engines kicks the ship ~10 m/s along its nose and the burn then
    /// takes a few seconds to stop it (06:41 flight: lit 2 m from the catch point, 67 m off at the end of the burn, then a
    /// long hover over to the arms; the aft flap hit the tower). So the belly flop falls with the nose pointing into the
    /// chopsticks (towards the tower, on the arms' axis) and glides to a point ShipFlipOffset out on the open side; from
    /// ignition the burn aims at the catch point and the kick carries the ship in between the arms. Whatever error is left
    /// lies outside the arms, never against the tower.
    /// </summary>
    private Vec3 ShipApproachSite(Vec3 site)
    {
        var cs = Config.Current.Starship;
        Vec3 outward = Outward(site);
        Guidance.UprightBellyAxis = outward.LengthSquared > 0.5 ? outward.Normalized() : new Vec3(double.NaN, double.NaN, double.NaN);
        if (outward.LengthSquared < 0.5 || cs.ShipFlipOffset <= 0)
        {
            Guidance.FinalBellyHeading = new Vec3(double.NaN, double.NaN, double.NaN);
            return site;
        }
        outward = outward.Normalized();
        // nose OUT along the arms' axis (as the 07:43 flight, only lined up): after the flip the belly faces out and the
        // ship's back, with its quick disconnect, faces the tower, as the real one is caught
        Guidance.FinalBellyHeading = outward;
        Guidance.UprightBellyAxis = outward;
        Guidance.FinalBellyHeadingHeight = cs.ShipFinalHeadingHeight;
        Guidance.FinalBellyLockHeight = cs.ShipFinalHeadingLockHeight;
        Guidance.FinalBellyCrossTolerance = cs.ShipFinalCrossTolerance;
        // steered by convergence from the start of the belly flop (no 3000 / 1500 m lock, user 10-13)
        Guidance.FinalBellyByConvergence = cs.ShipBellyByConvergence;
        Guidance.BurnStopBrakeAccel = cs.ShipBurnStopBrakeAccel;
        if (cs.ShipBellyByConvergence)
        {
            Guidance.FinalBellyHeadingHeight = 1e6;
            Guidance.FinalBellyCrossTolerance = cs.ShipBellyAcrossTolerance;
            Guidance.FinalBellyMinMiss = cs.ShipBellyAcrossTolerance;
        }
        Guidance.TerminalMaxTiltDeg = cs.ShipTerminalMaxTiltDeg;
        Guidance.TerminalPosGainScale = cs.ShipTerminalPosGainScale;
        Guidance.TerminalLeadScale = cs.ShipTerminalLeadScale;
        Guidance.LateralBiasObserver = cs.ShipLateralBiasObserver;
        Guidance.ShipCentring = cs.ShipTerminalCentring;
        Guidance.LevelBellyForFlip = cs.ShipLevelBellyForFlip;
        Guidance.BurnLateralSpeed = cs.ShipBurnLateralSpeed;
        Guidance.FlipAcrossLeanMaxDeg = cs.ShipFlipAcrossLeanDeg;
        Guidance.BurnBrakeFactor = cs.ShipBurnBrakeFactor;
        Guidance.BurnOutwardLagScale = cs.ShipBurnOutwardLagScale;
        Guidance.FinalAcrossTrim = cs.ShipFinalAcrossTrim;
        Guidance.BurnAcrossSpeed = cs.ShipBurnAcrossSpeed;
        Guidance.BurnResponseModel = cs.ShipBurnResponseModel;
        Guidance.BurnBrakeCapScale = cs.ShipBurnBrakeCapScale;
        Guidance.BurnLeanForStop = cs.ShipBurnLeanForStop;
        Guidance.BurnStopIntercept = cs.ShipBurnStopIntercept;
        Guidance.BurnFloorLeanMaxDeg = cs.ShipBurnFloorLeanMaxDeg;
        // final descent: aim a little towards the tower - every drop drifted outwards through it and was caught 2.6-5.5 m
        // out along the arms (10-03/04, CATCHDIAG), the pins past their seats; the arms still judge the real catch point
        if (Guidance.Phase is LandingPhase.Terminal or LandingPhase.Hover) return site - outward * cs.ShipTerminalInset;
        if (Guidance.Phase != LandingPhase.Coast) return site;
        double h = Guidance.Diag.HeightBottom;
        if (!double.IsFinite(h)) return site;
        // full offset below ShipFlipOffsetHeight, faded in over the 2 km above it (the glide has kilometres to move it)
        double f = MathUtil.Clamp((cs.ShipFlipOffsetHeight + 2000 - h) / 2000, 0, 1);
        if (f <= 0) return site;
        if (!_shipApproachLogged)
        {
            _shipApproachLogged = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"'{Vehicle.Id}': ship catch: nose out along the chopsticks below {cs.ShipFinalHeadingHeight:0} m (quick disconnect to the tower), belly flop aimed {cs.ShipFlipOffset:0} m on the tower side (the flip carries it out to the arms)"));
        }
        // the flip pushes the ship along its nose (outwards): it starts that far on the tower side, high above it, and the
        // kick carries it out to the catch point; any overshoot ends on the open side of the arms, never in the tower
        // measured over 25 drops: the belly flop came in ~5 m to the right of the arms' axis every time - aimed that much
        // to the left (side = up x outward, the drop statistics' "across")
        Vec3 sideAx = Vec3.Cross(site.Normalized(), outward).Normalized();
        // the flip's kick carries a heavier ship less far: the same impulse, so the speed goes as 1/m and the distance as
        // 1/m^2 (measured 10-13: 67 m at 186 t, ~57 m at 202 t from orbit, ~48 m at 222 t - the fixed 67 left the heavy
        // ships 10-19 m on the tower side at 150 m and they hit it)
        double mT = Vehicle.TotalMass / 1000.0;
        double massScale = cs.ShipFlipOffsetRefMassT > 0 && mT > 50 ? System.Math.Pow(cs.ShipFlipOffsetRefMassT / mT, 2) : 1;
        massScale = MathUtil.Clamp(massScale, 0.4, 1.6);
        // ...and a faster fall carries it less far: the kick's speed lasts while the ship falls through the flip and the burn,
        // a time that goes as 1 / descent speed (12-12, KSA 6067 panel aero: the belly fell at 56 m/s instead of the 51 the
        // offset was measured at, and the flip carried it 41 m instead of 49). The belly flop's own speed, smoothed.
        double vDown = -Guidance.Diag.VerticalSpeed;
        if (double.IsFinite(vDown) && vDown > 20 && vDown < 150)
            _flipDescent = double.IsFinite(_flipDescent) ? _flipDescent + (vDown - _flipDescent) * 0.02 : vDown;
        double speedScale = cs.ShipFlipOffsetRefSpeed > 0 && double.IsFinite(_flipDescent)
            ? MathUtil.Clamp(cs.ShipFlipOffsetRefSpeed / _flipDescent, 0.6, 1.4) : 1;
        if (!_flipScaleLogged && f > 0.99)
        {
            _flipScaleLogged = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': flip kick for {mT:0} t falling at {_flipDescent:0.0} m/s: belly flop aimed {cs.ShipFlipOffset * massScale * speedScale:0} m on the tower side ({cs.ShipFlipOffset:0} m at {cs.ShipFlipOffsetRefMassT:0} t, {cs.ShipFlipOffsetRefSpeed:0} m/s)"));
        }
        if (Guidance.Diag.HeightBottom < 1500 && !_flipSpeedLogged)
        {
            _flipSpeedLogged = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': flip aim at 1500 m: falling {_flipDescent:0.0} m/s -> offset {cs.ShipFlipOffset * massScale * speedScale:0} m (x{speedScale:0.00} for speed), panel aero probe {KittenJeb.Game.KsaPanelAero.LastCostMs(Vehicle):0.00} ms"));
        }
        return site - outward * (cs.ShipFlipOffset * massScale * speedScale * f) + sideAx * (cs.ShipFlipAcrossBias * f);
    }
    private bool _shipApproachLogged;
    private double _flipDescent = double.NaN;
    private bool _flipSpeedLogged;
    private double _landStartTime = double.NegativeInfinity;

    public void Abort()
    {
        Guidance.Abort(KsaBridge.Now);
        DrainEvents();
    }

    /// <summary>Ballistic impact preview for the UI, refreshed twice a second.</summary>
    public void UpdatePreview()
    {
        double now = KsaBridge.Now;
        if (now - _previewTime < 0.5 && now >= _previewTime) return;
        _previewTime = now;
        try
        {
            var sv = Vehicle.Orbit.StateVectors;
            var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
            Preview = _previewPredictor.Predict(planet, KsaBridge.V(sv.PositionCci), KsaBridge.V(sv.VelocityCci), Guidance.BallisticCoefficient);
            PreviewValid = true;
        }
        catch (Exception ex)
        {
            PreviewValid = false;
            Log.Debug($"impact preview failed: {ex.Message}");
        }
    }

    private void DrainEvents()
    {
        foreach (var e in Guidance.Events.Drain()) Log.Info($"'{Vehicle.Id}' landing {e}");
    }

    private void WriteTelemetry(in VehicleState s, PlanetModel planet)
    {
        if (_telemetry == null || !_telemetry.Due(s.Time)) return;
        var d = Guidance.Diag;
        var fins = GridFins.Get(Vehicle);
        double maxDefl = 0;
        if (fins != null) foreach (double x in fins.Deflections) maxDefl = System.Math.Max(maxDefl, System.Math.Abs(x));
        _telemetry.Write(s.Time, string.Format(CultureInfo.InvariantCulture,
            "{0:0.00},{1},{2:0.0},{3:0.0},{4:0.0},{5:0.0},{6:0.00},{7:0.00},{8:0.0},{9:0.0},{10:0.0},{11:0.0},{12:0.0},{13:0.00},{14:0.00},{15:0.00},{16:0.000},{17:0.0},{18:0},{19:0},{20:0},{21:0.000000},{22:0},{23},{25},{26:0.0},{27:0.0},{28:0.000},{29:0.000},{30:0.00},{31:0},{32},{33:0.0},{34:0.00},{35:0.00},{36:0.00},\"{24}\"",
            s.Time, Guidance.Phase, s.Position.Length - planet.Radius, d.HeightAbovePad, d.HeightBottom, d.HeightAboveGround,
            d.VerticalSpeed, d.LateralSpeed, d.AirSpeed, d.LateralDistance, d.Miss, d.ImpactTime, d.PredictedStopHeight,
            d.TimeToGo, d.RequiredAccel, d.AvailableAccel, d.CommandThrottle, d.CommandTiltDeg, s.Mass, d.DeltaVLeft,
            d.DeltaVReserve, d.Ballistic, d.DynamicPressure, d.Diverted ? 1 : 0, d.Status,
            fins?.Fins.Length ?? 0, d.FinTiltDeg, maxDefl * MathUtil.Rad2Deg, d.AeroCommand, d.AeroAchieved, d.AeroEfficiency,
            d.GlideReach, KsaBridge.ClusterCores(Vehicle).outerActive ? 1 : 0, d.AgilityAccelDeg, d.TrackLag,
            double.IsFinite(Guidance.SeenLate) ? Guidance.SeenLate : 0, Guidance.SeenPush.Length));
    }

    public void CopyTargetFrom(LandingModule other)
    {
        TargetMode = other.TargetMode;
        TargetLat = other.TargetLat;
        TargetLon = other.TargetLon;
    }
}
