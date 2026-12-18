using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Physics;

/// <summary>
/// Everything the guidance needs to know about the body being flown around.
/// Positions are in the body-centred inertial frame (KSA "CCI"), whose +Z is the spin axis.
/// "Epoch" means the body-fixed orientation at the moment the model was captured: a direction
/// rotated back by the body's spin since then, so it can be compared against today's site vectors.
/// </summary>
public sealed class PlanetModel
{
    public double Mu { get; init; }
    public double Radius { get; init; }

    /// <summary>Spin rate about +Z in rad/s.</summary>
    public double RotationRate { get; init; }

    /// <summary>Height above <see cref="Radius"/> where the atmosphere ends (0 = airless).</summary>
    public double AtmosphereHeight { get; init; }

    /// <summary>Largest terrain height above <see cref="Radius"/>, used to skip terrain sampling high up.</summary>
    public double MaxTerrainHeight { get; init; }

    /// <summary>Air density (kg/m^3) at an altitude above <see cref="Radius"/>.</summary>
    public Func<double, double> Density { get; init; } = _ => 0;

    /// <summary>Terrain height above <see cref="Radius"/> for a unit direction in the epoch frame.</summary>
    public Func<Vec3, double>? TerrainHeight { get; init; }

    public Vec3 Omega => new(0, 0, RotationRate);

    public bool HasAtmosphere => AtmosphereHeight > 0;

    public double DensityAt(double altitude) =>
        altitude >= AtmosphereHeight || AtmosphereHeight <= 0 ? 0 : System.Math.Max(0, Density(altitude));

    public double TerrainAt(Vec3 epochDirection) => TerrainHeight?.Invoke(epochDirection) ?? 0;

    public Vec3 Gravity(Vec3 r)
    {
        double r2 = r.LengthSquared;
        double rl = System.Math.Sqrt(r2);
        return r * (-Mu / (r2 * rl));
    }

    /// <summary>Velocity of the air (co-rotating atmosphere) at an inertial position.</summary>
    public Vec3 SurfaceVelocity(Vec3 r) => Vec3.Cross(Omega, r);

    /// <summary>Converts an inertial direction at time offset <paramref name="dt"/> into the epoch body-fixed frame.</summary>
    public Vec3 ToEpoch(Vec3 inertial, double dt) => inertial.RotateZ(-RotationRate * dt);

    /// <summary>Converts an epoch body-fixed vector into the inertial frame at time offset <paramref name="dt"/>.</summary>
    public Vec3 FromEpoch(Vec3 epoch, double dt) => epoch.RotateZ(RotationRate * dt);

    /// <summary>Effective gravity in the rotating frame (gravity + centrifugal) at an inertial position.</summary>
    public Vec3 EffectiveGravity(Vec3 r) => Gravity(r) - Vec3.Cross(Omega, Vec3.Cross(Omega, r));

    /// <summary>A simple exponential atmosphere, handy for tests and the offline simulator.</summary>
    public static Func<double, double> ExponentialAtmosphere(double seaLevelDensity, double scaleHeight) =>
        h => seaLevelDensity * System.Math.Exp(-h / scaleHeight);

    public static PlanetModel Earth() => new()
    {
        Mu = 3.986004418e14,
        Radius = 6_371_000,
        RotationRate = 7.2921159e-5,
        AtmosphereHeight = 140_000,
        MaxTerrainHeight = 0,
        Density = ExponentialAtmosphere(1.225, 8500),
    };

    public static PlanetModel Moon() => new()
    {
        Mu = 4.9048695e12,
        Radius = 1_737_400,
        RotationRate = 2.6617e-6,
        AtmosphereHeight = 0,
        MaxTerrainHeight = 0,
    };
}
