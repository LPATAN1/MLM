using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;
using KSA.Rendering.Particles;

namespace KittenIce;

/// <summary>The two emitters of one iced part (chunks, flakes) and the hull points they start from.</summary>
internal sealed class IceEmitters
{
    public ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle? Chunks, Flakes;
    public float2 ChunkSize, FlakeSize;
    public readonly List<float4x4?> Points = new();
    public double PointsAt = double.NegativeInfinity;
    public double PointsTopShare = -1;
    public readonly double[] PointsTops = new double[2];
    public bool Failed;

    public void Release()
    {
        foreach (var h in new[] { Chunks, Flakes })
        {
            try { h?.TryGet()?.ForceSpawningComplete(); } catch { }
        }
        Chunks = Flakes = null;
    }
}

/// <summary>
/// Ice coming off the hull as particles: KSA's own particle system, emitters with our spawn points on the frosted
/// bands. Each emitter is created once per part and given a spawn rate every frame from the ice that came off.
/// </summary>
internal static class IceParticles
{
    private const string ChunkId = "KittenIceChunk";
    private const string FlakeId = "KittenIceFlake";
    private static readonly Random Rng = new();

    public static void Update(IcePart ice, double dt, in IceEnv env)
    {
        var s = Settings.Current;
        var em = ice.Emitters;
        bool on = s.Enabled && !s.ShowBands && dt > 0 && env.Warp <= s.MaxParticleWarp && s.ParticleScale > 0;
        double chunkRate = on ? ice.ChunkArea / dt * s.ChunksPerM2 * s.ParticleScale : 0;
        double flakeRate = on ? ice.FlakeArea / dt * s.ChunksPerM2 * 8 * s.ParticleScale : 0;
        if (chunkRate < 0.05 && flakeRate < 0.05 && em.Chunks == null && em.Flakes == null) return;
        if (em.Failed) return;
        try
        {
            RefreshPoints(ice);
            if (em.Points.Count == 0) { SetRate(em.Chunks, 0); SetRate(em.Flakes, 0); return; }
            if (chunkRate >= 0.05) em.Chunks ??= Create(ChunkId, ice, ref em.ChunkSize);
            if (flakeRate >= 0.05) em.Flakes ??= Create(FlakeId, ice, ref em.FlakeSize);
            Apply(em.Chunks, ice, em, chunkRate, em.ChunkSize);
            Apply(em.Flakes, ice, em, flakeRate, em.FlakeSize);
        }
        catch (Exception ex)
        {
            em.Failed = true;
            Log.Error($"particles off for {ice.Part.Template.Id}", ex);
        }
    }

    private static void SetRate(ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle? h, float rate)
    {
        var e = h?.TryGet();
        if (e != null) e.SpawnRate = rate;
    }

    private static void Apply(ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle? h, IcePart ice, IceEmitters em, double rate, float2 baseSize)
    {
        var e = h?.TryGet();
        if (e == null) return;
        e.Context.Vehicle = ice.Vehicle;
        e.Context.Astronomical = ice.Vehicle;
        e.Context.PrecomputedSpawnTransforms = em.Points;
        e.SpawnRate = (float)Math.Min(rate, 400);
        e.ParticleInfo.Size = baseSize * Settings.Current.ParticleSize;
    }

    private static ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle? Create(string id, IcePart ice, ref float2 baseSize)
    {
        var ps = Program.Instance?.ParticleSystem;
        if (ps == null) return null;
        if (!ps.GetAndInitializeEmitters(id, out var handles) || handles == null || handles.Count == 0)
        {
            Log.Warn($"no free particle emitter for {id}");
            return null;
        }
        var h = handles[0];
        var e = h.TryGet();
        if (e == null) return null;
        e.Context.Astronomical = ice.Vehicle;
        e.Context.Vehicle = ice.Vehicle;
        e.Context.Part = ice.Part;
        e.Context.PrecomputedSpawnTransforms = ice.Emitters.Points;
        e.Origin = ice.Vehicle.BubbleOrigin;
        e.SpawnRate = 0;
        baseSize = e.ParticleInfo.Size;
        ice.Vehicle.AddEmitter(h);
        Log.Info($"{id} emitter on '{ice.Vehicle.Id}' {ice.Part.Template.Id}");
        return h;
    }

    /// <summary>
    /// Points on the outside of the frosted bands, in the vehicle's assembly frame with the wall normal in row 2 (what
    /// KSA's PrecomputedTransform / SurfaceNormal spawners read). Near the frost line when that is what is melting.
    /// </summary>
    private static void RefreshPoints(IcePart ice)
    {
        var em = ice.Emitters;
        double now = Universe.GetElapsedSeconds();
        bool moved = false;
        for (int i = 0; i < ice.Tanks.Length && i < 2; i++) moved |= Math.Abs(em.PointsTops[i] - ice.ShownTop[i]) > 0.3;
        if (!moved && Math.Abs(em.PointsTopShare - ice.TopShare) < 0.2 && now - em.PointsAt < 2 && now >= em.PointsAt) return;
        em.PointsAt = now;
        em.PointsTopShare = ice.TopShare;
        for (int i = 0; i < ice.Tanks.Length && i < 2; i++) em.PointsTops[i] = ice.ShownTop[i];
        em.Points.Clear();

        Part? body = ice.Body;
        if (body == null)
            foreach (Part sp in ice.Part.SubParts)
            {
                if (!sp.Modules.Get<PartModelDynamicModule>().IsEmpty) { body = sp; break; }
            }
        body ??= ice.Part;
        float4x4 m = float4x4.Pack(body.MatrixAsmb2VehicleAsmb);

        // bands and their lengths
        int n = ice.Tanks.Length;
        Span<double> lo = stackalloc double[2];
        Span<double> hi = stackalloc double[2];
        double total = 0;
        for (int i = 0; i < n && i < 2; i++)
        {
            lo[i] = ice.Tanks[i].Def.WallBottom;
            hi[i] = ice.ShownTop[i];
            total += Math.Max(hi[i] - lo[i], 0);
        }
        if (total <= 0.01) return;
        double r = ice.Def.HullRadius * 1.01;
        const int count = 256;
        for (int k = 0; k < count; k++)
        {
            double h;
            double pick = Rng.NextDouble() * total;
            int band = 0;
            for (int i = 0; i < n && i < 2; i++)
            {
                double len = Math.Max(hi[i] - lo[i], 0);
                if (pick <= len || i == n - 1) { band = i; break; }
                pick -= len;
            }
            double len2 = Math.Max(hi[band] - lo[band], 0);
            // melting: start from the last metre under the frost line
            if (Rng.NextDouble() < ice.TopShare) h = hi[band] - Rng.NextDouble() * Math.Min(1.0, len2);
            else h = lo[band] + Rng.NextDouble() * len2;
            // never from the heat-shield tiles: only the bare steel arc
            double tiles = Math.Clamp(ice.Def.TilesToDeg - ice.Def.TilesFromDeg, 0, 359);
            double ang = (ice.Def.TilesToDeg + Rng.NextDouble() * (360 - tiles)) * Math.PI / 180;
            double c = Math.Cos(ang), sn = Math.Sin(ang);
            float3 local = Axis(ice.Def.Axis, h, r * c, r * sn);
            float3 outward = Axis(ice.Def.Axis, h, (r + 1) * c, (r + 1) * sn);
            float3 p = local.Transform(m);
            float3 nrm = float3.Normalize(outward.Transform(m) - p);
            float4x4 t = float4x4.CreateTranslation(p);
            t.M21 = nrm.X;
            t.M22 = nrm.Y;
            t.M23 = nrm.Z;
            em.Points.Add(t);
        }
    }

    private static float3 Axis(int axis, double h, double a, double b) => axis switch
    {
        1 => new float3((float)a, (float)h, (float)b),
        2 => new float3((float)a, (float)b, (float)h),
        _ => new float3((float)h, (float)a, (float)b),
    };
}
