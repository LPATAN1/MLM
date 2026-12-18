using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Vehicles saved before their parts had life-support tanks (the HLS, 12-13: "Air: Out, Water: Out") load with the new
/// Air / Water tanks holding nothing: KSA gives a tank its substances when the editor assigns it (PartTree.ReconfigureTanks),
/// not when an old vehicle is loaded. Once per vehicle per session: every tank with an Air or Water role and no substance at
/// all gets KSA's own mix (LifeSupport.AirMix / WaterMix, as the editor would) and is filled; if the vehicle had such tanks,
/// its habitats' empty meal and canister stores are filled too (they came from the same old save). A tank that holds
/// anything, even 1 g, is never touched: a crew's consumption is never undone.
/// </summary>
internal static class LifeSupplyFix
{
    private static readonly HashSet<Vehicle> Seen = new();
    private static double _at;

    /// <summary>Main thread (Mod frame), every 3 s.</summary>
    public static void Update()
    {
        double now = Environment.TickCount64 / 1000.0;
        if (now - _at < 3) return;
        _at = now;
        if (Universe.CurrentSystem == null || !Universe.Rules.LifeSupport) return;
        Seen.RemoveWhere(v => v.IsDisposed);
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v.IsDisposed || Seen.Contains(v)) continue;
            Seen.Add(v);
            try { Fix(v); } catch (Exception ex) { Log.Debug($"life supplies '{v.Id}': {ex.Message}"); }
        }
    }

    private static void Fix(Vehicle v)
    {
        PartTree tree = v.Parts;
        var tanks = tree.Modules.Get<Tank>();
        var fixedTanks = new List<Tank>();
        foreach (Tank t in tanks)
        {
            if (t.Moles.Count != 0) continue;
            ReactantMix? mix = t.RoleAffinity.IsSet(ConsumerRole.Air) ? LifeSupport.AirMix
                             : t.RoleAffinity.IsSet(ConsumerRole.Water) ? LifeSupport.WaterMix : null;
            if (mix == null) continue;
            t.ConfigureFor(mix, recreateResourceManagers: true);   // KSA rebuilds the tree's resource managers (not public)
            fixedTanks.Add(t);
        }
        if (fixedTanks.Count == 0) return;
        foreach (Tank t in fixedTanks) t.Refill(tree.Moles);
        int habitats = 0;
        var moles = tree.Moles.States;
        foreach (Habitat h in tree.Modules.Get<Habitat>())
        {
            if (h.Suit != null || h.CountMeals(moles) != 0 || h.CountCanisters(moles) != 0) continue;
            h.RefillAll(tree.Moles);
            habitats++;
        }
        try { v.GetPhysicsStatesMutable().Props.RecomputeMassProperties(tree.SubstanceStores, tree.Moles.States); } catch { }
        PropTransfer.RecomputeSoon(v);
        LifeSupport.SumCrewTanks(tree, tree.Moles.States, null, out float air, out float water);
        Log.Info($"life supplies '{v.Id}': {fixedTanks.Count} life-support tank(s) had nothing in them (saved before they existed) - " +
                 $"filled: oxygen {air:0} kg, water {water:0} kg; {habitats} empty habitat store(s) filled");
    }
}
