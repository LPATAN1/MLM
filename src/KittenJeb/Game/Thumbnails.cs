using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering;
using KSA.Rendering.Thumbnails;

namespace KittenJeb.Game;

internal static class Thumbnails
{
    public static bool Install(Harmony h)
    {
        var m = AccessTools.Method(typeof(ThumbnailCreator), nameof(ThumbnailCreator.AddPart), new[] { typeof(ThumbnailPart), typeof(PartTemplate) });
        if (m == null) { Log.Warn("thumbnails: ThumbnailCreator.AddPart not found, part icons as KSA draws them"); return false; }
        h.Patch(m, postfix: new HarmonyMethod(typeof(Thumbnails), nameof(AddPartPostfix)));
        return true;
    }

    private static void AddPartPostfix(ThumbnailPart inRoot)
    {
        try
        {
            if (inRoot.Children == null) return;
            foreach (ThumbnailPart child in new List<ThumbnailPart>(inRoot.Children))
            {
                PartTemplate? t = child.Template;
                if (t == null) continue;
                AddOtherModels(inRoot, child, t);
                foreach (TransformDataReference<SubPartTemplate> nested in t.SubPartInstances)   // KSA 6067
                {
                    var n = new ThumbnailPart(child, nested);
                    child.AddChild(n);
                    if (n.Template != null) AddOtherModels(child, n, n.Template);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"thumbnails: {ex.Message}");
        }
    }

    /// <summary>Every model of t that KSA's entry did not keep, as a sibling of that entry with the same placement.</summary>
    private static void AddOtherModels(ThumbnailPart parent, ThumbnailPart entry, PartTemplate t)
    {
        foreach (var c in t.Components)
        {
            ThumbnailPart? extra = null;
            if (c is PartModelModule.Template st)
            {
                if (st.Internal) continue;
                var model = PartModel.Get(st);
                if (model == entry.Model) continue;
                extra = new ThumbnailPart(parent) { Template = t, Model = model };
            }
            else if (c is PartModelDynamicModule.Template dt)
            {
                var model = PartModelDynamic.Get(dt);
                if (model == entry.ModelDynamic) continue;
                extra = new ThumbnailPart(parent) { Template = t, ModelDynamic = model };
            }
            if (extra == null) continue;
            extra.Transform = entry.Transform;
            parent.AddChild(extra);
        }
    }
}
