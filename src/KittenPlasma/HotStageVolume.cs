using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using RenderCore;

namespace KittenPlasma;

/// <summary>
/// The hot staging's simulated gas (tools/hotstage: sim.py, pack.py) as volume textures for SplashShaders: the cold gas and the fire, their
/// frames one after another in depth (two bytes a cell: density or heat, outward speed), and a small tiling noise with its smaller copies.
/// The file (hotstage.bin beside the mod's dll): 8 ints (mark, version, cells across, cells along, cold frames, fire frames, noise size, 0),
/// 10 floats (what the shader has as constants), then the three volumes deflated.
/// </summary>
internal static class HotStageVolume
{
    public static bool Ready { get; private set; }
    public static readonly VkImageView[] Views = new VkImageView[3];
    public static VkSampler Clamp, Repeat;
    private static readonly SimpleVkTexture?[] Tex = new SimpleVkTexture?[3];

    /// <summary>Once, with the effects' other resources. Without the file (or if it fails) three volumes of one empty cell: no hot staging gas.</summary>
    public static void Create(Renderer renderer)
    {
        DeviceEx device = renderer.Device;
        Clamp = device.CreateSampler(Presets.Sampler.SamplerLinearClamped, null);
        VkSamplerCreateInfo rep = Presets.Sampler.SamplerLinearClamped;
        rep.AddressModeU = rep.AddressModeV = rep.AddressModeW = VkSamplerAddressMode.Repeat;
        rep.MipmapMode = VkSamplerMipmapMode.Linear;
        rep.MinLod = 0f;
        rep.MaxLod = 16f;
        Repeat = device.CreateSampler(rep, null);
        try
        {
            string path = Path.Combine(Log.Folder, "hotstage.bin");
            byte[] file = File.ReadAllBytes(path);
            ReadOnlySpan<int> h = MemoryMarshal.Cast<byte, int>(file.AsSpan(0, 32));
            if (h[0] != 0x31485348 || h[1] != 1) throw new InvalidDataException("not a hot staging file of this version");
            int n = h[2], nz = h[3], cold = h[4], fire = h[5], fine = h[6], nzFire = h[7] > 0 ? h[7] : nz;      // (no volume deeper than 2048: every card's limit)
            var sizes = new (string name, int w, int d, int mips)[] { ("cold gas", n, nz * cold, 1), ("fire", n, nzFire * fire, 1), ("fine", fine, fine, 6) };
            using var z = new DeflateStream(new MemoryStream(file, 72, file.Length - 72), CompressionMode.Decompress);
            for (int i = 0; i < 3; i++)
            {
                var data = new byte[sizes[i].w * sizes[i].w * sizes[i].d * 2];
                z.ReadExactly(data);
                Make(renderer, i, "KittenPlasma hot staging " + sizes[i].name, sizes[i].w, sizes[i].d, sizes[i].mips, data);
            }
            Ready = true;
            Log.Info($"hot staging volumes: {n}x{n}x{nz}, {cold} frames of cold gas, {fire} of fire");
        }
        catch (Exception ex)
        {
            Log.Error("hot staging volumes not loaded (no gas at the hot staging)", ex);
            for (int i = 0; i < 3; i++) if (Tex[i] == null) Make(renderer, i, "KittenPlasma hot staging empty", 2, 2, 1, new byte[16]);
        }
    }

    private static void Make(Renderer renderer, int i, string name, int w, int d, int mips, byte[] data)
    {
        // (its smaller copies made here, averaged: the engine's own maker is written for flat pictures)
        using StagingPool staging = renderer.Allocator.CreateStagingPool(renderer.GraphicsAndCompute, 1);
        var tex = new SimpleVkTexture(name, renderer.Allocator, w, w, d, VkFormat.R8G8UNorm, mips);
        CommandBuffer cb = staging.NextCommandBuffer();
        cb.Begin(VkCommandBufferUsageFlags.OneTimeSubmitBit);
        if (mips <= 1) tex.UploadData(staging, cb, data, Array.Empty<int>());
        else
        {
            var all = new MemoryStream();
            var each = new int[mips];
            byte[] level = data;
            for (int m = 0, s = w; m < mips; m++, s /= 2)
            {
                all.Write(level);
                each[m] = level.Length;
                if (m + 1 < mips) level = Halve(level, s);
            }
            tex.UploadData(staging, cb, all.ToArray(), each);
        }
        cb.End();
        Tex[i] = tex;
        Views[i] = tex.VkImageView;
    }

    private static byte[] Halve(byte[] a, int n)
    {
        int h = n / 2;
        var r = new byte[h * h * h * 2];
        for (int z = 0; z < h; z++)
            for (int y = 0; y < h; y++)
                for (int x = 0; x < h; x++)
                    for (int c = 0; c < 2; c++)
                    {
                        int s = 4;
                        for (int k = 0; k < 8; k++) s += a[(((z * 2 + (k >> 2)) * n + y * 2 + ((k >> 1) & 1)) * n + x * 2 + (k & 1)) * 2 + c];
                        r[((z * h + y) * h + x) * 2 + c] = (byte)(s >> 3);
                    }
        return r;
    }
}
