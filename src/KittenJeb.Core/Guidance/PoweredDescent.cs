using System;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// Closed form powered-descent guidance (zero-effort-miss / zero-effort-velocity, a.k.a. E-guidance).
///
/// For a double integrator under constant gravity g, the control acceleration u(tau) that drives the state
/// (r, v) to (rf, vf) in exactly T seconds while minimising the integral of |u|^2 is linear in time:
///     u(0) = 6 ZEM / T^2 - 2 ZEV / T
///     u(T) = -6 ZEM / T^2 + 4 ZEV / T
/// with ZEM = rf - (r + v T + g T^2 / 2) and ZEV = vf - (v + g T).
/// Here u is every non-gravitational acceleration (thrust + drag), so the engine must supply u - a_drag.
///
/// The solver picks the time-to-go: the shortest T whose engine acceleration stays under a cap
/// (a suicide-burn-like profile with margin), whose current thrust direction respects the tilt limit and
/// whose path never dips below the landing plane. Re-solved every tick, it becomes a closed-loop guidance
/// law that absorbs mass loss, thrust changes, drag and modelling errors.
/// </summary>
public static class PoweredDescent
{
    public struct Solution
    {
        public bool Feasible;
        public double TimeToGo;
        public Vec3 AccelStart;
        public Vec3 AccelEnd;

        /// <summary>Largest engine acceleration (u - drag) at either end of the profile.</summary>
        public double PeakAccel;

        public double MinAltitude;

        /// <summary>Angle between the initial engine acceleration and local up (rad).</summary>
        public double TiltStart;

        /// <summary>Angle between the final engine acceleration and local up (rad).</summary>
        public double TiltEnd;
    }

    public struct Problem
    {
        public Vec3 R;
        public Vec3 V;
        public Vec3 Rf;
        public Vec3 Vf;
        public Vec3 G;
        public Vec3 Up;

        /// <summary>Aerodynamic acceleration now and at the end of the profile (subtracted from u).</summary>
        public Vec3 DragStart;
        public Vec3 DragEnd;

        /// <summary>Engine acceleration cap (m/s^2).</summary>
        public double AccelCap;

        /// <summary>Tilt limit for the command applied now (rad).</summary>
        public double MaxTiltStart;

        /// <summary>Tilt limit at the end of the profile (rad).</summary>
        public double MaxTiltEnd;

        /// <summary>The path may dip at most this far below the landing plane (m).</summary>
        public double GroundClearance;

        public double TMin;
        public double TMax;

        public static Problem Create(Vec3 r, Vec3 v, Vec3 rf, Vec3 vf, Vec3 g, Vec3 up, double cap, double maxTilt) => new()
        {
            R = r,
            V = v,
            Rf = rf,
            Vf = vf,
            G = g,
            Up = up,
            AccelCap = cap,
            MaxTiltStart = maxTilt,
            MaxTiltEnd = maxTilt,
            GroundClearance = 1.0,
            TMin = 0.5,
            TMax = 600,
        };
    }

    public static void Control(Vec3 r, Vec3 v, Vec3 rf, Vec3 vf, Vec3 g, double T, out Vec3 u0, out Vec3 uT)
    {
        Vec3 zem = rf - (r + v * T + g * (0.5 * T * T));
        Vec3 zev = vf - (v + g * T);
        u0 = zem * (6.0 / (T * T)) - zev * (2.0 / T);
        uT = zem * (-6.0 / (T * T)) + zev * (4.0 / T);
    }

    /// <summary>Evaluates one candidate time-to-go.</summary>
    public static Solution Evaluate(in Problem p, double T)
    {
        Control(p.R, p.V, p.Rf, p.Vf, p.G, T, out Vec3 u0, out Vec3 uT);
        Vec3 e0 = u0 - p.DragStart;
        Vec3 eT = uT - p.DragEnd;
        var s = new Solution
        {
            TimeToGo = T,
            AccelStart = u0,
            AccelEnd = uT,
            PeakAccel = System.Math.Max(e0.Length, eT.Length),
            TiltStart = Vec3.Angle(e0, p.Up),
            TiltEnd = Vec3.Angle(eT, p.Up),
        };

        // Height of the path above the landing plane through rf, sampled along the profile.
        double minAlt = double.PositiveInfinity;
        Vec3 du = uT - u0;
        const int samples = 10;
        for (int i = 1; i < samples; i++)
        {
            double tau = T * i / samples;
            Vec3 pos = p.R + p.V * tau + (p.G + u0) * (0.5 * tau * tau) + du * (tau * tau * tau / (6 * T));
            double h = Vec3.Dot(pos - p.Rf, p.Up);
            if (h < minAlt) minAlt = h;
        }
        s.MinAltitude = minAlt;
        return s;
    }

    public static bool IsFeasible(in Problem p, in Solution s) =>
        s.PeakAccel <= p.AccelCap && s.MinAltitude >= -p.GroundClearance && s.TiltStart <= p.MaxTiltStart && s.TiltEnd <= p.MaxTiltEnd;

    /// <summary>
    /// Finds the shortest feasible time-to-go. If none is feasible, returns the candidate that best balances
    /// peak acceleration and constraint violation (best effort, <see cref="Solution.Feasible"/> = false).
    /// </summary>
    public static Solution Solve(in Problem p)
    {
        Solution bestAny = default;
        double bestScore = double.PositiveInfinity;
        Solution prev = default;
        bool havePrev = false;

        double T = p.TMin;
        while (T <= p.TMax)
        {
            var s = Evaluate(p, T);
            if (IsFeasible(p, s))
            {
                if (havePrev)
                {
                    // Bisect between the last infeasible and this feasible candidate.
                    double lo = prev.TimeToGo, hi = T;
                    for (int i = 0; i < 20; i++)
                    {
                        double mid = 0.5 * (lo + hi);
                        var m = Evaluate(p, mid);
                        if (IsFeasible(p, m))
                        {
                            hi = mid;
                            s = m;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }
                }
                s.Feasible = true;
                return s;
            }

            double score = Score(p, s);
            if (score < bestScore)
            {
                bestScore = score;
                bestAny = s;
            }
            prev = s;
            havePrev = true;
            T = T < 10 ? T + 0.25 : T * 1.04;
        }

        bestAny.Feasible = false;
        return bestAny;
    }

    /// <summary>
    /// Smallest achievable peak engine acceleration over all time-to-go values, respecting tilt and ground
    /// constraints but not the cap. Waiting only makes this grow, so it tells how long ignition can wait.
    /// </summary>
    public static double MinimumPeak(in Problem p, out double bestT)
    {
        double best = double.PositiveInfinity;
        bestT = double.NaN;
        double T = p.TMin;
        while (T <= p.TMax)
        {
            var s = Evaluate(p, T);
            if (s.MinAltitude >= -p.GroundClearance && s.TiltStart <= p.MaxTiltStart && s.TiltEnd <= p.MaxTiltEnd
                && s.PeakAccel < best)
            {
                best = s.PeakAccel;
                bestT = T;
            }
            T = T < 10 ? T + 0.25 : T * 1.04;
        }
        return best;
    }

    /// <summary>Legacy convenience overload.</summary>
    public static Solution Solve(Vec3 r, Vec3 v, Vec3 rf, Vec3 vf, Vec3 g, Vec3 up, double accelCap, double maxTilt,
        double tMin = 0.5, double tMax = 600, double groundClearance = 1.0)
    {
        var p = Problem.Create(r, v, rf, vf, g, up, accelCap, maxTilt);
        p.TMin = tMin;
        p.TMax = tMax;
        p.GroundClearance = groundClearance;
        return Solve(p);
    }

    private static double Score(in Problem p, in Solution s)
    {
        if (!double.IsFinite(s.PeakAccel)) return double.PositiveInfinity;
        double score = System.Math.Max(s.PeakAccel - p.AccelCap, 0) * 4 + s.PeakAccel * 0.1;
        if (s.MinAltitude < -p.GroundClearance) score += (-p.GroundClearance - s.MinAltitude) * 0.05;
        score += System.Math.Max(s.TiltStart - p.MaxTiltStart, 0) * 20;
        score += System.Math.Max(s.TiltEnd - p.MaxTiltEnd, 0) * 5;
        return score;
    }
}
