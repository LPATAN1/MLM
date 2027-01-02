using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Brutal;
using Brutal.Numerics;
using Brutal.Pointers.Extensions;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using HarmonyLib;
using KSA;
using RenderCore;
using RenderCore.Shaders;

namespace KittenPlasma;

/// <summary>
/// Draws the re-entry effect right after KSA draws the part models: the same draw commands again (static and dynamic
/// models) with our pipelines. Our pipeline layout is KSA's part layout (sets 0-7, same push constants) plus a set 8 of
/// ours, so every set KSA bound stays valid and only set 8 is bound here.
/// </summary>
internal static unsafe class FxRenderer
{
    private const int Layers = 3;
    private const int SlotsPerFrame = 12;   // (two a view: the main one and the live cameras, 393)
    private const int MaxVehicles = 8;
    private static readonly ByteSize32 Stride = new(1024u);   // FxBlock is 544 bytes since the ground fire
    /// <summary>Streak anchors and vapour clouds per slot (32 bytes each): 32 KB, aligned for any storage offset rule.</summary>
    private const int BaseAnchors = 1024;
    /// <summary>The Raptors' glow / frost nozzles after the streaks and clouds: two anchors each (EngineGlow).</summary>
    private const int MaxNozzles = 128;
    /// <summary>The hot-staging plume marks on boosters after the nozzles: two anchors each (HotStageScorch).</summary>
    private const int MaxSpots = 24;
    /// <summary>The pad's steam puffs and water nozzles after the marks: two anchors each (PadFx).</summary>
    private const int PadAnchors = BaseAnchors + 2 * MaxNozzles + 2 * MaxSpots;
    /// <summary>(more places than puffs: one level with a plume is drawn in both halves, behind it and in front)</summary>
    private const int PuffSlots = PadFx.MaxPuffs + 160;
    private const int MaxAnchors = PadAnchors + 2 * PuffSlots + 2 * PadFx.MaxNozzles + MaxGas * ReentryMap.Anchors;     // (x 32 bytes: must stay a multiple of 256)
    /// <summary>Anchors per vapour cloud: 2 of header, then the hull per column and the extinction table
    /// (FxShaders.VaporConeVert VOL_STRIDE).</summary>
    private const int VolStride = 2 + (Vapor.FieldNX + Vapor.FieldNX * Vapor.FieldNR) / 8;
    private static readonly ByteSize32 AnchorStride = new((uint)((MaxAnchors * 32 + 255) & ~255));
    /// <summary>Vehicles with re-entry gas a view (ReentryShaders), and where their maps start in the anchors.</summary>
    private const int MaxGas = 2;
    private const int GasAnchors = PadAnchors + 2 * PuffSlots + 2 * PadFx.MaxNozzles;

    private static DescriptorSetLayoutEx _setLayout;
    private static DescriptorPoolEx _pool;
    private static VkDescriptorSet _set;
    private static BufferEx _buffer;
    private static MappedMemory _memory;
    private static BufferEx _anchorBuffer;
    private static MappedMemory _anchorMemory;
    private static VkPipeline _ribbonPipe, _flamePipe, _splashPipe, _splashHalfPipe, _puffPipe, _puffHalfPipe, _jetPipe, _gasPipe;
    /// <summary>The pad's steam and water shaders are built.</summary>
    public static bool PadReady { get; private set; }
    public static string PadStatus = "";
    /// <summary>The re-entry gas shader is built.</summary>
    public static bool GasReady { get; private set; }
    public static int LastGas;
    private const int VaporShells = 3;
    private static VkPipeline _conePipe;
    private const int ConeSlices = 4;   // FxShaders.VaporConeVert CONE_SLICES
    private static readonly VkPipeline[] VaporStatic = new VkPipeline[VaporShells];
    private static readonly VkPipeline[] VaporDynamic = new VkPipeline[VaporShells];
    private static VkPipelineLayout _layout;
    private static readonly VkPipeline[] StaticPipes = new VkPipeline[Layers];
    private static readonly VkPipeline[] DynamicPipes = new VkPipeline[Layers];
    private static readonly VkPipeline[] GlowStatic = new VkPipeline[3];
    private static readonly VkPipeline[] GlowDynamic = new VkPipeline[3];
    public static int LastNozzles;
    private static double _nearestNozzle = double.MaxValue;
    private static bool _ready, _failed, _layoutMade, _pipesMade;
    private static int _frames;
    private static int _lastFrameIndex = -1, _slot;
    public static string Status = "not built";
    public static int DrawnFrames, LastTongues, LastCollars;
    private static double _logAt = double.NegativeInfinity;

    public static bool Install(Harmony h)
    {
        var color = AccessTools.Inner(typeof(PartModelRenderer), "ColorData");
        var build = AccessTools.Method(color, "Build");
        var rebuild = AccessTools.Method(color, "Rebuild");
        // drawn in the translucency phase, after the atmosphere and clouds: drawn with the opaque parts, the sky pass
        // painted over every pixel without solid geometry and cut the effect at the silhouette (10-06 re-entry)
        var write = AccessTools.Method(typeof(KSA.Rendering.Particles.ParticleSystem<KSA.Rendering.Particles.ParticleUpdateData, KSA.Rendering.Particles.ParticleRenderData>),
            "WriteCommandsColorTranslucent");
        if (build == null || write == null) { Log.Error("part pipelines / translucency pass not found: no re-entry effect"); return false; }
        h.Patch(build, postfix: new HarmonyMethod(typeof(FxRenderer), nameof(BuildPostfix)));
        if (rebuild != null) h.Patch(rebuild, postfix: new HarmonyMethod(typeof(FxRenderer), nameof(RebuildPostfix)));
        h.Patch(write, postfix: new HarmonyMethod(typeof(FxRenderer), nameof(WritePostfix)));
        // the live cameras (KittenCam, KSA's own windows): KSA draws no particles there; their translucent pass is the same moment of the picture
        try { h.Patch(AccessTools.Method(typeof(SuperMeshRenderSystem), "RenderTranslucencyPass"), postfix: new HarmonyMethod(typeof(FxRenderer), nameof(CameraPostfix))); }
        catch (Exception ex) { Log.Error("no effects in the live cameras", ex); }
        var exhaust = AccessTools.Method(typeof(VolumetricExhaustRenderer), nameof(VolumetricExhaustRenderer.Render));
        _exInstances = AccessTools.Field(typeof(VolumetricExhaustRenderer), "_instances");
        _exCount = AccessTools.Field(typeof(VolumetricExhaustRenderer), "_instanceCount");
        if (exhaust != null && _exInstances?.FieldType == typeof(ExhaustInstance[]) && _exCount?.FieldType == typeof(int))
            h.Patch(exhaust, prefix: new HarmonyMethod(typeof(FxRenderer), nameof(ExhaustPrefix)));
        else Log.Warn("plume data not found: the pad's steam is drawn over the plumes");
        return true;
    }

    private static void BuildPostfix()
    {
        try { CreateResources(); BuildPipelines(); }
        catch (Exception ex) { _failed = true; Status = "build failed: " + ex.Message; Log.Error("re-entry effect not built", ex); }
    }

    private static void RebuildPostfix()
    {
        try
        {
            if (_failed || !_layoutMade) return;
            DestroyPipelines();
            BuildPipelines();
        }
        catch (Exception ex) { _failed = true; Status = "rebuild failed: " + ex.Message; Log.Error("re-entry effect not rebuilt", ex); }
    }

    // ------------------------------------------------------------------ resources

    private static void CreateResources()
    {
        Renderer renderer = Program.GetRenderer();
        DeviceEx device = renderer.Device;
        _frames = Math.Max(renderer.MaxFramesInFlight, 1);

        scoped DescriptorSetLayoutEx.CreateInfo li = default;
        Span<VkDescriptorSetLayoutBinding> b = stackalloc VkDescriptorSetLayoutBinding[5];
        b[0] = new VkDescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorCount = 1,
            DescriptorType = VkDescriptorType.UniformBufferDynamic,
            StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit
        };
        b[1] = new VkDescriptorSetLayoutBinding
        {
            Binding = 1,
            DescriptorCount = 1,
            DescriptorType = VkDescriptorType.StorageBufferDynamic,
            StageFlags = VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit
        };
        // the hot staging's simulated gas
        b[2] = new VkDescriptorSetLayoutBinding { Binding = 2, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, StageFlags = VkShaderStageFlags.FragmentBit };
        b[3] = new VkDescriptorSetLayoutBinding { Binding = 3, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, StageFlags = VkShaderStageFlags.FragmentBit };
        b[4] = new VkDescriptorSetLayoutBinding { Binding = 4, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, StageFlags = VkShaderStageFlags.FragmentBit };
        li.Bindings = b;
        _setLayout = device.CreateDescriptorSetLayout(li, null);

        DescriptorPoolEx.CreateInfo pi = new DescriptorPoolEx.CreateInfo { MaxSets = 1 };
        Span<VkDescriptorPoolSize> ps = stackalloc VkDescriptorPoolSize[3];
        ps[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBufferDynamic, DescriptorCount = 1 };
        ps[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBufferDynamic, DescriptorCount = 1 };
        ps[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 3 };
        pi.PoolSizes = ps;
        _pool = device.CreateDescriptorPool(pi, null);
        _set = device.AllocateDescriptorSet(_pool, _setLayout);

        _buffer = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo
        {
            Name = "KittenPlasma.Fx",
            BufferUsage = VkBufferUsageFlags.UniformBufferBit,
            BufferSize = new ByteSize((nuint)((ulong)Stride.Value * (ulong)(_frames * SlotsPerFrame))),
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit
        });
        _memory = _buffer.Map();
        _memory.AsSpan().Clear();
        _anchorBuffer = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo
        {
            Name = "KittenPlasma.Anchors",
            BufferUsage = VkBufferUsageFlags.StorageBufferBit,
            BufferSize = new ByteSize((nuint)((ulong)AnchorStride.Value * (ulong)(_frames * SlotsPerFrame))),
            AllocRequiredProperties = VkMemoryPropertyFlags.HostVisibleBit | VkMemoryPropertyFlags.HostCoherentBit
        });
        _anchorMemory = _anchorBuffer.Map();
        _anchorMemory.AsSpan().Clear();

        Span<VkDescriptorBufferInfo> bis = stackalloc VkDescriptorBufferInfo[2];
        bis[0] = new VkDescriptorBufferInfo { Buffer = _buffer.VkBuffer, Offset = ByteSize.Zero, Range = new ByteSize(Stride.Value) };
        bis[1] = new VkDescriptorBufferInfo { Buffer = _anchorBuffer.VkBuffer, Offset = ByteSize.Zero, Range = new ByteSize(AnchorStride.Value) };
        HotStageVolume.Create(renderer);
        Span<VkDescriptorImageInfo> iis = stackalloc VkDescriptorImageInfo[3];
        for (int i = 0; i < 3; i++)
            iis[i] = new VkDescriptorImageInfo { ImageView = HotStageVolume.Views[i], ImageLayout = VkImageLayout.ShaderReadOnlyOptimal, Sampler = i == 2 ? HotStageVolume.Repeat : HotStageVolume.Clamp };
        Span<VkWriteDescriptorSet> w = stackalloc VkWriteDescriptorSet[5];
        for (int i = 0; i < 3; i++)
            w[2 + i] = new VkWriteDescriptorSet { DstSet = _set, DstBinding = 2 + i, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = iis.Slice(i).AsPointer() };
        w[0] = new VkWriteDescriptorSet
        {
            DstSet = _set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = VkDescriptorType.UniformBufferDynamic,
            BufferInfo = bis.AsPointer()
        };
        w[1] = new VkWriteDescriptorSet
        {
            DstSet = _set,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = VkDescriptorType.StorageBufferDynamic,
            BufferInfo = bis.Slice(1).AsPointer()
        };
        device.UpdateDescriptorSets(w, default);

        // KSA's part layout (sets 0-7, its push constant range) + ours
        Span<VkDescriptorSetLayout> sets = stackalloc VkDescriptorSetLayout[10];
        sets[0] = GlobalShaderBindings.DescriptorSetLayout;
        sets[1] = Program.Instance.TextureSystem.Layout;
        sets[2] = PartModelRenderer.ColorData.PerDrawDataDescriptorSetLayout;
        sets[3] = PartModelRenderer.ColorData.PerInstanceDataDescriptorSetLayout;
        sets[4] = PartSelectedRenderer.SelectedTextureDescriptorSetLayout;
        sets[5] = Program.GetCSMSystem().DescriptorSetLayout;
        sets[6] = Program.LightSystem.DescriptorSetLayout;
        sets[7] = AmbientOcclusionRenderer.DescriptorSetLayout;
        sets[8] = _setLayout;
        PadHalf.Create();
        sets[9] = PadHalf.SetLayout;
        VkPushConstantRange pc = new VkPushConstantRange
        {
            StageFlags = VkShaderStageFlags.FragmentBit,
            Offset = ByteSize.Zero,
            Size = ByteSize.Of<KSA.Rendering.PBR.PushConstants.PBRPushConstants.Data>()
        };
        _layoutMade = true;
        _layout = device.CreatePipelineLayout(sets, new ReadOnlySpan<VkPushConstantRange>(ref pc), null);
        Log.Info($"re-entry effect resources: {_frames} frames in flight");
    }

    // ------------------------------------------------------------------ pipelines

    private static string ShaderDir => Path.Combine(Log.Folder, "Shaders");

    private static string Source(bool vertex, int kind = 0)
    {
        // KSA's shared declarations (global set 0 with the camera) from the folder of its own part shader
        string mesh = Path.GetDirectoryName(ModLibrary.Get<ShaderReference>("MeshIndirectVert").ModPath) ?? ".";
        string common = Path.GetFullPath(Path.Combine(mesh, "..", "Common"));
        var sb = new StringBuilder();
        sb.Append("#version 460\n");
        if (vertex && kind >= 7)
        {
            // the pad's steam and water stand in the game's own light: its sun behind its clouds, its sky (PadShaders.Light)
            sb.Append("#define SET_TEXTURE 1\n#define PAD_KSA_LIGHT\n");
            foreach (string f in new[] { "TextureSet.glsl", "Shared.glsl", "../Atmosphere/AtmosphereLuts.glsl", "../Clouds/ShadowVolume/ShadowVolume.glsl", "CloudLighting.glsl" })
                sb.Append(PlasmaShader.Inline(Path.GetFullPath(Path.Combine(common, f)), 0)).Append('\n');
        }
        if (vertex)
        {
            sb.Append(PlasmaShader.Inline(Path.Combine(common, "Shared.glsl"), 0)).Append('\n');
            sb.Append(PlasmaShader.Inline(Path.Combine(common, "Camera.glsl"), 0)).Append('\n');
        }
        sb.Append(FxShaders.Ubo).Append(kind switch
        {
            1 => vertex ? FxShaders.RibbonVert : FxShaders.RibbonFrag,
            2 => vertex ? FxShaders.FlameVert : FxShaders.FlameFrag,
            3 => FxShaders.VaporCommon + (vertex ? FxShaders.VaporShellVert : FxShaders.VaporShellFrag),
            4 => vertex ? FxShaders.VaporConeVert : FxShaders.VaporConeFrag,
            5 => vertex ? GlowShaders.Vert : GlowShaders.Frag,
            -11 => ReentryShaders.Vert,
            6 => vertex ? SplashShaders.Vert : SplashShaders.Frag,
            7 => vertex ? PadShaders.Light + PadShaders.PuffVert : PadShaders.PuffFrag,
            9 => PadShaders.SceneDepth + PadShaders.PuffFrag,
            10 => PadShaders.SceneDepth + SplashShaders.Frag,
            8 => vertex ? PadShaders.Light + PadShaders.JetVert : PadShaders.JetFrag,
            11 => PadShaders.SceneDepth + ReentryShaders.Frag,
            _ => vertex ? FxShaders.Vert : FxShaders.Frag,
        });
        return sb.ToString();
    }

    private static VkShaderModule Compile(DeviceEx device, bool vertex, out VkShaderStageFlags stage, int kind = 0)
    {
        Directory.CreateDirectory(ShaderDir);
        string path = Path.Combine(ShaderDir, (kind switch { 1 => "ReentryStreak", 2 => "GroundFire", 3 => "VaporShell", 4 => "VaporCone", 5 => "EngineGlow", 6 => "HotStageSplash", 7 => "PadSteam", 8 => "PadWater", 9 => "PadSteamHalf", 10 => "HotStageSplashHalf", 11 or -11 => "ReentryGas", _ => "ReentryFx" }) + (vertex ? ".vert" : ".frag"));
        File.WriteAllText(path, Source(vertex, kind), new UTF8Encoding(false));
        return ShaderModuleUtils.FromFile(device, path, out stage, ShaderCompilerResolve.GetCompileOptionsWithIncludeCallback());
    }

    private static void BuildPipelines()
    {
        Renderer renderer = Program.GetRenderer();
        DeviceEx device = renderer.Device;
        VkShaderModule vs = Compile(device, true, out var vStage);
        VkShaderModule fs = Compile(device, false, out var fStage);
        try
        {
            for (int layer = 0; layer < Layers; layer++)
            {
                StaticPipes[layer] = CreatePipeline(renderer, device, vs, vStage, fs, fStage, layer);
                DynamicPipes[layer] = CreatePipeline(renderer, device, vs, vStage, fs, fStage, layer);
            }
        }
        finally
        {
            device.DestroyShaderModule(vs, null);
            device.DestroyShaderModule(fs, null);
        }
        VkShaderModule rv = Compile(device, true, out var rvStage, 1);
        VkShaderModule rf = Compile(device, false, out var rfStage, 1);
        try { _ribbonPipe = CreatePipeline(renderer, device, rv, rvStage, rf, rfStage, 0, ribbon: true); }
        finally
        {
            device.DestroyShaderModule(rv, null);
            device.DestroyShaderModule(rf, null);
        }
        VkShaderModule gv = Compile(device, true, out var gvStage, 2);
        VkShaderModule gf = Compile(device, false, out var gfStage, 2);
        try { _flamePipe = CreatePipeline(renderer, device, gv, gvStage, gf, gfStage, 0, ribbon: true); }
        finally
        {
            device.DestroyShaderModule(gv, null);
            device.DestroyShaderModule(gf, null);
        }
        VkShaderModule cv = Compile(device, true, out var cvStage, 3);
        VkShaderModule cf = Compile(device, false, out var cfStage, 3);
        try
        {
            for (int i = 0; i < VaporShells; i++)
            {
                VaporStatic[i] = CreatePipeline(renderer, device, cv, cvStage, cf, cfStage, i, alpha: true);
                VaporDynamic[i] = CreatePipeline(renderer, device, cv, cvStage, cf, cfStage, i, alpha: true);
            }
        }
        finally
        {
            device.DestroyShaderModule(cv, null);
            device.DestroyShaderModule(cf, null);
        }
        VkShaderModule kv = Compile(device, true, out var kvStage, 4);
        VkShaderModule kf = Compile(device, false, out var kfStage, 4);
        try { _conePipe = CreatePipeline(renderer, device, kv, kvStage, kf, kfStage, 0, ribbon: true, alpha: true); }
        finally
        {
            device.DestroyShaderModule(kv, null);
            device.DestroyShaderModule(kf, null);
        }
        VkShaderModule ev = Compile(device, true, out var evStage, 5);
        VkShaderModule ef = Compile(device, false, out var efStage, 5);
        try
        {
            // layer 0 the glow (light, added), layer 1 the frost (white, premultiplied over the scene), layer 2 the hot-staging heat
            // tint (the steel's own colour multiplied: it keeps its shine and reflections - an opaque colour over it read as mud, 12-23)
            for (int i = 0; i < 3; i++)
            {
                GlowStatic[i] = CreatePipeline(renderer, device, ev, evStage, ef, efStage, i, alpha: i == 1, multiply: i == 2);
                GlowDynamic[i] = CreatePipeline(renderer, device, ev, evStage, ef, efStage, i, alpha: i == 1, multiply: i == 2);
            }
        }
        finally
        {
            device.DestroyShaderModule(ev, null);
            device.DestroyShaderModule(ef, null);
        }
        // the hot-staging splash: a raymarched box in depth slices, light and soot (premultiplied)
        VkShaderModule hv = Compile(device, true, out var hvStage, 6);
        VkShaderModule hf = Compile(device, false, out var hfStage, 6);
        try { _splashPipe = CreatePipeline(renderer, device, hv, hvStage, hf, hfStage, 0, ribbon: true, alpha: true); }
        finally
        {
            device.DestroyShaderModule(hv, null);
            device.DestroyShaderModule(hf, null);
        }
        _pipesMade = true;
        try
        {
            for (int k = 7; k <= 8; k++)
            {
                VkShaderModule pv = Compile(device, true, out var pvStage, k);
                VkShaderModule pf = Compile(device, false, out var pfStage, k);
                try
                {
                    VkPipeline made = CreatePipeline(renderer, device, pv, pvStage, pf, pfStage, 0, ribbon: true, alpha: true);
                    if (k == 7) _puffPipe = made; else _jetPipe = made;
                    if (k != 7) continue;
                    VkShaderModule ph = Compile(device, false, out var phStage, 9);
                    // (no depth test: the puff itself ends where the scene begins)
                    try { _puffHalfPipe = CreatePipeline(renderer, device, pv, pvStage, ph, phStage, 0, ribbon: true, alpha: true, noDepth: true, target: PadHalf.Build()); }
                    catch (Exception ex) { PadHalf.DestroyPipelines(); Log.Error("half-resolution steam not built (full resolution is used)", ex); }
                    finally { device.DestroyShaderModule(ph, null); }
                    if (!PadHalf.Ready) continue;
                    // the hot-staging fire in the same pass
                    VkShaderModule sv = Compile(device, true, out var svStage, 6), sf = Compile(device, false, out var sfStage, 10);
                    try { _splashHalfPipe = CreatePipeline(renderer, device, sv, svStage, sf, sfStage, 0, ribbon: true, alpha: true, noDepth: true, target: PadHalf.Target); }
                    finally { device.DestroyShaderModule(sv, null); device.DestroyShaderModule(sf, null); }
                    // and the re-entry gas
                    VkShaderModule rgv = Compile(device, true, out var rgvStage, -11), rgf = Compile(device, false, out var rgfStage, 11);
                    try { _gasPipe = CreatePipeline(renderer, device, rgv, rgvStage, rgf, rgfStage, 0, ribbon: true, alpha: true, noDepth: true, target: PadHalf.Target); GasReady = true; }
                    finally { device.DestroyShaderModule(rgv, null); device.DestroyShaderModule(rgf, null); }
                }
                finally
                {
                    device.DestroyShaderModule(pv, null);
                    device.DestroyShaderModule(pf, null);
                }
            }
            PadReady = true;
        }
        catch (Exception ex) { PadReady = false; Log.Error("pad steam and water not built (the game's particles are used)", ex); }
        _ready = true;
        Status = "re-entry effect ready";
        Log.Info(Status);
    }

    private static VkPipeline CreatePipeline(Renderer renderer, DeviceEx device, VkShaderModule vs, VkShaderStageFlags vStage,
        VkShaderModule fs, VkShaderStageFlags fStage, int layer, bool ribbon = false, bool alpha = false, bool noDepth = false, bool multiply = false, KSA.Rendering.RenderTarget? target = null)
    {
        VkSpecializationMapEntry entry = new VkSpecializationMapEntry { ConstantID = 0, Offset = ByteSize.Zero, Size = ByteSize.Of<int>() };
        int value = layer;
        VkSpecializationInfo spec = new VkSpecializationInfo { MapEntryCount = 1, MapEntries = &entry, DataSize = ByteSize.Of<int>(), Data = &value };
        Span<VkPipelineShaderStageCreateInfo> stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Name = "main"u8.AsPointer(), Module = vs, Stage = vStage, SpecializationInfo = &spec };
        stages[1] = new VkPipelineShaderStageCreateInfo { Name = "main"u8.AsPointer(), Module = fs, Stage = fStage, SpecializationInfo = &spec };
        Span<VkPipelineShaderStageCreateInfo> span = stages;
        VkPipelineInputAssemblyStateCreateInfo ia = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
        VkPipelineRasterizationStateCreateInfo rs = new VkPipelineRasterizationStateCreateInfo
        {
            CullMode = VkCullModeFlags.None,
            FrontFace = VkFrontFace.CounterClockwise,
            PolygonMode = VkPolygonMode.Fill,
            LineWidth = 1f
        };
        // a true additive blend: KSA's "additive" preset multiplies the destination by its alpha, and the part models
        // write alpha 0 - the hull came out black under the effect
        // the vapour collars are white droplets in front of the scene, not light: premultiplied alpha blending
        VkPipelineColorBlendAttachmentState att = new VkPipelineColorBlendAttachmentState
        {
            BlendEnable = true,
            SrcColorBlendFactor = multiply ? VkBlendFactor.DstColor : VkBlendFactor.One,
            DstColorBlendFactor = multiply ? VkBlendFactor.Zero : alpha ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.One,
            ColorBlendOp = VkBlendOp.Add,
            // (into our own half-size target the cover adds up; the scene keeps its alpha)
            SrcAlphaBlendFactor = target != null ? VkBlendFactor.One : VkBlendFactor.Zero,
            DstAlphaBlendFactor = target != null ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.One,
            AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit
        };
        VkPipelineColorBlendStateCreateInfo blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &att };
        VkGraphicsPipelineCreateInfo info = new VkGraphicsPipelineCreateInfo
        {
            Layout = _layout,
            StageCount = span.Length,
            Stages = span.AsPointer(),
            DynamicState = renderer.DynamicStateInfo,
            ViewportState = renderer.ViewportState,
            // the streaks make their own vertices (no buffer); the redrawn part models bring KSA's mesh layout
            VertexInputState = ribbon ? new VertexInput(0, 0) : new VertexInput(1, 3).AddBinding(0, ByteSize.Of<float3>(2) + ByteSize.Of<float2>(), VkVertexInputRate.Vertex)
                .AddAttribute(0, 0, VkFormat.R32G32B32SFloat, new ByteSize(0u))
                .AddAttribute(1, 0, VkFormat.R32G32B32SFloat, new ByteSize(12u))
                .AddAttribute(2, 0, VkFormat.R32G32SFloat, new ByteSize(24u)),
            InputAssemblyState = &ia,
            RasterizationState = &rs,
            DepthStencilState = noDepth ? RenderingPresets.ReverseZDepthStencil.NoDepthTestNoWrite : RenderingPresets.ReverseZDepthStencil.DepthTestNoWrite,
            ColorBlendState = &blend
        };
        (target ?? Program.OffscreenTarget).SetupGraphicsPipeline(ref info);
        return device.CreateGraphicsPipeline(default, info, null);
    }

    private static void DestroyPipelines()
    {
        DeviceEx device = Program.GetRenderer().Device;
        for (int i = 0; i < Layers; i++)
        {
            if (_pipesMade) { device.DestroyPipeline(StaticPipes[i], null); device.DestroyPipeline(DynamicPipes[i], null); }
            StaticPipes[i] = default;
            DynamicPipes[i] = default;
        }
        if (_pipesMade) { device.DestroyPipeline(_ribbonPipe, null); device.DestroyPipeline(_flamePipe, null); device.DestroyPipeline(_conePipe, null); device.DestroyPipeline(_splashPipe, null); }
        if (_pipesMade && PadReady) { device.DestroyPipeline(_puffPipe, null); device.DestroyPipeline(_jetPipe, null); }
        if (PadHalf.Ready) { device.DestroyPipeline(_puffHalfPipe, null); device.DestroyPipeline(_splashHalfPipe, null); }
        if (GasReady) device.DestroyPipeline(_gasPipe, null);
        GasReady = false;
        _gasPipe = default;
        _splashHalfPipe = default;
        _puffHalfPipe = default;
        PadHalf.DestroyPipelines();
        PadReady = false;
        _puffPipe = _jetPipe = default;
        _splashPipe = default;
        _conePipe = default;
        for (int i = 0; i < 3; i++)
        {
            if (_pipesMade) { device.DestroyPipeline(GlowStatic[i], null); device.DestroyPipeline(GlowDynamic[i], null); }
            GlowStatic[i] = default;
            GlowDynamic[i] = default;
        }
        for (int i = 0; i < VaporShells; i++)
        {
            if (_pipesMade) { device.DestroyPipeline(VaporStatic[i], null); device.DestroyPipeline(VaporDynamic[i], null); }
            VaporStatic[i] = default;
            VaporDynamic[i] = default;
        }
        _ribbonPipe = default;
        _flamePipe = default;
        _ready = false;
        _pipesMade = false;
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>Set 0 (KSA's global data: the camera) for this view - in the translucency phase other passes bound
    /// their own sets.</summary>
    private static void BindGlobal(CommandBuffer cb, IViewport viewport)
    {
        // 5707: one set per view and frame, no dynamic offset any more
        VkDescriptorSet g = GlobalShaderBindings.DescriptorSet(viewport.ShaderSlot);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, new ReadOnlySpan<VkDescriptorSet>(ref g), Span<ByteSize32>.Empty);
    }

    /// <summary>Set 1, the game's textures (its cloud shadow and sky volumes): only the pad's steam and water read it.</summary>
    private static void BindTextures(CommandBuffer cb)
    {
        VkDescriptorSet t = Program.Instance.TextureSystem.DescriptorSet;
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 1, new ReadOnlySpan<VkDescriptorSet>(ref t), Span<ByteSize32>.Empty);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuVehicle
    {
        public float4 CenterRadius, FlowIntensity, Shape;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuBlock
    {
        public float4 Header;
        public float4 C0, C1, C2, C3, C4, C5;
        public float4 Ribbon;
        public float4 Flame, FlameUp;
        public float4 Vapor, VapSun;
        public float4 VV0, VV1, VV2, VV3, VV4, VV5, VV6, VV7, VV8, VV9, VV10, VV11, VV12, VV13, VV14, VV15;
        public GpuVehicle V0, V1, V2, V3, V4, V5, V6, V7;
        public float4 Glow;
        public float4 GlowSphere;
        public float4 Scorch;
        public float4 PadUp, PadSun, PadSky, PadL0, PadL1, PadL2, PadL3, PadQ;
        public float4 BoosterUp;      // (1024 bytes now: the whole Stride)
    }

    private static float4 C(float[] rgb, float scale) => rgb.Length >= 3 ? new float4(rgb[0] * scale, rgb[1] * scale, rgb[2] * scale, 0) : new float4(scale, 0, 0, 0);

    private static void WritePostfix(CommandBuffer commandBuffer, IViewport viewport, int frameIndex)
    {
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        Draw(commandBuffer, viewport, frameIndex);
        DrawMs += ((System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency - DrawMs) * 0.05;
    }

    // ---- the live cameras (user 12-30: no re-entry gas, no Raptor glow, nothing at the pad in a static fire)
    private static bool _camOff;
    private static int _camDrawn, _camFar;
    private static double _camMs, _camLogAt = double.NegativeInfinity;

    /// <summary>A secondary view our pipelines can draw in.</summary>
    private static bool IsCamera(IViewport v) => !_camOff && !v.IsMain() && v is IGameViewport && !v.Is(ViewportType.ReflectionProbe) && v.HasAny(ViewportOptionFlags.RenderAtmosphere)
        && v.OffscreenTarget is { ColorImage: not null, DepthImage: not null } t && t.Samples == Program.OffscreenTarget.Samples && t.ColorFormat == Program.OffscreenTarget.ColorFormat;

    private static void CameraPostfix(IViewport viewport, CommandBuffer commandBuffer)
    {
        if (!_ready || _failed || !IsCamera(viewport)) return;
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        Draw(commandBuffer, viewport, Program.Instance.ResourceFrameIndex);
        _camMs += (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double now = Environment.TickCount64 / 1000.0;
        if (_camDrawn == 0 || now - _camLogAt < 30) return;
        Log.Info(FormattableString.Invariant($"FX in the live cameras: {_camDrawn} pictures, {_camFar} with steam behind a plume, {_camMs / _camDrawn:0.00} ms each to record"));
        _camLogAt = now; _camDrawn = _camFar = 0; _camMs = 0;
    }

    /// <summary>What recording the effects takes a view, smoothed.</summary>
    public static double DrawMs;

    /// <summary>
    /// Our own pass over the scene's colour WITH its depth. KSA 6067 ends its pass after each particle renderer, and the
    /// last one (the smoke's composite) has no depth attached: the pad's fire came out in front of the ship, the arms
    /// and the mount (user 12-17).
    /// </summary>
    private static void BeginPass(CommandBuffer cb, IViewport view)
    {
        var target = view.OffscreenTarget;
        VkRenderingAttachmentInfo color = new VkRenderingAttachmentInfo
        {
            ImageView = target.ColorAttachment.ImageView,
            ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            ResolveMode = VkResolveModeFlags.None,
            LoadOp = VkAttachmentLoadOp.Load,
            StoreOp = VkAttachmentStoreOp.Store
        };
        VkRenderingAttachmentInfo depth = new VkRenderingAttachmentInfo
        {
            ImageView = target.DepthAttachment.ImageView,
            ImageLayout = VkImageLayout.DepthAttachmentOptimal,
            ResolveMode = VkResolveModeFlags.None,
            LoadOp = VkAttachmentLoadOp.Load,
            StoreOp = VkAttachmentStoreOp.Store
        };
        VkRenderingInfo info = new VkRenderingInfo
        {
            RenderArea = new VkRect2D(view.IsMain() ? Program.GetRenderer().Extent : new VkExtent2D(view.Size.X, view.Size.Y)),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            ColorAttachments = &color,
            DepthAttachment = &depth
        };
        cb.BeginRendering(in info);
        Program.SetViewport(cb);
    }

    /// <summary>One vehicle's re-entry gas: where its map lies in this view, its state, and the map itself.</summary>
    private static bool FillGas(Span<float4> a, int at, Camera camera, PlasmaVehicle pv, Settings s)
    {
        var m = pv.Map;
        Vehicle veh = pv.Vehicle;
        doubleQuat q = veh.Body2Cce;
        double3 c = camera.GetPositionEgo(veh) + (m.Center - veh.CenterOfMassAsmb).Transform(q);
        double rb = Math.Max(m.Inner, 0.3), I = pv.Intensity;
        if (c.Length() > 4000 * rb) return false;                   // (under a pixel)
        double3 U = m.U.Transform(q), V = m.V.Transform(q), F = m.F.Transform(q);
        // thin air: a deep, soft layer; thick air: pressed onto the wall
        double D = rb * (0.15 + 0.20 * (1 - I)) * Math.Clamp(s.GasThickness, 0.2f, 3f), wake = rb * (4 + 14 * I) * Math.Max(s.WakeLength, 0.1f);
        double slow = s.PlanetColors ? Palette.Ease(pv.Parent).colour : 1, fast = Math.Clamp((pv.Airspeed - 3200 * slow) / (3600 * slow), 0, 1);
        if (s.ForceIntensity >= 0) fast = 1;
        fast = fast * fast * (3 - 2 * fast);
        a[at] = new float4((float)c.X, (float)c.Y, (float)c.Z, (float)I);
        a[at + 1] = new float4((float)U.X, (float)U.Y, (float)U.Z, (float)m.HalfU);
        a[at + 2] = new float4((float)V.X, (float)V.Y, (float)V.Z, (float)m.HalfV);
        a[at + 3] = new float4((float)F.X, (float)F.Y, (float)F.Z, (float)rb);
        a[at + 4] = new float4((float)(m.ZMin - wake), (float)(m.ZMax + 9 * D), (float)wake, pv.Seed);
        a[at + 5] = new float4((float)D, (float)fast, (float)pv.Soak, 0);
        a[at + 6] = a[at + 7] = default;
        MemoryMarshal.Cast<uint, float4>(m.Cells.AsSpan()).CopyTo(a.Slice(at + 2 * ReentryMap.Header, ReentryMap.NU * ReentryMap.NV / 2));
        return true;
    }

    /// <summary>The pad's steam puffs (far to near for this view), water nozzles, daylight and fire lights.</summary>
    private static void FillPad(ref GpuBlock block, Span<float4> anchors, Camera camera, PadFx.Puff[] puffs, System.Collections.Generic.List<PadFx.Source> jets, Settings s,
        bool split, out PadCounts n)
    {
        n = default;
        block.PadQ = new float4((float)PadFx.Quality, PadHalf.Scale, 0, 0);     // (the hot staging reads the scale too)
        if (puffs.Length == 0 && jets.Count == 0) return;
        Celestial planet = puffs.Length > 0 ? puffs[0].Planet : jets[0].Planet;
        double3 at = puffs.Length > 0 ? puffs[0].Pos : new double3(jets[0].Data[0], jets[0].Data[1], jets[0].Data[2]);
        double3 up = double3.Normalize(GroundFire.Dir(planet, double3.Normalize(at)));
        static float4 F(double3 v, double w) => new((float)v.X, (float)v.Y, (float)v.Z, (float)w);
        // daylight there: the sun's height over the horizon dims and warms it, the sky follows a little later
        double e = up.X * block.VapSun.X + up.Y * block.VapSun.Y + up.Z * block.VapSun.Z;
        static double Smooth(double a, double b, double x) { x = Math.Clamp((x - a) / (b - a), 0, 1); return x * x * (3 - 2 * x); }
        double day = Smooth(-0.02, 0.14, e), warm = Smooth(0.0, 0.34, e), sky = Smooth(-0.16, 0.26, e);
        int w0 = PadAnchors + 2 * PuffSlots;
        block.PadQ = new float4((float)PadFx.Quality, PadHalf.Scale, 0, 0);
        block.PadUp = F(up, s.PadSteamBrightness);
        block.PadSun = F(new double3(1.0, 0.60 + 0.36 * warm, 0.32 + 0.58 * warm) * (0.74 * day), PadAnchors);
        block.PadSky = F(new double3(0.016 + 0.40 * sky, 0.020 + 0.44 * sky, 0.030 + 0.49 * sky), w0);
        Span<float4> lights = MemoryMarshal.CreateSpan(ref block.PadL0, 4);
        int nl = 0;
        double t = Universe.GetElapsedSeconds();
        var fires = new System.Collections.Generic.List<(double3 ego, double k)>();
        foreach (var src in PadFx.Lights())
            for (int i = 0; i + PadFx.LightStride <= src.Data.Length; i += PadFx.LightStride)
                fires.Add((GroundFire.Ego(camera, src.Planet, new double3(src.Data[i], src.Data[i + 1], src.Data[i + 2])), src.Data[i + 3]));
        fires.Sort((a, b) => b.k.CompareTo(a.k));
        foreach (var (ego, k) in fires)
        {
            if (nl >= 4) break;
            double flick = 0.90 + 0.06 * Math.Sin(t * 23 + nl * 2.1) + 0.05 * Math.Sin(t * 37 + nl * 4.7);
            lights[nl++] = F(ego, k * flick);
        }
        if (puffs.Length > 0)
        {
            var order = new (double d, int i, double3 c)[puffs.Length];
            int m = 0;
            for (int i = 0; i < puffs.Length; i++)
            {
                double3 c = GroundFire.Ego(camera, puffs[i].Planet, puffs[i].Pos);
                double d = c.Length();
                if (d > 40000 || puffs[i].Erosion > 0.97 || puffs[i].R / Math.Max(d, 1) < 0.0006) continue;      // (under a pixel or two)
                order[m++] = (d, i, c);
            }
            Array.Sort(order, 0, m, System.Collections.Generic.Comparer<(double d, int i, double3 c)>.Create((a, b) => b.d.CompareTo(a.d)));
            int from = Math.Max(0, m - PadFx.MaxPuffs), at0 = 0;
            // how much of each lies behind the plumes: those are drawn before them, the rest after
            var behind = split ? new float[m] : Array.Empty<float>();
            int both = 0;
            for (int j = from; split && j < m; j++)
            {
                ref PadFx.Puff p = ref puffs[order[j].i];
                float w = (float)Behind(order[j].c, p.R, up, p.Pos.Length() - p.GroundR);
                w = w < 0.04f ? 0 : w > 0.96f ? 1 : w;
                if (w > 0 && w < 1 && ++both > PuffSlots - PadFx.MaxPuffs) w = w < 0.5f ? 0 : 1;
                behind[j] = w;
            }
            for (int pass = split ? 0 : 1; pass < 2; pass++)
            {
                for (int j = from; j < m; j++)
                {
                    float share = !split ? 1 : pass == 0 ? behind[j] : 1 - behind[j];
                    if (share <= 0) continue;
                    ref PadFx.Puff p = ref puffs[order[j].i];
                    int b = (PadAnchors + 2 * at0) * 2;
                    double3 ax = GroundFire.Dir(p.Planet, p.Axis);
                    anchors[b] = F(order[j].c, p.R * 1.30);     // (the lumps fill about three quarters of the ball)
                    anchors[b + 1] = new float4((float)p.Erosion, (float)(p.Density * s.PadSteamDensity) * share, (float)p.Seed, (float)p.Roll);
                    anchors[b + 2] = new float4((float)p.Sun, (float)p.Sky, (float)(p.Pos.Length() - p.GroundR), (float)p.Stretch);
                    anchors[b + 3] = F(ax, p.Heat);
                    at0++;
                }
                if (pass == 0) n.FarPuffs = at0;
            }
            n.Puffs = at0 - n.FarPuffs;
        }
        int jets0 = 0;
        for (int pass = split ? 0 : 1; pass < 2; pass++)
        {
            foreach (var src in jets)
            {
                double[] d = src.Data;
                for (int i = 0; i + PadFx.JetStride <= d.Length && jets0 < PadFx.MaxNozzles; i += PadFx.JetStride)
                {
                    double3 ego = GroundFire.Ego(camera, src.Planet, new double3(d[i], d[i + 1], d[i + 2]));
                    if (ego.Length() > 6000) continue;
                    if (split && Behind(ego, 3, up, Math.Max(d[i + 8], 0)) > 0.5 != (pass == 0)) continue;
                    int b = (w0 + 2 * jets0) * 2;
                    anchors[b] = F(ego, Math.Clamp(d[i + 7], 0, 1) * s.PadWater);
                    anchors[b + 1] = F(GroundFire.Dir(src.Planet, new double3(d[i + 3], d[i + 4], d[i + 5])), d[i + 6]);
                    anchors[b + 2] = new float4((float)d[i + 8], (float)d[i + 9], (float)d[i + 10], (float)d[i + 11]);
                    anchors[b + 3] = F(GroundFire.Dir(src.Planet, new double3(d[i + 12], d[i + 13], d[i + 14])), Math.Floor(d[i + 15]) + (i / PadFx.JetStride * 0.37 + 0.05) % 0.98);
                    jets0++;
                }
            }
            if (pass == 0) n.FarJets = jets0;
        }
        n.Jets = jets0 - n.FarJets;
        PadStatus = $"{n.FarPuffs + n.Puffs} puffs ({n.FarPuffs} behind {(split ? Plumes.Count : 0)} plume(s)), {n.FarJets + n.Jets} nozzles, {nl} lights, day {day:0.00}";
    }

    /// <summary>What FillPad wrote: first what lies behind the plumes, then the rest.</summary>
    private struct PadCounts { public int FarPuffs, Puffs, FarJets, Jets; }

    // ---- the plumes. KSA draws them without a depth, and the pad's steam after them covered them even from above, with the plume between the
    // eye and the steam (user 12-23, with a photo). So the steam and water behind a plume are drawn just before KSA's plumes, the rest after.
    private static FieldInfo? _exInstances, _exCount;
    private static readonly System.Collections.Generic.List<(double3 exit, double3 axis, double r, double r1, double len)> Plumes = new();
    /// <summary>The view whose steam behind the plumes is already in its picture.</summary>
    private static IViewport? _farFor;

    private static void ExhaustPrefix(VolumetricExhaustRenderer __instance, CommandBuffer inCommandBuffer, IViewport inViewport, int inFrameIndex)
    {
        _farFor = null;
        try { if (_exInstances != null && _exCount != null && ReferenceEquals(inViewport.OffscreenTarget, Program.OffscreenTarget)) PlumeShader.Watch((ExhaustInstance[])_exInstances.GetValue(__instance)!, (int)_exCount.GetValue(__instance)!); } catch { }
        if (!_ready || _failed || !PadReady || !PadHalf.Ready || !Settings.Current.PadVolumes) return;
        var puffs = PadFx.Render;
        bool main = ReferenceEquals(inViewport.OffscreenTarget, Program.OffscreenTarget);
        if (puffs.Length == 0 || !main && !IsCamera(inViewport)) return;
        try
        {
            FindPlumes((ExhaustInstance[])_exInstances!.GetValue(__instance)!, (int)_exCount!.GetValue(__instance)!);
            if (Plumes.Count == 0) return;          // (engines off: all of it later, as ever)
            int slot = NextSlot(inFrameIndex);
            if (slot < 0) return;
            Camera camera = inViewport.GetCamera();
            var block = new GpuBlock { Header = new float4((float)(Universe.GetElapsedSeconds() % 10000.0), 0, 0, 0) };
            double3 sun = default;
            try { if (Universe.WorldSun != null) sun = double3.Normalize(camera.GetPositionEgo(Universe.WorldSun)); } catch { }
            block.VapSun = new float4((float)sun.X, (float)sun.Y, (float)sun.Z, 0);
            Span<float4> anchors = MemoryMarshal.Cast<byte, float4>(_anchorMemory.AsSpan().Slice(slot * (int)AnchorStride.Value, (int)AnchorStride.Value));
            FillPad(ref block, anchors, camera, puffs, PadFx.Jets(), Settings.Current, true, out var n);
            if (!PadHalf.Use(inViewport.OffscreenTarget)) return;
            _farFor = inViewport;
            if (n.FarPuffs == 0 && n.FarJets == 0) return;
            // (a camera's plumes go straight into its plain image, KittenCam/Plumes: the steam has to be in that one, not only in the multisampled one)
            bool spread = !main && inViewport.OffscreenTarget.ColorMsaa != null;
            if (spread) SingleToMultisamplePass.Run(inCommandBuffer, inViewport, inFrameIndex);
            MemoryMarshal.Write(_memory.AsSpan().Slice(slot * (int)Stride.Value, Marshal.SizeOf<GpuBlock>()), in block);
            Span<ByteSize32> offsets = stackalloc ByteSize32[2];
            offsets[0] = new ByteSize32((uint)(slot * (int)Stride.Value));
            offsets[1] = new ByteSize32((uint)(slot * (int)AnchorStride.Value));
            if (n.FarJets > 0)
            {
                BeginPass(inCommandBuffer, inViewport);
                try { DrawJets(inCommandBuffer, inViewport, offsets, 0, n.FarJets); }
                finally { inCommandBuffer.EndRendering(); }
            }
            if (n.FarPuffs > 0)
            {
                PadHalf.Begin(inCommandBuffer);
                DrawHalfPuffs(inCommandBuffer, inViewport, offsets, 0, n.FarPuffs);
                PadHalf.End(inCommandBuffer);
            }
            if (spread) inViewport.OffscreenTarget.ResolveAttachments(inCommandBuffer, inResolveDepth: false);
            if (!main) _camFar++;
            Program.SetViewport(inCommandBuffer);
        }
        catch (Exception ex)
        {
            if (!main) { _camOff = true; Log.Error("steam behind the plumes failed in a live camera, no effects in them", ex); return; }
            _failed = true;
            Status = "draw failed: " + ex.Message;
            Log.Error("pad steam behind the plumes failed, effects turned off", ex);
        }
    }

    /// <summary>The plumes in view, the engines of a cluster as one.</summary>
    private static void FindPlumes(ExhaustInstance[] all, int count)
    {
        Plumes.Clear();
        for (int i = 0; i < count && i < all.Length; i++)
        {
            ref ExhaustInstance e = ref all[i];
            if (e.nozzleRadius < 0.3f || !(e.boundingLength > 5)) continue;                     // (attitude jets)
            double3 p = new(e.volumeTopAndLength.X, e.volumeTopAndLength.Y, e.volumeTopAndLength.Z);
            double3 a = double3.Normalize(new double3(e.axisAndBoundingRadius.X, e.axisAndBoundingRadius.Y, e.axisAndBoundingRadius.Z));
            double r1 = Math.Max(e.axisAndBoundingRadius.W, e.nozzleRadius);
            bool joined = false;
            for (int k = 0; k < Plumes.Count && !joined; k++)
            {
                var c = Plumes[k];
                double3 d = p - c.exit;
                if (d.Length() > 14 || double3.Dot(a, c.axis) < 0.9) continue;
                double off = (d - c.axis * double3.Dot(d, c.axis)).Length();
                // (a circle that holds both)
                double r = Math.Max(c.r, off + e.nozzleRadius);
                Plumes[k] = (c.exit, c.axis, r, Math.Max(c.r1, off + r1), Math.Max(c.len, e.boundingLength));
                joined = true;
            }
            if (!joined && Plumes.Count < 8) Plumes.Add((p, a, e.nozzleRadius, r1, e.boundingLength));
        }
    }

    /// <summary>0 = in front of the plumes seen from the eye (the origin), 1 = behind them, between while level with one. The plume that counts is
    /// the one closest to the line of sight; its near side is what the steam is compared with, and it ends on the ground.</summary>
    private static double Behind(double3 c, double radius, double3 up, double height)
    {
        double dist = c.Length();
        if (dist < 1) return 0;
        double3 ray = c / dist;
        double best = double.MaxValue, w = 0;
        foreach (var (exit, axis, r, r1, len) in Plumes)
        {
            double L = len, down = -double3.Dot(axis, up);
            if (down > 0.05) L = Math.Min(L, Math.Max(height + double3.Dot(exit - c, up), 1) / down);
            // closest points of the line of sight (t) and the plume's axis (x)
            double k = double3.Dot(ray, axis), e = double3.Dot(exit, ray), f = double3.Dot(exit, axis), sin2 = Math.Max(1 - k * k, 1e-4);
            double x = Math.Clamp((e * k - f) / sin2, 0, L), t = Math.Max(e + k * x, 0);
            double rad = r + (r1 - r) * Math.Min(x / Math.Max(L, 1), 1);
            double gap = (exit + axis * x - ray * t).Length() - rad;
            if (gap >= best) continue;
            best = gap;
            double front = t - 0.7 * rad / Math.Max(Math.Sqrt(sin2), 0.15);
            double q = Math.Clamp(((dist - front) / Math.Max(0.7 * radius, 1) + 1) * 0.5, 0, 1);
            w = q * q * (3 - 2 * q);
        }
        return w;
    }

    private static int NextSlot(int frameIndex)
    {
        if (frameIndex != _lastFrameIndex) { _lastFrameIndex = frameIndex; _slot = 0; }
        return _slot >= SlotsPerFrame ? -1 : (frameIndex % _frames) * SlotsPerFrame + _slot++;
    }

    private static void DrawJets(CommandBuffer cb, IViewport viewport, Span<ByteSize32> offsets, int first, int count)
    {
        cb.BindPipeline(VkPipelineBindPoint.Graphics, _jetPipe);
        BindGlobal(cb, viewport);
        BindTextures(cb);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
        cb.Draw(PadShaders.JetSegments * 6, count * PadShaders.Strands, 0, first * PadShaders.Strands);
    }

    private static void DrawHalfPuffs(CommandBuffer cb, IViewport viewport, Span<ByteSize32> offsets, int first, int count)
    {
        cb.BindPipeline(VkPipelineBindPoint.Graphics, _puffHalfPipe);
        BindGlobal(cb, viewport);
        BindTextures(cb);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 9, new ReadOnlySpan<VkDescriptorSet>(ref PadHalf.Set), Span<ByteSize32>.Empty);
        cb.Draw(36, count, 0, first);
    }

    private static void Draw(CommandBuffer inCommandBuffer, IViewport viewport, int frameIndex)
    {
        if (!_ready || _failed) return;
        bool main = ReferenceEquals(viewport.OffscreenTarget, Program.OffscreenTarget);
        bool split = ReferenceEquals(_farFor, viewport);
        if (split) _farFor = null;
        var list = Plasma.Render;
        var fires = GroundFire.Snapshot();
        var vapor = Vapor.Render;
        var glowing = EngineGlow.Render;
        var spots = HotStageScorch.Render;
        var puffs = PadReady ? PadFx.Render : Array.Empty<PadFx.Puff>();
        var jets = PadReady && Settings.Current.PadVolumes ? PadFx.Jets() : new System.Collections.Generic.List<PadFx.Source>();
        if (list.Length == 0 && fires.Count == 0 && vapor.Length == 0 && glowing.Length == 0 && spots.Length == 0 && puffs.Length == 0 && jets.Count == 0) return;
        try
        {
            int slot = NextSlot(frameIndex);
            if (slot < 0) return;

            var s = Settings.Current;
            Camera camera = viewport.GetCamera();
            var block = new GpuBlock
            {
                Header = new float4((float)(Universe.GetElapsedSeconds() % 10000.0), 0, s.WrapThickness, s.FxDiagnose ? -1f : s.StreakScale),
                C0 = C(s.GasColor, 1f),
                C1 = C(s.GasHotColor, 1f),
                C2 = C(s.TrailColor, s.Brightness * 24f),
                C3 = C(s.TrailColor2, s.Brightness * 10f),
                C4 = C(s.WrapColor, s.Brightness * 12f),
                C5 = C(s.GasOuterColor, 1f),
                Ribbon = new float4(GasAnchors, ReentryMap.Anchors, 0, s.Brightness * s.GasBrightness),
            };
            int n = 0;
            Span<GpuVehicle> vs = MemoryMarshal.CreateSpan(ref block.V0, MaxVehicles);
            // the closest vehicles to this view's camera (the buffer holds 8)
            var order = new (double d, PlasmaVehicle pv, double3 c)[list.Length];
            block.Flame = new float4((float)s.FireLength, (float)s.FireWidth, Math.Clamp(s.FireSegments, 2, 64), s.FireBrightness);
            for (int i = 0; i < list.Length; i++)
            {
                var pv0 = list[i];
                double3 c = camera.GetPositionEgo(pv0.Vehicle) + (pv0.CenterAsmb - pv0.Vehicle.CenterOfMassAsmb).Transform(pv0.Vehicle.Body2Cce);
                order[i] = (c.Length(), pv0, c);
            }
            Array.Sort(order, (a, b) => a.d.CompareTo(b.d));
            // the air of the closest vehicle's world decides the colours
            if (s.PlanetColors && order.Length > 0) Palette.Apply(ref block, order[0].pv.Parent);
            Span<byte> anchorBytes = _anchorMemory.AsSpan().Slice(slot * (int)AnchorStride.Value, (int)AnchorStride.Value);
            Span<float4> anchors = MemoryMarshal.Cast<byte, float4>(anchorBytes);
            int na = 0, gas = 0;
            foreach (var (_, pv, centerEgo) in order)
            {
                if (n >= MaxVehicles) break;
                if (gas < MaxGas && GasReady && pv.Map.Ready && FillGas(anchors, (GasAnchors + gas * ReentryMap.Anchors) * 2, camera, pv, s)) gas++;
                double3 flow = pv.FlowCce;
                vs[n++] = new GpuVehicle
                {
                    CenterRadius = new float4((float)centerEgo.X, (float)centerEgo.Y, (float)centerEgo.Z, (float)(pv.Radius * 1.3 + 5)),
                    FlowIntensity = new float4((float)flow.X, (float)flow.Y, (float)flow.Z, (float)pv.Intensity),
                    Shape = new float4((float)pv.Size, (float)(pv.Size * s.WakeLength * (1.2 + 2.8 * pv.Intensity)), (float)(1.5 + pv.Airspeed / 900.0), pv.Seed),
                };
            }
            // ground fire tongues, after the streaks in the anchor buffer
            int firstTongue = na;
            foreach (var src in fires)
            {
                double[] d = src.Data;
                for (int j = 0; j + 9 < d.Length; j += 10)
                {
                    double3 posCcf = new(d[j], d[j + 1], d[j + 2]);
                    double3 dirCcf = new(d[j + 3], d[j + 4], d[j + 5]);
                    double width = d[j + 6], intensity = d[j + 8];
                    double3 mouth = GroundFire.Ego(camera, src.Planet, posCcf);
                    double3 dir = double3.Normalize(GroundFire.Dir(src.Planet, dirCcf));
                    double3 up = double3.Normalize(GroundFire.Dir(src.Planet, double3.Normalize(posCcf)));
                    block.FlameUp = new float4((float)up.X, (float)up.Y, (float)up.Z, (float)d[j + 9]);
                    block.Flame.X = (float)d[j + 7];
                    double3 side = double3.Cross(dir, up);
                    side = side.Length() > 1e-6 ? double3.Normalize(side) : new double3(1, 0, 0);
                    for (int t = 0; t < GroundFire.TonguesPerJet && na < BaseAnchors - 2 * VolStride; t++)
                    {
                        // spread over the width of the mouth, a little scatter in height, a fixed random key
                        double u = (t + 0.5) / GroundFire.TonguesPerJet - 0.5;
                        float key = (float)((Math.Sin((t + 1) * 12.9898 + j * 78.233) * 43758.5453) % 1.0 + 1.0) % 1.0f;
                        double3 pe = mouth + side * (u * width * 0.9) + up * (key * 2.5);
                        anchors[na * 2] = new float4((float)pe.X, (float)pe.Y, (float)pe.Z, (float)intensity);
                        anchors[na * 2 + 1] = new float4((float)dir.X, (float)dir.Y, (float)dir.Z, key);
                        na++;
                    }
                }
            }
            int tongues = na - firstTongue;
            if ((na & 1) != 0) na++;
            int firstCone = na;
            // vapour: up to 4 vehicles (centre, flow, collar stations downstream of the centre, collar lengths)
            double3 sunEgo = default;
            try { if (Universe.WorldSun != null) sunEgo = double3.Normalize(camera.GetPositionEgo(Universe.WorldSun)); } catch { }
            block.VapSun = new float4((float)sunEgo.X, (float)sunEgo.Y, (float)sunEgo.Z, 0);
            Span<float4> vt = MemoryMarshal.CreateSpan(ref block.VV0, 16);
            int nv = 0, collarCount = 0, volumes = 0;
            foreach (var vv in vapor)
            {
                if (nv >= 4) break;
                Vehicle veh = vv.Vehicle;
                double3 vehEgo = camera.GetPositionEgo(veh);
                doubleQuat b2c = veh.Body2Cce;
                double3 com = veh.CenterOfMassAsmb;
                double3 flow = vv.FlowCce;
                double cover = vv.Length * 0.75 + 20;
                vt[nv * 4] = new float4((float)vehEgo.X, (float)vehEgo.Y, (float)vehEgo.Z, (float)cover);
                vt[nv * 4 + 1] = new float4((float)flow.X, (float)flow.Y, (float)flow.Z, (float)vv.Intensity);
                float4 st = default, ln = default;
                int nc = 0;
                foreach (var c in vv.Collars)
                {
                    if (nc >= 3) break;
                    double3 pe = vehEgo + (c.StationAsmb - com).Transform(b2c);
                    float zc = (float)double3.Dot(pe - vehEgo, -flow);
                    float len = (float)(c.Radius * 2 * s.VaporLength * (0.8 + 0.6 * vv.Intensity));
                    if (nc == 0) { st.X = zc; ln.X = len; } else if (nc == 1) { st.Y = zc; ln.Y = len; } else { st.Z = zc; ln.Z = len; }
                    nc++;
                }
                st.W = nc;
                ln.W = vv.Seed;
                vt[nv * 4 + 2] = st;
                vt[nv * 4 + 3] = ln;
                // the computed cloud (Vapor.Field): a header and the table, VolStride anchors per vehicle
                if (vv.Grid.Length == Vapor.FieldNX * Vapor.FieldNR && vv.GridHull.Length == Vapor.FieldNX && na + VolStride <= BaseAnchors)
                {
                    double3 tip = vehEgo + (vv.TipAsmb - com).Transform(b2c);
                    double3 down = (-vv.AxisAsmb).Transform(b2c);
                    double noseLen = vv.Collars.Count > 0 ? vv.Collars[0].NoseLen : 0;
                    anchors[na * 2] = new float4((float)tip.X, (float)tip.Y, (float)tip.Z, (float)vv.X0);
                    anchors[na * 2 + 1] = new float4((float)down.X, (float)down.Y, (float)down.Z, (float)vv.X1);
                    anchors[na * 2 + 2] = new float4((float)vv.FieldR, (float)vv.HullMax, (float)noseLen, vv.Seed);
                    anchors[na * 2 + 3] = new float4((float)vv.Airspeed, 0, 0, 0);
                    Span<float> data = MemoryMarshal.Cast<float4, float>(anchors.Slice(na * 2 + 4, (VolStride - 2) * 2));
                    vv.GridHull.CopyTo(data);
                    vv.Grid.CopyTo(data.Slice(Vapor.FieldNX));
                    na += VolStride;
                    volumes++;
                }
                collarCount += nc;
                nv++;
            }
            block.Vapor = new float4(s.VaporBrightness, s.VaporOpacity, nv, s.VaporThickness);
            block.VapSun.W = firstCone;   // the clouds' first anchor (VolStride each); the shader splits instances into depth slices
            int collars = collarCount;
            // the Raptors' glow and frost: the closest nozzles to this view, from anchor BaseAnchors on
            int nn = 0;
            float glowMax = 0, frostMax = 0;
            if (glowing.Length > 0)
            {
                var gorder = new (double d, EngineGlow.Nozzle nz, double3 exit, double3 up, Vehicle veh)[glowing.Length];
                for (int i = 0; i < glowing.Length; i++)
                {
                    var nz = glowing[i];
                    Vehicle veh = nz.Vehicle;
                    double3 ex = camera.GetPositionEgo(veh) + (nz.ExitAsmb - veh.CenterOfMassAsmb).Transform(veh.Body2Cce);
                    double3 up = double3.Normalize(nz.UpAsmb.Transform(veh.Body2Cce));
                    gorder[i] = (ex.Length(), nz, ex, up, veh);
                }
                Array.Sort(gorder, (a, b) => a.d.CompareTo(b.d));
                _nearestNozzle = gorder[0].d;
                foreach (var (d, nz, ex, up, veh) in gorder)
                {
                    if (nn >= MaxNozzles || d > 3000) break;
                    int at = (BaseAnchors + nn * 2) * 2;
                    anchors[at] = new float4((float)ex.X, (float)ex.Y, (float)ex.Z, (int)nz.Kind);
                    anchors[at + 1] = new float4((float)up.X, (float)up.Y, (float)up.Z, (float)nz.Heat);
                    anchors[at + 2] = new float4((float)nz.Frost, nz.Seed, 0, 0);
                    double3 sd = double3.Normalize(nz.SideAsmb.Transform(veh.Body2Cce));
                    anchors[at + 3] = new float4((float)sd.X, (float)sd.Y, (float)sd.Z, 0);
                    glowMax = Math.Max(glowMax, (float)nz.Heat);
                    frostMax = Math.Max(frostMax, (float)nz.Frost);
                    nn++;
                }
            }
            block.Glow = new float4(nn, BaseAnchors, s.EngineGlowBrightness, s.EngineFrostOpacity);
            if (nn > 0)
            {
                // every part model away from all the nozzles drawn is thrown out by one test per vertex (the tower, the pad, the hulls)
                double3 lo = default, hi = default;
                for (int i = 0; i < nn; i++)
                {
                    float4 e = anchors[(BaseAnchors + i * 2) * 2];
                    double3 p = new(e.X, e.Y, e.Z);
                    if (i == 0) { lo = p; hi = p; }
                    else { lo = new double3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z)); hi = new double3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z)); }
                }
                double3 c = (lo + hi) * 0.5;
                block.GlowSphere = new float4((float)c.X, (float)c.Y, (float)c.Z, (float)((hi - lo).Length() * 0.5 + 8.0));
            }
            if (main) LastNozzles = nn;
            // the hot-staging marks on boosters: the closest first, after the nozzles
            int ns = 0;
            float doseMax = 0, liveMax = 0;
            bool coldGas = false;
            if (spots.Length > 0)
            {
                var sorder = new (double d, HotStageScorch.Spot sp, double3 exit, double3 dir, double3 axis)[spots.Length];
                for (int i = 0; i < spots.Length; i++)
                {
                    var sp = spots[i];
                    Vehicle veh = sp.Vehicle;
                    double3 ex = camera.GetPositionEgo(veh) + (sp.ExitAsmb - veh.CenterOfMassAsmb).Transform(veh.Body2Cce);
                    double3 dir = double3.Normalize(sp.DirAsmb.Transform(veh.Body2Cce));
                    double3 ax = camera.GetPositionEgo(veh) + (sp.AxisAsmb - veh.CenterOfMassAsmb).Transform(veh.Body2Cce);
                    sorder[i] = (ex.Length(), sp, ex, dir, ax);
                }
                Array.Sort(sorder, (a, b) => a.d.CompareTo(b.d));
                double3 bu = double3.Normalize(sorder[0].sp.UpAsmb.Transform(sorder[0].sp.Vehicle.Body2Cce));
                block.BoosterUp = new float4((float)bu.X, (float)bu.Y, (float)bu.Z, (float)sorder[0].sp.ShipH);
                foreach (var (d, sp, ex, dir, ax) in sorder)
                {
                    // (a few metres of tinted steel: nothing to see from 3 km)
                    if (ns >= MaxSpots - 1 || d > 3000) break;       // (the last one is the phases' record)
                    int at = (BaseAnchors + 2 * MaxNozzles + ns * 2) * 2;
                    // (w: the kind, plus the seed in its fraction; then the side fixed to the booster and the live heat)
                    anchors[at] = new float4((float)ex.X, (float)ex.Y, (float)ex.Z, sp.Kind + sp.Seed * 0.49f);
                    // (w: the dose, with the steel's heat in steps of 1/255 above it)
                    anchors[at + 1] = new float4((float)dir.X, (float)dir.Y, (float)dir.Z, (float)(Math.Clamp(sp.Dose, 0, 1) + 2 * Math.Round(Math.Clamp(sp.Hot, 0, 1) * 255)));
                    double3 sside = double3.Normalize(sp.SideAsmb.Transform(sp.Vehicle.Body2Cce));
                    anchors[at + 2] = new float4((float)sside.X, (float)sside.Y, (float)sside.Z, (float)sp.Live);
                    anchors[at + 3] = new float4((float)ax.X, (float)ax.Y, (float)ax.Z, (float)sp.ApexH);
                    doseMax = Math.Max(doseMax, (float)sp.Dose);
                    liveMax = Math.Max(liveMax, (float)Math.Max(sp.Live, sp.Hot));
                    ns++;
                }
                // the hot staging's phases and the sunlight there (SplashShaders: sbase + 46)
                var first = sorder[0].sp;
                double sunUp = 1;
                try { sunUp = double3.Dot(double3.Normalize(first.Vehicle.GetPositionCce()), sunEgo); } catch { }
                double day = Math.Clamp((sunUp + 0.17) / 0.07, 0, 1);
                int rec = (BaseAnchors + 2 * MaxNozzles + 2 * (MaxSpots - 1)) * 2;
                anchors[rec] = new float4((float)sunEgo.X, (float)sunEgo.Y, (float)sunEgo.Z, (float)day);
                anchors[rec + 1] = first.Phase;
                coldGas = first.Phase.X > 0.01f || first.Phase.W >= 0;
            }
            block.Scorch = new float4(ns, BaseAnchors + 2 * MaxNozzles, s.ScorchOpacity, s.SplashBrightness);
            FillPad(ref block, anchors, camera, puffs, jets, s, split, out var pad);
            int npuff = pad.Puffs, njet = pad.Jets;
            if (n == 0 && tongues == 0 && collars == 0 && volumes == 0 && nn == 0 && ns == 0 && npuff == 0 && njet == 0) return;
            block.Header.Y = n;
            MemoryMarshal.Write(_memory.AsSpan().Slice(slot * (int)Stride.Value, Marshal.SizeOf<GpuBlock>()), in block);

            Span<ByteSize32> offsets = stackalloc ByteSize32[2];
            offsets[0] = new ByteSize32((uint)(slot * (int)Stride.Value));
            offsets[1] = new ByteSize32((uint)(slot * (int)AnchorStride.Value));
            bool halfSize = PadHalf.Ready && PadHalf.Use(viewport.OffscreenTarget);
            BeginPass(inCommandBuffer, viewport);
            try
            {
            // the Raptors: frost first (over the steel), then the glow's light on top
            long gt0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // (a few metres of hot metal: nothing to see from 2 km, and each pass sends the whole scene's part models again, ~1-2 ms)
            if (_nearestNozzle > 2000) nn = 0;
            // (a camera sends them again only for bells it shows: 4 pixels of them for the glow, 8 for the frost)
            double bell = main || nn == 0 ? 1000 : camera.GetObjectDiameterPixels(2.4, _nearestNozzle);
            if (bell < 4) nn = 0;
            // (tint first, on the bare steel; then the frost; the light last)
            for (int layer = 2; layer >= 0 && (nn > 0 || ns > 0); layer--)
            {
                // (heat 0.05 lights at 0.05^2.2 = 0.1 %: nothing to see, not worth a pass over the scene)
                bool engines = nn > 0 && layer != 2 && (layer == 0 ? glowMax > 0.05 && s.EngineGlowBrightness > 0 : frostMax > 0.01 && s.EngineFrostOpacity > 0 && bell > 8);
                bool marks = ns > 0 && s.ScorchOpacity > 0 && layer != 1 && (layer == 0 ? liveMax > 0.02 : doseMax > 0.01);
                if (!engines && !marks) continue;
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, GlowStatic[layer]);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                PartModel.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, GlowDynamic[layer]);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                PartModelDynamic.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
            }
            bool splash = HotStageVolume.Ready && ns > 0 && (liveMax > 0.02 || coldGas) && s.SplashBrightness > 0;
            bool halfPass = halfSize;
            // the hot-staging splash: burning gas over the booster's dome while the ship's jets hit it
            if (splash && !halfPass)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _splashPipe);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                inCommandBuffer.Draw(36, SplashShaders.Slices, 0, 0);
            }
            EngineGlow.DrawMaxMs = Math.Max(EngineGlow.DrawMaxMs, (System.Diagnostics.Stopwatch.GetTimestamp() - gt0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            // the ground fire: one instance per tongue (gl_InstanceIndex starts at firstTongue)
            if (tongues > 0 && block.Flame.W > 0)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _flamePipe);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                inCommandBuffer.Draw((int)block.Flame.Z * 6, tongues, 0, firstTongue);
            }
            // the pad: water first, then the steam over it (and over the fire), far to near
            if (njet > 0) DrawJets(inCommandBuffer, viewport, offsets, pad.FarJets, njet);
            bool half = npuff > 0 && halfSize;
            if (npuff > 0 && !half)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _puffPipe);
                BindGlobal(inCommandBuffer, viewport);
                BindTextures(inCommandBuffer);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                inCommandBuffer.Draw(36, npuff, 0, pad.FarPuffs);
            }
            int cones = volumes;
            double vapMax = 0;
            foreach (var vv in vapor) vapMax = Math.Max(vapMax, vv.Intensity);
            // the vapour: the part models again, a few translucent shells hugging the pieces - only while there is
            // real vapour (each shell redraws every part model in view: 8 shells cost ~45 -> 18 fps, 10-15 test)
            if (nv > 0 && s.VaporOpacity > 0 && vapMax > 0.05 && s.VaporShells && main)
            {
                for (int i = 0; i < VaporShells; i++)
                {
                    inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, VaporStatic[i]);
                    BindGlobal(inCommandBuffer, viewport);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                    PartModel.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
                    inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, VaporDynamic[i]);
                    BindGlobal(inCommandBuffer, viewport);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                    PartModelDynamic.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
                }
            }
            // the big cones, raymarched
            if (cones > 0 && s.VaporOpacity > 0 && vapMax > 0.01)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _conePipe);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                // ConeSlices instances per cone, far slice first (back to front over blending), each with the depth of
                // its near end: the scene in front of a slice hides it (drawn without a depth test, the fog covered the
                // nose and the flaps in front of it, user 10-24)
                inCommandBuffer.Draw(32 * (4 + 2) * 6, cones * ConeSlices, 0, 0);
            }
            }
            finally { inCommandBuffer.EndRendering(); }
            bool fire = HotStageVolume.Ready && ns > 0 && (liveMax > 0.02 || coldGas) && s.SplashBrightness > 0;
            if ((npuff > 0 || fire || gas > 0) && halfSize)
            {
                PadHalf.Begin(inCommandBuffer);
                if (fire)
                {
                    inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _splashHalfPipe);
                    BindGlobal(inCommandBuffer, viewport);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 9, new ReadOnlySpan<VkDescriptorSet>(ref PadHalf.Set), Span<ByteSize32>.Empty);
                    inCommandBuffer.Draw(36, 1, 0, 0);
                }
                if (gas > 0)
                {
                    inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _gasPipe);
                    BindGlobal(inCommandBuffer, viewport);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                    inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 9, new ReadOnlySpan<VkDescriptorSet>(ref PadHalf.Set), Span<ByteSize32>.Empty);
                    inCommandBuffer.Draw(36, gas, 0, 0);
                }
                if (npuff > 0) DrawHalfPuffs(inCommandBuffer, viewport, offsets, pad.FarPuffs, npuff);
                PadHalf.End(inCommandBuffer, fire);
            }
            if (!main) { _camDrawn++; return; }
            LastGas = gas;
            LastTongues = tongues;
            LastCollars = collars;
            DrawnFrames++;
            double now = Universe.GetElapsedSeconds();
            if (now - _logAt > 5 || now < _logAt)
            {
                _logAt = now;
                if (n > 0)
                {
                    var c0 = order[0].c;
                    Log.Info($"FX drawn: {n} vehicle(s) in view '{viewport.GetType().Name}', closest '{order[0].pv.Vehicle.Id}' at {order[0].d:0} m (centre {c0.X:0.0} {c0.Y:0.0} {c0.Z:0.0}), {DrawnFrames} frames so far, {gas} with gas");
                }
                if (tongues > 0) Log.Info($"FX ground fire: {tongues} tongues from {fires.Count} source(s)");
                if (collars > 0) Log.Info($"FX vapour: {collars} collar(s) on {vapor.Length} vehicle(s)");
            }
        }
        catch (Exception ex)
        {
            if (!main) { _camOff = true; Log.Error("effects failed in a live camera, no more of them there", ex); return; }
            _failed = true;
            Status = "draw failed: " + ex.Message;
            Log.Error("re-entry effect draw failed, turned off", ex);
        }
    }
}
