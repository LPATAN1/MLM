using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Reaching orbit right behind a target (user 12-17: "entre 1 km y 500 m de la depot"). A launch to the second still ended 1-20 km off,
/// since a tenth of a second of climb is 770 m. Below orbital speed the target gains on the ship; how much it will still gain is known
/// from the mass, the thrust and the flow (recorded climbs: right within 0.1 km of a constant from 340 s before orbit), and running the
/// engines at a fraction f makes it 1/f of that. So the launch is planned to arrive LeadBiasM too early and the throttle, some 8 % down,
/// gives exactly that away. The last of it, some hundred metres, is the wait between the engines' cut and the circularisation.
/// </summary>
public sealed partial class AscentGuidance
{
    /// <summary>The target on its round orbit: where it is at Epoch, how fast it turns (rad/s), and how far ahead it shall be at the end (m).</summary>
    public readonly record struct MeetTarget(Vec3 Position, double Epoch, Vec3 Normal, double Rate, double WantM);

    public MeetTarget? Meet { get; set; }

    /// <summary>What the target still gains after the engines cut at the apoapsis and the short circularisation (m).</summary>
    public double MeetTailM { get; set; } = 590;

    /// <summary>As low as it goes: about 110 km given away (0.92 gave 35 km: S92 came out 54 km ahead of the depot, 01-01-2027).</summary>
    public const double MeetMinThrottle = 0.70;

    /// <summary>The correction starts with this much horizontal speed to go (m/s): before, the ship still climbs steeply and the estimate is
    /// off by up to 100 km; from here on three recorded climbs kept within 0.1 km of their own constant.</summary>
    public const double MeetFromMs = 4600;

    /// <summary>The launch is planned to arrive this much too early (m): what the throttle has to give away. A climb that is late cannot be
    /// helped, so this is how late it may be.</summary>
    public const double LeadBiasM = 35_000;

    /// <summary>Target's lead (m) this climb would have ended with at full throttle (its first estimate); NaN = not flown.</summary>
    public double MeetFullM { get; private set; } = double.NaN;
    /// <summary>... and the one it is heading for now; the throttle asked; true while the throttle could do it.</summary>
    public double MeetEndM { get; private set; } = double.NaN;
    public double MeetThrottle { get; private set; } = 1;
    public bool MeetInReach { get; private set; }

    /// <summary>Too late to end behind the target, this climb stays so much lower (m): the target overtakes it while it crosses the last kilometres, and
    /// at the same height they passed 11 m from each other in the simulator (user 01-01-2027: "piensa que no pueden chocar"). Lower, it catches up by itself.</summary>
    public const double MeetLateDropM = 3_000;
    public bool MeetLate { get; private set; }
    /// <summary>The height this climb goes to.</summary>
    private double GoalAltitude => Settings.TargetAltitude - (MeetLate ? MeetLateDropM : 0);

    /// <summary>Added to what the target still gains after the cut (m), learned flight by flight: how late these engines light and build up.</summary>
    public double MeetTrimM { get; set; }

    /// <summary>A climb that meets somebody always ends the same way: cut with this much to go at the latest (m/s), a short coast, the circularisation.</summary>
    private const double MeetCutMs = 120;

    /// <summary>The target's lead now (m), along its orbit.</summary>
    private double LeadNow(in MeetTarget m, Vec3 r, double time)
    {
        Vec3 rp = r - m.Normal * Vec3.Dot(r, m.Normal), tn = RotateAbout(m.Position, m.Normal, m.Rate * (time - m.Epoch));
        return System.Math.Atan2(Vec3.Dot(Vec3.Cross(rp, tn), m.Normal), Vec3.Dot(rp, tn)) * m.Position.Length;
    }

    /// <summary>Seconds still to wait with the circularisation so that it ends WantM behind the target; NaN: nobody to meet, or too far off for it.</summary>
    private double MeetWait(in VehicleState s, Vec3 r, double dv, double aMax)
    {
        if (Meet is not { } m || double.IsNaN(MeetFullM) || dv < 20) return double.NaN;
        double burn = 0, left = dv, floor = System.Math.Max(0.05, s.MinThrottle);          // what it gains while the burn of StepCircularize lasts
        for (double t = 0; left > 0.5 && t < 60; t += 0.05) { burn += left * 0.05; left -= aMax * MathUtil.Clamp(left / (aMax * 2), floor, 1) * MathUtil.Clamp(0.25 + 0.75 * t / 4, 0.25, 1) * 0.05; }
        double wait = (m.WantM - LeadNow(m, r, s.Time) - MeetTrimM - burn) / dv;
        return System.Math.Abs(wait) < 30 ? wait : double.NaN;
    }

    private double MeetLimit(in VehicleState s, Vec3 r, Vec3 v)
    {
        if (Meet is not { } m || !(s.MassFlowMax > 0) || !(s.MaxThrust > 0)) return 1;
        double rt = m.Position.Length, vt = m.Rate * rt;
        Vec3 up = r.Normalized();
        double left = vt - v.RejectFrom(up).Length * r.Length / rt;          // horizontal speed still to gain, at the target's height
        if (left > MeetFromMs) return 1;
        if (left < 60) return MeetThrottle;
        double lead = LeadNow(m, r, s.Time);
        // gain of the target over the rest of the burn at full throttle: integral of (vt - vh), vh by the rocket equation
        double ve = s.MaxThrust / s.MassFlowMax, tau = s.Mass / s.MassFlowMax, tb = tau * (1 - System.Math.Exp(-left / ve));
        double gain = left * tau - ve * tb;
        double full = lead + gain + MeetTailM;
        if (double.IsNaN(MeetFullM)) MeetFullM = full;
        if (!MeetLate && left > 2000 && full > m.WantM + 300) { MeetLate = true; Events.Add(s.Time, Inv($"behind the target by {full / 1000:0} km even at full throttle: {MeetLateDropM / 1000:0} km lower, well under it")); }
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
