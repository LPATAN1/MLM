using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Functional grid fins. KSA has no aerodynamic surfaces, so the fin (and slender-body lift) forces are
/// injected into KSA's own force integration: PhysicsStates.ComputeDerivatives, the same place that sums
/// gravity, drag, engine thrust and parachute forces. That runs on physics worker threads for each vehicle;
/// to know which vehicle a call belongs to, the two PhysicsBubble loops that fetch each vehicle's parachutes
/// just before computing its forces are rewritten to go through <see cref="ChutesHook"/>, which records the
/// vehicle for the current thread.
/// </summary>
internal static class GridFins
{

    /// <summary>Panel of a fin inside a part (part frame), for parts converted from the old part format.</summary>
    internal readonly record struct PanelDef(double3 Position, double3 Hinge, double3 Through, double Area, double MaxDeflection, bool Gimbal, double Dlc = 0);

    /// <summary>
    /// Fin panels per part template: KittenJeb's own fins (Parts/GridFins/gridfins.json, written by
    /// tools/gridfins/generate_kre.py) and parts converted from the old part format (mods/KittenJebParts/gridfins.json). A panel
    /// with "gimbal" is drawn on a gimbaled subpart that KittenJeb turns with the deflection.
    /// </summary>
    private static Dictionary<string, PanelDef[]>? _panels;

    internal static Dictionary<string, PanelDef[]> Panels
    {
        get
        {
            if (_panels != null) return _panels;
            var map = new Dictionary<string, PanelDef[]>();
            string dllDir = Path.GetDirectoryName(typeof(GridFins).Assembly.Location) ?? ".";
            string modsDir = Path.GetDirectoryName(dllDir) ?? ".";
            foreach (string path in new[] { Path.Combine(modsDir, "KittenJebParts", "gridfins.json") })
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    int n = 0;
                    foreach (var part in doc.RootElement.EnumerateObject())
                    {
                        var list = new List<PanelDef>();
                        foreach (var f in part.Value.EnumerateArray())
                        {
                            double3 V(string k) { var a = f.GetProperty(k); return new double3(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble()); }
                            double maxDef = f.TryGetProperty("maxDeflectionDeg", out var md) ? md.GetDouble() : 20;
                            bool gimbal = f.TryGetProperty("gimbal", out var gm) && gm.GetInt32() != 0;
                            double dlc = f.TryGetProperty("dlc", out var dl) ? dl.GetDouble() : 0;
                            list.Add(new PanelDef(V("pos"), V("hinge"), V("through"), f.GetProperty("area").GetDouble(),
                                System.Math.Clamp(maxDef, 5, 40) * MathUtil.Deg2Rad, gimbal, dlc));
                        }
                        map[part.Name] = list.ToArray();
                        n++;
                    }
                    Log.Info($"grid fins: {n} fin part template(s) from {path}");
                }
                catch (Exception ex)
                {
                    Log.Warn($"grid fins: could not read {path}: {ex.Message}");
                }
            }
            return _panels = map;
        }
    }

    public static bool IsFinTemplate(string id) => Panels.ContainsKey(id);

    /// <summary>Gimbal controllers that draw fin panels -> (vehicle state, fin index). Read by the flight computer patch.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<GimbalController, (State st, int index)> FinGimbals = new();

    internal sealed class State
    {
        public FinGeometry[] Fins = Array.Empty<FinGeometry>();
        public GimbalController?[] Gimbals = Array.Empty<GimbalController?>();

        /// <summary>Deploy animations of the fin parts and the goal KittenJeb last wrote to each.</summary>
        public KeyframeAnimationModule[] Anims = Array.Empty<KeyframeAnimationModule>();
        public float[] AnimGoalWritten = Array.Empty<float>();
        public BodyGeometry Body;

        /// <summary>Last time an autopilot (LAND) commanded the fins; manual/SAS control yields to it.</summary>
        public double AutopilotAt = double.NegativeInfinity;
        public double LastManual = double.NaN;

        /// <summary>Pilot's explicit deploy/stow choice; null = automatic (deployed while descending in air).</summary>
        public bool? DeployOverride;
        public double[] Deflections = Array.Empty<double>();
        public volatile bool Deployed;
        public int PartCount = -1;
        public double LastBuild = double.NegativeInfinity;
        public bool HasFins => Fins.Length > 0;

        /// <summary>Snapshot read by the physics thread (swapped atomically).</summary>
        public volatile Snapshot? Physics;
    }

    internal sealed class Snapshot
    {
        public FinGeometry[] Fins = Array.Empty<FinGeometry>();
        public double[] Deflections = Array.Empty<double>();
        public BodyGeometry Body;
        public bool IncludeBody = true;
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();

    [ThreadStatic] private static Vehicle? _current;

    /// <summary>Vehicle whose forces the physics thread is computing right now (set by the chutes hook).</summary>
    internal static Vehicle? CurrentPhysicsVehicle => _current;

    public static bool PhysicsHooked { get; private set; }
    public static bool FinGimbalsHooked { get; private set; }
    public static double MaxDeflectionRate = 90 * MathUtil.Deg2Rad; // actuator speed (rad/s)

    public static State? Get(Vehicle v) => States.TryGetValue(v, out var s) ? s : null;

    // --------------------------------------------------------------------------------------------
    // Hooks
    // --------------------------------------------------------------------------------------------

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? getChutes = AccessTools.Method(typeof(VehicleUpdateState), "GetActiveChutes");
            MethodInfo? compute = AccessTools.Method(typeof(PhysicsStates), "ComputeDerivatives", new[]
            {
                typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree),   // KSA 6067 added the PartTree
            });
            if (getChutes == null || compute == null)
            {
                Log.Warn("grid fins: physics hook targets not found - fins will be inert in this KSA version");
                return;
            }
            _getChutes = getChutes;
            int rewritten = 0;
            foreach (string name in new[] { "FullPhysicsConstrainedStep", "RunUnconstrainedVehicleStep" })
            {
                MethodInfo? m = AccessTools.Method(typeof(PhysicsBubble), name);
                if (m == null) continue;
                harmony.Patch(m, transpiler: new HarmonyMethod(typeof(GridFins), nameof(Transpiler)));
                rewritten++;
            }
            harmony.Patch(compute, postfix: new HarmonyMethod(typeof(GridFins), nameof(ComputeDerivativesPostfix)));
            MethodInfo? tvc = AccessTools.Method(typeof(FlightComputer), "ComputeTvcControl");
            if (tvc != null)
            {
                harmony.Patch(tvc, postfix: new HarmonyMethod(typeof(GridFins), nameof(TvcPostfix)));
                FinGimbalsHooked = true;
            }
            else
            {
                Log.Warn("grid fins: FlightComputer.ComputeTvcControl not found - fins work but will not be seen moving");
            }
            PhysicsHooked = rewritten > 0 && _replacements > 0;
            Log.Info($"grid fins: physics hooks {(PhysicsHooked ? "active" : "NOT active")} ({rewritten} loops, {_replacements} call sites)");
        }
        catch (Exception ex)
        {
            Log.Error("grid fins: hooking the physics failed - fins will be inert", ex);
        }
    }

    private static MethodInfo? _getChutes;
    private static int _replacements;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo hook = AccessTools.Method(typeof(GridFins), nameof(ChutesHook));
        foreach (var ins in instructions)
        {
            if (_getChutes != null && ins.Calls(_getChutes))
            {
                _replacements++;
                yield return new CodeInstruction(OpCodes.Call, hook) { labels = ins.labels, blocks = ins.blocks };
            }
            else
            {
                yield return ins;
            }
        }
    }

    /// <summary>Replaces VehicleUpdateState.GetActiveChutes() in the physics loops: same result, plus the vehicle id.</summary>
    public static ReadOnlySpan<ActiveChute> ChutesHook(VehicleUpdateState state)
    {
        _current = state.ReadOnlyVehicle;
        return state.GetActiveChutes();
    }

    /// <summary>
    /// After the flight computer has set its thrust-vectoring gimbals (it zeroes the ones without thrust, i.e.
    /// our fin panels), turn every fin panel's gimbal to the fin's current deflection: the panel then rotates
    /// on screen exactly as the aerodynamics sees it.
    /// </summary>
    private sealed class FinMove { public float Cmd; public long Until; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<GimbalController, FinMove> FinMoves = new();

    private static void TvcPostfix(FlightComputer __instance, ref FlightComputerOutput outputs)
    {
        try
        {
            if (FinGimbals.IsEmpty) return;
            // every gimbal of the vehicle: since KSA 6067 the computer's own list (VehicleConfig.Gimbals) holds only the ones with
            // a burning engine, so the fins stood still on screen while their forces flew the booster (user 12-17)
            bool any = false;
            var all = outputs.Gimbals.ModulesAndReadOnlyStates.GetEnumerator();
            while (all.MoveNext())
            {
                GimbalController g = all.Current.Module;
                if (!FinGimbals.TryGetValue(g, out var e)) continue;
                double[] defl = e.st.Deflections;
                if (e.index >= defl.Length) continue;
                float max = g.Gimbal.AxisY.MaxAngle;
                float cmd = max > 1e-6f ? (float)System.Math.Clamp(defl[e.index] / max, -1, 1) : 0f;
                var ms = outputs.Gimbals.GetModuleAndNewState(g);
                ms.State.CommandY = cmd;
                ms.State.CommandZ = 0f;
                ms.State.NaturalFrequencyLimit = float.PositiveInfinity;
                // awake only while a fin is on its way: a caught booster at rest must be able to sleep
                var last = FinMoves.GetOrAdd(g, _ => new FinMove());
                long ms_ = Environment.TickCount64;
                if (System.Math.Abs(cmd - last.Cmd) > 1e-4f) { last.Cmd = cmd; last.Until = ms_ + 3000; }
                if (ms_ < last.Until) any = true;
            }
            if (any)
            {
                outputs.AnyActuatorCommanded = true;
                outputs.NextWakeupDeltaTime = System.Math.Min(0.05, outputs.NextWakeupDeltaTime);
            }
        }
        catch
        {
            // purely visual; never break the flight computer
        }
    }

    private static void ComputeDerivativesPostfix(ref Disturbances __result, in BubbleOrigin origin, in KinematicStates kinematic,
        in PhysicsEnvironment environment, double3 positionOriginBub, double3 velocityOriginBub)
    {
        try
        {
            Vehicle? v = _current;
            if (v == null || !States.TryGetValue(v, out var st)) return;
            Snapshot? snap = st.Physics;
            if (snap == null) return;
            if (!environment.InPhysicsRadius || environment.AtmosphericDensity <= 0) return;

            // Air velocity exactly as KSA's drag computes it.
            double3 pos = positionOriginBub + kinematic.PositionPhys;
            double3 vel = velocityOriginBub + kinematic.VelocityPhys;
            if (origin.BubFrame.IsCci()) vel -= double3.Cross(origin.Parent.GetAngularVelocityCci(), pos);
            doubleQuat phys2Body = kinematic.Body2Phys.Inverse();
            Vec3 airBody = -KsaBridge.V(vel.Transform(phys2Body));
            Vec3 omegaBody = KsaBridge.V(kinematic.AngularVelocityPhys.Transform(phys2Body));

            GridFinAero.Compute(snap.Fins, snap.Deflections, snap.Body, airBody, omegaBody, environment.AtmosphericDensity,
                includeBody: snap.IncludeBody, out Vec3 force, out Vec3 torque);
            if (!force.IsFinite || !torque.IsFinite) return;
            __result.AddForceBody(double3.Zero, KsaBridge.D(force));
            __result.AddPureTorqueBody(KsaBridge.D(torque));
        }
        catch
        {
            // never break KSA's physics
        }
    }

    // --------------------------------------------------------------------------------------------
    // Vehicle bookkeeping (main thread)
    // --------------------------------------------------------------------------------------------

    /// <summary>Called for every vehicle before each physics step.</summary>
    public static void Update(Vehicle vehicle)
    {
        GridFinAero.PanelLift = Config.Current.GridFinPanelLift;
        GridFinAero.Authority = System.Math.Clamp(Config.Current.GridFinAuthority, 0.1, 10);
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
        ReadPilotDeploy(st);
        ManualControl(vehicle, st, now);
        WriteDeployAnimations(st);
        Publish(st);
    }

    /// <summary>A Deploy/Retract from the part's right-click menu becomes the pilot's choice.</summary>
    private static void ReadPilotDeploy(State st)
    {
        for (int i = 0; i < st.Anims.Length; i++)
        {
            float goal = st.Anims[i].TimeGoal;
            if (st.AnimGoalWritten[i] >= 0 && System.Math.Abs(goal - st.AnimGoalWritten[i]) > 1e-3)
            {
                bool dep = goal > 0;
                st.DeployOverride = dep;
                st.Deployed = dep;
                st.AnimGoalWritten[i] = goal;
            }
        }
    }

    /// <summary>Plays the fins' open/close animation to match their deployed state.</summary>
    private static void WriteDeployAnimations(State st)
    {
        for (int i = 0; i < st.Anims.Length; i++)
        {
            var a = st.Anims[i];
            float goal = st.Deployed ? a.Shared.Duration : 0f;
            if (a.TimeGoal != goal) a.TimeGoal = goal;
            st.AnimGoalWritten[i] = goal;
        }
    }

    /// <summary>LAND (or any KittenJeb autopilot) is flying the fins this tick; manual/SAS fin control stands by.</summary>
    public static void MarkAutopilot(State st) => st.AutopilotAt = KsaBridge.Now;

    /// <summary>
    /// Fins as the old part format control surfaces when no autopilot drives them: the pilot's pitch/yaw/roll keys deflect them
    /// for the corresponding torque (full key = full deflection), and with no input they damp the rotation
    /// (like SAS acting through the old part format control surfaces). Deployed automatically while descending through the air
    /// unless the pilot chose otherwise.
    /// </summary>
    private static void ManualControl(Vehicle vehicle, State st, double now)
    {
        double dt = double.IsFinite(st.LastManual) ? System.Math.Clamp(now - st.LastManual, 0, 0.2) : 0;
        st.LastManual = now;
        if (!st.HasFins) return;
        if (now - st.AutopilotAt < 0.5 && now >= st.AutopilotAt) return;
        try
        {
            Vec3 r = KsaBridge.V(vehicle.Orbit.StateVectors.PositionCci);
            Vec3 vs = KsaBridge.V(vehicle.GetSurfaceVelocityCci());
            double density = vehicle.PhysicsEnvironment.AtmosphericDensity;
            double vUp = Vec3.Dot(vs, r.Normalized());
            bool descending = vUp < -10 && vs.Length > 30 && density > 1e-4;
            st.Deployed = st.DeployOverride ?? (descending || st.Deployed && density > 1e-4 && vUp < 5);
            if (dt <= 0) return;
            if (!st.Deployed)
            {
                Neutral(st, dt);
                return;
            }
            var c = Conditions(vehicle, st);
            if (c.density <= 0 || c.airBody.LengthSquared < 25)
            {
                Neutral(st, dt);
                return;
            }
            ThrusterMapFlags f = VehicleControl.PilotFlags(vehicle);
            double roll = ((f & ThrusterMapFlags.RollRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.RollLeft) != 0 ? 1 : 0);
            double pitch = ((f & ThrusterMapFlags.PitchUp) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.PitchDown) != 0 ? 1 : 0);
            double yaw = ((f & ThrusterMapFlags.YawRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.YawLeft) != 0 ? 1 : 0);
            Vec3 ctrl = new(roll, pitch, yaw);
            Vec3 torque;
            if (ctrl.LengthSquared > 0)
            {
                // same mapping as KSA's own TVC: control-frame command -> body frame. Ask for more torque than the
                // fins can give so they go to full deflection, like a the old part format control surface at full stick.
                Vec3 dir = KsaBridge.V(KsaBridge.D(ctrl).Transform(vehicle.Helm2Body));
                double q = 0.5 * c.density * c.airBody.LengthSquared;
                double lever = System.Math.Sqrt(System.Math.Max(st.Body.PlanformArea, 1));
                torque = dir * (q * TotalFinArea(st) * lever * 4);
            }
            else
            {
                // rate damping only: keeps the booster from tumbling, the flight computer / weathercock lead
                torque = FinSteering.AttitudeTorque(st.Body.Axis, st.Body.Axis, c.omegaBody, c.inertiaLat, c.inertiaAx, 1.0, 0.9);
            }
            double[] target = FinSteering.DeflectionsForTorque(st.Fins, st.Body, c.airBody, c.omegaBody, c.density, torque);
            Command(st, target, dt);
        }
        catch
        {
            // manual fin control is best-effort
        }
    }

    private static double TotalFinArea(State st)
    {
        double a = 0;
        foreach (var f in st.Fins) a += f.Area;
        return a;
    }

    private static void Build(Vehicle vehicle, State st)
    {
        var fins = new List<FinGeometry>();
        var gimbals = new List<GimbalController?>();
        var anims = new List<KeyframeAnimationModule>();
        double3 com = vehicle.CenterOfMassAsmb;
        foreach (Part part in vehicle.Parts.Parts)
        {
            if (!Panels.TryGetValue(part.Template.Id, out var panels)) continue;
            doubleQuat r = part.Asmb2VehicleAsmb;
            double ks = PartScale.Of(part);   // PartScale: panel positions s, area s^2 (the old part format ctrlSurfaceArea / dlc)
            foreach (KeyframeAnimationModule a in part.Modules.Get<KeyframeAnimationModule>()) anims.Add(a);
            var subGimbals = new List<GimbalController>();
            foreach (Part sp in part.SubParts)
                foreach (GimbalController g in sp.Modules.Get<GimbalController>()) subGimbals.Add(g);
            int gi = 0;
            foreach (var pd in panels)
            {
                fins.Add(new FinGeometry
                {
                    Position = KsaBridge.V(part.PositionVehicleAsmb + (pd.Position * ks).Transform(r) - com),
                    Hinge = KsaBridge.V(pd.Hinge.Transform(r)).Normalized(),
                    Through = KsaBridge.V(pd.Through.Transform(r)).Normalized(),
                    Area = pd.Area * ks * ks,
                    MaxDeflection = pd.MaxDeflection,
                    PanelDlc = pd.Dlc * ks * ks,
                });
                gimbals.Add(pd.Gimbal && gi < subGimbals.Count ? subGimbals[gi++] : null);
            }
        }
        if (fins.Count != st.Fins.Length) st.Deflections = new double[fins.Count];
        st.Fins = fins.ToArray();
        foreach (var g in st.Gimbals)
            if (g != null) { FinGimbals.TryRemove(g, out _); FinMoves.TryRemove(g, out _); }
        st.Gimbals = gimbals.ToArray();
        if (anims.Count != st.Anims.Length)
        {
            st.AnimGoalWritten = new float[anims.Count];
            Array.Fill(st.AnimGoalWritten, -1f);
        }
        st.Anims = anims.ToArray();
        for (int i = 0; i < st.Gimbals.Length; i++)
            if (st.Gimbals[i] is { } g) FinGimbals[g] = (st, i);

        // Slender body from the bounding box along the long (thrust) axis.
        Vec3 axis = KsaBridge.V(double3.UnitX.Transform(vehicle.Helm2Body)).Normalized();
        Vec3 h = KsaBridge.V(vehicle.BoundingBoxHalfExtentsAsmb);
        double length = 2 * (System.Math.Abs(axis.X) * h.X + System.Math.Abs(axis.Y) * h.Y + System.Math.Abs(axis.Z) * h.Z);
        double diameter = 2 * System.Math.Min(
            System.Math.Abs(axis.X) > 0.7 ? h.Y : h.X,
            System.Math.Abs(axis.Z) > 0.7 ? h.Y : h.Z);
        st.Body = new BodyGeometry
        {
            Axis = axis,
            CenterOfPressure = KsaBridge.V(vehicle.MassToGeometryAsmb),
            BaseArea = System.Math.PI / 4 * diameter * diameter,
            PlanformArea = length * diameter,
            MomentFree = true,
        };
    }

    private static void Publish(State st)
    {
        bool fins = st.Deployed && st.HasFins;
        // body lift only where it is meant to act: the unpowered descent of a finned booster, or while LAND
        // flies the vehicle (it steers the glide with it). Never on a normal ascent.
        double now = KsaBridge.Now;
        bool landing = now - st.AutopilotAt < 1.0 && now >= st.AutopilotAt;
        // with the experimental the old part format aerodynamics on, the body's lift comes from the part model instead
        bool body = Config.Current.BodyLift && !AeroCubes.Active && st.Body.Valid && (fins || landing);
        st.Physics = fins || body
            ? new Snapshot
            {
                Fins = fins ? st.Fins : Array.Empty<FinGeometry>(),
                Deflections = fins ? (double[])st.Deflections.Clone() : Array.Empty<double>(),
                Body = st.Body,
                IncludeBody = body || (fins && !AeroCubes.Active),
            }
            : null;
    }

    /// <summary>Fins or body lift in effect: aerodynamic steering is possible.</summary>
    public static bool AeroActive(State? st) => st?.Physics != null && GridFins.PhysicsHooked;

    /// <summary>Moves the fins towards target deflections at the actuator rate.</summary>
    public static void Command(State st, double[] target, double dt)
    {
        if (target.Length != st.Deflections.Length) return;
        double step = MaxDeflectionRate * System.Math.Max(dt, 0);
        for (int i = 0; i < target.Length; i++)
        {
            double d = MathUtil.Clamp(target[i] - st.Deflections[i], -step, step);
            st.Deflections[i] = MathUtil.Clamp(st.Deflections[i] + d, -st.Fins[i].MaxDeflection, st.Fins[i].MaxDeflection);
        }
        Publish(st);
    }

    public static void Neutral(State st, double dt) => Command(st, new double[st.Deflections.Length], dt);

    // --------------------------------------------------------------------------------------------
    // Control helpers
    // --------------------------------------------------------------------------------------------

    /// <summary>Flight conditions in the body frame for the controller.</summary>
    public static (Vec3 airBody, Vec3 omegaBody, double density, double mass, double inertiaLat, double inertiaAx, doubleQuat body2Cci)
        Conditions(Vehicle vehicle, State st)
    {
        doubleQuat b2c = vehicle.GetBody2Cci();
        Vec3 vRel = KsaBridge.V(vehicle.GetSurfaceVelocityCci());
        Vec3 airBody = -KsaBridge.V(KsaBridge.D(vRel).Transform(b2c.Inverse()));
        Vec3 omega = KsaBridge.V(vehicle.BodyRates);
        double m = vehicle.TotalMass;
        double length = st.Body.PlanformArea > 0 && st.Body.BaseArea > 0
            ? st.Body.PlanformArea / System.Math.Sqrt(st.Body.BaseArea * 4 / System.Math.PI)
            : 10;
        double diameter = System.Math.Sqrt(st.Body.BaseArea * 4 / System.Math.PI);
        return (airBody, omega, vehicle.PhysicsEnvironment.AtmosphericDensity, m, m * length * length / 12.0, m * diameter * diameter / 8.0, b2c);
    }

    /// <summary>
    /// Fins drive the long axis towards <paramref name="desiredAxisCci"/> (PD through the aerodynamic model).
    /// </summary>
    public static void HoldAxis(Vehicle vehicle, State st, Vec3 desiredAxisCci, double dt)
    {
        MarkAutopilot(st);
        var c = Conditions(vehicle, st);
        if (c.density <= 0 || c.airBody.LengthSquared < 25)
        {
            Neutral(st, dt);
            return;
        }
        Vec3 desiredBody = KsaBridge.V(KsaBridge.D(desiredAxisCci).Transform(c.body2Cci.Inverse())).Normalized();
        Vec3 torque = FinSteering.AttitudeTorque(st.Body.Axis, desiredBody, c.omegaBody, c.inertiaLat, c.inertiaAx);
        double[] target = FinSteering.DeflectionsForTorque(st.Fins, st.Body, c.airBody, c.omegaBody, c.density, torque);
        Command(st, target, dt);
    }

    /// <summary>
    /// Axis (CCI) that makes the body+fins produce the requested lateral acceleration (inertial, m/s^2),
    /// starting from pointing the engines into the airflow. Tilt limited to <paramref name="maxTilt"/>.
    /// </summary>
    public static Vec3 SteeringAxis(Vehicle vehicle, State st, Vec3 retroAxisCci, Vec3 lateralAccelCci, double maxTilt, out double tilt)
    {
        tilt = 0;
        var c = Conditions(vehicle, st);
        if (c.density <= 0 || lateralAccelCci.LengthSquared < 1e-6) return retroAxisCci;
        var (slope, sign) = FinSteering.TiltAuthority(st.Fins, st.Body, c.airBody, c.density);
        if (slope <= 0) return retroAxisCci;
        Vec3 dir = lateralAccelCci.RejectFrom(retroAxisCci);
        if (dir.LengthSquared < 1e-9) return retroAxisCci;
        dir = dir.Normalized();
        tilt = MathUtil.Clamp(lateralAccelCci.Length * c.mass / slope, 0, maxTilt);
        Vec3 towards = dir * sign;
        Vec3 rotAxis = Vec3.Cross(retroAxisCci, towards).Normalized();
        return retroAxisCci.RotateAbout(rotAxis, tilt).Normalized();
    }

    /// <summary>Lateral acceleration available at <paramref name="maxTilt"/> right now (m/s^2).</summary>
    public static double Authority(Vehicle vehicle, State st, double maxTilt)
    {
        var c = Conditions(vehicle, st);
        if (c.density <= 0 || c.mass <= 0) return 0;
        var (slope, _) = FinSteering.TiltAuthority(st.Fins, st.Body, c.airBody, c.density);
        return slope * maxTilt / c.mass;
    }

    public static int Count(Vehicle v) => Get(v)?.Fins.Length ?? 0;
}
