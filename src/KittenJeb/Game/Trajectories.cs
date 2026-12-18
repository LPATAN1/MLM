using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Modules;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Trajectories (as the the old part format mod): the controlled vehicle's path through the atmosphere, with drag, predicted a few
/// times per second and drawn over the flight and map views, the impact point marked on the ground, and an optional
/// target to compare it with. Same integrator as LAND (gravity, drag against the rotating atmosphere, terrain), with
/// the drag of the chosen descent profile: engines first (retrograde), nose first (prograde), the current attitude,
/// or - while LAND flies - the drag LAND has measured in flight.
/// </summary>
internal static class Trajectories
{
    internal enum Profile { Auto, Retrograde, Prograde, CurrentAttitude, NoDrag }

    internal sealed class Result
    {
        public Vehicle Vehicle = null!;
        public IParentBody Body = null!;
        public double ComputedAt = double.NegativeInfinity;
        public double Radius;
        public double AtmosphereHeight;
        /// <summary>Path in the body-fixed frame (CCF), fixed to the ground.</summary>
        public readonly List<Vec3> Ccf = new();
        /// <summary>Path in the body's inertial frame (CCI) at compute time.</summary>
        public readonly List<Vec3> Cci = new();
        public ImpactPrediction Impact;
        public Vec3 ImpactCcf;
        public double ImpactLat, ImpactLon;
        public double Ballistic;
        public string ProfileUsed = "";
        public bool Valid;
    }

    private static readonly TrajectoryPredictor Predictor = new() { MaxSteps = 12000 };
    private static readonly List<Vec3> EpochPath = new();
    private static readonly List<Vec3> InertialPath = new();
    public static Result? Last { get; private set; }

    public static TrajectoriesSettings Cfg => Config.Current.Trajectories;

    /// <summary>Called every frame (outside the editor): recomputes at the configured rate and draws.</summary>
    public static void Update()
    {
        var cfg = Cfg;
        if (!cfg.Enabled) return;
        Vehicle? v = Program.ControlledVehicle;
        if (v == null || v is KittenEva || v.IsDisposed)
        {
            Last = null;
            return;
        }
        double now = KsaBridge.Now;
        var last = Last;
        double period = 1.0 / Math.Clamp(cfg.UpdateHz, 0.2, 20);
        if (last == null || last.Vehicle != v || now - last.ComputedAt >= period || now < last.ComputedAt)
        {
            Last = Compute(v, now) ?? (last?.Vehicle == v ? last : null);
        }
        if (Last != null && Last.Valid) Draw(Last);
    }

    private static Result? Compute(Vehicle v, double now)
    {
        try
        {
            IParentBody body = v.Orbit.Parent;
            var sv = v.Orbit.StateVectors;
            Vec3 r0 = KsaBridge.V(sv.PositionCci), v0 = KsaBridge.V(sv.VelocityCci);
            var planet = KsaBridge.Planet(body);
            var res = new Result { Vehicle = v, Body = body, ComputedAt = now, Radius = planet.Radius, AtmosphereHeight = planet.AtmosphereHeight };
            if (KsaBridge.OnGround(v))
            {
                res.Valid = false;
                return res;
            }
            (res.Ballistic, res.ProfileUsed) = Ballistic(v, Cfg.Profile);

            // one revolution at most for a closed orbit, a few hours otherwise
            double energy = 0.5 * v0.LengthSquared - planet.Mu / r0.Length;
            double maxT = 4 * 3600;
            if (energy < 0)
            {
                double a = -planet.Mu / (2 * energy);
                maxT = Math.Min(maxT, 1.05 * 2 * Math.PI * Math.Sqrt(a * a * a / planet.Mu));
            }
            Predictor.MaxTime = Math.Max(maxT, 60);
            res.Impact = Predictor.Predict(planet, r0, v0, res.Ballistic, 0, EpochPath, 2, InertialPath);

            // epoch frame = CCI axes now: freeze to the ground (CCF) with today's rotation
            doubleQuat cci2ccf = body.GetCci2Ccf();
            foreach (var p in EpochPath) res.Ccf.Add(KsaBridge.V(KsaBridge.D(p).Transform(cci2ccf)));
            res.Cci.AddRange(InertialPath);
            if (res.Impact.Hit)
            {
                res.ImpactCcf = KsaBridge.V(KsaBridge.D(res.Impact.PositionEpoch).Transform(cci2ccf));
                (res.ImpactLat, res.ImpactLon) = Geo.LatLonFromDirection(res.ImpactCcf);
            }
            res.Valid = res.Ccf.Count > 1;
            return res;
        }
        catch (Exception ex)
        {
            Log.Debug($"trajectories: prediction failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Drag area / mass (m^2/kg) of the vehicle flying the given profile, from KSA's drag model.</summary>
    public static (double beta, string how) Ballistic(Vehicle v, Profile p)
    {
        if (p == Profile.NoDrag) return (0, "no drag");
        if (p == Profile.Auto)
        {
            if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind == DriverKind.Landing)
                return (ap.Landing.Guidance.BallisticCoefficient, "LAND (measured drag)");
            p = Profile.Retrograde;
        }
        if (p == Profile.Retrograde) return (KsaBridge.GeometricBallistic(v), "engines first (retrograde)");
        try
        {
            double m = v.TotalMass;
            if (m <= 0) return (0, "no mass");
            double3 dirBody;
            if (p == Profile.Prograde)
            {
                dirBody = double3.UnitX.Transform(v.Helm2Body);
            }
            else
            {
                // current attitude: the air comes along the present surface velocity
                var sv = v.Orbit.StateVectors;
                var planet = KsaBridge.Planet(v.Orbit.Parent);
                Vec3 r = KsaBridge.V(sv.PositionCci);
                Vec3 vAir = KsaBridge.V(sv.VelocityCci) - planet.SurfaceVelocity(r);
                if (vAir.LengthSquared < 1) return (KsaBridge.GeometricBallistic(v), "current attitude (at rest: engines first)");
                double3 vCtrl = KsaBridge.D(vAir.Normalized()).Transform(v.GetHelm2Cci().Inverse());
                dirBody = vCtrl.Transform(v.Helm2Body);
            }
            double beta = KsaBridge.KsaDragArea(v, dirBody) / m;
            return (double.IsFinite(beta) && beta > 0 ? beta : 0, p == Profile.Prograde ? "nose first (prograde)" : "current attitude");
        }
        catch
        {
            return (KsaBridge.GeometricBallistic(v), "engines first (retrograde)");
        }
    }

    // ------------------------------------------------------------------------------------------------ drawing

    private static readonly ImColor8 AtmoColor = new(255, 80, 60, 230);
    private static readonly ImColor8 VacColor = new(255, 190, 80, 200);
    private static readonly ImColor8 ImpactColor = new(255, 60, 60, 255);
    private static readonly ImColor8 TargetColor = new(80, 255, 120, 255);
    private static readonly ImColor8 TextColor = new(255, 255, 255, 230);

    private static void Draw(Result r)
    {
        var cfg = Cfg;
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.GetCamera();
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        float2 origin = vp.Position;
        IParentBody body = r.Body;
        if (body is not IPosition bodyPos) return;
        double3 bodyEcl = bodyPos.GetPositionEcl();
        double3 centerEgo = cam.EclToEgo(bodyEcl);
        doubleQuat ccf2cce = body.GetCcf2Cce();
        doubleQuat cci2cce = body.GetCci2Cce();
        double occR = r.Radius * 0.995;

        bool Project(Vec3 p, bool fixedFrame, out float2 screen)
        {
            double3 pEgo = centerEgo + KsaBridge.D(p).Transform(fixedFrame ? ccf2cce : cci2cce);
            screen = default;
            if (Hidden(pEgo, centerEgo, occR)) return false;
            float2 s = cam.EgoToScreen(pEgo);
            if (float.IsNaN(s.X) || float.IsNaN(s.Y)) return false;
            screen = origin + s;
            return true;
        }

        if (cfg.ShowPath)
        {
            bool fixedFrame = cfg.BodyFixed;
            var pts = fixedFrame ? r.Ccf : r.Cci;
            float thick = (float)Math.Clamp(cfg.LineWidth, 1, 6);
            bool havePrev = Project(pts[0], fixedFrame, out float2 prev);
            for (int i = 1; i < pts.Count; i++)
            {
                bool ok = Project(pts[i], fixedFrame, out float2 cur);
                if (ok && havePrev)
                {
                    bool inAtmo = pts[i].Length - r.Radius < r.AtmosphereHeight;
                    dl.AddLine(prev, cur, inAtmo ? AtmoColor : VacColor, thick);
                }
                prev = cur;
                havePrev = ok;
            }
        }

        float2 impactScreen = default;
        bool impactOnScreen = false;
        if (cfg.ShowImpact && r.Impact.Hit && Project(r.ImpactCcf, true, out impactScreen))
        {
            impactOnScreen = true;
            Cross(dl, impactScreen, 9, ImpactColor);
            dl.AddCircle(impactScreen, 12, ImpactColor, 20, 2);
            double tLeft = r.Impact.Time - (KsaBridge.Now - r.ComputedAt);
            dl.AddText(impactScreen + new float2(14, -8), TextColor, $"Impact  T-{Gui.Time(Math.Max(tLeft, 0))}  {r.Impact.SurfaceVelocity.Length:0} m/s");
        }

        if (cfg.ShowTarget && cfg.HasTarget)
        {
            Vec3 tCcf = TargetCcf(body);
            if (Project(tCcf, true, out float2 ts))
            {
                Cross(dl, ts, 9, TargetColor);
                dl.AddCircle(ts, 12, TargetColor, 20, 2);
                string label = "Target";
                if (r.Impact.Hit) label += $"  {Gui.Dist(Geo.SurfaceDistance(r.ImpactCcf, tCcf, r.Radius))} from impact";
                dl.AddText(ts + new float2(14, 4), TextColor, label);
                if (impactOnScreen) dl.AddLine(impactScreen, ts, new ImColor8(80, 255, 120, 140), 1);
            }
        }
    }

    private static void Cross(ImDrawListPtr dl, float2 c, float s, ImColor8 col)
    {
        dl.AddLine(c + new float2(-s, -s), c + new float2(s, s), col, 2);
        dl.AddLine(c + new float2(-s, s), c + new float2(s, -s), col, 2);
    }

    /// <summary>True when the body (sphere around <paramref name="c"/>) is between the camera (ego origin) and p.</summary>
    private static bool Hidden(double3 p, double3 c, double radius)
    {
        double dd = double3.Dot(p, p);
        if (dd < 1e-9) return false;
        double b = double3.Dot(c, p) / dd;                 // closest approach along the camera->p segment
        double cc = double3.Dot(c, c) - radius * radius;
        if (cc <= 0) return false;                         // camera inside the sphere (below the surface model)
        double disc = b * b - cc / dd;
        if (disc < 0) return false;
        double t = b - Math.Sqrt(disc);
        return t > 0 && t < 1 - 1e-4;
    }

    public static Vec3 TargetCcf(IParentBody body)
    {
        var cfg = Cfg;
        Vec3 site = KsaBridge.SiteFromLatLon(body, cfg.TargetLat, cfg.TargetLon);   // CCI now
        return KsaBridge.V(KsaBridge.D(site).Transform(body.GetCci2Ccf()));
    }

    /// <summary>Bearing (deg, 0 = north) and distance from a to b on the body's surface (CCF points).</summary>
    public static (double bearing, double dist) BearingDistance(Vec3 aCcf, Vec3 bCcf, double radius)
    {
        var (lat1, lon1) = Geo.LatLonFromDirection(aCcf);
        var (lat2, lon2) = Geo.LatLonFromDirection(bCcf);
        double p1 = lat1 * MathUtil.Deg2Rad, p2 = lat2 * MathUtil.Deg2Rad, dl = (lon2 - lon1) * MathUtil.Deg2Rad;
        double y = Math.Sin(dl) * Math.Cos(p2);
        double x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        double brg = (Math.Atan2(y, x) * MathUtil.Rad2Deg + 360) % 360;
        return (brg, Geo.SurfaceDistance(aCcf, bCcf, radius));
    }
}
