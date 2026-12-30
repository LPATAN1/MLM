using System;
using System.IO;
using System.Text;
using Brutal;
using Brutal.Pointers.Extensions;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using KSA;
using KSA.Rendering;
using RenderCore;
using RenderCore.Shaders;

namespace KittenPlasma;

/// <summary>
/// The pad's steam at half the resolution, laid over the scene at full: with the camera inside the cloud dozens of raymarched puffs cover
/// the whole screen (34 fps, 12-23), and steam has no detail finer than two pixels. The scene's depth is copied down first (nearest and
/// farthest of each four pixels in a chequerboard, so thin beams keep both sides), the puffs are drawn against it, and each full pixel
/// takes the steam of those of its four neighbours that lie at its own depth: the rocket and the tower keep their sharp edges.
/// </summary>
internal static unsafe class PadHalf
{
    public static bool Ready { get; private set; }

    /// <summary>One view's images: the main one, and every live camera's (KittenCam) since 393.</summary>
    private sealed class Buf { public RenderTarget Target = null!; public VkDescriptorSet Set; public VkImageView SceneDepth; public long Used; }
    private const int MaxViews = 14;                    // (KSA's views)
    private static readonly System.Collections.Generic.Dictionary<RenderTarget, Buf> Bufs = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);
    private static readonly System.Collections.Generic.Stack<VkDescriptorSet> FreeSets = new();
    private static Buf _cur = null!;
    private static RenderTarget _scene = null!;
    private static RenderTarget? _target => _cur?.Target;
    private static DescriptorSetLayoutEx _setLayout;
    private static DescriptorPoolEx _pool;
    private static VkSampler _sampler;
    private static VkPipelineLayout _layout;
    private static VkPipeline _depthPipe, _overPipe;
    private static bool _made;

    public const string Vert = @"#version 460
void main() { gl_Position = vec4(gl_VertexIndex == 1 ? 3.0 : -1.0, gl_VertexIndex == 2 ? 3.0 : -1.0, 0.5, 1.0); }
";

    /// <summary>The scene's depth for a pixel of ours: nearest or farthest of the four under it, by turns.</summary>
    public const string Scene = @"
float padScene(ivec2 p, float scale)
{
    ivec2 m = textureSize(sceneDepth, 0) - 1, q = ivec2((vec2(p) + 0.5) / scale - 0.5);
    float a = texelFetch(sceneDepth, min(q, m), 0).r, b = texelFetch(sceneDepth, min(q + ivec2(1, 0), m), 0).r;
    float c = texelFetch(sceneDepth, min(q + ivec2(0, 1), m), 0).r, d = texelFetch(sceneDepth, min(q + 1, m), 0).r;
    return ((p.x + p.y) & 1) == 0 ? max(max(a, b), max(c, d)) : min(min(a, b), min(c, d));
}
";

    private const string Push = @"layout(push_constant) uniform PadPush { float scale; } push;
";

    public const string DepthFrag = @"#version 460
layout(set = 0, binding = 2) uniform sampler2D sceneDepth;
" + Push + Scene + @"
void main() { gl_FragDepth = padScene(ivec2(gl_FragCoord.xy), push.scale); }
";

    public const string OverFrag = @"#version 460
layout(set = 0, binding = 0) uniform sampler2D steam;
layout(set = 0, binding = 1) uniform sampler2D steamDepth;
layout(set = 0, binding = 2) uniform sampler2D sceneDepth;
layout(location = 0) out vec4 outColor;
" + Push + @"
void main()
{
    ivec2 lowDim = textureSize(steam, 0);
    vec2 at = gl_FragCoord.xy * abs(push.scale) - 0.5;
    ivec2 b = ivec2(floor(at));
    vec2 f = at - vec2(b);
    // (reversed depth: near / z, so the ratio of two depths is the ratio of the distances; the sky is 0)
    float mine = max(texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r, 1e-9);
    vec4 sum = vec4(0.0);
    float ws = 0.0;
    for (int i = 0; i < 4; i++)
    {
        ivec2 o = ivec2(i & 1, i >> 1), c = clamp(b + o, ivec2(0), lowDim - 1);
        float z = max(texelFetch(steamDepth, c, 0).r, 1e-9);
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        w *= 1.0 / (0.03 + max(z, mine) / min(z, mine) - 1.0);
        sum += texelFetch(steam, c, 0) * w;
        ws += w;
    }
    if (push.scale < 0.0)
    {
        // (the hot staging's gas: nine neighbours under a round bell, its looks are scattered pixel by pixel and this evens them out)
        sum = vec4(0.0); ws = 0.0;
        ivec2 n = ivec2(floor(at + 0.5));
        for (int i = 0; i < 9; i++)
        {
            ivec2 o = ivec2(i % 3, i / 3) - 1, c = clamp(n + o, ivec2(0), lowDim - 1);
            vec2 d = vec2(n + o) - at;
            float z = max(texelFetch(steamDepth, c, 0).r, 1e-9);
            float w = exp(-dot(d, d) * 1.15) / (0.03 + max(z, mine) / min(z, mine) - 1.0);
            sum += texelFetch(steam, c, 0) * w;
            ws += w;
        }
    }
    outColor = sum / max(ws, 1e-12);
    if (outColor.a < 0.002) discard;
}
";

    /// <summary>Our images as a descriptor set: set 9 of the effects' layout too (the puffs read the scene's depth).</summary>
    public static VkDescriptorSetLayout SetLayout => _setLayout;
    public static ref VkDescriptorSet Set => ref _cur.Set;
    public static RenderTarget Target => _target!;

    /// <summary>Steam pixels per screen pixel: a half, less while the game runs slowly (the camera inside the cloud).</summary>
    public static float Scale => _scale;
    private static float _scale = 0.5f;

    /// <summary>Once a frame. Held while the hot staging burns: its grain changed with every step of the quality, twice a second (12-23).</summary>
    public static void Settle()
    {
        DropOld();
        if (!HotStageScorch.Active) _scale = 0.5f * (float)(0.64 + 0.36 * Math.Clamp((PadFx.Quality - 0.4) / 0.6, 0, 1));
    }

    /// <summary>Before the effects' pipeline layout.</summary>
    public static void Create()
    {
        if (_made) return;
        Renderer renderer = Program.GetRenderer();
        DeviceEx device = renderer.Device;
        var counts = new KSA.Rendering.Utils.BindingCounts { ImageSamplers = 3 };
        DescriptorPoolEx.CreateInfo pi = new DescriptorPoolEx.CreateInfo { MaxSets = MaxViews };
        Span<VkDescriptorPoolSize> ps = stackalloc VkDescriptorPoolSize[1];
        ps[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 3 * MaxViews };
        pi.PoolSizes = ps;
        _setLayout = KSA.Rendering.Utils.BuildDescriptorSetLayout(renderer, "KittenPlasma.PadHalf", counts, VkShaderStageFlags.FragmentBit);
        _pool = device.CreateDescriptorPool(pi, null);
        for (int i = 0; i < MaxViews; i++) FreeSets.Push(device.AllocateDescriptorSet(_pool, _setLayout));
        _sampler = device.CreateSampler(Presets.Sampler.SamplerPointClamped, null);
        Span<VkDescriptorSetLayout> sets = stackalloc VkDescriptorSetLayout[1];
        sets[0] = _setLayout;
        VkPushConstantRange pc = new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Offset = ByteSize.Zero, Size = ByteSize.Of<float>() };
        _layout = device.CreatePipelineLayout(sets, new ReadOnlySpan<VkPushConstantRange>(ref pc), null);
        _made = true;
        Use(Program.OffscreenTarget);
    }

    /// <summary>With the other pipelines (the scene's target exists). The target the puffs' own pipeline must be made for.</summary>
    public static RenderTarget Build()
    {
        Renderer renderer = Program.GetRenderer();
        DeviceEx device = renderer.Device;
        Use(Program.OffscreenTarget);
        Fit();
        VkShaderModule vs = Compile(device, "PadHalf.vert", Vert, out var vStage);
        VkShaderModule ds = Compile(device, "PadHalfDepth.frag", DepthFrag, out var dStage);
        VkShaderModule os = Compile(device, "PadHalfOver.frag", OverFrag, out var oStage);
        try
        {
            _depthPipe = Pipeline(renderer, device, vs, vStage, ds, dStage, _target!, true);
            _overPipe = Pipeline(renderer, device, vs, vStage, os, oStage, Program.OffscreenTarget, false);
        }
        finally
        {
            device.DestroyShaderModule(vs, null);
            device.DestroyShaderModule(ds, null);
            device.DestroyShaderModule(os, null);
        }
        Ready = true;
        return _target!;
    }

    public static void DestroyPipelines()
    {
        if (!Ready) return;
        Ready = false;
        DeviceEx device = Program.GetRenderer().Device;
        device.DestroyPipeline(_depthPipe, null);
        device.DestroyPipeline(_overPipe, null);
        _depthPipe = _overPipe = default;
    }

    private static VkExtent2D Half(VkExtent2D e) => new(Math.Max((e.Width + 1) / 2, 1), Math.Max((e.Height + 1) / 2, 1));

    /// <summary>The next Begin and End are for this view's picture. False: no room for one more.</summary>
    public static bool Use(RenderTarget scene)
    {
        if (!Bufs.TryGetValue(scene, out Buf? b))
        {
            if (FreeSets.Count == 0) return false;
            Renderer renderer = Program.GetRenderer();
            b = new Buf { Target = new RenderTarget(renderer, "KittenPlasma Pad Steam", Half(scene.Extent), VkFormat.R16G16B16A16SFloat, renderer.DepthFormat), Set = FreeSets.Pop() };
            Bufs[scene] = b;
        }
        b.Used = Environment.TickCount64;
        _cur = b;
        _scene = scene;
        return true;
    }

    /// <summary>The images of a camera that is gone, 30 s later. Never the main view's.</summary>
    private static void DropOld()
    {
        if (Bufs.Count < 2) return;
        long now = Environment.TickCount64;
        System.Collections.Generic.List<RenderTarget>? old = null;
        foreach (var (k, b) in Bufs) if (now - b.Used > 30000 && !ReferenceEquals(k, Program.OffscreenTarget)) (old ??= new()).Add(k);
        if (old == null) return;
        Program.GetRenderer().Device.WaitIdle();
        foreach (RenderTarget k in old) { FreeSets.Push(Bufs[k].Set); Bufs[k].Target.Dispose(); Bufs.Remove(k); }
        Use(Program.OffscreenTarget);
    }

    /// <summary>The window or the scene's images changed: ours follow (nothing may be in flight then).</summary>
    private static void Fit()
    {
        var scene = _scene;
        VkExtent2D want = Half(scene.Extent), have = _target!.Extent;
        VkImageView depth = scene.DepthImage!.ImageView;
        if (want.Width == have.Width && want.Height == have.Height && depth.Equals(_cur.SceneDepth)) return;
        Renderer renderer = Program.GetRenderer();
        renderer.Device.WaitIdle();
        if (want.Width != have.Width || want.Height != have.Height) _target!.Rebuild(want.Width, want.Height);
        _cur.SceneDepth = depth;
        Span<VkDescriptorImageInfo> im = stackalloc VkDescriptorImageInfo[3];
        im[0] = new VkDescriptorImageInfo { ImageView = _target!.ColorImage!.ImageView, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal, Sampler = _sampler };
        im[1] = new VkDescriptorImageInfo { ImageView = _target.DepthImage!.ImageView, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal, Sampler = _sampler };
        im[2] = new VkDescriptorImageInfo { ImageView = depth, ImageLayout = VkImageLayout.DepthStencilReadOnlyOptimal, Sampler = _sampler };
        KSA.Rendering.Utils.WriteDescriptorSets(_cur.Set, default, im, default, default, default, renderer);
        Log.Info($"pad steam at half resolution: {want.Width}x{want.Height}");
    }

    /// <summary>Opens the half-size pass with the scene's depth in it; the puffs are drawn next, then <see cref="End"/>.</summary>
    public static void Begin(CommandBuffer cb)
    {
        Fit();
        var scene = _scene;
        cb.PipelineBarrier2(scene.DepthImage!, ImageBarrierInfo.Presets.DepthSampledReadF);
        _target!.BeginRendering(cb, new VkClearValue { Color = new VkClearColorValue { Float32 = new Brutal.Numerics.float4(0, 0, 0, 0) } },
            new VkClearValue { DepthStencil = new VkClearDepthStencilValue { Depth = 0f } });
        View(cb, _scale);
        cb.BindPipeline(VkPipelineBindPoint.Graphics, _depthPipe);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, new ReadOnlySpan<VkDescriptorSet>(ref _cur.Set), Span<ByteSize32>.Empty);
        cb.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new ReadOnlySpan<float>(ref _scale));
        cb.Draw(3, 1, 0, 0);
    }

    /// <summary>Closes it and lays the steam over the scene.</summary>
    public static void End(CommandBuffer cb, bool smooth = false)
    {
        float over = smooth ? -_scale : _scale;
        _target!.EndRendering(cb);
        var scene = _scene;
        cb.PipelineBarrier2(scene.ColorAttachment!, ImageBarrierInfo.Presets.ColorAttachmentReadWrite, 0, true);
        VkRenderingAttachmentInfo color = new VkRenderingAttachmentInfo
        {
            ImageView = scene.ColorAttachment!.ImageView,
            ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            ResolveMode = VkResolveModeFlags.None,
            LoadOp = VkAttachmentLoadOp.Load,
            StoreOp = VkAttachmentStoreOp.Store
        };
        VkRenderingInfo info = new VkRenderingInfo { RenderArea = new VkRect2D(scene.Extent), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &color };
        cb.BeginRendering(in info);
        View(cb, 1f);
        cb.BindPipeline(VkPipelineBindPoint.Graphics, _overPipe);
        cb.BindDescriptorSets(VkPipelineBindPoint.Graphics, _layout, 0, new ReadOnlySpan<VkDescriptorSet>(ref _cur.Set), Span<ByteSize32>.Empty);
        cb.PushConstants(_layout, VkShaderStageFlags.FragmentBit, ByteSize.Zero, new ReadOnlySpan<float>(ref over));
        cb.Draw(3, 1, 0, 0);
        cb.EndRendering();
        cb.PipelineBarrier2(scene.DepthImage!, ImageBarrierInfo.Presets.DepthStencilAttachmentReadWrite);
    }

    private static void View(CommandBuffer cb, float scale)
    {
        var size = Program.RenderedViewport.Size;
        VkViewport v = new VkViewport { X = 0, Y = 0, Width = size.X * scale, Height = size.Y * scale, MinDepth = 0f, MaxDepth = 1f };
        cb.SetViewport(0, new ReadOnlySpan<VkViewport>(ref v));
        VkRect2D r = new VkRect2D { Offset = new VkOffset2D(0, 0), Extent = scale < 1 ? Half(new VkExtent2D(size.X, size.Y)) : new VkExtent2D(size.X, size.Y) };
        cb.SetScissor(0, new ReadOnlySpan<VkRect2D>(ref r));
    }

    private static VkShaderModule Compile(DeviceEx device, string name, string code, out VkShaderStageFlags stage)
    {
        string path = Path.Combine(Log.Folder, "Shaders", name);
        File.WriteAllText(path, code, new UTF8Encoding(false));
        return ShaderModuleUtils.FromFile(device, path, out stage, ShaderCompilerResolve.GetCompileOptionsWithIncludeCallback());
    }

    private static VkPipeline Pipeline(Renderer renderer, DeviceEx device, VkShaderModule vs, VkShaderStageFlags vStage, VkShaderModule fs, VkShaderStageFlags fStage,
        RenderTarget target, bool depth)
    {
        Span<VkPipelineShaderStageCreateInfo> stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        stages[0] = new VkPipelineShaderStageCreateInfo { Name = "main"u8.AsPointer(), Module = vs, Stage = vStage };
        stages[1] = new VkPipelineShaderStageCreateInfo { Name = "main"u8.AsPointer(), Module = fs, Stage = fStage };
        VkPipelineInputAssemblyStateCreateInfo ia = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
        VkPipelineRasterizationStateCreateInfo rs = new VkPipelineRasterizationStateCreateInfo
        {
            CullMode = VkCullModeFlags.None, FrontFace = VkFrontFace.CounterClockwise, PolygonMode = VkPolygonMode.Fill, LineWidth = 1f
        };
        VkPipelineColorBlendAttachmentState att = new VkPipelineColorBlendAttachmentState
        {
            BlendEnable = true,
            SrcColorBlendFactor = VkBlendFactor.One, DstColorBlendFactor = VkBlendFactor.OneMinusSrcAlpha, ColorBlendOp = VkBlendOp.Add,
            SrcAlphaBlendFactor = VkBlendFactor.Zero, DstAlphaBlendFactor = VkBlendFactor.One, AlphaBlendOp = VkBlendOp.Add,
            ColorWriteMask = depth ? default : VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit
        };
        VkPipelineColorBlendStateCreateInfo blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &att };
        VkPipelineDepthStencilStateCreateInfo dss = new VkPipelineDepthStencilStateCreateInfo
        {
            DepthTestEnable = depth, DepthWriteEnable = depth, DepthCompareOp = VkCompareOp.Always
        };
        VkGraphicsPipelineCreateInfo info = new VkGraphicsPipelineCreateInfo
        {
            Layout = _layout, StageCount = 2, Stages = stages.AsPointer(), DynamicState = renderer.DynamicStateInfo, ViewportState = renderer.ViewportState,
            VertexInputState = new VertexInput(0, 0), InputAssemblyState = &ia, RasterizationState = &rs, DepthStencilState = &dss, ColorBlendState = &blend
        };
        target.SetupGraphicsPipeline(ref info);
        if (depth) return device.CreateGraphicsPipeline(default, info, null);
        // the scene's colour alone: its depth is being read
        VkFormat format = target.ColorFormat;
        VkPipelineRenderingCreateInfo ri = new VkPipelineRenderingCreateInfo { ColorAttachmentCount = 1, ColorAttachmentFormats = &format };
        info.Next = &ri;
        return device.CreateGraphicsPipeline(default, info, null);
    }
}
