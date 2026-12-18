using System;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Gimbal actuators with real dynamics. Stock KSA sets every gimbal straight to its commanded angle
/// (GimbalAxis.UpdateState: angle = clamp(command)), and the flight computer only refreshes that command every
/// ~0.1 s, so a 15 deg Raptor gimbal snaps between extremes in one physics step: it looks wild and, with a cluster of
/// big engines, the attitude loop chatters (terminal-descent wobble). This replaces Gimbal.UpdateModules with the same
/// logic plus an actuator: old ModuleGimbal response (angle += (target - angle) * min(1, gimbalResponseSpeed * dt))
/// and a slew-rate limit (deg/s), as a real TVC actuator has. Grid fin panels (thrustless gimbals) use their own rate.
/// </summary>
internal static class GimbalActuator
{
    public static bool Hooked { get; private set; }

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(Gimbal), "UpdateModules");
            if (m == null)
            {
                Log.Warn("gimbal actuators: Gimbal.UpdateModules not found - gimbals stay instantaneous");
                return;
            }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(GimbalActuator), nameof(UpdateModulesPrefix)));
            Hooked = true;
            Log.Info("gimbal actuators: smooth gimbals active");
        }
        catch (Exception ex)
        {
            Log.Error("gimbal actuators: hook failed", ex);
        }
    }

    // vehicles whose gimbals are smoothed whatever the global setting: the lunar HLS (its Raptors snapped from side to side
    // during the landing burn, user 10-25; the global setting stays off, the other ships' landings are tuned without it)
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleList, object> Smoothed = new();

    public static void SetSmooth(ModuleList modules, bool on)
    {
        if (on) Smoothed.AddOrUpdate(modules, Boxed);
        else Smoothed.Remove(modules);
    }

    private static readonly object Boxed = new();

    /// <summary>Returns false (skip KSA's version) when handled; any failure falls back to the stock code.</summary>
    private static bool UpdateModulesPrefix(ref ModuleUpdateContext context)
    {
        var cfg = Config.Current.Gimbal;
        bool hls = !cfg.SmoothActuators && Smoothed.TryGetValue(context.Modules, out _);
        if (!cfg.SmoothActuators && !hls) return true;
        try
        {
            Run(ref context, cfg, hls);
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"gimbal actuators: {ex.Message} - stock gimbals this step");
            return true;
        }
    }

    private static void Run(ref ModuleUpdateContext context, GimbalSettings cfg, bool hls = false)
    {
        if (!context.Updaters.TryGetTypeStateUpdater(out ModuleStateful<Gimbal, GimbalState, EmptyStruct, EmptyStruct>.StateUpdater gimbals)
            || !context.Updaters.TryGetTypeStateUpdater(out ModuleStateful<GimbalController, GimbalControllerState, EmptyStruct, EmptyStruct>.StateUpdater controllers)
            || !context.Updaters.TryGetTypeStateUpdater(out ModuleStateful<RocketNozzle, RocketNozzleState, EmptyStruct, RocketNozzleFxState>.StateUpdater nozzles))
        {
            return;
        }
        double dt = Math.Max(0, context.DeltaTime);
        ReadOnlySpan<RocketNozzleState> nozzleStates = nozzles.GetReadOnlyStates();

        // pass 1 (as KSA): commanded angles from the controllers' current (new) state, thrust data refreshed
        int n = controllers.NumModules;
        if (_target.Length < n) { _target = new float2[n]; _thrust = new bool[n]; }
        bool moving = false;
        var en = gimbals.ModulesAndReadOnlyStates.GetEnumerator();
        while (en.MoveNext())
        {
            var cur = en.Current;
            var ctl = controllers.GetModuleAndNewState(cur.Module.Controller);
            int i = ctl.Module.StatesIdx;
            _target[i] = Command(cur.Module, in ctl.State);
            if (cur.State.AngleY != _target[i].X || cur.State.AngleZ != _target[i].Y) moving = true;
            ctl.Module.RecomputeDynamicData(ref ctl.State, nozzleStates);
            _thrust[i] = ctl.State.TotalThrust > 0f;
        }
        if (!moving) return;

        // pass 2: move each gimbal towards its target like a real actuator
        var en2 = gimbals.GetModulesAndNewStates().GetEnumerator();
        while (en2.MoveNext())
        {
            var cur = en2.Current;
            Gimbal g = cur.Module;
            int i = g.Controller.StatesIdx;
            float2 target = _target[i];
            bool engine = _thrust[i];
            // the HLS: a quicker actuator than the global one - 10/s and 20 deg/s lagged KSA's attitude loop into an
            // 18 deg sway on 2 Raptors (lunar test 10-25)
            double resp = engine ? (hls ? cfg.HlsResponseSpeed : cfg.ResponseSpeed) : cfg.FinResponseSpeed;
            double rate = (engine ? (hls ? cfg.HlsMaxRateDegS : cfg.MaxRateDegS) : cfg.FinMaxRateDegS) * Math.PI / 180;
            float ay = Step(cur.State.AngleY, target.X, g.AxisY.MaxAngle, resp, rate, dt);
            float az = Step(cur.State.AngleZ, target.Y, g.AxisZ.MaxAngle, resp, rate, dt);
            if (ay == cur.State.AngleY && az == cur.State.AngleZ) continue;
            cur.State.AngleY = ay;
            cur.State.AngleZ = az;
            cur.State.Gimbal2Asmb = doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(double3.UnitY, ay), doubleQuat.CreateFromAxisAngle(double3.UnitZ, az));
        }
    }

    [ThreadStatic] private static float2[]? _targetTs;
    [ThreadStatic] private static bool[]? _thrustTs;
    private static float2[] _target { get => _targetTs ??= new float2[16]; set => _targetTs = value; }
    private static bool[] _thrust { get => _thrustTs ??= new bool[16]; set => _thrustTs = value; }

    /// <summary>KSA's Gimbal.GetCommand (command in [-1, 1] per axis -> angle), with the circle limit done right.</summary>
    private static float2 Command(Gimbal g, in GimbalControllerState s)
    {
        float y = Math.Clamp(s.CommandY, -1f, 1f) * g.AxisY.MaxAngle;
        float z = Math.Clamp(s.CommandZ, -1f, 1f) * g.AxisZ.MaxAngle;
        if (g.ConstrainToCircle && g.AxisY.MaxAngle > 0 && g.AxisZ.MaxAngle > 0)
        {
            float ny = y / g.AxisY.MaxAngle, nz = z / g.AxisZ.MaxAngle;
            float r2 = ny * ny + nz * nz;
            if (r2 > 1f)
            {
                float r = MathF.Sqrt(r2);
                y /= r;
                z /= r;
            }
        }
        return new float2(y, z);
    }

    private static float Step(float angle, float target, float max, double resp, double rate, double dt)
    {
        target = Math.Clamp(target, -max, max);
        if (!float.IsFinite(angle)) angle = 0;
        double d = target - angle;
        if (Math.Abs(d) < 1e-6) return target;
        if (resp > 0) d *= Math.Min(1, resp * dt);          // the old part format gimbalResponseSpeed lag
        if (rate > 0) d = Math.Clamp(d, -rate * dt, rate * dt); // actuator slew limit
        return Math.Clamp(angle + (float)d, -max, max);
    }
}
