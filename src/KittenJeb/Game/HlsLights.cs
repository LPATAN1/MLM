using System;
using System.Collections.Generic;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS's light levels (user 11-03): interior and exterior regulated from the POWER page, the saving modes (entered by themselves
/// when the battery runs low), and the elevator's lower lamps, which keep the same light on the ground from any height:
/// light falls with the square of the distance, so what lights the ground from 38 m would dazzle from 1 m.
/// </summary>
internal static class HlsLights
{
    public enum Mode { Auto, Normal, Saving, Extreme }

    private const double GroundLight = 1.2, LampMin = 12, LampMax = 1800;
    private const double SavingBelow = 0.25, ExtremeBelow = 0.10, Hysteresis = 0.08;

    private static readonly Dictionary<LightModule.TemplateData, float> Base = new();
    private static double _cageHeight = 2;
    private static bool _cageOut, _onRopes;
    private static double _lastUpdate = double.NaN;

    // 12-24: each ship its own battery state. It was one for all: with two ships (one flat, one full) the mode changed twice a frame, the lights'
    // switch with it, and the log took two lines each time (82 000 in 15 min). The levels are one per kind of lamp (KSA's templates): the shown ship's.
    private sealed class State { public bool Saving, Extreme, Cut; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, State> States = new();
    private static readonly State Fresh = new();
    private static WeakReference<Vehicle>? _shown;
    private static State Shown => _shown != null && _shown.TryGetTarget(out Vehicle? v) && States.TryGetValue(v, out State? s) ? s : Fresh;

    /// <summary>The ship whose cage, lamps and battery the pages and the light levels follow: the one flown, else the last one flown, else the first seen.</summary>
    private static bool IsShown(Vehicle v)
    {
        Vehicle? cur = _shown != null && _shown.TryGetTarget(out Vehicle? t) && !t.IsDisposed ? t : null;
        if (cur == v) return true;
        if (cur != null && Program.ControlledVehicle != v) return false;
        _shown = new WeakReference<Vehicle>(v);
        _lastUpdate = double.NaN;
        return true;
    }

    // the cage's own battery (user 11-03): charged from the ship's while it is stowed, it alone feeds the lamps while it is out. Kept here:
    // the rope cage is a vehicle made and thrown away at each trip, and a stowed one is only an animated part of the nose.
    public const double CageCapacityJ = 18e6;
    private const double CageChargeW = 2000, CageLampsW = 80;
    public static double CageChargeJ { get; private set; } = CageCapacityJ;
    public static bool CageOut => _cageOut;

    public static Mode Selected => (Mode)Math.Clamp(Config.Current.Starship.HlsPowerMode, 0, 3);

    /// <summary>What the ship being drawn (else the shown one) is in now: Normal, Saving or Extreme.</summary>
    public static Mode Effective => ModeOf(CargoLift.Drawn is Vehicle d && States.TryGetValue(d, out State? ds) ? ds : Shown);

    private static Mode ModeOf(State s) => Selected switch
    {
        Mode.Normal => Mode.Normal,
        Mode.Saving => Mode.Saving,
        Mode.Extreme => Mode.Extreme,
        _ => s.Extreme ? Mode.Extreme : s.Saving ? Mode.Saving : Mode.Normal,
    };

    public static double InteriorFactor => Effective switch { Mode.Extreme => 0.15, Mode.Saving => 0.5, _ => 1 };
    public static double ExteriorFactor => Effective switch { Mode.Extreme => 0, Mode.Saving => 0.35, _ => 1 };

    /// <summary>Per light, before KSA reads its template. False: not drawn at all.</summary>
    public static bool Apply(LightModule light)
    {
        string id = light.TemplateId;
        var t = light.Template;
        if (!Base.TryGetValue(t, out float b)) { b = t.Intensity.Value; Base[t] = b; }
        var cs = Config.Current.Starship;
        double level;
        if (id.StartsWith("KJHLS_IVA_Light", StringComparison.Ordinal)) level = b * cs.HlsLightInterior * InteriorFactor;
        else if (id.Contains("_Lamp", StringComparison.Ordinal) && CageChargeJ <= 0) return false;
        else if (id.Contains("_ELV_Lamp", StringComparison.Ordinal) && (!_cageOut || _onRopes)) return false;   // stowed in the airlock: 11-03 12:24 at full power in there
        else if (id.EndsWith("_Lamp0", StringComparison.Ordinal) || id.EndsWith("_Lamp2", StringComparison.Ordinal))
        {
            double h = Math.Max(_cageHeight, 1);
            level = Math.Clamp(GroundLight * h * h, LampMin, LampMax) * cs.HlsLightExterior * ExteriorFactor;
        }
        else level = b * cs.HlsLightExterior * ExteriorFactor;
        if (level <= 0.001) return false;
        t.Intensity.Value = (float)level;
        return true;
    }

    /// <summary>A game loaded: the jump of its clock is not time the cage's lamps were lit.</summary>
    public static void ResetClock() => _lastUpdate = double.NaN;

    /// <summary>Per frame, from the HLS's update.</summary>
    public static void Update(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        if (!IsShown(v))
        {
            (double c, double cap) = BatteryEdit.Of(v);
            Modes(v, s, cap > 0 ? c / cap : 1);
            return;
        }
        _cageOut = !HlsElevator.Stowed(v);
        _onRopes = HlsRope.Active(v);    // the drawn cage is hidden then: only the rope cage's lamps shine
        if (HlsRope.Pod(v) is Vehicle pod && !pod.IsDisposed) _cageHeight = pod.GetRadarAltitude();
        else _cageHeight = Math.Max(v.GetRadarAltitude() + 14 - HlsElevator.Down(v), 1);
        double now = KsaBridge.Now;
        double dt = double.IsNaN(_lastUpdate) ? 0 : Math.Clamp(now - _lastUpdate, 0, 86400.0 * 30);
        _lastUpdate = now;
        if (_cageOut) CageChargeJ = Math.Max(CageChargeJ - CageLampsW * ExteriorFactor * Config.Current.Starship.HlsLightExterior * dt, 0);
        else if (CageChargeJ < CageCapacityJ) CageChargeJ += HlsPower.Draw(v, Math.Min(CageChargeW * dt, CageCapacityJ - CageChargeJ));
        HlsPower.Read(v);
        Modes(v, s, HlsPower.CapacityJ > 0 ? HlsPower.ChargeJ / HlsPower.CapacityJ : 1);
    }

    /// <summary>The saving modes by the charge (0..1), and the light switch.</summary>
    private static void Modes(Vehicle v, State s, double f)
    {
        bool wasSaving = s.Saving, wasExtreme = s.Extreme;
        if (f < ExtremeBelow) s.Extreme = true; else if (f > ExtremeBelow + Hysteresis) s.Extreme = false;
        if (f < SavingBelow) s.Saving = true; else if (f > SavingBelow + Hysteresis) s.Saving = false;
        if (Selected == Mode.Auto && (wasSaving != s.Saving || wasExtreme != s.Extreme))
            Log.Info(FormattableString.Invariant($"HLS power: '{v.Id}' {f * 100:0} % battery, {ModeOf(s)} mode"));
        // the light switch itself goes off in the extreme mode: those watts are the only load we control
        bool cut = ModeOf(s) == Mode.Extreme;
        if (cut != s.Cut)
        {
            s.Cut = cut;
            if (cut) SatelliteControl.Lights(v, false);
        }
    }
}
