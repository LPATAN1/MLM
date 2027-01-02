using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A ship standing on its legs stays where it stands while its weight changes (434). KSA keeps the place of the centre of mass: 1532 t pumped into S93 asleep on Mars brought that down 3.49 m inside the hull, and
/// the hull went up as much, its feet 2.7 m over the ground (01-01-2027, user: "ahora flota xd"). Awake, its springs and the ground see to it; asleep nobody did.
/// </summary>
internal static class StandStill
{
    private static readonly Dictionary<Vehicle, double3> Hulls = new();        // where the origin of its parts is (ccf) since its weight began to be changed (main thread)

    /// <summary>It stands on legs of ours and nobody else holds it.</summary>
    public static bool Is(Vehicle v, Situation s) => s.HasTerrainContact() && v is not KittenEva && LegSuspension.Get(v)?.Physics is { Feet.Length: > 0 } && !Tower.IsAnchored(v) && !GroundCrew.GroundHold.Is(v);

    /// <summary>Where the origin of its parts is, and back: the place of the centre of mass that leaves it there.</summary>
    internal static double3 HullOf(double3 at, double3 com, doubleQuat turn) => at - com.Transform(turn);
    internal static double3 PlaceFor(double3 hull, double3 com, doubleQuat turn) => hull + com.Transform(turn);

    /// <summary>Inside a step: what its centre of mass moved by in it, its place moves too.</summary>
    public static void InStep(VehicleUpdateState st, float3 was)
    {
        ref readonly VehicleProperties p = ref st.GetReadOnlyProps();
        if (p.CenterOfMassAsmb == was || !p.Situation.IsOnRails() || !Is(st.ReadOnlyVehicle, p.Situation)) return;
        st.Kinematic.PositionPhys += Shift(was, p.CenterOfMassAsmb, st.Kinematic.Body2Phys);
    }
    internal static double3 Shift(float3 was, float3 now, doubleQuat turn) => (double3.Unpack(now) - double3.Unpack(was)).Transform(turn);

    /// <summary>Main thread, around a recompute of its weight: first where the hull is, afterwards the hull back there. A step that ends in between writes the place and not always the weight, so it is the
    /// hull that is remembered and not by how much it moved: done again each frame, it comes out the same.</summary>
    public static void Before(Vehicle v)
    {
        PhysicsStates ps = v.GetPhysicsStatesMutable();
        if (!ps.Props.Situation.IsOnRails() || v.Parent is not Celestial || !Is(v, ps.Props.Situation)) { Hulls.Remove(v); return; }
        if (Hulls.ContainsKey(v)) return;
        PhysicsStates.GetStatesCcf(in ps.Origin, in ps.Kinematic, out double3 at, out double3 _, out doubleQuat turn);
        Hulls[v] = HullOf(at, double3.Unpack(ps.Props.CenterOfMassAsmb), turn);
    }

    public static void After(Vehicle v)
    {
        if (!Hulls.TryGetValue(v, out double3 hull) || v.Parent is not Celestial c) return;
        PhysicsStates ps = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in ps.Origin, in ps.Kinematic, out double3 at, out double3 _, out doubleQuat turn);
        double3 want = PlaceFor(hull, double3.Unpack(ps.Props.CenterOfMassAsmb), turn);
        double d = (want - at).Length();
        if (d is > 1e-4 and < 20) ps.UpdateFromSurface(ps.Origin.Time, c, want, turn, ps.Props.Situation);
    }

    public static void Forget(Vehicle v) => Hulls.Remove(v);
    public static void Clear() => Hulls.Clear();

    /// <summary>How far up (m; down: less than 0) a ship asleep has to go for its feet to be on the ground, from how high they are over it, one with another. 0: as she is (her springs give some).</summary>
    internal static double Settle(double feet) => double.IsFinite(feet) && Math.Abs(feet) < 15 && (feet > 0.12 || feet < -0.35) ? -0.03 - feet : 0;

    /// <summary>A ship of before, sunk load after load (428 to 432) or left in the air by a fill (433): her feet on the ground. False: she is not asleep yet, ask again.</summary>
    public static bool OnHerFeet(Vehicle v)
    {
        try
        {
            if (!v.Situation.IsOnRails() || !v.Situation.HasTerrainContact()) return false;
            if (v.Parent is not Celestial c || !Is(v, v.Situation) || LegSuspension.Get(v)?.Physics is not { } legs) return true;
            PhysicsStates ps = v.GetPhysicsStatesMutable();
            PhysicsStates.GetStatesCcf(in ps.Origin, in ps.Kinematic, out double3 at, out double3 _, out doubleQuat turn);
            double sum = 0;
            foreach (var f in legs.Feet) { double3 p = at + f.PosBody.Transform(turn); sum += p.Length() - c.MeanRadius - c.GetTerrainHeightFromDirCcf(double3.Normalize(p), true); }
            double feet = sum / legs.Feet.Length, up = Settle(feet);
            Log($"'{v.Id}': her {legs.Feet.Length} feet {feet:0.00} m over the ground{(up == 0 ? "" : $", moved {up:+0.00;-0.00} m onto them")}");
            if (up != 0) ps.UpdateFromSurface(ps.Origin.Time, c, at + double3.Normalize(at) * up, turn, ps.Props.Situation);
        }
        catch (Exception ex) { Util.Log.Warn($"'{v.Id}': could not be set on her feet: {ex.Message}"); }
        return true;
    }
    private static void Log(FormattableString s) => Util.Log.Info(FormattableString.Invariant(s));
}
