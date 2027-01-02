using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KittenJeb.Core.Guidance;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>Which module is flying the vehicle. Only one driver at a time; staging runs alongside.</summary>
internal enum DriverKind
{
    None,
    Attitude,
    Ascent,
    Maneuver,
    Rendezvous,
    Docking,
    Landing,
    HlsAscent,
    MarsAscent,
}

internal abstract class AutopilotModule
{
    protected AutopilotModule(VehicleAutopilot owner)
    {
        Owner = owner;
    }

    public VehicleAutopilot Owner { get; }
    protected Vehicle Vehicle => Owner.Vehicle;
    protected VehicleControl Control => Owner.Control;

    public abstract DriverKind Kind { get; }
    public string Status { get; protected set; } = "";

    /// <summary>Called when the module becomes the driver. Return false to refuse.</summary>
    public virtual bool OnEngage(in VehicleState s) => true;

    public virtual void OnDisengage() { }

    /// <summary>Put back as it was when the game was saved, flying (OrderMemo); what a saved game cannot carry is looked up here. False: it cannot go on like that, it begins anew.</summary>
    public virtual bool Resumed() => true;

    /// <summary>One physics tick while driving. Return false to hand the vehicle back.</summary>
    public abstract bool Tick(in VehicleState s, double dt);

    /// <summary>Engine state to leave behind when this module stops driving.</summary>
    public virtual bool CutEngineOnRelease => true;

    /// <summary>Restore the pilot's previous attitude mode on release (false = leave a rate hold).</summary>
    public virtual bool RestoreAttitudeOnRelease => true;
}

/// <summary>All autopilot state of one vehicle.</summary>
internal sealed class VehicleAutopilot
{
    public Vehicle Vehicle { get; }
    public VehicleControl Control { get; }

    public AttitudeModule Attitude { get; }
    public AscentModule Ascent { get; }
    public ManeuverModule Maneuver { get; }
    public RendezvousModule Rendezvous { get; }
    public DockingModule Docking { get; }
    public LandingModule Landing { get; }
    public HlsAscentModule HlsAscent { get; }
    public MarsAscentModule MarsAscent { get; }
    public StagingModule Staging { get; }

    public AutopilotModule? Driver { get; private set; }
    public DriverKind DriverKind => Driver?.Kind ?? DriverKind.None;

    public VehicleState LastState;
    public bool HasState;
    private double _lastTick = double.NaN;
    private int _failures;

    public VehicleAutopilot(Vehicle vehicle)
    {
        Vehicle = vehicle;
        Control = new VehicleControl(vehicle);
        Attitude = new AttitudeModule(this);
        Ascent = new AscentModule(this);
        Maneuver = new ManeuverModule(this);
        Rendezvous = new RendezvousModule(this);
        Docking = new DockingModule(this);
        Landing = new LandingModule(this);
        HlsAscent = new HlsAscentModule(this);
        MarsAscent = new MarsAscentModule(this);
        Staging = new StagingModule(this);
    }

    public AutopilotModule ModuleFor(DriverKind kind) => kind switch
    {
        DriverKind.Attitude => Attitude,
        DriverKind.Ascent => Ascent,
        DriverKind.Maneuver => Maneuver,
        DriverKind.Rendezvous => Rendezvous,
        DriverKind.Docking => Docking,
        DriverKind.Landing => Landing,
        DriverKind.HlsAscent => HlsAscent,
        DriverKind.MarsAscent => MarsAscent,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public bool Engage(DriverKind kind)
    {
        if (!VehicleControl.EngineControlAvailable)
        {
            Log.Warn("engine control unavailable in this KSA version: autopilot refused");
            return false;
        }
        var module = ModuleFor(kind);
        if (Driver != null && Driver != module) Disengage("switching to " + kind);
        var s = KsaBridge.Capture(Vehicle);
        LastState = s;
        HasState = true;
        if (!module.OnEngage(s))
        {
            Log.Info($"'{Vehicle.Id}': {kind} refused to engage: {module.Status}");
            return false;
        }
        Driver = module;
        Game.WarpPilot.Reset();                        // a new phase starts with the automatic's warp; the pilot's keys from now on win over it
        _failures = 0;
        Autopilots.MarkActive(this);
        Log.Info($"'{Vehicle.Id}': {kind} engaged");
        return true;
    }

    /// <summary>The module that flew this vehicle when the game was saved flies on, with all it had in its head.</summary>
    public bool Resume(DriverKind kind, System.Text.Json.JsonElement memo)
    {
        if (!VehicleControl.EngineControlAvailable) return false;
        var module = ModuleFor(kind);
        LastState = KsaBridge.Capture(Vehicle);
        HasState = true;
        int n = DeepMemo.Give(module, memo);
        if (!module.Resumed()) { Log.Info($"'{Vehicle.Id}': {kind} begins anew after the load"); return Engage(kind); }
        Driver = module;
        _failures = 0;
        _lastTick = LastState.Time;
        Autopilots.MarkActive(this);
        Log.Info($"'{Vehicle.Id}': {kind} goes on where it was ({n} things kept){(module.Status.Length > 0 ? ": " + module.Status : "")}");
        return true;
    }

    public void Disengage(string reason)
    {
        if (Driver == null) return;
        var d = Driver;
        Driver = null;
        try { d.OnDisengage(); }
        catch (Exception ex) { Log.Error($"'{Vehicle.Id}': {d.Kind} disengage failed", ex); }
        Control.Release(d.CutEngineOnRelease, d.RestoreAttitudeOnRelease);
        Log.Info($"'{Vehicle.Id}': {d.Kind} disengaged ({reason})");
    }

    /// <summary>Called before every physics step of this vehicle.</summary>
    public void Tick()
    {
        if (!double.IsNaN(Landing.PendingEngageAt) && Driver == null && KsaBridge.Now >= Landing.PendingEngageAt)
        {
            Landing.PendingEngageAt = double.NaN;
            Log.Info($"'{Vehicle.Id}': booster recovery: starting LAND");
            Engage(DriverKind.Landing);
        }
        if (Driver == null && !Staging.Armed) return;
        try
        {
            var s = KsaBridge.Capture(Vehicle);
            double dt = double.IsFinite(_lastTick) ? System.Math.Max(s.Time - _lastTick, 0) : 0;
            _lastTick = s.Time;
            LastState = s;
            HasState = true;
            if (dt <= 0 && Driver != null) return; // paused / same step

            if (Driver != null && !Driver.Tick(s, dt))
            {
                Disengage("finished");
            }
            if (Staging.Armed) Staging.Tick(s, dt);
            _failures = 0;
        }
        catch (Exception ex)
        {
            _failures++;
            Log.Error($"'{Vehicle.Id}': autopilot tick failed ({_failures})", ex);
            if (_failures >= 5) Disengage("repeated errors");
        }
    }

    public bool Busy => Driver != null || !double.IsNaN(Landing.PendingEngageAt);
}

/// <summary>Registry of per-vehicle autopilots.</summary>
internal static class Autopilots
{
    private static readonly ConditionalWeakTable<Vehicle, VehicleAutopilot> Table = new();
    private static readonly List<WeakReference<VehicleAutopilot>> Active = new();

    public static VehicleAutopilot For(Vehicle v) => Table.GetValue(v, veh => new VehicleAutopilot(veh));

    public static bool TryGet(Vehicle v, out VehicleAutopilot? ap) => Table.TryGetValue(v, out ap);

    public static void MarkActive(VehicleAutopilot ap)
    {
        foreach (var w in Active)
        {
            if (w.TryGetTarget(out var x) && x == ap) return;
        }
        Active.Add(new WeakReference<VehicleAutopilot>(ap));
    }

    /// <summary>Autopilots currently driving a vehicle (for the UI list).</summary>
    public static List<VehicleAutopilot> Driving()
    {
        var list = new List<VehicleAutopilot>();
        for (int i = Active.Count - 1; i >= 0; i--)
        {
            if (!Active[i].TryGetTarget(out var ap) || ap.Vehicle.IsDisposed)
            {
                Active.RemoveAt(i);
                continue;
            }
            if (ap.Busy || ap.Staging.Armed) list.Add(ap);
        }
        return list;
    }

    public static void OnVehicleDisposed(Vehicle v)
    {
        if (Table.TryGetValue(v, out var ap))
        {
            if (ap.Busy) Log.Info($"'{v.Id}': vehicle destroyed while {ap.DriverKind} was flying it");
            ap.Landing.CloseTelemetry();
            Table.Remove(v);
        }
    }

    public static void ReleaseAll(string reason)
    {
        foreach (var w in Active)
        {
            if (w.TryGetTarget(out var ap) && !ap.Vehicle.IsDisposed)
            {
                try { ap.Disengage(reason); ap.Staging.Armed = false; } catch { }
            }
        }
        Active.Clear();
    }
}
