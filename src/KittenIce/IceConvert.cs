using System;
using System.Collections.Generic;
using HarmonyLib;
using KSA;

namespace KittenIce;

/// <summary>
/// Every tank part of every mod drawn with KSA's "dynamic" part models, the only ones with per-part data the ice shader
/// can read (what tools/ksp2ksa/fix_ice_dynamic.py does by hand for the Starship hulls, here at load time for all of
/// them). Runs once KSA has attached the game data (the Tank components) to the part templates and before it builds the
/// part models. The subpart count does not change, so saved vehicles still load.
/// </summary>
internal static class IceConvert
{
    /// <summary>Templates (full parts) whose models we made dynamic: no KSA frost on them (theirs ignores the substance).</summary>
    public static volatile HashSet<PartTemplate> Converted = new();
    private static bool _done;

    public static bool Install(Harmony h)
    {
        // KSA 6067: AttachGameData is gone (XML Patch merge); LoadAll ends with every part template loaded and merged
        var m = AccessTools.Method(typeof(ModLibrary), nameof(ModLibrary.LoadAll));
        if (m == null) { Log.Error("ModLibrary.LoadAll not found: only the Starship hulls get ice"); return false; }
        h.Patch(m, postfix: new HarmonyMethod(typeof(IceConvert), nameof(Postfix)));
        var next = AccessTools.Method(typeof(ModLibrary), "AssignDefaults");
        if (next == null) Log.Error("ModLibrary.AssignDefaults not found: the ship's nose section may stay clean");
        else h.Patch(next, postfix: new HarmonyMethod(typeof(IceConvert), nameof(ConvertWorn)));
        return true;
    }

    private static void Postfix()
    {
        try { Run(); } catch (Exception ex) { Log.Error("tank conversion", ex); }
    }

    private static void Run()
    {
        if (_done) return;
        _done = true;
        if (AccessTools.Field(typeof(ModLibrary), "AllParts")?.GetValue(null) is not SerializedCollection<PartTemplate> all)
        {
            Log.Error("ModLibrary.AllParts not found: only the Starship hulls get ice");
            return;
        }
        var converted = new HashSet<PartTemplate>();
        int parts = 0, models = 0;
        foreach (PartTemplate t in all.GetList())
        {
            // the measured parts (Starship hulls) were made dynamic by hand, hull only: their tiles etc. stay as they are
            if (t.IsSubPart || !HasTank(t) || PartDefs.Get(t.Id) != null) continue;
            int n = Convert(t);
            foreach (TransformDataReference<SubPartTemplate> sub in t.SubPartInstances)
            {
                PartTemplate? st = null;
                try { st = sub.Value; } catch { }
                if (st != null) n += Convert(st);
            }
            if (n > 0) { converted.Add(t); parts++; models += n; }
        }
        converted.UnionWith(Converted);
        Converted = converted;
        Log.Info($"tank parts made dynamic: {parts} ({models} models)");
    }

    /// <summary>The ship's nose section, for its wear (WearShader): it has no tank. StarMap starts the mods while LoadAll is running (log of 12-26), so
    /// the postfix above never runs: this goes after the step that follows it, before the part models are built, and once at the start in case that one
    /// is missed (a second time changes nothing).</summary>
    public static void ConvertWorn()
    {
        try
        {
            if (AccessTools.Field(typeof(ModLibrary), "AllParts")?.GetValue(null) is not SerializedCollection<PartTemplate> all) { Log.Error("wear: ModLibrary.AllParts not found"); return; }
            var converted = new HashSet<PartTemplate>(Converted);
            int seen = 0;
            foreach (PartTemplate t in all.GetList())
            {
                if (t.IsSubPart || PartDefs.Get(t.Id) != null || Wear.KindOf(t.Id) < 0) continue;
                seen++;
                int n = Convert(t);
                foreach (TransformDataReference<SubPartTemplate> sub in t.SubPartInstances)
                {
                    PartTemplate? st = null;
                    try { st = sub.Value; } catch { }
                    if (st != null) n += Convert(st);
                }
                if (n == 0) continue;
                converted.Add(t);
                Log.Info($"wear: {t.Id} made dynamic ({n} models)");
            }
            Converted = converted;
            if (seen == 0) Log.Info("wear: the ship's pieces are not loaded yet");
        }
        catch (Exception ex) { Log.Error("wear conversion", ex); }
    }

    private static bool HasTank(PartTemplate t)
    {
        foreach (var c in t.Components) if (c is Tank.TemplateData { Tank: not null }) return true;
        return false;
    }

    /// <summary>Static part models of one template to dynamic ones (same mesh, same material).</summary>
    private static int Convert(PartTemplate t)
    {
        int n = 0;
        var list = t.Components;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] is not PartModelModule.Template pm || pm.Internal || pm.Terrain || pm.Mesh == null) continue;
            list[i] = new PartModelDynamicModule.Template { Key = pm.Key, Mesh = pm.Mesh, Material = pm.Material };
            PartModelModule.Template.RayTracers.Remove(pm);
            n++;
        }
        return n;
    }
}
