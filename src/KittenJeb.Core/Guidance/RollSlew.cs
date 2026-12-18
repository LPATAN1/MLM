using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>A roll reference that walks to its target at a limited rate and never runs far ahead of the vehicle (all rad).</summary>
public static class RollSlew
{
    public static double Wrap(double a) => System.Math.IEEERemainder(a, 2 * System.Math.PI);

    public static double Next(double reference, double target, double actual, double maxStep, double maxLead)
    {
        double next = reference + MathUtil.Clamp(Wrap(target - reference), -maxStep, maxStep);
        double lead = Wrap(next - actual);
        return Wrap(System.Math.Abs(lead) > maxLead ? actual + System.Math.Sign(lead) * maxLead : next);
    }
}
