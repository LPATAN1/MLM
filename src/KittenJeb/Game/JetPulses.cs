using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Exact RCS of a vehicle and pulse-time control of each of its thruster groups (KSA ThrusterController).
///
/// The model is KSA's own (ThrusterController.RecomputeDynamicData): every nozzle of every core pushes
/// thrust x -ExhaustDirection (part frame -> vehicle assembly), at its LocationAsmb, about the current centre of mass;
/// accelerations from the vehicle mass and the flight computer's inverse inertia (TotalMassPropsInvBody).
///
/// The firing is KSA's too: a group burns while ThrusterControllerState.CommandPulseTime lasts (from CommandTime, in
/// whole physics steps, at least the core's MinimumPulseTime once lit; RocketCore.UpdateState). A plan (seconds per
/// group, same order as FlightComputer.VehicleConfig.Thrusters) is written into the states by a postfix on
/// FlightComputer.ComputeControl, once per plan; on the flight computer's later passes the same CommandTime is kept so
/// a running pulse is not cut, and it is woken again every 'Period'.
/// </summary>
internal static class JetPulses
{
    public sealed class Jet
    {
        public ThrusterController Module = null!;
        public double3 ForceBody, TorqueBody;      // N, N m (vehicle assembly = body axes), about the centre of mass
        public double3 Lin, Ang;                   // m/s2, rad/s2 (body)
        public double3 LocationBody, DirectionBody;
        public double ThrustN, MinPulse;
        public ThrusterMapFlags Map;
        public int Nozzles;
    }

    public sealed class Plan
    {
        public double[] Pulse = Array.Empty<double>();
        public long Seq;
        public double Period = 0.1;
        // overlay: only our groups' pulses go in, KSA's own attitude control keeps every other group (and ours once
        // their pulse is over) - the HLS's sideways trim on top of the flight computer's pointing
        public bool Overlay;
        // worker side
        public long AppliedSeq = -1;
        public UniverseTime AppliedTime;
    }

    private static readonly ConditionalWeakTable<object, Plan> Plans = new();
    private static long _seq;

    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(FlightComputer), "ComputeControl");
            h.Patch(m, postfix: new HarmonyMethod(typeof(JetPulses), nameof(ComputeControlPostfix)));
            Log.Info("jet pulses: hooked FlightComputer.ComputeControl");
        }
        catch (Exception ex) { Log.Error("jet pulses: hooking failed", ex); }
    }

    /// <summary>The exact thruster groups of a vehicle now (centre of mass, mass and inertia of this moment).</summary>
    public static List<Jet> Model(Vehicle v)
    {
        var list = new List<Jet>();
        FlightComputer fc = v.FlightComputer;
        var cfg = fc.VehicleConfig;
        if (cfg == null) return list;
        double3 com = v.CenterOfMassAsmb;
        double mass = v.TotalMass;
        var invI = fc.TotalMassPropsInvBody.Inertia;
        foreach (ThrusterController th in cfg.Thrusters)
        {
            var j = new Jet { Module = th, MinPulse = th.MinimumPulseTime };
            double3 locSum = double3.Zero;
            foreach (RocketCore core in KsaBridge.CoresOf(th.Rockets))
            {
                RocketCoreConditions cond = core.ComputeConditions(1f);
                foreach (RocketNozzle n in core.Nozzles)
                {
                    double thrust = n.ComputePerformance(in cond, 0f).GetTotalThrust();
                    double3 dir = double3.Normalize((-D(n.ExhaustDirectionAsmb)).Transform(n.Parent.Asmb2VehicleAsmb));
                    double3 loc = D(n.LocationAsmb).Transform(n.Parent.MatrixAsmb2VehicleAsmb);
                    double3 f = dir * thrust;
                    j.ForceBody += f;
                    j.TorqueBody += double3.Cross(loc - com, f);
                    j.ThrustN += thrust;
                    locSum += loc;
                    j.Nozzles++;
                }
            }
            if (j.Nozzles > 0) j.LocationBody = locSum / j.Nozzles;
            j.DirectionBody = j.ThrustN > 0 ? double3.Normalize(j.ForceBody) : double3.Zero;
            j.Lin = mass > 0 ? j.ForceBody / mass : double3.Zero;
            j.Ang = j.TorqueBody.Transform(in invI);
            list.Add(j);
        }
        return list;
    }

    private static double3 D(float3 f) => new(f.X, f.Y, f.Z);

    public static void LogModel(Vehicle v, List<Jet> jets)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Log.Info(string.Create(inv, $"'{v.Id}': JETS {jets.Count} groups, mass {v.TotalMass / 1000:0.000} t, CoM asmb {v.CenterOfMassAsmb.X:0.000} {v.CenterOfMassAsmb.Y:0.000} {v.CenterOfMassAsmb.Z:0.000}"));
        for (int i = 0; i < jets.Count; i++)
        {
            Jet j = jets[i];
            Log.Info(string.Create(inv,
                $"'{v.Id}': JET {i}: {j.Nozzles} nozzle(s) {j.ThrustN / 1000:0.000} kN at {j.LocationBody.X:0.000} {j.LocationBody.Y:0.000} {j.LocationBody.Z:0.000} dir {j.DirectionBody.X:0.0000} {j.DirectionBody.Y:0.0000} {j.DirectionBody.Z:0.0000}, min pulse {j.MinPulse * 1000:0} ms -> lin {j.Lin.X:0.0000} {j.Lin.Y:0.0000} {j.Lin.Z:0.0000} m/s2, ang {j.Ang.X * 57.2958:0.0000} {j.Ang.Y * 57.2958:0.0000} {j.Ang.Z * 57.2958:0.0000} deg/s2"));
        }
    }

    /// <summary>Fire these groups (seconds each, same order as the model) from the flight computer's next pass.</summary>
    public static void Fire(Vehicle v, double[] pulse, double period, bool overlay = false)
    {
        var cfg = v.FlightComputer.VehicleConfig;
        if (cfg == null) return;
        var p = Plans.GetValue(cfg, _ => new Plan());
        lock (p)
        {
            p.Pulse = (double[])pulse.Clone();
            p.Period = period;
            p.Overlay = overlay;
            p.Seq = System.Threading.Interlocked.Increment(ref _seq);
        }
    }

    /// <summary>Back to KSA's own jet selection.</summary>
    public static void Stop(Vehicle v)
    {
        var cfg = v.FlightComputer.VehicleConfig;
        if (cfg != null) Plans.Remove(cfg);
    }

    private static void ComputeControlPostfix(FlightComputer __instance, ref FlightComputerNavigation nav, ref FlightComputerOutput outputs)
    {
        try
        {
            var cfg = __instance.VehicleConfig;
            if (cfg == null || !Plans.TryGetValue(cfg, out var p)) return;
            lock (p)
            {
                bool fresh = p.AppliedSeq != p.Seq;
                if (fresh) { p.AppliedSeq = p.Seq; p.AppliedTime = nav.Time; }
                double since = fresh ? 0 : (nav.Time - p.AppliedTime).Seconds();
                int i = 0;
                bool any = false;
                var en = outputs.Thrusters.GetModulesAndNewStates(CollectionsMarshal.AsSpan(cfg.Thrusters)).GetEnumerator();
                while (en.MoveNext())
                {
                    var cur = en.Current;
                    double t = i < p.Pulse.Length ? p.Pulse[i] : 0;
                    if (p.Overlay && t <= since) { i++; continue; }      // not ours (any more): KSA's command stays
                    // the same CommandTime as when the plan went in: a later pass must not restart or cut the pulse
                    cur.State.CommandPulseTime = t;
                    cur.State.CommandTime = p.AppliedTime;
                    if (t > 0 && fresh) any = true;
                    i++;
                }
                if (any) outputs.AnyActuatorCommanded = true;
                outputs.NextWakeupDeltaTime = Math.Min(outputs.NextWakeupDeltaTime, p.Period);
            }
        }
        catch
        {
            // never break the flight computer
        }
    }
}
