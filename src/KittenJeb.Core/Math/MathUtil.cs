using System;

namespace KittenJeb.Core.Math;

public static class MathUtil
{
    public const double Deg2Rad = System.Math.PI / 180.0;
    public const double Rad2Deg = 180.0 / System.Math.PI;
    public const double G0 = 9.80665;

    public static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

    public static double Clamp01(double v) => Clamp(v, 0, 1);
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>First order low pass filter with time constant <paramref name="tau"/>.</summary>
    public static double LowPass(double previous, double sample, double dt, double tau)
    {
        if (!double.IsFinite(previous)) return sample;
        if (tau <= 0) return sample;
        double alpha = dt / (tau + dt);
        return previous + (sample - previous) * alpha;
    }

    public static Vec3 LowPass(Vec3 previous, Vec3 sample, double dt, double tau)
    {
        if (!previous.IsFinite) return sample;
        if (tau <= 0) return sample;
        double alpha = dt / (tau + dt);
        return previous + (sample - previous) * alpha;
    }

    public static double WrapPi(double a)
    {
        a %= 2 * System.Math.PI;
        if (a > System.Math.PI) a -= 2 * System.Math.PI;
        if (a < -System.Math.PI) a += 2 * System.Math.PI;
        return a;
    }

    public static double Wrap2Pi(double a)
    {
        a %= 2 * System.Math.PI;
        if (a < 0) a += 2 * System.Math.PI;
        return a;
    }

    /// <summary>Rocket equation delta-v.</summary>
    public static double DeltaV(double exhaustVelocity, double wetMass, double dryMass)
    {
        if (exhaustVelocity <= 0 || wetMass <= 0 || dryMass <= 0 || dryMass >= wetMass) return 0;
        return exhaustVelocity * System.Math.Log(wetMass / dryMass);
    }

    /// <summary>
    /// Limits the angle between <paramref name="dir"/> and <paramref name="axis"/> to <paramref name="maxAngle"/>,
    /// rotating <paramref name="dir"/> towards <paramref name="axis"/> in their common plane. Both unit vectors.
    /// </summary>
    public static Vec3 LimitAngle(Vec3 dir, Vec3 axis, double maxAngle)
    {
        double angle = Vec3.Angle(dir, axis);
        if (angle <= maxAngle) return dir;
        Vec3 perp = dir.RejectFrom(axis);
        if (perp.LengthSquared < 1e-18) perp = axis.AnyPerpendicular();
        perp = perp.Normalized();
        return (axis * System.Math.Cos(maxAngle) + perp * System.Math.Sin(maxAngle)).Normalized();
    }
}
