using System;
using System.Collections.Generic;
using System.Reflection;
using Brutal.VulkanApi;
using Core;
using HarmonyLib;
using KSA;
using KSA.Rendering;
using KSA.Rendering.Atmosphere.Rendering;
using KSA.Rendering.Water.Rendering;

namespace KittenCam;

/// <summary>
/// Sky, clouds and ocean in the feeds. KSA's secondary pass draws none of them, and its renderers for them are built
/// for the main screen. Worse, the per-view atmosphere data (what the ocean and sky shaders read) is only written by
/// the sky renderer's own pass, which runs for the main view only: hence the BLACK ocean in the feeds (10-05).
///
/// So each feed gets its own copies, built at the feed's size (Renderer.ExtentOverride), exactly as KSA builds them in
/// Program (TransparenciesMsaaResolve, PlanetTransparenciesRenderer with its atmosphere + cloud renderers, OceanRenderer),
/// and they are run in the main pass's order after the feed's opaque scene: ocean, atmosphere and clouds, MSAA
/// transparency resolve, then the plumes (their copies write the resolved image). Cloud upscaling keeps its own history per feed.
/// </summary>
internal static class Scene
{
    private sealed class Copy
    {
        public TransparenciesMsaaResolve Msaa = null!;
        public PlanetTransparenciesRenderer Sky = null!;
        public OceanRenderer Ocean = null!;
        public RenderTarget OceanCopy = null!;
        public int W, H;
        public bool Stale;

        public void Dispose()
        {
            try { Ocean.Dispose(); } catch (Exception ex) { Log.Debug($"scene dispose ocean: {ex.Message}"); }
            try { Sky.Dispose(); } catch (Exception ex) { Log.Debug($"scene dispose sky: {ex.Message}"); }
            try { Msaa.Dispose(); } catch (Exception ex) { Log.Debug($"scene dispose msaa: {ex.Message}"); }
            try { OceanCopy.Dispose(); } catch { }
        }
    }

    private static readonly Dictionary<IViewport, Copy> Copies = new(ReferenceEqualityComparer.Instance);
    private static FieldInfo? _rendererField, _cameraDataField, _planetRendererField;
    private static bool _failed;
    private static int _drawn, _built;

    public static bool Enabled => Settings.Current.FeedSky && !_failed && Quality.Enabled;

    public static string TakeStats()
    {
        string s = $"sky/ocean {(Enabled ? "on" : _failed ? "FAILED" : "off")}: drawn {_drawn}, copies {Copies.Count} (built {_built})";
        _drawn = _built = 0;
        return s;
    }

    public static bool Install(Harmony h)
    {
        try
        {
            _rendererField = AccessTools.Field(typeof(Program), "_renderer");
            _cameraDataField = AccessTools.Field(typeof(Program), "_cameraData");
            _planetRendererField = AccessTools.Field(typeof(Program), "_planetRenderer");
            if (_rendererField == null || _cameraDataField == null || _planetRendererField == null)
                throw new MissingFieldException("Program internals");
            h.Patch(AccessTools.Method(typeof(SunbloomRenderer), "Render"), postfix: new HarmonyMethod(typeof(Scene), nameof(SunbloomPostfix)));
            h.Patch(AccessTools.Method(typeof(Program), "RebuildViewport"), postfix: new HarmonyMethod(typeof(Scene), nameof(RebuildViewportPostfix)));
            h.Patch(AccessTools.Method(typeof(GpuTextureSystem), "AddSampler"), prefix: new HarmonyMethod(typeof(Scene), nameof(AddSamplerPrefix)));
            h.Patch(AccessTools.Method(typeof(Program), "RebuildRenderer"), postfix: new HarmonyMethod(typeof(Scene), nameof(RebuildRendererPostfix)));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("sky/ocean: KSA internals not found, feeds without sky and ocean", ex);
            _failed = true;
            return false;
        }
    }

    private static bool _building;
    private static FieldInfo? _cloudSamplerHandle;

    /// <summary>
    /// KSA's bindless table holds few samplers and each CloudRenderer binds one more (an anisotropic repeat sampler)
    /// that is never released: four feeds ran out ("Exceeded maximum number of samplers", 10-05). Our copies use the
    /// main cloud renderer's, which is the same sampler.
    /// </summary>
    private static bool AddSamplerPrefix(ref int __result)
    {
        if (!_building) return true;
        try
        {
            var sky = AccessTools.Field(typeof(Program), "_planetTransparenciesRenderer").GetValue(Program.Instance) as PlanetTransparenciesRenderer;
            object? mainClouds = sky?.GetCloudRenderer();
            if (mainClouds == null) return true;
            _cloudSamplerHandle ??= AccessTools.Field(mainClouds.GetType(), "_anisotropicRepeatSamplerHandle");
            __result = (int)_cloudSamplerHandle.GetValue(mainClouds)!;
            return false;
        }
        catch { return true; }
    }

    private static Renderer Gpu => (Renderer)_rendererField!.GetValue(null)!;

    private static void Fail(string where, Exception ex)
    {
        _failed = true;
        Log.Error($"sky/ocean switched off ({where})", ex);
    }

    private static void RebuildViewportPostfix(IViewport viewport)
    {
        if (Copies.TryGetValue(viewport, out Copy? c)) c.Stale = true;
    }

    private static void RebuildRendererPostfix()
    {
        foreach (Copy c in Copies.Values) c.Stale = true;
    }

    /// <summary>Once per frame, outside rendering: one set of copies per open feed, at its current size.</summary>
    public static void Prepare()
    {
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
                Gpu.Device.WaitIdle();   // the GPU may still be drawing with them
                foreach (IViewport vp in drop)
                {
                    Copies[vp].Dispose();
                    Copies.Remove(vp);
                }
            }
            if (!Enabled) return;
            foreach (Feed f in Feeds.Open)
            {
                if (f.Viewport == null || Copies.ContainsKey(f.Viewport) || !Feeds.AtRequestedSize(f)) continue;
                Copies[f.Viewport] = Build(f.Viewport);
                _built++;
                Log.Info($"sky/ocean: renderers built for {(f.External != null ? f.Key : f.Def.Name)} at {f.Viewport.Size.X}x{f.Viewport.Size.Y}");
            }
        }
        catch (Exception ex) { Fail("build", ex); }
    }

    /// <summary>As Program builds them (Program.cs ~1094-1178 in KSA 2026.9.22), on the feed's target and size.</summary>
    private static Copy Build(IViewport vp)
    {
        Renderer gpu = Gpu;
        int w = vp.Size.X, h = vp.Size.Y;
        var extent = new VkExtent2D(w, h);
        VkExtent2D? prevExtent = gpu.ExtentOverride;
        var c = new Copy { W = w, H = h };
        try
        {
            gpu.ExtentOverride = extent;
            _building = true;
            int frames = gpu.MaxFramesInFlight;
            RenderTarget target = vp.OffscreenTarget;
            Program program = Program.Instance;
            var planets = (PlanetRenderer)_planetRendererField!.GetValue(program)!;
            // KSA 6067: GetCloudShadowsRenderer() is gone; the renderer is a private field of Program
            var cloudShadows = (KSA.Atmosphere.Rendering.CloudShadowsRenderer)HarmonyLib.AccessTools.Field(typeof(Program), "_cloudShadowsRenderer").GetValue(program)!;
            c.Msaa = new TransparenciesMsaaResolve(gpu, frames, target, Program.PointClampedSampler, Program.LinearClampedSampler);
            c.Sky = new PlanetTransparenciesRenderer(gpu, target, frames, program.TextureSystem, target, Program.SunShadowSystem,
                cloudShadows, c.Msaa.GetTransparenciesMsaaColorTarget(), c.Msaa.GetTransparenciesMsaaTransmittanceTarget());
            c.OceanCopy = new RenderTarget(gpu, "KittenCam Ocean Color Copy", extent, program.ColorFormat, VkFormat.Undefined, ExhaustBlurMipGenerator.MipCount);
            c.Ocean = new OceanRenderer(gpu, frames, target, Program.SunShadowSystem, c.Sky.GetAtmosphereRenderer(), planets,
                c.Sky.GetCloudRenderer(), cloudShadows, program.TextureSystem, c.OceanCopy);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
        finally
        {
            gpu.ExtentOverride = prevExtent;
            _building = false;
        }
    }

    /// <summary>
    /// A feed's pass, right after its sun bloom (opaque scene done, translucent pass not started): what KSA's main
    /// pass does at that point (Program.RenderGame), with the feed's copies.
    /// </summary>
    private static void SunbloomPostfix(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        if (!Quality.InFeedPass(viewport)) return;
        Copies.TryGetValue(viewport, out Copy? c);
        if (c != null && (c.Stale || !Enabled)) c = null;
        try
        {
            RenderTarget target = viewport.OffscreenTarget;
            Celestial? nearby = viewport.GetCamera().NearbyCelestial;
            if (c != null)
            {
                int frameNumber = ((UboCameraData[])_cameraDataField!.GetValue(null)!)[viewport.ShaderSlot].Frame;
                AtmosphereRenderer atmosphere = c.Sky.GetAtmosphereRenderer();
                commandBuffer.PipelineBarrier2(target.ColorImage!, ImageBarrierInfo.Presets.SampledReadVfc);
                commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.SampledReadVfc);
                atmosphere.TransitionLuts(commandBuffer, ImageBarrierInfo.Presets.StorageReadF);
                if (nearby != null && nearby.IsBillboarded())
                    c.Ocean.Render(nearby, commandBuffer, viewport, frameIndex);
                atmosphere.TransitionLuts(commandBuffer, ImageBarrierInfo.Presets.StorageWriteC);
                c.Msaa.ClearTransparenciesMsaaBuffersIfNeeded(commandBuffer);
                if (GameSettings.ShowAtmosphere())
                {
                    commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.DepthSampledReadC);
                    c.Sky.Render(commandBuffer, viewport, frameIndex, frameNumber, nearby);
                }
                else if (GameSettings.UseCloudUpscaling())
                {
                    commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.DepthSampledReadC);
                    c.Sky.RenderVolumetricTrails(commandBuffer, viewport, frameIndex, frameNumber, nearby);
                }
                commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.DepthStencilAttachmentReadWrite);
                commandBuffer.PipelineBarrier2(target.ColorImage!, ImageBarrierInfo.Presets.ColorAttachmentWrite);
                _drawn++;
            }
            if (c != null)
            {
                // with MSAA, sky and clouds are composited onto the MSAA image; the feed pass next copies the resolved
                // image back over it (SingleToMultisamplePass), which wiped them: black sky, dark scene (10-05).
                // KSA's main pass resolves first; so do we
                c.Msaa.ApplyTransparenciesMsaaIfEnabled(commandBuffer, viewport, target);
                if (target.ColorMsaa != null) target.ResolveAttachments(commandBuffer, inResolveDepth: false);
            }
            // our plume copies write straight into the resolved image (built without MSAA): after the resolve
            Plumes.Draw(commandBuffer, viewport, frameIndex);
        }
        catch (Exception ex) { Fail("draw", ex); }
    }

    public static void DisposeAll()
    {
        if (Copies.Count == 0) return;
        try { Gpu.Device.WaitIdle(); } catch { }
        foreach (Copy c in Copies.Values) c.Dispose();
        Copies.Clear();
    }
}
