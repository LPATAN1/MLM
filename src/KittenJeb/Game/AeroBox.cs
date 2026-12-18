using System;
using System.Runtime.CompilerServices;
using BepuPhysics;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA's drag is (bounding-box CdA + 0.1 x box surface) x q, with the box taken from the vehicle's colliders - but it
/// is only measured in Vehicle.UpdateAfterPartTreeModification (spawn, staging). Animated parts move their colliders
/// afterwards without the box following: a vehicle measured with its landing legs in their authored rest pose (spread)
/// flies the whole ascent with the drag of spread legs (the user's RAPTOR: ~720 m2 nose-first, measured from its
/// telemetry, instead of ~170 with the legs folded). This re-measures the box from the colliders' current poses, exactly like
/// Vehicle.UpdateCollisionGeometry does, and re-derives KSA's aero properties when it changed.
/// </summary>
internal static class AeroBox
{
    private const long IntervalMs = 500;
    private const float Tolerance = 0.25f;

    private sealed class Seen
    {
        public long NextCheck;
    }

    private static readonly ConditionalWeakTable<Vehicle, Seen> _seen = new();

    public static void Update(Vehicle v)
    {
        if (!Config.Current.AeroBoxFollowsAnimation) return;
        // A Starship ship in the air keeps its box: following the flaps re-measured it every 0.5 s (14.1 <-> 15.2 m wide),
        // KSA's drag and the predicted drag shook +-5 %, the entry prediction +-20 km and more, the drag modulation chased
        // the noise with the angle of attack and the flaps see-sawed after it (18:16 flight: 22 km long, 18.7 km at the end).
        // The flaps' own drag and lift come from their plates (Flaps.PlateForces), not from the box.
        if (Config.Current.Starship.FreezeShipDragBox && Flaps.Get(v) != null && !KsaBridge.OnGround(v)) return;
        var seen = _seen.GetOrCreateValue(v);
        long now = Environment.TickCount64;
        if (now < seen.NextCheck) return;
        seen.NextCheck = now + IntervalMs;

        var colliders = v.Parts.Modules.Get<ColliderModule>();
        if (colliders.Length == 0) return;
        var shapes = ConstraintSim.ReadOnlyShapes;
        var min = new System.Numerics.Vector3(float.MaxValue);
        var max = new System.Numerics.Vector3(float.MinValue);
        foreach (ColliderModule c in colliders)
        {
            if (!c.Handle.Exists) continue;
            var pose = new RigidPose(c.PositionVehicleAsmb.ToBepu(), c.Collider2VehicleAsmb.ToBepu());
            shapes.UpdateBounds(pose, c.Handle, out BepuUtilities.BoundingBox b);
            min = System.Numerics.Vector3.Min(min, b.Min);
            max = System.Numerics.Vector3.Max(max, b.Max);
        }
        if (!(max.X > min.X)) return;
        var size = max - min;

        ref readonly VehicleProperties props = ref v.Props;
        var box = props.BoundingBoxAsmb;
        float w = box.HalfWidth * 2, h = box.HalfHeight * 2, l = box.HalfLength * 2;
        if (Math.Abs(size.X - w) < Tolerance && Math.Abs(size.Y - h) < Tolerance && Math.Abs(size.Z - l) < Tolerance) return;

        double before = NoseArea(props);
        var states = v.GetPhysicsStatesMutable();
        states.Props.BoundingBoxAsmb = new BepuPhysics.Collidables.Box(size.X, size.Y, size.Z);
        states.Props.GeometricCenterAsmb = Float3Ex.FromBepu(0.5f * (min + max));
        states.Props.BoundingSphereRadiusBody = states.Props.ComputeBoundingSphereRadiusBody();
        states.Props.RecomputeAerodynamicProperties();
        double after = NoseArea(v.Props);
        Log.Info($"drag box '{v.Id}': {w:0.0} x {h:0.0} x {l:0.0} m -> {size.X:0.0} x {size.Y:0.0} x {size.Z:0.0} m " +
                 $"(animated parts moved since KSA measured it); nose-first drag area {before:0} -> {after:0} m2");
    }

    /// <summary>KSA drag area flying nose-first (+X): box CdA + 0.1 x surface.</summary>
    public static double NoseArea(in VehicleProperties props) =>
        props.AerodynamicCdABody.ComputeCdA(new double3(1, 0, 0)) + 0.1 * props.TotalSurfaceArea;
}
