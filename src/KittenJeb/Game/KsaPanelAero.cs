using System;
using System.Runtime.CompilerServices;
using BepuUtilities.Memory;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KSA;
using KSA.Aero;

namespace KittenJeb.Game;

/// <summary>
/// KSA 6067's panel aerodynamics (PhysicsStates.ComputeAerodynamicLoads: an aero mesh built from the parts' colliders,
/// a supersonic local-inclination panel method plus skin friction) replaced the old box drag, which only pushed along the
/// air. Measured 12-12 (10 km drop, 196 t ship): the belly fell 51 -> 56 m/s, and a tilt of the belly pushed it 2-3x
/// harder than in October, because two forces our mod added for the old drag are now ALSO in KSA's:
///  - the hull lift (Flaps.HullModel, added in the physics because the box drag had none) - KSA's panels lift the hull;
///  - the flaps and grid fins (our plate models) - KSA meshes their colliders as fixed plates.
/// So: the hull is KSA's (our hull lift is not added while KSA's panel aero runs on that vehicle), the moving control
/// surfaces are ours (their colliders are left out of KSA's aero mesh), and the guidance's belly-steering model asks
/// KSA's own panel method for the hull force at a trial attitude, on a private copy of the flow state (the game's copy
/// belongs to the physics thread).
/// </summary>
internal static class KsaPanelAero
{
    public static bool Hooked { get; private set; }

    public static void Apply(Harmony h)
    {
        try
        {
            var add = AccessTools.Method(typeof(AeroMeshSource), nameof(AeroMeshSource.AddCollider));
            if (add == null) { Log.Info("panel aero: AeroMeshSource.AddCollider not found (pre-6067 KSA: box drag)"); return; }
            h.Patch(add, prefix: new HarmonyMethod(typeof(KsaPanelAero), nameof(AddColliderPrefix)));
            // our Starships / boosters fly KSA's previous drag (the box drag + our hull lift and flaps), as in October: the
            // whole catch was tuned on it, and KSA's panel method is supersonic-only even for a 50 m/s belly flop (their
            // note). Two drops on the panels (12-12) put the flip 30 m short. Other vehicles keep KSA's new aero.
            var flow = AccessTools.Method(typeof(Aerodynamics), nameof(Aerodynamics.GetSurfaceFlow));
            if (flow != null && Config.Current.Starship.ClassicAeroOnOurShips)
                h.Patch(flow, prefix: new HarmonyMethod(typeof(KsaPanelAero), nameof(SurfaceFlowPrefix)));
            // 6067's classic drag also got a torque: the force applied at the geometry centre instead of the centre of mass
            // (locationBody = MassToGeometry). 5707 applied it at the CoM. On a belly-flopping Starship that torque beat the
            // flaps and tipped it tail-down (12-12 drop 7: AoA 150 deg). Our ships keep the 5707 behaviour.
            var drag = AccessTools.Method(typeof(PhysicsStates), "ComputeDrag");
            if (drag != null && Config.Current.Starship.ClassicAeroOnOurShips && drag.GetParameters().Length >= 11)
                h.Patch(drag, prefix: new HarmonyMethod(typeof(KsaPanelAero), nameof(DragPrefix)));
            Hooked = true;
            Log.Info(Config.Current.Starship.ClassicAeroOnOurShips
                ? "panel aero: vehicles with our flaps or grid fins fly KSA's classic drag (+ our hull lift and flaps), the rest KSA's panel aero"
                : "panel aero: flap and grid fin colliders left out of KSA's aero mesh (our moving surfaces carry them); hull lift by KSA");
        }
        catch (Exception ex) { Log.Error("panel aero: hook failed", ex); }
    }

    /// <summary>True when the collider's part is a control surface our physics already models.</summary>
    public static bool IsOurSurface(Part? part)
    {
        if (part == null) return false;
        string id = part.FullPart?.Template?.Id ?? part.Template?.Id ?? "";
        if (id.Length == 0) return false;
        if (Flaps.Hooked && Flaps.Defs.ContainsKey(id)) return true;
        if (GridFins.PhysicsHooked && GridFins.IsFinTemplate(id)) return true;
        return false;
    }

    private static bool AddColliderPrefix(ColliderModule collider, ref bool __result)
    {
        try
        {
            if (IsOurSurface(collider.Parent)) { __result = false; return false; }
        }
        catch { }
        return true;
    }

    private static readonly ConditionalWeakTable<Aerodynamics, StrongBox<bool>> Classic = new();

    /// <summary>This aero mesh belongs to a vehicle with our flaps or grid fins (its parts, by template).</summary>
    private static bool IsClassic(Aerodynamics a)
    {
        if (!Config.Current.Starship.ClassicAeroOnOurShips) return false;
        return Classic.GetValue(a, x =>
        {
            bool ours = false;
            try
            {
                foreach (string id in x.Source?.PartNames ?? Array.Empty<string>())
                    if ((Flaps.Hooked && Flaps.Defs.ContainsKey(id)) || (GridFins.PhysicsHooked && GridFins.IsFinTemplate(id))) { ours = true; break; }
            }
            catch { }
            return new StrongBox<bool>(ours);
        }).Value;
    }

    /// <summary>Our ships: the classic drag acts at the centre of mass, as in 5707 (no drag torque).</summary>
    private static void DragPrefix(ref double3 locationBody)
    {
        try
        {
            Vehicle? v = GridFins.CurrentPhysicsVehicle;
            if (v != null && (Flaps.Get(v) != null || GridFins.Get(v)?.HasFins == true)) locationBody = double3.Zero;
        }
        catch { }
    }

    /// <summary>No panel flow for our ships: PhysicsStates then runs its classic box drag (the 5707 one).</summary>
    private static bool SurfaceFlowPrefix(Aerodynamics __instance, ref AeroSurfaceFlow? __result)
    {
        try
        {
            if (IsClassic(__instance)) { __result = null; return false; }
        }
        catch { }
        return true;
    }

    /// <summary>KSA's panel aero is what moves this vehicle (its aero mesh has faces and it is not one of ours on the
    /// classic drag).</summary>
    public static bool ActiveFor(PartTree? parts)
    {
        try
        {
            Aerodynamics? a = parts?.Aerodynamics;
            return a?.Mesh?.Surface is { FaceCount: > 0 } && !IsClassic(a);
        }
        catch { return false; }
    }

    private sealed class Probe
    {
        public Aerodynamics? Source;
        public AeroSurfaceFlow? Flow;
        public BufferPool? Pool;
        public double CostMs;
    }

    private static readonly ConditionalWeakTable<Vehicle, Probe> Probes = new();

    /// <summary>
    /// Main thread: KSA's aerodynamic force (N, body axes) for the air coming at the vehicle with velocity
    /// <paramref name="airBody"/> (body axes, air relative to the vehicle), at the given density, temperature and the
    /// atmosphere's gas. Null when KSA's panel aero is not running on this vehicle.
    /// </summary>
    public static Func<Vec3, double, Vec3>? ForceModel(Vehicle v)
    {
        try
        {
            Aerodynamics? aero = v.Parts?.Aerodynamics;
            AeroSurface? surface = aero?.Mesh?.Surface;
            if (aero == null || surface == null || surface.FaceCount == 0 || IsClassic(aero)) return null;
            PhysicalAtmosphere? atm = v.Orbit?.Parent?.GetPhysicalAtmosphere();
            if (atm == null) return null;
            var probe = Probes.GetValue(v, _ => new Probe());
            if (!ReferenceEquals(probe.Source, aero) || probe.Flow == null)
            {
                probe.Pool?.Clear();
                probe.Pool = new BufferPool();
                probe.Flow = new AeroSurfaceFlow(surface, probe.Pool);
                probe.Source = aero;
            }
            double alt = v.GetPositionCci().Length() - v.Orbit!.Parent!.MeanRadius;
            AtmosphericConditions c = atm.ComputeConditionsAtAltitude(alt);
            double temperature = c.Temperature;
            double gamma = atm.Mixture.ComputeGamma(temperature);
            double sos = atm.Mixture.ComputeSpeedOfSound(temperature);
            System.Numerics.Vector3 com = v.Props.CenterOfMassAsmb.ToBepu();
            AeroSurfaceFlow flow = probe.Flow!;
            AtmosphericMixture mix = atm.Mixture;
            return (airBody, density) =>
            {
                double speed = airBody.Length;
                if (speed < 1 || !(density > 0) || !(sos > 0)) return Vec3.Zero;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Vec3 dir = airBody / speed;
                var dirB = new System.Numerics.Vector3((float)dir.X, (float)dir.Y, (float)dir.Z);
                flow.Update(dirB);
                var law = new LocalInclinationLaw((float)(speed / sos), (float)gamma);
                var friction = new SkinFrictionLaw(mix, temperature, density, speed, null);
                SurfaceLoads loads = law.ComputeLoads(flow, in friction, dirB, System.Numerics.Vector3.Zero, com);
                double q = 0.5 * density * speed * speed;
                var f = loads.ForcePerDynamicPressure;
                probe.CostMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                return new Vec3(f.X * q, f.Y * q, f.Z * q);
            };
        }
        catch (Exception ex)
        {
            Log.Debug($"panel aero probe: {ex.Message}");
            return null;
        }
    }

    public static double LastCostMs(Vehicle v) => Probes.TryGetValue(v, out var p) ? p.CostMs : 0;
}
