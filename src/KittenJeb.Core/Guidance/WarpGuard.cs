namespace KittenJeb.Core.Guidance;

/// <summary>How fast the time may run on the way down to the air. KSA leaves the rails at the top of the atmosphere and flies the next step in full physics,
/// as long as the warp makes it: at x14400 a frame is over a minute, and one such step threw a ship 38 m/s down and 106 km off its tower (12-25 15:19).
/// Slowing down once inside is one step too late, so the warp comes down step by step before it.</summary>
public static class WarpGuard
{
    /// <summary>Real seconds kept between the ship and the air: some fifty frames, or a dozen slow ones.</summary>
    public const double RealSeconds = 1.0;

    /// <summary>The fastest warp allowed <paramref name="above"/> metres over the air, moving at <paramref name="vUp"/> m/s (up +); never under <paramref name="inAir"/>, the warp
    /// allowed in its thin top.</summary>
    public static double BeforeTheAir(double above, double vUp, double inAir)
    {
        if (above <= 0) return inAir;
        if (vUp >= -1) return double.PositiveInfinity;
        return System.Math.Max(inAir, above / -vUp / RealSeconds);
    }
}
