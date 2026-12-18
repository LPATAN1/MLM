using System;
using System.Collections.Generic;
using System.Globalization;
using KittenJeb.Core.Math;
using KittenJeb.Core.Orbital;
using KittenJeb.Core.Physics;
using KittenJeb.Core.Simulation;

namespace KittenJeb.Core.Guidance;

/// <summary>One burning stage of a rocket, as the host reports it (per staging sequence).</summary>
public sealed class StageSpec
{
    public string Name = "";
    /// <summary>Whole-vehicle mass when this stage ignites (kg).</summary>
    public double WetMass;
    /// <summary>Propellant this stage burns (kg).</summary>
    public double BurnMass;
    public double ThrustSeaLevel;
    public double ThrustVacuum;
    /// <summary>Propellant flow at full throttle (kg/s).</summary>
    public double MassFlow;
    /// <summary>Drag area Cd*A (m^2) of the vehicle flying this stage.</summary>
    public double DragArea;

    public double ExhaustVelocity => MassFlow > 0 ? ThrustVacuum / MassFlow : 0;
    public double DeltaVVacuum => ExhaustVelocity > 0 && WetMass > BurnMass ? ExhaustVelocity * System.Math.Log(WetMass / (WetMass - BurnMass)) : 0;
}

public sealed class StagePlanResult
{
    public string Name = "";
    public double PropellantLeft;
    public double DeltaVUsed;
    public double BurnTime;
}

public sealed class AscentPlanResult
{
    public bool Orbit;
    public bool MarginOk;
    public double Apoapsis, Periapsis;
    public double TimeToOrbit;
    /// <summary>Propellant left in the stage that reached orbit (kg) and its delta-v (m/s).</summary>
    public double FinalPropellantLeft, FinalDeltaVLeft, FinalMarginFraction;
    /// <summary>Delta-v short of orbit when the propellant ran out (m/s, 0 when it made it).</summary>
    public double DeltaVShort;
    public List<StagePlanResult> Stages = new();

    public bool HasBooster;
    public double BoosterReserveFraction;
    public double MecoAltitude, MecoSurfaceSpeed, MecoHorizontalSpeed, MecoDownrange, MecoTime;
    /// <summary>First stage after separation: propellant kept and the delta-v it gives the empty booster.</summary>
    public double BoosterPropellant, BoosterDeltaV;
    /// <summary>Rough delta-v a return to the launch site / a downrange landing needs from MECO (m/s).</summary>
    public double RtlsDeltaVNeeded, DownrangeDeltaVNeeded;
    public string Failure = "";

    public string Summary()
    {
        var c = CultureInfo.InvariantCulture;
        if (!Orbit) return string.Format(c, "NO ORBIT: {0} (Ap {1:0} km, Pe {2:0} km, ~{3:0} m/s short)", Failure, Apoapsis / 1000, Periapsis / 1000, DeltaVShort);
        return string.Format(c, "ORBIT {0:0}x{1:0} km, {2:0.0} t ({3:0} m/s, {4:0}%) left{5}", Periapsis / 1000, Apoapsis / 1000,
            FinalPropellantLeft / 1000, FinalDeltaVLeft, FinalMarginFraction * 100, MarginOk ? "" : " - BELOW MARGIN");
    }
}

/// <summary>
/// Flies the ascent guidance over a staged vehicle in the simulator to tell, before launch, whether the rocket can
/// reach the target orbit with the settings chosen, how much it keeps, and what the first stage has left for a
/// landing when it is cut off with a reserve (Falcon-9 style MECO).
/// </summary>
public static class AscentPlanner
{
    public static AscentPlanResult Simulate(PlanetModel planet, Vec3 launchPosition, AscentSettings settings, IReadOnlyList<StageSpec> stages,
        double boosterReserve = 0, double marginFraction = 0.05, double dt = 0.1, double maxTime = 3000)
    {
        var res = new AscentPlanResult { BoosterReserveFraction = boosterReserve, HasBooster = stages.Count > 1 };
        if (stages.Count == 0)
        {
            res.Failure = "no stage with engines";
            return res;
        }
        var st0 = stages[0];
        var veh = new SimVehicle
        {
            Mass = st0.WetMass,
            DryMass = st0.WetMass - st0.BurnMass,
            MaxThrustSeaLevel = st0.ThrustSeaLevel,
            MaxThrustVacuum = st0.ThrustVacuum,
            MassFlowMax = st0.MassFlow,
            DragArea = st0.DragArea,
            SlewRate = 6 * MathUtil.Deg2Rad,
            AngularAccel = 4 * MathUtil.Deg2Rad,
            BottomOffset = 10,
        };
        Vec3 up = launchPosition.Normalized();
        veh.Position = up * (launchPosition.Length + 2);
        veh.Velocity = planet.SurfaceVelocity(veh.Position);
        veh.Axis = up;
        var sim = new LandingSimulation(planet, veh, launchPosition) { GroundSupport = true, Dt = dt };
        var g = new AscentGuidance(settings.Clone());
        var s0 = sim.Measure();
        s0.Contact = true;
        g.Start(s0, planet);

        int stage = 0;
        double stageStart = 0, stageStartProp = veh.Propellant;
        double ignitionAt = 0;
        double keepFirst = stages.Count > 1 ? MathUtil.Clamp(boosterReserve, 0, 0.9) * st0.BurnMass : 0;
        Vec3 site0 = launchPosition;

        while (sim.Time < maxTime && g.IsActive)
        {
            var s = sim.Measure();
            if (sim.Time < ignitionAt) s.MaxThrust = 0;   // separation gap
            var cmd = g.Step(s, planet);
            if (sim.Time < ignitionAt) cmd = cmd with { EngineOn = false, Throttle = 0 };
            sim.ApplyCommand(cmd);
            sim.Integrate(out _);
            if (sim.Time > 3) sim.GroundSupport = false;

            double keep = stage == 0 ? keepFirst : 0;
            if (veh.Propellant <= keep + 1e-3 && sim.Time >= ignitionAt)
            {
                var sr = new StagePlanResult
                {
                    Name = stages[stage].Name,
                    PropellantLeft = veh.Propellant,
                    DeltaVUsed = stages[stage].ExhaustVelocity * System.Math.Log(System.Math.Max(stageStartProp + veh.DryMass, 1) / System.Math.Max(veh.Mass, 1)),
                    BurnTime = sim.Time - stageStart,
                };
                res.Stages.Add(sr);
                if (stage == 0 && stages.Count > 1)
                {
                    // MECO: where the booster is and what it keeps for coming home
                    Vec3 r = veh.Position, v = veh.Velocity;
                    Vec3 vs = v - planet.SurfaceVelocity(r);
                    Vec3 u = r.Normalized();
                    res.MecoAltitude = r.Length - planet.Radius;
                    res.MecoSurfaceSpeed = vs.Length;
                    res.MecoHorizontalSpeed = vs.RejectFrom(u).Length;
                    res.MecoDownrange = Geo.SurfaceDistance(planet.ToEpoch(r, sim.Time), site0, planet.Radius);
                    res.MecoTime = sim.Time;
                    double boosterDry = System.Math.Max(st0.WetMass - st0.BurnMass - stages[1].WetMass, 1);
                    res.BoosterPropellant = veh.Propellant;
                    res.BoosterDeltaV = st0.ExhaustVelocity * System.Math.Log((boosterDry + veh.Propellant) / boosterDry);
                    // boostback cancels the downrange speed and flies it back (~1.9x), then entry + landing burns
                    res.RtlsDeltaVNeeded = 1.9 * res.MecoHorizontalSpeed + 900;
                    res.DownrangeDeltaVNeeded = 900;
                }
                stage++;
                if (stage >= stages.Count) break;
                var sp = stages[stage];
                veh.Mass = sp.WetMass;
                veh.DryMass = sp.WetMass - sp.BurnMass;
                veh.MaxThrustSeaLevel = sp.ThrustSeaLevel;
                veh.MaxThrustVacuum = sp.ThrustVacuum;
                veh.MassFlowMax = sp.MassFlow;
                veh.DragArea = sp.DragArea;
                stageStart = sim.Time;
                stageStartProp = veh.Propellant;
                ignitionAt = sim.Time + 2;
            }
        }
        foreach (var _ in g.Events.Drain()) { }

        var el = OrbitMath.Elements(veh.Position, veh.Velocity, planet.Mu);
        res.Apoapsis = el.ApoapsisRadius - planet.Radius;
        res.Periapsis = el.PeriapsisRadius - planet.Radius;
        res.TimeToOrbit = sim.Time;
        double atmo = planet.HasAtmosphere ? planet.AtmosphereHeight : 0;
        res.Orbit = g.Phase == AscentPhase.Done && el.IsBound && res.Periapsis > atmo;
        if (res.Orbit)
        {
            int last = System.Math.Min(stage, stages.Count - 1);
            var sp = stages[last];
            res.FinalPropellantLeft = veh.Propellant;
            res.FinalDeltaVLeft = sp.ExhaustVelocity > 0 ? sp.ExhaustVelocity * System.Math.Log(veh.Mass / System.Math.Max(veh.Mass - veh.Propellant, 1)) : 0;
            res.FinalMarginFraction = sp.BurnMass > 0 ? veh.Propellant / sp.BurnMass : 0;
            res.MarginOk = res.FinalMarginFraction >= marginFraction;
        }
        else
        {
            res.Failure = stage >= stages.Count ? "out of propellant" : g.Phase == AscentPhase.Aborted ? "guidance aborted" : "timeout";
            // what was missing: circular speed at the target minus what the vehicle has (rough)
            double vCirc = OrbitMath.CircularSpeed(planet.Mu, planet.Radius + settings.TargetAltitude);
            double vh = veh.Velocity.RejectFrom(veh.Position.Normalized()).Length * veh.Position.Length / (planet.Radius + settings.TargetAltitude);
            res.DeltaVShort = System.Math.Max(vCirc - vh, 0);
        }
        return res;
    }

    /// <summary>
    /// Largest share of the first stage's propellant that can be kept for its landing while the vehicle still reaches
    /// orbit with the margin (bisection over the reserve). Returns 0 and the plain result when even 0 fails.
    /// </summary>
    public static (double reserve, AscentPlanResult result) MaxBoosterReserve(PlanetModel planet, Vec3 launchPosition, AscentSettings settings,
        IReadOnlyList<StageSpec> stages, double marginFraction = 0.05)
    {
        var baseRes = Simulate(planet, launchPosition, settings, stages, 0, marginFraction);
        if (!baseRes.Orbit || !baseRes.MarginOk || stages.Count < 2) return (0, baseRes);
        double lo = 0, hi = 0.8;
        AscentPlanResult best = baseRes;
        for (int i = 0; i < 9; i++)
        {
            double mid = 0.5 * (lo + hi);
            var r = Simulate(planet, launchPosition, settings, stages, mid, marginFraction);
            if (r.Orbit && r.MarginOk)
            {
                lo = mid;
                best = r;
            }
            else
            {
                hi = mid;
            }
        }
        return (lo, best);
    }
}
