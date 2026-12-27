using System;

using KittenJeb.Core.Math;

namespace KittenJeb.Core.Physics;

/// <summary>
/// Where a catch point is on the ground, in planet-fixed coordinates. A tower does not move: a point that jumps sideways, or that has left by little and little
/// (12-27: the stack on the tower took off, and the ship coming down followed it up to 86 km, metres at a time), is not the tower's any more and is not flown to.
/// </summary>
public sealed class SiteGuard
{
    /// <summary>As far as the carriage, 101 m of travel, and the arms can take it; and as far sideways from where it was first (m).</summary>
    public const double Reach = 160, Side = 25;
    private Vec3 _first, _last;
    public bool Known => _first.LengthSquared > 1;
    /// <summary>How far the last refused one was from its place (m), 0: it was taken.</summary>
    public double Off { get; private set; }

    public void Forget() { _first = _last = Vec3.Zero; Off = 0; }

    /// <summary>The last good place, at this time.</summary>
    public Vec3 At(PlanetModel planet, double time) => planet.FromEpoch(_last, time);

    /// <summary>The place to fly to, given where the tower says its catch point is.</summary>
    public Vec3 Take(Vec3 site, PlanetModel planet, double time)
    {
        Off = 0;
        if (Known)
        {
            Vec3 last = At(planet, time), first = planet.FromEpoch(_first, time);
            double side = (site - first).RejectFrom(first.Normalized()).Length, gone = (site - first).Length;
            if (!(side <= Side) || !(gone <= Reach)) { Off = System.Math.Max(side, gone); return last; }
        }
        _last = planet.ToEpoch(site, time);
        if (!Known) _first = _last;
        return site;
    }
}
