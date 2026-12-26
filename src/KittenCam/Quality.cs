using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Brutal.Numerics;
using Brutal.VulkanApi;
using HarmonyLib;
using KSA;
using KSA.Rendering.Planet;

namespace KittenCam;

/// <summary>
/// Real terrain in the feeds. KSA draws its secondary views with a cut-down pass: no terrain mesh (only the far-away
/// planet sphere), no ocean, clouds, shadows or engine plumes (Program.RenderViewport against RenderGame, decompiled
/// 10-05). The terrain mesh is generated once per frame, for the main camera, in the main camera's "ego" space
/// (positions relative to the main camera).
///
/// The feed camera keeps its REAL position (sky, clouds, stars, ocean and plume shaders all assume the camera sits at
/// the ego origin: sharing the main camera's origin instead gave a black sky and the star sphere squeezed into an
/// oval, 10-05). Only the terrain is drawn with extra camera data whose view matrix carries the offset between the
/// two cameras; that data lives in extra slots of KSA's global shader buffer (8 slots, made 12 at start-up).
/// The feeds are drawn AFTER the main pass (at the end of the frame's commands) so that mesh is this frame's.
/// </summary>
internal static class Quality
{
    private const int KsaSlots = 8, ExtraSlots = 4;

    private static FieldInfo? _renderedViewportField, _planetRendererField, _cullingField, _viewportDataField;
    private static readonly MethodInfo _cloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static Action<Program, CommandBuffer, IViewport, int>? _renderViewport;
    private static bool _slotsAdded;

    /// <summary>Feeds ready for this frame: their offset to the main camera (feed position - main position, ego axes).</summary>
    private static readonly Dictionary<IViewport, double3> Offsets = new(ReferenceEqualityComparer.Instance);
    private static bool _inOurPass;
    private static bool _failed;

    // per-minute counters for the PERF line: was the terrain really drawn, and if not, why
    private static int _ready, _drawn, _deferred, _skipMap, _skipNoPlanet, _skipPose, _skipSlot;

    public static string TakeStats()
    {
        string s = $"real terrain {(Enabled ? "on" : _failed ? "FAILED" : "off")} (extra slots {_slotsAdded}): ready {_ready}, terrain drawn {_drawn}, "
                 + $"feed passes {_deferred}; skipped: map {_skipMap}, no planet {_skipNoPlanet}, no pose {_skipPose}, no slot {_skipSlot}";
        _ready = _drawn = _deferred = _skipMap = _skipNoPlanet = _skipPose = _skipSlot = 0;
        return s;
    }

    public static bool Enabled => Settings.Current.RealTerrain && !_failed;

    /// <summary>True while our end-of-frame pass draws this feed (sky, ocean and plumes may run).</summary>
    public static bool InFeedPass(IViewport viewport) => _inOurPass && Offsets.ContainsKey(viewport);

    /// <summary>The feed's offset to the main camera this frame (feed position - main position).</summary>
    public static double3 OffsetOf(IViewport viewport) => Offsets.TryGetValue(viewport, out double3 d) ? d : double3.Zero;

    public static bool Install(Harmony h)
    {
        try
        {
            _renderedViewportField = AccessTools.Field(typeof(Program), "_renderedViewport");
            _planetRendererField = AccessTools.Field(typeof(Program), "_planetRenderer");
            _cullingField = AccessTools.Field(typeof(PlanetRenderer), "_useFrustumCulling");
            _viewportDataField = AccessTools.Field(typeof(PlanetRenderer), "_planetViewportData");
            MethodInfo? render = AccessTools.Method(typeof(Program), "RenderViewport");
            if (_renderedViewportField == null || _planetRendererField == null || _cullingField == null || _viewportDataField == null || render == null)
            {
                Log.Warn("real terrain: KSA internals not found (game updated?), feeds stay as KSA draws them");
                _failed = true;
                return false;
            }
            _renderViewport = AccessTools.MethodDelegate<Action<Program, CommandBuffer, IViewport, int>>(render);

            // runs before KSA builds its renderer (mods load first, Program.cs:937 vs 1000)
            h.Patch(AccessTools.Method(typeof(GlobalShaderBindings), "Initialize"), prefix: new HarmonyMethod(typeof(Quality), nameof(InitializePrefix)), transpiler: new HarmonyMethod(typeof(Quality), nameof(MoreSlotsTranspiler)));
            // 5707: one descriptor set per view and frame, made here with its own 8s. Left at 8, Initialize wrote past its stack arrays
            // for the 4 extra views and the game died silently at load (11-03)
            h.Patch(AccessTools.Method(typeof(GlobalShaderBindings), "CreateDescriptors"), transpiler: new HarmonyMethod(typeof(Quality), nameof(MoreSetsTranspiler)));
            h.Patch(AccessTools.Method(typeof(Program), "UpdateShaderData"), prefix: new HarmonyMethod(typeof(Quality), nameof(UpdateShaderDataPrefix)));
            h.Patch(render, prefix: new HarmonyMethod(typeof(Quality), nameof(RenderViewportPrefix)));
            h.Patch(AccessTools.Method(typeof(ScreenshotCapture), "OnRenderGameSwapchainGrab"), postfix: new HarmonyMethod(typeof(Quality), nameof(EndOfFramePostfix)));
            h.Patch(AccessTools.Method(typeof(SuperMeshRenderSystem), "RenderMainPass"), postfix: new HarmonyMethod(typeof(Quality), nameof(MainPassPostfix)));
            h.Patch(AccessTools.Method(typeof(GroundClutterRenderer), "RenderGroundClutter"), prefix: new HarmonyMethod(typeof(Quality), nameof(ClutterPrefix)));
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("real terrain: hooks failed, feeds stay as KSA draws them", ex);
            _failed = true;
            return false;
        }
    }

    /// <summary>GlobalShaderBindings.Initialize sizes its buffer for 8 views ("int num = 8", the first 8 loaded):
    /// make it 12, the last 4 being our terrain cameras.</summary>
    private static IEnumerable<CodeInstruction> MoreSlotsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        for (int i = 0; i < list.Count - 1; i++)
        {
            if (list[i].opcode != OpCodes.Ldc_I4_8) continue;
            OpCode next = list[i + 1].opcode;
            if (next == OpCodes.Stloc_0 || next == OpCodes.Stloc_1 || next == OpCodes.Stloc_2 || next == OpCodes.Stloc_3 || next == OpCodes.Stloc_S || next == OpCodes.Stloc)
            {
                list[i] = new CodeInstruction(OpCodes.Ldc_I4_S, (sbyte)(KsaSlots + ExtraSlots)) { labels = list[i].labels };
                _slotsAdded = true;
                Log.Info($"shader slots: {KsaSlots} -> {KsaSlots + ExtraSlots}");
            }
            break;
        }
        if (!_slotsAdded) Log.Info("shader slots: KSA has a view's terrain of its own (6067 on), the feeds use it");
        return list;
    }

    /// <summary>
    /// KSA ran CreateDescriptors before the mods loaded (5707: Program.cs:921), for 8 views, so our transpiler came too late and
    /// Initialize's loop for 12 ran past its stack arrays: the game died with no error. Made again here, transpiled, before anything
    /// uses the sets. The first layout stays alive; a new identical one is compatible with any pipeline made from it.
    /// </summary>
    private static void InitializePrefix(object renderer)
    {
        if (!_slotsAdded) return;               // KSA's own sets fit its own count
        VkShaderStageFlags stages = Program.Instance.IsRaytracingActive
            ? VkShaderStageFlags.RaygenBitKHR | VkShaderStageFlags.AnyHitBitKHR | VkShaderStageFlags.ClosestHitBitKHR
            : VkShaderStageFlags.None;
        AccessTools.Method(typeof(GlobalShaderBindings), "CreateDescriptors").Invoke(null, new object[] { renderer, stages });
        Log.Info("descriptor sets: made again for 12 views");
    }

    private static IEnumerable<CodeInstruction> MoreSetsTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        int n = 0;
        foreach (CodeInstruction c in instructions)
        {
            if (c.opcode == OpCodes.Ldc_I4_8) { n++; yield return new CodeInstruction(OpCodes.Ldc_I4_S, (sbyte)(KsaSlots + ExtraSlots)) { labels = c.labels, blocks = c.blocks }; }
            else yield return c;
        }
        Log.Info($"descriptor sets: {n} sizes {KsaSlots} -> {KsaSlots + ExtraSlots}");
    }

    private static void Fail(string where, Exception ex)
    {
        _failed = true;
        _inOurPass = false;
        Offsets.Clear();
        Log.Error($"real terrain switched off ({where})", ex);
    }

    /// <summary>
    /// Runs for every view just before KSA packs its shader data, after all cameras moved this frame: the feed camera
    /// gets the main camera's nearby planet (KSA works it out for the main camera only) and we note the offset.
    /// </summary>
    private static void UpdateShaderDataPrefix(IViewport viewport)
    {
        if (!Enabled || !Feeds.Owns(viewport)) return;
        Offsets.Remove(viewport);
        try
        {
            if (!viewport.Visible) return;
            IGameViewport main = ViewportRegistry.MainViewport;
            Camera cam = viewport.GetCamera();
            if ((main as ViewportBase)?.Mode == CameraMode.Map) { _skipMap++; cam.NearbyCelestial = null; return; }
            Camera mainCam = main.GetCamera();
            if (mainCam.NearbyCelestial == null) { _skipNoPlanet++; cam.NearbyCelestial = null; return; }
            Feed? feed = Feeds.Open.Find(f => ReferenceEquals(f.Viewport, viewport));
            if (feed == null || (feed.External == null && !Cameras.Locate(feed.Def, out _, out _))) { _skipPose++; return; }

            // KSA only works out the nearby planet for the MAIN camera (Program.OnFrameCelestials): a secondary camera
            // has none, so the terrain, ocean and sky passes returned at once (10-05 first test)
            cam.NearbyCelestial = mainCam.NearbyCelestial;
            cam.DistanceToNearbyCelestialKm = mainCam.DistanceToNearbyCelestialKm;
            cam.DistanceToNearbyCelestialSurfaceMeanKm = mainCam.DistanceToNearbyCelestialSurfaceMeanKm;
            cam.NearbyCelestialTerrainHeight = mainCam.NearbyCelestialTerrainHeight;
            cam.CurrentAltitudeKm = mainCam.CurrentAltitudeKm;
            Offsets[viewport] = cam.PositionEcl - mainCam.PositionEcl;
            _ready++;
        }
        catch (Exception ex) { Fail("camera", ex); }
    }

    /// <summary>KSA draws the secondary views before the main one; ours wait for the end of the frame.</summary>
    private static bool RenderViewportPrefix(IViewport viewport) => _inOurPass || !Enabled || !Feeds.Owns(viewport);

    /// <summary>End of the frame's commands (after the main pass and the UI): draw our feeds with this frame's terrain.</summary>
    private static void EndOfFramePostfix(CommandBuffer commandBuffer)
    {
        if (!Enabled || Feeds.Open.Count == 0) return;
        object? previous = null;
        try
        {
            previous = _renderedViewportField!.GetValue(null);
            Program program = Program.Instance;
            int frameIndex = program.ResourceFrameIndex;
            foreach (Feed f in Feeds.Open)
            {
                if (f.Viewport == null || !f.Viewport.Visible) continue;
                _inOurPass = true;
                _deferred++;
                _renderViewport!(program, commandBuffer, f.Viewport, frameIndex);
                _inOurPass = false;
            }
        }
        catch (Exception ex) { Fail("feed pass", ex); }
        finally
        {
            _inOurPass = false;
            try { _renderedViewportField!.SetValue(null, previous); } catch { }
        }
    }

    /// <summary>
    /// Inside a feed's opaque pass: the terrain, from the mesh KSA built for the main camera this frame, drawn with a
    /// spare slot holding the feed's camera seen from the main camera's origin, and the main view's light and planet
    /// data (also relative to the main camera).
    /// </summary>
    private static void MainPassPostfix(IViewport viewport, CommandBuffer commandBuffer)
    {
        if (!_inOurPass || !Offsets.TryGetValue(viewport, out double3 d)) return;
        if (!_slotsAdded) { _skipSlot++; return; }
        int index = Feeds.Open.FindIndex(f => ReferenceEquals(f.Viewport, viewport));
        if (index < 0 || index >= ExtraSlots) { _skipSlot++; return; }
        int slot = KsaSlots + index;
        PlanetRenderer? planets = null;
        PlanetViewportData[]? swapped = null;
        try
        {
            int mainSlot = ViewportRegistry.MainViewport.ShaderSlot;
            UboCameraData cam = GlobalShaderBindings.CameraData(viewport.ShaderSlot);
            // terrain vertices are main-ego: p_feed = p_main - d (row vectors: v * T * V)
            float4x4 view = float4x4.CreateTranslation(float3.Pack(-d)) * cam.View;
            cam.View = view;
            cam.ViewProjection = view * cam.Projection;
            float4x4.Invert(view, out cam.InverseView);
            GlobalShaderBindings.CameraData(slot) = cam;
            UboLightingData light = GlobalShaderBindings.LightingData(mainSlot);
            light.HasLightPrePass = 0;
            light.ForwardLightCount = 0;
            GlobalShaderBindings.LightingData(slot) = light;
            GlobalShaderBindings.CelestialData(slot) = GlobalShaderBindings.CelestialData(mainSlot);
            GlobalShaderBindings.VesselData(slot) = GlobalShaderBindings.VesselData(mainSlot);

            planets = (PlanetRenderer?)_planetRendererField!.GetValue(Program.Instance);
            if (planets == null) return;
            // KSA culls the terrain to the MAIN camera's view; a feed looks elsewhere, so it draws the whole mesh
            _cullingField!.SetValue(planets, false);
            // KSA 5707 keeps its per-view terrain state in an array of 8, by shader slot: our spare slot is past its end. For this one
            // call only (its other loops must not see more views) a longer array whose extra entry is a copy of the main view's: the
            // main view's mesh, not drawn in a pre-pass here, and the main view's own state left alone
            var data = (PlanetViewportData[])_viewportDataField!.GetValue(planets)!;
            var longer = new PlanetViewportData[slot + 1];
            Array.Copy(data, longer, data.Length);
            var mine = (PlanetViewportData)_cloneMethod.Invoke(data[mainSlot], null)!;
            mine.RenderedInPrePass = false;
            longer[slot] = mine;
            _viewportDataField.SetValue(planets, longer);
            swapped = data;
            planets.Render(commandBuffer, SlotViewport.For(viewport, slot), Program.Instance.ResourceFrameIndex);
            _drawn++;
        }
        catch (Exception ex) { Fail("terrain", ex); }
        finally
        {
            if (planets != null) try { _cullingField!.SetValue(planets, true); } catch { }
            if (planets != null && swapped != null) try { _viewportDataField!.SetValue(planets, swapped); } catch { }
        }
    }

    /// <summary>Grass is culled for the main camera only: none in the feeds.</summary>
    private static bool ClutterPrefix() => !_inOurPass;
}

/// <summary>A view that is another view in every way but its shader slot (KSA's renderers take the slot from it).</summary>
public class SlotViewport : DispatchProxy
{
    private IViewport _inner = null!;
    private int _slot;
    private static readonly Dictionary<(IViewport, int), IViewport> Cache = new();
    private static readonly MethodInfo SlotGetter = typeof(IViewport).GetProperty(nameof(IViewport.ShaderSlot))!.GetMethod!;

    public static IViewport For(IViewport inner, int slot)
    {
        if (Cache.TryGetValue((inner, slot), out IViewport? v)) return v;
        IViewport proxy = Create<IViewport, SlotViewport>();
        var p = (SlotViewport)(object)proxy;
        p._inner = inner;
        p._slot = slot;
        Cache[(inner, slot)] = proxy;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod == SlotGetter) return _slot;
        try { return targetMethod!.Invoke(_inner, args); }
        catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
    }
}
