using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using KSA;

namespace KittenIce;

/// <summary>
/// Puts each iced part's packed ice into the Temperature / TfiThickness KSA sends with its dynamic models.
/// PartTreeRenderData fills those from FxTemperature (RefreshSimDrivenDynamicSlots, every frame) and copies them into
/// the instance data in ComposeDynamic: a prefix there overwrites them for our parts just before they are sent.
/// (Not a patch of the small private ReadFxTemperature: the JIT may inline it into its callers.)
/// </summary>
internal static class IceRender
{
    private static FieldInfo? _batches, _parts, _temps, _tfis, _wets, _flags, _count, _model;
    public static int Written;

    public static bool Install(Harmony h)
    {
        var t = typeof(PartTreeRenderData);
        var batch = AccessTools.Inner(t, "DynamicBatch");
        _batches = AccessTools.Field(t, "_dynamicBatches");
        if (batch != null)
        {
            _parts = AccessTools.Field(batch, "Parts");
            _temps = AccessTools.Field(batch, "Temperatures");
            _tfis = AccessTools.Field(batch, "TfiThicknesses");
            _wets = AccessTools.Field(batch, "Wetness");
            _flags = AccessTools.Field(batch, "StateBitFlags");
            _count = AccessTools.Field(batch, "Count");
            _model = AccessTools.Field(batch, "Model");
        }
        var compose = AccessTools.Method(t, "ComposeDynamic");
        if (_batches == null || _parts == null || _temps == null || _tfis == null || _wets == null || _flags == null || _count == null || compose == null)
        {
            Log.Error("PartTreeRenderData dynamic batches not found: no ice drawn");
            return false;
        }
        h.Patch(compose, prefix: new HarmonyMethod(typeof(IceRender), nameof(ComposePrefix)));
        return true;
    }

    private static void ComposePrefix(PartTreeRenderData __instance)
    {
        var map = IceSystem.RenderMap;
        var converted = IceConvert.Converted;
        var worn = Wear.Map;
        if (map.Count == 0 && converted.Count == 0) return;
        try
        {
            if (_batches!.GetValue(__instance) is not IList list) return;
            foreach (object? b in list)
            {
                if (b == null) continue;
                int n = (int)_count!.GetValue(b)!;
                if (n <= 0) continue;
                var parts = (Part[])_parts!.GetValue(b)!;
                var temps = (float[])_temps!.GetValue(b)!;
                var tfis = (float[])_tfis!.GetValue(b)!;
                var wets = (float[])_wets!.GetValue(b)!;
                var flags = (int[])_flags!.GetValue(b)!;
                int surf = worn.Count > 0 && _model?.GetValue(b) is PartModelDynamic model ? Wear.Surface(model) : 0;
                for (int i = 0; i < n && i < parts.Length; i++)
                {
                    Part? p = parts[i];
                    if (p == null) continue;
                    // a decal over the hull (the HLS legs' paint mesh): no frost at all - the frost's fine procedural grain,
                    // invisible white on the white hull, showed on the black paint as white dots flickering like an untuned
                    // TV (user 10-28; KSA's own cold-tank frost and ours alike)
                    if (p.Id.Contains("Paint", StringComparison.Ordinal))
                    {
                        if (temps[i] < 0) temps[i] = 0;
                        tfis[i] = 0;
                        if (i < flags.Length) flags[i] &= 0xFFF;
                        continue;
                    }
                    Wear.Code wear = default;
                    bool hasWear = surf > 0 && worn.TryGetValue(p.FullPart, out wear);
                    if (!map.TryGetValue(p.FullPart, out var ice) || (ice.Body != null && ice.Body != p))
                    {
                        if (hasWear)
                        {
                            (temps[i], tfis[i], float w) = IceShader.WithWear(Wear.Bare.t, Wear.Bare.f, Wear.Bare.w, surf, Wear.Piece(p, wear.Kind), wear.Dose, wear.Seed);
                            if (i < wets.Length) wets[i] = w;
                            if (i < flags.Length) flags[i] = (flags[i] & 0xFFF) | Wear.Bare.flags;
                            Written++;
                            continue;
                        }
                        // a tank we made dynamic: KSA's own frost would cover it whole whatever it holds
                        if (converted.Contains(p.FullPart.Template) && temps[i] < 0) temps[i] = 0;
                        continue;
                    }
                    temps[i] = ice.PackedT;
                    tfis[i] = ice.PackedF;
                    if (i < wets.Length) wets[i] = ice.PackedW;
                    // KSA's own flags use the low bits (highlight, selection...); ours ride above bit 12
                    if (i < flags.Length) flags[i] = (flags[i] & 0xFFF) | ice.PackedFlags;
                    if (hasWear && ice.PackedT < 0)
                    {
                        (temps[i], tfis[i], float w) = IceShader.WithWear(ice.PackedT, ice.PackedF, ice.PackedW, surf, Wear.Piece(p, wear.Kind), wear.Dose, wear.Seed);
                        if (i < wets.Length) wets[i] = w;
                    }
                    else if (hasWear)
                    {
                        // the ice switched off
                        (temps[i], tfis[i], float w) = IceShader.WithWear(Wear.Bare.t, Wear.Bare.f, Wear.Bare.w, surf, Wear.Piece(p, wear.Kind), wear.Dose, wear.Seed);
                        if (i < wets.Length) wets[i] = w;
                        if (i < flags.Length) flags[i] = (flags[i] & 0xFFF) | Wear.Bare.flags;
                    }
                    Written++;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"compose: {ex.Message}");
        }
    }
}
