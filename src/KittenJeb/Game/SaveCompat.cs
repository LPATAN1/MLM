using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Saved vehicles survive part updates. KSA rebuilds a saved part's sub-parts from the CURRENT part definition but then
/// walks the SAVED sub-part list by index (PartTree.Deserialize: SubParts[i] for every saved SubPartRef), so a part
/// that now has fewer sub-parts than when the vehicle was saved (a reconverted pack: RCS jets merged, a mesh split
/// differently) throws IndexOutOfRange and crashes the game on load. Before loading, saved sub-part lists longer than
/// the part now has are cut to its length; the dropped entries' saved state is discarded (KSA does the same with
/// save data that matches no module).
/// </summary>
internal static class SaveCompat
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(PartTree), "Deserialize", new[] { typeof(PartInstance), typeof(bool) });   // KSA 6067: + warnDroppedSubParts
            if (m == null)
            {
                Log.Warn("save compatibility: PartTree.Deserialize(PartInstance) not found");
                return;
            }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(SaveCompat), nameof(Prefix)));
            Log.Info("save compatibility: saved vehicles load after part updates");
        }
        catch (Exception ex)
        {
            Log.Error("save compatibility: hook failed", ex);
        }
    }

    private static void Prefix(PartInstance partInstance)
    {
        try
        {
            int cut = 0;
            var names = new HashSet<string>();
            Fix(partInstance, ref cut, names, 0);
            if (cut > 0)
                Log.Info($"save compatibility: {cut} saved sub-part(s) no longer in {string.Join(", ", names)} dropped (parts updated since the save)");
        }
        catch (Exception ex)
        {
            Log.Debug($"save compatibility: {ex.Message}");
        }
    }

    private static void Fix(PartInstance p, ref int cut, HashSet<string> names, int depth)
    {
        if (depth > 64) return;
        if (p.SubPartInstances is { Count: > 0 } saved)
        {
            int now = -1;
            try { now = p.GetTemplate().SubPartInstances.Count; } catch { }
            if (now >= 0 && saved.Count > now)
            {
                cut += saved.Count - now;
                names.Add(p.InstanceOf);
                saved.RemoveRange(now, saved.Count - now);
            }
            foreach (var s in saved) Fix(s, ref cut, names, depth + 1);
        }
        if (p.Children != null)
            foreach (var c in p.Children) Fix(c, ref cut, names, depth + 1);
    }
}
