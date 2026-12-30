using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static class PadLaunch
{
    private const string Mount = "KJGSE_PAD", Sqd = "KJGSE_QD";
    public const double CountdownSeconds = 10;
    public static bool NoWater;         // LegTest: measure the frame rate without the deluge
    public static double HoldSeconds;   // LegTest: keep the hold-downs closed this long at full thrust (frame-rate test)

    private sealed class Seq
    {
        public bool Enabled = true;
        public double T0 = double.NaN;          // game time of T-0 (NaN: no countdown)
        public int Step;
        public Part? Mount, Sqd;
        public bool Released;
        public double IgnitionAt, FullAt, SqdAt, BqdAt, RetractAt, LiftoffAt = double.NaN;
        public double Last = double.NaN;        // game time of the last look
        public bool ToldDead;
        public string Status = "";
    }

    private static readonly ConditionalWeakTable<Vehicle, Seq> States = new();

    /// <summary>The countdown goes on by this much at most in one frame.</summary>
    public const double MaxStep = 0.25;

    /// <summary>
    /// How far the countdown's times move back so that no frame jumps over its steps. Launched at x600 (S66, 12-27) the step already under way was 10 s of game time: T-10 to T-3 in one
    /// frame, the ignition judged 10 s old before it began, and the stack stood on the pad with its engines lit.
    /// </summary>
    internal static double Behind(double last, double now) => double.IsNaN(last) || now - last <= MaxStep ? 0 : now - last - MaxStep;

    /// <summary>Real time from the first click.</summary>
    internal static void StopWarp(Vehicle v)
    {
        try
        {
            if (KSA.Universe.SimulationSpeed <= 1.0001) return;
            double was = KSA.Universe.SimulationSpeed;
            if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
            KSA.Universe.SetNearestSimulationSpeed(1.0);
            Log.Info($"'{v.Id}': PADB time warp x{was:0} stopped for the launch");
        }
        catch (Exception ex) { Log.Warn($"PADB warp: {ex.Message}"); }
    }

    public static bool Detect(Vehicle v)
    {
        try
        {
            bool mount = false;
            foreach (Part p in v.Parts.Parts)
                if (p.Template.Id.StartsWith(Mount, StringComparison.Ordinal)) { mount = true; break; }
            return mount && (StarshipControl.IsBooster(v) || StarshipControl.IsShipStage(v));
        }
        catch
        {
            return false;
        }
    }

    public static bool Enabled(Vehicle v) => States.GetOrCreateValue(v).Enabled;

    public static void SetEnabled(Vehicle v, bool on) => States.GetOrCreateValue(v).Enabled = on;

    public static bool Running(Vehicle v) => States.TryGetValue(v, out var s) && !double.IsNaN(s.T0) && s.Step < 5;

    /// <summary>The launch mount's decoupler (on its MountNode): enable / fire it.</summary>
    private static bool SetDecoupler(Vehicle v, Part? mount, bool enabled, bool fire)
    {
        if (mount == null) return false;
        bool found = false;
        foreach (Decoupler d in v.Parts.Modules.Get<Decoupler>())
        {
            if (!ReferenceEquals(d.Parent?.FullPart, mount)) continue;
            found = true;
            d.SetIsEnabled(enabled);
            if (fire) d.SetIsActive(v, true);
        }
        return found;
    }

    public static string Status(Vehicle v) => States.TryGetValue(v, out var s) ? s.Status : "";

    /// <summary>T-x seconds (NaN when no countdown).</summary>
    public static double TMinus(Vehicle v) => States.TryGetValue(v, out var s) && !double.IsNaN(s.T0) ? s.T0 - KsaBridge.Now : double.NaN;

    /// <summary>The last launch from a pad: T-0 (game s) and the pad's place on the planet (CCF) - the rendezvous planner
    /// measures each ascent's insertion against it (where and when it reached orbit).</summary>
    public static (double T0, Brutal.Numerics.double3 SiteCcf, IParentBody Body, string Craft)? LastLaunch;

    public static void RecordLaunch(Vehicle v, double t0)
    {
        try
        {
            var parent = v.Orbit.Parent;
            var site = v.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(Universe.GetElapsedTime()).Inverse());
            LastLaunch = (t0, site, parent, RendezvousLaunch.CraftKey(v.Id));
            RendezvousLaunch.RememberPad(v);
        }
        catch { }
    }

    public static void Start(Vehicle v)
    {
        if (GroundCrew.GroundOps.WhyNoLaunch(v) is { Length: > 0 } why) { Econ.Money.Say($"'{v.Id}' cannot be launched: {why}.", false); return; }
        var s = States.GetOrCreateValue(v);
        s.Mount = s.Sqd = null;
        foreach (Part p in v.Parts.Parts)
        {
            if (s.Mount == null && p.Template.Id.StartsWith(Mount, StringComparison.Ordinal)) s.Mount = p;
            if (s.Sqd == null && p.Template.Id.StartsWith(Sqd, StringComparison.Ordinal)) s.Sqd = p;
        }
        s.T0 = KsaBridge.Now + CountdownSeconds;
        Radio.RadioOps.Say("launch");
        s.Step = 0;
        s.Released = false;
        s.Last = KsaBridge.Now;
        s.ToldDead = false;
        StopWarp(v);
        LaunchSites.Record(v);
        RecordLaunch(v, s.T0);
        // the booster comes home (12-18: the trailer's stacks were launched without the per-vehicle box ticked and both boosters were
        // released to the pilot at hot staging: the default "recover" is judged after the split, when the ship has no booster below)
        if (StarshipControl.IsBooster(v) && StarshipControl.IsShipStage(v) && Config.Current.Starship.BoosterRecovery != StarshipRecovery.Ocean)
        {
            var ap = Autopilots.For(v);
            if (!ap.Landing.RecoverOptOut && !ap.Landing.RecoverBoosterOnSeparation)
            {
                ap.Landing.RecoverBoosterOnSeparation = true;
                Log.Info($"'{v.Id}': booster recovery armed for the launch");
            }
        }
        Log.Info($"'{v.Id}': PADB launch sequence - T-{CountdownSeconds:0}");
    }

    /// <summary>A loaded game's countdown (OrderMemo): the arms and hoses told again where they were going, and the water on.</summary>
    internal static void Resumed(Vehicle v, List<string> on)
    {
        if (!States.TryGetValue(v, out var s) || double.IsNaN(s.T0) || s.Released) return;
        if (s.Mount == null) { s.T0 = double.NaN; return; }
        if (s.Step is >= 1 and < 11 && Tower.MechazillaOf(v) is { } mz) { Drive(mz, "ArmLeft", GroundCrew.ArmsLogic.LaunchOpen); Drive(mz, "ArmRight", GroundCrew.ArmsLogic.LaunchOpen); }
        if (s.Step is 0 or 1) s.Step = 0;
        if (s.Step >= 3 && !NoWater) PadEffects.Set(s.Mount, "pad_trench", true);
        if (s.Step >= 4 && !NoWater) PadEffects.Set(s.Mount, "pad_deluge", true);
        if (s.Step >= 7) Drive(s.Sqd, "Plate", 1);
        if (s.Step >= 8) { Drive(s.Sqd, "Deck", 0); Drive(s.Sqd, "Slew", 1); }
        if (s.Step >= 9) Drive(s.Mount, "Umbilical", 1);
        if (s.Step >= 10) Drive(s.Mount, "Clamps", 1);
        s.Last = KsaBridge.Now;
        on.RemoveAll(x => x.StartsWith(v.Id + " ", StringComparison.Ordinal));
        on.Add($"{v.Id} goes on with its launch");
        Log.Info(System.FormattableString.Invariant($"'{v.Id}': PADB goes on after the load at T{-(s.T0 - KsaBridge.Now):+0.0;-0.0} s, step {s.Step}: {s.Status}"));
    }

    public static void Abort(Vehicle v)
    {
        if (!States.TryGetValue(v, out var s) || double.IsNaN(s.T0)) return;
        s.T0 = double.NaN;
        s.Status = "countdown aborted";
        Radio.RadioOps.Off();
        if (s.Mount != null) PadEffects.Set(s.Mount, "pad_deluge", false);
        if (s.Mount != null) PadEffects.Set(s.Mount, "pad_trench", false);
        Log.Info($"'{v.Id}': PADB countdown aborted");
        Crew.BoardOps.TellOff(v);
    }

    private static void Drive(Part? p, string clip, double to)
    {
        if (p == null) return;
        try { Tower.Drive(p, clip, to); }
        catch (Exception ex) { Log.Warn($"PADB: {p.Template.Id} {clip}: {ex.Message}"); }
    }

    /// <summary>The chopsticks out of the stack's way.</summary>
    internal static void OpenArms(Vehicle v)
    {
        if (Tower.MechazillaOf(v) is not { } mz) return;
        double was = Tower.Current(mz, "ArmLeft");
        Drive(mz, "ArmLeft", GroundCrew.ArmsLogic.LaunchOpen);
        Drive(mz, "ArmRight", GroundCrew.ArmsLogic.LaunchOpen);
        if (Tower.Current(mz, "Lift") > 0.2) Drive(mz, "Lift", 0.185);          // left low, wide open they would stand in the ship's umbilical arm: up to the catch height
        Log.Info(System.FormattableString.Invariant($"'{v.Id}': PADB chopsticks wide open for the launch (from {was:0.000} to {GroundCrew.ArmsLogic.LaunchOpen:0.000})"));
    }

    /// <summary>Main thread, every vehicle.</summary>
    public static void Update(Vehicle v)
    {
        if (!States.TryGetValue(v, out var s) || double.IsNaN(s.T0)) return;
        double now = KsaBridge.Now, behind = s.Released || s.Step >= 11 ? 0 : Behind(s.Last, now);
        s.Last = now;
        if (behind > 0)
        {
            s.T0 += behind; s.IgnitionAt += behind; s.FullAt += behind; s.SqdAt += behind; s.BqdAt += behind; s.RetractAt += behind;
            if (LastLaunch is { } ll && ll.Craft == RendezvousLaunch.CraftKey(v.Id)) LastLaunch = (s.T0, ll.SiteCcf, ll.Body, ll.Craft);
            if (behind > 1) Log.Info(System.FormattableString.Invariant($"'{v.Id}': PADB one frame took {behind + MaxStep:0.0} s of game time - the countdown waits for it"));
        }
        double tm = s.T0 - now;
        // the stack catches on something ~4 m up, ~0.9 s after the release, and wobbles (10-22 and 10-23 flights, also
        // with the clamps fully stowed): the physics shapes around it just before that height
        if (!double.IsNaN(s.LiftoffAt) && now - s.LiftoffAt >= 0.75)
        {
            s.LiftoffAt = double.NaN;
            Tower.CensusRequested = true;
        }
        // no time warp from the countdown to the release: lifting off at x10 the clamps, mount decoupler and staging
        // stepped through it in 10x steps - the stack hung on the mount, then staged itself apart into 13 pieces 1.3 s
        // after the release (10-13 09:47 flight)
        if (!s.Released)
        {
            StopWarp(v);
        }
        try
        {
            if (s.Step == 0)
            {
                SetDecoupler(v, s.Mount, false, false);
                // KSA only poses a clip's subparts while it moves: a freshly spawned mount sat at time 0 shows the
                // model's rest mesh (hold-downs retracted - user 10-09). A small move forces the connected pose first.
                Drive(s.Mount, "Clamps", 0.01);
                Drive(s.Mount, "Umbilical", 0.01);
                Drive(s.Sqd, "Slew", 0);
                Drive(s.Sqd, "Deck", 1);
                Drive(s.Sqd, "Plate", 0);
                OpenArms(v);
                s.Step = 1;
                s.Status = "pad connected";
            }
            if (s.Step == 1 && tm <= CountdownSeconds - 0.5)
            {
                Drive(s.Mount, "Clamps", 0);
                Drive(s.Mount, "Umbilical", 0);
                s.Step = 2;
            }
            // deluge: the flame trench (bottom) first, the mount's top deck a moment later (Flight 14)
            if (s.Step == 2 && tm <= 5)
            {
                if (s.Mount != null && !NoWater) PadEffects.Set(s.Mount, "pad_trench", true);
                s.Step = 3;
                s.Status = "deluge: trench";
                Log.Info($"'{v.Id}': PADB T-5 deluge (trench)");
            }
            if (s.Step == 3 && tm <= 4.4)
            {
                if (s.Mount != null && !NoWater) PadEffects.Set(s.Mount, "pad_deluge", true);
                s.Step = 4;
                s.Status = "deluge: trench + deck";
                // the tower's invisible shapes on the arms as they are drawn: in a loaded game they stand where the save's rest pose had them until a clip moves (S61 14:29:09: 10 of 43, 2.6 m off)
                if (Tower.MechazillaOf(v) is { } arms) Log.Info($"'{v.Id}': PADB arms re-posed ({Tower.ReapplyClips(arms)} clips, {Tower.ForceColliderRefresh(v)} shapes) before the ignition");
                Log.Info($"'{v.Id}': PADB deluge (deck)");
            }
            // ignition: the ascent autopilot's Super Heavy start-up (centre, inner ring, outer ring); everything on the
            // pad stays connected
            if (s.Step == 4 && tm <= 3 && tm > -20 && !ArmsClear(v)) s.Status = "waiting for the chopsticks to open";
            else if (s.Step == 4 && tm <= 3)
            {
                if (!ArmsClear(v)) { s.T0 = double.NaN; s.Status = "the chopsticks did not open - countdown stopped"; Econ.Money.Say($"'{v.Id}' stays on the pad: the tower's arms did not open.", false); Crew.BoardOps.TellOff(v); if (s.Mount != null) { PadEffects.Set(s.Mount, "pad_trench", false); PadEffects.Set(s.Mount, "pad_deluge", false); } Log.Warn($"'{v.Id}': PADB {s.Status}"); return; }
                s.Step = 5;
                s.IgnitionAt = now;
                s.Status = "ignition";
                var ap = Autopilots.For(v);
                bool ok = ap.Engage(DriverKind.Ascent);
                Log.Info($"'{v.Id}': PADB T-3 ignition - ascent {(ok ? "engaged" : "refused: " + ap.Ascent.Status)}");
                if (!ok) { s.T0 = double.NaN; s.Status = "ascent refused: " + ap.Ascent.Status; Crew.BoardOps.TellOff(v); }
            }
            if (s.Step == 5)
            {
                // KSA reports every nozzle of the stack as lit from the first instant (10-09: "39 burning" 0.1 s after
                // ignition): go by the start-up schedule instead - outer ring at +1.2 s, ~0.8 s more to full thrust
                var (thrust, _, burning) = Thrust(v);
                const double FullThrustAfter = 0.6;   // the ship QD goes as the inner ring lights; the whole release ~3 s (user 10-09)
                if (burning > 0 && now - s.IgnitionAt >= FullThrustAfter)
                {
                    s.Step = 6;
                    s.FullAt = now;
                    s.Status = "engines at 100 %";
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"'{v.Id}': PADB engines at 100 % ({burning} burning, {thrust / 1e6:0.0} MN) {now - s.IgnitionAt:0.0} s after ignition"));
                }
                else if (burning == 0 && now - s.IgnitionAt > 10 && !s.ToldDead)
                {
                    // held as long as nothing burns; should they light after all, it goes on from here: never a stack left on the mount with its engines lit
                    s.ToldDead = true;
                    s.Status = "no ignition - hold";
                    Log.Warn($"'{v.Id}': PADB no engines burning 10 s after ignition - held until they do");
                    Econ.Money.Say($"'{v.Id}' stays on the pad: no engine lit.", false);
                }
            }
            // 1-2 s at full thrust, then the ship QD: plate / hoses first, then the arm swings away (fast)
            if (s.Step == 6 && now - s.FullAt >= HoldSeconds)
            {
                Drive(s.Sqd, "Plate", 1);
                s.Step = 7;
                s.SqdAt = now;
                s.Status = "ship QD disconnecting";
                Log.Info($"'{v.Id}': PADB ship QD disconnect");
            }
            if (s.Step == 7 && now - s.SqdAt >= 0.25)
            {
                Drive(s.Sqd, "Deck", 0);
                Drive(s.Sqd, "Slew", 1);
                s.Step = 8;
                s.SqdAt = now;
                s.Status = "ship QD arm retracting";
                Log.Info($"'{v.Id}': PADB ship QD arm swings away");
            }
            // the arm nearly clear: booster QDs off, the hold-down clamps about a second later
            if (s.Step == 8 && now - s.IgnitionAt >= 1.2)       // full thrust: BQDs off
            {
                Drive(s.Mount, "Umbilical", 1);
                s.Step = 9;
                s.BqdAt = now;
                s.Status = "booster QDs retracting";
                Log.Info($"'{v.Id}': PADB booster QDs retract");
            }
            if (s.Step == 9 && now - s.BqdAt >= 0.2)
            {
                Drive(s.Mount, "Clamps", 1);
                s.Step = 10;
                s.RetractAt = now;
                s.Status = "hold-down clamps retracting";
                Log.Info($"'{v.Id}': PADB hold-down clamps retract");
            }
            if (s.Step == 10)
            {
                double c = Tower.Current(s.Mount!, "Clamps"), b = Tower.Current(s.Mount!, "Umbilical");
                // released as soon as the clamps are clear of the booster (3/4 of their travel), not fully stowed
                bool clear = (double.IsNaN(c) || c > 0.75) && (double.IsNaN(b) || b > 0.75);
                if (clear || now - s.RetractAt > 2.0)
                {
                    s.Step = 11;
                    s.Status = "release";
                    bool ok = SetDecoupler(v, s.Mount, true, true);
                    Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"'{v.Id}': PADB release (clamps {c:0.00}, BQD {b:0.00}) - mount decoupler {(ok ? "fired" : "NOT FOUND")}"));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"PADB sequence: {ex.Message}");
        }
    }

    /// <summary>Both chopsticks stand wide open (or the tower has none).</summary>
    internal static bool ArmsClear(Vehicle v)
    {
        if (Tower.MechazillaOf(v) is not { } mz) return true;
        foreach (string c in new[] { "ArmLeft", "ArmRight" }) if (Tower.Current(mz, c) > GroundCrew.ArmsLogic.LaunchOpen + 0.03) return false;          // no such clip: NaN, nothing to wait for
        return true;
    }

    private static bool Done(Part? p, string clip, double at)
    {
        if (p == null) return true;
        double c = Tower.Current(p, clip);
        return double.IsNaN(c) || c >= at;
    }

    /// <summary>Main engines: total thrust (N), whether all 33 burn at >= 95 % of their rated thrust, and how many
    /// burn (RCS-sized jets ignored).</summary>
    internal static (double thrust, bool full, int burning) Thrust(Vehicle v)
    {
        double total = 0;
        int burning = 0, atFull = 0;
        var nozzles = v.Parts?.RocketNozzles;
        if (nozzles == null) return (0, false, 0);
        var en = nozzles.ModulesAndAllStates.GetEnumerator();
        while (en.MoveNext())
        {
            var cur = en.Current;
            RocketNozzleState st = cur.State;
            double f = st.Performance.TotalThrust;
            // KSA fills the performance of idle nozzles too: only the ones whose exhaust is lit burn
            if (cur.FxState.VolumetricExhaust?.IsActive != true || st.ThrustFraction < 0.01 || !(f > 50_000)) continue;
            burning++;
            total += f;
            if (st.ThrustFraction >= 0.95) atFull++;
        }
        bool full = burning >= 33 && atFull >= burning;
        return (total, full, burning);
    }

    /// <summary>Every vehicle each frame: once the pad has been staged off its rocket, open the hold-downs.</summary>
    public static void CheckRelease(Vehicle v)
    {
        if (!States.TryGetValue(v, out var s) || double.IsNaN(s.T0) || s.Released || s.Step < 11 || s.Step >= 20 || s.Mount == null) return;
        try
        {
            bool still = false;
            foreach (Part p in v.Parts.Parts)
                if (ReferenceEquals(p, s.Mount)) { still = true; break; }
            if (still) return;
            s.Released = true;
            Drive(s.Mount, "Clamps", 1);
            Drive(s.Mount, "Umbilical", 1);
            s.Status = "liftoff";
            s.LiftoffAt = KsaBridge.Now;
            HlsScreens.LiftoffAt = KsaBridge.Now;
            Econ.Fleet.Liftoff(v.Id);
            Radio.RadioOps.Say("liftoff");
            PartFailureLog.Watch(v);     // CONTACT lines: which of the stack's parts touches the pad
            Log.Info($"'{v.Id}': PADB liftoff - the vehicle left the launch mount");
        }
        catch (Exception ex)
        {
            Log.Warn($"PADB release: {ex.Message}");
        }
    }
}
