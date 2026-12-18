using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Where a tower-caught booster aims, so that it always comes in from the OPEN side of the chopsticks and never over the
/// tower (user 12-15: "desde fuera hacia dentro").
///
/// Boostback: after the cut the turn to engines-first pushes the booster on along its return, towards the tower: 3.0-5.6 m/s
/// in 11 of 11 flights (10-13 .. 12-15), 1.1-2.1 km by the end of the fall. Every one of them went past the tower and was
/// flown back over it by the grid fins (12-15: 395 m on the tower side at 3 km, 52 m at 400 m). So the boostback aims short
/// by that push (learned from each flight) plus a margin on the open side.
/// Glide and burn: a small offset out along the arms that closes with height.
/// </summary>
public static class BoosterAim
{
    /// <summary>The push learned before any flight of this install (m/s along the return, mean of the last six flights).</summary>
    public const double DefaultPush = 4.2;

    /// <summary>Aim point while boosting back. outward: unit, horizontal, from the tower out along the arms.</summary>
    public static Vec3 Boostback(Vec3 site, Vec3 vehicle, Vec3 outward, double push, double margin, double fallTime)
    {
        Vec3 up = site.Normalized();
        Vec3 toSite = (site - vehicle).RejectFrom(up);
        Vec3 back = toSite.Length > 500 ? toSite.Normalized() * -1.0 : outward;      // (right over the site: no return direction)
        double t = double.IsFinite(fallTime) && fallTime > 0 ? MathUtil.Clamp(fallTime, 150, 500) : 370;
        return site + back * (MathUtil.Clamp(push, 0, 9) * t) + outward * margin;
    }

    /// <summary>How far out along the arms to aim on the way down: full at fullHeight and above, nothing below 100 m.</summary>
    public static double GlideOffset(double height, double offset, double fullHeight) =>
        offset * MathUtil.Clamp((height - 100) / System.Math.Max(fullHeight - 100, 1), 0, 1);

    /// <summary>How far the predicted impact lies beyond the catch point along the return (m; + = towards and past the tower).
    /// miss: impact relative to the aim point in use.</summary>
    public static double Beyond(Vec3 miss, Vec3 aim, Vec3 site, Vec3 vehicle)
    {
        Vec3 d = (site - vehicle).RejectFrom(site.Normalized());
        return d.Length > 500 ? Vec3.Dot(miss + (aim - site), d.Normalized()) : double.NaN;
    }

    /// <summary>Blend a flight into what is known; a flight off the pattern (an aborted turn, warp) moves it little.</summary>
    public static double Learn(double known, double measured) =>
        double.IsFinite(measured) ? MathUtil.Clamp(known + 0.4 * MathUtil.Clamp(measured - known, -2, 2), 0, 9) : known;
}
