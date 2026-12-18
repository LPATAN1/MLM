using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenIce;

/// <summary>
/// Ice definitions for tank parts with no measured entry in kittenice_parts.json (any mod): the hull from the part's
/// dynamic model meshes, the tanks stacked along it by volume (oxidizer at the bottom). Only liquids stored below
/// <see cref="CryoKelvin"/> frost the wall (LOX, methane, hydrogen, nitrogen; not kerosene or hypergolics).
/// </summary>
internal static class AutoDefs
{
    public const float CryoKelvin = 200f;
    private const double RetrySeconds = 5;

    private sealed class Hull
    {
        public int Axis, Body;
        public double Lo, Hi, Radius;
    }

    private static readonly Dictionary<PartTemplate, Hull?> Hulls = new();
    private static readonly Dictionary<Part, double> RetryAt = new();

    /// <summary>A definition for this part, or null (no cryogenic liquid in it now, or no dynamic hull).</summary>
    public static PartDef? Get(Part p, double now)
    {
        if (RetryAt.TryGetValue(p, out double at) && now < at && now >= at - RetrySeconds) return null;
        PartDef? def = null;
        try { def = Build(p); }
        catch (Exception ex) { Log.Debug($"auto def {p.Template.Id}: {ex.Message}"); }
        if (def == null)
        {
            if (RetryAt.Count > 4096) RetryAt.Clear();
            RetryAt[p] = now + RetrySeconds;
        }
        else RetryAt.Remove(p);
        return def;
    }

    public static void Clear()
    {
        Hulls.Clear();
        RetryAt.Clear();
    }

    public static bool IsCryo(Mole mole) => mole.Liquid is { } l && l.StorageTemperature > 0 && l.StorageTemperature < CryoKelvin;

    private static PartDef? Build(Part p)
    {
        // what the part holds: container volume per substance, in tank order
        var subs = new List<(string id, double vol, bool cryo)>();
        PartTree? tree = p.Tree;
        if (tree == null) return null;
        foreach (Tank tank in tree.Modules.Get<Tank>())
        {
            if (tank.FullPart != p) continue;
            foreach (Mole mole in tank.Moles)
            {
                string id = mole.SubstancePhase?.Substance?.Id ?? "";
                if (id.Length == 0 || !mole.IsLiquid) continue;
                int k = subs.FindIndex(s => string.Equals(s.id, id, StringComparison.OrdinalIgnoreCase));
                if (k < 0) subs.Add((id, mole.ContainerVolume, IsCryo(mole)));
                else subs[k] = (id, subs[k].vol + mole.ContainerVolume, subs[k].cryo);
            }
        }
        if (!subs.Exists(s => s.cryo)) return null;

        if (!Hulls.TryGetValue(p.Template, out var hull))
        {
            hull = MeasureHull(p);
            Hulls[p.Template] = hull;
            if (hull != null) Log.Info($"auto hull {p.Template.Id}: axis {hull.Axis} {hull.Lo:0.00}..{hull.Hi:0.00} m, r {hull.Radius:0.00} m");
            else Log.Info($"auto hull {p.Template.Id}: no dynamic model, no ice");
        }
        if (hull == null) return null;

        // oxidizer at the bottom, the rest above it in tank order; each gets the wall share of its volume
        subs.Sort((a, b) => (a.id == "O2" ? 0 : 1).CompareTo(b.id == "O2" ? 0 : 1));
        double total = 0;
        foreach (var s in subs) total += Math.Max(s.vol, 0);
        if (total <= 0) return null;
        var def = new PartDef { PartId = p.Template.Id, Axis = hull.Axis, HullRadius = hull.Radius, Auto = true, BodySubPart = hull.Body };
        double y = hull.Lo, h = hull.Hi - hull.Lo;
        foreach (var s in subs)
        {
            double top = y + h * Math.Max(s.vol, 0) / total;
            if (s.cryo && def.Tanks.Count < 2) def.Tanks.Add(new TankDef { Substance = s.id, WallBottom = y, WallTop = top });
            y = top;
        }
        return def;
    }

    /// <summary>
    /// The hull in the frame of its meshes (what the shader sees): the axis that is the part's own X (KSA's stack axis),
    /// the wall's extent along it and its radius. From the subpart (or the part) with the most dynamic-model triangles.
    /// </summary>
    private static Hull? MeasureHull(Part p)
    {
        Part? best = null;
        int bestCount = 0;
        void Consider(Part q)
        {
            // painted decals over the hull (the HLS legs' paint mesh, 10-28) are not the hull, however many vertices
            if (q.Id.Contains("Paint", System.StringComparison.Ordinal)) return;
            int c = 0;
            foreach (var m in q.Modules.Get<PartModelDynamicModule>())
                foreach (var prim in Positions(m)) c += prim.Length;
            if (c > bestCount) { bestCount = c; best = q; }
        }
        Consider(p);
        foreach (Part sp in p.SubParts) Consider(sp);
        if (best == null || bestCount < 3) return null;
        int body = -1;
        for (int i = 0; i < p.SubParts.Length; i++) if (p.SubParts[i] == best) body = i;

        // the part's X in the mesh frame: the mesh axis whose direction in the vehicle is closest to it
        double4x4 mp = p.MatrixAsmb2VehicleAsmb, ms = best.MatrixAsmb2VehicleAsmb;
        double3 o = new double3(0, 0, 0);
        double3 stack = double3.Normalize(new double3(1, 0, 0).Transform(mp) - o.Transform(mp));
        double3 so = o.Transform(ms);
        int axis = 0;
        double bestDot = -1;
        for (int k = 0; k < 3; k++)
        {
            double3 e = new double3(k == 0 ? 1 : 0, k == 1 ? 1 : 0, k == 2 ? 1 : 0).Transform(ms) - so;
            double d = Math.Abs(double3.Dot(double3.Normalize(e), stack));
            if (d > bestDot) { bestDot = d; axis = k; }
        }

        double lo = double.MaxValue, hi = double.MinValue, ca = 0, cb = 0;
        long n = 0;
        foreach (var m in best.Modules.Get<PartModelDynamicModule>())
            foreach (var prim in Positions(m))
                foreach (var v in prim)
                {
                    var (h, a, b) = Split(v, axis);
                    lo = Math.Min(lo, h);
                    hi = Math.Max(hi, h);
                    ca += a;
                    cb += b;
                    n++;
                }
        if (n == 0 || hi - lo < 0.05) return null;
        ca /= n;
        cb /= n;
        // radius: the outermost wall in the middle of the hull (not flanges or nozzles at its ends)
        double r = 0, mlo = lo + 0.2 * (hi - lo), mhi = hi - 0.2 * (hi - lo);
        foreach (var m in best.Modules.Get<PartModelDynamicModule>())
            foreach (var prim in Positions(m))
                foreach (var v in prim)
                {
                    var (h, a, b) = Split(v, axis);
                    if (h < mlo || h > mhi) continue;
                    r = Math.Max(r, Math.Sqrt((a - ca) * (a - ca) + (b - cb) * (b - cb)));
                }
        if (r <= 0.01) return null;
        double inset = Math.Min(0.02 * (hi - lo), 0.1);
        return new Hull { Axis = axis, Body = body, Lo = lo + inset, Hi = hi - inset, Radius = r };
    }

    private static IEnumerable<double3[]> Positions(PartModelDynamicModule m)
    {
        var mesh = m.PartModelDynamic?.Template?.Mesh?.Value;   // KSA 6067
        var all = mesh?.PositionsCompare;
        if (all == null) yield break;
        foreach (var prim in all) if (prim != null) yield return prim;
    }

    private static (double h, double a, double b) Split(double3 v, int axis) => axis switch
    {
        1 => (v.Y, v.X, v.Z),
        2 => (v.Z, v.X, v.Y),
        _ => (v.X, v.Y, v.Z),
    };
}
