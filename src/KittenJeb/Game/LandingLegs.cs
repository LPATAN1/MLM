using System;
using System.Collections.Generic;
using HarmonyLib;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Landing legs: automatic deployment, and optional reinforcement.
///
/// KSA's stock legs carry no authored crash tolerance, so the game derives one from the part's density
/// (PartStructuralLimits.DeriveCrashTolerance). A light, mostly-empty leg ends up very weak, and with a heavy
/// vehicle the contact pressure breaks it even at walking speed. Setting PartTemplate.CrashTolerance on the
/// leg templates makes KSA use a realistic strength instead (it recomputes it from the template every time).
/// </summary>
internal static class LandingLegs
{
    private static readonly EditorTag LandingTag = new("Landing");
    private static readonly Dictionary<PartTemplate, double> Original = new();

    public static bool IsLeg(PartTemplate t) =>
        t.EditorTags.Contains(LandingTag) || t.Id.Contains("LandingLeg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sets (or restores, with NaN) the crash tolerance of every landing-leg template. Returns the count.</summary>
    public static int SetStrength(double pascals)
    {
        try
        {
            var field = AccessTools.Field(typeof(ModLibrary), "AllParts");
            if (field?.GetValue(null) is not SerializedCollection<PartTemplate> all) return 0;
            int n = 0;
            foreach (PartTemplate t in all.GetList())
            {
                if (!IsLeg(t)) continue;
                if (!Original.ContainsKey(t)) Original[t] = t.CrashTolerance;
                t.CrashTolerance = double.IsNaN(pascals) ? Original[t] : pascals;
                n++;
            }
            return n;
        }
        catch (Exception ex)
        {
            Util.Log.Error("could not adjust landing-leg strength", ex);
            return 0;
        }
    }

    private static readonly string[] StrongPacks = { "KJGSE_", ShipParts.V3, "KJHLS", "KJ_DEPOT", "KJ_CARGO" };

    /// <summary>
    /// Subparts of the Starship / tower packs get the parts' 1 GPa crash tolerance. KSA fails SUBPARTS on their own
    /// tolerance, derived from density when not authored: the old tower set chopstick arm piece A14 (it carries the landing rails)
    /// had 9 MPa and broke off under the caught booster (PARTFAIL log, 10-13 drop test; the 10-11 flights' tower splits).
    /// Returns the count.
    /// </summary>
    public static int StrengthenPackSubparts(double pascals = 1e9)
    {
        try
        {
            var field = AccessTools.Field(typeof(ModLibrary), "AllParts");
            if (field?.GetValue(null) is not SerializedCollection<PartTemplate> all) return 0;
            int n = 0;
            foreach (PartTemplate t in all.GetList())
            {
                // grid fins carry the caught booster's whole weight on their contact boxes: 316 t read 1.1-1.2e9 Pa and
                // broke them after 16 s resting on the rails (10-13 drop test, booster left to the physics)
                if (t.Id.Contains("GRIDFIN", StringComparison.OrdinalIgnoreCase) && ShipParts.IsStarship(t.Id) && t.CrashTolerance < 1e11)
                {
                    t.CrashTolerance = 1e11;
                    n++;
                    continue;
                }
                if (t is not SubPartTemplate) continue;
                bool ours = false;
                foreach (string pre in StrongPacks) if (t.Id.StartsWith(pre, StringComparison.Ordinal)) { ours = true; break; }
                if (!ours || t.CrashTolerance >= pascals) continue;
                t.CrashTolerance = pascals;
                n++;
            }
            return n;
        }
        catch (Exception ex)
        {
            Util.Log.Error("could not strengthen the pack subparts", ex);
            return 0;
        }
    }

    /// <summary>Deploys every deployable leg of the vehicle. Returns how many were told to deploy.</summary>
    public static int Deploy(Vehicle vehicle)
    {
        int n = 0;
        try
        {
            foreach (Part part in vehicle.Parts.Parts)
            {
                if (!IsLeg(part.Template)) continue;
                var mods = part.Modules.Get<KeyframeAnimationModule>();
                for (int i = 0; i < mods.Length; i++)
                {
                    var m = mods[i];
                    if (!m.ShowDeployRetract) continue;
                    if (m.TimeGoal < m.Shared.Duration)
                    {
                        m.TimeGoal = m.Shared.Duration;
                        n++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"leg deploy failed: {ex.Message}");
        }
        return n;
    }

    /// <summary>The legs by the pilot's command (user 11-04): they still come out by themselves for a landing. Not in with the ship
    /// standing on them, nor during a LAND. Returns "" or why not.</summary>
    public static string Retract(Vehicle vehicle)
    {
        if (KsaBridge.OnGround(vehicle)) return "standing on them";
        if (Modules.Autopilots.TryGet(vehicle, out var ap) && ap != null && ap.DriverKind == Modules.DriverKind.Landing) return "landing";
        foreach (Part part in vehicle.Parts.Parts)
        {
            if (!IsLeg(part.Template)) continue;
            var mods = part.Modules.Get<KeyframeAnimationModule>();
            for (int i = 0; i < mods.Length; i++)
                if (mods[i].ShowDeployRetract) mods[i].TimeGoal = 0;
        }
        Util.Log.Info($"'{vehicle.Id}': landing legs retracting (pilot)");
        return "";
    }

    /// <summary>"EXTENDED", "RETRACTED", "EXTENDING", "RETRACTING", or "" with no legs.</summary>
    public static string State(Vehicle vehicle)
    {
        bool any = false, goalOut = false, moving = false;
        vehicle.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList list);
        foreach (Part part in vehicle.Parts.Parts)
        {
            if (!IsLeg(part.Template)) continue;
            var mods = part.Modules.Get<KeyframeAnimationModule>();
            for (int i = 0; i < mods.Length; i++)
            {
                var m = mods[i];
                if (!m.ShowDeployRetract) continue;
                any = true;
                goalOut |= m.TimeGoal > 0;
                if (list != null) moving |= Math.Abs(list.GetModuleAndState(m).State.TimeCurrent - m.TimeGoal) > 1e-3f;
            }
        }
        return !any ? "" : moving ? (goalOut ? "EXTENDING" : "RETRACTING") : goalOut ? "EXTENDED" : "RETRACTED";
    }

    public static int Count(Vehicle vehicle)
    {
        int n = 0;
        try
        {
            foreach (Part part in vehicle.Parts.Parts) if (IsLeg(part.Template)) n++;
        }
        catch { }
        return n;
    }
}
