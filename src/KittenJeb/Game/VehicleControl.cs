using System;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Writes commands into a KSA vehicle:
/// - attitude through the stock flight computer (Custom track target in the EclBody frame, or stock targets
///   such as Prograde), so KSA's own RCS/TVC attitude controller does the actuation;
/// - main engine on/off and throttle through the vehicle's manual control inputs;
/// - RCS translation through the thruster command flags (applied in the worker hand-off patch);
/// - staging through the sequence list.
/// It remembers the flight computer settings it overwrote and restores them on release.
/// </summary>
internal sealed class VehicleControl
{
    private static readonly AccessTools.FieldRef<Vehicle, ManualControlInputs>? InputsRef = CreateInputsRef();

    /// <summary>The pilot's current rotation/translation keys (empty if unavailable).</summary>
    public static ManualControlInputs Inputs(Vehicle vehicle)
    {
        try { return InputsRef != null ? InputsRef(vehicle) : new ManualControlInputs(); }
        catch { return new ManualControlInputs(); }
    }

    public static ThrusterMapFlags PilotFlags(Vehicle vehicle)
    {
        try { return InputsRef != null ? InputsRef(vehicle).ThrusterCommandFlags : ThrusterMapFlags.None; }
        catch { return ThrusterMapFlags.None; }
    }

    private static AccessTools.FieldRef<Vehicle, ManualControlInputs>? CreateInputsRef()
    {
        try
        {
            return AccessTools.FieldRefAccess<Vehicle, ManualControlInputs>("_manualControlInputs");
        }
        catch (Exception ex)
        {
            Util.Log.Error("cannot access Vehicle._manualControlInputs; engine control disabled", ex);
            return null;
        }
    }

    public static bool EngineControlAvailable => InputsRef != null;

    private readonly Vehicle _vehicle;
    private bool _acquired;
    private FlightComputerAttitudeMode _savedMode;
    private VehicleReferenceFrame _savedFrame;
    private FlightComputerAttitudeTrackTarget _savedTarget;
    private double3 _savedCustom;
    private FlightComputerRollMode _savedRoll;
    private FlightComputerBurnMode _savedBurnMode;
    private bool _engineTouched;

    /// <summary>RCS translation wanted for the next worker step (applied by the PrepareFromVehicle patch).</summary>
    public ThrusterMapFlags TranslationFlags;

    public VehicleControl(Vehicle vehicle)
    {
        _vehicle = vehicle;
    }

    public bool Acquired => _acquired;

    public void Acquire()
    {
        if (_acquired) return;
        FlightComputer fc = _vehicle.FlightComputer;
        _savedMode = fc.AttitudeMode;
        _savedFrame = fc.AttitudeFrame;
        _savedTarget = fc.AttitudeTrackTarget;
        _savedCustom = fc.CustomAttitudeTarget;
        _savedRoll = fc.RollMode;
        _savedBurnMode = fc.BurnMode;
        // Stock auto-burn forces the engine off every step; hold it in manual while we fly.
        if (fc.BurnMode == FlightComputerBurnMode.Auto) fc.BurnMode = FlightComputerBurnMode.Manual;
        _acquired = true;
        Util.Log.Debug($"'{_vehicle.Id}': control acquired (attitude {_savedMode}/{_savedFrame}/{_savedTarget}, burn {_savedBurnMode})");
    }

    /// <summary>Returns the vehicle to the pilot: restores the flight computer, optionally cuts the engine.</summary>
    /// <summary>Released after a landing: no attitude control at all (KSA MANUAL) instead of a rate hold.</summary>
    public bool ManualOnRelease;

    public void Release(bool cutEngine, bool restoreAttitude = true)
    {
        TranslationFlags = ThrusterMapFlags.None;
        if (!_acquired) return;
        try
        {
            FlightComputer fc = _vehicle.FlightComputer;
            if (!restoreAttitude)
            {
                // after touchdown: KSA "RATE" (inertial rate hold) - stays as it stood, no turn towards a target. The HLS
                // goes to MANUAL instead: standing on its legs no RCS at all - its jets, all up at the nose, push sideways
                // as they turn it, the feet hold, and the attitude hold tipped it over (lunar tests, user 10-25)
                if (ManualOnRelease) fc.AttitudeMode = FlightComputerAttitudeMode.Manual;
                else fc.RateHold(VehicleReferenceFrame.EclBody);
                if (cutEngine && _engineTouched) SetEngine(false, 0);
                _acquired = false;
                _engineTouched = false;
                KsaBridge.MemoryOf(_vehicle).CommandedThrottle = 0;
                Util.Log.Debug($"'{_vehicle.Id}': control released, {(ManualOnRelease ? "MANUAL - no attitude control, no RCS" : "RATE hold")} (landed)");
                return;
            }
            fc.AttitudeFrame = _savedFrame;
            fc.AttitudeTrackTarget = _savedTarget;
            fc.CustomAttitudeTarget = _savedCustom;
            fc.RollMode = _savedRoll;
            fc.AttitudeMode = _savedMode;
            if (_savedTarget == FlightComputerAttitudeTrackTarget.None && _savedMode == FlightComputerAttitudeMode.Auto)
            {
                // Was a rate hold: re-null the rates so the vehicle does not keep our last rotation.
                fc.RateHold(_savedFrame);
            }
            if (cutEngine && _engineTouched) SetEngine(false, 0);
        }
        catch (Exception ex)
        {
            Util.Log.Error($"'{_vehicle.Id}': release failed", ex);
        }
        _acquired = false;
        _engineTouched = false;
        KsaBridge.MemoryOf(_vehicle).CommandedThrottle = 0;
        Util.Log.Debug($"'{_vehicle.Id}': control released (engine cut: {cutEngine})");
    }

    /// <summary>Points the thrust (control X) axis along a CCI direction, with an optional roll reference.</summary>
    public void PointAt(Vec3 directionCci, Vec3 rollReferenceCci)
    {
        if (!directionCci.IsFinite || directionCci.LengthSquared < 1e-12) return;
        Acquire();
        FlightComputer fc = _vehicle.FlightComputer;
        // No roll reference: keep the current roll (the control Y axis). Deriving one from the thrust and
        // radial directions is degenerate near vertical and makes the roll target jump around.
        bool explicitRoll = rollReferenceCci.LengthSquared >= 1e-12;
        if (!explicitRoll)
        {
            rollReferenceCci = KsaBridge.V(double3.UnitY.Transform(_vehicle.GetHelm2Cci()));
        }
        // KSA tracks the roll of a custom target only when the roll mode is not Decoupled (the default): with it the
        // ship pointed its nose right but left its roll free, entering the air with the belly 50-80 deg off the flow
        // and tumbling (pilot's V3 flight). Up = follow the target frame exactly.
        FlightComputerRollMode wantRoll = explicitRoll ? FlightComputerRollMode.Up : FlightComputerRollMode.Decoupled;
        if (fc.RollMode != wantRoll) fc.RollMode = wantRoll;
        doubleQuat body2Cci = SteerBody2Cci(directionCci.Normalized(), rollReferenceCci, KsaBridge.V(_vehicle.Orbit.StateVectors.PositionCci));
        doubleQuat eclBody2Cci = VehicleReferenceFrameEx.GetEclBody2Cci(_vehicle.Orbit.Parent.GetCce2Cci());
        double3 custom = doubleQuat.Concatenate(body2Cci, doubleQuat.Inverse(eclBody2Cci)).ToRollYawPitchRadians();
        fc.AttitudeMode = FlightComputerAttitudeMode.Auto;
        fc.AttitudeFrame = VehicleReferenceFrame.EclBody;
        fc.AttitudeTrackTarget = FlightComputerAttitudeTrackTarget.Custom;
        fc.CustomAttitudeTarget = custom;
    }

    /// <summary>Uses one of KSA's own attitude targets (prograde, normal, target, ...).</summary>
    public void TrackStock(FlightComputerAttitudeTrackTarget target)
    {
        Acquire();
        if (_vehicle.FlightComputer.AttitudeTrackTarget != target || _vehicle.FlightComputer.AttitudeMode != FlightComputerAttitudeMode.Auto)
        {
            _vehicle.SetEnum(target);
        }
    }

    /// <summary>Holds the current attitude (rate null) in a frame.</summary>
    public void HoldRates(VehicleReferenceFrame frame)
    {
        Acquire();
        if (!_vehicle.FlightComputer.IsRateHolding(frame)) _vehicle.FlightComputer.RateHold(frame);
    }

    /// <summary>Heading/pitch/roll in the local ENU frame (degrees).</summary>
    public void HoldHeadingPitch(double headingDeg, double pitchDeg, double rollDeg)
    {
        Vec3 r = KsaBridge.V(_vehicle.Orbit.StateVectors.PositionCci);
        var f = LocalFrame.At(r);
        Vec3 dir = f.Direction(headingDeg, pitchDeg);
        // Roll reference: the local "up" rotated by the roll angle about the pointing direction.
        Vec3 refUp = System.Math.Abs(pitchDeg) > 85 ? f.Direction(headingDeg + 180, 0) : f.Up;
        refUp = refUp.RotateAbout(dir, rollDeg * MathUtil.Deg2Rad);
        PointAt(dir, refUp);
    }

    public void SetEngine(bool on, double throttle)
    {
        if (InputsRef == null) return;
        _engineTouched = true;
        ref ManualControlInputs inputs = ref InputsRef(_vehicle);
        inputs.EngineOn = on;
        // structural safety: whatever asks for thrust, never beyond what the vehicle can take (KSA g limit)
        double cap = KsaBridge.MemoryOf(_vehicle).ThrustCap;
        if (on && cap < 0.999) throttle = System.Math.Min(throttle, KsaBridge.ThrottleForThrustFraction(_vehicle, cap));
        if (on) inputs.EngineThrottle = (float)System.Math.Clamp(throttle, 0, 1);
        KsaBridge.MemoryOf(_vehicle).CommandedThrottle = on ? System.Math.Clamp(throttle, 0, 1) : 0;
    }

    public static bool EngineOn(Vehicle v) => InputsRef != null && InputsRef(v).EngineOn;

    public static float Throttle(Vehicle v) => InputsRef != null ? InputsRef(v).EngineThrottle : 0f;

    /// <summary>Applies a guidance command: attitude + engine. Guidance throttles are thrust fractions.</summary>
    public void Apply(in GuidanceCommand cmd)
    {
        if (cmd.KillRotation) HoldRates(VehicleReferenceFrame.EclBody);      // KSA "RATE" (inertial), not "SURF RATE"
        else if (cmd.HoldAttitude) PointAt(cmd.Direction, cmd.RollReference);
        else
        {
            Acquire();
            // drift: the flight computer in MANUAL holds nothing, so the RCS stays quiet. A Starship with methalox RCS
            // burned 35 t of its landing propellant just holding retrograde while waiting for the deorbit window
            if (cmd.Drift && _vehicle.FlightComputer.AttitudeMode != FlightComputerAttitudeMode.Manual)
                _vehicle.FlightComputer.AttitudeMode = FlightComputerAttitudeMode.Manual;
        }
        bool on = cmd.EngineOn && cmd.Throttle > 0;
        double cap = KsaBridge.MemoryOf(_vehicle).ThrustCap;
        double throttle = on ? KsaBridge.ThrottleForThrustFraction(_vehicle, System.Math.Min(cmd.Throttle, 1) * cap) : 0;
        SetEngine(on, throttle);
        KsaBridge.MemoryOf(_vehicle).CommandedThrottle = on ? cmd.Throttle : 0;
    }

    public static bool ActivateNextStage(Vehicle vehicle)
    {
        try
        {
            SequenceList? list = vehicle.Parts?.SequenceList;
            if (list == null) return false;
            int before = list.ActiveSequence;
            list.ActivateNextSequence(vehicle);
            bool changed = list.ActiveSequence != before;
            Util.Log.Info($"'{vehicle.Id}': staging {(changed ? $"-> sequence {list.ActiveSequence}" : "(nothing left to stage)")}");
            return changed;
        }
        catch (Exception ex)
        {
            Util.Log.Error($"'{vehicle.Id}': staging failed", ex);
            return false;
        }
    }

    /// <summary>
    /// Body orientation whose X axis is <paramref name="x"/>. The roll reference fixes the Y axis; without one
    /// the Y axis is chosen like KSA's burn frame (perpendicular to the thrust and the radial direction).
    /// </summary>
    private static doubleQuat SteerBody2Cci(Vec3 x, Vec3 rollRef, Vec3 position)
    {
        Vec3 y;
        if (rollRef.LengthSquared > 1e-12)
        {
            y = rollRef.RejectFrom(x);
        }
        else
        {
            y = Vec3.Cross(x, position.Normalized());
        }
        if (y.LengthSquared < 1e-12) y = x.AnyPerpendicular();
        y = y.Normalized();
        Vec3 z = Vec3.Cross(x, y).Normalized();
        return doubleQuat.CreateFromRotationMatrix(new double4x4(
            x.X, x.Y, x.Z, 0.0,
            y.X, y.Y, y.Z, 0.0,
            z.X, z.Y, z.Z, 0.0,
            0.0, 0.0, 0.0, 1.0));
    }
}
