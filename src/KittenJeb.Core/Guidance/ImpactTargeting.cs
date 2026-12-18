using System;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Finds the velocity change that moves the predicted impact point onto a surface target.
/// Uses finite-difference sensitivities of the full drag-aware trajectory prediction (a 2x3 Jacobian of
/// the horizontal miss with respect to an impulsive delta-v) and the minimum-norm Gauss-Newton step.
/// Applied repeatedly in closed loop this converges even though the problem is strongly nonlinear.
/// </summary>
public sealed class ImpactTargeting
{
    private readonly TrajectoryPredictor _predictor;

    public ImpactTargeting(TrajectoryPredictor predictor)
    {
        _predictor = predictor;
    }

    public struct Result
    {
        public bool Valid;
        public ImpactPrediction Impact;

        /// <summary>Horizontal miss vector at the site (impact - site), in the epoch/current frame.</summary>
        public Vec3 Miss;

        public double MissDistance;

        /// <summary>Along-track component of the miss (positive = overshoot, beyond the target).</summary>
        public double MissAlongTrack;

        public double MissCrossTrack;

        /// <summary>Delta-v (inertial) that nulls the miss to first order.</summary>
        public Vec3 DeltaV;

        public bool JacobianValid;

        /// <summary>The prediction ran out of budget: unknown rather than "no impact".</summary>
        public bool Incomplete;
    }

    /// <summary>Predicts the impact and its miss relative to <paramref name="site"/>. No correction solve.</summary>
    public Result Evaluate(PlanetModel planet, Vec3 r, Vec3 v, double ballistic, Vec3 site, double stopHeight)
    {
        var res = new Result();
        res.Impact = _predictor.Predict(planet, r, v, ballistic, stopHeight);
        res.Incomplete = res.Impact.Incomplete;
        if (!res.Impact.Hit) return res;
        res.Valid = true;
        FillMiss(ref res, planet, r, v, site);
        return res;
    }

    /// <summary>Predicts the impact and solves for the correcting delta-v.</summary>
    /// <param name="normalTo">When non-zero, the correction is restricted to the plane across this axis (RCS jets that
    /// cannot push along the vehicle axis).</param>
    public Result Solve(PlanetModel planet, Vec3 r, Vec3 v, double ballistic, Vec3 site, double stopHeight,
        double maxStep = 2000, Vec3 normalTo = default)
    {
        var res = Evaluate(planet, r, v, ballistic, site, stopHeight);
        if (!res.Valid) return res;

        var frame = LocalFrame.At(r);
        Vec3[] basis;
        if (normalTo.LengthSquared > 1e-12)
        {
            Vec3 n = normalTo.Normalized();
            Vec3 p1 = n.AnyPerpendicular().Normalized();
            basis = new[] { p1, Vec3.Cross(n, p1).Normalized() };
        }
        else
        {
            basis = new[] { frame.East, frame.North, frame.Up };
        }
        double speed = (v - planet.SurfaceVelocity(r)).Length;
        double delta = MathUtil.Clamp(0.01 * speed, 2.0, 25.0);

        var siteFrame = LocalFrame.At(site);
        double e0x = Vec3.Dot(res.Miss, siteFrame.East), e0y = Vec3.Dot(res.Miss, siteFrame.North);

        // Jacobian columns: d(miss_east, miss_north) / d(dv along basis_i).
        int m = basis.Length;
        double[,] J = new double[2, m];
        for (int i = 0; i < m; i++)
        {
            var p = _predictor.Predict(planet, r, v + basis[i] * delta, ballistic, stopHeight);
            if (!p.Hit)
            {
                res.JacobianValid = false;
                return res;
            }
            Vec3 miss = HorizontalMiss(p.PositionEpoch, site);
            J[0, i] = (Vec3.Dot(miss, siteFrame.East) - e0x) / delta;
            J[1, i] = (Vec3.Dot(miss, siteFrame.North) - e0y) / delta;
        }

        // Minimum-norm solution of J x = -e: x = J^T (J J^T)^-1 (-e).
        double a = 0, b = 0, d = 0;
        for (int i = 0; i < m; i++)
        {
            a += J[0, i] * J[0, i];
            b += J[0, i] * J[1, i];
            d += J[1, i] * J[1, i];
        }
        // Levenberg-Marquardt damping keeps the step sane when the Jacobian is nearly singular
        // (e.g. steep lofted trajectories where along-track and cross-track sensitivities align).
        double lambda = 1e-3 * 0.5 * (a + d);
        a += lambda;
        d += lambda;
        double det = a * d - b * b;
        if (System.Math.Abs(det) < 1e-12 * (a * d + 1e-30))
        {
            res.JacobianValid = false;
            return res;
        }
        double ix = (d * -e0x - b * -e0y) / det;
        double iy = (-b * -e0x + a * -e0y) / det;
        Vec3 dv = Vec3.Zero;
        for (int i = 0; i < m; i++)
        {
            dv += basis[i] * (J[0, i] * ix + J[1, i] * iy);
        }

        if (dv.Length > maxStep) dv = dv.Normalized() * maxStep;
        res.DeltaV = dv;
        res.JacobianValid = dv.IsFinite;
        return res;
    }

    private static void FillMiss(ref Result res, PlanetModel planet, Vec3 r, Vec3 v, Vec3 site)
    {
        res.Miss = HorizontalMiss(res.Impact.PositionEpoch, site);
        res.MissDistance = res.Miss.Length;

        // Ground track direction AT THE SITE: the plane of the (ground-relative) path carried over to the site. The
        // velocity of now projected on the site's horizontal mixed the cross-track miss into the along-track one when the
        // vehicle was far away (a ship a quarter orbit out, site 300 km off the plane: the along-track miss never crossed
        // zero, the deorbit window never came).
        Vec3 up = site.Normalized();
        Vec3 vRel = v - planet.SurfaceVelocity(r);
        Vec3 h = Vec3.Cross(r, vRel);
        Vec3 track = h.LengthSquared > 1e-9 ? Vec3.Cross(h, up).RejectFrom(up) : vRel.RejectFrom(up);
        if (track.LengthSquared < 1e-9) track = up.AnyPerpendicular();
        track = track.Normalized();
        res.MissAlongTrack = Vec3.Dot(res.Miss, track);
        res.MissCrossTrack = Vec3.Dot(res.Miss, Vec3.Cross(up, track));
    }

    /// <summary>Horizontal separation vector of an impact point from the site, measured along the surface.</summary>
    public static Vec3 HorizontalMiss(Vec3 impactEpoch, Vec3 site)
    {
        Vec3 up = site.Normalized();
        double radius = site.Length;
        Vec3 dir = impactEpoch.Normalized();
        double angle = Vec3.Angle(up, dir);
        Vec3 horiz = dir.RejectFrom(up);
        if (horiz.LengthSquared < 1e-24) return Vec3.Zero;
        return horiz.Normalized() * (angle * radius);
    }
}
