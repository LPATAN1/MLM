using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KSA;
using KSA.Atmosphere.Rendering;
using KSA.Rendering;
using KSA.Rendering.Water.Rendering;

namespace KittenCam;

/// <summary>
/// The clouds' shadows on one feed's sea. KSA lays them for the main camera only (CloudRenderer.RenderWithCompute: "if (resources.IsMain)"), from where that camera is. A feed's sea read those: from the
/// control room the shadows of the clouds over the site hung still in front of a ship's camera, as if the ground did not move under a ship at 28 000 km/h (user 12-31).
/// The sea asks its CloudShadowsRenderer for two things: the layout and the set of a planet. So each feed has one of its own, with the main one's sampler, layout and empty set, and its own data;
/// nothing else is made (no screen images, no pipeline). The data of a picture is written once its clouds are laid, before the commands are handed to the GPU, as KSA does for the main view.
/// </summary>
internal sealed class SeaShade : IDisposable
{
    private static readonly string[] Shared = { "_renderer", "_frameCount", "_linearRepeatSampler", "_cloudShadowDescriptorSetLayout", "_noShadowData" };
    private static FieldInfo? _sets, _noise;
    private static FieldInfo[]? _shared;
    private static readonly ConditionalWeakTable<CloudShadowsRenderer, object> Ours = new();
    public static int Laid, Without;
    private static bool _failed;

    public readonly CloudShadowsRenderer Shadows;
    private readonly CloudRenderer _clouds;
    private readonly Dictionary<KeyHash, CloudShadowRenderData> _ready;           // what the sea may read: laid at least once
    private readonly Dictionary<KeyHash, CloudShadowRenderData> _all;
    private readonly int _frames;

    public static bool Install(Harmony h, Action stale)
    {
        try
        {
            Type t = typeof(CloudShadowsRenderer);
            _sets = AccessTools.Field(t, "PlanetToCloudShadowData") ?? throw new MissingFieldException("PlanetToCloudShadowData");
            _noise = AccessTools.Field(typeof(CloudRenderer), "_worleyNoise3dTarget") ?? throw new MissingFieldException("_worleyNoise3dTarget");
            _shared = Array.ConvertAll(Shared, n => AccessTools.Field(t, n) ?? throw new MissingFieldException(n));
            // the clouds were made again (a setting, a new system): what ours point at is gone
            _stale = stale;
            h.Patch(AccessTools.Method(t, "PopulatePlanets") ?? throw new MissingMethodException("PopulatePlanets"), prefix: new HarmonyMethod(typeof(SeaShade), nameof(PopulatePrefix)));
            Log.Info("feeds: their sea has the shadows of its own clouds");
            return true;
        }
        catch (Exception ex) { _failed = true; Log.Error("feeds: the sea keeps the main view's cloud shadows", ex); return false; }
    }

    private static Action? _stale;
    private static void PopulatePrefix(CloudShadowsRenderer __instance) { if (!Ours.TryGetValue(__instance, out _)) _stale?.Invoke(); }

    /// <summary>Null: as before, the main view's.</summary>
    public static SeaShade? Make(CloudShadowsRenderer main, CloudRenderer? clouds, int frames)
    {
        if (_failed || clouds == null) return null;
        try { return new SeaShade(main, clouds, frames); }
        catch (Exception ex) { _failed = true; Log.Error("feeds: the sea keeps the main view's cloud shadows", ex); return null; }
    }

    private SeaShade(CloudShadowsRenderer main, CloudRenderer clouds, int frames)
    {
        _clouds = clouds; _frames = frames;
        Shadows = (CloudShadowsRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CloudShadowsRenderer));
        foreach (FieldInfo f in _shared!) f.SetValue(Shadows, f.GetValue(main));
        _ready = new Dictionary<KeyHash, CloudShadowRenderData>();
        _sets!.SetValue(Shadows, _ready);
        Ours.Add(Shadows, this);
        Shadows.PopulatePlanets(clouds._planetToCloudRenderData, (RenderImage)_noise!.GetValue(clouds)!);
        _all = new Dictionary<KeyHash, CloudShadowRenderData>(_ready);
        _ready.Clear();
    }

    /// <summary>This picture's clouds are laid: their shadows from this camera.</summary>
    public void Lay(Celestial body, IViewport view, int frameIndex)
    {
        if (!_all.TryGetValue(body.Hash, out CloudShadowRenderData? data) || !_clouds._planetToCloudRenderData.TryGetValue(body.Hash, out CloudLayerRenderData[]? layers)) return;
        // no clouds of this view yet: a matrix of zeros would make holes in the sea
        if (!Array.TrueForAll(layers, l => l.GetWorldToCloud(view.ShaderSlot).M44 != 0)) { Without++; _ready.Remove(body.Hash); return; }
        if (_ready.TryAdd(body.Hash, data)) for (int i = 0; i < _frames; i++) data.UpdateCloudShadowsDynamicData(i, layers, view.ShaderSlot);
        else data.UpdateCloudShadowsDynamicData(frameIndex, layers, view.ShaderSlot);
        Laid++;
    }

    /// <summary>Only what is its own.</summary>
    public void Dispose()
    {
        foreach (CloudShadowRenderData d in _all.Values) try { d.Dispose(); } catch (Exception ex) { Log.Debug($"sea shade dispose: {ex.Message}"); }
        _all.Clear(); _ready.Clear();
    }
}
