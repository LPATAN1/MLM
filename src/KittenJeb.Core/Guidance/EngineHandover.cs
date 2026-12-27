using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// The ship's third Raptor goes out while the other two take over (user 12-27: shut at a stroke, with a lean added, it set the ship moving sideways). KSA points the push, not the
/// nose, along the command, so the lean that takes the push of two through the centre of mass comes by itself: adding it here as well was leaning twice. What is left to do is to move
/// the push over no faster than the ship leans, to begin leaning a moment before, and not to let the guidance take that lean for a push aside.
/// </summary>
public sealed class EngineHandover
{
    /// <summary>From all of it to nothing, and how long before that the ship begins to lean (s).</summary>
    public double Seconds { get; set; } = 1.6;
    public double Lead { get; set; } = 0.8;
    private double _from = double.NaN, _y2, _z2, _y1, _z1, _arm;

    public bool Begun => !double.IsNaN(_from);

    /// <summary>The middle of the two that stay and the place of the one that goes, across the hull from the centre of mass, and how far the engines are behind it (m).</summary>
    public void Begin(double now, (double y, double z) stay, (double y, double z) goes, double arm)
    {
        _from = now; (_y2, _z2) = stay; (_y1, _z1) = goes; _arm = System.Math.Max(arm, 3);
    }

    /// <summary>One or two of them are out already: the middle of those left and of all three, across the hull from the centre of mass.</summary>
    public void Without(double now, (double y, double z) left, (double y, double z) all, double arm)
    {
        Begin(now - Lead - Seconds - 1, left, (3 * all.y - 2 * left.y, 3 * all.z - 2 * left.z), arm);
    }

    /// <summary>What the engine going out burns at, of the throttle of the others: 0 = shut it.</summary>
    public double Share(double now)
    {
        if (!Begun) return 1;
        double x = 1 - MathUtil.Clamp01((now - _from - Lead) / System.Math.Max(Seconds, 1e-3));
        return x < 0.05 ? 0 : x * x * (3 - 2 * x);
    }

    /// <summary>The way they all push together through the centre of mass, with the one at that share (vehicle axes, nose = X).</summary>
    public Vec3 Push(double share)
    {
        double all = 2 + share;
        return new Vec3(1, -(2 * _y2 + share * _y1) / all / _arm, -(2 * _z2 + share * _z1) / all / _arm).Normalized();
    }

    /// <summary>To be added to the command (vehicle axes): the lean the ship will want in a moment.</summary>
    public Vec3 Early(double now) => Begun ? Push(Share(now)) - Push(Share(now + Lead)) : Vec3.Zero;

    /// <summary>The nose as the guidance is to see it (vehicle axes): without the lean that only takes the push back through the centre of mass.</summary>
    public Vec3 Nose(double now) => Begun ? (Vec3.UnitX + (Push(Share(now)) - Push(1))).Normalized() : Vec3.UnitX;
}
