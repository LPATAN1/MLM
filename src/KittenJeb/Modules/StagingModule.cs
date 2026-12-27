using KittenJeb.Core.Guidance;
using KittenJeb.Game;
using KittenJeb.Util;

namespace KittenJeb.Modules;

/// <summary>
/// Automatic staging: stages when every active engine has run dry (flame-out), when the engine is commanded
/// on but nothing is lit yet (first ignition), and optionally drops spent boosters while the core still burns.
/// Runs alongside the driver module; never while landing (a booster must keep its own stage).
/// </summary>
internal sealed class StagingModule
{
    private readonly VehicleAutopilot _owner;
    private double _pendingSince = double.NaN;
    private double _lastStage = double.NegativeInfinity;
    private double _lastCheck = double.NegativeInfinity;
    private double _hotStagedAt = double.NaN;

    /// <summary>Hot staging happened on the stack this vehicle came from at 't' (game s): its engine-only sequence (the
    /// ship's vacuum Raptors) goes after VacuumLightDelay. The ship is the NEW vehicle at the split, with a fresh staging
    /// module: it climbed on its 3 sea-level Raptors only (8.9 of 18.1 MN, empty in orbit, 10-20 test).</summary>
    public void HotStagedAt(double t) => _hotStagedAt = t;

    public double LastHotStaging => _hotStagedAt;
    private double _hotThrottleDownAt = double.NaN;

    /// <summary>Throttle ceiling the ascent applies while hot staging (NaN: none).</summary>
    public double ThrottleOverride { get; private set; } = double.NaN;

    public StagingModule(VehicleAutopilot owner)
    {
        _owner = owner;
    }

    public bool Armed { get; set; }

    /// <summary>Seconds a staging condition must persist before firing.</summary>
    public double Delay { get; set; } = 0.5;

    /// <summary>Minimum seconds between two stagings.</summary>
    public double Cooldown { get; set; } = 1.0;

    public bool DropSpentBoosters { get; set; } = true;

    /// <summary>Never stage into this sequence number or later (-1 = no limit).</summary>
    public int StopBeforeSequence { get; set; } = -1;

    public string Status { get; private set; } = "";

    public void Tick(in VehicleState s, double dt)
    {
        if (_owner.DriverKind == DriverKind.Landing) return;
        if (s.Time - _lastCheck < 0.1) return;
        _lastCheck = s.Time;

        var vehicle = _owner.Vehicle;

        // after hot staging the ship lights all its engines (V3: sea-level + vacuum Raptors): a following sequence that
        // only holds engines goes too. Checked before the "no more stages" / hold returns below: behind them it never ran
        // on any flight, not even its warning (10-22 06:00: the pilot lit the RVacs by hand 6 s after the separation)
        if (!double.IsNaN(_hotStagedAt) && s.Time - _hotStagedAt > Config.Current.Starship.VacuumLightDelay)
        {
            _hotStagedAt = double.NaN;
            var (ex2, eng2, num2) = KsaBridge.NextSequence(vehicle);
            bool dec2 = ex2 && KsaBridge.NextSequenceHasDecoupler(vehicle);
            if (ex2 && eng2 && !dec2)
            {
                Log.Info($"'{vehicle.Id}': ship engines after hot staging -> sequence {num2}");
                VehicleControl.ActivateNextStage(vehicle);
                _lastStage = s.Time;
                return;
            }
            // no engine-only sequence next: the vacuum engines are switched on directly
            int lit = KsaBridge.SetVacuumEngines(vehicle, true);
            Log.Warn($"'{vehicle.Id}': after hot staging next sequence {(ex2 ? num2.ToString() : "none")} (engines {eng2}, decoupler {dec2}): {lit} vacuum engine(s) lit directly");
        }

        // the HLS alone has nothing to stage: its engines are all in one sequence, so "ignition" (the pilot safed them all
        // during a burn) lit all 6 and the ring (11-03 09:02: TLI on 18 MN at Isp 466, the pilot's keys "se bugean")
        if (StarshipControl.IsHls(vehicle) && !StarshipControl.IsBooster(vehicle)) return;

        var (exists, nextHasEngines, number) = KsaBridge.NextSequence(vehicle);
        if (!exists)
        {
            Status = "No more stages";
            _pendingSince = double.NaN;
            return;
        }
        if (StopBeforeSequence >= 0 && number >= StopBeforeSequence)
        {
            Status = $"Holding before sequence {number}";
            return;
        }
        var (active, dry) = KsaBridge.EngineStatus(vehicle);
        bool engineWanted = VehicleControl.EngineOn(vehicle);
        string? reason = null;
        // Starship: hot staging with the booster's reserve for its boostback and landing (not at flame-out)
        var ss = Config.Current.Starship;
        if (ss.HotStaging && active > 0 && StarshipControl.IsBooster(vehicle) && StarshipControl.IsShipStage(vehicle))
        {
            double f = StarshipControl.BoosterPropellantFraction(vehicle);
            if (!double.IsNaN(f) && f <= ss.BoosterStagingReserve)
            {
                if (double.IsNaN(_hotThrottleDownAt) && s.Time - _lastStage >= Cooldown)
                {
                    // 1) the booster drops to its centre 3 at low power
                    var (keep, at) = EngineModes.Parting(ss.HotStagingThrottle);          // 5 of them, as the real one (user 12-27)
                    int n = EngineModes.Set(vehicle, keep);
                    _hotThrottleDownAt = s.Time;
                    ThrottleOverride = at;
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"'{vehicle.Id}': HOT STAGING at {f * 100:0}% booster propellant: {EngineModes.Name(keep)} at {at * 100:0}% ({n} controllers switched)"));
                }
                else if (!double.IsNaN(_hotThrottleDownAt) && s.Time - _hotThrottleDownAt >= ss.HotStagingLead)
                {
                    // 2) the ship lights its sea-level Raptors on the hot-staging ring and separates; full throttle for it,
                    // the booster keeps its centre 3 at low power
                    Log.Info($"'{vehicle.Id}': hot staging - ship ignition and separation -> sequence {number}");
                    ThrottleOverride = double.NaN;
                    // the upper stage's sea-level engines light whatever sequence the VAB left them in (an HLS stack had them
                    // all in the booster's): UpperStageGuard held them off until now
                    int litSl = Game.UpperStageGuard.LightSeaLevel(vehicle);
                    if (litSl > 0) Log.Info($"'{vehicle.Id}': hot staging - {litSl} upper-stage sea-level engine controller(s) lit directly");
                    VehicleControl.ActivateNextStage(vehicle);
                    _hotThrottleDownAt = double.NaN;
                    _lastStage = s.Time;
                    _pendingSince = double.NaN;
                    _hotStagedAt = s.Time;
                    Status = "Hot staging";
                }
                return;
            }
            Status = double.IsNaN(f) ? Status : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Hot staging at {ss.BoosterStagingReserve * 100:0}% booster propellant (now {f * 100:0}%)");
            if (!(active > 0 && dry == active)) return;
        }
        if (active > 0 && dry == active) reason = "flame-out";
        else if (active == 0 && engineWanted && nextHasEngines) reason = "ignition";
        else if (DropSpentBoosters && dry > 0 && dry < active && !nextHasEngines) reason = "spent boosters";

        if (reason == null)
        {
            _pendingSince = double.NaN;
            Status = $"Armed: {active} engine(s) burning, next sequence {number}";
            return;
        }

        if (double.IsNaN(_pendingSince)) _pendingSince = s.Time;
        if (s.Time - _pendingSince < Delay || s.Time - _lastStage < Cooldown)
        {
            Status = $"Staging soon ({reason})";
            return;
        }

        Log.Info($"'{vehicle.Id}': auto-stage ({reason}) -> sequence {number}");
        VehicleControl.ActivateNextStage(vehicle);
        _lastStage = s.Time;
        _pendingSince = double.NaN;
        Status = $"Staged ({reason})";
    }
}
