using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Sci;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;
using Read = KittenJeb.Game.BigSats.Scope.Read;

namespace KittenJeb.Game.BigSats;

/// <summary>
/// The telescopes at work (user 01-01-2027: "los telescopios funcionarian de verdad, podrian apuntar a planetas, escanearlos"): where each looks, whether it can see it, its craft turned that way, its
/// picture, and what it has learnt. What it tells of a world's air is KSA's own: the gases, the pressure and the temperatures a craft would meet there.
/// </summary>
internal static class ScopeOps
{
    /// <summary>What one is set to, kept with the satellite (BigBook.Flown).</summary>
    public sealed class Set
    {
        public string At { get; set; } = "";
        /// <summary>Metres from the top of the picture to its foot; where its middle is.</summary>
        public double Tall { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        /// <summary>Down: the place it holds, degrees; NaN cannot be kept in a file, so Held says whether there is one.</summary>
        public double Lat { get; set; }
        public double Lon { get; set; }
        public bool Held { get; set; }
        /// <summary>The name of the place it holds (Places), "": a spot found by hand.</summary>
        public string Place { get; set; } = "";
        /// <summary>The reading under way (Read), -1: none; the seconds of clear sight it has.</summary>
        public int Job { get; set; } = -1;
        public double Got { get; set; }
    }

    internal sealed class State { public string Why = ""; public bool Clear, Hidden; public double Sun, Lit, Far, Err = double.NaN, High; public bool Dark; public double T = double.NaN, Change = double.NaN, Turn = double.NaN; }
    private static readonly Dictionary<BigBook.Flown, State> _states = new();
    public static State Of(BigBook.Flown f) { if (!_states.TryGetValue(f, out var s)) _states[f] = s = new State(); return s; }

    public static Vehicle? Craft(BigBook.Flown f) => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(f.Vehicle, out Astronomical a) && a is Vehicle { IsDisposed: false } v ? v : null;
    public static Scope.Glass? Glass(BigBook.Flown f) => BigBook.Of(f.Name) is { } m ? Scope.Of(m.K) : null;
    /// <summary>Those that are open and can look at something, and are still there.</summary>
    public static List<BigBook.Flown> All() => Money.S.Big is { } s ? s.Flown.Where(f => f.Open && Glass(f) != null && Craft(f) != null).ToList() : new();
    public static bool Any => Money.S.Big is { } s && s.Flown.Exists(f => f.Open && Glass(f) != null);

    // ------------------------------------------------------------------ the worlds
    public const double Smallest = 220e3;
    private static List<Celestial>? _worlds; private static object? _worldsOf;
    public static List<Celestial> Worlds()
    {
        if (_worlds != null && ReferenceEquals(_worldsOf, Universe.CurrentSystem)) return _worlds;
        _worldsOf = Universe.CurrentSystem;
        string[] first = { "Luna", "Mars", "Venus", "Mercury", "Jupiter", "Io", "Europa", "Ganymede", "Callisto", "Saturn", "Titan", "Uranus", "Neptune", "Triton", "Pluto" };
        int At(string id) { int i = Array.IndexOf(first, id); return i < 0 ? 99 : i; }
        return _worlds = Universe.CurrentSystem == null ? new() : Enumerable.Where(Listed(), c => c.MeanRadius >= Smallest && c.IsBillboarded()).OrderBy(c => At(c.Id)).ThenByDescending(c => c.MeanRadius).ToList();
    }
    private static List<Celestial> Listed() { var l = new List<Celestial>(); foreach (Celestial c in Universe.CurrentSystem!.All.OfType<Celestial>()) l.Add(c); return l; }
    public static Celestial? World(string id) => Worlds().FirstOrDefault(c => c.Id == id);
    public static string NameOf(string id) => id == "Luna" ? "the Moon" : id == "Earth" ? "the Earth" : id;
    /// <summary>What this one can be pointed at.</summary>
    public static IEnumerable<Celestial> Targets(BigBook.Flown f) { var g = Glass(f); var home = Craft(f)?.Orbit?.Parent as Celestial; return g == null ? Array.Empty<Celestial>() : g.Down ? home != null ? new[] { home } : Array.Empty<Celestial>() : Worlds().Where(c => c != home); }

    public static double Whole(Celestial c) => c.MeanRadius * 2.5;
    public static (double least, double most) Zoom(BigBook.Flown f, Celestial c) => Glass(f) is not { } g ? (1, 1) : g.Down ? (g.Closest, Math.Max(g.Closest * 4, 1.1 * Math.Max(1e5, Craft(f)?.Orbit?.PeriapsisAltitude ?? 3e5))) : (Solid(c) ? g.Closest : .02 * c.MeanRadius, Whole(c));
    /// <summary>It has a ground to look at.</summary>
    private static bool Solid(Celestial c) { try { return c.HasTerrainHeightmap; } catch { return false; } }

    public static void Point(BigBook.Flown f, Celestial c)
    {
        var s = f.Look ??= new Set();
        // KSA's flight computer would fight the wheels with the thrusters
        if (Craft(f) is { } v && v.FlightComputer.AttitudeMode != FlightComputerAttitudeMode.Manual) v.SetEnum(FlightComputerAttitudeMode.Manual);
        if (s.At == c.Id) return;
        (s.At, s.X, s.Y, s.Job, s.Got, s.Held, s.Place) = (c.Id, 0, 0, -1, 0, false, "");
        s.Tall = Zoom(f, c).most; Of(f).Turn = double.NaN;
        Log.Info($"SCOPE {f.Name}: to {c.Id}");
    }
    public static void Rest(BigBook.Flown f) { if (f.Look == null) return; f.Look = null; if (Craft(f) is { } v) _aims.TryRemove(v, out _); Log.Info($"SCOPE {f.Name}: at rest"); }
    public static void Start(BigBook.Flown f, Read what) { if (f.Look is not { At.Length: > 0 } s) return; (s.Job, s.Got) = s.Job == (int)what ? (-1, 0) : ((int)what, 0); Of(f).T = double.NaN; Log.Info($"SCOPE {f.Name}: {(s.Job < 0 ? "stops reading" : "reads the " + Scope.ReadNames[(int)what] + " of " + s.At)}"); }

    // ------------------------------------------------------------------ what is known
    public static int Known(string body, Read what) => Money.S.Big is { } s && s.Known.TryGetValue(body, out var k) && k.Length > (int)what ? k[(int)what] : 0;
    private static void Learn(string body, Read what, int grade, string by)
    {
        int had = Known(body, what);
        double pts = Scope.Worth(body, what, grade) - (had > 0 ? Scope.Worth(body, what, had) : 0);
        var s = BigBook.S;
        if (!s.Known.TryGetValue(body, out var k) || k.Length < 4) s.Known[body] = k = new int[4];
        k[(int)what] = Math.Max(had, grade);
        KittenJeb.Game.Base.Research.Invalidate();
        Log.Info($"SCOPE {by}: the {Scope.ReadNames[(int)what]} of {body} read, grade {grade} (had {had}), {Math.Max(0, pts):0} points");
        if (pts > 0) SciLedger.Add(pts, $"{by}, the {Scope.ReadNames[(int)what]} of {NameOf(body)}");
        Money.Say(pts > 0 ? $"{by}: the {Scope.ReadNames[(int)what]} of {NameOf(body)} is read, {pts:#,0} points for the laboratories." : $"{by}: the {Scope.ReadNames[(int)what]} of {NameOf(body)} read again, nothing new.");
    }
    /// <summary>The laboratories go faster for what is known of the Moon and of Mars: 5 % each for its map and its air.</summary>
    public static double LabBonus => Bonus(Known);
    internal static double Bonus(Func<string, Read, int> known) { double b = 1; foreach (string w in new[] { "Luna", "Mars" }) foreach (Read r in new[] { Read.Map, Read.Air }) if (known(w, r) > 0) b += .05; return b; }

    // ------------------------------------------------------------------ every quarter of a second
    private static double _lookAt; private static object? _of;
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _lookAt || Universe.CurrentSystem == null || Program.IsEditorOpen) return;
        _lookAt = wall + 0.25;
        if (!ReferenceEquals(_of, Money.S.Big)) { _of = Money.S.Big; _skip = null; _sunFree.Clear(); _states.Clear(); _aims.Clear(); KittenJeb.Game.Base.Research.Invalidate(); }
        if (Money.S.Big is not { } all) return;
        double now = KsaBridge.Now;
        foreach (var f in all.Flown) if (f.Open && f.Look is { At.Length: > 0 } s && Craft(f) is { } v && World(s.At) is { } c) try { One(f, s, v, c, now); } catch (Exception ex) { Log.Debug($"scope {f.Name}: {ex.Message}"); }
        RunSkip();
    }
    private static readonly Dictionary<string, double> _sunFree = new();
    /// <summary>Seconds until this world is clear of the Sun, seen from "home". Looked for once: where the worlds will be does not change.</summary>
    public static double SunFree(Celestial home, Celestial c, double now)
    {
        string key = home.Id + ">" + c.Id;
        if (_sunFree.TryGetValue(key, out double at) && at > now && at - now < 1100 * 86400.0) return at - now;
        double wait = double.PositiveInfinity;
        try { if (Universe.WorldSun is { } sun) { double3 s = sun.GetPositionEcl(); var t0 = Universe.GetElapsedTime(); wait = Scope.SunClear(dt => Scope.SunOff(home.GetPositionEcl(t0 + dt), c.GetPositionEcl(t0 + dt), s)); } } catch (Exception ex) { Log.Debug($"scope sun: {ex.Message}"); }
        _sunFree[key] = double.IsFinite(wait) ? now + wait : now + 9e7;
        return wait;
    }

    // ------------------------------------------------------------------ the wait for a clear sight (user 01-01-2027: "sale todo el rato lo de earth is in the way": 37 of every 90 minutes at 300 km)
    private static BigBook.Flown? _skip; private static string _skipAt = ""; private static double _skipSet; private static int _skipJob = -1;
    public static bool Skipping(BigBook.Flown f, bool reading) => ReferenceEquals(_skip, f) && _skipJob >= 0 == reading;
    /// <summary>Time runs fast until it sees its world. "": it does; or why not.</summary>
    public static string Skip(BigBook.Flown f)
    {
        if (Skipping(f, false)) { EndSkip("stopped"); return ""; }
        if (!Of(f).Hidden || !(Of(f).Change < 1e6) || f.Look is not { } s) return "nothing to wait for";
        if (Busy() is { Length: > 0 } no) return no;
        (_skip, _skipAt, _skipSet, _skipJob) = (f, s.At, Universe.GetSimulationSpeed(), -1); Log.Info($"SCOPE {f.Name}: time runs until it sees {s.At}, {Dur.Of(Of(f).Change)}");
        return "";
    }
    /// <summary>Time runs fast until the reading under way is done. "": it does; or why not.</summary>
    public static string Run(BigBook.Flown f)
    {
        if (Skipping(f, true)) { EndSkip("stopped"); return ""; }
        if (f.Look is not { Job: >= 0 } s) return "nothing is being read";
        if (Busy() is { Length: > 0 } no) return no;
        if (Of(f).Sun < Scope.SunGuard && Glass(f)?.Down == false) return "it is too near the Sun to be read";
        (_skip, _skipAt, _skipSet, _skipJob) = (f, s.At, Universe.GetSimulationSpeed(), s.Job); Log.Info($"SCOPE {f.Name}: time runs until the {Scope.ReadNames[s.Job]} of {s.At} is read");
        return "";
    }
    private static double ToRead(BigBook.Flown f) => f.Look is { } s && Array.Find(Glass(f)?.Tools ?? Array.Empty<Scope.Tool>(), t => (int)t.What == s.Job) is { } tool ? tool.Hours * 3600 - s.Got : 0;
    /// <summary>Nobody's flight is hurried for a picture.</summary>
    private static string Busy()
    {
        if (WarpPilot.Launching() || WarpPilot.BoosterFlying()) return "not now, one of ours is launching or landing";
        if (HlsTrip.Active || ConstellationPlanner.WarpingToWindow || Universe.IsAutoWarpActive) return "not now, time is being run for another flight";
        foreach (var m in RendezvousMission.Missions()) if (m.Ph is not (RendezvousMission.Phase.Done or RendezvousMission.Phase.Failed)) return "not now, a ship is on its way to another";
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (!v.IsDisposed && (Autopilots.TryGet(v, out var ap) && ap is { DriverKind: not DriverKind.None } || Payload.PayloadDeploy.IsRunning(v) || VehicleControl.EngineOn(v) && VehicleControl.Throttle(v) > 0)) return $"not now, {v.Id} is being flown";
        return "";
    }
    private static void EndSkip(string why) { Log.Info($"SCOPE {_skip?.Name}: the wait is over, {why}"); _skip = null; Universe.SetSimulationSpeed(1, false); }
    private static void RunSkip()
    {
        if (_skip is not { } f) return;
        double speed = Universe.GetSimulationSpeed();
        if (Math.Abs(speed - _skipSet) > .5) { Log.Info($"SCOPE {f.Name}: the wait is the player's now"); _skip = null; return; }          // the warp keys, or a pause
        if (_skipJob >= 0 ? f.Look?.Job != _skipJob : !Of(f).Hidden) { EndSkip(_skipJob >= 0 ? "the reading is over" : "it sees it"); return; }
        if (f.Look?.At != _skipAt || Craft(f) == null) { EndSkip("it looks elsewhere"); return; }
        if (Busy() is { Length: > 0 } no) { EndSkip(no); return; }
        if (_skipJob >= 0 && Of(f).Sun < Scope.SunGuard && Glass(f)?.Down == false) { EndSkip("too near the Sun"); return; }
        _skipSet = _skipJob >= 0 ? Scope.ReadSpeed(ToRead(f)) : Scope.SkipSpeed(Of(f).Change);
        if (Math.Abs(speed - _skipSet) > .5) Universe.SetSimulationSpeed(_skipSet, false);
    }

    private static void One(BigBook.Flown f, Set s, Vehicle v, Celestial c, double now)
    {
        var st = Of(f); var g = Glass(f)!;
        if (v.Orbit?.Parent is not Celestial home || Universe.WorldSun is not { } sunBody) return;
        double3 eye = v.GetPositionEcl(), ball = home.GetPositionEcl(), sun = sunBody.GetPositionEcl(), at;
        doubleQuat cci2Ecl = home.GetCci2Cce();
        double3 vel = v.Orbit.StateVectors.VelocityCci.Transform(cci2Ecl);
        double share = 1;
        if (g.Down)
        {
            if (c != home) { st.Clear = false; st.Why = "it goes round another world now"; return; }
            if (s.Held) { st.High = Scope.Height(eye, Ground(c, s.Lat, s.Lon), ball); if (st.High < 20) (s.Held, s.Place) = (false, ""); }
            if (!s.Held) Below(f, s, v, c, 0);
            at = Ground(c, s.Lat, s.Lon); st.High = Scope.Height(eye, at, ball); st.Clear = true; st.Why = "";
            st.Lit = Scope.Angle(at - ball, sun - ball) < 90 ? 1 : 0;
        }
        else
        {
            at = c.GetPositionEcl(); st.Sun = Scope.SunOff(eye, at, sun); st.Lit = Scope.Lit(eye, at, sun); double r = home.MeanRadius + 60e3;
            bool behind = Scope.Behind(eye, at, ball, r); st.Change = Scope.Change(eye, vel, at, ball, r); st.Hidden = behind && c != home && st.Sun >= Scope.SunGuard;
            st.Why = c == home ? "it is the world it goes round: too near" : st.Sun < Scope.SunGuard ? $"{st.Sun:0} deg from the Sun, the lid stays shut{(SunFree(home, c, now) is var free && free < 8.9e7 ? $": clear of it in {Math.Ceiling(free / 86400):0} days" : "")}" : behind ? $"{NameOf(home.Id)} is in the way{(st.Change < 1e6 ? ", clear in " + Dur.Of(st.Change) : "")}" : "";
            st.High = double.NaN; st.Dark = false;
            if (s.Held && s.Tall <= Scope.PlaceTall(c.MeanRadius))
            {
                double3 g0 = Ground(c, s.Lat, s.Lon); st.High = Scope.Height(eye, g0, at); st.Dark = Scope.Angle(g0 - at, sun - at) > 91;
                if (st.Why.Length == 0 && st.High < Scope.Lowest) st.Why = $"{(s.Place.Length > 0 ? s.Place : "that place")} is on the far side of {NameOf(c.Id)} now";
            }
            st.Clear = st.Why.Length == 0;
            share = c == home || st.Sun < Scope.SunGuard ? 0 : double.IsNaN(st.T) ? st.Clear ? 1 : 0 : Scope.ClearShare(eye, vel, at, ball, r, Math.Max(.01, now - st.T));
        }
        st.Far = (at - eye).Length();
        double3 look = (at - eye).Normalized(), toSun = (sun - eye).Normalized();
        bool near = Program.ControlledVehicle is { } me && ((me.GetPositionEcl() - eye).Length() < 3000 || ReferenceEquals(me, v));
        // whoever flies it comes first: the flight computer, or an engine alight
        bool flown = v.FlightComputer.AttitudeMode == FlightComputerAttitudeMode.Auto || VehicleControl.EngineOn(v) && VehicleControl.Throttle(v) > 0;
        if (flown && st.Why.Length == 0) st.Why = "the flight computer holds it: press its world again to point it";
        // while the glass is shut it keeps its last attitude; a craft that looks down is only turned where it is seen
        if (!flown && (st.Clear || !g.Down) && st.Sun >= (g.Down ? 0 : Scope.SunGuard) && (near || !g.Down)) _aims[v] = new Aim(look.Transform(cci2Ecl.Inverse()), toSun.Transform(cci2Ecl.Inverse()), Environment.TickCount64); else _aims.TryRemove(v, out _);
        st.Err = _errs.TryGetValue(v, out var e) && Environment.TickCount64 - e.at < 1500 ? e.deg : double.NaN;
        bool turning = !g.Down && (flown || st.Err > 2 && st.Turn is not 0);
        if (turning && !flown) st.Why = st.Why.Length > 0 ? st.Why : $"turning to it, {st.Err:0} deg to go";
        double dt = double.IsNaN(st.T) ? 0 : Math.Max(0, now - st.T);
        st.T = now;
        if (s.Job < 0 || Array.Find(g.Tools, t => (int)t.What == s.Job) is not { } tool) return;
        if (g.Down || !flown) s.Got += (g.Down ? dt : Scope.Looking(ref st.Turn, st.Err, Fast, dt)) * share;
        if (s.Got < tool.Hours * 3600) return;
        (s.Job, s.Got) = (-1, 0);
        Learn(c.Id, tool.What, tool.Grade, f.Name);
    }

    // ------------------------------------------------------------------ the ground below
    public static double3 Ground(Celestial c, double lat, double lon)
    {
        double3 dir = c.GetDirCcfFromLatLon(lat, lon).Transform(c.GetCcf2Cce());
        double h = 0; try { h = c.GetTerrainHeightFromDirCce(dir); } catch { }
        return c.GetPositionEcl() + dir * (c.MeanRadius + Math.Max(0, double.IsFinite(h) ? h : 0));
    }
    /// <summary>Takes hold of the place that will be under it in so many seconds.</summary>
    public static void Below(BigBook.Flown f, Set s, Vehicle v, Celestial c, double ahead)
    {
        double3 p = v.Orbit.StateVectors.PositionCci, vel = v.Orbit.StateVectors.VelocityCci, n = double3.Cross(p, vel).Normalized();
        double3 dir = Scope.Turn(p.Normalized(), n, vel.Length() / p.Length() * ahead).Transform(c.GetCci2Cce().Concatenate(c.GetCcf2Cce().Inverse()));
        s.Lat = Math.Asin(Math.Clamp(dir.Z, -1, 1)) * 180 / Math.PI; s.Lon = Math.Atan2(dir.Y, dir.X) * 180 / Math.PI; s.Held = true; s.Place = ""; s.X = s.Y = 0;
    }
    /// <summary>Somewhere of ours on a world: its name, what is there, how much of it there is to see, m.</summary>
    internal sealed record Spot(string Name, string Sub, double Lat, double Lon, double Tall);
    private static List<Spot> _spots = new(); private static string _spotsOf = ""; private static long _spotsAt;
    /// <summary>What there is of ours on a world: Starbase, each colony whole, and the ships that stand on their own.</summary>
    public static List<Spot> Places(Celestial c)
    {
        if (_spotsOf == c.Id && Environment.TickCount64 - _spotsAt < 2000) return _spots;
        (_spotsOf, _spotsAt) = (c.Id, Environment.TickCount64); var l = new List<Spot>();
        static (double lat, double lon) At(double3 p) { double3 d = p.Normalized(); return (Math.Asin(Math.Clamp(d.Z, -1, 1)) * 180 / Math.PI, Math.Atan2(d.Y, d.X) * 180 / Math.PI); }
        try
        {
            if (c.Id == "Earth") l.Add(new Spot("Starbase", "the pads and the Starfactory", 25.996, -97.154, 900));
            var groups = Colonies(KittenJeb.Game.Base.BaseWorld.Sites.Where(s => s.Body == c.Id && s.Kind != "zone").Select(s => s.Origin).ToList());
            for (int i = 0; i < groups.Count; i++) { var (mid, reach, n) = groups[i]; var (la, lo) = At(mid); l.Add(new Spot(groups.Count > 1 ? $"Base {i + 1}" : "The base", n == 1 ? "one building" : $"{n} buildings", la, lo, Math.Max(160, reach * 2.6))); }
            foreach (Vehicle v in KittenJeb.Game.Base.BaseWorld.Vehicles())
            {
                if (l.Count >= 9) break;
                if (v.IsDisposed || v is KittenEva || v.Parent != c || v.MeanRadius < 2 || !KsaBridge.OnGround(v)) continue;
                double3 p = Optimus.CcfOf(v); var (la, lo) = At(p);
                if (c.Id == "Earth" && Math.Abs(la - 25.996) < .15 && Math.Abs(lo + 97.154) < .15 || groups.Exists(g => (g.mid - p).Length() < g.reach + 300)) continue;
                l.Add(new Spot(v.Id, "stands on its own", la, lo, Math.Max(100, v.MeanRadius * 5)));
            }
        }
        catch (Exception ex) { Log.Debug($"scope places: {ex.Message}"); }
        return _spots = l;
    }
    /// <summary>The buildings by colonies: those within 1500 m of one another, the largest first; the middle of each, how far nine of ten of them reach, how many.</summary>
    internal static List<(double3 mid, double reach, int n)> Colonies(List<double3> at)
    {
        var left = new List<double3>(at); var l = new List<(double3, double, int)>();
        while (left.Count > 0)
        {
            var g = new List<double3> { left[0] }; left.RemoveAt(0);
            for (int i = 0; i < g.Count; i++) for (int k = left.Count - 1; k >= 0; k--) if ((left[k] - g[i]).Length() < 1500) { g.Add(left[k]); left.RemoveAt(k); }
            double3 lo = g[0], hi = g[0]; foreach (double3 p in g) { lo = new double3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z)); hi = new double3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z)); }
            double3 mid = (lo + hi) / 2; l.Add((mid, g.Select(p => (p - mid).Length()).OrderBy(d => d).ElementAt((g.Count - 1) * 9 / 10), g.Count));          // one far away does not make the picture a wide one
        }
        return l.OrderByDescending(q => q.Item3).ToList();
    }
    /// <summary>Goes to a place of ours. "" done, or why not.</summary>
    public static string Hold(BigBook.Flown f, Celestial c, Spot p)
    {
        if (Craft(f) is not { } v || f.Look is not { } s || Glass(f) is not { } g) return "it is not there";
        double high = Scope.Height(v.GetPositionEcl(), Ground(c, p.Lat, p.Lon), c.GetPositionEcl());
        if (g.Down && high < 20) return $"{p.Name} is under its horizon now: wait until it passes over";
        if (!g.Down && high < Scope.Lowest) return $"{p.Name} is on the far side of {NameOf(c.Id)} now";
        var (lo, hi) = Zoom(f, c); (s.Lat, s.Lon, s.Held, s.Place, s.Tall) = (p.Lat, p.Lon, true, p.Name, Math.Clamp(p.Tall, lo, hi));
        Log.Info($"SCOPE {f.Name}: to {p.Name} on {c.Id}, {high:0} deg over its horizon");
        return "";
    }
    private static double3 North(Celestial c) => double3.UnitZ.Transform(c.GetCcf2Cce());
    private static (double lat, double lon) LatLon(Celestial c, double3 dirEcl) { double3 d = dirEcl.Normalized().Transform(c.GetCcf2Cce().Inverse()); return (Math.Asin(Math.Clamp(d.Z, -1, 1)) * 180 / Math.PI, Math.Atan2(d.Y, d.X) * 180 / Math.PI); }
    /// <summary>The picture so many times as tall. Near enough to another world it takes hold of the ground in its middle, and lets it go again on the way out.</summary>
    public static void ZoomBy(BigBook.Flown f, Celestial c, double by)
    {
        if (f.Look is not { } s || Glass(f) is not { } g || Craft(f) is not { } v) return;
        var (lo, hi) = Zoom(f, c); s.Tall = Math.Clamp(s.Tall * by, lo, hi);
        if (g.Down) return;
        bool near = Solid(c) && s.Tall <= Scope.PlaceTall(c.MeanRadius); double3 eye = v.GetPositionEcl(), mid = c.GetPositionEcl();
        if (near && !s.Held) { (s.Lat, s.Lon) = LatLon(c, Scope.OnDisc(eye, mid, North(c), s.X, s.Y)); (s.Held, s.Place) = (true, ""); }
        else if (!near && s.Held) { (s.X, s.Y) = Scope.DiscOf(eye, mid, North(c), (Ground(c, s.Lat, s.Lon) - mid).Normalized()); (s.Held, s.Place) = (false, ""); }
        if (s.Tall > hi * .97) s.X = s.Y = 0;
    }
    /// <summary>The picture carried about by hand: shares of its height.</summary>
    public static void Pan(BigBook.Flown f, Celestial c, double dx, double dy)
    {
        if (f.Look is not { } s || Glass(f) is not { } g) return;
        s.Place = "";
        if (!g.Down && !s.Held) { s.X = Math.Clamp(s.X + dx * s.Tall / c.MeanRadius, -.98, .98); s.Y = Math.Clamp(s.Y + dy * s.Tall / c.MeanRadius, -.98, .98); return; }
        if (Pose(f) is not var (_, fwd, up, _)) return;
        double3 at = Ground(c, s.Lat, s.Lon) + (double3.Cross(fwd, up) * dx + up * dy) * s.Tall, d = (at - c.GetPositionEcl()).Normalized().Transform(c.GetCcf2Cce().Inverse());
        s.Lat = Math.Asin(Math.Clamp(d.Z, -1, 1)) * 180 / Math.PI; s.Lon = Math.Atan2(d.Y, d.X) * 180 / Math.PI;
    }

    // ------------------------------------------------------------------ the picture
    public const string Key = "ksc_scope"; public const int PicW = 1024, PicH = 720;
    public static (double3, double3, double3, double)? Pose(BigBook.Flown f)
    {
        if (f.Look is not { At.Length: > 0 } s || Craft(f) is not { } v || World(s.At) is not { } c || Glass(f) is not { } g) return null;
        double3 eye = v.GetPositionEcl();
        if (!g.Down && !s.Held) return Scope.Lens(eye, c.GetPositionEcl(), c.MeanRadius, s.Tall, s.X, s.Y, North(c));
        double top = g.Down ? 20e3 : Scope.PlaceTall(c.MeanRadius);
        if (g.Down && s.Tall > top) return Scope.Down(eye, Ground(c, s.Lat, s.Lon), s.Tall, North(c));
        // over the hills: from higher up until the camera stands well clear of the ground
        double3 at = Ground(c, s.Lat, s.Lon), mid = c.GetPositionEcl();
        for (double more = 0; ; more += 8)
        {
            var q = Scope.Spot(eye, at, mid, s.Tall, top, North(c), more); double3 p = q.pos - mid; double h = 0;
            if (more > 48 || p.Length() - c.MeanRadius > 12e3) return q;
            try { h = c.GetTerrainHeightFromDirCce(p.Normalized()); } catch { }
            if (p.Length() - c.MeanRadius - Math.Max(0, double.IsFinite(h) ? h : 0) > Math.Max(25, s.Tall * .5)) return q;
        }
    }
    /// <summary>The picture of now, asked for every frame it is shown; null and why there is none.</summary>
    public static ImTextureRef? Picture(BigBook.Flown f, out string why)
    {
        why = "";
        if (!HlsScreens.LiveFeeds.Available) { why = "The pictures need KittenCam"; return null; }
        if (f.Look is not { } s || Craft(f) is not { } v || World(s.At) is not { } c) { why = "Choose a world"; return null; }
        if (!Of(f).Clear && Of(f).Why.Length > 0) { why = Of(f).Why; return null; }
        HlsScreens.LiveFeeds.Shape(Key, PicW, PicH);
        if (!HlsScreens.LiveFeeds.Want(Key, v, () => Pose(f), 1 / 12.0)) { why = "All of the game's views are in use"; return null; }
        _fine = (c, 2 * c.MeanRadius / Math.Max(1, s.Tall) * PicH, Environment.TickCount64);
        return HlsScreens.LiveFeeds.Texture(Key);
    }

    // ------------------------------------------------------------------ a world's fine textures, though the main camera is far from it
    private static (Celestial? c, double texels, long at) _fine;
    /// <summary>KSA loads a world's fine maps by what the MAIN camera sees of it (CelestialTextureStreamer.ComputeNeededTexels): Mars through a telescope stayed at 512 pixels a face. The telescope's own need
    /// counts too, never as urgent: when the memory is short KSA takes it away first.</summary>
    internal static double Needed(Celestial celestial, Camera camera, double fov, int height)
    {
        double had = _own!(celestial, camera, fov, height);
        var (c, texels, at) = _fine;
        return ReferenceEquals(c, celestial) && Environment.TickCount64 - at < 4000 ? Math.Max(had, Math.Min(texels, 16384)) : had;
    }
    private static Func<Celestial, Camera, double, int, double>? _own;
    private static MethodInfo? _ownM;
    internal static bool Streams;
    public static void InstallHooks(Harmony h)
    {
        var t = typeof(KSA.Rendering.CelestialTextureStreamer);
        _ownM = AccessTools.Method(t, "ComputeNeededTexels"); var add = AccessTools.Method(t, "AddCandidate");
        if (_ownM == null || add == null) { Log.Warn("scope: the texture streamer is another one: distant worlds stay coarse"); return; }
        _own = _ownM.CreateDelegate<Func<Celestial, Camera, double, int, double>>();
        h.Patch(add, transpiler: new HarmonyMethod(typeof(ScopeOps), nameof(NeededTranspiler)));
        if (!Streams) Log.Warn("scope: the streamer's sum was not found: distant worlds stay coarse");
    }
    private static IEnumerable<CodeInstruction> NeededTranspiler(IEnumerable<CodeInstruction> code)
    {
        foreach (CodeInstruction c in code)
        {
            if (_ownM != null && c.Calls(_ownM)) { Streams = true; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ScopeOps), nameof(Needed))) { labels = c.labels, blocks = c.blocks }; }
            else yield return c;
        }
    }

    // ------------------------------------------------------------------ its wheels, in the physics hand-off
    private readonly record struct Aim(double3 LookCci, double3 SunCci, long At);
    private static readonly ConcurrentDictionary<Vehicle, Aim> _aims = new();
    private static readonly ConcurrentDictionary<Vehicle, (double deg, long at)> _errs = new();
    public const double Fast = 1.2, FastDown = 2.5;
    /// <summary>KSA has no reaction wheels: a craft turns with its thrusters only, and a telescope that puffs all day has an empty tank in a week. These have wheels of ours: they turn it without a gram.</summary>
    public static void PhysicsTick(Vehicle v)
    {
        if (_aims.IsEmpty || !_aims.TryGetValue(v, out Aim aim) || Environment.TickCount64 - aim.At > 3000) return;
        if (Autopilots.TryGet(v, out var ap) && ap is { DriverKind: not DriverKind.None }) return;
        if (BigOps.PartOf(v) is not { } p) return;
        int k = BigOps.KindOf(p);
        try
        {
            var g = BigGeo.All[k]; bool down = Scope.Of(k)?.Down == true;
            double3 look = g.Look.Transform(p.Asmb2VehicleAsmb), side = (Math.Abs(g.Look.X) > .5 ? double3.UnitZ : double3.UnitX).Transform(p.Asmb2VehicleAsmb);
            doubleQuat b2c = v.GetBody2Cci(), c2b = b2c.Inverse();
            double3 want = aim.LookCci.Transform(c2b), sun = aim.SunCci.Transform(c2b);
            _errs[v] = (Scope.Angle(look, want), Environment.TickCount64);
            var ps = v.GetPhysicsStatesMutable();
            ps.Kinematic.AngularVelocityPhys = Scope.Wheels(look, side, want, down ? side : sun, (down ? FastDown : Fast) * Math.PI / 180).Transform(ps.Kinematic.Body2Phys);
        }
        catch (Exception ex) { Log.Debug($"scope wheels: {ex.Message}"); _aims.TryRemove(v, out _); }
    }
    /// <summary>Kept in full physics while it still has to turn (SatelliteControl).</summary>
    public static void Awake(HashSet<Vehicle> set)
    {
        if (_aims.IsEmpty || Universe.GetSimulationSpeed() > 10.1) return;
        foreach (Vehicle v in _aims.Keys) if (!v.IsDisposed && (!_errs.TryGetValue(v, out var e) || e.deg > .3 || Environment.TickCount64 - e.at > 20000)) set.Add(v);
    }
}
