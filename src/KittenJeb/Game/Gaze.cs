using System;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Where a kitten looks in first person: a direction of its own, kept in the frame it stands in (the ship's, the ground's), NOT the body's. Until 303 the
/// camera looked where the body faced, and KSA turns the body the way it walks, which it takes from the camera: A turned the body, the body the camera,
/// the camera "left", and the kitten went round in circles (user 12-25: "le doy a la A y también se mueve la cámara"). Now the mouse alone turns it and
/// the body follows (HlsCrew.PrepareWorkerPostfix).
/// </summary>
internal sealed class Gaze
{
    public const double MaxPitch = 85 * Math.PI / 180;
    private object? _frame;
    private double3 _h, _u;                  // heading and up, in the frame
    private double3 _hw, _uw;                // the same in the world's axes, last time
    private double _pitch;

    public double Pitch => _pitch;
    public double3 Heading => _hw;

    public void Start(double3 fwd, double3 up)
    {
        _frame = null;
        _uw = double3.Normalize(up);
        _hw = Flat(fwd, _uw) ?? Any(_uw);
        _pitch = 0;
    }

    /// <summary>One frame: the look and its up. `want`: which way is up here; null flying free in space, where nothing limits the look. dx, dy: the
    /// mouse's turn (rad, right and down).</summary>
    public (double3 look, double3 up) Step(object frame, doubleQuat toWorld, double3? want, double dx, double dy, double dt)
    {
        double3 h = _hw, u = _uw;
        if (Equals(frame, _frame)) { h = double3.Normalize(_h.Transform(toWorld)); u = double3.Normalize(_u.Transform(toWorld)); }
        double3 look = h * Math.Cos(_pitch) + u * Math.Sin(_pitch);
        if (want is double3 w)
        {
            // the head comes upright (through a hatch into a leaning ship, down from space) while the eyes stay on what they look at
            if (double3.Dot(u, w) < 1 - 1e-9)
            {
                double3 n = u + (w - u) * (1 - Math.Exp(-Math.Max(0, dt) / 0.12));
                u = double3.Dot(u, w) < -0.98 || n.LengthSquared() < 1e-6 ? w : double3.Normalize(n);
                if ((u - w).LengthSquared() < 1e-8) u = w;
                h = Flat(look, u) ?? Flat(h, u) ?? Any(u);
                _pitch = Math.Asin(Math.Clamp(double3.Dot(look, u), -1, 1));
            }
            h = Turn(h, u, -dx);
            h = Flat(h, u) ?? Any(u);
            _pitch = Math.Clamp(_pitch - dy, -MaxPitch, MaxPitch);
            look = h * Math.Cos(_pitch) + u * Math.Sin(_pitch);
        }
        else
        {
            double3 right = double3.Normalize(double3.Cross(h, u));
            u = double3.Normalize(double3.Cross(right, look));
            h = Turn(look, u, -dx);
            right = double3.Normalize(double3.Cross(h, u));
            h = double3.Normalize(Turn(h, right, -dy));
            u = double3.Normalize(double3.Cross(right, h));
            _pitch = 0;
            look = h;
        }
        doubleQuat back = toWorld.Inverse();
        _frame = frame; _hw = h; _uw = u; _h = h.Transform(back); _u = u.Transform(back);
        return (look, u);
    }

    private static double3? Flat(double3 v, double3 up)
    {
        v -= up * double3.Dot(v, up);
        return v.LengthSquared() < 1e-6 ? null : double3.Normalize(v);
    }

    private static double3 Any(double3 up) => Flat(new double3(0, 1, 0), up) ?? Flat(new double3(1, 0, 0), up)!.Value;

    /// <summary>v turned about a unit axis (rad, right-handed).</summary>
    public static double3 Turn(double3 v, double3 axis, double a)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        return v * c + double3.Cross(axis, v) * s + axis * double3.Dot(axis, v) * (1 - c);
    }
}
