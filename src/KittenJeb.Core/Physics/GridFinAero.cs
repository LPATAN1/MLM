using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Physics;

/// <summary>One grid fin, in the vehicle body frame (origin at the centre of mass).</summary>
public struct FinGeometry
{
    /// <summary>Centre of the lattice panel relative to the centre of mass (m).</summary>
    public Vec3 Position;

    /// <summary>Hinge axis: radial, pointing away from the hull. The fin rotates about it.</summary>
    public Vec3 Hinge;

    /// <summary>Through-flow axis of the lattice at zero deflection (along the vehicle's long axis).</summary>
    public Vec3 Through;

    /// <summary>Frontal (lattice) area (m^2).</summary>
    public double Area;

    /// <summary>Maximum deflection (rad).</summary>
    public double MaxDeflection;

    /// <summary>the old part format ModuleControlSurface deflectionLiftCoeff (0 = unknown: physical lattice model).</summary>
    public double PanelDlc;
}

/// <summary>The vehicle's slender body, for the cross-flow lift model.</summary>
public struct BodyGeometry
{
    /// <summary>Long axis (unit, body frame), pointing from the engines to the top.</summary>
    public Vec3 Axis;

    /// <summary>Centre of pressure of the body relative to the centre of mass (m).</summary>
    public Vec3 CenterOfPressure;

    /// <summary>Base (cross-section) area (m^2).</summary>
    public double BaseArea;

    /// <summary>Planform area: length x diameter (m^2).</summary>
    public double PlanformArea;

    /// <summary>
    /// Apply the body lift at the centre of mass (no pitching moment). KSA vehicles are built for an aero model
    /// without lift; the real destabilising moment of body lift tips them over on ascent.
    /// </summary>
    public bool MomentFree;

    public bool Valid => BaseArea > 0 && PlanformArea > 0 && Axis.LengthSquared > 0.5;
}

/// <summary>
/// Aerodynamics of grid fins and of the slender body they steer. KSA models only drag (a bounding-box CdA
/// along the flow), so without this a tilted booster produces no lateral force and fins have nothing to trim.
///
/// Grid fin: a lattice of thin webs parallel to its through-axis. Air crossing it at an angle alpha is turned
/// towards the through-axis, producing a normal force N = q A C_N(alpha) along the lateral flow component
/// (C_N ~ k sin(alpha) cos(alpha), k ~ 3.5 per radian based on frontal area, saturating ~20 deg), plus a large
/// frontal drag (C_D ~ 1.2 face-on). Grid fins choke around Mach 0.85–1.3 (roughly half effective).
///
/// Body: slender-body theory + cross-flow drag: C_N = 2 sin(a) cos(a) (on base area) + 1.2 sin^2(a) (on
/// planform area), acting at the centre of pressure. Only its lift part (perpendicular to the flow) is added,
/// the drag part being KSA's own.
/// </summary>
public static class GridFinAero
{
    public const double FinNormalSlope = 3.5;
    public const double FinMaxNormalCoefficient = 1.6;
    public const double FinDragFaceOn = 1.5;   // lattice fins: high face-on drag (F9-class ~1.5)
    public const double FinDragEdgeOn = 0.15;
    public const double CrossFlowDrag = 1.2;
    public const double SpeedOfSound = 320;

    /// <summary>Effectiveness drop of grid fins in the transonic regime.</summary>
    /// <summary>Use old control-surface lift for fins that carry a the old part format deflectionLiftCoeff.</summary>
    public static bool PanelLift = true;

    /// <summary>Extra multiplier on the fins' normal force (pilot preference).</summary>
    public static double Authority = 1.0;

    // the old part format Physics.cfg LIFTING_SURFACE "Default": sin(AoA) -> Cl (Hermite keys: time, value, inTangent, outTangent)
    private static readonly double[,] PanelLiftKeys =
    {
        { 0, 0, 0, 1.965926 },
        { 0.258819, 0.5114774, 1.990092, 1.905806 },
        { 0.5, 0.9026583, 0.7074468, -0.7074468 },
        { 0.7071068, 0.5926583, -2.087948, -1.990095 },
        { 1, 0, -2.014386, -2.014386 },
    };

    /// <summary>the old part format lift coefficient for a lifting surface at sin(angle of attack) = x.</summary>
    public static double PanelCl(double x)
    {
        x = MathUtil.Clamp(x, 0, 1);
        for (int i = 0; i < PanelLiftKeys.GetLength(0) - 1; i++)
        {
            double t0 = PanelLiftKeys[i, 0], t1 = PanelLiftKeys[i + 1, 0];
            if (x > t1) continue;
            double dt = t1 - t0, u = (x - t0) / dt;
            double h00 = 2 * u * u * u - 3 * u * u + 1, h10 = u * u * u - 2 * u * u + u, h01 = -2 * u * u * u + 3 * u * u, h11 = u * u * u - u * u;
            return h00 * PanelLiftKeys[i, 1] + h10 * dt * PanelLiftKeys[i, 3] + h01 * PanelLiftKeys[i + 1, 1] + h11 * dt * PanelLiftKeys[i + 1, 2];
        }
        return 0;
    }

    public static double TransonicFactor(double mach)
    {
        if (mach < 0.8 || mach > 1.5) return 1.0;
        if (mach < 0.95) return 1.0 - (mach - 0.8) / 0.15 * 0.5;
        if (mach < 1.3) return 0.5;
        return 0.5 + (mach - 1.3) / 0.2 * 0.5;
    }

    /// <summary>
    /// Total aerodynamic force and torque (body frame, about the centre of mass) of the fins and body lift.
    /// </summary>
    /// <param name="airVelocity">Velocity of the air relative to the vehicle, body frame (m/s).</param>
    /// <param name="angularVelocity">Vehicle angular velocity, body frame (rad/s).</param>
    public static void Compute(ReadOnlySpan<FinGeometry> fins, ReadOnlySpan<double> deflections, in BodyGeometry body,
        Vec3 airVelocity, Vec3 angularVelocity, double density, bool includeBody, out Vec3 force, out Vec3 torque)
    {
        force = Vec3.Zero;
        torque = Vec3.Zero;
        if (density <= 0) return;

        for (int i = 0; i < fins.Length; i++)
        {
            ref readonly FinGeometry f = ref fins[i];
            double defl = i < deflections.Length ? MathUtil.Clamp(deflections[i], -f.MaxDeflection, f.MaxDeflection) : 0;
            Vec3 F = FinForce(f, defl, airVelocity - Vec3.Cross(angularVelocity, f.Position), density);
            force += F;
            torque += Vec3.Cross(f.Position, F);
        }

        if (includeBody && body.Valid)
        {
            Vec3 w = airVelocity - Vec3.Cross(angularVelocity, body.CenterOfPressure);
            Vec3 L = BodyLift(body, w, density);
            force += L;
            if (!body.MomentFree) torque += Vec3.Cross(body.CenterOfPressure, L);
        }
    }

    /// <summary>Force of one fin for the local air velocity <paramref name="w"/> (air relative to the fin).</summary>
    public static Vec3 FinForce(in FinGeometry f, double deflection, Vec3 w, double density)
    {
        double speed2 = w.LengthSquared;
        if (speed2 < 1e-6 || f.Area <= 0) return Vec3.Zero;
        double speed = System.Math.Sqrt(speed2);
        double q = 0.5 * density * speed2;
        Vec3 through = f.Through.RotateAbout(f.Hinge, deflection);
        Vec3 wHat = w / speed;
        double cosA = Vec3.Dot(wHat, through);
        Vec3 lateral = wHat - through * cosA;           // flow component across the lattice
        double sinA = lateral.Length;
        double eff = TransonicFactor(speed / SpeedOfSound);
        Vec3 normal = Vec3.Zero;
        if (sinA > 1e-9)
        {
            double fn;
            if (PanelLift && f.PanelDlc > 0)
            {
                // the old part format ModuleControlSurface: lift[kN] = Q[Pa] * 0.036 (liftMultiplier) * deflectionLiftCoeff * Cl(sin AoA)
                fn = q * 36.0 * f.PanelDlc * PanelCl(sinA) * eff;
            }
            else
            {
                double cn = MathUtil.Clamp(FinNormalSlope * sinA * System.Math.Abs(cosA), 0, FinMaxNormalCoefficient) * eff;
                fn = q * f.Area * cn;
            }
            normal = lateral / sinA * (fn * Authority);
        }
        double cd = FinDragEdgeOn + (FinDragFaceOn - FinDragEdgeOn) * System.Math.Abs(cosA);
        Vec3 drag = wHat * (q * f.Area * cd);
        return normal + drag;
    }

    /// <summary>Lift (perpendicular to the flow) of the slender body.</summary>
    public static Vec3 BodyLift(in BodyGeometry body, Vec3 w, double density)
    {
        double speed2 = w.LengthSquared;
        if (speed2 < 1e-6) return Vec3.Zero;
        double speed = System.Math.Sqrt(speed2);
        double q = 0.5 * density * speed2;
        Vec3 wHat = w / speed;
        double cosA = Vec3.Dot(wHat, body.Axis);
        Vec3 lateral = wHat - body.Axis * cosA;
        double sinA = lateral.Length;
        if (sinA < 1e-9) return Vec3.Zero;
        double cn = 2 * sinA * System.Math.Abs(cosA) * body.BaseArea + CrossFlowDrag * sinA * sinA * body.PlanformArea;
        Vec3 normal = lateral / sinA * (q * cn);
        return normal - wHat * Vec3.Dot(normal, wHat); // lift part only; KSA already applies the drag part
    }

    /// <summary>Extra drag area (Cd*A) the fins add when face-on to the flow.</summary>
    public static double FinDragArea(ReadOnlySpan<FinGeometry> fins)
    {
        double a = 0;
        foreach (var f in fins) a += f.Area * FinDragFaceOn;
        return a;
    }
}
