using System;
using System.IO;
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
    private const int SlotsPerFrame = 8;
    private const int MaxVehicles = 8;
    private static readonly ByteSize32 Stride = new(1024u);   // FxBlock is 544 bytes since the ground fire
    /// <summary>Streak anchors and vapour clouds per slot (32 bytes each): 32 KB, aligned for any storage offset rule.</summary>
    private const int MaxAnchors = 1024;
    /// <summary>Anchors per vapour cloud: 2 of header, then the hull per column and the extinction table
    /// (FxShaders.VaporConeVert VOL_STRIDE).</summary>
    private const int VolStride = 2 + (Vapor.FieldNX + Vapor.FieldNX * Vapor.FieldNR) / 8;
    private static readonly ByteSize32 AnchorStride = new((uint)(MaxAnchors * 32));

    private static DescriptorSetLayoutEx _setLayout;
    private static DescriptorPoolEx _pool;
    private static VkDescriptorSet _set;
    private static BufferEx _buffer;
    private static MappedMemory _memory;
    private static BufferEx _anchorBuffer;
    private static MappedMemory _anchorMemory;
    private static VkPipeline _ribbonPipe, _flamePipe;
    private const int VaporShells = 3;
    private static VkPipeline _conePipe;
    private const int ConeSlices = 4;   // FxShaders.VaporConeVert CONE_SLICES
    private static readonly VkPipeline[] VaporStatic = new VkPipeline[VaporShells];
    private static readonly VkPipeline[] VaporDynamic = new VkPipeline[VaporShells];
    private static VkPipelineLayout _layout;
    private static readonly VkPipeline[] StaticPipes = new VkPipeline[Layers];
    private static readonly VkPipeline[] DynamicPipes = new VkPipeline[Layers];
    private static bool _ready, _failed, _layoutMade, _pipesMade;
    private static int _frames;
    private static int _lastFrameIndex = -1, _slot;
    public static string Status = "not built";
    public static int DrawnFrames, LastStreaks, LastTongues, LastCollars;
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
        Span<VkDescriptorSetLayoutBinding> b = stackalloc VkDescriptorSetLayoutBinding[2];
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
        li.Bindings = b;
        _setLayout = device.CreateDescriptorSetLayout(li, null);

        DescriptorPoolEx.CreateInfo pi = new DescriptorPoolEx.CreateInfo { MaxSets = 1 };
        Span<VkDescriptorPoolSize> ps = stackalloc VkDescriptorPoolSize[2];
        ps[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBufferDynamic, DescriptorCount = 1 };
        ps[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBufferDynamic, DescriptorCount = 1 };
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
        Span<VkWriteDescriptorSet> w = stackalloc VkWriteDescriptorSet[2];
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
        Span<VkDescriptorSetLayout> sets = stackalloc VkDescriptorSetLayout[9];
        sets[0] = GlobalShaderBindings.DescriptorSetLayout;
        sets[1] = Program.Instance.TextureSystem.Layout;
        sets[2] = PartModelRenderer.ColorData.PerDrawDataDescriptorSetLayout;
        sets[3] = PartModelRenderer.ColorData.PerInstanceDataDescriptorSetLayout;
        sets[4] = PartSelectedRenderer.SelectedTextureDescriptorSetLayout;
        sets[5] = Program.GetCSMSystem().DescriptorSetLayout;
        sets[6] = Program.LightSystem.DescriptorSetLayout;
        sets[7] = AmbientOcclusionRenderer.DescriptorSetLayout;
        sets[8] = _setLayout;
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
            _ => vertex ? FxShaders.Vert : FxShaders.Frag,
        });
        return sb.ToString();
    }

    private static VkShaderModule Compile(DeviceEx device, bool vertex, out VkShaderStageFlags stage, int kind = 0)
    {
        Directory.CreateDirectory(ShaderDir);
        string path = Path.Combine(ShaderDir, (kind switch { 1 => "ReentryStreak", 2 => "GroundFire", 3 => "VaporShell", 4 => "VaporCone", _ => "ReentryFx" }) + (vertex ? ".vert" : ".frag"));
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
        _pipesMade = true;
        _ready = true;
        Status = "re-entry effect ready";
        Log.Info(Status);
    }

    private static VkPipeline CreatePipeline(Renderer renderer, DeviceEx device, VkShaderModule vs, VkShaderStageFlags vStage,
        VkShaderModule fs, VkShaderStageFlags fStage, int layer, bool ribbon = false, bool alpha = false, bool noDepth = false)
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
            SrcColorBlendFactor = VkBlendFactor.One,
            DstColorBlendFactor = alpha ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.One,
            ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.Zero,
            DstAlphaBlendFactor = VkBlendFactor.One,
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
        Program.OffscreenTarget.SetupGraphicsPipeline(ref info);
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
        if (_pipesMade) { device.DestroyPipeline(_ribbonPipe, null); device.DestroyPipeline(_flamePipe, null); device.DestroyPipeline(_conePipe, null); }
        _conePipe = default;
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
    }

    private static float4 C(float[] rgb, float scale) => rgb.Length >= 3 ? new float4(rgb[0] * scale, rgb[1] * scale, rgb[2] * scale, 0) : new float4(scale, 0, 0, 0);

    private static void WritePostfix(CommandBuffer commandBuffer, IViewport viewport, int frameIndex) => Draw(commandBuffer, viewport, frameIndex);

    /// <summary>
    /// Our own pass over the scene's colour WITH its depth. KSA 6067 ends its pass after each particle renderer, and the
    /// last one (the smoke's composite) has no depth attached: the pad's fire came out in front of the ship, the arms
    /// and the mount (user 12-17).
    /// </summary>
    private static void BeginPass(CommandBuffer cb)
    {
        var target = Program.OffscreenTarget;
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
            RenderArea = new VkRect2D(Program.GetRenderer().Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            ColorAttachments = &color,
            DepthAttachment = &depth
        };
        cb.BeginRendering(in info);
        Program.SetViewport(cb);
    }

    private static void Draw(CommandBuffer inCommandBuffer, IViewport viewport, int frameIndex)
    {
        if (!_ready || _failed) return;
        var list = Plasma.Render;
        var fires = GroundFire.Snapshot();
        var vapor = Vapor.Render;
        if (list.Length == 0 && fires.Count == 0 && vapor.Length == 0) return;
        try
        {
            if (frameIndex != _lastFrameIndex) { _lastFrameIndex = frameIndex; _slot = 0; }
            if (_slot >= SlotsPerFrame) return;
            int slot = (frameIndex % _frames) * SlotsPerFrame + _slot++;

            var s = Settings.Current;
            Camera camera = viewport.GetCamera();
            var block = new GpuBlock
            {
                Header = new float4((float)(Universe.GetElapsedSeconds() % 10000.0), 0, s.WrapThickness, s.FxDiagnose ? -1f : s.StreakScale),
                C0 = C(s.GlowColor, s.Brightness * 10f),
                C1 = C(s.HotGlowColor, s.Brightness * 20f),
                C2 = C(s.TrailColor, s.Brightness * 24f),
                C3 = C(s.TrailColor2, s.Brightness * 10f),
                C4 = C(s.WrapColor, s.Brightness * 12f),
                C5 = C(s.TailColor, s.Brightness * 6f),
                Ribbon = new float4(s.StreakLength, s.StreakWidth, Math.Clamp(s.StreakSegments, 2, 64), s.Brightness * s.StreakBrightness * 0.12f),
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
            if (s.PlanetColors && order.Length > 0) Palette.Apply(ref block, order[0].pv.Parent, s.Brightness);
            Span<byte> anchorBytes = _anchorMemory.AsSpan().Slice(slot * (int)AnchorStride.Value, (int)AnchorStride.Value);
            Span<float4> anchors = MemoryMarshal.Cast<byte, float4>(anchorBytes);
            int na = 0;
            foreach (var (_, pv, centerEgo) in order)
            {
                if (n >= MaxVehicles) break;
                // streak anchors, camera relative in KSA's world axes, like the centre
                Vehicle veh = pv.Vehicle;
                double3 vehEgo = camera.GetPositionEgo(veh);
                doubleQuat b2c = veh.Body2Cce;
                double3 com = veh.CenterOfMassAsmb;
                foreach (var (ap, an, key) in pv.Anchors)
                {
                    if (na >= MaxAnchors - 2 * VolStride) break;   // (room left for two vapour clouds)
                    double3 pe = vehEgo + (ap - com).Transform(b2c);
                    double3 ne = an.Transform(b2c);
                    anchors[na * 2] = new float4((float)pe.X, (float)pe.Y, (float)pe.Z, n);
                    anchors[na * 2 + 1] = new float4((float)ne.X, (float)ne.Y, (float)ne.Z, key);
                    na++;
                }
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
                    for (int t = 0; t < GroundFire.TonguesPerJet && na < MaxAnchors - 2 * VolStride; t++)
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
                if (vv.Grid.Length == Vapor.FieldNX * Vapor.FieldNR && vv.GridHull.Length == Vapor.FieldNX && na + VolStride <= MaxAnchors)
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
            if (n == 0 && tongues == 0 && collars == 0 && volumes == 0) return;
            block.Header.Y = n;
            MemoryMarshal.Write(_memory.AsSpan().Slice(slot * (int)Stride.Value, Marshal.SizeOf<GpuBlock>()), in block);

            Span<ByteSize32> offsets = stackalloc ByteSize32[2];
            offsets[0] = new ByteSize32((uint)(slot * (int)Stride.Value));
            offsets[1] = new ByteSize32((uint)(slot * (int)AnchorStride.Value));
            BeginPass(inCommandBuffer);
            try
            {
            for (int layer = 0; layer < Layers && n > 0; layer++)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, StaticPipes[layer]);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                PartModel.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, DynamicPipes[layer]);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                PartModelDynamic.Shared.WriteCommandsColor(inCommandBuffer, viewport, frameIndex);
            }
            // the flow streaks: one instance per anchor, quads made in the vertex shader
            if (firstTongue > 0 && block.Ribbon.W > 0)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _ribbonPipe);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                inCommandBuffer.Draw((int)block.Ribbon.Z * 6, firstTongue, 0, 0);
            }
            // the ground fire: one instance per tongue (gl_InstanceIndex starts at firstTongue)
            if (tongues > 0 && block.Flame.W > 0)
            {
                inCommandBuffer.BindPipeline(VkPipelineBindPoint.Graphics, _flamePipe);
                BindGlobal(inCommandBuffer, viewport);
                inCommandBuffer.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 8, new ReadOnlySpan<VkDescriptorSet>(ref _set), offsets);
                inCommandBuffer.Draw((int)block.Flame.Z * 6, tongues, 0, firstTongue);
            }
            int cones = volumes;
            double vapMax = 0;
            foreach (var vv in vapor) vapMax = Math.Max(vapMax, vv.Intensity);
            // the vapour: the part models again, a few translucent shells hugging the pieces - only while there is
            // real vapour (each shell redraws every part model in view: 8 shells cost ~45 -> 18 fps, 10-15 test)
            if (nv > 0 && s.VaporOpacity > 0 && vapMax > 0.05 && s.VaporShells)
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
            LastStreaks = firstTongue;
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
                    Log.Info($"FX drawn: {n} vehicle(s) in view '{viewport.GetType().Name}', closest '{order[0].pv.Vehicle.Id}' at {order[0].d:0} m (centre {c0.X:0.0} {c0.Y:0.0} {c0.Z:0.0}), {DrawnFrames} frames so far, {firstTongue} streaks");
                }
                if (tongues > 0) Log.Info($"FX ground fire: {tongues} tongues from {fires.Count} source(s)");
                if (collars > 0) Log.Info($"FX vapour: {collars} collar(s) on {vapor.Length} vehicle(s)");
            }
        }
        catch (Exception ex)
        {
            _failed = true;
            Status = "draw failed: " + ex.Message;
            Log.Error("re-entry effect draw failed, turned off", ex);
        }
    }
}
