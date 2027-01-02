using System;
using Brutal.Numerics;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The rover's wheels and how it drives, as plain arithmetic (no game in it: tools/StoreCheck ROVER=1 drives it over hills at 1/6 g). Body frame: x up, y ahead, z to
/// its left. Six wheels, each driven and each steered on its own pivot. CAR: the front ones turn, the rear ones turn the other way, the middle ones follow: a 3.4 m
/// circle. CRAB: all six together, sideways too. And round on the spot.
/// </summary>
internal sealed class RoverDrive
{
    public const double MaxMs = 6, CrabMs = 1.5, SlowMs = 1.2, Accel = 1.0, Brake = 1.4, MaxCurve = 0.30, SpotRad = 0.45, SteerRate = 1.3, WheelRate = 2.2;
    public const double Sag = 0.10, Travel = 0.12, Damp = 0.75, Grip = 0.85, CurveGrip = 0.55, Settle = 0.6, Lean = 0.5, StopK = 5;

    public bool Crab;
    public double V, Side, W, Curve;                            // what it is doing by its wheels: ahead, to its left, turning; the steering wheel
    public readonly double[] Steer = new double[6], Spin = new double[6], Drop = new double[6], Load = new double[6];
    public double Travelled, Safe = MaxMs;                      // Safe: what the ground ahead allows (LookAhead)

    public static double Ramp(double now, double goal, double step) => now + Math.Clamp(goal - now, -step, step);

    /// <summary>The player's (or the order's) wish, -1..1 each, into speeds. slow: with its wings or its mast out.</summary>
    public void Wish(double ahead, double side, double spot, double g, bool slow, double dt)
    {
        double top = Math.Min(slow ? SlowMs : MaxMs, Safe);
        double v, s, w;
        if (Crab)
        {
            v = ahead * Math.Min(top, CrabMs); s = side * Math.Min(top, CrabMs);
            double n = Math.Sqrt(v * v + s * s); if (n > CrabMs) { v *= CrabMs / n; s *= CrabMs / n; }
            w = spot * SpotRad * (n < 0.1 ? 1 : 0); Curve = Ramp(Curve, 0, SteerRate * dt);
        }
        else
        {
            v = ahead * top; s = 0;
            // the faster, the less it can turn: the ground's grip, and its height over narrow wheels
            double most = Math.Min(MaxCurve, CurveGrip * g / Math.Max(V * V, 0.01));
            Curve = Ramp(Curve, side * most, SteerRate * 0.45 * dt);
            Curve = Math.Clamp(Curve, -most, most);
            w = Math.Abs(V) < 0.3 && Math.Abs(ahead) < 0.05 ? spot * SpotRad : 0;
        }
        // the wheels turn to where they are wanted before it goes that way: it does not drag them
        double ready = Ready(v, s, Crab ? w : v * Curve + w);
        if (ready < 0.9) { v = s = 0; w = 0; }
        double grip = Math.Min(1, Grip * g / 1.4);
        V = Ramp(V, v, (Math.Abs(v) < Math.Abs(V) || v * V < 0 ? Brake : Accel) * grip * dt);
        Side = Ramp(Side, s, Accel * grip * dt);
        W = Crab || w != 0 || Math.Abs(V) < 0.3 && Math.Abs(W - V * Curve) > 0.02 ? Ramp(W, Crab ? w : V * Curve + w, 0.6 * dt) : V * Curve;
        // where each wheel points: the way its own piece of ground goes by; standing, where it will be asked to go
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            double wy = V - W * z, wz = Side + W * y;
            if (Math.Sqrt(wy * wy + wz * wz) < 0.05) { double cw = Crab ? spot * SpotRad : Curve * Math.Max(Math.Abs(v), 1) + spot * SpotRad; wy = (Crab ? ahead : spot != 0 ? 0 : 1) - cw * z; wz = (Crab ? side : 0) + cw * y; }
            if (Math.Sqrt(wy * wy + wz * wz) < 0.05) continue;
            Steer[i] = Ramp(Steer[i], Steer[i] + Math.IEEERemainder(Math.Atan2(wz, wy) - Steer[i], Math.PI), WheelRate * dt);
        }
    }

    /// <summary>Its laser on the roof sees the ground coming: heights every Every metres along the way it goes, the first under it. Over a crest taken too fast it would fly (at a
    /// sixth of our weight it takes little) and into a dip it would bottom out: how fast it may go now to be slow enough there.</summary>
    public const double Every = 1.5;
    public static double LookAhead(ReadOnlySpan<double> h, double g)
    {
        double v2 = MaxMs * MaxMs;
        for (int i = 1; i + 1 < h.Length; i++)
        {
            double bend = (h[i - 1] - 2 * h[i] + h[i + 1]) / (Every * Every), slope = Math.Abs(h[i + 1] - h[i - 1]) / (2 * Every);
            double most = bend < 0 ? 0.45 * g / Math.Max(-bend, 1e-4) : 1.1 * g / Math.Max(bend, 1e-4);
            if (slope > 0.35) most = Math.Min(most, Math.Max(1, 16 - 50 * (slope - 0.35)));
            v2 = Math.Min(v2, most + 1.4 * Math.Min(1, g / 1.7) * Math.Max(0, (i - 1) * Every - 1));
        }
        return Math.Max(0.9, Math.Sqrt(v2));
    }

    /// <summary>How well the wheels already point where that motion needs them (1: all of them; still: no matter).</summary>
    private double Ready(double v, double s, double w)
    {
        if (Math.Abs(v) + Math.Abs(s) + Math.Abs(w) < 1e-3) return 1;
        double worst = 1;
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            double wy = v - w * z, wz = s + w * y, n = Math.Sqrt(wy * wy + wz * wz);
            if (n > 0.05) worst = Math.Min(worst, Math.Abs((wy * Math.Cos(Steer[i]) + wz * Math.Sin(Steer[i])) / n));
        }
        return worst;
    }

    /// <summary>Asked for something, or still going.</summary>
    public bool Busy => Math.Abs(V) + Math.Abs(Side) + Math.Abs(W) > 1e-3;

    public void Stop() { V = Side = W = 0; }

    /// <summary>The ground is felt by the wheel's round, not by the point under its hub: at the hub and Reach ahead and behind, where the tyre's edge is Rise higher.</summary>
    public const double Reach = 0.30, Rise = 0.111;
    public static double Touch(double mid, double fore, double aft) => Math.Min(mid, Math.Min(fore, aft) + Rise);

    /// <summary>One step of the springs and the tyres: what to add to its speed and to its turning (body frame). high[i]: how far wheel i's point of the body's floor
    /// plane stands over the ground there. up: away from the ground. com: its centre of mass in the part's frame. Load sum and how many wheels press come back.</summary>
    public (double3 dv, double3 dw, double load, int down) Push(ReadOnlySpan<double> high, double3 up, double3 vel, double3 spin, double3 com, double mass, double3 inertia, double g, double dt)
    {
        double share = mass / 6, k = share * g / Sag, damp = 2 * Damp * Math.Sqrt(k * share), sum = 0;
        double3 lin = double3.Zero, ang = double3.Zero, x = new(1, 0, 0);
        int down = 0;
        double lean = double3.Dot(up, x);
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            double c = Sag - high[i] * lean;                      // how far its spring is pressed: Sag standing on level ground
            Drop[i] = Math.Clamp(-high[i] * lean, -Sag, Travel);
            Load[i] = 0;
            if (!(lean > 0.2) || c <= 0) continue;
            double3 hub = new double3(0, y, z) - com, vh = vel + double3.Cross(spin, hub);
            double vn = double3.Dot(vh, up), bump = Math.Max(0, c - Sag - Travel * 0.6);
            double f = Math.Clamp(k * c + StopK * k * bump - damp * (bump > 0 ? 1.8 : 1) * vn, 0, 9 * share * g);
            lin += up * (f * dt); ang += double3.Cross(hub, up * (f * dt));
            Load[i] = f; sum += f; down++;
        }
        // its springs are active: they damp its rocking; off the ground its gyros keep its wheels under it
        double3 rock = spin - up * double3.Dot(spin, up), level = double3.Cross(x, up);
        double soft = Math.Min(1, (down >= 4 ? 1.2 : 2.5) * dt);
        ang -= new double3(rock.X * inertia.X, rock.Y * inertia.Y, rock.Z * inertia.Z) * soft;
        if (down < 4) ang += new double3(level.X * inertia.X, level.Y * inertia.Y, level.Z * inertia.Z) * (2.2 * dt);
        if (down > 0)
        {
            double3 want = new double3(0, V, Side); want -= up * double3.Dot(want, up);
            double3 slip = want - (vel - up * double3.Dot(vel, up)), push = slip * (mass * Settle);
            double most = Grip * sum * dt, n = push.Length();
            if (n > most && n > 0) push *= most / n;
            lin += push;
            ang += double3.Cross(up * (-com.X * Lean), push);      // it dips as it brakes and leans as it turns
            double turn = Math.Clamp((W - double3.Dot(spin, up)) * inertia.X * Settle, -most * 1.0, most * 1.0);
            ang += up * turn;
        }
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            double wy = V - W * z, wz = Side + W * y;
            Spin[i] = Math.IEEERemainder(Spin[i] + (wy * Math.Cos(Steer[i]) + wz * Math.Sin(Steer[i])) / RoverGeo.WheelR * dt, 2 * Math.PI);
        }
        Travelled += Math.Sqrt(V * V + Side * Side) * dt;
        return (lin / mass, new double3(ang.X / inertia.X, ang.Y / inertia.Y, ang.Z / inertia.Z), sum, down);
    }

    /// <summary>The wheels' turning alone (moved on rails, or a step too long for springs).</summary>
    public void Roll(double dt)
    {
        for (int i = 0; i < 6; i++)
        {
            var (y, z) = RoverGeo.Hubs[i];
            Spin[i] = Math.IEEERemainder(Spin[i] + ((V - W * z) * Math.Cos(Steer[i]) + (Side + W * y) * Math.Sin(Steer[i])) / RoverGeo.WheelR * dt, 2 * Math.PI);
        }
        Travelled += Math.Sqrt(V * V + Side * Side) * dt;
    }

    /// <summary>What its motors take: rolling over loose ground, up a slope, and turning on the spot.</summary>
    public double Watts(double mass, double g, double climb) =>
        V == 0 && Side == 0 && W == 0 ? 0 : 250 + mass * g * (0.12 * Math.Sqrt(V * V + Side * Side) + Math.Max(0, climb)) / 0.8 + 900 * Math.Abs(W);
}
