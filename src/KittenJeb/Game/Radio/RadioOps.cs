using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Radio;

/// <summary>
/// The real voices of SpaceX's control room in our flights, each on the frame its moment happens, and "Baby come back" at the ship's catch (user 12-30: "que cada cosa sea perfectamente en el momento
/// exacto, nada random"). The files are the player's own (folder Radio beside the DLL): without them there is nothing of this, no tick either.
/// </summary>
internal static class RadioOps
{
    private sealed class Craft { public FlightEar Ear = new(); public bool BoosterCaught; public Vehicle? Mate; public double Ground; public List<EngineModes.Dot> Dots = new(); public double DotsAt = -1, PropAt = double.NaN, Prop, Rate = double.NaN; public (int lit, int all) Lit; }

    private static readonly object Gate = new();
    private static readonly List<string> Asked = new();
    private static readonly Dictionary<Vehicle, Craft> Crafts = new();
    private static readonly List<(int rank, double inS)> Due = new();
    private static readonly List<(string key, double at)> Later = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static RadioSound? _sound;
    private static Announcer? _talk;
    private static RadioSound.Voice? _voice, _bed, _old, _chorus;
    private static SongPlan _song = new();
    private static Vehicle? _songFor;
    private static bool _tried, _loading, _ducked;
    private static double _last = double.NaN, _sim = double.NaN, _pace = 1, _duck = 1, _under = 1, _touchAt = double.NaN;
    private static int _bad;

    /// <summary>The player's own folder first; else the separate MLMVoices mod beside this one (voices only).</summary>
    internal static string Dir => _dir ??= Pick(Path.GetDirectoryName(typeof(RadioOps).Assembly.Location) ?? ".");
    private static string? _dir;
    internal static string Pick(string mod)
    {
        string own = Path.Combine(mod, "Radio"), apart = Path.Combine(Path.GetDirectoryName(mod) ?? ".", "MLMVoices", "Radio");
        return !File.Exists(Path.Combine(own, "lines.tsv")) && File.Exists(Path.Combine(apart, "lines.tsv")) ? apart : own;
    }
    private static bool? _here;
    /// <summary>The files are there.</summary>
    public static bool Installed => _here ??= RadioSound.Read(Dir).Count > 0;
    public static bool SongInstalled => Installed && File.Exists(Path.Combine(Dir, "chorus.ogg"));

    /// <summary>Something that happens outside a craft's own flight: the checks, the countdown, the satellites. From anywhere.</summary>
    public static void Say(string key) { if (Installed) lock (Gate) Asked.Add(key); }

    /// <summary>The countdown is called off.</summary>
    public static void Off() { if (Installed) lock (Gate) { Asked.Clear(); Asked.Add("-"); } }

    /// <summary>A ship and its Super Heavy come apart in flight.</summary>
    public static void Apart(Vehicle upper, Vehicle lower)
    {
        if (!Installed) return;
        lock (Gate)
        {
            Craft a = Of(upper), b = Of(lower);
            a.Ear.Apart(KsaBridge.Now); b.Ear.Apart(KsaBridge.Now);
            (a.Mate, b.Mate) = (lower, upper);
            Asked.Add("shipstart"); Asked.Add("separation");
        }
    }

    private static Craft Of(Vehicle v) { if (!Crafts.TryGetValue(v, out Craft? c)) Crafts[v] = c = new Craft(); return c; }

    /// <summary>Main thread, once a frame.</summary>
    public static void Tick()
    {
        if (!Installed || _bad > 20) return;
        try { Step(); } catch (Exception ex) { if (_bad++ == 0) Log.Error("voices", ex); }
    }

    private static void Step()
    {
        double now = Clock.Elapsed.TotalSeconds, dt = double.IsNaN(_last) ? 0 : Math.Min(now - _last, .5), sim = KsaBridge.Now;
        _last = now;
        if (!_tried) { _tried = true; _sound = new RadioSound(GameAudio.System, () => GameAudio.GetChannelGroup(ChannelGroupType.Master), Dir); _talk = new Announcer(_sound.Cuts, new Random()); Log.Info($"voices: {_sound.Cuts.Count} real ones for {Lines.Of.Count} moments, song {(_sound.HasSong ? "there" : "missing")}, sound card {_sound.Late() * 1000:0} ms"); }
        if (_sound == null || _talk == null || dt <= 0) { _sim = sim; return; }
        bool paused = Universe.IsPaused();
        _voice?.Pause(paused); _bed?.Pause(paused); _old?.Pause(paused); _chorus?.Pause(paused);
        // game seconds in a real one: the warp, and what a slow computer leaves of x1
        double speed = Math.Max(Universe.SimulationSpeed, .01);
        if (!paused && sim > _sim && sim - _sim < 10 * speed) { double p = (sim - _sim) / Math.Max(now - (_simAt ?? now - dt), 1e-3); _pace += (Math.Clamp(p, .2 * speed, 1.5 * speed) - _pace) * Math.Min(1, dt / .7); if (_pace < .2 * speed || _pace > 1.5 * speed) _pace = speed; }
        _sim = sim; _simAt = now;
        if (paused) Long.Stop(); else Long.Step(now, sim, speed);
        if (paused) return;

        var cfg = Config.Current;
        bool quiet = !cfg.Voices || speed > 4.01;
        Listen(now, sim);

        // ---- the song
        double touch = double.NaN; bool contact = false, alive = false;
        Song(dt, ref touch, ref contact, ref alive, cfg);
        bool singing = _chorus is { On: true };

        // ---- the voices
        lock (Gate)
        {
            foreach (string k in Asked)
            {
                if (k == "-") { _talk.Clear(); Later.Clear(); if (_voice is { On: true }) { _voice.Fade(.2); _talk.Hush(now); } }
                else if (k == "launch" && _talk.Now is "poll" or "green" && _voice is { On: true }) { _voice.Fade(.25); _talk.Hush(now); _talk.Call(k, now); }
                else _talk.Call(k, now);
            }
            Asked.Clear();
        }
        for (int i = Later.Count - 1; i >= 0; i--) if (Later[i].at <= now) { _talk.Call(Later[i].key, now); Later.RemoveAt(i); }
        if (quiet) _talk.Clear();
        else if (!singing && _talk.Next(now, Due) is { } cut)
        {
            _voice = _sound.Play(cut.File, cfg.VoiceVolume);
            Log.Info(FormattableString.Invariant($"voices: {_talk.Now} -> {cut.Number} at T+{sim:0.00}"));
        }
        if (!cfg.Voices && _voice is { On: true }) _voice.Fade(.2);
        _voice?.Volume(cfg.VoiceVolume);
        foreach (var v in new[] { _voice, _bed, _old, _chorus }) v?.Step(dt);

        // the engines give way while something is said or sung
        double want = _chorus is { On: true } ? .5 : _voice is { On: true } ? .5 : _bed is { On: true } ? .65 : 1;
        _duck += Math.Clamp(want - _duck, -dt / .25, dt / .8);
        if (_duck < .999 || _ducked)
        {
            _ducked = _duck < .999;
            GameAudio.SetChannelGroupVolume(GameAudio.GetChannelGroup(ChannelGroupType.Sfx), GameAudio.MapVolumeSetting(GameSettings.Current.Audio.SfxVolume) * (float)(_ducked ? _duck : 1));
        }
        if (_voice is { On: false }) _voice = null;
    }
    private static double? _simAt;
    /// <summary>The same for the song, over a longer while: it must not chase every stutter.</summary>
    private static readonly Pace Long = new();

    /// <summary>Every craft of ours that flies, asked what it does.</summary>
    private static void Listen(double now, double sim)
    {
        Due.Clear();
        _near = null;
        lock (Gate)
        {
            foreach (var ap in Autopilots.Driving()) if (!Crafts.ContainsKey(ap.Vehicle) && (StarshipControl.IsBooster(ap.Vehicle) || StarshipControl.IsShipStage(ap.Vehicle))) Of(ap.Vehicle);
            foreach (Vehicle v in Crafts.Keys.ToList())
            {
                Craft c = Crafts[v];
                if (v.IsDisposed) { Crafts.Remove(v); continue; }
                Autopilots.TryGet(v, out var ap);
                if (ap?.Driver == null && KsaBridge.OnGround(v)) { if (c.Ground == 0) c.Ground = now; if (now - c.Ground > 40) { Crafts.Remove(v); continue; } } else c.Ground = 0;
                if (!_loading) { _loading = true; var s = _sound!; Task.Run(() => { try { s.LoadAll(); } catch (Exception ex) { Log.Warn($"voices: {ex.Message}"); } }); }
                Snap snap = Look(v, c, ap, sim);
                c.Ear.Step(snap, (key, inS) => Told(v, c, key, now + inS / _pace));
                foreach (var d in c.Ear.Due) Due.Add((d.rank, d.inS / _pace));
                if (double.IsFinite(c.Ear.Touch) && (_near == null || c.Ear.Touch < _near.Value.touch)) _near = (v, c.Ear.Touch);
                if (v == _songFor) _songSnap = snap;
            }
        }
    }
    private static (Vehicle v, double touch)? _near;
    private static Snap _songSnap;

    private static void Told(Vehicle v, Craft c, string key, double at)
    {
        if (key[0] == '-') { Later.RemoveAll(l => l.key == key[1..]); _talk!.Drop(key[1..]); return; }
        if (key == "shipcaught")
        {
            bool song = Config.Current.CatchSong && _sound!.HasSong && _songFor == v && _song.At is SongPlan.Stage.Bed or SongPlan.Stage.Chorus or SongPlan.Stage.Off;
            double after = song ? SongPlan.ChorusLong + .3 : 0;
            if (!song) Later.Add((key, at));
            Later.Add(("shipinsane", at + (song ? after : 4.5)));
            Later.Add((c.BoosterCaught ? "both" : "bye", at + (song ? after + 3 : 8)));
            return;
        }
        if (key == "boostercaught")
        {
            bool up = c.Mate is { IsDisposed: false } m && !KsaBridge.OnGround(m);
            if (c.Mate != null && Crafts.TryGetValue(c.Mate, out Craft? s)) s.BoosterCaught = true;
            Later.Add((up ? "onedown" : "insane", at + 4.5));
        }
        Later.Add((key, at));
    }

    private static Snap Look(Vehicle v, Craft c, VehicleAutopilot? ap, double sim)
    {
        var s = new Snap { Time = sim, Bottom = double.NaN, Call = "", LastCall = double.NaN, Miss = double.NaN, Cutoff = double.NaN, DeorbitIn = double.NaN, Mach = double.NaN };
        bool hull = StarshipControl.IsBooster(v), ship = StarshipControl.IsShipStage(v);
        (s.Stack, s.Booster, s.Ship) = (hull && ship, hull, ship);
        IParentBody body = v.Orbit.Parent;
        var planet = KsaBridge.Planet(body);
        Vec3 p = KsaBridge.V(v.Orbit.StateVectors.PositionCci), vel = KsaBridge.V(v.Orbit.StateVectors.VelocityCci), air = vel - planet.SurfaceVelocity(p);
        s.Alt = p.Length - planet.Radius; s.VUp = Vec3.Dot(air, p.Normalized()); s.Speed = air.Length;
        s.InOrbit = v.Orbit.Periapsis - planet.Radius > Math.Max(planet.AtmosphereHeight, 1000);
        // only over a world with air: a climb from the Moon has no Max Q and no tower
        if (body.GetPhysicalAtmosphere() is not { } gas) return s;
        if (s.Alt < 110_000)
        {
            s.Q = v.ComputeDynamicPressure();
            double sound = s.Alt < 90_000 ? gas.Mixture.ComputeSpeedOfSound(gas.ComputeConditionsAtAltitude(s.Alt).Temperature) : 0;
            if (sound > 1) s.Mach = s.Speed / sound;
        }
        if (ap == null) return s;
        if (ap.DriverKind == DriverKind.Ascent) s.Ascent = ap.Ascent.Guidance.Phase;
        LandingModule land = ap.Landing;
        if (ap.DriverKind == DriverKind.Landing && !StarshipControl.IsHls(v))
        {
            var d = land.Guidance.Diag;
            s.Landing = land.Guidance.Phase; s.Bottom = d.HeightBottom; s.Miss = d.Miss; s.Reach = SeaCatch.Reach(ship, s.Alt);
            s.Arms = land.ToArms; s.Call = land.CallState; s.LastCall = land.CallLast;
            s.DeorbitIn = land.Guidance.DeorbitDrifting ? land.Guidance.DeorbitWindowIn : double.NaN; s.DeorbitBurns = land.Guidance.DeorbitBurning;
        }
        if (s.Ascent != null || s.Landing == LandingPhase.Boostback)
        {
            if (Math.Abs(sim - c.DotsAt) > .12)
            {
                c.DotsAt = sim;
                EngineModes.Dots(v, VehicleControl.EngineOn(v), c.Dots);
                c.Lit = (c.Dots.Count(d => d.State == 2), c.Dots.Count);
                if (s.Stack && ap.Staging.Armed && Config.Current.Starship.HotStaging) Burnt(c, StarshipControl.BoosterPropellantFraction(v), sim); else c.Rate = double.NaN;
            }
            (s.Lit, s.Engines) = c.Lit;
        }
        if (s.Stack && c.Rate > 1e-5) s.Cutoff = (c.Prop - Config.Current.Starship.BoosterStagingReserve) / c.Rate - (sim - c.PropAt);
        return s;
    }

    /// <summary>How fast the booster empties, to know its cut-off ahead.</summary>
    private static void Burnt(Craft c, double f, double sim)
    {
        if (double.IsFinite(c.PropAt) && sim - c.PropAt is > 0 and < 3 && c.Prop - f is >= 0 and < .1)
        {
            double r = (c.Prop - f) / (sim - c.PropAt);
            c.Rate = double.IsNaN(c.Rate) ? r : c.Rate + (r - c.Rate) * .15;
        }
        (c.Prop, c.PropAt) = (f, sim);
    }

    /// <summary>s for one speed to take over from another, at the same word.</summary>
    private const double Swap = .08;

    private static void Song(double dt, ref double touch, ref bool contact, ref bool alive, Config cfg)
    {
        double loud = Math.Min(1, cfg.VoiceVolume * 1.05);
        if (!cfg.CatchSong || !_sound!.HasSong) { _bed?.Fade(.4); _old?.Fade(.4); _chorus?.Fade(.4); if (_song.At != SongPlan.Stage.Off) _song.Over(); return; }
        // the one that comes in next has it, once each time it comes
        if (_near is { } n && n.v != _songFor && !(_song.At is SongPlan.Stage.Bed || _chorus is { On: true }) || _near is { } again && again.v == _songFor && _song.At == SongPlan.Stage.Done && again.touch > 60)
        {
            _songFor = _near.Value.v; _song = new SongPlan(_sound.SongSpeeds); _touchAt = double.NaN;
            _songSnap = default;
            return;
        }
        if (_songFor == null) return;
        if (_songFor.IsDisposed) { if (_song.At == SongPlan.Stage.Bed) { _bed?.Fade(1); _song.Over(); } _songFor = null; return; }
        Snap s = _songSnap;
        contact = s.Ship && s.Landing is LandingPhase.Touchdown or LandingPhase.Landed;
        alive = s.Ship && s.Landing is not (null or LandingPhase.Aborted) && s.Arms && s.Call != "sea";
        touch = _near is { } m && m.v == _songFor ? m.touch / Long.Ahead(m.touch) : double.NaN;
        bool slow = Universe.SimulationSpeed < 1.5;
        _under += Math.Clamp((_voice is { On: true } ? .65 : 1) - _under, -dt / .7, dt / 2);          // under a voice, but not at a stroke
        SongPlan.Do todo = _song.Step(dt, touch, contact, alive && slow, _bed?.Position ?? 0, _sound.Late());
        if (todo.StartBed)
        {
            double was = _bed?.Position ?? double.NaN;
            if (todo.FadeBed) { _old?.Stop(); _old = _bed; _old?.Fade(todo.Jump ? .5 : Swap); todo.FadeBed = false; }          // over to another speed, or to the right place
            _bed = _sound.Play(SongPlan.File(todo.Speed), loud * _under, todo.BedFrom, todo.Speed / 100.0, double.IsNaN(was) ? 0 : todo.Jump ? .5 : Swap);
            Log.Info(FormattableString.Invariant($"voices: the broadcast of flight 15 {(todo.Jump ? "from" : "goes on at")} {todo.BedFrom:0.00} s at {todo.Speed} %{(todo.Jump && !double.IsNaN(was) ? $" (JUMP, it was at {was:0.00})" : "")}, {touch:0.00} s before the touch, h {s.Bottom:0.0} m, x{Long.Ahead(20):0.00} (now x{_pace:0.00})"));
        }
        if (todo.StartChorus)
        {
            double at = _bed?.Position ?? double.NaN;
            _chorus = _sound.Play("chorus.ogg", loud);
            Log.Info(FormattableString.Invariant($"voices: BABY COME BACK at h {s.Bottom:0.00} m, touch in {touch:0.000} s, contact {contact}; the song {SongPlan.Miss(at):+0.000;-0.000} s off, x{_pace:0.00}"));
        }
        if (todo.FadeBed) _bed?.Fade(contact || todo.StartChorus ? .12 : 1.5);
        if (_bed is { On: true }) _bed.Volume(loud * _under);
        if (_chorus is { On: true } && double.IsNaN(_touchAt) && contact) { _touchAt = _chorus.Position - _sound.Late(); Log.Info(FormattableString.Invariant($"voices: the ship touched with the song at {_touchAt:0.00} s (\"Baby\" is at {SongPlan.Voice:0.00})")); }
    }
}
