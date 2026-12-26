using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Constraints;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS elevator cage on real ropes (user 10-28: "con físicas reales, como KAS"). While it hangs below the airlock the
/// cage is a vehicle of its own (KJHLS_ELV_POD, tools/hls/elevator.py: the cage's mesh, a floor and two side walls as
/// colliders, 900 kg) tied to the HLS by four Bepu DistanceLimit joints - KAS's cable: a maximum length only, slack when
/// shorter - from the sheaves on the booms' ends to the cage's lugs. The winch pays the four out together (KittenJeb's
/// elevator clip time, so the drawn cables and the turning sheaves follow it); the cage swings, sets down on the ground and
/// the ropes go slack. Back at the top the vehicle goes and the animated cage comes back.
/// KSA's sim holds no joints of its own: they are added in its Simulate prefix whenever both bodies are in the same
/// ConstraintSim, and taken out before KSA removes either body (Bepu must not lose a body under a joint).
/// </summary>
internal static class HlsRope
{
    public const string PodId = "KJHLS_ELV_POD";
    // anchors (tools/hls/elevator.py): where the cable leaves each sheave on the booms run out (nose part frame) and the
    // cage's lugs (cage frame); sheave (side, z) ties to lug (side, z - 3.05)
    private const double SheaveX = -0.7053, BoomY = 1.0, Travel = 2.65, CageZ0 = 3.05, LugX = 0.97;
    private static readonly double[] CableZ = { 2.40, 3.70 };

    private sealed class Rig
    {
        public required Vehicle Hls, Pod;
        public readonly double[] L0 = new double[4];       // each rope's length when the cage was let go
        public double Payout;                              // winch: metres paid out since
        public ConstraintSim? Sim;
        public BodyHandle A, B;
        public readonly ConstraintHandle[] H = new ConstraintHandle[4];
        public bool Joined;
        public double LastLog = double.NegativeInfinity;
        public bool Grounded;
    }
    private static readonly Dictionary<Vehicle, Rig> Rigs = new();

    public static bool Active(Vehicle hls) => Rigs.ContainsKey(hls);
    public static Vehicle? Pod(Vehicle hls) => Rigs.TryGetValue(hls, out var r) ? r.Pod : null;
    public static bool PodGrounded(Vehicle hls) => Rigs.TryGetValue(hls, out var r) && r.Grounded;
    public static double Payout(Vehicle hls) => Rigs.TryGetValue(hls, out var r) ? r.Payout : 0;
    public static Vehicle? OwnerOf(Vehicle pod)
    {
        foreach (var r in Rigs.Values) if (r.Pod == pod) return r.Hls;
        return null;
    }

    // ------------------------------------------------------------------------------------------------ geometry

    private static (double3 hlsAsmb, double3 podLocal)[] Anchors(Part nose)
    {
        var a = new (double3, double3)[4];
        int i = 0;
        foreach (int sy in new[] { -1, 1 })
            foreach (double z in CableZ)
                a[i++] = (nose.PositionVehicleAsmb + new double3(SheaveX, sy * BoomY, z + Travel).Transform(nose.Asmb2VehicleAsmb),
                          new double3(LugX, sy * BoomY, z - CageZ0));
        return a;
    }

    private static double3 PodAsmb(Vehicle pod, double3 cageLocal)
    {
        Part root = pod.Parts.Parts[0];
        return root.PositionVehicleAsmb + cageLocal.Transform(root.Asmb2VehicleAsmb);
    }

    // ------------------------------------------------------------------------------------------------ the cage let go / taken in

    private static readonly FieldInfo? UpdateStateField = AccessTools.Field(typeof(Vehicle), "_threadWorkerUpdateState");
    private static readonly MethodInfo? Adopt = AccessTools.Method(typeof(Vehicle), "AdoptSeparatedVehicle");

    private sealed record PendingPod(Vehicle Hls, Part Cage, Part Nose);
    private static readonly Dictionary<string, PendingPod> Pending = new();

    public static bool IsPending(Vehicle hls)
    {
        foreach (var p in Pending.Values) if (p.Hls == hls) return true;
        return false;
    }

    /// <summary>The cage, hanging at the airlock, becomes a vehicle on four ropes: staged on KSA's create queue (a
    /// vehicle cannot be made while the vehicle update steps - the first try, 10-28, threw and left a half-made vehicle
    /// that crashed the game) and made in CreatePrefix at the frame's sync point. Returns "" or why not.</summary>
    public static string LetGo(Vehicle hls, Part cage, Part nose)
    {
        if (Rigs.ContainsKey(hls) || IsPending(hls)) return "";
        // never a second vehicle of the same name: KSA mixed the two up, and the ship and the kitten slid off over the ground (12-17, a saved game)
        if (Saved(hls) != null) return "its cage is already out on the ground (a saved game): one moment, or bring it near";
        // never from a hidden cage: its pose is Far, 5 km off - the ropes came out 4998 m long (10-29)
        if ((cage.PositionParentAsmb - Far).Length() < 1) return "the cage is not at the airlock";
        try
        {
            PartTemplate? tpl = ModLibrary.Get<PartTemplate>(PodId);
            if (tpl == null) return "no cage part (HLSV3 pack)";
            if (Bubble(hls) == null || Adopt == null) return "the HLS has no physics bubble";
            var root = new Part(tpl.Id, tpl);
            root.CreateOwnTree();
            string id = hls.Id + " cage";
            Pending[id] = new PendingPod(hls, cage, nose);
            doubleQuat cageRot = cage.Asmb2VehicleAsmb;
            InputEvents.CreateVehicleBuffer.Add(new InputEvents.CreateVehicleData
            {
                System = Universe.CurrentSystem, Parent = hls.Parent, Id = id, Body2Cce = doubleQuat.Concatenate(cageRot, hls.Body2Cce),
                BodyRates = hls.BodyRates.Transform(doubleQuat.Inverse(cageRot)), Orbit = hls.Orbit, Root = root,
            });
            Log.Info($"'{hls.Id}': HLS elevator cage being let go on ropes ('{id}' queued)");
            return "";
        }
        catch (Exception ex)
        {
            Log.Error("HLS ropes: could not let the cage go", ex);
            return "could not let the cage go";
        }
    }

    private static Vehicle? Saved(Vehicle hls) =>
        Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(hls.Id + " cage", out Astronomical? a) && a is Vehicle { IsDisposed: false } p
        && p.Parts.Parts.Length > 0 && p.Parts.Parts[0].Template.Id == PodId ? p : null;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, StrongBox<double>> SeenAt = new();

    /// <summary>A game saved with the cage out on its ropes: KSA brings the cage back as a vehicle of its own, and the ship a second one at
    /// the airlock (user 12-17). Once both stand in the same physics, its ropes are put back on it. True when it has just been.</summary>
    public static bool AdoptSaved(Vehicle hls, Part? cage, bool boomsOut)
    {
        if (Rigs.ContainsKey(hls) || IsPending(hls)) return false;
        if (Saved(hls) is not Vehicle pod) return false;
        double now = KsaBridge.Now;
        if (!SeenAt.TryGetValue(pod, out var t0)) { SeenAt.Add(pod, new StrongBox<double>(now)); return false; }
        if (now - t0.Value < 3) return false;                                    // the legs settle first (and a cage just taken in is gone by then)
        if (!hls.HasPhysicsBubble || !pod.HasPhysicsBubble || HlsPark.IsParked(hls) || HlsElevator.NosePart(hls) is not Part nose) return false;
        var an = Anchors(nose);
        var rig = new Rig { Hls = hls, Pod = pod };
        doubleQuat hc = hls.GetAsmb2Cci(), pc = pod.GetAsmb2Cci();
        double longest = 0;
        for (int i = 0; i < 4; i++)
        {
            rig.L0[i] = 0.178;                                                   // as at every let-go
            double3 a = hls.Orbit.StateVectors.PositionCci + (an[i].hlsAsmb - hls.CenterOfMassAsmb).Transform(hc);
            double3 b = pod.Orbit.StateVectors.PositionCci + (PodAsmb(pod, an[i].podLocal) - pod.CenterOfMassAsmb).Transform(pc);
            longest = System.Math.Max(longest, (a - b).Length());
        }
        if (!boomsOut || longest > HlsElevator.LiftMax + 3)
        {
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = pod, Recovered = true });
            t0.Value = now;
            Log.Info(FormattableString.Invariant($"'{hls.Id}': the saved rope cage is not under its booms ({longest:0.0} m, booms {(boomsOut ? "out" : "in")}): removed, the ship has its own"));
            return false;
        }
        rig.Payout = System.Math.Clamp(longest - 0.178 + 0.3, 0.02, HlsElevator.LiftMax);    // 30 cm of slack: nothing is pulled
        Rigs[hls] = rig;
        Log.Info(FormattableString.Invariant($"'{hls.Id}': HLS elevator cage of the saved game back on its ropes ({rig.Payout:0.0} m out)"));
        return true;
    }

    private static object? Bubble(Vehicle v)
    {
        object? ust = UpdateStateField?.GetValue(v);
        return ust == null ? null : AccessTools.Field(ust.GetType(), "Bubble")?.GetValue(ust) ?? AccessTools.Property(ust.GetType(), "Bubble")?.GetValue(ust);
    }

    /// <summary>CreateVehicleData.Apply prefix (the frame's sync point): our cage made here, at the drawn cage's pose and
    /// speed, in the HLS's physics bubble (KSA's own separation path), with no camera or control change.</summary>
    private static bool CreatePrefix(ref InputEvents.CreateVehicleData __instance)
    {
        if (__instance.Id == null || !Pending.Remove(__instance.Id, out var pp)) return true;
        try
        {
            Vehicle hls = pp.Hls;
            object? bubble = Bubble(hls);
            if (bubble == null || Adopt == null) { Log.Warn("HLS ropes: the HLS left its physics bubble - cage not let go"); return false; }
            Part cage = pp.Cage;
            doubleQuat cageRot = cage.Asmb2VehicleAsmb;
            Vehicle pod = Vehicle.CreateVehicle(__instance.System, doubleQuat.Concatenate(cageRot, hls.Body2Cce),
                hls.BodyRates.Transform(doubleQuat.Inverse(cageRot)), hls.Parent, __instance.Id, __instance.Root, hls.Orbit);
            Adopt.Invoke(hls, new object[] { pod, bubble, double3.Zero });
            var ps = pod.GetPhysicsStatesMutable();
            ref readonly KinematicStates hk = ref hls.KinematicStates;
            double3 off = cage.PositionVehicleAsmb + pod.CenterOfMassAsmb.Transform(cageRot) - hls.CenterOfMassAsmb;
            ps.Kinematic.PositionPhys = hk.PositionPhys + off.Transform(hk.Body2Phys);
            ps.Kinematic.VelocityPhys = hk.VelocityPhys + double3.Cross(hls.BodyRates, off).Transform(hk.Body2Phys);
            ps.Props.SetOnRails(isOnRails: false);
            pod.SetFlightPlan(new FlightPlan(ps.ComputeOrbit(pod.OrbitColor), pod.Hash));
            pod.UpdatePerFrameData();
            var rig = new Rig { Hls = hls, Pod = pod };
            var an = Anchors(pp.Nose);
            for (int i = 0; i < 4; i++)
                rig.L0[i] = (an[i].hlsAsmb - (cage.PositionVehicleAsmb + an[i].podLocal.Transform(cageRot))).Length();
            Rigs[hls] = rig;
            Log.Info(FormattableString.Invariant($"'{hls.Id}': HLS elevator cage on ropes ('{pod.Id}', {pod.Parts.Count} part(s), ropes {rig.L0[0]:0.00}/{rig.L0[1]:0.00}/{rig.L0[2]:0.00}/{rig.L0[3]:0.00} m)"));
        }
        catch (Exception ex)
        {
            Log.Error("HLS ropes: could not make the cage vehicle", ex);
        }
        return false;
    }

    private static readonly HashSet<Part> Hidden = new();
    private static readonly double3 Far = new(-5000, 0, 0);

    private static void Hide(Part cage)
    {
        if ((cage.PositionParentAsmb - Far).Length() > 1) cage.PositionParentAsmb = Far;
    }

    /// <summary>KeyframeAnimationModule.ApplyAnimationTransforms postfix: the elevator clip just posed the cage - a
    /// hidden one goes back out of sight.</summary>
    private static void AfterAnimation(KeyframeAnimationModule __instance)
    {
        if (Hidden.Count == 0 || __instance.TemplateId != HlsElevator.ModuleId) return;
        foreach (Part c in Hidden) Hide(c);
    }

    /// <summary>The cage back at the airlock: the vehicle goes (joints first), the animated cage takes its place.</summary>
    public static void TakeIn(Vehicle hls)
    {
        if (HlsElevator.CagePart(hls) is Part c) Hidden.Remove(c);
        if (!Rigs.Remove(hls, out var rig)) return;
        Unjoin(rig);
        try
        {
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = rig.Pod, Recovered = true });
            Log.Info($"'{hls.Id}': HLS elevator cage back in (rope vehicle '{rig.Pod.Id}' removed)");
        }
        catch (Exception ex)
        {
            Log.Error("HLS ropes: could not remove the cage vehicle", ex);
        }
    }

    /// <summary>Winch: metres paid out below the airlock (the elevator clip's 'down').</summary>
    public static void SetPayout(Vehicle hls, double down)
    {
        if (Rigs.TryGetValue(hls, out var rig)) rig.Payout = System.Math.Max(down, 0);
    }

    // ------------------------------------------------------------------------------------------------ the joints

    private static void Unjoin(Rig rig)
    {
        if (!rig.Joined || rig.Sim?.Simulation == null) { rig.Joined = false; return; }
        var solver = rig.Sim.Simulation.Solver;
        foreach (var h in rig.H)
            if (solver.ConstraintExists(h)) solver.Remove(h);
        rig.Joined = false;
        Log.Info($"'{rig.Hls.Id}': HLS ropes unhooked");
    }

    private static System.Numerics.Vector3 F(double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    private static DistanceLimit Limit(Rig rig, int i, (double3 hlsAsmb, double3 podLocal) a) => new(
        F(a.hlsAsmb - rig.Hls.CenterOfMassAsmb), F(PodAsmb(rig.Pod, a.podLocal) - rig.Pod.CenterOfMassAsmb),
        0f, (float)(rig.L0[i] + rig.Payout), new SpringSettings(RopeHz, RopeDamping));

    // the rope's stretch: 20 Hz, critically damped jerked the cage about (0.3-1 m/s, ropes +-0.4 m, user 10-28 "muy
    // histérica"): a softer, well-damped cable that gives a little and does not bounce
    private const float RopeHz = 4f, RopeDamping = 3f;

    /// <summary>ConstraintSim.Simulate prefix: the ropes in place in this sim, at the winch's length.</summary>
    public static void BeforeStep(ConstraintSim cs)
    {
        if (Rigs.Count == 0) return;
        foreach (var rig in Rigs.Values)
        {
            try
            {
                // parked for time warp: no ropes. The joints tie both bodies awake (and this hook wakes them when it hooks them),
                // so nothing would ever go to sleep (user 11-03: "las cuerdas siguen teniendo física"). Hooked again when it wakes.
                if (HlsPark.IsParked(rig.Hls))
                {
                    if (rig.Joined) Unjoin(rig);
                    continue;
                }
                BodyHandle? ha = null, hb = null;
                foreach (var kv in cs.HandleToState)
                {
                    if (kv.Value.ReadOnlyVehicle == rig.Hls) ha = kv.Key;
                    else if (kv.Value.ReadOnlyVehicle == rig.Pod) hb = kv.Key;
                }
                if (ha == null || hb == null) continue;
                if (HlsElevator.NosePart(rig.Hls) is not Part nose) continue;
                var an = Anchors(nose);
                var solver = cs.Simulation.Solver;
                bool fresh = !rig.Joined || rig.Sim != cs || rig.A.Value != ha.Value.Value || rig.B.Value != hb.Value.Value
                             || !solver.ConstraintExists(rig.H[0]);
                if (fresh)
                {
                    if (rig.Joined && rig.Sim != cs) Unjoin(rig);
                    var ra = cs.Simulation.Bodies[ha.Value]; ra.Awake = true;
                    var rb = cs.Simulation.Bodies[hb.Value]; rb.Awake = true;
                    for (int i = 0; i < 4; i++) rig.H[i] = solver.Add(ha.Value, hb.Value, Limit(rig, i, an[i]));
                    rig.Sim = cs; rig.A = ha.Value; rig.B = hb.Value; rig.Joined = true;
                    Log.Info($"'{rig.Hls.Id}': HLS ropes hooked (4 rope joints)");
                }
                else
                {
                    for (int i = 0; i < 4; i++)
                    {
                        var d = Limit(rig, i, an[i]);
                        solver.ApplyDescription(rig.H[i], in d);
                    }
                }
                // a cage hanging keeps both awake (asleep the HLS would not feel it, and it would not swing)
                var bb = cs.Simulation.Bodies[hb.Value];
                if (!bb.Awake) bb.Awake = true;
                Damp(cs.Simulation.Bodies[ha.Value], bb, (float)cs.SimStep.DeltaTime);
            }
            catch (Exception ex)
            {
                Log.Debug($"HLS ropes: {ex.Message}");
            }
        }
    }

    // what the real cables and sheaves take out of the motion (internal friction, the sheaves' bearings): in vacuum
    // nothing else did and the cage swung and tumbled about all the way down (user 10-28: "no va recta"). Relative to
    // the HLS: its turning damped hard (it hangs level and square), its swing gently (a push still sets it swinging)
    private const float TurnDamping = 3.0f, SwingDamping = 0.6f;

    private static void Damp(BodyReference hlsBody, BodyReference cage, float dt)
    {
        if (dt <= 0) return;
        var va = hlsBody.Velocity; var vb = cage.Velocity;
        System.Numerics.Vector3 r = cage.Pose.Position - hlsBody.Pose.Position;
        System.Numerics.Vector3 carried = va.Linear + System.Numerics.Vector3.Cross(va.Angular, r);
        System.Numerics.Vector3 up = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, hlsBody.Pose.Orientation);
        System.Numerics.Vector3 rel = vb.Linear - carried;
        System.Numerics.Vector3 side = rel - up * System.Numerics.Vector3.Dot(rel, up);   // the swing (not the winch's up/down)
        float ks = 1f - System.MathF.Exp(-SwingDamping * dt), kt = 1f - System.MathF.Exp(-TurnDamping * dt);
        cage.Velocity.Linear = vb.Linear - side * ks;
        cage.Velocity.Angular = vb.Angular - (vb.Angular - va.Angular) * kt;
    }

    /// <summary>ConstraintSim.RemoveVehicle prefix: never let KSA take a body away from under our joints.</summary>
    public static void BeforeRemove(ConstraintSim __instance, VehicleUpdateState vehicleState)
    {
        if (Rigs.Count == 0) return;
        foreach (var rig in Rigs.Values)
            if (rig.Joined && rig.Sim == __instance && (vehicleState.BepuHandles.Body.Value == rig.A.Value || vehicleState.BepuHandles.Body.Value == rig.B.Value))
                Unjoin(rig);
    }

    /// <summary>ConstraintSim.TryResetForPool prefix: its solver is cleared - our joints with it.</summary>
    public static void BeforeReset(ConstraintSim __instance)
    {
        foreach (var rig in Rigs.Values)
            if (rig.Sim == __instance) rig.Joined = false;
    }

    // ------------------------------------------------------------------------------------------------ every frame

    /// <summary>Per frame (HLS update): the cage's state, the drawn cage kept out of sight, a log line a second.
    /// False when the rope cage was lost: the drawn cage is shown again and the caller puts it back at the airlock.</summary>
    public static bool Update(Vehicle hls, Part? cage)
    {
        if (!Rigs.TryGetValue(hls, out var rig)) return true;
        if (rig.Pod.IsDisposed || !rig.Pod.HasPhysicsBubble && rig.Pod.Situation.IsOnRails())
        {
            Log.Warn($"'{hls.Id}': HLS rope cage '{rig.Pod.Id}' gone or out of physics - ropes dropped, the cage back at the airlock");
            Rigs.Remove(hls);
            Unjoin(rig);
            if (cage != null) Hidden.Remove(cage);
            try
            {
                // no ghost cage left falling on rails through the ground
                if (!rig.Pod.IsDisposed) InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = rig.Pod, Recovered = true });
            }
            catch (Exception ex)
            {
                Log.Error("HLS ropes: could not remove the lost cage vehicle", ex);
            }
            return false;
        }
        if (cage != null)
        {
            // the animated cage out of sight while its vehicle hangs on the ropes - after every animation pass
            // (AfterAnimation): moved only here, KSA's clip put it back each frame and two cages went down (user 10-28)
            Hidden.Add(cage);
            Hide(cage);
        }
        rig.Grounded = rig.Pod.Situation.HasTerrainContact();
        DrawCables(hls, rig);
        double now = Environment.TickCount64 / 1000.0;           // real seconds: under warp a second of game time is every frame (12-25: 5000 lines in 6 min)
        if (now - rig.LastLog >= (rig.Grounded ? 10 : 1.0))
        {
            rig.LastLog = now;
            try
            {
                var an = HlsElevator.NosePart(hls) is Part nose ? Anchors(nose) : null;
                var sb = new System.Text.StringBuilder();
                sb.Append(FormattableString.Invariant($"HLS ropes: payout {rig.Payout:0.00} m, cage {(rig.Grounded ? "on the ground" : "hanging")}, joined {rig.Joined}"));
                if (an != null)
                {
                    // each rope: its length now (both ends in CCI) against its limit - slack < 0 = taut
                    var hc = hls.GetAsmb2Cci(); var pc = rig.Pod.GetAsmb2Cci();
                    for (int i = 0; i < 4; i++)
                    {
                        double3 a = hls.Orbit.StateVectors.PositionCci + (an[i].hlsAsmb - hls.CenterOfMassAsmb).Transform(hc);
                        double3 b = rig.Pod.Orbit.StateVectors.PositionCci + (PodAsmb(rig.Pod, an[i].podLocal) - rig.Pod.CenterOfMassAsmb).Transform(pc);
                        sb.Append(FormattableString.Invariant($" | rope{i} {(a - b).Length():0.000}/{rig.L0[i] + rig.Payout:0.000}"));
                    }
                    double3 pv = rig.Pod.Orbit.StateVectors.VelocityCci - hls.Orbit.StateVectors.VelocityCci;
                    sb.Append(FormattableString.Invariant($" | cage rel speed {pv.Length():0.000} m/s"));
                    double3 ua = new double3(1, 0, 0).Transform(hc), ub = new double3(1, 0, 0).Transform(pc);
                    double tilt = System.Math.Acos(System.Math.Clamp(double3.Dot(ua, ub), -1, 1)) * 180 / System.Math.PI;
                    sb.Append(FormattableString.Invariant($", tilt {tilt:0.0} deg"));
                }
                Log.Info(sb.ToString());
            }
            catch { }
        }
        return true;
    }

    /// <summary>PhysicsBubble.TryToPutCoastingOnRails prefix: never the rope cage. In vacuum KSA puts a vehicle with no
    /// contact and nothing moving on rails as coasting (Freefall, a Kepler orbit from the surface): the hanging cage left
    /// the physics 4 m above the ground, the ropes went and the kittens fell (10-29, 34 m of rope out).</summary>
    private static bool NoCoastPrefix(VehicleUpdateState vehicleState, ref bool __result)
    {
        if (Rigs.Count == 0 || OwnerOf(vehicleState.ReadOnlyVehicle) == null) return true;
        __result = false;
        return false;
    }

    // the drawn cables (subparts of the nose, 1 m down their -x, tools/hls/elevator.py cable_mesh): each from its sheave
    // to its lug on the rope cage, wherever it swings (the elevator clip, held at the airlock, no longer poses them)
    private static readonly string[] CableIds = { "KJHLS_ELV_CableL01", "KJHLS_ELV_CableL11", "KJHLS_ELV_CableR01", "KJHLS_ELV_CableR11" };

    private static void DrawCables(Vehicle hls, Rig rig)
    {
        try
        {
            if (HlsElevator.NosePart(hls) is not Part nose) return;
            var an = Anchors(nose);
            doubleQuat noseInv = nose.Asmb2VehicleAsmb.Inverse();
            doubleQuat hc = hls.GetAsmb2Cci(), pc = rig.Pod.GetAsmb2Cci();
            for (int i = 0; i < 4; i++)
            {
                Part? cable = null;
                foreach (Part sp in nose.SubParts) if (sp.Id == CableIds[i]) { cable = sp; break; }
                if (cable == null) continue;
                // the lug, CCI -> the HLS's assembly -> the nose's frame
                double3 lugCci = rig.Pod.Orbit.StateVectors.PositionCci + (PodAsmb(rig.Pod, an[i].podLocal) - rig.Pod.CenterOfMassAsmb).Transform(pc);
                double3 lugAsmb = (lugCci - hls.Orbit.StateVectors.PositionCci).Transform(hc.Inverse()) + hls.CenterOfMassAsmb;
                double3 top = (an[i].hlsAsmb - nose.PositionVehicleAsmb).Transform(noseInv);
                double3 bot = (lugAsmb - nose.PositionVehicleAsmb).Transform(noseInv);
                double3 d = bot - top;
                double len = d.Length();
                if (len < 1e-3) continue;
                double3 u = d / len, from = new double3(-1, 0, 0);
                double3 ax = double3.Cross(from, u);
                double sa = ax.Length(), ca = double3.Dot(from, u);
                doubleQuat q = sa < 1e-9 ? doubleQuat.Identity : doubleQuat.CreateFromAxisAngle(ax / sa, System.Math.Atan2(sa, ca));
                cable.PositionParentAsmb = top;
                cable.Asmb2ParentAsmb = q;
                cable.Scale = new double3(len, 1, 1);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS ropes: cables: {ex.Message}");
        }
    }

    public static void Apply(Harmony harmony)
    {
        try
        {
            var rem = AccessTools.Method(typeof(ConstraintSim), nameof(ConstraintSim.RemoveVehicle));
            var reset = AccessTools.Method(typeof(ConstraintSim), nameof(ConstraintSim.TryResetForPool));
            if (rem != null) harmony.Patch(rem, prefix: new HarmonyMethod(typeof(HlsRope), nameof(BeforeRemove)));
            if (reset != null) harmony.Patch(reset, prefix: new HarmonyMethod(typeof(HlsRope), nameof(BeforeReset)));
            var anim = AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.ApplyAnimationTransforms));
            if (anim != null) harmony.Patch(anim, postfix: new HarmonyMethod(typeof(HlsRope), nameof(AfterAnimation)));
            else Log.Warn("HLS ropes: ApplyAnimationTransforms not found - the drawn cage will show beside the rope cage");
            var create = AccessTools.Method(typeof(InputEvents.CreateVehicleData), nameof(InputEvents.CreateVehicleData.Apply));
            if (create != null) harmony.Patch(create, prefix: new HarmonyMethod(typeof(HlsRope), nameof(CreatePrefix)));
            else Log.Warn("HLS ropes: CreateVehicleData.Apply not found - the cage cannot be let go");
            var coast = AccessTools.Method(typeof(PhysicsBubble), "TryToPutCoastingOnRails");
            if (coast != null) harmony.Patch(coast, prefix: new HarmonyMethod(typeof(HlsRope), nameof(NoCoastPrefix)));
            Log.Info($"HLS ropes: body-removal guard {(rem != null ? "on" : "MISSING")}, sim reset guard {(reset != null ? "on" : "MISSING")}, no-coast guard {(coast != null ? "on" : "MISSING")}");
        }
        catch (Exception ex)
        {
            Log.Error("HLS ropes: hooking failed", ex);
        }
    }
}
