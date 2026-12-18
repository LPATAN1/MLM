using System.Collections.Generic;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// One Starship flap as a flat plate whose centre and normal (body frame, relative to the CoM) are known across its
/// travel (the converter samples the old ship parts's hinge every 15 deg).
/// </summary>
public sealed class FlapModel
{
    public double[] Angles = System.Array.Empty<double>();
    public Vec3[] Centers = System.Array.Empty<Vec3>();
    public Vec3[] Normals = System.Array.Empty<Vec3>();
    public double Area;
    public double Lo;
    public double Hi = 90;
    /// <summary>+1 fore of the CoM, -1 aft (set by the host from the geometry).</summary>
    public double Fore;

    public (Vec3 center, Vec3 normal) At(double angle)
    {
        int n = Angles.Length;
        if (n == 0) return (Vec3.Zero, Vec3.UnitX);
        if (angle <= Angles[0]) return (Centers[0], Normals[0]);
        for (int i = 1; i < n; i++)
        {
            if (angle <= Angles[i])
            {
                double f = (angle - Angles[i - 1]) / System.Math.Max(Angles[i] - Angles[i - 1], 1e-9);
                return (Vec3.Lerp(Centers[i - 1], Centers[i], f), Vec3.Lerp(Normals[i - 1], Normals[i], f).Normalized());
            }
        }
        return (Centers[n - 1], Normals[n - 1]);
    }
}

/// <summary>
/// Starship attitude control through its flaps. The flaps are drag plates (the old ship parts: liftMultiplier 0): opening a flap
/// adds drag at its position. A PD law gives the body torque the attitude needs; a damped least-squares allocation
/// on the numerical flap Jacobian turns it into flap angles around a trim, within 0..90 deg.
/// </summary>
public static class FlapControl
{
    /// <summary>Normal-force coefficient of a flat plate: ~1.28 sin a subsonic (Hoerner), 2 sin^2 a Newtonian
    /// hypersonic, blended through the transonic.</summary>
    public static double PlateCn(double sinA, double speed)
    {
        double sub = 1.28 * sinA, hyp = 2 * sinA * sinA;
        double f = System.Math.Clamp((speed - 340) / 400, 0, 1);
        return sub + (hyp - sub) * f;
    }

    /// <summary>Force and torque (about the CoM) of one plate. airBody: air velocity relative to the vehicle.</summary>
    public static void Plate(Vec3 center, Vec3 normal, double area, Vec3 airBody, Vec3 omegaBody, double density, out Vec3 force, out Vec3 torque)
    {
        Vec3 air = airBody - Vec3.Cross(omegaBody, center);
        double v = air.Length;
        force = Vec3.Zero;
        torque = Vec3.Zero;
        if (v < 1 || area <= 0 || density <= 0) return;
        double vn = Vec3.Dot(air, normal);
        double q = 0.5 * density * v * v;
        force = normal * (System.Math.Sign(vn) * q * area * PlateCn(System.Math.Abs(vn) / v, v));
        torque = Vec3.Cross(center, force);
    }

    public static void Total(IReadOnlyList<FlapModel> flaps, double[] angles, Vec3 airBody, Vec3 omegaBody, double density, out Vec3 force, out Vec3 torque)
    {
        force = Vec3.Zero;
        torque = Vec3.Zero;
        for (int i = 0; i < flaps.Count; i++)
        {
            var (c, n) = flaps[i].At(angles[i]);
            Plate(c, n, flaps[i].Area, airBody, omegaBody, density, out Vec3 f, out Vec3 t);
            force += f;
            torque += t;
        }
    }

    /// <summary>
    /// Flap angles giving `torqueWanted` (body frame). Box-constrained, regularised least squares solved by projected
    /// Gauss-Newton from the previous command:
    ///     min |T(a) - Tw|^2 / S^2 + mu |a - trim|^2 + nu |a - previous|^2,   Lo &lt;= a &lt;= Hi
    /// S = the torque scale (demand or flap capability). The old damped least squares restarted from the trim every
    /// tick with almost no damping: when the demand exceeded what the flaps can give, which flaps saturated changed
    /// from tick to tick and the answers jumped stop to stop (the pilot's wobbling V3 flap; 2400 reversals/min in the
    /// sim with the real flap layouts). Warm start + the smoothness term make the answer continuous; an impossible
    /// demand gets the closest achievable torque instead of a limit cycle.
    /// </summary>
    public static double[] Allocate(IReadOnlyList<FlapModel> flaps, double[] trim, Vec3 torqueWanted, Vec3 airBody, Vec3 omegaBody, double density,
        double[]? previous = null)
    {
        int n = flaps.Count;
        var ang = new double[n];
        for (int i = 0; i < n; i++)
            ang[i] = System.Math.Clamp(previous != null && previous.Length == n ? previous[i] : trim[i], flaps[i].Lo, flaps[i].Hi);
        if (n == 0 || density <= 0 || airBody.Length < 5) return ang;
        var prev = (double[])ang.Clone();
        const double mu = 2e-4, nu = 1e-3;          // per deg^2, against a normalised torque error of 1
        var J = new Vec3[n];
        for (int iter = 0; iter < 6; iter++)
        {
            Total(flaps, ang, airBody, omegaBody, density, out _, out Vec3 t0);
            double cap = 0;
            for (int i = 0; i < n; i++)
            {
                const double d = 2.0;
                double a0 = System.Math.Max(ang[i] - d, flaps[i].Lo), a1 = System.Math.Min(ang[i] + d, flaps[i].Hi);
                var (c0, n0) = flaps[i].At(a0);
                var (c1, n1) = flaps[i].At(a1);
                Plate(c0, n0, flaps[i].Area, airBody, omegaBody, density, out _, out Vec3 tA);
                Plate(c1, n1, flaps[i].Area, airBody, omegaBody, density, out _, out Vec3 tB);
                J[i] = (tB - tA) / System.Math.Max(a1 - a0, 1e-6);   // torque per degree
                cap += J[i].Length * (flaps[i].Hi - flaps[i].Lo) * 0.5;
            }
            double S = System.Math.Max(torqueWanted.Length, 0.1 * cap) + 1e-9;
            double inv = 1.0 / (S * S);
            Vec3 err = torqueWanted - t0;
            // normal equations: (J^T J / S^2 + (mu + nu) I) delta = J^T err / S^2 - mu (a - trim) - nu (a - prev)
            var A = new double[n, n];
            var b = new double[n];
            for (int i = 0; i < n; i++)
            {
                for (int k = 0; k < n; k++) A[i, k] = Vec3.Dot(J[i], J[k]) * inv;
                A[i, i] += mu + nu;
                b[i] = Vec3.Dot(J[i], err) * inv - mu * (ang[i] - trim[i]) - nu * (ang[i] - prev[i]);
            }
            var delta = SolveN(A, b, n);
            double moved = 0;
            for (int i = 0; i < n; i++)
            {
                double na = System.Math.Clamp(ang[i] + delta[i], flaps[i].Lo, flaps[i].Hi);
                moved = System.Math.Max(moved, System.Math.Abs(na - ang[i]));
                ang[i] = na;
            }
            if (moved < 0.05) break;
        }
        return ang;
    }

    /// <summary>Gaussian elimination with partial pivoting (small dense systems).</summary>
    private static double[] SolveN(double[,] A, double[] b, int n)
    {
        var x = (double[])b.Clone();
        var M = (double[,])A.Clone();
        for (int c = 0; c < n; c++)
        {
            int piv = c;
            for (int r = c + 1; r < n; r++) if (System.Math.Abs(M[r, c]) > System.Math.Abs(M[piv, c])) piv = r;
            if (System.Math.Abs(M[piv, c]) < 1e-300) return new double[n];
            if (piv != c)
            {
                for (int k = 0; k < n; k++) (M[c, k], M[piv, k]) = (M[piv, k], M[c, k]);
                (x[c], x[piv]) = (x[piv], x[c]);
            }
            for (int r = c + 1; r < n; r++)
            {
                double f = M[r, c] / M[c, c];
                if (f == 0) continue;
                for (int k = c; k < n; k++) M[r, k] -= f * M[c, k];
                x[r] -= f * x[c];
            }
        }
        for (int c = n - 1; c >= 0; c--)
        {
            double sum = x[c];
            for (int k = c + 1; k < n; k++) sum -= M[c, k] * x[k];
            x[c] = sum / M[c, c];
        }
        return x;
    }

    private static Vec3 Solve3(double a00, double a01, double a02, double a11, double a12, double a22, Vec3 b)
    {
        // symmetric 3x3 by Cramer's rule
        double c00 = a11 * a22 - a12 * a12, c01 = a02 * a12 - a01 * a22, c02 = a01 * a12 - a02 * a11;
        double det = a00 * c00 + a01 * c01 + a02 * c02;
        if (System.Math.Abs(det) < 1e-300) return Vec3.Zero;
        double c11 = a00 * a22 - a02 * a02, c12 = a01 * a02 - a00 * a12, c22 = a00 * a11 - a01 * a01;
        return new Vec3(c00 * b.X + c01 * b.Y + c02 * b.Z, c01 * b.X + c11 * b.Y + c12 * b.Z, c02 * b.X + c12 * b.Y + c22 * b.Z) / det;
    }

    /// <summary>
    /// PD attitude law: body torque that brings the body frame to `desired` (both body->world) with natural frequency
    /// wn and damping zeta; inertia diagonal (body).
    /// </summary>
    public static Vec3 AttitudeTorque(Mat3 bodyToWorld, Mat3 desired, Vec3 omegaBody, Vec3 inertiaDiag, double wn, double zeta, Vec3 omegaWantedBody = default,
        double maxRate = double.PositiveInfinity)
    {
        // error rotation in the body frame: R_err = R^T * R_des
        Mat3 err = bodyToWorld.Transpose() * desired;
        Vec3 e = err.RotationVector();
        // large turns (the flip) at a bounded rate: the steady rate of this PD is wn e / (2 zeta); unbounded, the
        // flip spun up to 38 deg/s that the gimbals could not stop again
        double eMax = 2 * zeta * maxRate / wn;
        if (e.Length > eMax) e = e * (eMax / e.Length);
        Vec3 w = omegaBody - omegaWantedBody;
        Vec3 alpha = e * (wn * wn) - w * (2 * zeta * wn);
        return new Vec3(alpha.X * inertiaDiag.X, alpha.Y * inertiaDiag.Y, alpha.Z * inertiaDiag.Z);
    }

    /// <summary>
    /// Belly-flop glide steering: the flaps' drag pushes along -belly, so tilting the belly away from the wanted
    /// lateral direction by phi gives (F/m) sin(phi) of lateral acceleration (KSA's body drag stays along the air
    /// velocity and does not help). Returns the tilted attitude and the authority (m/s^2) at `maxTiltDeg`.
    /// </summary>
    public static (Vec3 nose, Vec3 belly, double authority) SteerBelly(Vec3 nose, Vec3 belly, Vec3 aeroAccel, double flapForce, double mass, double maxTiltDeg = 25)
    {
        double aMax = mass > 0 ? flapForce / mass : 0;
        double authority = aMax * System.Math.Sin(maxTiltDeg * MathUtil.Deg2Rad);
        Vec3 a = aeroAccel.RejectFrom(belly);
        if (aMax <= 1e-6 || a.LengthSquared < 1e-8) return (nose, belly, authority);
        double s = System.Math.Min(a.Length / aMax, System.Math.Sin(maxTiltDeg * MathUtil.Deg2Rad));
        double phi = System.Math.Asin(s);
        Vec3 d = a.Normalized();
        Vec3 b2 = (belly * System.Math.Cos(phi) - d * System.Math.Sin(phi)).Normalized();
        Vec3 n2 = nose.RejectFrom(b2);
        if (n2.LengthSquared < 1e-8) return (nose, belly, authority);
        return (n2.Normalized(), b2, authority);
    }

    /// <summary>
    /// Glide by the flap MODEL: the tilt of the belly-first attitude that makes the flaps' force give the wanted lateral
    /// acceleration. The flaps' lateral force under a tilt depends on their layout and angles (the old ship parts V3 at 30 deg pushes
    /// one way, at 50-70 deg the other), so the old "force turns with the belly" rule glided the wrong way or not at
    /// all. Finite differences of the real force over two small tilts about axes across the flow give a 2x2 Jacobian;
    /// the tilt solves it, capped at maxTiltDeg. Body frame given by noseBody/bellyBody (the flap models' frame).
    /// Returns the steered nose/belly and the lateral authority (m/s2) the smallest direction can count on.
    /// </summary>
    public static (Vec3 nose, Vec3 belly, double authority) SteerBellyModel(Vec3 nose, Vec3 belly, Vec3 aeroAccel, Vec3 airVelocity,
        IReadOnlyList<FlapModel> flaps, double[] trim, double density, double mass, Vec3 noseBody, Vec3 bellyBody, double maxTiltDeg = 25,
        bool bankOnly = false, Vec3 up = default, HullModel hull = default, System.Func<Vec3, double, Vec3>? bodyAero = null)
    {
        if (flaps.Count == 0 || density <= 0 || mass <= 0 || airVelocity.Length < 5) return (nose, belly, 0);
        Mat3 r0 = Mat3.FromTwoVectors(noseBody, bellyBody, nose, belly);         // body -> world
        Vec3 flow = airVelocity.Normalized();
        if (bankOnly && up.LengthSquared > 0.5)
            return BankOnly(r0, nose, belly, aeroAccel, airVelocity, flow, up, flaps, trim, density, mass, noseBody, bellyBody, maxTiltDeg, hull, bodyAero);
        Vec3 e1 = Vec3.Cross(flow, nose);
        if (e1.LengthSquared < 1e-6) e1 = Vec3.Cross(flow, belly);
        e1 = e1.Normalized();
        Vec3 e2 = Vec3.Cross(flow, e1).Normalized();
        Vec3 Force(Mat3 r)
        {
            Vec3 airBody = -r.TransposeTimes(airVelocity);
            Total(flaps, trim, airBody, Vec3.Zero, density, out Vec3 fb, out _);
            // the body's own aero: the game's (KSA 6067 panel method) when the host gives it, else our hull-lift model
            return r * (fb + (bodyAero != null ? bodyAero(airBody, density) : hull.Force(airBody, density)));
        }
        const double d = 3.0 * MathUtil.Deg2Rad;
        Vec3 f0 = Force(r0);
        Vec3 f1 = Force((Mat3.AxisAngle(e1, d) * r0).Orthonormalized());
        Vec3 f2 = Force((Mat3.AxisAngle(e2, d) * r0).Orthonormalized());
        // lateral force (e1, e2 components) per radian of tilt about e1 / e2
        double j11 = Vec3.Dot(f1 - f0, e1) / d, j21 = Vec3.Dot(f1 - f0, e2) / d;
        double j12 = Vec3.Dot(f2 - f0, e1) / d, j22 = Vec3.Dot(f2 - f0, e2) / d;
        double maxT = maxTiltDeg * MathUtil.Deg2Rad;
        // authority: the weakest lateral direction at full tilt (smallest singular value of J)
        double a = j11 * j11 + j21 * j21, b = j11 * j12 + j21 * j22, c = j12 * j12 + j22 * j22;
        double tr = a + c, disc = System.Math.Sqrt(System.Math.Max(tr * tr / 4 - (a * c - b * b), 0));
        double sMin = System.Math.Sqrt(System.Math.Max(tr / 2 - disc, 0));
        // with hull lift the guidance turns the nose along the miss (the hull lifts when it pitches): the strong direction
        double sAuth = hull.Valid ? System.Math.Sqrt(tr / 2 + disc) : sMin;
        double authority = sAuth * maxT / mass;
        Vec3 want = aeroAccel * mass;
        double w1 = Vec3.Dot(want, e1) - Vec3.Dot(f0, e1), w2 = Vec3.Dot(want, e2) - Vec3.Dot(f0, e2);
        if (aeroAccel.LengthSquared < 1e-10) return (nose, belly, authority);
        double det = j11 * j22 - j12 * j21;
        if (System.Math.Abs(det) < 1e-9) return (nose, belly, authority);
        double t1 = (j22 * w1 - j12 * w2) / det, t2 = (-j21 * w1 + j11 * w2) / det;
        double tn = System.Math.Sqrt(t1 * t1 + t2 * t2);
        if (tn > maxT) { t1 *= maxT / tn; t2 *= maxT / tn; }
        Mat3 r = (Mat3.AxisAngle(e1, t1) * Mat3.AxisAngle(e2, t2) * r0).Orthonormalized();
        return ((r * noseBody).Normalized(), (r * bellyBody).Normalized(), authority);
    }

    /// <summary>
    /// Hypersonic glide: bank about the velocity only, which leaves the angle of attack (the entry's range control)
    /// alone; steers the cross-track component of the wanted acceleration. Pitching for lateral force fought the drag
    /// modulation (commanded 40-80 deg, flown 2-24 deg, the range swinging tens of km).
    /// </summary>
    private static (Vec3 nose, Vec3 belly, double authority) BankOnly(Mat3 r0, Vec3 nose, Vec3 belly, Vec3 aeroAccel, Vec3 airVelocity,
        Vec3 flow, Vec3 up, IReadOnlyList<FlapModel> flaps, double[] trim, double density, double mass, Vec3 noseBody, Vec3 bellyBody, double maxTiltDeg,
        HullModel hull, System.Func<Vec3, double, Vec3>? bodyAero = null)
    {
        Vec3 cross = Vec3.Cross(flow, up);
        if (cross.LengthSquared < 1e-6) return (nose, belly, 0);
        cross = cross.Normalized();
        Vec3 Force(Mat3 r)
        {
            Vec3 airBody = -r.TransposeTimes(airVelocity);
            Total(flaps, trim, airBody, Vec3.Zero, density, out Vec3 fb, out _);
            // the body's own aero: the game's (KSA 6067 panel method) when the host gives it, else our hull-lift model
            return r * (fb + (bodyAero != null ? bodyAero(airBody, density) : hull.Force(airBody, density)));
        }
        const double d = 3.0 * MathUtil.Deg2Rad;
        double f0 = Vec3.Dot(Force(r0), cross);
        double j = (Vec3.Dot(Force((Mat3.AxisAngle(flow, d) * r0).Orthonormalized()), cross) - f0) / d;
        double maxT = maxTiltDeg * MathUtil.Deg2Rad;
        double authority = System.Math.Abs(j) * maxT / mass;
        if (System.Math.Abs(j) < 1e-6 || aeroAccel.LengthSquared < 1e-10) return (nose, belly, authority);
        double want = Vec3.Dot(aeroAccel, cross) * mass - f0;
        double bank = System.Math.Clamp(want / j, -maxT, maxT);
        Mat3 r = (Mat3.AxisAngle(flow, bank) * r0).Orthonormalized();
        return ((r * noseBody).Normalized(), (r * bellyBody).Normalized(), authority);
    }

    /// <summary>
    /// The commanded attitude turns at most maxAngle (rad) from the previous command: a belly-flop target that jumped
    /// (glide tilt re-solved across the transonic sign change of the flap forces) spun the pilot's V3 at 100 deg/s.
    /// </summary>
    public static Mat3 RateLimit(Mat3 previous, Mat3 target, double maxAngle)
    {
        Vec3 rv = (previous.Transpose() * target).RotationVector();
        double a = rv.Length;
        if (a <= maxAngle || a < 1e-9) return target;
        return (previous * Mat3.AxisAngle(rv / a, maxAngle)).Orthonormalized();
    }

    /// <summary>
    /// Desired frame for a new nose direction with the least rotation from the current attitude (the roll follows):
    /// a Starship flip from belly-down to engines-down is a pure pitch-up, the belly ending where the nose was.
    /// </summary>
    public static Mat3 LeastRotation(Mat3 current, Vec3 newNose)
    {
        Vec3 x = current.C0, n = newNose.Normalized();
        Vec3 axis = Vec3.Cross(x, n);
        double ang = Vec3.Angle(x, n);
        if (axis.LengthSquared < 1e-12) axis = ang > 1 ? current.C1 : Vec3.UnitX;
        Mat3 r = Mat3.AxisAngle(axis.Normalized(), ang);
        return (r * current).Orthonormalized();
    }

    /// <summary>
    /// Belly-first attitude: nose pitched `aoaDeg` above the velocity (in the vertical plane), belly facing the flow.
    /// 90 deg = belly flop (nose horizontal, pointing `horizFallback` when falling straight down).
    /// </summary>
    public static (Vec3 nose, Vec3 belly) BellyAttitude(Vec3 vRel, Vec3 up, Vec3 horizFallback, double aoaDeg)
    {
        Vec3 vh = vRel.Normalized();
        if (vh.LengthSquared < 0.5) vh = -up;
        Vec3 uPerp = up.RejectFrom(vh);
        if (uPerp.LengthSquared < 1e-4)
        {
            // falling straight down: "up relative to the velocity" is the horizontal direction the nose should take
            uPerp = horizFallback.RejectFrom(vh);
            if (uPerp.LengthSquared < 1e-6) uPerp = vh.AnyPerpendicular();
        }
        else if (Vec3.Dot(vh, up) < -0.5 && horizFallback.LengthSquared > 0 && horizFallback.RejectFrom(vh).LengthSquared > 1e-6)
        {
            // steeper than 30 deg: the nose keeps the heading it came in with. "Up relative to the velocity" turns
            // 180 deg whenever the glide reverses the horizontal motion near the target (the ship yawed 165 deg)
            uPerp = horizFallback.RejectFrom(vh);
        }
        uPerp = uPerp.Normalized();
        double a = aoaDeg * MathUtil.Deg2Rad;
        Vec3 nose = vh * System.Math.Cos(a) + uPerp * System.Math.Sin(a);
        Vec3 belly = vh * System.Math.Sin(a) - uPerp * System.Math.Cos(a);
        return (nose.Normalized(), belly.Normalized());
    }
}
