using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Ascent planner: reads the vehicle's stages from KSA's own per-sequence performance (the numbers the VAB shows:
/// wet mass, propellant, thrust, Isp), adds sea-level and vacuum thrust of each stage's engines, and flies the ASCENT
/// guidance over them in the simulator (background thread) to answer: can it reach the target orbit, with what left,
/// and how much can the first stage keep for its landing.
/// </summary>
internal static class AscentPlan
{
    internal sealed class Job
    {
        public Vehicle Vehicle = null!;
        public bool FindReserve;
        public Task? Task;
        public AscentPlanResult? Result;
        public double Reserve;
        public List<StageSpec> Stages = new();
        public List<(AscentProfile profile, AscentPlanResult result)> Profiles = new();
        public string Error = "";
        public double StartedAt;
        public bool Done => Task == null || Task.IsCompleted;
    }

    public static Job? Current { get; private set; }

    /// <summary>Stages that burn, in firing order, from KSA's sequence performance.</summary>
    public static List<StageSpec> BuildStages(Vehicle v)
    {
        var list = new List<StageSpec>();
        PartTree tree = v.Parts;
        tree.PerformanceSequences.RecomputeIfDirty();
        ReadOnlySpan<SequencePerformance> perf = tree.PerformanceSequences.PerformanceSequences;
        bool anyThrust = false;
        foreach (var q in perf) anyThrust |= q.Thrust > 0;
        if (!anyThrust)
        {
            // flight vehicles: KSA only fills the table on demand
            tree.PerformanceSequences.RecomputeForFlight((float)v.PhysicsEnvironment.AtmosphericPressure);
            perf = tree.PerformanceSequences.PerformanceSequences;
        }
        if (Log.Verbose)
            for (int k = 0; k < perf.Length; k++)
                Log.Debug($"planner: sequence {k}: thrust {perf[k].Thrust / 1000:0} kN, Isp {perf[k].Isp:0}, wet {perf[k].WetMass / 1000:0.0} t, fuel {perf[k].FuelMass / 1000:0.0} t, burned {perf[k].BurnedFuelMass / 1000:0.0} t, dv {perf[k].DeltaV:0}");
        double cda0 = 0;
        try
        {
            double3 noseFirst = double3.UnitX.Transform(v.Helm2Body);
            cda0 = KsaBridge.KsaDragArea(v, noseFirst);
        }
        catch
        {
        }
        double wet0 = 0;
        for (int i = 0; i < perf.Length; i++)
        {
            var p = perf[i];
            double burn = p.BurnedFuelMass > 0 ? p.BurnedFuelMass : p.FuelMass;
            if (!(p.Thrust > 0) || !(burn > 1) || !(p.WetMass > 0)) continue;
            var (sl, vac, flow) = EngineThrust(p);
            if (!(vac > 0))
            {
                vac = p.Thrust;
                sl = p.Thrust;
                flow = p.MassFlowRate > 0 ? p.MassFlowRate : p.Thrust / System.Math.Max(p.Isp * 9.80665, 1);
            }
            if (wet0 <= 0) wet0 = p.WetMass;
            list.Add(new StageSpec
            {
                Name = $"Stage {list.Count + 1}",
                WetMass = p.WetMass,
                BurnMass = System.Math.Min(burn, p.WetMass * 0.999),
                ThrustSeaLevel = sl,
                ThrustVacuum = vac,
                MassFlow = flow,
                DragArea = cda0 > 0 ? cda0 * System.Math.Pow(p.WetMass / wet0, 2.0 / 3.0) : 0,
            });
        }
        return list;
    }

    /// <summary>Sea-level and vacuum thrust (and vacuum flow) of the engines that fire in a sequence.</summary>
    private static (double sl, double vac, double flow) EngineThrust(in SequencePerformance p)
    {
        double sl = 0, vac = 0, flow = 0;
        try
        {
            if (p.PhaseEngineParts == null) return (0, 0, 0);
            var seen = new HashSet<Part>();
            foreach (var set in p.PhaseEngineParts)
            {
                foreach (Part part in set)
                {
                    if (!seen.Add(part)) continue;
                    foreach (Rocket r in part.SubtreeModules.Get<Rocket>())
                    {
                        if (r.Cores.Length == 0) return (0, 0, 0);
                        foreach (RocketCore core in r.Cores)   // KSA 6067: a Rocket drives several cores
                        {
                        if (core is SolidMotor) return (0, 0, 0);   // solids: use KSA's figures
                        RocketCoreConditions c = core.ComputeConditions(1f);
                        foreach (RocketNozzle n in core.Nozzles)
                        {
                            var pv = n.ComputePerformance(in c, 0f).GetRocketPerformance();
                            var ps = n.ComputePerformance(in c, 101325f).GetRocketPerformance();
                            vac += pv.TotalThrust;
                            sl += ps.TotalThrust;
                            flow += pv.MassFlowRate;
                        }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"planner: engine thrust failed: {ex.Message}");
            return (0, 0, 0);
        }
        return (sl, vac, flow);
    }

    /// <summary>Copy of the planet model safe for a worker thread: tabulated density, no terrain callback.</summary>
    private static Core.Physics.PlanetModel SafePlanet(Core.Physics.PlanetModel p)
    {
        double top = System.Math.Max(p.AtmosphereHeight, 0);
        const double step = 250;
        int n = (int)(top / step) + 2;
        var table = new double[n];
        for (int i = 0; i < n; i++) table[i] = p.HasAtmosphere ? p.DensityAt(i * step) : 0;
        return new Core.Physics.PlanetModel
        {
            Mu = p.Mu,
            Radius = p.Radius,
            RotationRate = p.RotationRate,
            AtmosphereHeight = p.AtmosphereHeight,
            MaxTerrainHeight = 0,
            TerrainHeight = null,
            Density = h =>
            {
                if (!(h >= 0)) return table.Length > 0 ? table[0] : 0;
                double x = h / step;
                int i = (int)x;
                if (i >= table.Length - 1) return 0;
                double f = x - i;
                return table[i] * (1 - f) + table[i + 1] * f;
            },
        };
    }

    public static void Start(Vehicle v, bool findReserve)
    {
        if (Current != null && !Current.Done) return;
        var job = new Job { Vehicle = v, FindReserve = findReserve, StartedAt = KsaBridge.Now };
        try
        {
            job.Stages = BuildStages(v);
            var planet = SafePlanet(KsaBridge.Planet(v.Orbit.Parent));
            Vec3 pos = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
            var settings = Config.Current.Ascent.Clone();
            double margin = System.Math.Clamp(settings.PlanMargin, 0, 0.5);
            double reserve = settings.BoosterReserve;
            var stages = job.Stages;
            if (stages.Count == 0)
            {
                job.Error = "no stage with engines and propellant";
                Current = job;
                return;
            }
            job.Task = Task.Run(() =>
            {
                try
                {
                    if (findReserve)
                    {
                        var (res, best) = AscentPlanner.MaxBoosterReserve(planet, pos, settings, stages, margin);
                        job.Reserve = res;
                        job.Result = best;
                    }
                    else
                    {
                        job.Reserve = reserve;
                        job.Result = AscentPlanner.Simulate(planet, pos, settings, stages, reserve, margin);
                        foreach (var prof in new[] { AscentProfile.Balanced, AscentProfile.Lofted, AscentProfile.Shallow })
                        {
                            var st = settings.Clone();
                            st.Profile = prof;
                            job.Profiles.Add((prof, AscentPlanner.Simulate(planet, pos, st, stages, reserve, margin)));
                        }
                    }
                }
                catch (Exception ex)
                {
                    job.Error = ex.Message;
                }
            });
        }
        catch (Exception ex)
        {
            job.Error = ex.Message;
        }
        Current = job;
    }
}
