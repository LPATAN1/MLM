using System;
using System.Collections.Generic;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static class Separation
{
    internal sealed class Separated
    {
        public Vehicle Vehicle = null!;
        public string From = "";
        public double Time;
    }

    private static readonly List<Separated> _recent = new();
    private static readonly List<Action> _pending = new();

    public static IReadOnlyList<Separated> Recent => _recent;

    /// <summary>Called from Vehicle.Split's postfix.</summary>
    private static readonly Dictionary<Vehicle, (double time, int count)> _splits = new();

    public static void OnSplit(Vehicle original, Vehicle created)
    {
        // a satellite out of the PEZ: not a stage
        if (Starlink.OnSplit(original, created) || Payload.PayloadDeploy.OnSplit(original, created)) return;
        if (GroundCrew.GroundOps.Quiet) return;            // the arms take a stage off the stack: nobody flies
        double now = KsaBridge.Now;
        if (_splits.TryGetValue(original, out var prev) && now - prev.time < 0.5) _splits[original] = (prev.time, prev.count + 1);
        else _splits[original] = (now, 1);
        LaunchSites.Inherit(original, created);
        Trailer.OnSplit(original, created);
        Autopilots.TryGet(original, out var parent);
        bool ascent = parent != null && parent.DriverKind == DriverKind.Ascent;
        bool recover = parent != null && parent.Landing.RecoverArmed(original, created);   // both pieces: the hook runs after the split
        bool pilotFlew = Program.ControlledVehicle == original || Program.ControlledVehicle == created;
        if (!ascent && !recover) return;

        var (upper, lower) = Order(original, created);
        bool lowerHasEngines = KsaBridge.EngineCount(lower) > 0;
        Log.Info($"'{original.Id}' separated: upper stage '{upper.Id}', lower stage '{lower.Id}'{(lowerHasEngines ? " (engines)" : "")}");

        if (ascent && lowerHasEngines && StarshipControl.IsBooster(lower)) Radio.RadioOps.Apart(upper, lower);
        // V3 hot staging: the Super Heavy's centre 3 NEVER go out - they stay lit at low power while the ship separates,
        // then the booster flips straight away on 13 for the boostback
        bool superHeavy = lowerHasEngines && recover && StarshipControl.IsBooster(lower);
        if (superHeavy)
        {
            try
            {
                var (keep, at) = EngineModes.Parting(Config.Current.Starship.HotStagingThrottle);
                EngineModes.HoldAfterParting(lower);
                EngineModes.Set(lower, keep, light: true);
                Autopilots.For(lower).Control.SetEngine(true, at);
                Log.Info($"'{lower.Id}': Super Heavy keeps {EngineModes.Name(keep)} lit at {at * 100:0}% through the separation");
            }
            catch (Exception ex) { Log.Debug($"separation: keeping the centre engines failed: {ex.Message}"); }
        }
        // any other booster stops at once (its engines were copied burning): nothing automatic unless recovery is armed
        else if (lowerHasEngines)
        {
            try { Autopilots.For(lower).Control.SetEngine(false, 0); } catch (Exception ex) { Log.Debug($"separation: engine cut failed: {ex.Message}"); }
        }

        _pending.Add(() =>
        {
            // a vehicle breaking apart (many splits at once) is an explosion, not staging: nothing is handed over
            if (_splits.TryGetValue(original, out var sp) && sp.count > 2)
            {
                Log.Info($"'{original.Id}' broke up ({sp.count} pieces): no stage hand-over");
                return;
            }
            // ASCENT continues on the upper stage
            if (ascent)
            {
                if (lower == original && parent != null && parent.DriverKind == DriverKind.Ascent)
                    parent.Disengage("stage separated: booster released to the pilot");
                if (!upper.IsDisposed && upper == created)
                {
                    var uap = Autopilots.For(upper);
                    if (parent != null) uap.Landing.CopyTargetFrom(parent.Landing);
                    // the hot staging the stack did: the ship still lights its vacuum Raptors
                    if (parent != null && !double.IsNaN(parent.Staging.LastHotStaging)) uap.Staging.HotStagedAt(parent.Staging.LastHotStaging);
                    if (uap.Engage(DriverKind.Ascent))
                    {
                        if (parent != null) uap.Ascent.Guidance.ContinueFrom(parent.Ascent.Guidance);
                        Log.Info($"'{upper.Id}': ASCENT continues on the upper stage");
                        if (!double.IsNaN(uap.Staging.LastHotStaging))
                        {
                            var (nx, ne, nn) = KsaBridge.NextSequence(upper);
                            Log.Info($"'{upper.Id}': hot-staged ship: auto-stage {(uap.Staging.Armed ? "on" : "OFF")}, next sequence {(nx ? nn.ToString() : "none")} (engines {ne}), vacuum Raptors in {Config.Current.Starship.VacuumLightDelay:0.0} s");
                        }
                    }
                    else Log.Warn($"'{upper.Id}': could not continue ASCENT on the upper stage: {uap.Ascent.Status}");
                }
                if (pilotFlew && !upper.IsDisposed && Program.ControlledVehicle != upper)
                {
                    try { Program.GetMainCamera().SetFollow(upper, tidalLocking: true, changeControl: true); }
                    catch (Exception ex) { Log.Debug($"separation: control switch failed: {ex.Message}"); }
                }
            }

            if (!lowerHasEngines || lower.IsDisposed) return;
            if (recover && parent != null)
            {
                var bap = Autopilots.For(lower);
                bap.Landing.CopyTargetFrom(parent.Landing);
                double delay = superHeavy ? Config.Current.Starship.BoosterLandDelay : parent.Landing.SeparationDelay;
                bap.Landing.PendingEngageAt = KsaBridge.Now + delay;
                Autopilots.MarkActive(bap);
                parent.Landing.RecoverBoosterOnSeparation = false;
                parent.Landing.RecoverOptOut = true;          // once: the ship that flies on has no booster left to recover
                Log.Info($"'{lower.Id}': separated booster armed for recovery (LAND in {delay:0.0} s)");
            }
            else
            {
                _recent.RemoveAll(x => x.Vehicle.IsDisposed || x.Vehicle == lower);
                _recent.Insert(0, new Separated { Vehicle = lower, From = original.Id, Time = KsaBridge.Now });
                if (_recent.Count > 6) _recent.RemoveAt(_recent.Count - 1);
                Log.Info($"'{lower.Id}': booster released to the pilot (engines off, no autopilot)");
            }
        });
    }

    /// <summary>Runs the deferred separation actions (UI frame).</summary>
    public static void Update()
    {
        if (_pending.Count > 0)
        {
            var list = _pending.ToArray();
            _pending.Clear();
            foreach (var a in list)
            {
                try { a(); } catch (Exception ex) { Log.Error("separation hand-over failed", ex); }
            }
        }
        _recent.RemoveAll(x => x.Vehicle.IsDisposed);
    }

    /// <summary>(upper, lower): the piece further forward along the stack's thrust axis is the upper stage.</summary>
    private static (Vehicle upper, Vehicle lower) Order(Vehicle a, Vehicle b)
    {
        try
        {
            Vec3 axis = KsaBridge.ThrustAxis(a);
            Vec3 pa = KsaBridge.V(a.Orbit.StateVectors.PositionCci);
            Vec3 pb = KsaBridge.V(b.Orbit.StateVectors.PositionCci);
            double d = Vec3.Dot(pb - pa, axis);
            if (System.Math.Abs(d) > 0.5) return d > 0 ? (b, a) : (a, b);
        }
        catch
        {
        }
        // no geometry: the lighter piece is the upper stage
        return a.TotalMass <= b.TotalMass ? (a, b) : (b, a);
    }
}
