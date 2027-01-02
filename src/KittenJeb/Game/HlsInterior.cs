using System;
using System.Collections.Generic;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Deformation;

namespace KittenJeb.Game;

/// <summary>
/// The HLS V3 interior (tools/hls/iva.py, iva_decks.py) and its "interior view" (user 10-30: a button to see inside,
/// the walls off). KSA draws a part model marked Internal only with the camera in IVA (PartModel.AddInstance), so the
/// interior costs nothing from outside. Interior view ON: the interior's models are drawn in every view (their
/// templates' Internal off) and the nose's skin, window frames and dark lining are not drawn (a cutaway); OFF: as KSA.
/// </summary>
internal static class HlsInterior
{
    public static bool View { get; private set; }

    private const string InteriorPrefix = "KJHLS_IVA_";
    // the nose's outer skin round the decks (PartModelDynamic, no Internal flag of their own): skipped while viewing
    private static readonly HashSet<string> CutawayDynamic = new(StringComparer.Ordinal)
    {
        "KJHLS_NOSE_Body_M0_Model", "KJHLS_NOSE_Body_M1_Model", "KJHLS_NOSE_Body_M2_Model", "KJHLS_WIN_M0_Model",
        "KJHLS_NOSE_Anim1_M0_Model",
    };
    // static models hidden the KSA way while viewing (Internal on: drawn only in IVA)
    private static readonly HashSet<string> CutawayStatic = new(StringComparer.Ordinal) { "KJHLS_ELV_Lining_M0_Model" };

    public static void Apply(Harmony harmony)
    {
        try
        {
            harmony.Patch(AccessTools.Method(typeof(LightModule), nameof(LightModule.UpdateRenderData)), prefix: new HarmonyMethod(typeof(HlsInterior), nameof(CabinLightPrefix)));
        }
        catch (Exception ex) { Log.Error("HLS interior: light hook failed", ex); }
        try
        {
            var add = AccessTools.Method(typeof(PartModelDynamic), "AddInstance",
                new[] { typeof(PartModelDynamic.PerInstanceData), typeof(PerInstanceDent), typeof(IViewport), typeof(int) });
            if (add != null) harmony.Patch(add, prefix: new HarmonyMethod(typeof(HlsInterior), nameof(DynamicAddPrefix)));
            Log.Info($"HLS interior: cutaway hook {(add != null ? "on" : "MISSING")}");
        }
        catch (Exception ex)
        {
            Log.Error("HLS interior: hooking failed", ex);
        }
    }

    private static bool DynamicAddPrefix(PartModelDynamic __instance) =>
        !View || __instance.Template == null || !CutawayDynamic.Contains(__instance.Template.Key);

    private static bool _drawn;

    /// <summary>
    /// The cabin's lights only while the interior is seen: KSA's lights have no shadows, at the strength the decks need (user 11-03:
    /// "brillan pero no alumbran") they would go through the hull and light the ship from outside.
    /// </summary>
    private static bool CabinLightPrefix(LightModule __instance, IViewport viewport)
    {
        if (__instance.TemplateId.StartsWith("KJ_ROVER_", StringComparison.Ordinal)) return Rover.RoverOps.Lit(__instance, viewport);
        if (!__instance.TemplateId.StartsWith("KJHLS_", StringComparison.Ordinal)) return true;
        if (__instance.TemplateId.StartsWith("KJHLS_IVA_Light", StringComparison.Ordinal) && !(View || _drawn || viewport.Mode == CameraMode.IVA)) return false;
        return HlsLights.Apply(__instance);
    }

    /// <summary>The cutaway button: interior drawn, the nose's skin left out.</summary>
    public static void SetView(bool on)
    {
        View = on;
        ApplyTemplates();
        Log.Info($"HLS interior view {(on ? "ON (interior drawn, nose skin off)" : "OFF")}");
    }

    /// <summary>The interior drawn in every view without the cutaway (a kitten walking inside, first person).</summary>
    public static void SetDrawn(bool on)
    {
        if (on == _drawn) return;
        _drawn = on;
        ApplyTemplates();
        Log.Info($"HLS interior {(on ? "drawn (a kitten inside)" : "only from the seats again")}");
    }

    /// <summary>The interior is in this view's picture.</summary>
    public static bool Seen(IViewport vp) => View || _drawn || vp.RendersInterior();

    private static bool? _oldSuits;
    private static int _look;

    /// <summary>The two suits and helmets that are part of the ship's own interior model: only with our suits off (HungSuits hangs ours in their place).</summary>
    public static void OldSuits(bool on)
    {
        if (_oldSuits == on || _oldSuits == null && _look++ % 60 != 0) return;       // no HLS seen yet: looked for now and then
        foreach (PartModel pm in PartModel.Instances)
            if (pm.Template is { Key: "KJHLS_IVA_Suit_M0_Model" or "KJHLS_IVA_Helmet_M0_Model" } t)
            {
                t.RayTracing = on ? PartModelModule.RaytracingMode.Disabled : PartModelModule.RaytracingMode.ShadowProxy;       // a shadow proxy is never drawn
                _oldSuits = on;
            }
    }

    private static void ApplyTemplates()
    {
        try
        {
            foreach (PartModel pm in PartModel.Instances)
            {
                string id = pm.Template?.Key ?? "";
                if (id.StartsWith(InteriorPrefix, StringComparison.Ordinal)) pm.Template!.Internal = !(View || _drawn);
                else if (CutawayStatic.Contains(id)) pm.Template!.Internal = View;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS interior: {ex.Message}");
        }
    }
}
