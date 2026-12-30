using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Modules;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>The launch site's own frame on the planet and the drawing of the transporters, the stands and the road (static objects KJGO_*, tools/starfactory).</summary>
internal static class GroundSite
{
    public static Celestial? Earth => Universe.CurrentSystem?.All.TryGet("Earth", out Astronomical? a) == true ? a as Celestial : null;
    private static double3 _up, _east, _north;
    private static double _r = double.NaN;

    public static bool Ready(out Celestial c)
    {
        c = Earth!;
        if (c == null || StarbasePad.PadCount < 2) return false;
        double r = StarbasePad.SiteRadius(c);
        if (!double.IsFinite(r)) return false;
        if (r != _r || _up.LengthSquared() < 0.5)
        {
            var (lat, lon) = StarbasePad.PadLatLon(0);
            _up = c.GetDirCcfFromLatLon(lat, lon);
            _east = double3.Cross(double3.UnitZ, _up).Normalized();
            _north = double3.Cross(_up, _east);
            _r = r;
        }
        return true;
    }

    /// <summary>The paving the wheels stand on.</summary>
    public static double Paving(double e) => 0.16 + 0.03 * Math.Clamp((-2850 - e) / 60, 0, 1);

    public static double3 Point(double e, double n, double z) => (_up * _r + _east * e + _north * n).Normalized() * (_r + z);

    /// <summary>Up, ahead and to the left at a place, for a heading.</summary>
    public static void Axes(double e, double n, double h, out double3 up, out double3 ahead, out double3 left)
    {
        up = (_up * _r + _east * e + _north * n).Normalized();
        double3 f = _east * Math.Cos(h) + _north * Math.Sin(h);
        ahead = (f - up * double3.Dot(f, up)).Normalized();
        left = double3.Cross(up, ahead);
    }

    public static GPose Read(double3 p, double3 ahead)
    {
        double3 d = p.Normalized();
        double s = _r / double3.Dot(d, _up);
        return new GPose(double3.Dot(d, _east) * s, double3.Dot(d, _north) * s, p.Length() - _r, Math.Atan2(double3.Dot(ahead, _north), double3.Dot(ahead, _east)));
    }

    // ------------------------------------------------------------------ a part's place and its vehicle's
    /// <summary>Where a part of a vehicle is now: its origin, and the heading of its Y axis.</summary>
    public static GPose Of(Vehicle v, Part p)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat q);
        return Read(pos + (p.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(q), new double3(0, 1, 0).Transform(p.Asmb2VehicleAsmb).Transform(q));
    }

    /// <summary>Where a part of a vehicle is in the picture this camera draws now: KSA draws a vehicle where the last step left it, while its state is already where the next one begins.</summary>
    public static GPose Drawn(Vehicle v, Part p, Camera cam, Celestial c)
    {
        doubleQuat back = c.GetCcf2Cce().Inverse(), q = v.Body2Cce.Concatenate(back);
        double3 com = (cam.GetPositionEgo(v) - cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero))).Transform(back);
        return Read(com + (p.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(q), new double3(0, 1, 0).Transform(p.Asmb2VehicleAsmb).Transform(q));
    }

    /// <summary>The ground's radius at the site (m).</summary>
    public static double Radius => _r;

    /// <summary>How far a part's X axis is off the vertical where it stands (rad).</summary>
    public static double Lean(Vehicle v, Part p)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat q);
        double3 up = (pos + (p.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(q)).Normalized(), x = new double3(1, 0, 0).Transform(p.Asmb2VehicleAsmb).Transform(q);
        return Math.Atan2(double3.Cross(x, up).Length(), double3.Dot(x, up));
    }

    /// <summary>Where a vehicle is on the site, null: not near it.</summary>
    public static Pt? Where(Vehicle v)
    {
        if (v.Orbit?.Parent is not Celestial { Id: "Earth" } || !Ready(out _)) return null;
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat _);
        if ((pos - _up * _r).Length() > 13000) return null;
        GPose p = Read(pos, _east);
        return p.Z < 1500 ? new Pt(p.E, p.N) : null;
    }

    /// <summary>A place on the site on the screen.</summary>
    public static bool ToScreen(IGameViewport vp, double e, double n, double z, out float2 at)
    {
        at = default;
        if (!Ready(out Celestial c)) return false;
        Camera cam = vp.GetCamera();
        return Sci.SciFrames.Project(cam, vp, Point(e, n, z).Transform(c.GetCcf2Cce()) + cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero)), out at);
    }

    /// <summary>The vehicle's state (centre of mass, attitude) that puts this part of it upright at a pose.</summary>
    public static void StateFor(Vehicle v, Part p, GPose at, out double3 ccf, out doubleQuat body2Ccf) => StateFor(p, at, v.CenterOfMassAsmb, out ccf, out body2Ccf);

    /// <summary>The same with this centre of mass: the one of the step being computed.</summary>
    public static void StateFor(Part p, GPose at, double3 com, out double3 ccf, out doubleQuat body2Ccf)
    {
        Axes(at.E, at.N, at.H, out double3 up, out double3 ahead, out double3 left);
        body2Ccf = p.Asmb2VehicleAsmb.Inverse().Concatenate(DockJets.FromAxes(up, ahead, left));
        ccf = Point(at.E, at.N, at.Z) + (com - p.PositionVehicleAsmb).Transform(body2Ccf);
    }

    // ------------------------------------------------------------------ drawing
    private static StaticObject? _deck, _bogie, _wheels, _low, _tall, _boost, _road;
    private static bool _asked;
    /// <summary>The pieces are in the parts pack.</summary>
    public static bool HasModels { get { Ask(); return _deck != null && _low != null && _tall != null && _boost != null; } }

    private static void Ask()
    {
        if (_asked) return;
        _asked = true;
        _deck = StaticObject.Find("KJGO_DECK"); _bogie = StaticObject.Find("KJGO_BOGIE"); _wheels = StaticObject.Find("KJGO_WHEELS");
        _low = StaticObject.Find("KJGO_LOW"); _tall = StaticObject.Find("KJGO_TALL"); _boost = StaticObject.Find("KJGO_BOOST"); _road = StaticObject.Find("KJGO_ROAD");
    }

    public const int Lines = 12;
    public const double Pitch = 1.4, Bogie = 0.62, Train = 3.6, WheelR = 0.42, Trail = 0.22;

    /// <summary>How each wheel of a transporter points and has turned.</summary>
    internal sealed class Look { public readonly float[] Steer = new float[Lines * 4], Roll = new float[Lines * 4]; }

    /// <summary>The four rows of wheels, seen from above: ahead and to the left of the middle.</summary>
    public static (double x, double y) WheelAt(int i) => (Pitch * (i / 4 - (Lines - 1) / 2.0), (i % 4 < 2 ? -Train : Train) + (i % 2 == 0 ? -Bogie : Bogie));

    private static doubleQuat _c2e;
    private static double3 _body;

    public static void Draw(IViewport viewport, Celestial c, int frame, GroundYard y, Func<Rig, Look> look, Func<int, GPose> shift)
    {
        Ask();
        if (!Ready(out _)) return;
        Camera cam = viewport.GetCamera();
        _c2e = c.GetCcf2Cce();
        _body = cam.EclToEgo(c.GetPositionEclFromCce(double3.Zero));
        if (_road != null) Put(viewport, frame, _road, _up * _r, _up, _east, _north);
        if (MasseySite.Road is { } road2) Put(viewport, frame, road2, _up * _r, _up, _east, _north);
        MasseySite.Draw(viewport, frame, Near, (o, e, n, z, h) => { Axes(e, n, h, out double3 u, out double3 f, out double3 l); Put(viewport, frame, o, Point(e, n, z), u, f, l); });
        foreach (Stand s in y.Stands)
        {
            StaticObject? o = s.Kind switch { StandKind.Low => _low, StandKind.Tall => _tall, StandKind.Fire => MasseySite.FireStand, StandKind.ShipCryo => MasseySite.ShipStand, StandKind.BoostCryo => MasseySite.BoostStand, _ => _boost };
            if (o == null || !Near(s.E, s.N, 12000)) continue;
            GPose d = shift(s.Id);
            Axes(s.E + d.E, s.N + d.N, s.H + d.H, out double3 u, out double3 f, out double3 l);
            Put(viewport, frame, o, Point(s.E + d.E, s.N + d.N, Paving(s.E) + s.Up + d.Z), u, f, l);
        }
        foreach (Rig r in y.Rigs)
        {
            if (_deck == null || !Near(r.E, r.N, 9000)) continue;
            GPose d = r.Stand >= 0 ? shift(r.Stand) : default;
            Axes(r.E + d.E, r.N + d.N, r.H + d.H, out double3 u, out double3 f, out double3 l);
            double3 o = Point(r.E + d.E, r.N + d.N, Paving(r.E));
            foreach (int k in new[] { -1, 1 }) Put(viewport, frame, _deck, o + u * (r.DeckTop + d.Z) + l * (k * Train), u, f, l);
            if (!Near(r.E, r.N, 700) || _bogie == null || _wheels == null) continue;
            Look w = look(r);
            for (int i = 0; i < Lines * 4; i++)
            {
                var (x, q) = WheelAt(i);
                double a = w.Steer[i], ca = Math.Cos(a), sa = Math.Sin(a), cr = Math.Cos(w.Roll[i]), sr = Math.Sin(w.Roll[i]);
                double3 f1 = f * ca + l * sa, l1 = l * ca - f * sa, g = o + f * x + l * q;
                Put(viewport, frame, _bogie, g, u, f1, l1);
                Put(viewport, frame, _wheels, g + u * WheelR - f1 * Trail, u * cr + f1 * sr, f1 * cr - u * sr, l1);
            }
        }
    }

    private static bool Near(double e, double n, double m)
    {
        double3 p = Point(e, n, 0).Transform(_c2e) + _body;
        return p.Length() < m;
    }

    private static void Put(IViewport viewport, int frame, StaticObject what, double3 at, double3 u, double3 f, double3 l)
    {
        u = u.Transform(_c2e); f = f.Transform(_c2e); l = l.Transform(_c2e);
        double3 o = at.Transform(_c2e) + _body;
        var m = new double4x4(u.X, u.Y, u.Z, 0.0, f.X, f.Y, f.Z, 0.0, l.X, l.Y, l.Z, 0.0, o.X, o.Y, o.Z, 1.0);
        what.UpdateRenderData(viewport, frame, in m);
    }
}
