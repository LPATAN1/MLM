using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// Fire tongues on the ground, drawn in the re-entry effect's additive pass (FxRenderer: FlameVert / FlameFrag, no
/// vertex buffer, one instance per tongue). Other mods feed it (KittenJeb's launch pad effect calls it by
/// reflection): every jet is a planet-fixed mouth position and direction, a width, a length and an intensity.
/// </summary>
public static class GroundFire
{
    public const int TonguesPerJet = 16;   // the cost is the overlap on screen: fewer, wider (10-09)

    internal sealed class Jets
    {
        public Celestial Planet = null!;
        public double[] Data = Array.Empty<double>();   // per jet: pos CCF xyz, dir CCF xyz, width, length, intensity, hidden length
        public double SetAt;
    }

    private static readonly Dictionary<string, Jets> Sources = new();
    private static readonly object Lock = new();

    /// <summary>Set (or replace) the jets of one source. <paramref name="jets"/>: 10 doubles per jet - start position
    /// (planet-fixed, metres), direction (planet-fixed), width (m), length (m), intensity (0..1), length hidden at the
    /// start (m: the tongue lights up only past it - the part inside a flame trench).</summary>
    public static void Set(string key, Celestial planet, double[] jets)
    {
        if (jets == null || jets.Length < 10 || planet == null) { Clear(key); return; }
        lock (Lock) Sources[key] = new Jets { Planet = planet, Data = (double[])jets.Clone(), SetAt = Universe.GetElapsedSeconds() };
    }

    public static void Clear(string key)
    {
        lock (Lock) Sources.Remove(key);
    }

    /// <summary>Render thread: the current jets (sources not refreshed for 2 s are dropped: their mod stopped).</summary>
    internal static List<Jets> Snapshot()
    {
        var list = new List<Jets>();
        double now = Universe.GetElapsedSeconds();
        lock (Lock)
        {
            var stale = new List<string>();
            foreach (var kv in Sources)
            {
                if (now - kv.Value.SetAt > 2 || now < kv.Value.SetAt - 1) stale.Add(kv.Key);
                else list.Add(kv.Value);
            }
            foreach (var k in stale) Sources.Remove(k);
        }
        return list;
    }

    /// <summary>Camera-relative position (KSA's world axes) of a planet-fixed point.</summary>
    internal static double3 Ego(Camera camera, Celestial planet, double3 posCcf)
    {
        double3 posEcl = planet.GetPositionEcl() + posCcf.Transform(planet.GetCcf2Cci()).Transform(planet.GetCci2Cce());
        return camera.EclToEgo(posEcl);
    }

    internal static double3 Dir(Celestial planet, double3 dirCcf) => dirCcf.Transform(planet.GetCcf2Cci()).Transform(planet.GetCci2Cce());
}
