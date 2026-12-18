using System;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>Engine sets of a Super Heavy cluster (controllers &lt;part&gt;_Center / _Middle / _Outer).</summary>
public enum ClusterSet
{
    Center3,
    Inner13,
    All33,
}

/// <summary>
/// Super Heavy's engine sets, as the real V3 flies them: all 33 for the ascent, the centre 3 through hot staging and
/// the boostback flip, the 13 gimballing ones (centre + inner ring) for the boostback burn and the start of the
/// landing burn, the centre 3 to the catch. Converted clusters without an inner ring (Falcon & co) only have
/// centre / outer: Inner13 and All33 both light their outer ring there.
/// </summary>
internal static class EngineModes
{
    public readonly record struct Groups(int Center, int Middle, int Outer, bool MiddleOn, bool OuterOn);

    public static Groups Read(Vehicle v)
    {
        int c = 0, m = 0, o = 0;
        bool mOn = false, oOn = false;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                string id = e.TemplateId ?? "";
                int cores = KsaBridge.CoreCount(e.Rockets);
                if (id.EndsWith("_Center", StringComparison.Ordinal)) c += cores;
                else if (id.EndsWith("_Middle", StringComparison.Ordinal)) { m += cores; mOn |= e.IsActive; }
                else if (id.EndsWith("_Outer", StringComparison.Ordinal)) { o += cores; oOn |= e.IsActive; }
            }
        }
        catch { }
        return new Groups(c, m, o, mOn, oOn);
    }

    /// <summary>Lights exactly the engines of `set` on every cluster (the centre ones are left as they are). Returns
    /// controllers changed.</summary>
    public static int Set(Vehicle v, ClusterSet set)
    {
        int n = 0;
        try
        {
            var span = v.Parts.Modules.Get<EngineController>();
            bool hasMiddle = false;
            for (int i = 0; i < span.Length; i++)
                hasMiddle |= (span[i].TemplateId ?? "").EndsWith("_Middle", StringComparison.Ordinal);
            bool middle = set != ClusterSet.Center3;
            bool outer = hasMiddle ? set == ClusterSet.All33 : set != ClusterSet.Center3;
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                string id = e.TemplateId ?? "";
                bool want;
                if (id.EndsWith("_Middle", StringComparison.Ordinal)) want = middle;
                else if (id.EndsWith("_Outer", StringComparison.Ordinal)) want = outer;
                else continue;
                if (e.IsActive == want) continue;
                e.SetIsActive(v, want);
                n++;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"engine sets: {ex.Message}");
        }
        return n;
    }

    public static string Name(ClusterSet s) => s switch
    {
        ClusterSet.Center3 => "3 centre",
        ClusterSet.Inner13 => "13 (centre + inner ring)",
        _ => "all 33",
    };

    /// <summary>
    /// Every frame, every vehicle: without a KittenJeb autopilot flying it, a cluster's inner ring follows its outer
    /// ring (vehicles saved before the ring existed have no staging for it; a pilot staging by hand gets all 33).
    /// </summary>
    public static void Update(Vehicle v)
    {
        try
        {
            if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind is DriverKind.Ascent or DriverKind.Landing) return;
            var g = Read(v);
            if (g.Middle == 0 || g.Outer == 0 || g.MiddleOn == g.OuterOn) return;
            var span = v.Parts.Modules.Get<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController e = span[i];
                if ((e.TemplateId ?? "").EndsWith("_Middle", StringComparison.Ordinal) && e.IsActive != g.OuterOn) e.SetIsActive(v, g.OuterOn);
            }
        }
        catch { }
    }
}
