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
/// The ocean in the feeds. KSA draws its secondary views' ground, atmosphere and clouds by itself since 6067, but no ocean; and
/// its ocean renderer is built for the main screen. So each feed gets its own copy, built at the feed's size
/// (Renderer.ExtentOverride) as Program builds it, over the main view's atmosphere and clouds, which keep data for each view.
/// It is run where KSA's main pass runs it: after the opaque scene, BEFORE the atmosphere (the haze goes over the sea).
///
/// Until 12-30 a feed also had its own atmosphere and clouds, from before KSA drew them. They were then drawn twice, and our
/// last step resolved the MSAA image over the finished one: black sky with stars at noon in every feed. Nothing here may
/// resolve the MSAA image once the atmosphere is drawn: KSA draws it on the resolved image only.
/// </summary>
internal static class Scene
{
    private sealed class Copy
    {
        public OceanRenderer Ocean = null!;
        public RenderTarget OceanCopy = null!;
        public SeaShade? Shade;
        /// <summary>The main view's ocean when this was built: KSA makes another with a new system or renderer.</summary>
        public object? Main;
        public int W, H;
        public bool Stale;

        public void Dispose()
        {
            try { Ocean.Dispose(); } catch (Exception ex) { Log.Debug($"scene dispose ocean: {ex.Message}"); }
            try { OceanCopy.Dispose(); } catch { }
            Shade?.Dispose();
        }
    }

    private static readonly Dictionary<IViewport, Copy> Copies = new(ReferenceEqualityComparer.Instance);
    private static FieldInfo? _rendererField, _planetRendererField, _skyField, _oceanField, _cloudShadowsField;
    private static bool _failed;
    private static int _drawn, _built, _skies, _late;
    private static bool _sea;       // this feed pass has its ocean

    public static bool Enabled => Settings.Current.FeedSky && !_failed && Quality.Enabled;

    public static string TakeStats()
    {
        string s = $"ocean {(Enabled ? "on" : _failed ? "FAILED" : "off")}: drawn {_drawn}, copies {Copies.Count} (built {_built}), skies {_skies}, cloud shadows laid {SeaShade.Laid}{(SeaShade.Without > 0 ? $" (none {SeaShade.Without})" : "")}{(_late > 0 ? $", LATE {_late}: no sea in them" : "")}";
        _drawn = _built = _skies = _late = SeaShade.Laid = SeaShade.Without = 0;
        return s;
    }

    public static bool Install(Harmony h)
    {
        try
        {
            _rendererField = AccessTools.Field(typeof(Program), "_renderer");
            _planetRendererField = AccessTools.Field(typeof(Program), "_planetRenderer");
            _skyField = AccessTools.Field(typeof(Program), "_planetTransparenciesRenderer");
            _oceanField = AccessTools.Field(typeof(Program), "_oceanRenderer");
            _cloudShadowsField = AccessTools.Field(typeof(Program), "_cloudShadowsRenderer");
            if (_rendererField == null || _planetRendererField == null || _skyField == null || _oceanField == null || _cloudShadowsField == null)
                throw new MissingFieldException("Program internals");
            // NOT RenderAtmosphereAndClouds, the one RenderViewport calls: it is a single line, copied (inlined) into RenderViewport when
            // that is compiled, so a hook on it never ran. The sea then came after the sky and wiped it (391, seen in the compiled code 12-30)
            h.Patch(AccessTools.Method(typeof(PlanetTransparenciesRenderer), "RenderTransparencies") ?? throw new MissingMethodException("RenderTransparencies"),
                prefix: new HarmonyMethod(typeof(Scene), nameof(AtmospherePrefix)));
            h.Patch(AccessTools.Method(typeof(SunbloomRenderer), "Render"), prefix: new HarmonyMethod(typeof(Scene), nameof(SunbloomPrefix)), postfix: new HarmonyMethod(typeof(Scene), nameof(SunbloomPostfix)));
            h.Patch(AccessTools.Method(typeof(Program), "RebuildViewport"), postfix: new HarmonyMethod(typeof(Scene), nameof(RebuildViewportPostfix)));
            h.Patch(AccessTools.Method(typeof(Program), "RebuildRenderer"), postfix: new HarmonyMethod(typeof(Scene), nameof(RebuildRendererPostfix)));
            SeaShade.Install(h, RebuildRendererPostfix);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("ocean: KSA internals not found, feeds without ocean", ex);
            _failed = true;
            return false;
        }
    }

    private static Renderer Gpu => (Renderer)_rendererField!.GetValue(null)!;

    private static void Fail(string where, Exception ex)
    {
        _failed = true;
        Log.Error($"ocean switched off ({where})", ex);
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
            object? main = _oceanField!.GetValue(Program.Instance);
            foreach (var (vp, c) in Copies)
            {
                bool open = Enabled && Feeds.Open.Exists(f => ReferenceEquals(f.Viewport, vp));
                if (!open || c.Stale || !ReferenceEquals(c.Main, main) || vp.Size.X != c.W || vp.Size.Y != c.H) drop.Add(vp);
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
                Copies[f.Viewport] = Build(f.Viewport, main);
                _built++;
                Log.Info($"ocean: renderer built for {(f.External != null ? f.Key : f.Def.Name)} at {f.Viewport.Size.X}x{f.Viewport.Size.Y}");
            }
        }
        catch (Exception ex) { Fail("build", ex); }
    }

    /// <summary>As Program builds it, on the feed's target and size.</summary>
    private static Copy Build(IViewport vp, object? main)
    {
        Renderer gpu = Gpu;
        int w = vp.Size.X, h = vp.Size.Y;
        var extent = new VkExtent2D(w, h);
        VkExtent2D? prevExtent = gpu.ExtentOverride;
        var c = new Copy { W = w, H = h, Main = main };
        try
        {
            gpu.ExtentOverride = extent;
            Program program = Program.Instance;
            var sky = (PlanetTransparenciesRenderer)_skyField!.GetValue(program)!;
            c.OceanCopy = new RenderTarget(gpu, "KittenCam Ocean Color Copy", extent, program.ColorFormat, VkFormat.Undefined, ExhaustBlurMipGenerator.MipCount);
            var shadows = (KSA.Atmosphere.Rendering.CloudShadowsRenderer)_cloudShadowsField!.GetValue(program)!;
            c.Shade = SeaShade.Make(shadows, sky.GetCloudRenderer(), gpu.MaxFramesInFlight);
            c.Ocean = new OceanRenderer(gpu, gpu.MaxFramesInFlight, vp.OffscreenTarget, Program.SunShadowSystem, sky.GetAtmosphereRenderer(),
                (PlanetRenderer)_planetRendererField!.GetValue(program)!, sky.GetCloudRenderer(),
                c.Shade?.Shadows ?? shadows, program.TextureSystem, c.OceanCopy);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
        finally { gpu.ExtentOverride = prevExtent; }
    }

    /// <summary>A feed's opaque scene is done and its atmosphere comes next.</summary>
    private static void AtmospherePrefix(CommandBuffer inCommandBuffer, IViewport inViewport, int frameIndex)
    {
        if (!Quality.InFeedPass(inViewport)) return;
        _skies++;
        Sea(inCommandBuffer, inViewport, frameIndex);
    }

    /// <summary>With the atmosphere switched off in the game's settings the ocean comes here. Never with it on: the sea would wipe it.</summary>
    private static void SunbloomPrefix(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        if (_sea || !Quality.InFeedPass(viewport)) return;
        if (GameSettings.ShowAtmosphere()) { _late++; return; }
        Sea(commandBuffer, viewport, frameIndex);
        // as KSA leaves them for the sun bloom
        commandBuffer.PipelineBarrier2(viewport.OffscreenTarget.ColorImage!, ImageBarrierInfo.Presets.StorageReadFc);
        commandBuffer.PipelineBarrier2(viewport.OffscreenTarget.DepthImage!, ImageBarrierInfo.Presets.DepthSampledReadVfc);
        Program.PlanetAtmosphereRenderer.TransitionLuts(commandBuffer, ImageBarrierInfo.Presets.StorageReadC);
    }

    private static void Sea(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        if (!Quality.InFeedPass(viewport)) return;
        _sea = true;
        if (!Enabled || !Copies.TryGetValue(viewport, out Copy? c) || c.Stale) return;
        Celestial? nearby = viewport.GetCamera().NearbyCelestial;
        if (nearby == null || !nearby.IsBillboarded()) return;
        try
        {
            RenderTarget target = viewport.OffscreenTarget;
            AtmosphereRenderer atmosphere = Program.PlanetAtmosphereRenderer;
            commandBuffer.PipelineBarrier2(target.ColorImage!, ImageBarrierInfo.Presets.SampledReadVfc);
            commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.SampledReadVfc);
            atmosphere.TransitionLuts(commandBuffer, ImageBarrierInfo.Presets.StorageReadF);
            c.Ocean.Render(nearby, commandBuffer, viewport, frameIndex);
            // as KSA leaves them for the atmosphere
            atmosphere.TransitionLuts(commandBuffer, ImageBarrierInfo.Presets.SampledReadF);
            commandBuffer.PipelineBarrier2(target.DepthImage!, ImageBarrierInfo.Presets.DepthSampledReadC);
            _drawn++;
        }
        catch (Exception ex) { Fail("draw", ex); }
    }

    /// <summary>A feed's pass right after its sun bloom: sky and sea are done, the translucent pass has not started. The plumes,
    /// which write straight into the resolved image; KSA then copies it to the MSAA one.</summary>
    private static void SunbloomPostfix(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        if (!Quality.InFeedPass(viewport)) return;
        _sea = false;
        try
        {
            if (Copies.TryGetValue(viewport, out Copy? c) && !c.Stale && viewport.GetCamera().NearbyCelestial is { } body) c.Shade?.Lay(body, viewport, frameIndex);
            commandBuffer.PipelineBarrier2(viewport.OffscreenTarget.DepthImage!, ImageBarrierInfo.Presets.DepthStencilAttachmentReadWrite);
            commandBuffer.PipelineBarrier2(viewport.OffscreenTarget.ColorImage!, ImageBarrierInfo.Presets.ColorAttachmentWrite);
            Plumes.Draw(commandBuffer, viewport, frameIndex);
        }
        catch (Exception ex) { Fail("plumes", ex); }
    }

    public static void DisposeAll()
    {
        if (Copies.Count == 0) return;
        try { Gpu.Device.WaitIdle(); } catch { }
        foreach (Copy c in Copies.Values) c.Dispose();
        Copies.Clear();
    }
}
