using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Game;
using KittenJeb.Game.Econ;
using KittenJeb.Game.Poll;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>
/// GO / NO GO for the catch (user 12-27): on the way down everything the tower and the vehicle need is looked at. GO: on to the arms. NO GO, or the player sends it away: it goes down on the sea near
/// by as if the arms were there (SeaCatch): the booster stops short of the tower, the ship glides on past it. Nobody answers: the arms if all is green, the sea if not. The last call is the height
/// from which it still gets to the sea (SeaCatch.LastCall): the water is 3 km from the towers (StarbasePad.Sea).
/// </summary>
internal sealed partial class LandingModule
{
    /// <summary>"" not asked yet, open, go, sea.</summary>
    private string _call = "";
    private bool _sea, _seaDown, _armsBad, _armsReal, _armsJam, _onItsOwn, _armLazy, _armRight;
    private double _seaLat = double.NaN, _seaLon = double.NaN, _seaFar = double.NaN, _lastCall = double.NaN, _seaTouch = double.NaN, _ownSince = double.NaN, _armAt = double.NaN, _awayHigh = double.NaN;
    private Vec3 _seaOut = new(double.NaN, double.NaN, double.NaN);         // out along the arms' axis, fixed to the ground
    private readonly SeaCatch _seaCatch = new();
    private int _callReds;
    private double _callHeight, _redSince = double.NaN;

    private double _rowsAt = double.NegativeInfinity;
    private List<PollRow> _rows = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<LandingModule, PollPanel> CallPanels = new();
    private string _answer = "";

    /// <summary>The chance that a tower's arms do not answer as a vehicle comes down to them.</summary>
    private const double ArmsFault = 0.04;

    private void ForgetCall()
    {
        _call = ""; _sea = _seaDown = _armsBad = _armsReal = _armsJam = _onItsOwn = _armLazy = _armRight = false; _armAt = _awayHigh = double.NaN; _seaLat = _seaLon = _seaFar = _lastCall = _seaTouch = _ownSince = double.NaN;
        _seaCatch.Again(); _callReds = 0; _redSince = double.NaN; _rowsAt = double.NegativeInfinity; _rows.Clear(); _answer = "";
    }

    /// <summary>For the look of it: the next catch, or the one being asked about, has a NO GO.</summary>
    internal void ArmsTest() { _armsAsked = true; Money.Say($"Test, {Vehicle.Id}: a tower arm answers late.", false); Log.Info($"'{Vehicle.Id}': the tower's arms are said to answer badly (test)"); }
    private bool _armsAsked, _armsStick;
    /// <summary>For the look of it: at the next catch one arm sticks for sure, with no warning before.</summary>
    internal void ArmsStick() { _armsStick = true; Money.Say($"Test, {Vehicle.Id}: a tower arm will stick at the catch.", false); Log.Info($"'{Vehicle.Id}': a tower arm will stick at the catch (test)"); }

    internal bool CallOpen => _call == "open";
    /// <summary>For the voices of the control room: what was answered, the last call's height, and whether it still goes into the arms.</summary>
    internal string CallState => _call;
    internal double CallLast => _lastCall;
    internal bool ToArms => _catch != null && !_hls && !_sea && !_onItsOwn && !_armsJam && _recovery == StarshipRecovery.Tower;

    /// <summary>Every tick of a landing that is to end in the arms.</summary>
    private void CatchCall(in VehicleState s, PlanetModel planet)
    {
        if (_hls || _caught || _recovery != StarshipRecovery.Tower || !StarshipControl.IsBooster(Vehicle) && !_ship) return;
        Vec3 up = s.Position.Normalized();
        double h = s.Position.Length - planet.Radius, vUp = Vec3.Dot(s.Velocity, up);
        if (h < 13_000 && Guidance.Phase is not (LandingPhase.Landed or LandingPhase.Touchdown)) Flaws.Stick(Vehicle, h);
        _callHeight = h;
        if (_sea || _onItsOwn || _catch == null || !Config.Current.CatchChecks) return;
        if (_call.Length == 0)
        {
            if (Guidance.Phase != LandingPhase.Coast || h > (_ship ? 80_000 : 200_000) || !_ship && vUp >= 0) return;          // the booster: from the top of its way, the whole fall to glide in
            FindSea(s, planet);
            _lastCall = SeaCatch.LastCall(_ship, _seaFar);
            if (double.IsNaN(_lastCall)) _lastCall = _ship ? 35_000 : 12_000;          // no water about: it is asked all the same, only for the arms
            bool late = !(h > _lastCall + 1500);
            _armsBad = !late && EngineRisk.Dice.NextDouble() < ArmsFault;
            _armsReal = EngineRisk.Dice.NextDouble() < Flaws.HalfReal;
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': GO / NO GO for the catch at {h / 1000:0.0} km: the sea {(double.IsNaN(_seaFar) ? "not found" : $"{_seaFar:0} m from the tower ({_seaLat:0.0000}, {_seaLon:0.0000}), last call at {_lastCall / 1000:0.0} km")}{(late ? ", too late to ask" : "")}"));
            _call = late ? "go" : "open";
        }
        if (_armsAsked) { _armsAsked = false; _armsBad = true; _armsReal = EngineRisk.Dice.NextDouble() < Flaws.HalfReal; _rowsAt = double.NegativeInfinity; }
        if (s.Time - _rowsAt > 0.5 || s.Time < _rowsAt) { _rowsAt = s.Time; _rows = CallRows(s, planet, h); }
        int reds = _rows.Count(r => r.Level == 3);
        if (reds == 0) _redSince = double.NaN; else if (!(s.Time >= _redSince)) _redSince = s.Time;
        // something else went wrong after the GO, and there is still time
        if (_call == "go" && reds > _callReds && h > _lastCall + 500) { _call = "open"; _answer = ""; }
        if (_call != "open") return;
        if (reds > 0) NoWarp();
        if (_answer == "go") Answered(reds, "the pilot");
        else if (_answer == "sea") Divert(s, planet, "the pilot");
        else if (h <= _lastCall)
        {
            // one bad reading does not send a sound vehicle to the sea
            if (reds == 0) Answered(0, "all green"); else if (s.Time - _redSince >= 2) Divert(s, planet, string.Join(", ", _rows.Where(r => r.Level == 3).Select(r => $"{r.Label.ToLowerInvariant()}: {r.Value}")));
        }
        _answer = "";
    }

    private void Answered(int reds, string who)
    {
        _call = "go";
        _callReds = reds;
        if (reds > 0) { Money.Say($"{Vehicle.Id}: NO GO, and it goes on to the tower.", false); foreach (Craft c in Fleet.In(Vehicle.Id)) Fleet.Tell(c, "sent to the arms against a NO GO"); }
        else Money.Say($"{Vehicle.Id}: GO for the catch.");
        Log.Info($"'{Vehicle.Id}': GO for the catch ({who}), {reds} in red: {string.Join("; ", _rows.Select(r => $"{r.Label}: {r.Value}"))}");
    }

    private static void NoWarp()
    {
        try
        {
            if (Universe.SimulationSpeed <= 1.0001) return;
            if (Universe.IsAutoWarpActive) Universe.AutoWarpStop(true);
            Universe.SetNearestSimulationSpeed(1.0);
        }
        catch { }
    }

    // ------------------------------------------------------------------ what is looked at
    private readonly List<EngineModes.Dot> _dots = new();

    private List<PollRow> CallRows(in VehicleState s, PlanetModel planet, double h)
    {
        var l = new List<PollRow>();
        var craft = Fleet.In(Vehicle.Id).Find(c => c.Booster != _ship);
        var bad = craft?.Flaws.Where(f => f.FixedAt <= 0).ToList() ?? new();
        EngineModes.Dots(Vehicle, false, _dots);
        int sick = bad.Count(f => f.Kind is "raptor" or "gimbal" && LandsOn(craft!, f));          // it lands with one or two missing; with more it is no catch
        if (_ship)
        {
            int of = _dots.Count(d => d.Ring == 3), dead = _dots.Count(d => d.Ring == 3 && d.State == 0);
            l.Add(new PollRow("Landing engines", dead == 0 ? $"all {of} work" : $"{of - dead} of {of} work", dead == 0 ? 1 : dead == 1 ? 2 : 3));
            sick += dead;
        }
        else
        {
            int c0 = _dots.Count(d => d.Ring == 0 && d.State == 0), m = _dots.Count(d => d.Ring == 1 && d.State == 0), of = _dots.Count(d => d.Ring < 2);
            l.Add(new PollRow("Landing engines", c0 + m == 0 ? $"all {of} work" : $"{of - c0 - m} of {of} work", c0 + m == 0 ? 1 : c0 >= 2 || c0 + m >= 4 ? 3 : 2));
            sick += c0 + m;
        }
        if (bad.FindAll(f => f.Kind is "raptor" or "gimbal" && LandsOn(craft!, f)) is { Count: > 0 } found)
            l.Add(new PollRow("Found before the launch", found.Count == 1 ? Flaws.Name(found[0], craft!) : $"{found.Count} Raptors", sick >= (_ship ? 2 : 4) ? 3 : 2));
        // what it can still change its speed by, on its landing engines at sea level, against what the catches of the flights took
        double dv = 330 * 9.81 * Math.Log(s.Mass / Math.Max(s.Mass - s.PropellantMass, 1)), need = _ship ? 450 : 600;
        l.Add(new PollRow("Propellant", $"{s.PropellantMass / 1000:0} t, {dv / need:0.0} times what it needs", dv > 1.25 * need ? 1 : dv > need ? 2 : 3));
        double miss = Guidance.Diag.MissVector.Length, can = SeaCatch.Reach(_ship, h);
        if (!double.IsFinite(miss) || _ship && h > 70_000) l.Add(new PollRow("On course", "steering", 1));
        else l.Add(new PollRow("On course", miss < 1000 ? $"{miss:0} m off, it still steers" : $"{miss / 1000:0.0} km off", miss < Math.Max(0.6 * can, 1200) ? 1 : miss < Math.Max(can, 2000) ? 2 : 3));
        string kind = _ship ? "flap" : "fin";
        int many = _ship ? Flaps.Get(Vehicle)?.Units.Length ?? 0 : GridFins.Get(Vehicle)?.Fins.Length ?? 0;
        var slow = bad.FindAll(f => f.Kind == kind);
        l.Add(new PollRow(_ship ? "Flaps" : "Grid fins", slow.Count == 0 ? $"all {many} answer" : slow.Count == 1 ? Flaws.Name(slow[0], craft!) : $"{slow.Count} answer late", slow.Count == 0 ? 1 : 3));
        l.Add(new PollRow("Tower arms", _armsBad ? "one arm answers late" : "open and ready", _armsBad ? 3 : 1));
        // a booster has always come home to its own tower, whatever the ground crew does below: only a full mount or full arms are a NO GO for it
        bool taken = _catch is { } to && TowerBlocked(to, _ship), full = taken && (_ship || Tower.IsBusy(_catch!.Value.tower, Vehicle) || PadLaunch.Detect(_catch.Value.tower));
        l.Add(new PollRow("Pad below", taken ? WhyBlocked(_catch!.Value) : "free", full ? 3 : taken ? 2 : 1));
        return l;
    }

    /// <summary>An engine it lands on: the booster's inner 13, the ship's sea-level ones.</summary>
    private static bool LandsOn(Craft c, Flaw f) => Flaws.Swinging(c.Booster, Game.Starfactory.PlantSite.Layout((int)c.Kind)).Contains(f.At);

    // ------------------------------------------------------------------ the sea
    private static Vec3 ToGround(IParentBody body, Vec3 dir) => KsaBridge.V(KsaBridge.D(dir).Transform(body.GetCcf2Cci().Inverse()));
    private static Vec3 FromGround(IParentBody body, Vec3 dir) => KsaBridge.V(KsaBridge.D(dir).Transform(body.GetCcf2Cci()));

    /// <summary>The place on the water: the nearest to the tower, rather on the side it comes to by itself.</summary>
    private void FindSea(in VehicleState s, PlanetModel planet)
    {
        _seaFar = double.NaN;
        IParentBody body = Vehicle.Orbit.Parent;
        if (_catch is not { } to || body.GetOceanReference() is not { } ocean) return;
        try
        {
            double sea = (double)ocean.Level;
            Vec3 tower = KsaBridge.V(to.tower.Orbit.StateVectors.PositionCci), at = tower;
            if (!(tower.Length > 0.9 * planet.Radius)) at = tower = SiteNow();
            Vec3 way = _ship ? s.Velocity - planet.SurfaceVelocity(s.Position) : s.Position - tower;
            // far off course: where it falls, not where the tower is
            double miss = Guidance.Diag.MissVector.Length, least = 700;
            if (double.IsFinite(miss) && miss > 8000) { at = tower + Guidance.Diag.MissVector; least = 0; }
            var f = LocalFrame.At(at);
            Vec3 up = at.Normalized(), flat = way.RejectFrom(up);
            double toward = flat.LengthSquared > 1 ? Math.Atan2(Vec3.Dot(flat, f.East), Vec3.Dot(flat, f.North)) : Math.PI / 2;
            var others = Tower.CatchTowers(body).ConvertAll(t => KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci));
            Vec3 Point(double b, double d) => (at + (f.North * Math.Cos(b) + f.East * Math.Sin(b)) * d).Normalized();
            double Fine(double b, double d) => KsaBridge.Ground(body, Point(b, d), true) - sea;
            var (bearing, far, how) = SeaCatch.Place(Fine, (b, d) => !others.Exists(o => (o.Normalized() - Point(b, d)).Length * planet.Radius < 600), toward, least, SeaCatch.Reach(_ship, 1e6) / 1.1);
            var line = new System.Text.StringBuilder();
            foreach (double d in new[] { 2000.0, 4000, 5000, 5500, 6000, 7000 }) line.Append(FormattableString.Invariant($" {d:0}: {Fine(Math.PI / 2, d):0.0}"));
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': the sea, ground to the east (m):{line}; place {far:0} m off, bearing {(bearing * 57.29578 % 360 + 360) % 360:0}, choice {how}{(how > 0 ? $", ground {Fine(bearing, far):0.0} m" : "")}"));
            if (double.IsNaN(far)) return;
            _seaFar = far;
            (_seaLat, _seaLon) = KsaBridge.LatLonOf(body, Point(bearing, far) * planet.Radius);
        }
        catch (Exception ex) { Log.Debug($"the sea: {ex.Message}"); }
    }

    private void Divert(in VehicleState s, PlanetModel planet, string why)
    {
        if (_catch != null && Guidance.Diag.MissVector.Length > 8000) FindSea(s, planet);          // it falls far from the tower: the sea near there
        if (_catch is not { } to || double.IsNaN(_seaLat)) { Answered(_rows.Count(r => r.Level == 3), "no sea to go to"); return; }
        IParentBody body = Vehicle.Orbit.Parent;
        _seaOut = ToGround(body, -Tower.TowardsTower(to.tower, to.mz, _catchSite.LengthSquared > 1 ? _catchSite : SiteNow()));
        _sea = true;
        _call = "sea";
        _catch = null;                                       // the tower is free for the next one
        (TargetLat, TargetLon) = (_seaLat, _seaLon);
        TargetDescription = "the sea, NO GO for the catch";
        _body = body;
        SeaSettings();
        Guidance.RequestHover(s.Time);
        Guidance.CatchAlignHold = Guidance.FreezeLateral = Guidance.HoldForArms = false;
        foreach (Craft c in Fleet.In(Vehicle.Id)) Fleet.Tell(c, "NO GO for the catch, sent to the sea");
        Money.Say($"{Vehicle.Id}: NO GO for the catch. It comes down on the sea, {_seaFar / 1000:0.0} km from the tower.", false);
        Log.Warn(FormattableString.Invariant($"'{Vehicle.Id}': DIVERT ({why}) at {(s.Position.Length - planet.Radius) / 1000:0.0} km: to the sea {_seaFar:0} m from the tower, lat {_seaLat:0.00000} lon {_seaLon:0.00000}, gliding"));
    }

    /// <summary>The settings of the catch without the arms. Also after a load: settings are not saved.</summary>
    private void SeaSettings()
    {
        var g = Guidance.Settings.Clone();
        g.CatchEntryHeight = 0;
        g.SteerAhead = false;
        g.GateHeight = MathUtil.Clamp(g.GateHeight, 50, 100);
        g.HoverHeight = SeaCatch.Height;
        g.HoverMaxTime = Math.Max(g.HoverMaxTime, 25);
        g.TouchdownSpeed = SeaCatch.Down;
        g.TouchdownCushionTime = 0;
        if (!_ship)
        {
            // all the way on its fins: nothing lights the engines again before the landing burn (user 12-27)
            g.FinGlideSlopeGain = Math.Max(g.FinGlideSlopeGain, SeaCatch.Slope);
            g.AutoBoostback = g.CoastCorrections = false;
        }
        Guidance.Settings = g;
    }

    /// <summary>The arms did not close: away from the tower, and down there on its engines.</summary>
    private void OwnSettings()
    {
        var g = Guidance.Settings.Clone();
        TowerAway.Set(g, double.IsFinite(_awayHigh) ? _awayHigh : 80);
        Guidance.Settings = g;
    }

    /// <summary>Out along the arms' axis; over the sea the way the arms it did not come to stand.</summary>
    private Vec3 Outward(Vec3 site) => _sea || _onItsOwn ? FromGround(Vehicle.Orbit.Parent, _seaOut).RejectFrom(site.Normalized()) : -Tower.TowardsTower(_catch!.Value.tower, _catch.Value.mz, site);

    /// <summary>What it feels of the water: only that it is in it. KSA says "contact" near a coast metres up already.</summary>
    private VehicleState SeaState(in VehicleState s, Vec3 site)
    {
        var t = s;
        double bottom = Vec3.Dot(s.Position - site, site.Normalized()) - s.BottomOffset;
        t.RadarAltitude = bottom + s.BottomOffset;
        // ...or it stands on a bank that is not on the map
        t.Contact = bottom < 0.5 || s.Contact && bottom < 8 && Guidance.Phase is LandingPhase.Touchdown or LandingPhase.Landed && (s.Velocity - KsaBridge.Planet(Vehicle.Orbit.Parent).SurfaceVelocity(s.Position)).Length < 0.5;
        return t;
    }

    /// <summary>After the guidance's step. True: it is over, everything off.</summary>
    private bool SeaOver(in VehicleState s, PlanetModel planet)
    {
        Vec3 site = SiteNow(), up = site.Normalized(), v = s.Velocity - planet.SurfaceVelocity(s.Position);
        double bottom = Vec3.Dot(s.Position - site, up) - s.BottomOffset, off = (s.Position - site).RejectFrom(up).Length;
        if (_onItsOwn)
        {
            // it flies out; there, or with no propellant to go on, down
            if (Guidance.HoverHold && TowerAway.Lower(off, v.Length, s.DeltaVLeft / 9.8, _awayHigh))
            {
                Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': {off:0} m from its place, {s.DeltaVLeft / 9.8:0} s of hover left: down now"));
                Guidance.RequestTouchdown(s.Time);
            }
            if (!(s.Contact && v.Length < 1)) { _ownSince = double.NaN; return false; }
            if (double.IsNaN(_ownSince)) _ownSince = s.Time;
            if (s.Time - _ownSince < 1.5) return false;
            Log.Warn($"'{Vehicle.Id}': stands on the ground, not caught");
        }
        else
        {
            if (Guidance.Phase == LandingPhase.Hover && _seaCatch.Enough(s.Time, bottom, off, v.Length, s.DeltaVLeft / 9.8))
            {
                Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': stood {bottom:0.0} m over the water, {off:0.0} m from its place, as if in the arms: down into the sea"));
                Guidance.RequestTouchdown(s.Time);
            }
            if (Guidance.Phase is not (LandingPhase.Touchdown or LandingPhase.Landed)) { _seaTouch = double.NaN; return false; }
            if (double.IsNaN(_seaTouch)) _seaTouch = s.Time;
            if (s.Time - _seaTouch < 3) return false;
        }
        if (_seaDown) return true;
        _seaDown = true;
        int n = KsaBridge.ShutdownEngines(Vehicle);
        Control.SetEngine(false, 0);
        Control.ManualOnRelease = true;                  // it falls over by itself
        if (_sea) Fleet.Splashed(Vehicle.Id);
        Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': {(_sea ? "in the sea" : "down")}, {off:0} m from its place, {n} engine controller(s) shut down, propellant left {Vehicle.PropellantMass / 1000:0.0} t"));
        return true;
    }

    /// <summary>For mission control's list of what has happened: let through against a NO GO; the arms that did not close.</summary>
    internal (bool against, bool jam, bool away) CatchTold => (_call == "go" && _callReds > 0, _armsJam, _onItsOwn);

    /// <summary>
    /// The arms are told to close and one of them does not answer as it should: it was let through against a NO GO, or it is a real fault nobody could know of. True: it sticks, there is no
    /// catch, and this moves them (TowerAway): one comes in, the other late and only part of the way; then they open again and the vehicle flies out from between them.
    /// </summary>
    private bool ArmsJammed(double hBottom, in VehicleState s, Vec3 site, double open, double pre)
    {
        if (!_armsJam)
        {
            bool test = _armsStick;
            _armsStick = false;
            if (test) _armsBad = _armsReal = true;
            if (!_armsBad) return false;
            _armsBad = false;
            if (!_armsReal) return false;                                // it was the sensor
            _armAt = s.Time;
            _armRight = EngineRisk.Dice.NextDouble() < 0.5;
            if (!test && EngineRisk.Dice.NextDouble() >= Flaws.Harm)
            {
                _armLazy = true;                                         // late, but it closes
                Log.Info($"'{Vehicle.Id}': the {(_armRight ? "right" : "left")} arm answers late");
                return false;
            }
            _armsJam = true;
            Money.Say("One of the tower's arms is stuck.", false);
            Log.Warn(FormattableString.Invariant($"'{Vehicle.Id}': the {(_armRight ? "right" : "left")} arm sticks, {hBottom:0.0} m above the catch"));
        }
        var mz = _catch!.Value.mz;
        double t = s.Time - _armAt;
        if (TowerAway.Plain(_ship, t, hBottom))
        {
            double wide = Math.Min(open, TowerAway.Wide);
            Tower.Drive(mz, "ArmLeft", wide);
            Tower.Drive(mz, "ArmRight", wide);
            FlyOut(s, site, hBottom);
            return true;
        }
        var (good, bad) = TowerAway.Arms(t);
        Tower.Drive(mz, "ArmLeft", open + (pre - open) * (_armRight ? good : bad));
        Tower.Drive(mz, "ArmRight", open + (pre - open) * (_armRight ? bad : good));
        return true;
    }

    /// <summary>A lazy arm stays open a moment longer than the other.</summary>
    private double LazyArm(bool right, double goal, double open, double now) => _armLazy && right == _armRight && now - _armAt < TowerAway.Lazy ? open : goal;

    /// <summary>No catch (user 12-29: "evita chocarse contra la torre y se desvia lo que pueda hacia fuera"): out along the open side of the arms at the height it has, and down there.</summary>
    private void FlyOut(in VehicleState s, Vec3 site, double hBottom)
    {
        IParentBody body = Vehicle.Orbit.Parent;
        Vec3 way = Outward(site), up = site.Normalized();
        var (lat, lon) = KsaBridge.LatLonOf(body, site);
        double hover = s.DeltaVLeft / 9.8, top = site.Length + Math.Max(hBottom, _ship ? 9 : 13), far = TowerAway.Far(hover, top - KsaBridge.SiteFromLatLon(body, lat, lon).Length);
        for (double d = far; d >= 120; d -= 10) if (OpenGround(site + way * d)) { far = d; break; }
        _seaOut = ToGround(body, way);
        _onItsOwn = true;
        _catch = null;                                       // the tower is free for the next one
        _body = body;
        (TargetLat, TargetLon) = KsaBridge.LatLonOf(body, site + way * far);
        _awayHigh = top - SiteNow().Length;          // over the ground out there
        TargetDescription = "away from the tower, its arms are stuck";
        OwnSettings();
        Guidance.RequestHover(s.Time);
        Guidance.CatchAlignHold = Guidance.FreezeLateral = Guidance.HoldForArms = false;
        foreach (Craft c in Fleet.In(Vehicle.Id)) Fleet.Tell(c, "Not caught, a tower arm stuck: it flew away from the tower");
        Money.Say($"{Vehicle.Id}: no catch. It flies away from the tower and comes down {far:0} m from it.", false);
        Log.Warn(FormattableString.Invariant($"'{Vehicle.Id}': no catch, away from the tower at {hBottom:0.0} m above it: {far:0} m out ({TargetLat:0.00000}, {TargetLon:0.00000}), {_awayHigh:0} m over the ground there, {hover:0} s of hover left"));
    }

    /// <summary>Nothing built, no stand and no transporter where it comes down.</summary>
    private static bool OpenGround(Vec3 atCci)
    {
        if (Game.GroundCrew.GroundOps.Yard is not { } yard || Game.GroundCrew.GroundSite.Earth is not { } earth) return true;
        var p = Game.GroundCrew.GroundSite.Read(KsaBridge.D(atCci).Transform(earth.GetCci2Ccf()), new Brutal.Numerics.double3(0, 0, 1));
        var at = new Game.GroundCrew.Pt(p.E, p.N);
        return yard.Net.Free(at) >= 20 && !yard.Stands.Exists(q => (q.At - at).Len < 45) && !yard.Rigs.Exists(q => (new Game.GroundCrew.Pt(q.E, q.N) - at).Len < 45);
    }

    // ------------------------------------------------------------------ drawn
    /// <summary>The windows of every vehicle being asked about. Gives how many are open.</summary>
    internal static int DrawCalls(IGameViewport vp, int place)
    {
        if (Game.Control.ControlRoom.On) return place;          // there its screens ask it (Called, Answer)
        foreach (var ap in Autopilots.Driving())
            if (ap.DriverKind == DriverKind.Landing && ap.Landing.CallOpen && ap.Landing.DrawCall(vp, place) is var key) { place++; if (key.Length > 0) ap.Landing._answer = key; }
        return place;
    }

    /// <summary>What is asked now, for mission control's screens; null: nothing.</summary>
    internal PollPanel? Called() { if (!CallOpen || Owner.DriverKind != DriverKind.Landing) return null; var p = new PollPanel(); FillCall(p); return p; }
    /// <summary>"go" or "sea", from mission control.</summary>
    internal void Answer(string key) { if (CallOpen && key is "go" or "sea") _answer = key; }

    private string DrawCall(IGameViewport vp, int place)
    {
        PollPanel p = CallPanels.GetValue(this, static _ => new PollPanel());
        FillCall(p);
        return p.Draw(vp, "catch_" + Vehicle.Id, place);
    }

    private void FillCall(PollPanel p)
    {
        int no = _rows.Count(r => r.Level == 3), mind = _rows.Count(r => r.Level == 2);
        double h = _callHeight, left = h - _lastCall, down = -Guidance.Diag.VerticalSpeed;
        p.Title = $"CATCH {Vehicle.Id}: GO / NO GO";
        p.Left = down > 1 && left > 0 ? Dur.Of(left / down) : "";
        double risk = 1 - (1 - (_armsBad ? Flaws.Harm * Flaws.HalfReal : 0)) * (Fleet.In(Vehicle.Id).SelectMany(c => c.Flaws.Where(f => f.FixedAt <= 0 && (f.Kind is "fin" or "flap" || LandsOn(c, f)))).Aggregate(1.0, (a, f) => a * (1 - Flaws.Risk(f))));
        p.Text = new[]
        {
            double.IsNaN(_seaFar) ? "There is no sea near: it goes to the arms." : no == 0 ? "It goes to the arms by itself if you say nothing." : risk > 0.01 ? $"On to the arms, it goes wrong with a chance of {risk * 100:0} %." : "It should not come to the arms like this.",
            double.IsNaN(_seaFar) ? "" : no == 0 ? $"The other way: down on the sea, {_seaFar / 1000:0.0} km from the tower." : $"Say nothing and it goes down on the sea, {_seaFar / 1000:0.0} km off.",
        };
        p.Rows = _rows;
        var dots = new List<PollDot>();
        foreach (var d in _dots) if (_ship || d.Ring < 3) dots.Add(new PollDot(d.Y, d.Z, d.Ring == 4 ? 1.13f : 0.6f, d.State == 0 ? 3 : d.Doubt ? 4 : d.Ring is 0 or 1 or 3 ? 1 : -1));
        p.Dots = dots;
        p.Verdict = no > 0 ? ($"NO GO: {no} {(no == 1 ? "line" : "lines")} in red", 3) : mind > 0 ? ("GO, with less to spare", 2) : ("GO FOR THE CATCH", 1);
        p.Buttons.Clear();
        p.Buttons.Add(no > 0 ? ("ON TO THE ARMS", "go", 2) : ("GO FOR THE CATCH", "go", 1));
        if (!double.IsNaN(_seaFar)) p.Buttons.Add(("DOWN ON THE SEA", "sea", no > 0 ? 1 : 0));
    }
}
