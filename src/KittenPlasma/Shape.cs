using System;
using System.Collections.Generic;
using Brutal.Numerics;
using Brutal.Render.Mesh;
using KSA;
using RenderCore;

namespace KittenPlasma;

/// <summary>A point on a part's real surface, in its own frame, with its outward normal and the area it stands for.</summary>
internal struct SurfaceSample
{
    public Part Owner;
    public float3 Local, LocalNormal;
    public float Area;
    /// <summary>Fixed random key: picks the same points frame after frame (no flicker when choosing).</summary>
    public float Key;
}

/// <summary>
/// The shape of a vehicle for the plasma: points spread over every part's surface by area, from the same meshes KSA uses
/// to pick and size parts (MeshView). Any part of any mod works; nothing Starship-specific.
/// </summary>
internal sealed class VehicleShape
{
    public readonly List<SurfaceSample> Samples = new();
    public int PartCount = -1;
    public float TotalArea;
    public int Triangles;
    private static int Views, NoIndex, NoVerts;

    private static readonly Random Rng = new(1234);

    /// <summary>Samples spread over the surface, about one per <paramref name="perM2"/> square metres, at most
    /// <paramref name="max"/>; sorted by key.</summary>
    public void Build(Vehicle v, int max)
    {
        Samples.Clear();
        TotalArea = 0;
        var tris = new List<(Part owner, float3 a, float3 b, float3 c, float area)>();
        Views = 0; NoIndex = 0; NoVerts = 0;
        // the meshes sit on the subparts (the tree lists full parts only)
        foreach (Part p in v.Parts.Parts)
        {
            AddMeshes(p, tris);
            foreach (Part sp in p.SubParts) AddMeshes(sp, tris);
        }
        PartCount = v.Parts.Count;
        Triangles = tris.Count;
        Log.Info($"shape of '{v.Id}': {v.Parts.Count} parts, {Views} mesh views, {NoIndex} without indices, {NoVerts} without vertices, {tris.Count} triangles");
        if (tris.Count == 0) return;
        // cumulative areas in each owner's frame
        var cum = new double[tris.Count];
        double total = 0;
        for (int i = 0; i < tris.Count; i++) { total += tris[i].area; cum[i] = total; }
        TotalArea = (float)total;
        int n = Math.Min(max, Math.Max(64, tris.Count * 2));
        float per = (float)(total / n);
        for (int k = 0; k < n; k++)
        {
            double pick = Rng.NextDouble() * total;
            int lo = 0, hi = cum.Length - 1;
            while (lo < hi) { int mid = (lo + hi) / 2; if (cum[mid] < pick) lo = mid + 1; else hi = mid; }
            var t = tris[lo];
            float r1 = (float)Math.Sqrt(Rng.NextDouble()), r2 = (float)Rng.NextDouble();
            float3 pos = t.a * (1 - r1) + t.b * (r1 * (1 - r2)) + t.c * (r1 * r2);
            float3 nrm = float3.Cross(t.b - t.a, t.c - t.a);
            float len = nrm.Length();
            if (len < 1e-9f) continue;
            Samples.Add(new SurfaceSample { Owner = t.owner, Local = pos, LocalNormal = nrm / len, Area = per, Key = (float)Rng.NextDouble() });
        }
        Samples.Sort((x, y) => x.Key.CompareTo(y.Key));
    }

    /// <summary>Landing legs folded into the engine bay: no wall to the air. With them the gas was drawn over a tail the ship has not (user 01-01-2027).</summary>
    internal static bool Folded(Part p) => p.Template?.Id == "KJ_MARS_LandingLegs";

    internal static void AddMeshes(Part p, List<(Part, float3, float3, float3, float)> tris)
    {
        try
        {
            Span<MeshViewModule> views = p.Modules.Get<MeshViewModule>();
            if (views.IsEmpty) return;
            Views++;
            MeshAsset mesh = views[0].MeshView.HostMesh;
            var ib = mesh.IndexBuffer;
            if (ib == null) { NoIndex++; return; }
            Span<int> idx = ib.ToSpan<int>();
            Span<float3> vtx = mesh.GetVertexSpan<float3>(MeshAttribute.Position);
            if (idx.Length < 3) { NoIndex++; return; }
            if (vtx.IsEmpty) { NoVerts++; return; }
            for (int j = 0; j + 2 < idx.Length; j += 3)
            {
                int i0 = idx[j], i1 = idx[j + 1], i2 = idx[j + 2];
                if ((uint)i0 >= (uint)vtx.Length || (uint)i1 >= (uint)vtx.Length || (uint)i2 >= (uint)vtx.Length) continue;
                float3 a = vtx[i0], b = vtx[i1], c = vtx[i2];
                float area = float3.Cross(b - a, c - a).Length() * 0.5f;
                if (area > 1e-6f) tris.Add((p, a, b, c, area));
            }
        }
        catch (Exception ex)
        {
            Log.Info($"mesh of {p.Template?.Id}: {ex.GetType().Name} {ex.Message}");
        }
    }
}
