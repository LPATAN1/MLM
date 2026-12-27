using System.Globalization;
using KittenJeb.Core.Guidance;
using KittenJeb.Game;
using KittenJeb.Util;

namespace KittenJeb.Modules;

/// <summary>Ascent autopilot: launch, gravity turn, max-Q, staging, circularisation.</summary>
internal sealed class AscentModule : AutopilotModule
{
    public AscentModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.Ascent;

    public AscentGuidance Guidance { get; } = new(Config.Current.Ascent);

    /// <summary>After reaching orbit, arm booster recovery etc. Tracked for the UI.</summary>
    public bool Finished { get; private set; }

    private Telemetry? _telemetry;

    public override bool OnEngage(in VehicleState s)
    {
        // the HLS's solar arrays hang down past the engines: no liftoff until they are stowed (user 10-26)
        if (StarshipControl.IsHls(Vehicle) && !HlsElevator.Stowed(Vehicle))
        {
            Log.Warn($"'{Vehicle.Id}': ASCENT refused - stow the HLS elevator first ({HlsElevator.Status(Vehicle)})");
            return false;
        }
        if (!HlsSolar.Stowed(Vehicle))
        {
            HlsSolar.Retract(Vehicle, "ascent requested");
            Log.Warn($"'{Vehicle.Id}': ASCENT refused - the solar arrays are still out (retracting); engage again once stowed");
            return false;
        }
        Guidance.Settings = Config.Current.Ascent;
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Guidance.Start(s, planet);
        Finished = false;
        Owner.Staging.Armed = Guidance.Settings.AutoStage;
        // only on the ground: ASCENT is engaged again on the ship at the staging (and by the pilot in flight), and that
        // recorded the point under it 13-16 km out to sea as its "launch site" - the ship came home to it, far from the
        // tower, and no catch (10-18 flight)
        if (s.Contact || KsaBridge.OnGround(Vehicle))
        {
            LaunchSites.Record(Vehicle);
            // launched straight from ASCENT (no pad countdown): T-0 is now
            if (PadLaunch.LastLaunch is not { } ll || System.Math.Abs(ll.T0 - KsaBridge.Now) > 60) PadLaunch.RecordLaunch(Vehicle, KsaBridge.Now);
        }

        // First ignition: nothing burning yet on the pad -> stage the first sequence (engines/clamps).
        var (active, _) = KsaBridge.EngineStatus(Vehicle);
        if (s.Contact)
        {
            RetankOnPad();
            LogPlan();
        }
        _starship = StarshipControl.IsBooster(Vehicle) && StarshipControl.IsShipStage(Vehicle);
        if (active == 0 && s.Contact)
        {
            Log.Info($"'{Vehicle.Id}': launch - activating first stage");
            VehicleControl.ActivateNextStage(Vehicle);
            foreach (KSA.Part pp in Vehicle.Parts.Parts)
                if (pp.Template.Id.StartsWith("KJGSE_PAD", System.StringComparison.Ordinal) && !Game.PadLaunch.NoWater) Game.PadEffects.OnLiftoff(pp);
            if (_starship && !Config.Current.Starship.StaggeredStart && EngineModes.Read(Vehicle).Middle > 0)
                EngineModes.Set(Vehicle, ClusterSet.All33);        // the inner ring of vehicles saved before it existed has no stage
            else if (_starship && Config.Current.Starship.StaggeredStart && EngineModes.Read(Vehicle).Middle > 0)
            {
                EngineModes.Set(Vehicle, ClusterSet.Center3);
                _startupAt = s.Time;
                Log.Info($"'{Vehicle.Id}': Super Heavy start-up: centre 3, inner ring, outer ring, release");
            }
        }
        _telemetry = new Telemetry($"ascent_{Vehicle.Id}", "t,phase,alt,speed,ap,pe,pitch,aoa,q,throttle,mass,status");
        Drain();
        return true;
    }

    public override bool Resumed()
    {
        Guidance.Settings = Config.Current.Ascent;
        _telemetry = new Telemetry($"ascent_{Vehicle.Id}", "t,phase,alt,speed,ap,pe,pitch,aoa,q,throttle,mass,status");
        return true;
    }

    public override void OnDisengage()
    {
        if (Guidance.IsActive) Guidance.Abort(KsaBridge.Now);
        Drain();
        _telemetry?.Dispose();
        _telemetry = null;
    }

    // first-stage reserve (Falcon 9 style MECO) and upper-stage ignition
    private int _boosterSequence = int.MinValue;
    private double _boosterProp0;
    private double _mecoAt = double.NaN;
    private double _noThrustSince = double.NaN;
    public bool MecoDone { get; private set; }

    private bool _starship;
    private double _startupAt = double.NaN;
    private int _startupStep;

    /// <summary>Super Heavy start-up on the pad: centre, +0.6 s inner ring, +1.2 s outer ring, released (next sequence,
    /// the pad / launch mount) after the hold once every engine burns.</summary>
    private void StartupSequence(in VehicleState s)
    {
        if (double.IsNaN(_startupAt)) return;
        double t = s.Time - _startupAt;
        double hold = System.Math.Max(Config.Current.Starship.StartupHoldSeconds, 1.5);
        if (_startupStep == 0 && t >= 0.6) { EngineModes.Set(Vehicle, ClusterSet.Inner13); _startupStep = 1; }
        if (_startupStep == 1 && t >= 1.2) { EngineModes.Set(Vehicle, ClusterSet.All33); _startupStep = 2; }
        if (_startupStep == 2 && t >= hold)
        {
            _startupStep = 3;
            _startupAt = double.NaN;
            var (exists, hasEngines, number) = KsaBridge.NextSequence(Vehicle);
            // never on a Starship stack: the pad releases it (PADB clamps + mount decoupler). An HLS stack whose engines
            // all sit in sequence 1 has the hot-staging decoupler alone in the next one - it fired on the pad (user 10-24)
            if (exists && !hasEngines && s.Contact && !_starship)
            {
                Log.Info($"'{Vehicle.Id}': all engines running - release (sequence {number})");
                VehicleControl.ActivateNextStage(Vehicle);
            }
        }
    }

    private readonly EngineRisk.Ascent _risk = new();

    public override bool Tick(in VehicleState s, double dt)
    {
        _risk.Tick(Vehicle, s.Contact, s.Time);
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        var cmd = Guidance.Step(s, planet);
        StartupSequence(s);
        if (!_starship) HandleBoosterReserve(s, ref cmd);
        double cap = Owner.Staging.ThrottleOverride;
        if (!double.IsNaN(cap) && cmd.EngineOn) cmd = cmd with { Throttle = System.Math.Min(cmd.Throttle, cap) };
        LogPlanResult();
        IgniteAfterSeparation(s, cmd);
        Control.Apply(cmd);
        LimitWarp(s, cmd, planet);
        Status = Guidance.Diag.Status ?? "";
        Drain();

        if (_telemetry != null && _telemetry.Due(s.Time))
        {
            var d = Guidance.Diag;
            _telemetry.Write(s.Time, string.Format(CultureInfo.InvariantCulture,
                "{0:0.00},{1},{2:0},{3:0.0},{4:0},{5:0},{6:0.0},{7:0.0},{8:0},{9:0.000},{10:0},\"{11}\"",
                s.Time, Guidance.Phase, s.Position.Length - planet.Radius, s.Velocity.Length, d.Apoapsis, d.Periapsis,
                d.PitchCommand, d.AoA, d.DynamicPressure, cmd.EngineOn ? cmd.Throttle : 0, s.Mass, d.Status));
        }

        if (Guidance.Phase == AscentPhase.Done)
        {
            if (!Finished) RendezvousLaunch.LearnFromAscent(Vehicle);
            Finished = true;
            Owner.Staging.Armed = false;
            return false;
        }
        return Guidance.Phase != AscentPhase.Aborted;
    }

    /// <summary>A warp jumps the ~20 s circularisation window at the apoapsis (the ship then fell back and burnt up):
    /// time warp stops in the last minute before the circularisation and during it. The climb itself may be warped
    /// (stopping it at every burn blocked warp for the whole ascent).</summary>
    private void LimitWarp(in VehicleState s, in GuidanceCommand cmd, KittenJeb.Core.Physics.PlanetModel planet)
    {
        if (!Config.Current.LimitWarpInFlight) return;
        try
        {
            double speed = KSA.Universe.SimulationSpeed;
            if (speed <= 1.0001) return;
            double tAp = Guidance.Diag.TimeToApoapsis;
            bool burning = Guidance.Phase == AscentPhase.Circularize && (cmd.EngineOn && cmd.Throttle > 0 || s.EngineThrusting);
            bool circSoon = Guidance.Phase is AscentPhase.Coast or AscentPhase.Circularize
                            && (!double.IsFinite(tAp) || tAp < 60 || tAp > 0.5 * Guidance.Diag.Period);
            // In the air KSA integrates the physics in steps as long as the warp: the 23:03 ascent (x600 through the
            // atmosphere) lost its 224 km apoapsis and made a 178 x 158 km orbit. x4 with real air, x50 in its thin top.
            double alt = s.Position.Length - planet.Radius;
            double q = Guidance.Diag.DynamicPressure;
            double airCap = planet.HasAtmosphere && alt < planet.AtmosphereHeight
                ? (q > 1 ? Config.Current.MaxWarpInAir : Config.Current.MaxWarpThinAir) : double.PositiveInfinity;
            if (!burning && !circSoon)
            {
                if (speed <= airCap + 0.01) return;
                if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
                KSA.Universe.SetNearestSimulationSpeed(airCap);
                if (KSA.Universe.SimulationSpeed > airCap + 0.01) KSA.Universe.SetNearestSimulationSpeed(1.0);
                Log.Info($"'{Vehicle.Id}': time warp x{speed:0} -> x{KSA.Universe.SimulationSpeed:0} in the air ({alt / 1000:0} km, q {q:0.#} Pa)");
                return;
            }
            if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
            KSA.Universe.SetNearestSimulationSpeed(1.0);
            Log.Info($"'{Vehicle.Id}': time warp x{speed:0} stopped ({Guidance.Phase}, apoapsis in {tAp:0} s)");
        }
        catch (System.Exception ex)
        {
            Log.Debug($"warp limit: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the configured share of the first stage's propellant for its landing: engines off (MECO) when only
    /// that is left, one second of coast, then the next sequence (separation). The upper stage carries on (see
    /// Separation) and the booster is released with its reserve.
    /// </summary>
    private void HandleBoosterReserve(in VehicleState s, ref GuidanceCommand cmd)
    {
        double reserve = Guidance.Settings.BoosterReserve;
        if (!(reserve > 0) || MecoDone) return;
        int seq;
        try { seq = Vehicle.Parts.SequenceList.ActiveSequence; } catch { return; }
        if (_boosterSequence == int.MinValue)
        {
            if (!s.EngineThrusting || !(s.PropellantMass > 0)) return;
            _boosterSequence = seq;
            _boosterProp0 = s.PropellantMass;
            Log.Info($"'{Vehicle.Id}': first stage {_boosterProp0 / 1000:0.0} t of propellant, MECO at {reserve * 100:0}% ({reserve * _boosterProp0 / 1000:0.0} t kept for landing)");
            return;
        }
        if (seq != _boosterSequence) { MecoDone = true; return; }   // staged some other way
        if (double.IsNaN(_mecoAt))
        {
            if (s.PropellantMass > reserve * _boosterProp0) return;
            _mecoAt = s.Time;
            Log.Info($"'{Vehicle.Id}': MECO with {s.PropellantMass / 1000:0.0} t left in the first stage");
        }
        cmd = cmd with { EngineOn = false, Throttle = 0 };
        if (s.Time - _mecoAt >= 1.0)
        {
            MecoDone = true;
            Log.Info($"'{Vehicle.Id}': stage separation after MECO");
            VehicleControl.ActivateNextStage(Vehicle);
        }
    }

    /// <summary>After a separation the upper stage lights its engines (next sequence) if nothing burns within 2 s.</summary>
    private void IgniteAfterSeparation(in VehicleState s, in GuidanceCommand cmd)
    {
        if (!(cmd.EngineOn && cmd.Throttle > 0) || s.Contact || !double.IsNaN(_mecoAt) && !MecoDone)
        {
            _noThrustSince = double.NaN;
            return;
        }
        var (active, _) = KsaBridge.EngineStatus(Vehicle);
        if (active > 0 || Guidance.Phase is not (AscentPhase.GravityTurn or AscentPhase.Insertion or AscentPhase.Circularize))
        {
            _noThrustSince = double.NaN;
            return;
        }
        if (double.IsNaN(_noThrustSince)) _noThrustSince = s.Time;
        if (s.Time - _noThrustSince < 2.0) return;
        var (exists, hasEngines, number) = KsaBridge.NextSequence(Vehicle);
        _noThrustSince = double.NaN;
        if (!exists || !hasEngines) return;
        Log.Info($"'{Vehicle.Id}': upper stage ignition (sequence {number})");
        VehicleControl.ActivateNextStage(Vehicle);
    }

    /// <summary>
    /// On the pad: tanks that are not manually assigned get the mixture of the engines that feed from them, full -
    /// what the VAB does when an engine is attached (saved vehicles keep the mixture of the day they were built,
    /// e.g. a methalox ratio the engines no longer burn, which strands propellant).
    /// </summary>
    private void RetankOnPad()
    {
        try
        {
            KSA.PartTree tree = Vehicle.Parts;
            HarmonyLib.AccessTools.Method(typeof(KSA.PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
            var getCandidates = HarmonyLib.AccessTools.Method(typeof(KSA.PartTree), "GetCandidateMixes");
            if (getCandidates == null) return;
            var list = new System.Collections.Generic.List<KSA.TankMixCandidate>();
            int fixedTanks = 0;
            foreach (KSA.Tank tank in tree.Modules.Get<KSA.Tank>())
            {
                if (tank.IsManuallyAssigned || tank.AssignedMix == null) continue;
                getCandidates.Invoke(tree, new object[] { tank, list });
                KSA.ReactantMix? best = null;
                int dist = int.MaxValue;
                float flow = float.MinValue;
                foreach (var c in list)
                {
                    if (c.MinDistance < dist || (c.MinDistance == dist && c.TotalFlow > flow)) { best = c.Mix; dist = c.MinDistance; flow = c.TotalFlow; }
                }
                // only correct the RATIO of the propellant already there; never switch a tank to another propellant
                if (best == null || !best.SharesReactantSet(tank.AssignedMix)) continue;   // Assign() itself skips a tank that already holds this exact ratio
                if (tank.Assign(best, isManual: false)) fixedTanks++;
            }
            if (fixedTanks > 0)
            {
                HarmonyLib.AccessTools.Method(typeof(KSA.PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
                tree.RecomputeAllDerivedData();
            }
            Log.Info($"'{Vehicle.Id}': pad tanking check - {(fixedTanks > 0 ? $"{fixedTanks} tank(s) re-filled with their engines' mixture ratio" : "all tanks match their engines")}");
        }
        catch (System.Exception ex)
        {
            Log.Warn($"'{Vehicle.Id}': pad tanking check failed: {ex.Message}");
        }
    }

    /// <summary>Stage table (what the planner uses) into the log, so a flight can be checked afterwards.</summary>
    private void LogPlan()
    {
        try
        {
            var stages = AscentPlan.BuildStages(Vehicle);
            double g = KsaBridge.Planet(Vehicle.Orbit.Parent).Gravity(KsaBridge.V(Vehicle.Orbit.StateVectors.PositionCci)).Length;
            int i = 0;
            foreach (var st in stages)
            {
                i++;
                double twr = st.WetMass > 0 ? (i == 1 ? st.ThrustSeaLevel : st.ThrustVacuum) / (st.WetMass * g) : 0;
                double burn = st.MassFlow > 0 ? st.BurnMass / st.MassFlow : 0;
                Log.Info($"'{Vehicle.Id}' plan stage {i}: {st.WetMass / 1000:0.0} t, propellant {st.BurnMass / 1000:0.0} t, thrust {st.ThrustSeaLevel / 1000:0}/{st.ThrustVacuum / 1000:0} kN, flow {st.MassFlow / 1000:0.00} t/s, full-throttle burn {burn:0} s, TWR {twr:0.00}, dv {st.DeltaVVacuum:0} m/s, drag area {st.DragArea:0} m2");
            }
            AscentPlan.Start(Vehicle, false);
            // engines that cannot reach any tank holding their propellant (KSA plumbing) never ignite
            var moles = Vehicle.Parts.Moles.States;
            var dry = new System.Collections.Generic.Dictionary<string, int>();
            int total = 0;
            foreach (KSA.Rocket rk in Vehicle.Parts.Modules.Get<KSA.Rocket>())
            foreach (KSA.RocketCore rcore in rk.Cores)
            {
                if (rcore is not KSA.Combustor c) continue;
                total++;
                var rm = c.ResourceManager;
                if (rm != null && rm.ResourceAvailable(moles)) continue;
                string id = c.Parent.FullPart.Template.Id;
                dry[id] = dry.TryGetValue(id, out int n) ? n + 1 : 1;
            }
            foreach (var kv in dry)
                Log.Warn($"'{Vehicle.Id}': {kv.Value} x {kv.Key} cannot reach any tank with its propellant (it will not ignite): mount it on the tank stack or add a fuel line");
            if (dry.Count == 0) Log.Info($"'{Vehicle.Id}': all {total} engine chambers reach their propellant");
        }
        catch (System.Exception ex)
        {
            Log.Warn($"'{Vehicle.Id}': plan log failed: {ex.Message}");
        }
    }

    private bool _planLogged;

    private void LogPlanResult()
    {
        var job = AscentPlan.Current;
        if (_planLogged || job == null || job.Vehicle != Vehicle || !job.Done) return;
        _planLogged = true;
        if (job.Result != null) Log.Info($"'{Vehicle.Id}' plan: {job.Result.Summary()}");
        foreach (var (prof, r) in job.Profiles) Log.Info($"'{Vehicle.Id}' plan {prof}: {r.Summary()}");
        if (!string.IsNullOrEmpty(job.Error)) Log.Warn($"'{Vehicle.Id}' plan error: {job.Error}");
    }

    private void Drain()
    {
        foreach (var e in Guidance.Events.Drain()) Log.Info($"'{Vehicle.Id}' ascent {e}");
    }
}
