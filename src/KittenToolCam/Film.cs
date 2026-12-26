using System;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// The shot list for a filmed flight (user 10-29: the HLS landing from lunar orbit recorded with OBS, every camera
/// automatic). KittenJeb's LegTest film=1 publishes the flight's stage in the AppDomain slot "Kitten.FilmCue" (orbit,
/// turn, brake, descent, landingburn, terminal, landed, done); each stage has its own shots, cut in turn, a new stage
/// cuts at once. Two kinds of shot: riding with the vehicle (offsets along its track: forward, right, up) and fixed to
/// the ground near the landing site. While a cue is up our window is not drawn; at "done" the normal view comes back.
/// </summary>
internal static partial class Film
{
    private const string CueKey = "Kitten.FilmCue";

    private sealed record Shot(string Name, double Seconds, Func<Vehicle, (Director.ScriptPose pose, bool ground)> Make)
    {
        /// <summary>What the camera follows (precision far from the pilot's vehicle); null: the body or the vehicle as before.</summary>
        public Func<IFollowable?>? Follow { get; init; }
    }

    private static string? _cue;
    private static Shot[] _list = Array.Empty<Shot>();
    private static int _index;
    private static double _shotAt;
    private static bool _touchdownHeld;
    private static double3 _siteCcf;
    private static bool _siteKnown;
    private static double3 _track;

    private static double Now => Environment.TickCount64 / 1000.0;

    public static bool On => _cue != null && _cue != "done" && _cue != "tr.wait";

    public static void Update()
    {
        string? cue = AppDomain.CurrentDomain.GetData(CueKey) as string;
        if (cue == null) return;
        Vehicle? v = Program.ControlledVehicle;
        if (v == null) return;
        RememberSite(v);
        if (cue != _cue)
        {
            _cue = cue;
            Log.Info($"FILM cue {cue}");
            if (cue == "done") { Director.Stop(); return; }
            _list = ShotsFor(cue);
            _index = -1;
            _touchdownHeld = false;
            if (_list.Length == 0) { Director.Stop(); return; }
            Cut(v);
            return;
        }
        if (cue == "done" || _list.Length == 0) return;
        // the last metres of the terminal descent: one wide shot from the ground, held through the contact
        if (cue == "terminal" && !_touchdownHeld && Frames.Body(v) is IParentBody b && Frames.HeightAboveGround(b, v.GetPositionEcl()) < 45)
        {
            _touchdownHeld = true;
            Begin(v, TouchdownShot);
            return;
        }
        if (_touchdownHeld) return;
        if (Now - _shotAt > _list[_index].Seconds) Cut(v);
        // the trailer: a stage split hands the pilot's vehicle over and stops the shot - it goes on where it was
        else if (!Director.Active) { if (cue.StartsWith("tr.", StringComparison.Ordinal)) Begin(v, _list[_index], Now - _shotAt); else Cut(v); }
    }

    private static void Cut(Vehicle v)
    {
        _index = (_index + 1) % _list.Length;
        Begin(v, _list[_index]);
    }

    private static void Begin(Vehicle v, Shot s, double resumeAt = 0)
    {
        _shotAt = Now - resumeAt;
        try
        {
            var (pose, ground) = s.Make(v);
            Director.StartScript($"{_cue}/{s.Name}", pose, ground, s.Follow?.Invoke(), resumeAt);
            if (resumeAt == 0) ShotLog(s);
        }
        catch (Exception ex) { Log.Debug($"film shot {s.Name}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ the shot lists

    private static Shot[] ShotsFor(string cue) => cue switch
    {
        "orbit" => new[]
        {
            Ride("establish", 14, t => (-600 + 8 * t, -1500, 250), fill: 0.30),
            Ride("over the top", 12, t => (-60 + 4 * t, 40, 260), fill: 0.35),
            Ride("low ahead", 12, t => (320 - 3 * t, 90, -40), fill: 0.40),
            Circle("around", 16, radius: 140, height: 25, deg0: 200, degPerSec: 7, fov: 50),
            Ride("chase", 12, t => (-170, 15, 30), fov: 42),
            Ride("sun side", 12, t => (80 + 4 * t, -220, 60), fill: 0.40),
        },
        "turn" => new[]
        {
            Ride("turning wide", 20, t => (-250, 180, 70), fill: 0.45),
            Ride("turning close", 15, t => (60, 70, 20), fov: 55),
            Ride("waiting ahead", 60, t => (500 - 2 * t, -60, -60), fill: 0.30),
        },
        "brake" => new[]
        {
            Ride("ignition side", 15, t => (0, 260, 20), fill: 0.30),
            Ride("plume ahead", 12, t => (900, 120, 60), fill: 0.25),
            Ride("burn from above", 14, t => (0, 60, 350), fill: 0.30),
            Ride("along the hull", 12, t => (-50, 30, 18), fov: 62, look: t => (60, 0, 0)),
            Ride("long lens", 14, t => (-400 + 10 * t, -2500, 400), fill: 0.20),
            Onboard("engines camera", 10, "me", "KJHLS_TANK", "Engines"),
            Ride("chase low", 12, t => (-200, -40, -25), fill: 0.35),
            Circle("around the burn", 18, radius: 220, height: 30, deg0: 30, degPerSec: 4, fov: 45),
        },
        "descent" => new[]
        {
            Ground("from the ground, far", 25, dist: 600, azDeg: 30, height: 3, fill: 0.20),
            Ride("looking down", 12, t => (0, 30, 80), fov: 60, look: t => (0, 0, -1500)),
            Ground("from the ground", 30, dist: 250, azDeg: 150, height: 3, fill: 0.30),
        },
        "landingburn" => new[]
        {
            Ground("ground low", 16, dist: 180, azDeg: 60, height: 2, fill: 0.35),
            Ride("beside it", 10, t => (0, 120, -10), fov: 45),
            Ground("ground low 2", 16, dist: 150, azDeg: 240, height: 2, fill: 0.35),
        },
        "terminal" => new[]
        {
            Ground("wide A", 18, dist: 110, azDeg: 0, height: 2.5, fov: 40),
            Ride("the legs", 12, t => (25, 30, -15), fov: 55, look: t => (0, 0, -15)),
            Onboard("touchdown camera", 10, "me", "KJHLS_TANK", "Touchdown 1"),
            Ground("wide B", 15, dist: 90, azDeg: 120, height: 2, fill: 0.50),
            Ride("from above", 12, t => (-20, 40, 70), fov: 55),
            Ground("wide C", 15, dist: 140, azDeg: 240, height: 3, fill: 0.35),
        },
        "landed" => new[]
        {
            Ground("settling", 14, dist: 95, azDeg: 60, height: 2, fov: 38),
            GroundCircle("walk around", 30, radius: 90, height: 4, deg0: 60, degPerSec: 3, fov: 45),
            Ground("hero", 20, dist: 60, azDeg: 200, height: 1.5, fov: 50, lookUp: 6),
            Onboard("hull camera", 10, "me", "KJHLS_TANK", "Hull"),
            Ground("alone on the Moon", 30, dist: 450, azDeg: 300, height: 4, fill: 0.25),
        },
        _ when cue.StartsWith("tr.", StringComparison.Ordinal) => TrailerShots(cue),
        _ => Array.Empty<Shot>(),
    };

    private static readonly Shot TouchdownShot = Ground("touchdown", 1e9, dist: 95, azDeg: 60, height: 2, fov: 38);

    // ------------------------------------------------------------------ shot kinds

    /// <summary>Riding with the vehicle: offsets (forward along its track, right, up) in metres against real seconds;
    /// framed by a fixed field of view or by how much of the picture the vehicle fills.</summary>
    private static Shot Ride(string name, double secs, Func<double, (double f, double r, double u)> at, double fill = 0, float fov = 50,
                             Func<double, (double f, double r, double u)>? look = null)
        => new(name, secs, v => (Pose((vv, t) =>
        {
            var (o, f, r, u) = Track(vv);
            var (a, b, c) = at(t);
            double3 pos = o + f * a + r * b + u * c;
            pos = KeepClear(vv, pos, 3);
            double3 target = o;
            if (look != null) { var (la, lb, lc) = look(t); target = o + f * la + r * lb + u * lc; }
            return (pos, Frames.Normalize(target - pos), u, fill > 0 ? FillFov(vv, (o - pos).Length(), fill) : fov);
        }), false));

    /// <summary>Riding with the vehicle on a circle around it (degrees from straight ahead, turning to the right).</summary>
    private static Shot Circle(string name, double secs, double radius, double height, double deg0, double degPerSec, float fov)
        => Ride(name, secs, t =>
        {
            double a = (deg0 + degPerSec * t) * Math.PI / 180;
            return (Math.Cos(a) * radius, Math.Sin(a) * radius, height);
        }, fov: fov);

    /// <summary>A camera standing on the ground: `dist` metres from the landing site at an azimuth (degrees from north,
    /// turning east), `height` metres up, looking at the vehicle.</summary>
    private static Shot Ground(string name, double secs, double dist, double azDeg, double height, double fill = 0, float fov = 50, double lookUp = 0)
        => new(name, secs, v =>
        {
            double3 ccf = GroundPoint(v, dist, azDeg, height);
            return (Pose((vv, t) => GroundPose(vv, ccf, fill, fov, lookUp)), true);
        });

    /// <summary>On the ground, walking a circle around the landing site.</summary>
    private static Shot GroundCircle(string name, double secs, double radius, double height, double deg0, double degPerSec, float fov)
        => new(name, secs, v => (Pose((vv, t) => GroundPose(vv, GroundPoint(vv, radius, deg0 + degPerSec * t, height), 0, fov, 4)), true));

    private static Director.ScriptPose Pose(Director.ScriptPose p) => p;

    private static (double3, double3, double3, float) GroundPose(Vehicle v, double3 ccf, double fill, float fov, double lookUp)
    {
        IParentBody b = Frames.Body(v)!;
        double3 pos = Frames.CcfToEcl(b, ccf);
        double3 o = v.GetPositionEcl();
        double3 u = Frames.Up(b, pos);
        double3 target = o + Frames.Up(b, o) * lookUp;
        return (pos, Frames.Normalize(target - pos), u, fill > 0 ? FillFov(v, (o - pos).Length(), fill) : fov);
    }

    /// <summary>A ground point (CCF, turning with the body) near the landing site, `height` m over the real terrain.</summary>
    private static double3 GroundPoint(Vehicle v, double dist, double azDeg, double height)
    {
        IParentBody b = Frames.Body(v)!;
        double3 site = _siteKnown ? Frames.CcfToEcl(b, _siteCcf) : v.GetPositionEcl();
        var (e, n, _) = Frames.Enu(b, site);
        double a = azDeg * Math.PI / 180;
        double3 p = site + (n * Math.Cos(a) + e * Math.Sin(a)) * dist;
        double3 up = Frames.Up(b, p);
        p += up * (height - HeightAccurate(b, p));
        return Frames.EclToCcf(b, p);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The vehicle's look point and its track frame: forward along the horizontal motion (kept from before when
    /// it is slow), right, local up.</summary>
    private static (double3 o, double3 f, double3 r, double3 u) Track(Vehicle v)
    {
        double3 o = Frames.LookPoint(v, true);
        IParentBody? b = Frames.Body(v);
        double3 u = b != null ? Frames.Up(b, o) : new double3(0, 0, 1);
        double3 vel = b != null && Frames.HeightAboveGround(b, o) < 100_000 ? Frames.SurfaceVelocity(v) : Frames.OrbitalVelocity(v);
        double3 h = vel - u * double3.Dot(vel, u);
        if (h.Length() > 5) _track = Frames.Normalize(h);
        if (_track.LengthSquared() < 0.5) _track = Frames.PerpendicularTo(Frames.BodyAxes(v).y, u);
        double3 f = Frames.PerpendicularTo(_track, u);
        double3 r = Frames.Normalize(double3.Cross(f, u));
        return (o, f, r, u);
    }

    private static float FillFov(Vehicle v, double dist, double fill)
    {
        double radius = Math.Max(v.BoundingSphereRadiusBody, 1);
        double fov = 2 * Math.Atan(radius / (Math.Max(dist, 1) * fill)) * 180 / Math.PI;
        return (float)Math.Clamp(fov, 1.0, 80.0);
    }

    private static double3 KeepClear(Vehicle v, double3 pos, double clearance)
    {
        if (Frames.Body(v) is not IParentBody b) return pos;
        double h = HeightAccurate(b, pos);
        return h >= clearance ? pos : pos + Frames.Up(b, pos) * (clearance - h);
    }

    /// <summary>Height over the full-resolution terrain (the coarse one put ground cameras under the surface).</summary>
    private static double HeightAccurate(IParentBody b, double3 ecl)
    {
        try
        {
            if (b is Celestial c)
            {
                double3 dirCci = Frames.Normalize(ecl - b.GetPositionEcl()).Transform(b.GetCce2Cci());
                return (ecl - b.GetPositionEcl()).Length() - b.MeanRadius - Math.Max(c.GetTerrainHeightFromDirCci(dirCci, accurate: true), 0);
            }
        }
        catch { }
        return Frames.HeightAboveGround(b, ecl);
    }

    /// <summary>The landing site, kept once known (KittenJeb's LAND site; LAND lets it go after the landing).</summary>
    private static void RememberSite(Vehicle v)
    {
        if (Frames.Body(v) is not IParentBody b) return;
        if (Compat.KittenJebLandingSite(v, b, out double3 site))
        {
            _siteCcf = Frames.EclToCcf(b, site);
            _siteKnown = true;
        }
    }
}
