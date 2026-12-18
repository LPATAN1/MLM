using KittenJeb.Core.Math;

namespace KittenJeb.Core.Physics;

/// <summary>
/// Drag of a belly-first Starship in KSA against its angle of attack (nose to the air velocity), relative to the flat
/// belly (90 deg). Measured in the game (flight of 2026-09-30 23:55, V3 ship, whole drag incl. the flaps): CdA 992 m2 at
/// 45-50 deg, 1206 at 50-55, 1272 at 55-60, 1342 at 60-65, 1366 at 65-70, ~1200 at 80-90, 1215 at 90-100; nose first 283.
/// It peaks around 65-70 deg, NOT flat on the belly: a sin-shaped model put the most drag at 80-90 deg, the entry's drag
/// modulation stood on the wrong side of the peak and the switch to the flat belly flop stretched the flight 2.4 km.
/// </summary>
public static class StarshipAero
{
    private static readonly (double aoa, double f)[] Curve =
    {
        (0, 0.23), (20, 0.40), (30, 0.55), (40, 0.72), (47.5, 0.82), (52.5, 0.99), (57.5, 1.05), (62.5, 1.10),
        (67.5, 1.12), (72.5, 1.07), (77.5, 1.00), (82.5, 0.98), (90, 1.00), (100, 1.00), (110, 0.99), (180, 0.23),
    };

    /// <summary>Drag relative to the flat belly at this angle of attack (deg, 0 = nose first, 180 = tail first).</summary>
    public static double BellyDrag(double aoaDeg)
    {
        double a = System.Math.Clamp(aoaDeg, 0, 180);
        for (int i = 1; i < Curve.Length; i++)
        {
            if (a <= Curve[i].aoa)
            {
                var (a0, f0) = Curve[i - 1];
                var (a1, f1) = Curve[i];
                return f0 + (f1 - f0) * (a - a0) / (a1 - a0);
            }
        }
        return Curve[^1].f;
    }

    /// <summary>Angle of attack (deg) of the most drag within [lo, hi].</summary>
    public static double MaxDragAoA(double lo, double hi)
    {
        double best = hi, bestF = double.NegativeInfinity;
        for (double a = lo; a <= hi + 1e-9; a += 0.5)
        {
            double f = BellyDrag(a);
            if (f > bestF) { bestF = f; best = a; }
        }
        return best;
    }

    /// <summary>Cross-flow normal-force coefficient of the hull per planform area (length x diameter) at sin^2 of the
    /// angle of attack: ~1.2 subsonic (Allen's cylinder cross-flow drag), 4/3 hypersonic (Newtonian cylinder).</summary>
    public static double HullCn(double speed)
    {
        double f = System.Math.Clamp((speed - 340) / 400, 0, 1);
        return 1.2 + (4.0 / 3.0 - 1.2) * f;
    }

    /// <summary>Hull lift over KSA's drag at this angle of attack (deg) and speed: `cda90` is KSA's belly-on drag area
    /// (its drag follows <see cref="BellyDrag"/>). What the bank steering rolls about the air velocity.</summary>
    public static double HullLiftOverDrag(HullModel hull, double cda90, double aoaDeg, double speed)
    {
        if (!hull.Valid || cda90 <= 0) return 0;
        double a = System.Math.Clamp(aoaDeg, 0, 180) * System.Math.PI / 180;
        double s = System.Math.Sin(a);
        double lift = hull.Scale * HullCn(speed) * hull.Length * hull.Diameter * s * s * System.Math.Cos(a);
        return lift / (cda90 * System.Math.Max(BellyDrag(aoaDeg), 0.05));
    }
}

/// <summary>
/// Lift of a Starship's hull. KSA gives bodies no lift (one drag force along the air velocity from the bounding box), so
/// a ship falling on its belly cannot glide: tilting it only changes how much it brakes. A real Starship's body lifts
/// (it steers its entry by banking and glides towards the tower in the belly flop). This is the cross-flow normal force
/// of a cylinder, N = q Cn L D sin^2(a), perpendicular to the axis; only its component across the air velocity is added
/// (KSA already applies the drag). Lift over drag: ~0.2 at 45-60 deg, ~0.14 at 70, 0 flat on the belly (90).
/// </summary>
public readonly record struct HullModel(Vec3 AxisBody, double Length, double Diameter, double Scale)
{
    public bool Valid => Scale > 0 && Length > 0 && Diameter > 0 && AxisBody.LengthSquared > 0.5;

    /// <summary>Lift force (body axes, N) for the air flowing at the vehicle with `airBody` (= minus its air velocity).</summary>
    public Vec3 Force(Vec3 airBody, double density)
    {
        if (!Valid || density <= 0) return Vec3.Zero;
        double speed = airBody.Length;
        if (speed < 1) return Vec3.Zero;
        Vec3 u = airBody / speed;
        Vec3 axis = AxisBody.Normalized();
        Vec3 cross = u - axis * Vec3.Dot(u, axis);                 // |cross| = sin(a)
        double s2 = cross.LengthSquared;
        if (s2 < 1e-8) return Vec3.Zero;
        double q = 0.5 * density * speed * speed;
        Vec3 normal = cross.Normalized() * (Scale * q * StarshipAero.HullCn(speed) * Length * Diameter * s2);
        return normal - u * Vec3.Dot(normal, u);                   // the lift part only
    }
}
