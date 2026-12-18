using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Starship flaps (the old ship parts ModuleSEPControlSurface) in KSA. The converter turns each flap's actuated transform into a
/// subpart driven by a 0..90 deg KeyframeAnimationModule (KSA moves it at the flap's actuator speed, 50 deg/s) and
/// writes the plate (centre, normal, area in that subpart's frame) to mods/KittenJebParts/flaps.json.
/// Here: the commanded angle becomes the animation's TimeGoal, and the physics thread gets a flat-plate force per
/// flap from its CURRENT animated pose (normal force, Cn = 1.28 sin a subsonic .. 2 sin^2 a hypersonic), applied at
/// the flap - so the flaps steer the ship through drag, as they do in reality and in the old ship parts.
/// Without an autopilot the flaps follow the old ship parts's own control law from the pilot's pitch/yaw/roll keys.
/// </summary>
internal static class Flaps
{
    internal readonly record struct FlapDef(string Sub, double3 Center, double3 Normal, double Area, double Lo, double Hi,
        double Duration, double Deploy, double Flip, double Landing, double Authority, double[][] Samples);

    internal sealed class Unit
    {
        public required FlapDef Def;
        public required Part Part;
        public required Part Sub;
        public required KeyframeAnimationModule Anim;
        public double Command;              // commanded angle (deg)
        public Vec3 CenterBody;             // current plate centre relative to the CoM (body frame)
        public Vec3 NormalBody;
        public Vec3 HingeBody;              // part-level position of the flap root relative to the CoM
    }

    internal sealed class State
    {
        public Unit[] Units = Array.Empty<Unit>();
        public int PartCount = -1;
        public double LastBuild = double.NegativeInfinity;
        /// <summary>Autopilot angles (deg) per unit; null = pilot / the old ship parts control law.</summary>
        public double[]? AutoAngles;
        public double AutoAt = double.NegativeInfinity;
        public long AutoFrame = long.MinValue;
        /// <summary>the old ship parts "deploy" toggle for manual flight (flaps at their deploy angle + control).</summary>
        public bool ManualDeploy;
        public volatile Plate[]? Physics;
        /// <summary>Hull lift of a Starship ship (invalid = none).</summary>
        public HullModel Hull;
    }

    internal readonly record struct Plate(Vec3 Center, Vec3 Normal, double Area);

    private static Dictionary<string, FlapDef>? _defs;
    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    public static bool Hooked { get; private set; }

    public static State? Get(Vehicle v) => States.TryGetValue(v, out var s) && s.Units.Length > 0 ? s : null;

    internal static Dictionary<string, FlapDef> Defs
    {
        get
        {
            if (_defs != null) return _defs;
            var map = new Dictionary<string, FlapDef>();
            string dllDir = Path.GetDirectoryName(typeof(Flaps).Assembly.Location) ?? ".";
            string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "flaps.json");
            try
            {
                if (File.Exists(path))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var f = p.Value;
                        double3 V(string k) { var a = f.GetProperty(k); return new double3(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble()); }
                        double D(string k, double d) => f.TryGetProperty(k, out var e) ? e.GetDouble() : d;
                        var rng = f.GetProperty("range");
                        map[p.Name] = new FlapDef(f.GetProperty("sub").GetString() ?? "", V("center"), V("normal"), D("area", 10),
                            rng[0].GetDouble(), rng[1].GetDouble(), D("duration", 1.8), D("deploy", 50), D("flip", 70),
                            D("landing", 70), D("authority", 40), ReadSamples(f));
                    }
                    Log.Info($"flaps: {map.Count} flap part template(s) from {path}");
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"flaps: could not read {path}: {ex.Message}");
            }
            return _defs = map;
        }
    }

    private static double[][] ReadSamples(JsonElement f)
    {
        if (!f.TryGetProperty("samples", out var arr)) return Array.Empty<double[]>();
        var list = new List<double[]>();
        foreach (var row in arr.EnumerateArray())
        {
            var r = new double[7];
            int i = 0;
            foreach (var x in row.EnumerateArray())
            {
                if (i < 7) r[i] = x.GetDouble();
                i++;
            }
            list.Add(r);
        }
        // (RepairSamples made the 10-03 test 8 worse: the odd right-flap rows match the animation the physics uses)
        return list.ToArray();
    }

    /// <summary>
    /// The flap samples were taken from the animations with quaternions that sometimes came out on the other side of the
    /// double cover: some rows of the right-hand the old ship parts V3 flaps are the true plate turned 180 deg (aft right at 13 and 78 deg,
    /// forward right at 13/52/65 deg - centre at z +1.30 instead of -1.30). The allocator then believed a flap at 78 deg
    /// pushed the other way and set the flaps asymmetric: the ship rolled 10-16 deg/s in the flip and hung 15-24 deg off
    /// the chopsticks after it (10-03 drop tests). Rows are made continuous from the first (0 deg, correct): each takes
    /// whichever 180 deg turn of itself lies closest to the previous row.
    /// </summary>
    internal static double[][] RepairSamples(double[][] rows)
    {
        int[][] flips = { new[] { 1, 1, 1 }, new[] { -1, 1, -1 }, new[] { -1, -1, 1 }, new[] { 1, -1, -1 } };
        for (int i = 1; i < rows.Length; i++)
        {
            double[] prev = rows[i - 1], r = rows[i];
            int best = 0;
            double bestErr = double.PositiveInfinity;
            for (int k = 0; k < flips.Length; k++)
            {
                double e = 0;
                for (int a = 0; a < 3; a++)
                {
                    double dc = flips[k][a] * r[1 + a] - prev[1 + a];
                    double dn = flips[k][a] * r[4 + a] - prev[4 + a];
                    e += dc * dc + dn * dn;
                }
                if (e < bestErr - 1e-9) { bestErr = e; best = k; }
            }
            if (best != 0)
                for (int a = 0; a < 3; a++) { r[1 + a] *= flips[best][a]; r[4 + a] *= flips[best][a]; }
        }
        return rows;
    }

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? compute = AccessTools.Method(typeof(PhysicsStates), "ComputeDerivatives", new[]
            {
                typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree),   // KSA 6067 added the PartTree
            });
            if (compute == null || !GridFins.PhysicsHooked)
            {
                Log.Warn("flaps: physics hook unavailable - flaps will move but give no force");
                return;
            }
            harmony.Patch(compute, postfix: new HarmonyMethod(typeof(Flaps), nameof(ComputeDerivativesPostfix)));
            Hooked = true;
            Log.Info("flaps: physics hook active");
        }
        catch (Exception ex)
        {
            Log.Error("flaps: hook failed", ex);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Physics thread
    // ---------------------------------------------------------------------------------------------

    /// <summary>Normal-force coefficient of a flat plate at angle of attack a (sin a given): Newtonian 2 sin^2 a at
    /// hypersonic speed, ~1.28 sin a subsonic (Hoerner), blended through the transonic.</summary>
    public static double PlateCn(double sinA, double speed)
    {
        double sub = 1.28 * sinA, hyp = 2 * sinA * sinA;
        double f = System.Math.Clamp((speed - 340) / 400, 0, 1);
        return sub + (hyp - sub) * f;
    }

    /// <summary>Force and torque (body frame, about the CoM) of the flap plates.</summary>
    public static void PlateForces(ReadOnlySpan<Plate> plates, Vec3 airBody, Vec3 omegaBody, double density, out Vec3 force, out Vec3 torque)
    {
        force = Vec3.Zero;
        torque = Vec3.Zero;
        foreach (var p in plates)
        {
            // air relative to the plate, including the rotation of the vehicle
            Vec3 air = airBody - Vec3.Cross(omegaBody, p.Center);
            double v = air.Length;
            if (v < 1) continue;
            double vn = Vec3.Dot(air, p.Normal);
            double sinA = System.Math.Abs(vn) / v;
            double q = 0.5 * density * v * v;
            Vec3 f = p.Normal * (System.Math.Sign(vn) * q * p.Area * PlateCn(sinA, v));
            force += f;
            torque += Vec3.Cross(p.Center, f);
        }
    }

    private static void ComputeDerivativesPostfix(ref Disturbances __result, in BubbleOrigin origin, in KinematicStates kinematic,
        in PhysicsEnvironment environment, double3 positionOriginBub, double3 velocityOriginBub, PartTree? parts)
    {
        try
        {
            Vehicle? v = GridFins.CurrentPhysicsVehicle;
            if (v == null || !States.TryGetValue(v, out var st)) return;
            Plate[]? plates = st.Physics;
            if (plates == null || plates.Length == 0) return;
            if (!environment.InPhysicsRadius || environment.AtmosphericDensity <= 0) return;
            double3 pos = positionOriginBub + kinematic.PositionPhys;
            double3 vel = velocityOriginBub + kinematic.VelocityPhys;
            if (origin.BubFrame.IsCci()) vel -= double3.Cross(origin.Parent.GetAngularVelocityCci(), pos);
            doubleQuat phys2Body = kinematic.Body2Phys.Inverse();
            Vec3 airBody = -KsaBridge.V(vel.Transform(phys2Body));
            Vec3 omegaBody = KsaBridge.V(kinematic.AngularVelocityPhys.Transform(phys2Body));
            // no flap forces above the sensible atmosphere (~90 km, 1e-6 kg/m3): they are negligible there and the
            // pilot must never see the ship braking on its flaps in space; the hull lift follows the predictor's air
            Vec3 force = Vec3.Zero, torque = Vec3.Zero;
            if (environment.AtmosphericDensity >= 1e-6)
                PlateForces(plates, airBody, omegaBody, environment.AtmosphericDensity, out force, out torque);
            // KSA 6067's panel aero lifts the hull itself: ours only where it still runs the old box drag (no double lift)
            if (!KsaPanelAero.ActiveFor(parts)) force += st.Hull.Force(airBody, environment.AtmosphericDensity);
            if (!force.IsFinite || !torque.IsFinite) return;
            __result.AddForceBody(double3.Zero, KsaBridge.D(force));
            __result.AddPureTorqueBody(KsaBridge.D(torque));
        }
        catch
        {
            // never break KSA's physics
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Main thread
    // ---------------------------------------------------------------------------------------------

    private static long _frame;

    public static void Update(Vehicle vehicle)
    {
        if (Defs.Count == 0) return;
        var st = States.GetOrCreateValue(vehicle);
        double now = KsaBridge.Now;
        int count;
        try { count = vehicle.Parts.Count; }
        catch { return; }
        if (count != st.PartCount || now - st.LastBuild > 2.0 || now < st.LastBuild)
        {
            Build(vehicle, st);
            st.PartCount = count;
            st.LastBuild = now;
        }
        if (st.Units.Length == 0)
        {
            st.Physics = null;
            return;
        }
        // an autopilot's command holds for a few frames: under time warp one frame is seconds of game time, and a
        // 0.5 s game-time window dropped the flaps back to manual (folded) between ticks - no control in the entry
        _frame++;
        bool auto = st.AutoAngles != null && st.AutoAngles.Length == st.Units.Length && _frame - st.AutoFrame <= 3 && now >= st.AutoAt - 1;
        if (!auto) ManualCommands(vehicle, st);
        else
            for (int i = 0; i < st.Units.Length; i++) st.Units[i].Command = st.AutoAngles![i];
        double3 com = vehicle.CenterOfMassAsmb;
        var plates = new Plate[st.Units.Length];
        for (int i = 0; i < st.Units.Length; i++)
        {
            var u = st.Units[i];
            var d = u.Def;
            double f = System.Math.Clamp((u.Command - d.Lo) / System.Math.Max(d.Hi - d.Lo, 1e-6), 0, 1);
            float goal = (float)(f * u.Anim.Shared.Duration);
            if (System.Math.Abs(u.Anim.TimeGoal - goal) > 1e-4f) u.Anim.TimeGoal = goal;
            doubleQuat r = u.Sub.Asmb2VehicleAsmb;
            u.CenterBody = KsaBridge.V(u.Sub.PositionVehicleAsmb + d.Center.Transform(r) - com);
            u.NormalBody = KsaBridge.V(d.Normal.Transform(r)).Normalized();
            u.HingeBody = KsaBridge.V(u.Part.PositionVehicleAsmb - com);
            plates[i] = new Plate(u.CenterBody, u.NormalBody, d.Area * PartScale.Of(u.Part) * PartScale.Of(u.Part));
        }
        st.Physics = plates;
        st.Hull = ShipHull(vehicle);
    }

    /// <summary>Hull of a Starship ship for the lift model (axis, length along it, tank diameter); invalid when off or not
    /// a ship.</summary>
    public static HullModel ShipHull(Vehicle v)
    {
        double scale = Config.Current.Starship.HullLift;
        if (scale <= 0 || !StarshipControl.TryBelly(v, out _)) return default;
        try
        {
            Vec3 h = KsaBridge.V(v.BoundingBoxHalfExtentsAsmb);
            Vec3 axis = KsaBridge.V(double3.UnitX.Transform(v.Helm2Body)).Normalized();
            double length = 2 * (System.Math.Abs(axis.X) * h.X + System.Math.Abs(axis.Y) * h.Y + System.Math.Abs(axis.Z) * h.Z);
            double d = KsaBridge.TankDiameter(v);
            if (!(d > 3 && d < 15)) d = 9;
            return new HullModel(axis, length, d, scale);
        }
        catch
        {
            return default;
        }
    }

    /// <summary>An autopilot drives the flaps this tick (angles in degrees, one per unit).</summary>
    public static void Command(State st, double[] angles)
    {
        st.AutoAngles = angles;
        st.AutoAt = KsaBridge.Now;
        st.AutoFrame = _frame;
    }

    /// <summary>
    /// the old ship parts's control law (ModuleSEPControlSurface.CtrlSurfaceUpdate) from the pilot's keys: each flap adds
    /// authority x (the part of the commanded torque it can help with) to its deploy angle.
    /// </summary>
    private static void ManualCommands(Vehicle vehicle, State st)
    {
        Vec3 ctrl = Vec3.Zero;
        try
        {
            ThrusterMapFlags f = VehicleControl.PilotFlags(vehicle);
            double roll = ((f & ThrusterMapFlags.RollRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.RollLeft) != 0 ? 1 : 0);
            double pitch = ((f & ThrusterMapFlags.PitchUp) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.PitchDown) != 0 ? 1 : 0);
            double yaw = ((f & ThrusterMapFlags.YawRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.YawLeft) != 0 ? 1 : 0);
            ctrl = KsaBridge.V(KsaBridge.D(new Vec3(roll, pitch, yaw)).Transform(vehicle.Helm2Body));
        }
        catch
        {
        }
        foreach (var u in st.Units)
        {
            if (!st.ManualDeploy)
            {
                u.Command = u.Def.Lo;
                continue;
            }
            u.Command = System.Math.Clamp(u.Def.Deploy + u.Def.Authority * TorqueShare(u, ctrl), u.Def.Lo, u.Def.Hi);
        }
    }

    /// <summary>How much opening this flap helps a body torque along `torqueDir` (-1..1): its drag acts roughly
    /// against the flow at the flap root, so opening it turns the vehicle about r x (-flow).</summary>
    public static double TorqueShare(Unit u, Vec3 torqueDir)
    {
        if (torqueDir.LengthSquared < 1e-9) return 0;
        Vec3 r = u.HingeBody;
        if (r.LengthSquared < 1e-6) return 0;
        // the old ship parts: torque = cross(ctrl, r.normalized); share = component along the flap's opening directions
        Vec3 t = Vec3.Cross(torqueDir, r.Normalized());
        return System.Math.Clamp(-Vec3.Dot(t, u.NormalBody), -1, 1);
    }

    private static void Build(Vehicle vehicle, State st)
    {
        var units = new List<Unit>();
        foreach (Part part in vehicle.Parts.Parts)
        {
            if (!Defs.TryGetValue(part.Template.Id, out var def)) continue;
            Part? sub = null;
            foreach (Part sp in part.SubParts)
                if (sp.Id == def.Sub) sub = sp;
            KeyframeAnimationModule? anim = null;
            foreach (KeyframeAnimationModule a in part.Modules.Get<KeyframeAnimationModule>())
                if (a.TemplateId.EndsWith("_Flap", StringComparison.Ordinal)) anim = a;
            if (sub == null || anim == null) continue;
            var old = Array.Find(st.Units, x => x.Part == part);
            units.Add(new Unit { Def = def, Part = part, Sub = sub, Anim = anim, Command = old?.Command ?? def.Lo });
        }
        if (units.Count != st.Units.Length) st.AutoAngles = null;
        st.Units = units.ToArray();
    }

    /// <summary>Fore (+1) or aft (-1) of the CoM along the vehicle's long axis, and left/right sign about it.</summary>
    public static (double fore, double side) Placement(Unit u, Vec3 axisBody, Vec3 bellyBody)
    {
        double fore = System.Math.Sign(Vec3.Dot(u.HingeBody, axisBody));
        Vec3 lat = Vec3.Cross(axisBody, bellyBody).Normalized();
        double side = System.Math.Sign(Vec3.Dot(u.HingeBody, lat));
        return (fore, side);
    }
}
