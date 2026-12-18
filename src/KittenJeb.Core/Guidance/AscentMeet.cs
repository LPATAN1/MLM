using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Reaching orbit right behind a target (user 12-17: "entre 1 km y 500 m de la depot"). A launch to the second still ended 1-20 km off,
/// since a tenth of a second of climb is 770 m. Below orbital speed the target gains on the ship; how much it will still gain is known
/// from the mass, the thrust and the flow (recorded climbs: right within 0.1 km of a constant from 340 s before orbit), and running the
/// engines at a fraction f makes it 1/f of that. So the launch is planned to arrive LeadBiasM too early and the throttle, 1-4 % down,
/// gives exactly that away.
/// </summary>
public sealed partial class AscentGuidance
{
    /// <summary>The target on its round orbit: where it is at Epoch, how fast it turns (rad/s), and how far ahead it shall be at the end (m).</summary>
    public readonly record struct MeetTarget(Vec3 Position, double Epoch, Vec3 Normal, double Rate, double WantM);

    public MeetTarget? Meet { get; set; }

    /// <summary>What the target still gains after the engines cut at the apoapsis and the short circularisation (m).</summary>
    public double MeetTailM { get; set; } = 590;

    public const double MeetMinThrottle = 0.92;

    /// <summary>The correction starts with this much horizontal speed to go (m/s): before, the ship still climbs steeply and the estimate is
    /// off by up to 100 km; from here on three recorded climbs kept within 0.1 km of their own constant.</summary>
    public const double MeetFromMs = 4600;

    /// <summary>The launch is planned to arrive this much too early (m): what the throttle has to give away, about 3 %.</summary>
    public const double LeadBiasM = 15_000;

    /// <summary>Target's lead (m) this climb would have ended with at full throttle (its first estimate); NaN = not flown.</summary>
    public double MeetFullM { get; private set; } = double.NaN;
    /// <summary>... and the one it is heading for now; the throttle asked; true while the throttle could do it.</summary>
    public double MeetEndM { get; private set; } = double.NaN;
    public double MeetThrottle { get; private set; } = 1;
    public bool MeetInReach { get; private set; }

    private double MeetLimit(in VehicleState s, Vec3 r, Vec3 v)
    {
        if (Meet is not { } m || !(s.MassFlowMax > 0) || !(s.MaxThrust > 0)) return 1;
        double rt = m.Position.Length, vt = m.Rate * rt;
        Vec3 up = r.Normalized();
        double left = vt - v.RejectFrom(up).Length * r.Length / rt;          // horizontal speed still to gain, at the target's height
        if (left > MeetFromMs) return 1;
        if (left < 60) return MeetThrottle;
        Vec3 rp = r - m.Normal * Vec3.Dot(r, m.Normal);
        Vec3 tn = RotateAbout(m.Position, m.Normal, m.Rate * (s.Time - m.Epoch));
        double lead = System.Math.Atan2(Vec3.Dot(Vec3.Cross(rp, tn), m.Normal), Vec3.Dot(rp, tn)) * rt;
        // gain of the target over the rest of the burn at full throttle: integral of (vt - vh), vh by the rocket equation
        double ve = s.MaxThrust / s.MassFlowMax, tau = s.Mass / s.MassFlowMax, tb = tau * (1 - System.Math.Exp(-left / ve));
        double gain = left * tau - ve * tb;
        double full = lead + gain + MeetTailM;
        if (double.IsNaN(MeetFullM)) MeetFullM = full;
        double room = m.WantM - lead - MeetTailM;
        double f = room > 1 ? gain / room : 1;
        MeetInReach = f >= MeetMinThrottle && f <= 1.0005;
        MeetThrottle = MathUtil.Clamp(f, MeetMinThrottle, 1);
        MeetEndM = lead + gain / MeetThrottle + MeetTailM;
        return MeetThrottle;
    }

    private static Vec3 RotateAbout(Vec3 p, Vec3 n, double a)
    {
        double c = System.Math.Cos(a), s = System.Math.Sin(a);
        return p * c + Vec3.Cross(n, p) * s + n * (Vec3.Dot(n, p) * (1 - c));
    }
}
