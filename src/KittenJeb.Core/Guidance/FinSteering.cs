using System;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Turns desired motions into grid-fin deflections, using the same aerodynamic model the physics applies.
/// Everything in the vehicle body frame (origin at the centre of mass).
/// </summary>
public static class FinSteering
{
    /// <summary>
    /// Deflections that make the total aerodynamic torque (fins + body, including the natural weathercock
    /// moment) equal <paramref name="torqueDesired"/> in the least-squares sense (regularised, clamped).
    /// </summary>
    public static double[] DeflectionsForTorque(ReadOnlySpan<FinGeometry> fins, in BodyGeometry body, Vec3 air, Vec3 omega,
        double density, Vec3 torqueDesired, double regularisation = 1e-3)
    {
        int n = fins.Length;
        var result = new double[n];
        if (n == 0 || density <= 0) return result;

        var zero = new double[n];
        GridFinAero.Compute(fins, zero, body, air, omega, density, includeBody: true, out _, out Vec3 t0);

        // Torque sensitivity of each fin (finite difference at zero deflection).
        const double eps = 0.02;
        var J = new Vec3[n];
        for (int i = 0; i < n; i++)
        {
            zero[i] = eps;
            GridFinAero.Compute(fins, zero, body, air, omega, density, includeBody: true, out _, out Vec3 ti);
            zero[i] = 0;
            J[i] = (ti - t0) / eps;
        }

        // delta = J^T (J J^T + lambda I)^-1 (tau_des - tau_0)
        Vec3 rhs = torqueDesired - t0;
        double[,] M = new double[3, 3];
        double trace = 0;
        for (int i = 0; i < n; i++)
        {
            double[] c = { J[i].X, J[i].Y, J[i].Z };
            for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++)
                M[a, b] += c[a] * c[b];
        }
        for (int a = 0; a < 3; a++) trace += M[a, a];
        double lambda = regularisation * System.Math.Max(trace, 1e-9);
        for (int a = 0; a < 3; a++) M[a, a] += lambda;
        if (!Solve3(M, new[] { rhs.X, rhs.Y, rhs.Z }, out var y)) return result;
        Vec3 yv = new(y[0], y[1], y[2]);
        for (int i = 0; i < n; i++)
        {
            result[i] = MathUtil.Clamp(Vec3.Dot(J[i], yv), -fins[i].MaxDeflection, fins[i].MaxDeflection);
        }
        return result;
    }

    /// <summary>
    /// Torque that turns the long axis towards <paramref name="desiredAxis"/> with the given natural frequency
    /// and damping, and damps roll. Uses a simple diagonal inertia (axial, lateral).
    /// </summary>
    public static Vec3 AttitudeTorque(Vec3 axis, Vec3 desiredAxis, Vec3 omega, double inertiaLateral, double inertiaAxial,
        double naturalFrequency = 1.2, double damping = 0.85)
    {
        Vec3 err = Vec3.Cross(axis, desiredAxis); // rotation vector (small angles), perpendicular to both
        double s = err.Length;
        double c = Vec3.Dot(axis, desiredAxis);
        if (s > 1e-9) err = err / s * System.Math.Atan2(s, c);
        Vec3 omegaRoll = axis * Vec3.Dot(omega, axis);
        Vec3 omegaLat = omega - omegaRoll;
        double wn2 = naturalFrequency * naturalFrequency;
        Vec3 lat = (err * wn2 - omegaLat * (2 * damping * naturalFrequency)) * inertiaLateral;
        Vec3 roll = omegaRoll * (-2 * damping * naturalFrequency * inertiaAxial);
        return lat + roll;
    }

    /// <summary>
    /// Lateral force per radian of tilt of the long axis away from the flow (fins neutral), and the sign that
    /// relates tilt direction to force direction: tilting the axis towards e gives a force of
    /// sign * slope * angle along e.
    /// </summary>
    public static (double slope, double sign) TiltAuthority(ReadOnlySpan<FinGeometry> fins, in BodyGeometry body, Vec3 air, double density)
    {
        if (density <= 0 || air.LengthSquared < 1) return (0, 1);
        const double angle = 3 * MathUtil.Deg2Rad;
        Vec3 axis = body.Axis;
        Vec3 e = air.RejectFrom(axis);
        e = e.LengthSquared > 1e-6 ? e.Normalized() : axis.AnyPerpendicular();
        // Tilting the axis towards e by `angle` is the same as rotating the air the other way.
        Vec3 rotAxis = Vec3.Cross(axis, e).Normalized();
        Vec3 airTilted = air.RotateAbout(rotAxis, -angle);
        // Held (trimmed) attitude: the fins deflect to cancel the aerodynamic moment at the tilted attitude, and
        // that trim force counts too (with fins it can outweigh, even reverse, the body lift).
        double[] trim1 = fins.Length > 0 ? DeflectionsForTorque(fins, body, airTilted, Vec3.Zero, density, Vec3.Zero) : new double[0];
        double[] trim0 = fins.Length > 0 ? DeflectionsForTorque(fins, body, air, Vec3.Zero, density, Vec3.Zero) : new double[0];
        GridFinAero.Compute(fins, trim1, body, airTilted, Vec3.Zero, density, includeBody: true, out Vec3 f1, out _);
        GridFinAero.Compute(fins, trim0, body, air, Vec3.Zero, density, includeBody: true, out Vec3 f0, out _);
        double along = Vec3.Dot(f1 - f0, e);
        return (System.Math.Abs(along) / angle, along >= 0 ? 1 : -1);
    }

    private static bool Solve3(double[,] A, double[] b, out double[] x)
    {
        x = new double[3];
        double det =
            A[0, 0] * (A[1, 1] * A[2, 2] - A[1, 2] * A[2, 1]) -
            A[0, 1] * (A[1, 0] * A[2, 2] - A[1, 2] * A[2, 0]) +
            A[0, 2] * (A[1, 0] * A[2, 1] - A[1, 1] * A[2, 0]);
        if (System.Math.Abs(det) < 1e-300) return false;
        for (int k = 0; k < 3; k++)
        {
            var m = (double[,])A.Clone();
            for (int r = 0; r < 3; r++) m[r, k] = b[r];
            x[k] = (m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) -
                    m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) +
                    m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0])) / det;
        }
        return true;
    }
}
