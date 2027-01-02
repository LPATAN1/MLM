using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Ship-to-ship propellant transfer once two ships are docked (orbital refuelling): from the tanks that were one ship's
/// into the other's, each substance into the same substance (LOX into LOX, CH4 into CH4), each share in proportion to
/// the receiver's room so both finish together, at RateKgS of total mass. KSA keeps the two ships' tanks apart (its
/// resource groups split at every docking port), so the move is ours. The tank writes go in inside KSA's physics step
/// like the pad fueling and the vent (Tank.UpdateTransfers postfix, the step's new mole states); in time warp on rails
/// from the main thread; the mass is recomputed every frame while it runs (KSA only does it when engines burn).
/// Also, for tests, Fill: set a set of tanks to a fill fraction from nowhere.
/// </summary>
internal static class PropTransfer
{
    public sealed class Job
    {
        public Vehicle V = null!;
        public Tank[] From = Array.Empty<Tank>(), To = Array.Empty<Tank>();
        public double RateKgS;
        public double FillTo = double.NaN;          // fill mode (tests): 'To' tanks to this fraction, no donor
        /// <summary>Fill mode: the methane to this fraction instead (a static fire: the oxygen to the brim, of methane what it burns).</summary>
        public double FuelTo = double.NaN;
        /// <summary>Pour mode (the plants of Mars): what came from outside, kg of each, goes into the tanks as it arrives; it never ends by itself.</summary>
        public bool Pour;
        public double HoseO, HoseC;
        internal double Goal(Mole m) => !double.IsNaN(FuelTo) && m.SubstancePhase.Name.Contains("Methane") ? FuelTo : FillTo;
        /// <summary>The donor keeps at least this (kg): its own deorbit and tower catch (Starship.ShipVentTargetT).</summary>
        public double DonorFloorKg;
        public double Moved;                        // kg (written by the physics worker)
        public double RecvStart;                    // kg in the receiver tanks at the start: what moved = now - this
        public bool Done;
        public string Status = "";
        public double RailsLast = double.NaN, LogAt;
        // KSA runs Tank.UpdateTransfers more than once per physics step (twice in the 10-15 test: 40 t/s for 20 asked)
        public UniverseTime LastStep;
        public bool HasStep;
        internal long StepWall = Environment.TickCount64;     // ms, real: the last step that wrote into the tanks
    }

    private static volatile Job[] _jobs = Array.Empty<Job>();
    private static readonly Dictionary<Vehicle, int> Recompute = new();
    private const int RecomputeFrames = 30;

    /// <summary>The mass recomputed for some frames (after a change to the tanks made elsewhere: LifeSupplyFix).</summary>
    public static void RecomputeSoon(Vehicle v) { lock (Recompute) Recompute[v] = RecomputeFrames; }
    private static bool _failed;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var tr = AccessTools.Method(typeof(Tank), "UpdateTransfers");
            if (tr == null) { Log.Warn("transfer: Tank.UpdateTransfers not found"); return; }
            harmony.Patch(tr, postfix: new HarmonyMethod(typeof(PropTransfer), nameof(Postfix)));
            // who removes a booster held on the chopsticks, 7 s after the catch at high warp (11-04, not explained yet)
            var de = AccessTools.Method(typeof(Universe), nameof(Universe.DestroyVehicleFromEvent));
            if (de != null) harmony.Patch(de, prefix: new HarmonyMethod(typeof(PropTransfer), nameof(DestroyEventPrefix)));
            var rc = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.Recover));
            if (rc != null) harmony.Patch(rc, prefix: new HarmonyMethod(typeof(PropTransfer), nameof(RecoverPrefix)));
            var buf = InputEvents.VehicleDestroyBuffer.GetType();
            var add = AccessTools.Method(buf, "Add");
            if (add != null) harmony.Patch(add, prefix: new HarmonyMethod(typeof(PropTransfer), nameof(DestroyAddPrefix)));
            WarpPilot.Hook(harmony);
            var um = AccessTools.Method(typeof(VehicleUpdateState), "UpdateModules");
            if (um == null) Log.Warn("transfer: VehicleUpdateState.UpdateModules not found");
            else harmony.Patch(um, prefix: new HarmonyMethod(typeof(PropTransfer), nameof(StepMassPrefix)), postfix: new HarmonyMethod(typeof(PropTransfer), nameof(StepMassPostfix)));
        }
        catch (Exception ex) { Log.Error("transfer: hook failed", ex); }
    }

    public static Job? Get(Vehicle v) { foreach (var j in _jobs) if (ReferenceEquals(j.V, v) && !j.Done && !j.Pour) return j; return null; }

    /// <summary>A line from outside into these tanks; the one a saved game brought back, if there is one.</summary>
    public static Job PourInto(Vehicle v, Tank[] tanks, double rateKgS)
    {
        foreach (var o in _jobs) if (o.Pour && !o.Done && ReferenceEquals(o.V, v)) return o;
        var j = new Job { V = v, To = tanks, RateKgS = rateKgS, Pour = true, Status = "filling" };
        Add(j);
        return j;
    }
    public static void Feed(Job j, double lox, double ch4) { lock (j) { j.HoseO += lox; j.HoseC += ch4; } }
    public static double InHose(Job j) { lock (j) return j.HoseO + j.HoseC; }
    /// <summary>What did not get in, taken back.</summary>
    public static (double lox, double ch4) Left(Job j) { lock (j) { var l = (j.HoseO, j.HoseC); j.HoseO = j.HoseC = 0; return l; } }

    /// <summary>A hose's content into these moles (each its kg and its room) in dt: what went in. Pure (bench MARSWORK=1).</summary>
    internal static double Share(double kg, double room, double free) => room <= 0 ? 0 : Math.Min(kg, room) * free / room;

    private static void PourStep(Job j, Span<MoleState> states, double budget)
    {
        int n = states.Length;
        lock (j)
        {
            double k = Math.Min(1, budget / Math.Max(1e-9, j.HoseO + j.HoseC));
            for (int w = 0; w < 2; w++)
            {
                double has = (w == 0 ? j.HoseO : j.HoseC) * k, room = 0, got = 0;
                if (has < 1e-3) continue;
                foreach (Tank t in j.To) foreach (Mole m in t.Moles) if (Ok(m, n) && m.SubstancePhase.Name.Contains("Methane") == (w == 1)) room += Math.Max(m.GetStoredMass(m.ContainerVolume) - states[m.StatesIdx].Mass, 0);
                foreach (Tank t in j.To)
                    foreach (Mole m in t.Moles)
                    {
                        if (!Ok(m, n) || m.SubstancePhase.Name.Contains("Methane") != (w == 1)) continue;
                        ref MoleState st = ref states[m.StatesIdx];
                        double was = st.Mass;
                        m.ProduceStored(ref st, (float)Share(has, room, Math.Max(m.GetStoredMass(m.ContainerVolume) - was, 0)));
                        got += st.Mass - was;
                    }
                // full of one: its gas is let out, the other goes on
                if (room < 1) got = has;
                if (w == 0) j.HoseO = Math.Max(0, j.HoseO - got); else j.HoseC = Math.Max(0, j.HoseC - got);
                j.Moved += got;
            }
        }
    }

    public static Job Start(Vehicle v, Tank[] from, Tank[] to, double rateKgS, double donorFloorKg = -1)
    {
        if (donorFloorKg < 0) donorFloorKg = Util.Config.Current.Starship.ShipVentTargetT * 1000;
        var j = new Job { V = v, From = from, To = to, RateKgS = rateKgS, DonorFloorKg = donorFloorKg, RecvStart = Mass(v, to) };
        Add(j);
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"XFER '{v.Id}': start, {from.Length} donor tank(s) {Mass(v, from) / 1000:0.0} t (keeps {donorFloorKg / 1000:0.0} t for its deorbit and catch) -> {to.Length} receiver tank(s) {Mass(v, to) / 1000:0.0} t of {Capacity(v, to) / 1000:0.0} t, {rateKgS:0} kg/s"));
        return j;
    }

    /// <summary>All its tanks but the crew's own air and water: a ship taken off its propellant keeps what its kittens drink (user 12-29: S84 came to its crew with 0 kg of water).</summary>
    public static Tank[] Propellant(Vehicle v) => Array.FindAll(v.Parts.Own<Tank>().ToArray(), t => !t.RoleAffinity.IsSet(ConsumerRole.Air) && !t.RoleAffinity.IsSet(ConsumerRole.Water));

    public static Job Fill(Vehicle v, Tank[] tanks, double fraction, double rateKgS, double fuel = double.NaN)
    {
        var j = new Job { V = v, To = tanks, RateKgS = rateKgS, FillTo = fraction, FuelTo = fuel };
        Add(j);
        return j;
    }

    /// <summary>A loaded game's transfers (OrderMemo).</summary>
    internal static void Resumed(List<string> on)
    {
        _jobs = Array.FindAll(_jobs, j => j.V != null && j.To.Length > 0 && !j.Done);
        foreach (Job j in _jobs)
        {
            on.Add($"{j.V.Id} goes on with its propellant transfer");
            Log.Info($"XFER '{j.V.Id}': goes on after the load, {j.From.Length} donor and {j.To.Length} receiver tank(s): {j.Status}");
        }
    }

    public static void Stop(Job j, string why)
    {
        j.Done = true;
        j.Status = why;
        _jobs = Array.FindAll(_jobs, x => !ReferenceEquals(x, j));
        lock (Recompute) Recompute[j.V] = RecomputeFrames;               // the last step's mass, for some frames: a step in flight overwrites one
        Log.Info($"XFER '{j.V.Id}': {why}");
    }

    private static void Add(Job j)
    {
        var list = new List<Job>(_jobs);
        list.RemoveAll(x => ReferenceEquals(x.V, j.V) && double.IsNaN(x.FillTo) == double.IsNaN(j.FillTo) && SameTanks(x, j));
        list.Add(j);
        _jobs = list.ToArray();
    }

    private static bool SameTanks(Job a, Job b) => a.To.Length > 0 && b.To.Length > 0 && ReferenceEquals(a.To[0], b.To[0]);

    public static bool Sides(Vehicle v, out Tank[] active, out Tank[] passive, out DockingPort? activePort)
    {
        active = passive = Array.Empty<Tank>();
        if (Hers(v, false, out activePort) is not { } hers) return false;
        var all = v.Parts.Own<Tank>().ToArray();
        active = Array.FindAll(all, t => hers(t.Parent.FullPart));
        passive = Array.FindAll(all, t => !hers(t.Parent.FullPart));
        return active.Length > 0 && passive.Length > 0;
    }

    /// <summary>Which parts of a docked pair are of the ship that came to dock (or, passive, of the one that waited): what a screen about one of them
    /// counts (user 01-01-2027: the engines and the tanks of both on the ship's page). Null: nobody is docked.</summary>
    public static Func<Part, bool>? Hers(Vehicle v, bool passive, out DockingPort? activePort)
    {
        activePort = null;
        DockingPort? m = null, f = null;
        foreach (DockingPort d in v.Parts.DockingPorts.Modules)
        {
            if (!d.Docked) continue;
            string id = d.Parent.FullPart.Template?.Id ?? "";
            if (Modules.DockingModule.IsActiveHardware(id)) m = d;
            else f ??= d;
        }
        if (m == null || f == null) return null;
        activePort = m;
        Part pm = m.Parent.FullPart, pf = f.Parent.FullPart;
        var treeM = Subtree(pm);
        // the deeper port's subtree is its own ship; the other ship is everything else
        bool deep = treeM.Contains(pf);          // the one that waited hangs from the newcomer
        var tree = deep ? Subtree(pf) : treeM;
        return Mine<Part>(tree.Contains, deep, passive);
    }

    /// <summary>tree: the deeper ship's own parts; it is the one that waited (deep) or the newcomer.</summary>
    internal static Func<T, bool> Mine<T>(Func<T, bool> tree, bool deep, bool passive) => p => tree(p) == (deep == passive);

    /// <summary>The newcomer's tanks filled from the other, or emptied into it. A depot keeps nothing back, a ship keeps what takes her home.</summary>
    public static Job? Pump(Vehicle v, bool toNewcomer, double rateKgS)
    {
        if (!Sides(v, out Tank[] act, out Tank[] pas, out _)) return null;
        Tank[] from = toNewcomer ? pas : act;
        return Start(v, from, toNewcomer ? act : pas, rateKgS, Array.Exists(from, OfDepot) ? 0 : -1);
    }
    private static bool OfDepot(Tank t) => (t.Parent.FullPart.Template?.Id ?? "").StartsWith("KJ_DEPOT_TANK", StringComparison.Ordinal);
    /// <summary>The usual way at a depot: the tanker, which has nothing else to do there, gives; any other ship is there to be filled.</summary>
    public static bool Hungry(Vehicle v) => StarshipControl.IsDepot(v) && (StarshipControl.IsHls(v) || Econ.Fleet.In(v.Id).Exists(c => c.Port || c.Kind == Econ.Fleet.Upper.Bay || c.Kind == Econ.Fleet.Upper.Ship && Econ.Fleet.CountCached(v).Sats > 0));

    private static HashSet<Part> Subtree(Part root)
    {
        var set = new HashSet<Part>();
        var stack = new Stack<Part>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            Part p = stack.Pop();
            if (!set.Add(p)) continue;
            foreach (Part c in p.TreeChildren) stack.Push(c);
        }
        return set;
    }

    public static double Mass(Vehicle v, Tank[] tanks)
    {
        var st = v.Parts.Moles.States;
        double m = 0;
        foreach (Tank t in tanks) m += t.ComputeSubstanceMass(st);
        return m;
    }

    /// <summary>How full these tanks are of oxygen and of methane, 0..1 each.</summary>
    public static (double lox, double fuel) Full(Vehicle v, Tank[] tanks) { var (a, b, _, _) = Load(v, tanks); return (a, b); }

    /// <summary>And how much of each (t).</summary>
    public static (double lox, double fuel, double loxT, double fuelT) Load(Vehicle v, Tank[] tanks)
    {
        var st = v.Parts.Moles.States;
        double o = 0, oc = 0, f = 0, fc = 0;
        foreach (Tank t in tanks)
            foreach (Mole m in t.Moles)
            {
                if (!Ok(m, st.Length)) continue;
                double kg = st[m.StatesIdx].Mass, cap = m.GetStoredMass(m.ContainerVolume);
                if (m.SubstancePhase.Name.Contains("Methane")) { f += kg; fc += cap; } else { o += kg; oc += cap; }
            }
        return (oc > 0 ? o / oc : 0, fc > 0 ? f / fc : 0, o / 1000, f / 1000);
    }

    /// <summary>What these tanks hold full, of oxygen and of methane (kg).</summary>
    public static (double lox, double fuel) Caps(Vehicle v, Tank[] tanks)
    {
        double o = 0, f = 0;
        foreach (Tank t in tanks) foreach (Mole m in t.Moles) if (m.IsLiquid || m.IsSolid) { double c = m.GetStoredMass(m.ContainerVolume); if (m.SubstancePhase.Name.Contains("Methane")) f += c; else o += c; }
        return (o, f);
    }

    public static double Capacity(Vehicle v, Tank[] tanks)
    {
        double c = 0;
        foreach (Tank t in tanks) foreach (Mole m in t.Moles) if ((m.IsLiquid || m.IsSolid)) c += m.GetStoredMass(m.ContainerVolume);
        return c;
    }

    /// <summary>Per substance: its fill fraction in these tanks ("Liquid Oxygen 54%, Liquid Methane 55%").</summary>
    /// <summary>(LOX kg, CH4 kg) in all the vehicle's tanks - masses, not fills (fills move with the density).</summary>
    public static (double Lox, double Ch4) LoxCh4(Vehicle v)
    {
        double lox = 0, ch4 = 0;
        try
        {
            var st = v.Parts.Moles.States;
            foreach (Tank t in v.Parts.Own<Tank>())
                foreach (Mole m in t.Moles)
                {
                    if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= st.Length) continue;
                    string n = m.SubstancePhase.Name;
                    if (n.Contains("Oxygen")) lox += st[m.StatesIdx].Mass; else if (n.Contains("Methane")) ch4 += st[m.StatesIdx].Mass;
                }
        }
        catch { }
        return (lox, ch4);
    }

    /// <summary>"LOX x t, CH4 y t, O/F z" of what went between two LoxCh4 readings.</summary>
    public static string Burnt((double Lox, double Ch4) a, (double Lox, double Ch4) b)
    {
        double lox = a.Lox - b.Lox, ch4 = a.Ch4 - b.Ch4;
        return System.FormattableString.Invariant($"LOX {lox / 1000:0.000} t, CH4 {ch4 / 1000:0.000} t, O/F {(Math.Abs(ch4) > 1 ? lox / ch4 : 0):0.00}");
    }

    public static string Fills(Vehicle v, Tank[] tanks)
    {
        var st = v.Parts.Moles.States;
        var mass = new Dictionary<string, (double m, double c)>();
        foreach (Tank t in tanks)
            foreach (Mole m in t.Moles)
            {
                if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= st.Length) continue;
                string k = m.SubstancePhase.Name;
                mass.TryGetValue(k, out var e);
                mass[k] = (e.m + st[m.StatesIdx].Mass, e.c + m.GetStoredMass(m.ContainerVolume));
            }
        var parts = new List<string>();
        foreach (var (k, e) in mass) parts.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{k} {(e.c > 0 ? e.m / e.c * 100 : 0):0.0}% ({e.m / 1000:0.0} t)"));
        return string.Join(", ", parts);
    }

    /// <summary>On rails, is it written from the main thread? A step under way writes its own tanks over it. Between two tanks nothing is lost by that, both go back; but out of a hose it is: S93 asleep on Mars, 2211 t sent and
    /// next to nothing aboard (01-01-2027). A hose is emptied inside the step; from here only if KSA has stopped stepping that ship.</summary>
    internal static bool FromHere(bool pour, long sinceStepMs) => !pour || sinceStepMs > 3000;

    /// <summary>Main thread, every frame: time warp (on rails), the mass, progress and the end.</summary>
    public static void Update()
    {
        // the recompute after a transfer: a step that ends after it overwrites it (11-04: the centre of mass stayed where it was), so
        // both ways for some frames, here and inside the step (StepMassPostfix). Nothing while it runs: that slid the interior
        lock (Recompute)
        {
            foreach (Vehicle rv in Recompute.Keys.ToArray())
            {
                if (rv.IsDisposed || --Recompute[rv] <= 0) { Recompute.Remove(rv); StandStill.Forget(rv); continue; }
                try { StandStill.Before(rv); rv.GetPhysicsStatesMutable().Props.RecomputeMassProperties(rv.Parts.SubstanceStores, rv.Parts.Moles.States); StandStill.After(rv); } catch { }
            }
        }
        var jobs = _jobs;
        if (jobs.Length == 0) return;
        double now = KsaBridge.Now;
        foreach (Job j in jobs)
        {
            Vehicle v = j.V;
            if (j.Done) continue;
            if (v.IsDisposed) { Stop(j, "vehicle gone"); continue; }
            bool rails;
            try { rails = v.Situation.IsOnRails(); } catch { continue; }
            if (rails)
            {
                double dt = double.IsNaN(j.RailsLast) ? 0 : Math.Clamp(now - j.RailsLast, 0, 3600);
                j.RailsLast = now;
                if (dt > 0 && FromHere(j.Pour, Environment.TickCount64 - j.StepWall))
                {
                    try
                    {
                        ReadOnlySpan<MoleState> ro = v.Parts.Moles.States;
                        Span<MoleState> states = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(
                            ref System.Runtime.InteropServices.MemoryMarshal.GetReference(ro), ro.Length);
                        Step(j, states, dt);
                    }
                    catch (Exception ex) { Log.Error($"XFER '{v.Id}': on rails failed", ex); Stop(j, "stopped after an error"); continue; }
                }
            }
            else j.RailsLast = double.NaN;
            // no recompute while it runs (user 11-04): a centre of mass changing under the camera slid the whole interior about the
            // seat, on rails or off. The total mass does not change; Stop recomputes it once, at the end
            if (j.Done) continue;
            if (j.Pour)
            {
                // it lasts months: the ship's weight kept up with what she holds
                if (Math.Abs(now - j.LogAt) >= 600) { j.LogAt = now; lock (Recompute) Recompute[v] = 10; }
                continue;
            }
            if (now - j.LogAt >= 10)
            {
                j.LogAt = now;
                Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"XFER '{v.Id}': {j.Status}; receiver {Fills(v, j.To)}{(j.From.Length > 0 ? "; donor " + Fills(v, j.From) : "")}; vehicle {v.TotalMass / 1000:0.0} t"));
            }
        }
    }

    /// <summary>A recompute outside the step is overwritten when the step ends (Vehicle: _props = NewVehicleProperties, 11-04: the
    /// centre of mass stayed where it was before the transfer). In the step, as KSA's own MagneticScoop does.</summary>
    private static void DestroyAddPrefix(object[] __args)
    {
        if (__args.Length == 0 || __args[0] is not InputEvents.VehicleDestroyData d || d.Vehicle == null) return;
        if (d.Vehicle.Id.StartsWith("NewRocket", StringComparison.Ordinal)) return;
        var st = new System.Diagnostics.StackTrace(1, false);
        var names = new List<string>();
        for (int i = 0; i < Math.Min(st.FrameCount, 7); i++) names.Add(st.GetFrame(i)?.GetMethod()?.Name ?? "?");
        Log.Warn($"VEHICLE REMOVED '{d.Vehicle.Id}' recovered {d.Recovered}, warp x{Universe.GetSimulationSpeed():0}: {string.Join(" <- ", names)}");
    }

    private static void DestroyEventPrefix(Vehicle vehicle, VehicleDestructionEvent destructionEvent) =>
        Log.Warn($"VEHICLE GONE '{vehicle.Id}': event {destructionEvent.Cause}, warp x{Universe.GetSimulationSpeed():0}, on ground {KsaBridge.OnGround(vehicle)}");

    private static void RecoverPrefix(Vehicle __instance)
    {
        Econ.Fleet.Recovered(__instance);
        Log.Warn($"VEHICLE RECOVERED '{__instance.Id}', warp x{Universe.GetSimulationSpeed():0}: {new System.Diagnostics.StackTrace(2, false).GetFrame(0)?.GetMethod()?.Name}");
    }

    private static void StepMassPrefix(VehicleUpdateState __instance, out Brutal.Numerics.float3 __state) => __state = __instance.GetReadOnlyProps().CenterOfMassAsmb;

    private static void StepMassPostfix(VehicleUpdateState __instance, Brutal.Numerics.float3 __state)
    {
        try
        {
            bool again;
            lock (Recompute) again = Recompute.Count > 0 && Recompute.ContainsKey(__instance.ReadOnlyVehicle);
            if (again) __instance.GetNewProps().RecomputeMassProperties(__instance.UpdateData.SubstanceStores, __instance.GetNewMoleStates());
            StandStill.InStep(__instance, __state);
        }
        catch (Exception ex) { Log.Debug($"transfer: step mass: {ex.Message}"); }
    }

    private static void Postfix(in ModuleUpdateContext context)
    {
        var jobs = _jobs;
        if (jobs.Length == 0 || _failed) return;
        try
        {
            ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateUpdater moles = default;
            bool have = false;
            foreach (Job j in jobs)
            {
                if (j.Done || !ReferenceEquals(j.V.Parts?.Modules, context.Modules)) continue;
                if (j.HasStep && j.LastStep == context.Step.NextTime) continue;     // this step done already
                j.LastStep = context.Step.NextTime;
                j.StepWall = Environment.TickCount64;
                j.HasStep = true;
                if (!have)
                {
                    if (!ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.TryGetOrCreateFrom(context.Updaters, out moles)) return;
                    have = true;
                }
                Span<MoleState> states = moles.GetNewStates();
                Step(j, states, context.DeltaTime);
                moles.GlobalState.ValuesUpdated = true;
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Error("transfer: tank writes failed", ex);
        }
    }

    /// <summary>Every tank is still in this vehicle: one that went off with the other piece has its number in another list, and somebody else's tank would be filled.</summary>
    private static bool Together(Job j)
    {
        var tree = j.V.Parts;
        foreach (Tank t in j.From) if (!ReferenceEquals(t.Parent.FullPart.Tree, tree)) return false;
        foreach (Tank t in j.To) if (!ReferenceEquals(t.Parent.FullPart.Tree, tree)) return false;
        return true;
    }

    private static bool Ok(Mole m, int n) => (m.IsLiquid || m.IsSolid) && m.StatesIdx >= 0 && m.StatesIdx < n;

    /// <summary>One step of dt seconds on these mole states.</summary>
    private static void Step(Job j, Span<MoleState> states, double dt)
    {
        double budget = j.RateKgS * dt;
        if (!(budget > 0)) return;
        if (!Together(j)) { Stop(j, "stopped: the ships came apart"); return; }
        if (j.Pour) { PourStep(j, states, budget); return; }
        int n = states.Length;
        if (!double.IsNaN(j.FillTo))
        {
            // test fill: every substance of the tanks towards FillTo of its capacity, at most 'budget' in all
            double off = 0;
            foreach (Tank t in j.To) foreach (Mole m in t.Moles) if (Ok(m, n)) off += Math.Abs(j.Goal(m) * m.GetStoredMass(m.ContainerVolume) - states[m.StatesIdx].Mass);
            if (off < 1) { j.Status = "filled"; Stop(j, $"fill done: {j.FillTo * 100:0}%"); return; }
            double k = Math.Min(1, budget / off);
            foreach (Tank t in j.To)
                foreach (Mole m in t.Moles)
                {
                    if (!Ok(m, n)) continue;
                    ref MoleState st = ref states[m.StatesIdx];
                    double d = (j.Goal(m) * m.GetStoredMass(m.ContainerVolume) - st.Mass) * k;
                    if (d > 0) m.ProduceStored(ref st, (float)d); else if (d < 0) m.ConsumeStored(ref st, (float)-d);
                }
            j.Status = "filling";
            return;
        }
        // transfer: per substance, the receiver's room and the donor's stock
        var room = new Dictionary<SubstancePhase, double>();
        var stock = new Dictionary<SubstancePhase, double>();
        foreach (Tank t in j.To)
            foreach (Mole m in t.Moles)
                if (Ok(m, n)) room[m.SubstancePhase] = room.GetValueOrDefault(m.SubstancePhase) + Math.Max(m.GetStoredMass(m.ContainerVolume) - states[m.StatesIdx].Mass, 0);
        foreach (Tank t in j.From)
            foreach (Mole m in t.Moles)
                if (Ok(m, n)) stock[m.SubstancePhase] = stock.GetValueOrDefault(m.SubstancePhase) + states[m.StatesIdx].Mass;
        // the donor's reserve: only what is above it can go, each substance in proportion (the mixture stays)
        double donorTotal = 0;
        foreach (var v2 in stock.Values) donorTotal += v2;
        double spare = Math.Max(donorTotal - j.DonorFloorKg, 0);
        if (donorTotal > 0 && spare < donorTotal)
            foreach (var key in new List<SubstancePhase>(stock.Keys)) stock[key] *= spare / donorTotal;
        double movable = 0;
        foreach (var (s, r) in room) movable += Math.Min(r, stock.GetValueOrDefault(s));
        if (movable < 1)
        {
            Stop(j, $"transfer done: {(Mass(j.V, j.To) - j.RecvStart) / 1000:0.0} t moved ({(room.Values is var rv && Sum(rv) < 1 ? "receiver full" : $"donor at its reserve, {j.DonorFloorKg / 1000:0} t kept for its deorbit and catch")})");
            return;
        }
        double moved = 0;
        foreach (var (s, r) in room)
        {
            double can = Math.Min(r, stock.GetValueOrDefault(s));
            if (can <= 0) continue;
            double want = Math.Min(budget * can / movable, can);
            // out of the donor tanks in proportion to what each holds, into the receiver ones in proportion to their room
            double got = 0, have = 0;
            foreach (Tank t in j.From) foreach (Mole m in t.Moles) if (Ok(m, n) && ReferenceEquals(m.SubstancePhase, s)) have += states[m.StatesIdx].Mass;
            foreach (Tank t in j.From)
                foreach (Mole m in t.Moles)
                {
                    if (!Ok(m, n) || !ReferenceEquals(m.SubstancePhase, s)) continue;
                    ref MoleState st = ref states[m.StatesIdx];
                    if (have > 0) got += m.ConsumeStored(ref st, (float)(want * st.Mass / have));
                }
            double inBefore = 0, inAfter = 0;
            foreach (Tank t in j.To)
                foreach (Mole m in t.Moles)
                {
                    if (!Ok(m, n) || !ReferenceEquals(m.SubstancePhase, s)) continue;
                    ref MoleState st = ref states[m.StatesIdx];
                    inBefore += st.Mass;
                    double free = Math.Max(m.GetStoredMass(m.ContainerVolume) - st.Mass, 0);
                    if (r > 0) m.ProduceStored(ref st, (float)(got * free / r));
                    inAfter += st.Mass;
                }
            // what really went in (ConsumeStored's return read twice that: "2666 t moved" for 1216 t, 10-16)
            moved += inAfter - inBefore;
        }
        j.Moved += moved;
        j.Status = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"transferring {j.RateKgS / 1000:0.0} t/s: {(Mass(j.V, j.To) - j.RecvStart) / 1000:0.0} t moved");
    }

    private static double Sum(IEnumerable<double> xs) { double s = 0; foreach (double x in xs) s += x; return s; }
}
