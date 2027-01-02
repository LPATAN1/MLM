using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Propellant vent of a Starship ship, as the real one: before the deorbit (LAND engaged in orbit) the propellant above
/// the return reserve that the proven catches flew with (ShipVentTargetT) goes out through two opposite RCS nozzles of
/// the ship, CH4 + LOX in the mixture those jets burn (RocketCore.ConsumePropellant, the engines' own path), no thrust:
/// a light payload (10 Starlinks) still starts the return exactly as the catches that worked. The vapour is drawn by
/// KSA's volumetric exhaust renderer like HallPlume (template KJ_VentVapor: a white cloud lit by the Sun).
/// The tank writes go in inside KSA's physics step, where KSA itself moves propellant between tanks (postfix on
/// Tank.UpdateTransfers: the step's NEW mole states, ValuesUpdated so the mass is recomputed). Written from
/// Vehicle.PrepareWorker (10-08 flight) they were overwritten by the step: "asked 1935 kg, the tanks lost 0 kg".
/// KSA recomputes a vehicle's mass only when its engines burn (or its parts change): while venting, PrepareWorker asks
/// for it (Props.RecomputeMassProperties, as KSA after a part change) - without that the tanks emptied but the mass, and
/// the check below, stood still (10-08: "writes not taken"). On rails (time warp: no physics step) the vent goes on from
/// the main thread on the tanks' current states. A check every 2 s stops the vent and says so if the tanks do not
/// really empty.
/// After a catch (user 12-27: "si no se quedan con el combustible encima"): whatever is left in a booster or a ship at rest in the arms, or already on the ground crew's hands, goes out the same way,
/// all of it, by itself (AfterCatch, Empty). Its centre of mass moves meanwhile and the hull must not: Tower's pin and Settle here take that out.
/// </summary>
internal static class Vent
{
    public const string TemplateId = "KJ_VentVapor";

    // cold, pressurised CH4/O2 vapour as the renderer sees it: it puffs out wide in vacuum
    private const float Gamma = 1.3f, GasR = 330f;
    private const float ExitRadius = 0.15f, AreaRatio = 2f;
    private const float ChamberP = 400_000f, ChamberT = 200f, ExitP = 120_000f, ExitT = 150f, ExitSpeed = 300f;

    private sealed class Job
    {
        public double TargetKg, BudgetKg, RateKgS, Started, CheckAt, PropAtCheck, VentedAtCheck;
        /// <summary>Written by the physics worker (Tank.UpdateTransfers postfix).</summary>
        public double Vented, RailsLast = double.NaN;
        /// <summary>Wall tick (ms) of the physics worker's last vent write. KSA 5707 steps a Freefall vehicle's modules
        /// in its bubble even while IsOnRails() says true (PhysicsBubble Freefall branch -> UpdateModules), and commits
        /// the step's mole states over the tanks at the end of the frame: a main-thread write in the same frame was
        /// lost but counted - exactly half of what was asked came out and the check stopped the vent (11-14).</summary>
        public long WorkerTick;
        /// <summary>kg vented by each path, for the log.</summary>
        public double WorkerKg, RailsKg;
        public Vehicle Vehicle = null!;
        public Combustor[] Cores = Array.Empty<Combustor>();
        /// <summary>The ship's main tanks the propellant is taken from (the RCS nozzles only show where it goes: through
        /// two RCS cores only one of them really drew, 10-08: 'asked 4002 kg, the tanks lost 2001 kg').</summary>
        public Tank[] Tanks = Array.Empty<Tank>();
        public RocketNozzle[] Nozzles = Array.Empty<RocketNozzle>();
        public bool Done;
        /// <summary>All that is left, after a catch; stopped by the pilot: not begun again by itself.</summary>
        public bool Empty, Refused;
        /// <summary>Where its hull stands while nothing holds it but its rails; and where it was as this began, for the log.</summary>
        public bool Placed;
        public double3 At, From, FromCom;
        public doubleQuat Turn;
        public string Key = "";
        public string Status = "";
        public VolumetricExhaustInstance[]? Fx;
        public bool FxOn;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Job> Jobs = new();
    /// <summary>Jobs still venting, for the physics worker (replaced, never changed in place).</summary>
    private static volatile Job[] _running = Array.Empty<Job>();

    private static void SetRunning(Job job, bool on)
    {
        lock (Jobs)
        {
            var list = new List<Job>(_running);
            list.RemoveAll(x => ReferenceEquals(x.Vehicle, job.Vehicle));
            if (on) list.Add(job);
            _running = list.ToArray();
        }
    }
    private static AccessTools.FieldRef<VolumetricExhaustRenderer, ExhaustHierarchy>? _hierarchy;
    private static VolumetricExhaustTemplate? _template;
    private static bool _fxFailed, _missingLogged;

    // ------------------------------------------------------------------ all of it, after a catch
    /// <summary>How long it takes (s), never slower than the ship's own vent; what is not worth a vent, and what is as good as empty (kg).</summary>
    internal const double EmptySeconds = 90, WorthKg = 500, DryKg = 20;
    internal static double EmptyRate(double kg, double least) => Math.Max(kg / EmptySeconds, least);
    private static long _look;

    /// <summary>Main thread, once a second: what hangs at rest in the arms, or is held by the ground crew, with propellant in it.</summary>
    private static void AfterCatch()
    {
        if (Environment.TickCount64 - _look is >= 0 and < 1000 || Universe.CurrentSystem == null) return;
        _look = Environment.TickCount64;
        foreach (Vehicle v in Tower.AtRest()) Look(v);
        foreach (Vehicle v in GroundCrew.GroundHold.All) Look(v);

        static void Look(Vehicle v)
        {
            if (GroundCrew.TestOps.For(v.Id) != null) return;              // filled on purpose, and emptied by the test
            if (v.IsDisposed || Active(v) || PropTransfer.Get(v) != null || PadFueling.IsOn(v)) return;
            if (Jobs.TryGetValue(v, out var had) && had.Empty && (had.Refused || Math.Abs(KsaBridge.Now - had.Started) < 10)) return;
            // one stage by itself: not a stack, not one joined to its pad, no lunar ship
            if (StarshipControl.IsHls(v) || StarshipControl.IsDepot(v) || StarshipControl.IsBooster(v) == StarshipControl.IsShip(v) || PadLaunch.Detect(v)) return;
            Empty(v);
        }
    }

    /// <summary>Everything in its main tanks goes out through its RCS, the hull staying where it is.</summary>
    public static bool Empty(Vehicle v)
    {
        var tanks = new List<Tank>();
        double kg = 0;
        var ms = v.Parts.Moles.States;
        foreach (Tank t in v.Parts.Own<Tank>())
        {
            double room = 0;
            foreach (Mole m in t.Moles) if (m.IsLiquid || m.IsSolid) room += m.GetStoredMass(m.ContainerVolume);
            if (room < 5_000) continue;                 // not the propellant
            tanks.Add(t);
            kg += Liquid(t, ms);
        }
        if (kg < WorthKg) return false;
        PickNozzles(v, out _, out var nozzles);         // none: it is emptied all the same, with nothing to see
        double now = KsaBridge.Now;
        var job = new Job
        {
            Empty = true, BudgetKg = kg, RateKgS = EmptyRate(kg, Config.Current.Starship.ShipVentRateKgS), Started = now, CheckAt = now + 2, PropAtCheck = kg, Nozzles = nozzles, Tanks = tanks.ToArray(),
            Vehicle = v, FromCom = v.CenterOfMassAsmb, WorkerTick = Environment.TickCount64, Key = "KJ:vent:" + v.Id
        };
        try { job.From = Hull(v.GetPhysicsStatesMutable(), job.FromCom).at; } catch { }
        Jobs.AddOrUpdate(v, job);
        SetRunning(job, true);
        job.Status = Says(kg, job.RateKgS);
        Log.Info(FormattableString.Invariant($"VENT '{v.Id}': caught, and {kg / 1000:0.0} t left aboard: all of it out through {nozzles.Length} RCS at {job.RateKgS:0} kg/s, mass {v.TotalMass / 1000:0.0} t"));
        Econ.Money.Say(FormattableString.Invariant($"{v.Id}: the {kg / 1000:0} t left in its tanks go out through its RCS."));
        return true;
    }

    private static string Says(double kg, double rate) => FormattableString.Invariant($"venting what is left: {kg / 1000:0} t, {Dur.Of(kg / rate)}");

    internal static double Liquid(Tank t, ReadOnlySpan<MoleState> ms)
    {
        double kg = 0;
        foreach (Mole m in t.Moles) if ((m.IsLiquid || m.IsSolid) && m.StatesIdx >= 0 && m.StatesIdx < ms.Length) kg += ms[m.StatesIdx].Mass;
        return kg;
    }

    private static double Left(Job j)
    {
        double kg = 0;
        foreach (Tank t in j.Tanks) kg += Liquid(t, j.Vehicle.Parts.Moles.States);
        return kg;
    }

    /// <summary>What may go out in dt seconds: after a catch from what is really there, not from what was asked for so far.</summary>
    internal static double Share(bool empty, double rate, double dt, double budget, double vented, double there) => Math.Min(rate * dt, empty ? there : budget - vented);

    /// <summary>The mass from the tanks, and the hull where it was: KSA keeps the place of the centre of mass, and emptied that one moves inside the hull. On rails and in nobody's hands (parked in the
    /// arms under warp, or set down) the hull is put back at one place over the ground; else moved on by as much, in the same state the centre was read from.</summary>
    private static void Settle(Job j)
    {
        Vehicle v = j.Vehicle;
        try
        {
            PhysicsStates ps = v.GetPhysicsStatesMutable();
            double3 was = double3.Unpack(ps.Props.CenterOfMassAsmb);
            bool still = ps.Props.Situation.IsOnRails() && v.Parent is Celestial && !GroundCrew.GroundHold.Is(v) && (!Tower.IsHeld(v) || Tower.IsParked(v));
            if (!still) j.Placed = false;
            else if (!j.Placed) { (j.At, j.Turn) = Hull(ps, was); j.Placed = true; }
            RecomputeMass(v);
            double3 com = double3.Unpack(ps.Props.CenterOfMassAsmb);
            if (still) ps.UpdateFromSurface(ps.Origin.Time, v.Parent, Tower.Moved(j.At, double3.Zero, com, j.Turn), j.Turn, ps.Props.Situation);
            else if (com != was) ps.Kinematic.PositionPhys = Tower.Moved(ps.Kinematic.PositionPhys, was, com, ps.Kinematic.Body2Phys);
        }
        catch (Exception ex) { Log.Debug($"vent: place: {ex.Message}"); }
    }

    /// <summary>Where the assembly's origin is over the ground, and how it stands.</summary>
    private static (double3 at, doubleQuat turn) Hull(PhysicsStates ps, double3 com)
    {
        PhysicsStates.GetStatesCcf(in ps.Origin, in ps.Kinematic, out double3 pos, out double3 _, out doubleQuat q);
        return (Tower.Moved(pos, com, double3.Zero, q), q);
    }

    /// <summary>In the air it is the pad's own steam (KittenPlasma): cold, thrown out sideways, and it sinks a little.</summary>
    private static void Steam(Job j)
    {
        Vehicle v = j.Vehicle;
        if (j.Nozzles.Length == 0 || !PadFxLink.Ready || v.Orbit?.Parent is not Celestial planet) return;
        if (j.Done) { PadFxLink.Steam(j.Key, planet, null); return; }
        var l = new List<double>();
        double h = Math.Max(v.GetRadarAltitude(), 1);
        foreach (RocketNozzle n in j.Nozzles)
        {
            var f = new PadFxLink.Frame(v, planet, n.Parent.ComputeMatrixAsmb2VehicleAsmb());
            PadFxLink.AddSteam(l, f.Pos(double3.Unpack(n.LocationAsmb)), f.Dir(double3.Unpack(n.ExhaustDirectionAsmb)), 24, 0.45, 8, 0, 5, 0.1, h, 0.85, -0.5, 0.10);
        }
        PadFxLink.Steam(j.Key, planet, l);
    }

    public static bool Emptying(Vehicle v) => Jobs.TryGetValue(v, out var j) && !j.Done && j.Empty;
    public static bool Active(Vehicle v) => Jobs.TryGetValue(v, out var j) && !j.Done;
    public static string Status(Vehicle v) => Jobs.TryGetValue(v, out var j) ? j.Status : "";

    /// <summary>Propellant above the vent target (kg), 0 when there is none to vent.</summary>
    public static double Surplus(Vehicle v) => Math.Max(TankPropellant(v) - Config.Current.Starship.ShipVentTargetT * 1000, 0);

    /// <summary>Starts venting down to ShipVentTargetT; false (and why) when there is nothing to vent or no RCS to vent through.</summary>
    public static bool Begin(Vehicle v, out string why, double atLeastKg = 0)
    {
        var cfg = Config.Current.Starship;
        double target = Math.Max(cfg.ShipVentTargetT * 1000, atLeastKg);          // (Mars: a loaded ship brakes on more than the Earth's reserve)
        double prop = TankPropellant(v);
        if (prop <= target + 500)
        {
            why = $"no vent: {prop / 1000:0.0} t aboard, target {target / 1000:0} t";
            return false;
        }
        if (!PickNozzles(v, out var cores, out var nozzles))
        {
            why = "no vent: no ship RCS fed from the main tanks";
            Log.Warn($"VENT '{v.Id}': {why}");
            return false;
        }
        var tanks = new List<Tank>();
        var ms = v.Parts.Moles.States;
        foreach (Tank t in v.Parts.Own<Tank>())
            if (t.PropellantUseEnabled && t.ComputeSubstanceMass(ms) > 10_000 && !StarshipControl.IsBoosterPart(t.FullPart.Template.Id)) tanks.Add(t);
        if (tanks.Count == 0)
        {
            why = "no vent: no main tank with propellant";
            Log.Warn($"VENT '{v.Id}': {why}");
            return false;
        }
        var job = new Job { TargetKg = target, BudgetKg = prop - target, Started = KsaBridge.Now, Cores = cores, Nozzles = nozzles, Tanks = tanks.ToArray(), Vehicle = v, RateKgS = cfg.ShipVentRateKgS };
        job.CheckAt = job.Started + 2;
        job.PropAtCheck = prop;
        Jobs.AddOrUpdate(v, job);
        SetRunning(job, true);
        job.Status = $"venting {(prop - target) / 1000:0.0} t";
        why = "";
        Log.Info($"VENT '{v.Id}': {prop / 1000:0.0} t aboard, venting {(prop - target) / 1000:0.0} t down to {target / 1000:0} t at {cfg.ShipVentRateKgS:0} kg/s through 2 RCS ({cores[0].Parent.FullPart.Template.Id}), no thrust");
        return true;
    }

    public static void Stop(Vehicle v, string why, bool byPilot = false)
    {
        if (!Jobs.TryGetValue(v, out var j) || j.Done) return;
        j.Done = true;
        j.Refused = byPilot;
        j.Started = KsaBridge.Now;
        if (j.Empty)
        {
            try { Steam(j); } catch { }
            try { Log.Info(FormattableString.Invariant($"VENT '{v.Id}': its centre of mass moved {(v.CenterOfMassAsmb - j.FromCom).Length():0.00} m, its hull {(Hull(v.GetPhysicsStatesMutable(), v.CenterOfMassAsmb).at - j.From).Length():0.000} m{(GroundCrew.GroundHold.Is(v) ? " (on the ground crew's hands)" : "")}")); } catch { }
        }
        SetRunning(j, false);
        j.Status = why;
        Log.Info($"VENT '{v.Id}': {why} ({j.Vented / 1000:0.0} t vented, {v.PropellantMass / 1000:0.0} t aboard)");
    }

    /// <summary>The two most opposite RCS nozzles of the ship whose jets draw from a big (main) tank.</summary>
    private static bool PickNozzles(Vehicle v, out Combustor[] cores, out RocketNozzle[] nozzles)
    {
        cores = Array.Empty<Combustor>();
        nozzles = Array.Empty<RocketNozzle>();
        var moles = v.Parts.Moles.States;
        var list = new List<(Combustor c, RocketNozzle n, double3 dir)>();
        // jets drawing from a big (main) tank first; if KSA lists no feed tanks at all, any jet that has propellant
        for (int pass = 0; pass < 2 && list.Count < 2; pass++)
        {
            list.Clear();
            foreach (Rocket rk in v.Parts.Modules.Get<Rocket>())
            {
                // KSA 6067: the controller moved from the core to the Rocket; take the rocket's first chamber
                if (rk.Cores.Length == 0 || rk.Cores[0] is not Combustor c || rk.Controller is not ThrusterController || c.Nozzles.Length == 0) continue;
                if (c.ResourceManager == null || !c.ResourceManager.ResourceAvailable(moles)) continue;
                double fed = 0;
                foreach (Tank t in c.FeedTanks) fed += t.ComputeSubstanceMass(moles);
                if (pass == 0 && fed < 10_000) continue;   // a service tank, not the main propellant
                RocketNozzle n = c.Nozzles[0];
                double3 d = double3.Unpack(n.ExhaustDirectionAsmb).Transform(n.Parent.Asmb2VehicleAsmb);
                list.Add((c, n, d));
            }
        }
        double best = 2;
        for (int i = 0; i < list.Count; i++)
            for (int k = i + 1; k < list.Count; k++)
            {
                double dot = double3.Dot(list[i].dir, list[k].dir);
                if (dot < best)
                {
                    best = dot;
                    cores = new[] { list[i].c, list[k].c };
                    nozzles = new[] { list[i].n, list[k].n };
                }
            }
        return cores.Length == 2;
    }

    /// <summary>Propellant in the tanks themselves (kg), not KSA's cached vehicle mass.</summary>
    internal static double TankPropellant(Vehicle v)
    {
        var moles = v.Parts.Moles.States;
        double m = 0;
        foreach (Tank t in v.Parts.Own<Tank>()) m += t.ComputeSubstanceMass(moles);
        return m;
    }

    /// <summary>KSA's vehicle mass from the tanks as they are now (what KSA does after a part change).</summary>
    private static void RecomputeMass(Vehicle v)
    {
        try { v.GetPhysicsStatesMutable().Props.RecomputeMassProperties(v.Parts.SubstanceStores, v.Parts.Moles.States); }
        catch (Exception ex) { Log.Debug($"vent: mass recompute failed: {ex.Message}"); }
    }

    /// <summary>Main thread, every frame: on rails (time warp) there is no physics step, so the vent goes on from here.</summary>
    public static void Update()
    {
        try { AfterCatch(); } catch (Exception ex) { Log.Debug($"vent: after a catch: {ex.Message}"); }
        var running = _running;
        if (running.Length == 0) return;
        double now = KsaBridge.Now;
        foreach (Job j in running)
        {
            Vehicle v = j.Vehicle;
            if (v.IsDisposed) { j.Done = true; SetRunning(j, false); if (j.Empty) try { Steam(j); } catch { } continue; }
            if (j.Done) continue;
            if (j.Empty) try { Steam(j); } catch (Exception ex) { Log.Debug($"vent: steam: {ex.Message}"); }
            bool rails;
            try { rails = v.Situation.IsOnRails(); } catch { continue; }
            if (!rails && !j.Empty) { j.RailsLast = double.NaN; continue; }
            double dt = double.IsNaN(j.RailsLast) ? 0 : Math.Clamp(now - j.RailsLast, 0, 3600);
            j.RailsLast = now;
            // the physics step is still venting this vehicle (on rails or not): its commit would overwrite our write
            if (Environment.TickCount64 - System.Threading.Interlocked.Read(ref j.WorkerTick) < 500) { PhysicsTick(v); continue; }
            double dm = Share(j.Empty, j.RateKgS, dt, j.BudgetKg, j.Vented, j.Empty ? Left(j) : 0);
            if (!(dm > 0)) { PhysicsTick(v); continue; }
            try
            {
                ReadOnlySpan<MoleState> ro = v.Parts.Moles.States;
                Span<MoleState> states = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(ro), ro.Length);
                double took = TakeFromTanks(j.Tanks, states, dm);
                j.Vented += took;
                j.RailsKg += took;
            }
            catch (Exception ex)
            {
                Log.Error($"VENT '{v.Id}': on rails failed", ex);
                Stop(v, "vent stopped after an error");
                continue;
            }
            PhysicsTick(v);
        }
    }

    /// <summary>From Vehicle.PrepareWorker (main thread) and the rails path: the vehicle's mass from its tanks,
    /// progress, completion and the check that the tanks really empty.</summary>
    public static void PhysicsTick(Vehicle v)
    {
        if (!Jobs.TryGetValue(v, out var j) || j.Done) return;
        if (j.Empty) Settle(j); else RecomputeMass(v);
        double now = KsaBridge.Now;
        double prop = j.Empty ? Left(j) : TankPropellant(v);
        double vented = j.Vented;
        if (j.Empty ? prop <= DryKg : vented >= j.BudgetKg - 1 || prop <= j.TargetKg + 1)
        {
            Stop(v, $"vent complete: {prop / 1000:0.0} t aboard");
            return;
        }
        if (now >= j.CheckAt)
        {
            double asked = vented - j.VentedAtCheck, got = j.PropAtCheck - prop;
            if (asked > 200 && got < 0.5 * asked)
            {
                Stop(v, $"vent stopped: asked {asked:0} kg, the tanks lost only {got:0} kg (writes not taken; physics step {j.WorkerKg / 1000:0.0} t, rails path {j.RailsKg / 1000:0.0} t)");
                return;
            }
            j.CheckAt = now + 2;
            j.PropAtCheck = prop;
            j.VentedAtCheck = vented;
        }
        j.Status = j.Empty ? Says(prop, j.RateKgS) : $"venting: {(j.BudgetKg - vented) / 1000:0.0} t to go ({vented / 1000:0.0} t out)";
    }

    /// <summary>Physics worker, inside the step (after KSA's own tank transfers): this step's share out of the tanks
    /// through the two RCS cores, on the step's new mole states.</summary>
    private static void TransfersPostfix(in ModuleUpdateContext context)
    {
        var running = _running;
        if (running.Length == 0 || _transfersFailed) return;
        try
        {
            foreach (Job j in running)
            {
                if (j.Done || !ReferenceEquals(j.Vehicle.Parts?.Modules, context.Modules)) continue;
                if (!j.Empty && !(j.BudgetKg - j.Vented > 0)) return;
                if (!ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetOrCreateFrom(context.Updaters,
                        out ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateUpdater moles)) return;
                Span<MoleState> states = moles.GetNewStates();
                double there = 0;
                if (j.Empty) foreach (Tank t in j.Tanks) there += Liquid(t, states);
                double dm = Share(j.Empty, j.RateKgS, context.DeltaTime, j.BudgetKg, j.Vented, there);
                if (!(dm > 0)) return;
                moles.GlobalState.ValuesUpdated = true;
                double took = TakeFromTanks(j.Tanks, states, dm);
                j.Vented += took;
                j.WorkerKg += took;
                System.Threading.Interlocked.Exchange(ref j.WorkerTick, Environment.TickCount64);
                return;
            }
        }
        catch (Exception ex)
        {
            _transfersFailed = true;
            Log.Error("vent: tank writes failed", ex);
        }
    }

    private static bool _transfersFailed;

    /// <summary>Takes dm kg out of the main tanks, from every substance in proportion to what is there (the tanks hold
    /// CH4 and LOX at the engines' 3.6, so the vent keeps it). Returns what really came out.</summary>
    internal static double TakeFromTanks(Tank[] tanks, Span<MoleState> states, double dm)
    {
        double total = 0;
        foreach (Tank t in tanks)
            foreach (Mole m in t.Moles)
                if ((m.IsLiquid || m.IsSolid) && m.StatesIdx >= 0 && m.StatesIdx < states.Length) total += states[m.StatesIdx].Mass;
        if (!(total > 0)) return 0;
        double got = 0;
        foreach (Tank t in tanks)
            foreach (Mole m in t.Moles)
            {
                if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= states.Length) continue;
                ref MoleState st = ref states[m.StatesIdx];
                got += m.ConsumeStored(ref st, (float)(dm * st.Mass / total));
            }
        return got;
    }

    // ------------------------------------------------------------------------------------------------ the vapour

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.AddVolumetricExhaustInstances));
            _hierarchy = AccessTools.FieldRefAccess<VolumetricExhaustRenderer, ExhaustHierarchy>("_plumeHierarchy");
            var tr = AccessTools.Method(typeof(Tank), "UpdateTransfers");
            if (tr == null) Log.Warn("vent: Tank.UpdateTransfers not found (no venting)");
            else
            {
                harmony.Patch(tr, postfix: new HarmonyMethod(typeof(Vent), nameof(TransfersPostfix)));
                Log.Info("vent: Starship propellant vent hooked into KSA's tank transfers (physics step)");
            }
            if (m == null) { Log.Warn("vent: Vehicle.AddVolumetricExhaustInstances not found (no vapour)"); return; }
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(Vent), nameof(FxPostfix)));
            Log.Info("vent: Starship propellant vent vapour hooked into KSA's volumetric exhaust");
        }
        catch (Exception ex)
        {
            Log.Error("vent: hooking failed", ex);
        }
    }

    private static void FxPostfix(Vehicle __instance, Camera camera, VolumetricExhaustRenderer renderer, double frameDeltaTime)
    {
        if (_fxFailed || renderer.Disabled) return;
        if (!Jobs.TryGetValue(__instance, out var j)) return;
        try
        {
            Vehicle v = __instance;
            bool on = !j.Done;
            if (j.Empty && PadFxLink.Ready) return;          // Steam
            if (j.Fx == null)
            {
                if (!on) return;
                _template ??= Ksa6067Compat.FindExhaust(TemplateId);
                if (_template == null)
                {
                    if (!_missingLogged) Log.Warn($"vent: template {TemplateId} not loaded (no vapour)");
                    _missingLogged = true;
                    return;
                }
                j.Fx = new VolumetricExhaustInstance[j.Nozzles.Length];
                for (int i = 0; i < j.Fx.Length; i++)
                {
                    j.Fx[i] = new VolumetricExhaustInstance(_template);   // KSA 6067: built from the template
                }
            }
            var gas = new GasProperties { Gamma = Gamma, SpecificGasConstant = GasR };
            var inlet = new GasConditions { Pressure = ChamberP, Temperature = ChamberT };
            var exhaust = new GasConditions { Pressure = ExitP, Temperature = ExitT };
            float throat = ExitRadius / MathF.Sqrt(AreaRatio);
            float mach = RocketDesign.SolveMachNumberFromAreaRatio(gas, AreaRatio);
            float air = j.Empty ? (float)v.PhysicsEnvironment.AtmosphericPressure : 0f;
            float threshold = RocketNozzle.ComputeMinGasVisibilityDensity(_template!, ExitRadius);
            PlumeData data = RocketNozzle.ComputePlumeData(in gas, in exhaust, in inlet, inlet.Pressure, ExitSpeed, air, ExitRadius, throat, mach, threshold);
            double elapsed = Universe.GetElapsedSeconds();
            double simDt = frameDeltaTime * Universe.GetSimulationSpeed();
            double3 ego = camera.GetPositionEgo(v);
            ExhaustHierarchy h = _hierarchy!(renderer);
            bool live = false;
            for (int i = 0; i < j.Fx.Length; i++)
            {
                RocketNozzle n = j.Nozzles[i];
                Part p = n.Parent;
                float4x4 m = float4x4.Pack(p.MatrixAsmb2VehicleAsmb);
                floatQuat q = floatQuat.Pack(p.Asmb2VehicleAsmb);
                double3 pos = ego + double3.Unpack(v.PosAsmbToBody(n.LocationAsmb.Transform(m))).Transform(v.Body2Cce);
                double3 axis = double3.Unpack(n.ExhaustDirectionAsmb.Transform(q)).NormalizeOrZero().Transform(v.Body2Cce);
                float3 pf = float3.Pack(in pos), af = float3.Pack(in axis);
                VolumetricExhaustInstance inst = j.Fx[i];
                inst.LastPlumeData = data;
                inst.UpdateState(elapsed, on, simDt, in gas, in exhaust, ExitSpeed, pf, af, pf, af, 0f, float3.Zero, 0f);
                if (inst.IsLive) { h.AddSource(inst); live = true; }
            }
            if (on != j.FxOn)
            {
                j.FxOn = on;
                Log.Debug($"vent vapour '{v.Id}': {(on ? "on" : "off")} live {live} (density {data.Density:0.###e0}, threshold {data.DensityThreshold:0.###e0})");
            }
            if (!on && !live) j.Fx = null;
        }
        catch (Exception ex)
        {
            _fxFailed = true;
            Log.Error("vent: vapour off after an error", ex);
        }
    }
}
