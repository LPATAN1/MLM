using System;
using System.Globalization;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>
/// The HLS's liftoff from the Moon (user 11-03), the landing backwards: the ring for the first 50 m; then the 3 SL and straight
/// after them the 3 VAC, the ring going out during it; then powered guidance to the low orbit. Zero-effort-miss on the height,
/// constant acceleration on the speed along the plane chosen by HlsTrip (through the site, towards the way home).
/// </summary>
internal sealed class HlsAscentModule : AutopilotModule
{
    public HlsAscentModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.HlsAscent;

    /// <summary>The orbit's plane, its normal in the Moon's CCI axes; set before engaging.</summary>
    public Vec3 PlaneNormal { get; set; }

    /// <summary>Seconds of burn left (HlsTrip's warp); NaN before the climb.</summary>
    public double TimeLeft { get; private set; } = double.NaN;

    public double HeightOverGround { get; private set; }

    private int _stage;
    private double _stageAt, _lastLog;
    private bool _vacOn, _ringOut, _capped, _finishing;

    public override void OnDisengage() => HlsRing.ReleaseCap(Vehicle);

    public override bool OnEngage(in VehicleState s)
    {
        _stage = 0;
        _stageAt = s.Time;
        _vacOn = _ringOut = _capped = _finishing = false;
        HlsRing.ReleaseCap(Vehicle);
        TimeLeft = double.NaN;
        var (lit, off) = HlsRing.TakeOver(Vehicle);
        Log.Info($"'{Vehicle.Id}': HLS liftoff: ring {lit} lit, {off} other engines off");
        return true;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Vec3 r = s.Position, up = r.Normalized();
        Vec3 v = s.Velocity;
        double vUp = Vec3.Dot(v, up);
        Vec3 vh = v - up * vUp;
        double g = planet.Gravity(r).Length;
        double m = System.Math.Max(s.Mass, 1);
        double aMax = s.MaxThrust / m;
        double h = s.RadarAltitude - s.BottomOffset;
        HeightOverGround = h;
        var cs = Config.Current.Starship;
        if (aMax < 0.01)
        {
            Status = "Waiting for thrust";
            Control.Apply(GuidanceCommand.Point(up));
            return s.Time - _stageAt < 30 || Fail("no thrust");
        }
        switch (_stage)
        {
            case 0:
                Status = string.Create(CultureInfo.InvariantCulture, $"Ring: {h:0} m");
                if (h >= cs.HlsRingHeight)
                {
                    _stage = 1;
                    _stageAt = s.Time;
                    int n = KsaBridge.SetSeaLevelEngines(Vehicle, true);
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS liftoff: {h:0} m, {n} SL Raptors on"));
                }
                Control.Apply(GuidanceCommand.Burn(up, MathUtil.Clamp((g + 1.2) / aMax, 0, 1)));
                return true;
            case 1:
                Status = "3 SL, 3 VAC, ring out";
                if (!_vacOn && s.Time - _stageAt > 1.5)
                {
                    _vacOn = true;
                    Log.Info($"'{Vehicle.Id}': HLS liftoff: {KsaBridge.SetVacuumEngines(Vehicle, true)} VAC Raptors on");
                }
                if (!_ringOut && s.Time - _stageAt > 3)
                {
                    _ringOut = true;
                    HlsRing.SetAllowed(Vehicle, false);
                    _stage = 2;
                }
                Control.Apply(GuidanceCommand.Burn(up, MathUtil.Clamp((g + 2) / aMax, 0, 1)));
                return true;
        }

        // the climb
        double rT = planet.Radius + cs.HlsTripLloKm * 1000;
        double vc = System.Math.Sqrt(planet.Mu / rT);
        Vec3 d = Vec3.Cross(PlaneNormal, up).Normalized();
        Vec3 vWant = d * vc;
        double aLimit = System.Math.Min(cs.HlsAscentAccel, aMax);
        double left = System.Math.Sqrt((vWant - vh).LengthSquared + vUp * vUp);
        double tGo = System.Math.Max(left / aLimit, 2);
        TimeLeft = tGo;
        if (left < 1.5)
        {
            Status = "Orbit reached";
            KsaBridge.SetSeaLevelEngines(Vehicle, false);   // else the next burn takes them as the pilot's choice, at full throttle
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS liftoff over: {(r.Length - planet.Radius) / 1000:0.0} km, {vh.Length:0} m/s sideways, {vUp:0.0} m/s up, propellant {Vehicle.PropellantMass / 1000:0.0} t"));
            return false;
        }
        // height: 6 ZEM / T^2 - 2 ZEV / T, with gravity less the centrifugal; straight up until clear of the ground
        double aR = 6 * (rT - r.Length - vUp * tGo) / (tGo * tGo) + 2 * vUp / tGo + g - vh.LengthSquared / r.Length;
        // the last seconds only take the speed error out. 11-03 18:35: 1 km short with T 11 s, the height term asked for all the thrust
        // and more: up to +-130 m/s, 15-19 km, along never got there, 140 t burnt until the pilot stopped it. The height left is the Trim's
        if (!_finishing && tGo < 20 && h > 12000)
        {
            _finishing = true;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS climb: finishing at h {h:0} m, {left:0.0} m/s left, height no longer steered"));
        }
        if (_finishing) aR = -vUp / tGo + g - vh.LengthSquared / r.Length;
        bool low = h < 500;
        if (!low && !_capped)
        {
            // clear of the ground the sea-level Raptors go down to 10 % and the climb is paid by the vacuum ones (user 11-03). The liftoff
            // itself stays as it was: 3 SL + 3 VAC at one throttle. 11-03 15:06: 6 engines at thr 0.11-0.18, half the thrust from the SL
            _capped = true;
            int on = HlsRing.LightBrakeEngines(Vehicle);
            HlsRing.CapSeaLevel(Vehicle);
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS climb: {h:0} m, {on} Raptors on, sea-level ones at 10 %"));
            return true;
        }
        if (low) aR = System.Math.Max(aR, g + 2);
        else if (h < 3000 && vUp < 25) aR = System.Math.Max(aR, g + 1);
        // may push down too: near orbital speed gravity no longer takes the climb rate off (11-03 10:25: ended 12 m/s up, 4.1 x 30.7 km)
        aR = MathUtil.Clamp(aR, -aLimit, aLimit);
        Vec3 aH = low ? Vec3.Zero : (vWant - vh) / tGo;
        double hLeft = System.Math.Sqrt(System.Math.Max(aLimit * aLimit - aR * aR, 0));
        if (aH.Length > hLeft) aH = aH.Normalized() * hLeft;
        Vec3 a = up * aR + aH;
        double thr = MathUtil.Clamp(a.Length / aMax, 0, 1);
        Status = string.Create(CultureInfo.InvariantCulture, $"Climb: {h / 1000:0.0} km, {vh.Length:0} of {vc:0} m/s, {tGo:0} s");
        if (s.Time - _lastLog >= 5)
        {
            _lastLog = s.Time;
            Log.Info(string.Create(CultureInfo.InvariantCulture, $"'{Vehicle.Id}': HLS climb h {h:0} m, up {vUp:0.0}, along {Vec3.Dot(vh, d):0} of {vc:0}, cross {Vec3.Dot(vh, PlaneNormal):0.0}, thr {thr:0.00}, T {tGo:0} s, propellant {Vehicle.PropellantMass / 1000:0.0} t"));
        }
        Control.Apply(GuidanceCommand.Burn(a.Normalized(), thr));
        return true;
    }

    private bool Fail(string why)
    {
        Status = "Stopped: " + why;
        Log.Warn($"'{Vehicle.Id}': HLS liftoff stopped: {why}");
        return false;
    }
}
