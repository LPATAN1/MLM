using System;
using System.Reflection;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA builds a subpart's own subparts (a SubPart template may hold SubPart instances), but a part tree only registers
/// the modules of each part and of its FIRST-level subparts (PartTree.TransferPart, AddModulesAndStaticParts,
/// CreateFromNewSinglePart). Anything deeper had no model drawn, no collider, no animation: the the old tower parts Mechazilla's
/// chopstick arms hang from its trolley (part -> trolley -> arms) and were simply not there. This registers the deeper
/// levels the same way. Removal needs nothing: a transfer removes from the old tree whatever the new one holds.
/// </summary>
internal static class NestedSubparts
{
    private static FieldInfo? _noPrevious;
    private static FieldInfo? _statesDirtyOwner;
    public static int Registered;

    public static void Apply(Harmony harmony)
    {
        try
        {
            _noPrevious = AccessTools.Field(typeof(PartTree), "NoPreviousStates");
            _statesDirtyOwner = AccessTools.Field(typeof(Part), "StatesDirtyOwner") ?? AccessTools.Field(typeof(Part), "<StatesDirtyOwner>k__BackingField");
            MethodInfo? transfer = AccessTools.Method(typeof(PartTree), "TransferPart");
            MethodInfo? addAll = AccessTools.Method(typeof(PartTree), "AddModulesAndStaticParts");
            MethodInfo? single = AccessTools.Method(typeof(PartTree), nameof(PartTree.CreateFromNewSinglePart));
            int n = 0;
            if (transfer != null) { harmony.Patch(transfer, postfix: new HarmonyMethod(typeof(NestedSubparts), nameof(TransferPostfix))); n++; }
            if (addAll != null) { harmony.Patch(addAll, postfix: new HarmonyMethod(typeof(NestedSubparts), nameof(AddAllPostfix))); n++; }
            if (single != null) { harmony.Patch(single, postfix: new HarmonyMethod(typeof(NestedSubparts), nameof(SinglePostfix))); n++; }
            Log.Info($"nested subparts: {n}/3 hooks (deeper subparts get their models, colliders and animations)");
        }
        catch (Exception ex)
        {
            Log.Error("nested subparts: hooking failed - subparts inside subparts stay invisible", ex);
        }
    }

    /// <summary>Every subpart below the first level of `part` (children of its subparts, recursively).</summary>
    private static void ForDeep(Part part, Action<Part> action)
    {
        foreach (Part sp in part.SubParts)
            foreach (Part deep in sp.SubParts)
                Walk(deep, action);
    }

    private static void Walk(Part p, Action<Part> action)
    {
        action(p);
        foreach (Part c in p.SubParts) Walk(c, action);
    }

    private static void Register(PartTree tree, Part p, ModuleStateList? prev, bool states)
    {
        p.Tree = tree;
        p.StatesDirtyOwner = null;
        if (states) p.Modules.AddStatesInto(tree.States, prev ?? (ModuleStateList)_noPrevious!.GetValue(null)!);
        tree.Modules.AddFrom(p.Modules);
        Registered++;
    }

    private static void TransferPostfix(PartTree __instance, Part part, ModuleStateList prevStates, bool __result)
    {
        if (!__result) return;
        try { ForDeep(part, p => Register(__instance, p, prevStates, true)); }
        catch (Exception ex) { Log.Debug($"nested subparts (transfer): {ex.Message}"); }
    }

    // AddModuleStates runs after this over the whole Modules list: states come with it
    private static void AddAllPostfix(PartTree __instance)
    {
        try
        {
            foreach (Part part in __instance.Parts)
                ForDeep(part, p => Register(__instance, p, null, false));
        }
        catch (Exception ex) { Log.Debug($"nested subparts (rebuild): {ex.Message}"); }
    }

    private static void SinglePostfix(Part rootPart, PartTree __result)
    {
        try { ForDeep(rootPart, p => Register(__result, p, null, true)); }
        catch (Exception ex) { Log.Debug($"nested subparts (single): {ex.Message}"); }
    }
}
