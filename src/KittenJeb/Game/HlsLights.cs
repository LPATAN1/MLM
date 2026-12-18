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
    private static bool _saving, _extreme, _lightsCut, _cageOut, _onRopes;
    private static double _lastUpdate = double.NaN;

    // the cage's own battery (user 11-03): charged from the ship's while it is stowed, it alone feeds the lamps while it is out. Kept here:
    // the rope cage is a vehicle made and thrown away at each trip, and a stowed one is only an animated part of the nose.
    public const double CageCapacityJ = 18e6;
    private const double CageChargeW = 2000, CageLampsW = 80;
    public static double CageChargeJ { get; private set; } = CageCapacityJ;
    public static bool CageOut => _cageOut;

    public static Mode Selected => (Mode)Math.Clamp(Config.Current.Starship.HlsPowerMode, 0, 3);

    /// <summary>What the ship is in now: Normal, Saving or Extreme.</summary>
    public static Mode Effective => Selected switch
    {
        Mode.Normal => Mode.Normal,
        Mode.Saving => Mode.Saving,
        Mode.Extreme => Mode.Extreme,
        _ => _extreme ? Mode.Extreme : _saving ? Mode.Saving : Mode.Normal,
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

    /// <summary>Per frame, from the HLS's update.</summary>
    public static void Update(Vehicle v)
    {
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
        double f = HlsPower.CapacityJ > 0 ? HlsPower.ChargeJ / HlsPower.CapacityJ : 1;
        bool wasSaving = _saving, wasExtreme = _extreme;
        if (f < ExtremeBelow) _extreme = true; else if (f > ExtremeBelow + Hysteresis) _extreme = false;
        if (f < SavingBelow) _saving = true; else if (f > SavingBelow + Hysteresis) _saving = false;
        if (Selected == Mode.Auto && (wasSaving != _saving || wasExtreme != _extreme))
            Log.Info(FormattableString.Invariant($"HLS power: {f * 100:0} % battery, {Effective} mode"));
        // the light switch itself goes off in the extreme mode: those watts are the only load we control
        bool cut = Effective == Mode.Extreme;
        if (cut != _lightsCut)
        {
            _lightsCut = cut;
            if (cut) SatelliteControl.Lights(v, false);
        }
    }
}
