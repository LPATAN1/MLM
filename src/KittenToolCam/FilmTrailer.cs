using System;
using System.Collections.Generic;
using System.IO;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// The release video's shot lists (user 12-18): KittenJeb's LegTest trailer=... publishes the cues "tr.*" and, in the AppDomain slot
/// "Kitten.FilmTargets", a Func&lt;string, object?&gt; naming who is who: pad0 / pad1 (a point), ship0 / ship1, booster0 / booster1,
/// tower0 / tower1 (vehicles). Three kinds of shot: a drone circling a point, a camera standing on the ground, and the built-in
/// cameras of the hulls (mods/KittenJebParts/cameras.json, the same as KittenCam's). Each shot starts is written to
/// trailer_shots.csv next to this DLL (clock time, cue, shot) for the editor to find it in the recording.
/// </summary>
internal static partial class Film
{
    private const string TargetsKey = "Kitten.FilmTargets";

    private static Shot[] TrailerShots(string cue) => cue switch
    {
        // ~70 s of the two stacks standing (the user's 0-18 s of the song: the camera going round Starbase and both stacks)
        "tr.pad" => new[]
        {
            Around("drone high round Starbase", 16, "mid", radius: 1100, h0: 420, h1: 380, deg0: 200, degPerSec: 5, look: "mid", lookUp: 70, fov: 40),
            Stand("stack 0 from the ground, tilting up", 12, "pad0", dist: 230, az: 150, height: 2, look: "pad0", lookUp0: 0, lookUp1: 90, fov: 58),
            Around("drone close between the towers", 14, "mid", radius: 420, h0: 150, h1: 170, deg0: 60, degPerSec: 7, look: "mid", lookUp: 60, fov: 50),
            Stand("long lens, both stacks", 10, "mid", dist: 3000, az: 120, height: 15, look: "mid", lookUp: 70, fov: 9),
            Around("drone rising", 14, "mid", radius: 650, h0: 40, h1: 380, deg0: 300, degPerSec: 3, look: "mid", lookUp: 60, fov: 45),
            Stand("stack 1 from the ground", 10, "pad1", dist: 260, az: 30, height: 2, look: "pad1", lookUp0: 80, lookUp1: 30, fov: 55),
        },
        // T-10 to the release
        "tr.count" => new[]
        {
            Onboard("pad engines camera", 6, "ship0", "KJGSE_PAD", "Engines 1"),
            Stand("both pads low and wide", 30, "mid", dist: 700, az: 160, height: 3, look: "mid", lookUp: 60, fov: 30),
        },
        // the two ships lifting off (song 18-29 s)
        "tr.liftoff" => new[]
        {
            Stand("both lifting off, low and wide", 13, "mid", dist: 700, az: 160, height: 3, look: "ship0", lookUp: 0, fov: 34),
            Stand("from the ground, following", 14, "mid", dist: 1500, az: 210, height: 5, look: "ship0", fill: 0.22),
            Onboard("booster engines camera", 8, "booster0", "KJV3_BOOSTER_CORE", "Booster engines"),
            Stand("the other one, following", 12, "mid", dist: 1300, az: 100, height: 5, look: "ship1", fill: 0.22),
        },
        "tr.climb" => new[]
        {
            Stand("long lens from Starbase", 15, "mid", dist: 2500, az: 250, height: 10, look: "ship0", fill: 0.18),
            Onboard("booster aft camera", 10, "booster0", "KJV3_BOOSTER_CORE", "Booster aft"),
            Onboard("ship looking up", 8, "ship0", "KJV3_SHIP_CORE", "Ship up"),
            Stand("long lens, the other one", 12, "mid", dist: 2500, az: 60, height: 10, look: "ship1", fill: 0.18),
        },
        // the booster's hot staging camera through the separation (song 39 s)
        "tr.hotstage" => new[]
        {
            // user 12-18: first from the ship's engine bay looking down at the booster, then from the booster at the ship's engines
            Onboard("ship engine bay looking down", 14, "ship0", "KJV3_SHIP_CORE", "Engine bay high 1"),
            Onboard("hot stage camera", 30, "booster0", "KJV3_BOOSTER_CORE", "Hot stage"),
        },
        "tr.boostback" => new[]
        {
            Onboard("grid fin camera", 12, "booster0", "KJV3_BOOSTER_CORE", "Grid fin 1"),
            Onboard("ship engine bay", 10, "ship0", "KJV3_SHIP_CORE", "Engine bay low 1"),
            Onboard("booster looking up", 10, "booster1", "KJV3_BOOSTER_CORE", "Booster up"),
            Onboard("booster engines camera", 10, "booster0", "KJV3_BOOSTER_CORE", "Booster engines"),
        },
        // the boosters coming back to their towers (song 29 s): a high drone over Starbase, held long, then the arms
        "tr.btower" => new[]
        {
            Around("high drone over both towers", 55, "mid", radius: 1400, h0: 650, h1: 600, deg0: 140, degPerSec: 1.2, look: "mid", lookUp: 120, fov: 34),
            Stand("tower 0 from the ground", 16, "pad0", dist: 280, az: 200, height: 4, look: "booster0", lookUp: 0, fov: 48),
            Onboard("tower arms camera", 14, "tower0", "KJGSE_TOWER", "Tower arms"),
            Stand("tower 1 from the ground", 16, "pad1", dist: 280, az: 20, height: 4, look: "booster1", lookUp: 0, fov: 48),
            Onboard("tower top camera", 12, "tower1", "KJGSE_TOWER", "Tower top"),
        },
        // the ships coming home to the arms (song ~42-46 s)
        "tr.shiptower" => new[]
        {
            Around("high drone, ship coming in", 30, "mid", radius: 1300, h0: 600, h1: 500, deg0: 100, degPerSec: 1.5, look: "ship0", lookUp: 0, fov: 30),
            Onboard("aft flap camera", 10, "ship0", "KJV3_SHIP_CORE", "Aft flap right"),
            Onboard("tower arms camera", 18, "tower0", "KJGSE_TOWER", "Tower arms"),
            Stand("tower 0 low, the catch", 25, "pad0", dist: 260, az: 230, height: 3, look: "ship0", lookUp: 0, fov: 45),
            Around("high drone, the second ship", 25, "mid", radius: 1300, h0: 600, h1: 500, deg0: 300, degPerSec: 1.5, look: "ship1", lookUp: 0, fov: 30),
            Stand("tower 1 low, the catch", 25, "pad1", dist: 260, az: 40, height: 3, look: "ship1", lookUp: 0, fov: 45),
        },
        // trailer=ships: the two ships back from 45 km (user 12-18: switch between the flap cameras..., the flips and catches of both
        // seen from far, in perspective, as the drone shots)
        "tr.entry" => new[]
        {
            Onboard("aft flap camera", 12, "ship0", "KJV3_SHIP_CORE", "Aft flap right"),
            Ride("beside, falling belly first", 12, t => (40, 160, 20), fov: 40),
            Onboard("ship looking up", 10, "ship0", "KJV3_SHIP_CORE", "Ship up"),
            Onboard("other aft flap", 10, "ship0", "KJV3_SHIP_CORE", "Aft flap left"),
            Ride("from below", 12, t => (120, -60, -140), fill: 0.35),
            Onboard("engine bay", 8, "ship0", "KJV3_SHIP_CORE", "Engine bay low 1"),
        },
        "tr.approach" => new[]
        {
            Stand("long lens from Starbase", 18, "mid", dist: 1500, az: 250, height: 8, look: "ship0", fill: 0.18),
            Onboard("aft flap camera", 10, "ship0", "KJV3_SHIP_CORE", "Aft flap right"),
            Ride("beside the belly", 12, t => (0, 120, 0), fov: 40),
            Stand("the second ship, long lens", 14, "mid", dist: 1800, az: 120, height: 8, look: "ship1", fill: 0.18),
            Onboard("second ship's flap", 10, "ship1", "KJV3_SHIP_CORE", "Aft flap left"),
        },
        // below 2.5 km: one long far shot with both towers, both flips and both catches, then the arms
        "tr.flips" => new[]
        {
            Stand("far: both towers, both flips and catches", 110, "mid", dist: 1900, az: 250, height: 450, look: "mid", lookUp: 230, fov: 30),
            Onboard("tower arms camera", 15, "tower0", "KJGSE_TOWER", "Tower arms"),
            Stand("tower 1 low", 15, "pad1", dist: 260, az: 40, height: 3, look: "ship1", fov: 45),
            Around("drone round the caught ships", 25, "mid", radius: 700, h0: 250, h1: 300, deg0: 200, degPerSec: 4, look: "mid", lookUp: 90, fov: 40),
        },
        // trailer=dock: the HLS meets the depot, outside only, lit by the Sun (user 12-18). Pair frame: x from the HLS to the depot,
        // y towards the Sun, z the rest; d = their distance
        "tr.dockfar" => new[]
        {
            Pair("wide, the Sun behind us", 25, (t, d) => (-20 + 1.0 * t, 350, 60), "mid", 42),
            Pair("behind the HLS, the depot ahead", 15, (t, d) => (-d / 2 - 90, 25, 18), "depot", 40),
            Pair("round both of them", 25, (t, d) => (0, 240 * Math.Cos(t * 0.06), 240 * Math.Sin(t * 0.06)), "mid", 45),
            Pair("long lens, the Earth below", 15, (t, d) => (100, 1300, -350), "mid", 12),
            Pair("from the depot, the HLS coming", 15, (t, d) => (d / 2 + 70, 35, 30), "hls", 45),
            Pair("against the Sun", 15, (t, d) => (40, -300, 50), "mid", 40),
        },
        "tr.docknear" => new[]
        {
            Pair("side on, the gap closing", 30, (t, d) => (0, 150, 12), "mid", 38),
            Pair("close along the hulls", 15, (t, d) => (-10, 45, 25), "mid", 62),
            Pair("from above", 15, (t, d) => (0, 40, 170), "mid", 45),
            Pair("side on, the other way", 30, (t, d) => (0, 150, -20), "mid", 38),
        },
        "tr.docked" => new[]
        {
            Pair("round the joined ships", 30, (t, d) => (60 * Math.Sin(t * 0.04), 200 * Math.Cos(t * 0.05), 200 * Math.Sin(t * 0.05)), "mid", 42),
            Pair("pulling back", 30, (t, d) => (0, 90 + 20 * t, 20 + 6 * t), "mid", 45),
            Pair("against the Sun, together", 20, (t, d) => (30, -260, 40), "mid", 40),
        },
        _ => Array.Empty<Shot>(),
    };

    // ------------------------------------------------------------------ who is who (KittenJeb)

    private static object? TargetObj(string name)
    {
        if (AppDomain.CurrentDomain.GetData(TargetsKey) is not Func<string, object?> f) return null;
        if (name == "mid")
        {
            object? a = f("pad0"), b = f("pad1");
            return a is double3 pa && b is double3 pb ? (pa + pb) * 0.5 : a ?? b;
        }
        return f(name);
    }

    private static Vehicle? TargetVehicle(string name) => name == "me" ? Program.ControlledVehicle : TargetObj(name) is Vehicle v && !v.IsDisposed ? v : null;

    /// <summary>A named point (Ecl) for the camera to look at: a vehicle's centre of mass or a pad.</summary>
    private static double3? TargetPoint(string name) => TargetObj(name) switch
    {
        Vehicle v when !v.IsDisposed => Frames.LookPoint(v, true),
        double3 p => p,
        _ => null,
    };

    // ------------------------------------------------------------------ shot kinds

    /// <summary>A drone circling a point at `radius` m, from h0 to h1 m over the ground in the shot, looking at a target lifted by lookUp m.</summary>
    private static Shot Around(string name, double secs, string anchor, double radius, double h0, double h1, double deg0, double degPerSec,
                               string look, double lookUp, float fov)
        => new(name, secs, v => (Pose((vv, t) =>
        {
            IParentBody b = Frames.Body(vv)!;
            double3 centre = TargetPoint(anchor) ?? vv.GetPositionEcl();
            double h = h0 + (h1 - h0) * Math.Clamp(t / secs, 0, 1);
            double3 pos = GroundAt(b, centre, radius, deg0 + degPerSec * t, h);
            return LookFrom(b, pos, TargetPoint(look) ?? centre, lookUp, fov);
        }), true));

    /// <summary>A camera standing on the ground `dist` m from a point at an azimuth (degrees from north, turning east), looking at a
    /// target (vehicle or point) lifted from lookUp0 to lookUp1 m over the shot; framed by a field of view or by how much of the
    /// picture the target vehicle fills.</summary>
    private static Shot Stand(string name, double secs, string anchor, double dist, double az, double height, string look,
                              double lookUp = 0, double? lookUp0 = null, double? lookUp1 = null, double fill = 0, float fov = 50)
        => new(name, secs, v =>
        {
            IParentBody b = Frames.Body(v)!;
            double3 centre = TargetPoint(anchor) ?? v.GetPositionEcl();
            double3 ccf = Frames.EclToCcf(b, GroundAt(b, centre, dist, az, height));
            return (Pose((vv, t) =>
            {
                double3 pos = Frames.CcfToEcl(b, ccf);
                double k = Math.Clamp(t / secs, 0, 1);
                double up = lookUp0.HasValue ? lookUp0.Value + ((lookUp1 ?? lookUp0.Value) - lookUp0.Value) * k : lookUp;
                double3 target = TargetPoint(look) ?? centre;
                var p = LookFrom(b, pos, target, up, fov);
                if (fill > 0 && TargetVehicle(look) is Vehicle tv) p.fov = FillFov(tv, (target - pos).Length(), fill);
                return p;
            }), true);
        });

    /// <summary>One of the hulls' built-in cameras (cameras.json: part template, name): the main view sits in it and moves with it.</summary>
    private static Shot Onboard(string name, double secs, string who, string partId, string camName)
        => new(name, secs, v => (Pose((vv, t) =>
        {
            Vehicle? host = TargetVehicle(who);
            if (host != null && BuiltinPose(host, partId, camName) is { } bp) return bp;
            // the camera is gone (vehicle lost, part not found): ride behind the pilot's vehicle instead
            var (o, f, r, u) = Track(vv);
            double3 pos = o - f * 180 + u * 30;
            return (pos, Frames.Normalize(o - pos), u, 45f);
        }), false)) { Follow = () => TargetVehicle(who) };

    private static double3 _pairX = new(1, 0, 0);

    /// <summary>Riding with the HLS and the depot: offsets (along HLS->depot, towards the Sun, the rest) from their midpoint against
    /// real seconds and their distance, looking at "mid", "hls" or "depot"; the Earth's up as the picture's up.</summary>
    private static Shot Pair(string name, double secs, Func<double, double, (double a, double b, double c)> at, string look, float fov)
        => new(name, secs, v => (Pose((vv, t) =>
        {
            IParentBody body = Frames.Body(vv)!;
            Vehicle h = TargetVehicle("hls") ?? vv;
            Vehicle dp = TargetVehicle("depot") ?? h;
            double3 ph = Frames.LookPoint(h, true), pd = Frames.LookPoint(dp, true);
            double d = (pd - ph).Length();
            if (d > 1) _pairX = Frames.Normalize(pd - ph);
            else if (TargetObj("axis") is double3 ax && ax.LengthSquared() > 0.5) _pairX = ax;
            double3 mid = (ph + pd) * 0.5;
            double3 sun = TargetPoint("sun") is double3 sp ? Frames.Normalize(sp - mid) : Frames.Up(body, mid);
            double3 y = Frames.PerpendicularTo(sun, _pairX);
            double3 z = Frames.Normalize(double3.Cross(_pairX, y));
            var (a, b, c) = at(t, d);
            double3 pos = mid + _pairX * a + y * b + z * c;
            double3 tgt = look == "hls" ? ph : look == "depot" ? pd : mid;
            return (pos, Frames.Normalize(tgt - pos), Frames.PerpendicularTo(Frames.Up(body, mid), Frames.Normalize(tgt - pos)), fov);
        }), false)) { Follow = () => TargetVehicle("hls") };

    private static (double3 pos, double3 fwd, double3 up, float fov) LookFrom(IParentBody b, double3 pos, double3 target, double lookUp, float fov)
    {
        double3 tgt = target + Frames.Up(b, target) * lookUp;
        return (pos, Frames.Normalize(tgt - pos), Frames.Up(b, pos), fov);
    }

    /// <summary>A point `dist` m from `centre` at an azimuth, `height` m over the full-resolution terrain.</summary>
    private static double3 GroundAt(IParentBody b, double3 centre, double dist, double azDeg, double height)
    {
        var (e, n, _) = Frames.Enu(b, centre);
        double a = azDeg * Math.PI / 180;
        double3 p = centre + (n * Math.Cos(a) + e * Math.Sin(a)) * dist;
        return p + Frames.Up(b, p) * (height - HeightAccurate(b, p));
    }

    // ------------------------------------------------------------------ the hulls' cameras (same file and maths as KittenCam)

    private sealed record Cam(string Name, double3 Pos, double3 Fwd, double3 Up, float Fov);
    private static Dictionary<string, List<Cam>>? _cams;

    private static Dictionary<string, List<Cam>> Cams()
    {
        if (_cams != null) return _cams;
        _cams = new Dictionary<string, List<Cam>>();
        try
        {
            string dllDir = Path.GetDirectoryName(typeof(Film).Assembly.Location) ?? ".";
            string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "cameras.json");
            if (!File.Exists(path)) { Log.Info($"film: no {path}"); return _cams; }
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            foreach (var part in doc.RootElement.EnumerateObject())
                foreach (var c in part.Value.EnumerateArray())
                {
                    static double3 V(System.Text.Json.JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());
                    string host = c.TryGetProperty("host", out var h) ? h.GetString() ?? part.Name : part.Name;
                    if (!_cams.TryGetValue(host, out var list)) _cams[host] = list = new List<Cam>();
                    list.Add(new Cam(c.GetProperty("name").GetString() ?? "", V(c.GetProperty("pos")), V(c.GetProperty("fwd")), V(c.GetProperty("up")),
                                     c.TryGetProperty("fov", out var fv) ? (float)fv.GetDouble() : 60));
                }
        }
        catch (Exception ex) { Log.Info($"film: cameras.json: {ex.Message}"); }
        return _cams;
    }

    private static (double3, double3, double3, float)? BuiltinPose(Vehicle vehicle, string partId, string camName)
    {
        if (!Cams().TryGetValue(partId, out var list)) return null;
        Cam? cam = list.Find(c => c.Name == camName);
        if (cam == null) return null;
        foreach (Part part in vehicle.Parts.Parts)
        {
            if ((part.Template?.Id ?? part.Id) != partId) continue;
            doubleQuat part2Cce = part.Asmb2VehicleAsmb.Concatenate(vehicle.Asmb2Cce);
            double3 at = vehicle.GetPositionEcl() + vehicle.PosAsmbToBody(part.PositionVehicleAsmb + cam.Pos.Transform(part.Asmb2VehicleAsmb)).Transform(vehicle.Body2Cce);
            return (at, cam.Fwd.Transform(part2Cce), cam.Up.Transform(part2Cce), cam.Fov);
        }
        return null;
    }

    // ------------------------------------------------------------------ the shot log for the editor

    private static void ShotLog(Shot s)
    {
        if (_cue == null || !_cue.StartsWith("tr.", StringComparison.Ordinal)) return;
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(typeof(Film).Assembly.Location) ?? ".", "trailer_shots.csv");
            if (!File.Exists(path)) File.WriteAllText(path, "clock,cue,shot,planned_seconds\n");
            File.AppendAllText(path, FormattableString.Invariant($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff},{_cue},{s.Name},{s.Seconds:0}\n"));
        }
        catch { }
    }
}
