using System;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>
/// Executes the vehicle's maneuver nodes (KSA burns): orient, wait, burn centred on the node, feather,
/// cut on the remaining delta-v, remove the node, optionally continue with the next one.
/// Also creates nodes for the orbital tools.
/// </summary>
internal sealed class ManeuverModule : AutopilotModule
{
    public ManeuverModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.Maneuver;

    public ManeuverLogic Logic { get; } = new();

    /// <summary>Keep executing the following nodes after the first one.</summary>
    public bool ExecuteAll { get; set; }

    private BurnTarget? _current;
    private double _doneAt = double.NaN;

    public override bool OnEngage(in VehicleState s)
    {
        Logic.Settings = Config.Current.Maneuver;
        Logic.SaveRcs = StarshipControl.IsHls(Vehicle);
        Logic.PushMost = Game.MarsBase.MarsTrip.Get(Vehicle) != null ? 5 : 0;
        Logic.Reset();
        _current = Vehicle.FlightComputer.Burn;
        _doneAt = double.NaN;
        if (_current == null)
        {
            Status = "No maneuver node to execute";
            return false;
        }
        Owner.Staging.Armed = Config.Current.Ascent.AutoStage;
        return true;
    }

    private double _resumedAt = double.NegativeInfinity;

    public override bool Resumed()
    {
        Logic.Settings = Config.Current.Maneuver; Logic.PushMost = Game.MarsBase.MarsTrip.Get(Vehicle) != null ? 5 : 0;
        _current = Vehicle.FlightComputer.Burn;
        _resumedAt = KsaBridge.Now;
        return _current != null;
    }

    public override void OnDisengage()
    {
        Owner.Staging.Armed = false;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        FlightComputer fc = Vehicle.FlightComputer;
        BurnTarget? burn = fc.Burn;
        if (burn == null)
        {
            Status = "Node gone";
            return false;
        }
        if (burn != _current)
        {
            // the first moments after a load KSA may hand out the same node anew: the burn goes on
            bool same = s.Time - _resumedAt < 5 && _current != null && System.Math.Abs((burn.ImpulsiveInstant - _current.ImpulsiveInstant).Seconds()) < 1
                        && (KsaBridge.V(burn.DeltaVTargetCci) - KsaBridge.V(_current.DeltaVTargetCci)).Length < 1;
            _current = burn;
            if (!same) Logic.Reset();
        }

        Vec3 toGo = KsaBridge.V(burn.DeltaVToGoCci);
        Vec3 target = KsaBridge.V(burn.DeltaVTargetCci);
        double timeToNode = (burn.ImpulsiveInstant - Universe.GetElapsedTime()).Seconds();
        var cmd = Logic.Step(s, toGo, target, timeToNode);
        Control.Apply(cmd);
        Control.TranslationFlags = KsaBridge.TranslationFor(Vehicle, cmd.Translate);   // the RCS trim of the burn's tail
        Status = Logic.Status;

        if (Logic.State == ManeuverState.Done)
        {
            if (double.IsNaN(_doneAt))
            {
                _doneAt = s.Time;
                Log.Info($"'{Vehicle.Id}': maneuver complete, residual {toGo.Length:0.00} m/s");
                if (Logic.Settings.RemoveNodeWhenDone) RemoveCurrentNode();
            }
            if (ExecuteAll && fc.Burn != null && fc.Burn != _current)
            {
                _doneAt = double.NaN;
                Logic.Reset();
                _current = fc.Burn;
                return true;
            }
            return false;
        }
        return true;
    }

    public void WarpToNode()
    {
        BurnTarget? burn = Vehicle.FlightComputer.Burn;
        if (burn == null || !Owner.HasState) return;
        double lead = ManeuverLogic.BurnTime(KsaBridge.V(burn.DeltaVToGoCci).Length, Owner.LastState) * 0.5 + 30;
        UniverseTime end = burn.ImpulsiveInstant - lead;
        if (end > Universe.GetElapsedTime())
        {
            Universe.AutoWarpTo(end);
            Log.Info($"'{Vehicle.Id}': warping to {lead:0} s before the node");
        }
    }

    private void RemoveCurrentNode()
    {
        try
        {
            Burn? first = Vehicle.FlightComputer.BurnPlan.FindFirstExecutableBurn();
            if (first != null) Vehicle.FlightComputer.RemoveBurn(first);
            else Vehicle.FlightComputer.Burn = null;          // one put back after a load is in no plan of KSA's
        }
        catch (Exception ex)
        {
            Log.Error($"'{Vehicle.Id}': could not remove the executed node", ex);
        }
    }

    /// <summary>Adds a maneuver node at an absolute time with an inertial (CCI) delta-v.</summary>
    public static bool CreateNode(Vehicle vehicle, double timeSeconds, Vec3 dvCci, out string message)
    {
        try
        {
            PatchedConic patch = vehicle.Patch;
            var t = new UniverseTime(timeSeconds);
            StateVectors sv = patch.Orbit.GetStateVectorsAt(t);
            doubleQuat vlf2Cci = sv.GetVlf2ParentCci().OrIdentity();
            double3 dvVlf = KsaBridge.D(dvCci).Transform(vlf2Cci.Inverse());
            OrbitPointCce point = patch.Orbit.GetPointAt(t);
            Burn burn = Burn.Create(point, timeSeconds, dvVlf, patch, vehicle);
            vehicle.FlightComputer.AddBurn(burn);
            message = $"Node created: {dvCci.Length:0.0} m/s in {timeSeconds - KsaBridge.Now:0} s";
            Log.Info($"'{vehicle.Id}': {message}");
            return true;
        }
        catch (Exception ex)
        {
            message = "Node creation failed: " + ex.Message;
            Log.Error($"'{vehicle.Id}': node creation failed", ex);
            return false;
        }
    }

    public static void ClearNodes(Vehicle vehicle)
    {
        try
        {
            for (int i = 0; i < 64; i++)
            {
                Burn? b = vehicle.FlightComputer.BurnPlan.FindFirstExecutableBurn();
                if (b == null) break;
                vehicle.FlightComputer.RemoveBurn(b);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"'{vehicle.Id}': clearing nodes failed", ex);
        }
    }
}
