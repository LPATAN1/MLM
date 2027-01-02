using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starlink V3 Hall thrusters' glow, drawn by KSA's own volumetric exhaust renderer (the one of the rocket
/// engines), the way its plume editor draws test plumes without an engine: a VolumetricExhaustInstance of template
/// KJ_HallIon (Parts/Starlink/StarlinkExhaust.xml, a faint blue emission) fed with an argon beam's gas state and added
/// to the renderer's plume hierarchy while KSA gathers the frame's plumes (Vehicle.AddVolumetricExhaustInstances).
/// Two exits on the -Y end (generate.py: x = +-0.45, y = -3.39, z = zc = -0.1975 at the real size, written x SCALE 0.93 since 10-14), blowing along -Y; on/off with
/// SatelliteControl's thrust, so the template's startup/shutdown fades play.
/// </summary>
internal static class HallPlume
{
    public const string TemplateId = "KJ_HallIon";

    // argon beam as the renderer sees it (it only knows gas dynamics): monatomic gas, exit at the beam speed
    private const float Gamma = 1.67f, GasR = 208.1f;                   // argon
    private const float ExitRadius = 0.07f, AreaRatio = 4f;
    private const float ChamberP = 6000f, ChamberT = 6000f, ExitP = 1000f, ExitT = 3000f;   // ~2 m glow, 7 deg cone at full throttle
    private const float BeamSpeed = (float)(SatelliteControl.IspS * 9.80665);

    private const float Scale = 0.93f;   // generate.py SCALE
    private static readonly float3[] Exits = { new(-0.45f * Scale, -3.39f * Scale, -0.1975f * Scale), new(0.45f * Scale, -3.39f * Scale, -0.1975f * Scale) };
    private static readonly float3 Axis = new(0, -1, 0);

    private sealed class State
    {
        public readonly VolumetricExhaustInstance[] Inst = new VolumetricExhaustInstance[2];
        public bool Active;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, State> States = new();
    private static AccessTools.FieldRef<VolumetricExhaustRenderer, ExhaustHierarchy>? _hierarchy;
    private static VolumetricExhaustTemplate? _template;
    private static bool _failed, _missingLogged;

    /// <summary>Logs the glow's length and spread as KSA's renderer will size it, for a few exit states.</summary>
    private static void Shape(GasProperties gas, float threshold)
    {
        var tv = _template!.BuildBlendedValues();
        float throat = ExitRadius / MathF.Sqrt(AreaRatio);
        float mach = RocketDesign.SolveMachNumberFromAreaRatio(gas, AreaRatio);
        foreach (float t in new[] { 3000f, 1000f, 300f, 100f })
            foreach (float pe in new[] { 100f, 400f, 1600f })
            {
                var ex = new GasConditions { Pressure = pe, Temperature = t };
                var inl = new GasConditions { Pressure = ChamberP, Temperature = ChamberT };
                PlumeData d = RocketNozzle.ComputePlumeData(in gas, in ex, in inl, inl.Pressure, BeamSpeed, 0f, ExitRadius, throat, mach, threshold);
                float len = ExhaustGasDynamics.ComputeCoreLength(in d, in tv, out float slope, out float curve);
                Log.Debug($"hall plume shape: exit {t:0} K {pe:0} Pa -> rho/threshold {d.Density / d.DensityThreshold:0.0}, mach {d.MachNumber:0.0}, angle {d.ExpansionAngle * 57.2958f:0.0} deg, slope {slope:0.000}, curve {curve:0.###}, length {len:0.00} m, template length {ExhaustGasDynamics.ComputeTemplateLength(in d, in tv):0.0} m");
            }
    }

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.AddVolumetricExhaustInstances));
            _hierarchy = AccessTools.FieldRefAccess<VolumetricExhaustRenderer, ExhaustHierarchy>("_plumeHierarchy");
            if (m == null) { Log.Warn("hall plume: Vehicle.AddVolumetricExhaustInstances not found"); return; }
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(HallPlume), nameof(Postfix)));
            Log.Info("hall plume: Starlink ion glow hooked into KSA's volumetric exhaust");
        }
        catch (Exception ex)
        {
            Log.Error("hall plume: hooking failed", ex);
        }
    }

    /// <summary>A small thruster's glow for somebody else (Rideshare).</summary>
    internal static VolumetricExhaustInstance? New() { _template ??= Ksa6067Compat.FindExhaust(TemplateId); return _template == null ? null : new VolumetricExhaustInstance(_template); }
    /// <summary>One puff for this frame, its exit and axis in the camera's frame. False: nothing is left of it.</summary>
    internal static bool Puff(VolumetricExhaustInstance inst, VolumetricExhaustRenderer renderer, double3 exit, double3 axis, bool firing, double simDt)
    {
        var gas = new GasProperties { Gamma = Gamma, SpecificGasConstant = GasR };
        var inlet = new GasConditions { Pressure = ChamberP, Temperature = ChamberT };
        var exhaust = new GasConditions { Pressure = ExitP, Temperature = ExitT };
        float mach = RocketDesign.SolveMachNumberFromAreaRatio(gas, AreaRatio), threshold = RocketNozzle.ComputeMinGasVisibilityDensity(_template!, ExitRadius);
        inst.LastPlumeData = RocketNozzle.ComputePlumeData(in gas, in exhaust, in inlet, inlet.Pressure, BeamSpeed, 0f, ExitRadius, ExitRadius / MathF.Sqrt(AreaRatio), mach, threshold);
        float3 p = float3.Pack(in exit), ax = float3.Pack(in axis);
        inst.UpdateState(Universe.GetElapsedSeconds(), firing, simDt, in gas, in exhaust, BeamSpeed, p, ax, p, ax, 0f, float3.Zero, 0f);
        if (inst.IsLive) _hierarchy!(renderer).AddSource(inst);
        return inst.IsLive;
    }

    private static void Postfix(Vehicle __instance, Camera camera, VolumetricExhaustRenderer renderer, double frameDeltaTime)
    {
        if (_failed || renderer.Disabled) return;
        try { Rideshare.RideDraw.Glow(__instance, camera, renderer, frameDeltaTime); } catch (Exception ex) { Log.Debug($"rideshare glow: {ex.Message}"); }
        try
        {
            Vehicle v = __instance;
            bool firing = SatelliteControl.Firing(v);
            if (!States.TryGetValue(v, out State? st))
            {
                if (!firing) return;
                _template ??= Ksa6067Compat.FindExhaust(TemplateId);
                if (_template == null)
                {
                    if (!_missingLogged) Log.Warn($"hall plume: template {TemplateId} not loaded");
                    _missingLogged = true;
                    return;
                }
                st = States.GetValue(v, _ => new State());
                for (int i = 0; i < st.Inst.Length; i++)
                {
                    st.Inst[i] = new VolumetricExhaustInstance(_template);   // KSA 6067: built from the template
                }
            }
            Part? sat = null;
            foreach (Part p in v.Parts.Parts) if (!p.IsSubPart && SatelliteControl.IsSatPart(p)) { sat = p; break; }
            if (sat == null) return;

            var gas = new GasProperties { Gamma = Gamma, SpecificGasConstant = GasR };
            var inlet = new GasConditions { Pressure = ChamberP, Temperature = ChamberT };
            float throttle = Math.Clamp(SatelliteControl.FireLevel(v), 0.05f, 1f);   // the beam thins with the throttle
            var exhaust = new GasConditions { Pressure = ExitP * throttle, Temperature = ExitT };
            float throat = ExitRadius / MathF.Sqrt(AreaRatio);
            float mach = RocketDesign.SolveMachNumberFromAreaRatio(gas, AreaRatio);
            float threshold = RocketNozzle.ComputeMinGasVisibilityDensity(_template!, ExitRadius);
            PlumeData data = RocketNozzle.ComputePlumeData(in gas, in exhaust, in inlet, inlet.Pressure, BeamSpeed, 0f, ExitRadius, throat, mach, threshold);

            double elapsed = Universe.GetElapsedSeconds();
            double simDt = frameDeltaTime * Universe.GetSimulationSpeed();
            float4x4 m = float4x4.Pack(sat.MatrixAsmb2VehicleAsmb);
            floatQuat q = floatQuat.Pack(sat.Asmb2VehicleAsmb);
            double3 ego = camera.GetPositionEgo(v);
            double3 axis = double3.Unpack(Axis.Transform(q)).NormalizeOrZero().Transform(v.Body2Cce);
            float3 ax = float3.Pack(in axis);
            ExhaustHierarchy h = _hierarchy!(renderer);
            bool live = false;
            for (int i = 0; i < Exits.Length; i++)
            {
                VolumetricExhaustInstance inst = st.Inst[i];
                double3 pos = ego + double3.Unpack(v.PosAsmbToBody(Exits[i].Transform(m))).Transform(v.Body2Cce);
                float3 p = float3.Pack(in pos);
                inst.LastPlumeData = data;
                inst.UpdateState(elapsed, firing, simDt, in gas, in exhaust, BeamSpeed, p, ax, p, ax, 0f, float3.Zero, 0f);
                if (inst.IsLive) { h.AddSource(inst); live = true; }
            }
            if (!live && !firing) States.Remove(v);
            if (firing != st.Active)
            {
                st.Active = firing;
                Log.Debug($"hall plume '{v.Id}': {(firing ? "on" : "off")} live {live} (density {data.Density:0.###e0}, threshold {data.DensityThreshold:0.###e0})");
                if (firing) Shape(gas, threshold);
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Error("hall plume: off after an error", ex);
        }
    }
}
