using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Brutal.VulkanApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KittenCam;

/// <summary>
/// Engine plumes in the feeds. KSA's VolumetricExhaustRenderer is built for the main screen (its intermediate images
/// sized from Renderer.Extent, its compose step bound to the main image), and the secondary pass never calls it. Its
/// shaders work in UVs and image sizes, so each feed gets its OWN copy of the renderer, built at the feed's size
/// (Renderer.ExtentOverride) and without MSAA (GameSettings.SampleCountOverride: the compose then writes straight into
/// the feed's image instead of KSA's main-screen MSAA transparency buffers). Every frame the copy is handed the plumes
/// KSA gathered for the main camera (same ego origin as the feed, see Quality), and draws them where KSA's main pass
/// does: after the opaque scene, before the translucent pass.
/// </summary>
internal static class Plumes
{
    private sealed class Copy
    {
        public VolumetricExhaustRenderer Renderer = null!;
        public IDisposable? ColorCopy;
        public int W, H;
        public bool Stale;
    }

    private static readonly Dictionary<IViewport, Copy> Copies = new(ReferenceEqualityComparer.Instance);
    private static ConstructorInfo? _ctor;
    private static ConstructorInfo? _targetCtor;
    private static FieldInfo? _rendererField, _extentOverride;
    private static FieldInfo[] _shared = Array.Empty<FieldInfo>();
    private static FieldInfo? _maxInstances, _transColor, _transTransmittance, _offscreenPass, _instancesField, _countField;
    private static bool _failed;
    private static int _drawn, _built;

    public static bool Enabled => Settings.Current.FeedPlumes && !_failed && Quality.Enabled;

    public static string TakeStats()
    {
        string s = $"plumes {(Enabled ? "on" : _failed ? "FAILED" : "off")}: drawn {_drawn}, renderer copies {Copies.Count} (built {_built})";
        _drawn = _built = 0;
        return s;
    }

    public static bool Install(Harmony h)
    {
        try
        {
            Type t = typeof(VolumetricExhaustRenderer);
            _ctor = t.GetConstructors(BindingFlags.Public | BindingFlags.Instance)[0];
            _targetCtor = typeof(KSA.Rendering.RenderTarget).GetConstructors(BindingFlags.Public | BindingFlags.Instance)[0];
            _rendererField = AccessTools.Field(typeof(Program), "_renderer");
            _maxInstances = AccessTools.Field(t, "_maxInstanceCount");
            _transColor = AccessTools.Field(t, "_transparenciesColor");
            _transTransmittance = AccessTools.Field(t, "_transparenciesTransmittance");
            _offscreenPass = AccessTools.Field(t, "_offscreenPass");
            _instancesField = AccessTools.Field(t, "_instances");
            _countField = AccessTools.Field(t, "_instanceCount");
            // what KSA fills each frame for the main camera; the copy reads the same arrays and counts
            string[] names =
            {
                "_instanceFeaturePermutations", "_shapeLuts", "_blendedTemplates",
                "_instanceCount", "_transientSliceCount", "_blendedTemplateCount", "_shapeLutRowCount",
                "_hasRefractionInstances", "_currentAnimationTime", "_currentAtmosphericPressure",
            };
            var list = new List<FieldInfo>();
            foreach (string n in names)
            {
                FieldInfo? f = AccessTools.Field(t, n);
                if (f == null) throw new MissingFieldException(t.Name, n);
                list.Add(f);
            }
            _shared = list.ToArray();
            object? renderer = _rendererField?.GetValue(null);
            _extentOverride = renderer == null ? null : AccessTools.Field(renderer.GetType(), "ExtentOverride");
            if (_rendererField == null || _maxInstances == null || _transColor == null || _transTransmittance == null
                || _offscreenPass == null || _extentOverride == null || _instancesField == null || _countField == null)
                throw new MissingFieldException("VolumetricExhaustRenderer / Renderer internals");

            // a plume the main view does not see never reached the list the feeds take theirs from (user 12-28, in mission control: "en las camaras no se ven las plume")
            try { h.Patch(AccessTools.Method(typeof(VolumetricExhaustRenderer), "UpdatePendingPlumes", new[] { typeof(int), typeof(int) }), transpiler: new HarmonyMethod(typeof(Plumes), nameof(SeenTranspiler))); }
            catch (Exception ex) { Log.Error("plumes: the feeds show only those that the main view sees", ex); }
            h.Patch(AccessTools.Method(typeof(Program), "RebuildViewport"), postfix: new HarmonyMethod(typeof(Plumes), nameof(RebuildViewportPostfix)));
            h.Patch(AccessTools.Method(typeof(Program), "RebuildRenderer"), postfix: new HarmonyMethod(typeof(Plumes), nameof(RebuildRendererPostfix)));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("plumes: KSA internals not found, feeds without plumes", ex);
            _failed = true;
            return false;
        }
    }

    private static void Fail(string where, Exception ex)
    {
        _failed = true;
        Log.Error($"plumes switched off ({where})", ex);
    }

    private static volatile bool _feedsWatch;

    private static IEnumerable<CodeInstruction> SeenTranspiler(IEnumerable<CodeInstruction> code)
    {
        MethodInfo size = AccessTools.Method(typeof(Camera), nameof(Camera.GetObjectDiameterPixels)), outside = AccessTools.Method(typeof(Camera), nameof(Camera.IsSphereOutsideFrustum), new[] { typeof(double3), typeof(double) });
        int n = 0;
        foreach (CodeInstruction c in code)
        {
            if (c.Calls(size)) { n++; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Plumes), nameof(SizeForAll))) { labels = c.labels, blocks = c.blocks }; }
            else if (c.Calls(outside)) { n++; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Plumes), nameof(OutsideForAll))) { labels = c.labels, blocks = c.blocks }; }
            else yield return c;
        }
        if (n == 2) Log.Info("plumes: the feeds have those that the main view does not see"); else Log.Error($"plumes: {n} of 2 places found, the feeds show only those that the main view sees");
    }

    /// <summary>On the game's workers: no plume is too small or out of sight while a feed is open.</summary>
    public static double SizeForAll(Camera camera, double diameter, double distance) { double px = camera.GetObjectDiameterPixels(diameter, distance); return _feedsWatch ? Math.Max(px, 1) : px; }
    public static bool OutsideForAll(Camera camera, double3 at, double radius) => !_feedsWatch && camera.IsSphereOutsideFrustum(at, radius);

    private static void RebuildViewportPostfix(IViewport viewport)
    {
        if (Copies.TryGetValue(viewport, out Copy? c)) c.Stale = true;
    }

    private static void RebuildRendererPostfix()
    {
        foreach (Copy c in Copies.Values) c.Stale = true;
    }

    /// <summary>Once per frame, outside rendering: one renderer copy per open feed, at its current size.</summary>
    public static void Prepare()
    {
        _feedsWatch = Enabled && Feeds.Open.Count > 0;
        if (_failed) return;
        try
        {
            var drop = new List<IViewport>();
            foreach (var (vp, c) in Copies)
            {
                bool open = Enabled && Feeds.Open.Exists(f => ReferenceEquals(f.Viewport, vp));
                if (!open || c.Stale || vp.Size.X != c.W || vp.Size.Y != c.H) drop.Add(vp);
            }
            if (drop.Count > 0)
            {
                WaitIdle();   // the GPU may still be drawing with them
                foreach (IViewport vp in drop)
                {
                    Copy c = Copies[vp];
                    Copies.Remove(vp);
                    try { c.Renderer.Dispose(); } catch (Exception ex) { Log.Debug($"plumes dispose: {ex.Message}"); }
                    try { c.ColorCopy?.Dispose(); } catch { }
                }
            }
            if (!Enabled) return;
            foreach (Feed f in Feeds.Open)
            {
                if (f.Viewport == null || Copies.ContainsKey(f.Viewport) || !Feeds.AtRequestedSize(f)) continue;
                Copies[f.Viewport] = Build(f.Viewport);
                _built++;
                Log.Info($"plumes: renderer built for {(f.External != null ? f.Key : f.Def.Name)} at {f.Viewport.Size.X}x{f.Viewport.Size.Y}");
            }
        }
        catch (Exception ex) { Fail("build", ex); }
    }

    /// <summary>A property or field by name (KSA mixes both; MaxFramesInFlight is a field, 10-05).</summary>
    private static object Member(object o, string name)
    {
        PropertyInfo? p = AccessTools.Property(o.GetType(), name);
        if (p != null) return p.GetValue(o)!;
        FieldInfo? f = AccessTools.Field(o.GetType(), name);
        if (f != null) return f.GetValue(o)!;
        throw new MissingMemberException(o.GetType().Name, name);
    }

    private static void WaitIdle() => ((Core.Renderer)_rendererField!.GetValue(null)!).Device.WaitIdle();

    private static Copy Build(IViewport vp)
    {
        object renderer = _rendererField!.GetValue(null)!;
        VolumetricExhaustRenderer main = Program.VolumetricExhaustRenderer;
        int w = vp.Size.X, h = vp.Size.Y;
        var extent = new VkExtent2D(w, h);
        object? prevExtent = _extentOverride!.GetValue(renderer);
        VkSampleCountFlags? prevSamples = GameSettings.SampleCountOverride;
        IDisposable? colorCopy = null;
        try
        {
            _extentOverride.SetValue(renderer, extent);
            GameSettings.SampleCountOverride = VkSampleCountFlags._1Bit;
            colorCopy = (IDisposable)_targetCtor!.Invoke(new object?[]
            {
                renderer, "KittenCam Plume Refraction Copy", extent, Program.Instance.ColorFormat, VkFormat.Undefined,
                ExhaustBlurMipGenerator.MipCount, VkSampleCountFlags._1Bit, true,
            });
            int frames = Convert.ToInt32(Member(renderer, "MaxFramesInFlight"));
            object textures = Member(Program.Instance, "TextureSystem");
            var copy = (VolumetricExhaustRenderer)_ctor!.Invoke(new object?[]
            {
                renderer, frames, ViewportRegistry.MainViewport.GetCamera(), vp.OffscreenTarget, textures,
                _transColor!.GetValue(main), _transTransmittance!.GetValue(main), _offscreenPass!.GetValue(main),
                colorCopy, null,
            });
            return new Copy { Renderer = copy, ColorCopy = colorCopy, W = w, H = h };
        }
        catch
        {
            try { colorCopy?.Dispose(); } catch { }
            throw;
        }
        finally
        {
            _extentOverride.SetValue(renderer, prevExtent);
            GameSettings.SampleCountOverride = prevSamples;
        }
    }

    /// <summary>Called by Scene in a feed's pass, where KSA's main pass draws the plumes (after sky and ocean).</summary>
    public static void Draw(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        if (!Enabled || !Quality.InFeedPass(viewport)) return;
        if (!Copies.TryGetValue(viewport, out Copy? c) || c.Stale) return;
        try
        {
            VolumetricExhaustRenderer main = Program.VolumetricExhaustRenderer;
            if ((int)_maxInstances!.GetValue(main)! != (int)_maxInstances.GetValue(c.Renderer)!) { c.Stale = true; return; }
            foreach (FieldInfo f in _shared) f.SetValue(c.Renderer, f.GetValue(main));
            // KSA's plume positions are relative to the MAIN camera; the feed camera sits at its real spot and the
            // plume shader marches rays from the camera (origin), so move them: p_feed = p_main - d
            var from = (ExhaustInstance[])_instancesField!.GetValue(main)!;
            var to = (ExhaustInstance[])_instancesField.GetValue(c.Renderer)!;
            int count = Math.Min((int)_countField!.GetValue(main)!, Math.Min(from.Length, to.Length));
            float3 d = float3.Pack(Quality.OffsetOf(viewport));
            for (int i = 0; i < count; i++)
            {
                ExhaustInstance e = from[i];
                float4 top = e.volumeTopAndLength;
                e.volumeTopAndLength = new float4(top.X - d.X, top.Y - d.Y, top.Z - d.Z, top.W);
                to[i] = e;
            }
            _countField.SetValue(c.Renderer, count);
            c.Renderer.Render(commandBuffer, viewport, frameIndex, false);
            _drawn++;
        }
        catch (Exception ex) { Fail("draw", ex); }
    }

    public static void DisposeAll()
    {
        if (Copies.Count == 0) return;
        try { WaitIdle(); } catch { }
        foreach (Copy c in Copies.Values)
        {
            try { c.Renderer.Dispose(); } catch { }
            try { c.ColorCopy?.Dispose(); } catch { }
        }
        Copies.Clear();
    }
}
