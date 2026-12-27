using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KittenJeb.Game.GroundCrew;

/// <summary>Where something stands at Starbase: metres east and north of Pad 2's mount, height over the ground, heading (rad, east towards north).</summary>
internal readonly record struct GPose(double E, double N, double Z, double H)
{
    public Pt At => new(E, N);
}

/// <summary>A ship's or a booster's measures, from its reference part's origin.</summary>
internal class Shape
{
    public bool Booster;
    /// <summary>How far its base is under the origin, and the underside of what the arms take it by over it (m).</summary>
    public double Base, Pin;
    /// <summary>The heading of the reference part's Y axis on the launch mount, from the mount's own.</summary>
    public double OnMount;
    // measured in the stacks (12-26): the origins over the ground, on the mount, the same in all four of them
    public const double ShipZ = 101.071, BoosterZ = 47.721, Turn = 35.53 * Math.PI / 180;
    public double MountZ => Booster ? BoosterZ : ShipZ;
    /// <summary>Its turn from a stand's heading when the arms have put it there: what a new one is set down with.</summary>
    public double OnStand => GroundYard.Wrap(OnMount + ArmsLogic.Reach - ArmsLogic.SlotTurn);
}

/// <summary>Settle (last: the saved games keep the numbers): what a catch left in the arms is put as the arms take one from the mount.</summary>
internal enum ArmStage { Ready, Close, Seat, Raise, Swing, Wait, Lower, Open, Away, Over, Settle }

/// <summary>What the arms of one tower are doing: a vehicle from the mount (or as caught) onto a stand, or from a stand onto the mount.</summary>
internal sealed class ArmJob
{
    public int Pad { get; set; }
    public string Vehicle { get; set; } = "";
    public bool Booster { get; set; }
    /// <summary>Down: onto a stand. Up: onto the mount.</summary>
    public bool Up { get; set; }
    public ArmStage Stage { get; set; }
    /// <summary>The carriage's turn about its pivot (rad), and its rate.</summary>
    public double Yaw { get; set; }
    public double YawV { get; set; }
    public double LiftV { get; set; }
    /// <summary>The vehicle in the arms: how it hangs against the nominal place (m, rad; the carriage's frame), and its height over the carriage.</summary>
    public double Dx { get; set; }
    public double Dy { get; set; }
    public double Dh { get; set; }
    public double Over { get; set; }
    public bool Hangs { get; set; }
    /// <summary>Taken as the catch left it: already in the arms.</summary>
    public bool Caught { get; set; }
    /// <summary>There is a booster on the mount, under what the arms carry.</summary>
    public bool OverBooster { get; set; }
    /// <summary>How far out the pushers are (0..1 of their way, the left one's). Null: not looked at yet.</summary>
    public double? Push { get; set; }
    /// <summary>Seconds in this stage.</summary>
    public double T { get; set; }
    /// <summary>The most that what hangs was seen off the arms' height (m): for the log.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double Apart;
    /// <summary>Where the arms were at first, and go back to.</summary>
    public double Lift0 { get; set; }
    public double Arms0 { get; set; } = -1;
    public string Say { get; set; } = "";
}

/// <summary>The tower as the sequence sees it: the game's (GroundArms), or a made up one in the bench.</summary>
internal interface ICrane
{
    GPose Mount { get; }
    /// <summary>Where a clip is, 0..1, and where it is to go.</summary>
    double Clip(string clip);
    void Drive(string clip, double to);
    double ArmsFor(double gap);
    /// <summary>The ship's arm away; for a booster the mount's hold-downs and its umbilicals open too.</summary>
    void Disconnect(bool booster);
    bool Disconnected { get; }
    /// <summary>The shut arms' catch point over the mount's ground with the carriage at the top; and how far the middle between the arms looks past the mount (rad, about the axis
    /// they turn about). Read from the tower itself: copied by hand once, wrongly (12-26: 10 m too high and 11.4 deg off, an arm through the nose).</summary>
    double CatchZ { get; }
    double Aim { get; }
    /// <summary>The landing rails of the two arms, 0..1 each.</summary>
    void Rails(double left, double right);
    /// <summary>The pushers of the two arms, 0..1 each.</summary>
    void Pushers(double left, double right);
    /// <summary>Where a clip will be after a step of dt seconds.</summary>
    double Soon(string clip, double dt);
    /// <summary>Seconds a clip takes from end to end.</summary>
    double Length(string clip);
    /// <summary>Where the job's vehicle is and what it is; false: not there.</summary>
    bool See(ArmJob j, out GPose at, out Shape shape);
    bool TakeOver();
    /// <summary>Lets go of what holds the vehicle. Its name from then on; null: not yet.</summary>
    string? Take(ArmJob j);
    /// <summary>A stand for it, empty, in the slot, held up by its transporter.</summary>
    Stand? Ready(ArmJob j);
    void OnStand(ArmJob j, Stand s, GPose at);
    void OnMount(ArmJob j);
    void Say(string s);
    double Paving(double e);
}

/// <summary>
/// The tower's arms as a crane (user 12-26: "que los brazos bajen la ship y el booster al stand"): they take the ship under its pins and the booster under its
/// fins, lift, turn a quarter of the way round the tower and lower it onto the stand waiting beside the mount; and back. No KSA in here.
/// </summary>
internal static class ArmsLogic
{
    /// <summary>What bears: how far the landing rails come up (both the same since the arms stand upright, Tower.Plumb) and their top over the
    /// catch point then, under the ship's pins and the booster's fins (tools/starfactory/contact.py, the real meshes, 12-27; measured in the game before: nothing found under warp).</summary>
    public static (double left, double right, double top) Bearing(bool booster) => booster ? (0.405, 0.405, 1.36) : (0.28, 0.28, 1.10);
    /// <summary>How far under the pins the arms wait to shut.</summary>
    private const double Under = 1.9;

    // the mount part's frame (y, z; metres): the axis the arms turn about, measured 12-26
    public static readonly Pt Pivot = new(-17.116, -11.617);
    // the arms turn 65 deg from the mount to the stand (90 until 12-27, user: "giran muchisimo"): the least with 2 m free to the trench's wall (tools/starfactory/net.py, turnroom.py)
    public const double Travel = 101.315, Reach = 65 * Math.PI / 180, SlotTurn = 34.17 * Math.PI / 180 + Reach;
    public const double OpenGap = 23, ShutGap = 10.1;
    /// <summary>Open over a ship's stand: 3 m to the ship, 2.4 m to the fins of the booster that stays on the mount (finroom.py; at 23 they go through it).</summary>
    public const double ShipGap = 16;
    /// <summary>The arms for a launch: as wide as they go, 11.3 m to the flaps and fins of the stack that flies past, 1.9 m to the tower (tools/starfactory/launchroom.py). At the 23 m a stacking
    /// left them there were 0.64 m (user 12-27: "no estan abiertos como en la vida real").</summary>
    public const double LaunchOpen = 0.05;
    private const double LiftMax = 0.9, FreeMax = 2.4, YawMax = 1.5 * Math.PI / 180, YawAcc = 0.25 * Math.PI / 180, LiftAcc = 0.25;
    /// <summary>The base of what hangs, over the ground, to clear the mount's ring with its engines, or the booster under it; and the arms, to clear the top of what stands on a stand.</summary>
    private const double ClearRing = 24.4, ClearBooster = 86, ClearTop = 92;

    /// <summary>A point of the mount's frame at the site, and back.</summary>
    public static Pt World(GPose m, Pt p) { double c = Math.Cos(m.H), s = Math.Sin(m.H); return new(m.E + p.E * c - p.N * s, m.N + p.E * s + p.N * c); }
    public static Pt Local(GPose m, Pt w) { double c = Math.Cos(m.H), s = Math.Sin(m.H); double e = w.E - m.E, n = w.N - m.N; return new(e * c + n * s, n * c - e * s); }
    private static Pt Turn(Pt p, double a) { double c = Math.Cos(a), s = Math.Sin(a); Pt d = p - Pivot; return new(Pivot.E + d.E * c - d.N * s, Pivot.N + d.E * s + d.N * c); }

    /// <summary>On the launch mount, as it was built.</summary>
    public static GPose OnMount(GPose m, Shape b) => new(m.E, m.N, m.Z + b.MountZ, m.H + b.OnMount);

    /// <summary>Where the arms hold it now, or `dt` seconds of the game further on: the step it is placed for moves the carriage too (12-27: it hung a step behind, metres under warp).</summary>
    public static GPose Hanging(ArmJob j, ICrane c, Shape b, double dt = 0)
    {
        GPose m = c.Mount;
        Pt w = World(m, Turn(new Pt(j.Dx, j.Dy), j.Yaw));
        return new GPose(w.E, w.N, m.Z + Carriage(c, dt) + j.Over, m.H + b.OnMount + j.Yaw + j.Dh);
    }

    public static double Carriage(ICrane c, double dt = 0) { double l = dt > 0 ? c.Soon("Lift", dt) : c.Clip("Lift"); return c.CatchZ - Travel * (double.IsNaN(l) ? 0 : l); }

    /// <summary>From how it stands or hangs now: how the arms have it.</summary>
    private static void Grip(ArmJob j, ICrane c, Shape b, GPose at)
    {
        GPose m = c.Mount;
        Pt p = Turn(Local(m, at.At), -j.Yaw);
        j.Dx = p.E; j.Dy = p.N; j.Dh = GroundYard.Wrap(at.H - m.H - b.OnMount - j.Yaw); j.Over = at.Z - m.Z - Carriage(c);
        j.Hangs = true;
    }

    private static double Toward(double x, double to, ref double v, double max, double acc, double dt)
    {
        double left = to - x, dir = Math.Sign(left), want = Math.Min(max, Math.Sqrt(2 * acc * Math.Abs(left)) + acc * 0.02);
        if (v * dir < 0) v = 0;
        v = dir * Math.Min(want, Math.Abs(v) + acc * dt);
        if (Math.Abs(left) <= Math.Abs(v) * dt || Math.Abs(left) < 1e-6) { v = 0; return to; }
        return x + v * dt;
    }

    /// <summary>The carriage towards a height over the mount's ground. True: there.</summary>
    private static bool Lift(ArmJob j, ICrane c, double z, double max, double dt)
    {
        double now = c.Clip("Lift");
        if (double.IsNaN(now)) return true;
        double to = Math.Clamp((c.CatchZ - z) / Travel, 0, 1), v = j.LiftV;
        double next = Toward(now * Travel, to * Travel, ref v, max, LiftAcc * Math.Max(1, max), dt);
        j.LiftV = v;
        c.Drive("Lift", next / Travel);
        return Math.Abs(now - to) * Travel < 0.01;
    }

    private static bool Swing(ArmJob j, double to, double dt)
    {
        double v = j.YawV;
        j.Yaw = Toward(j.Yaw, to, ref v, YawMax, YawAcc, dt);
        j.YawV = v;
        return j.Yaw == to;
    }

    /// <summary>What hangs in the arms slides on the rails, and turns, to this place in them, slowly. True: there.</summary>
    private static bool Draw(ArmJob j, Pt to, double dh, double dt)
    {
        Pt d = to - new Pt(j.Dx, j.Dy);
        double k = d.Len < 1e-9 ? 1 : Math.Min(1, Math.Min(0.25, 0.03 + 0.8 * d.Len) * dt / d.Len), t = GroundYard.Wrap(dh - j.Dh), a = Math.Min(0.6 * Math.PI / 180, 0.001 + 0.8 * Math.Abs(t)) * dt;
        j.Dx += d.E * k; j.Dy += d.N * k;
        j.Dh = GroundYard.Wrap(j.Dh + Math.Clamp(t, -a, a));
        return d.Len * (1 - k) < 0.005 && Math.Abs(t) <= a + 0.001;
    }

    /// <summary>The pushers (user 12-27: "que parezca que estan moviendo la ship y booster"): their fingers' fronts with the pushers all the way back, from the axis the arms turn about, and their
    /// way (tools: build/gview/push1.py). They stand at what they push on the tower's side of it: a ship's pins, a booster's fins. Only looks: they have no colliders, nothing is moved by them.</summary>
    private const double PushFrom = 11.13, PushWay = 10.11, PushSpeed = 0.8;
    private static double Behind(bool booster) => booster ? 1.56 : 0.34;
    /// <summary>The right one's place: the pins and the fins do not stand square to the arms.</summary>
    public static double PushRight(double left, bool booster) => Math.Clamp(left - (booster ? 0.30 : 0.22) / PushWay, 0, 1);
    /// <summary>Where the left one belongs, with the middle of what hangs this far from the axis (m).</summary>
    public static double PushTo(double from, bool booster) => double.IsFinite(from) ? Math.Clamp((from - Behind(booster) - PushFrom) / PushWay, 0, 1) : 0;
    /// <summary>On towards there, no faster than a machine goes.</summary>
    public static double PushStep(double now, double to, double dt) => now + Math.Clamp(to - now, -PushSpeed / PushWay * dt, PushSpeed / PushWay * dt);

    private static bool ArmsTo(ICrane c, double f)
    {
        c.Drive("ArmLeft", f); c.Drive("ArmRight", f);
        return Math.Abs(c.Clip("ArmLeft") - f) < 0.002 && Math.Abs(c.Clip("ArmRight") - f) < 0.002;
    }
    private static bool Arms(ICrane c, double gap) => ArmsTo(c, c.ArmsFor(gap));

    /// <summary>The tower ahead of its clips: under warp many moments go by in one frame, and KSA moves the clips only once, after them.</summary>
    private sealed class Ahead : ICrane
    {
        private readonly ICrane _c;
        private readonly Dictionary<string, double> _at = new(), _goal = new();
        public Ahead(ICrane c) { _c = c; }
        public GPose Mount => _c.Mount;
        public double CatchZ => _c.CatchZ;
        public double Aim => _c.Aim;
        public bool Disconnected => _c.Disconnected;
        public double Length(string clip) => _c.Length(clip);
        public double Clip(string clip)
        {
            if (_at.TryGetValue(clip, out double x)) return x;
            _goal.TryAdd(clip, _c.Soon(clip, 1e9));
            return _at[clip] = _c.Clip(clip);
        }
        public void Drive(string clip, double to) { Clip(clip); _goal[clip] = to; _c.Drive(clip, to); }
        public double Soon(string clip, double dt) { double x = Clip(clip), r = dt / Length(clip); return x + Math.Clamp(_goal[clip] - x, -r, r); }
        public void Go(double dt) { foreach (string k in new List<string>(_at.Keys)) _at[k] = Soon(k, dt); }
        public double ArmsFor(double gap) => _c.ArmsFor(gap);
        public void Disconnect(bool booster) => _c.Disconnect(booster);
        public void Rails(double left, double right) => _c.Rails(left, right);
        public void Pushers(double left, double right) => _c.Pushers(left, right);
        public bool See(ArmJob j, out GPose at, out Shape shape) => _c.See(j, out at, out shape);
        public bool TakeOver() => _c.TakeOver();
        public string? Take(ArmJob j) => _c.Take(j);
        public Stand? Ready(ArmJob j) => _c.Ready(j);
        public void OnStand(ArmJob j, Stand s, GPose at) => _c.OnStand(j, s, at);
        public void OnMount(ArmJob j) => _c.OnMount(j);
        public void Say(string s) => _c.Say(s);
        public double Paving(double e) => _c.Paving(e);
    }

    /// <summary>Where the pushers belong now: at it from when the arms have it until it stands, else all the way back.</summary>
    private static double Pushed(ArmJob j, ICrane c)
    {
        if (j.Stage is not (ArmStage.Seat or ArmStage.Raise or ArmStage.Swing or ArmStage.Wait or ArmStage.Lower or ArmStage.Settle)) return 0;
        if (j.Hangs) return PushTo((new Pt(j.Dx, j.Dy) - Pivot).Len, j.Booster);
        return c.See(j, out GPose at, out _) ? PushTo((Local(c.Mount, at.At) - Pivot).Len, j.Booster) : 0;
    }

    /// <summary>One moment of a job, and the pushers after what it did. True: it is over.</summary>
    private static bool Moment(ArmJob j, ICrane c, double dt, int pace, bool fresh = true)
    {
        bool over = Step(j, c, dt, pace, fresh);
        if (j.Push is not { } was) { was = c.Clip("Pushers"); if (!double.IsFinite(was)) was = 0; }
        double push = over ? 0 : PushStep(was, Pushed(j, c), Math.Min(dt, 0.25) * Math.Clamp(pace, 1, 3));
        j.Push = push;
        c.Pushers(push, PushRight(push, j.Booster));
        return over;
    }

    /// <summary>The time of one frame, whatever the warp (it was 0.25 s of the game at most: over x15 the arms went no faster, user 12-27). One stage at a time, so that what is drawn
    /// has caught up before the next. True: the job is over.</summary>
    public static bool Run(ArmJob j, ICrane c, double dt, int pace)
    {
        if (!(dt > 0)) return false;
        double lift = c.Clip("Lift");
        if (Math.Abs(c.Soon("Lift", 1e9) - lift) * Travel > 0.25) return false;          // the carriage is still on its way to where the last frame sent it
        dt = Math.Min(dt, 30);
        int n = (int)Math.Ceiling(dt / 0.25 - 1e-9);
        if (n <= 1) return Moment(j, c, dt, pace);
        var a = new Ahead(c);
        ArmStage was = j.Stage;
        for (int i = 0; i < n && j.Stage == was; i++)
        {
            if (Moment(j, a, dt / n, pace, i == 0)) return true;
            a.Go(dt / n);
        }
        return false;
    }

    /// <summary>One moment of a job. True: it is over. `fresh`: the vehicle is seen where the clips are.</summary>
    private static bool Step(ArmJob j, ICrane c, double dt, int pace, bool fresh = true)
    {
        dt = Math.Min(dt, 0.25) * Math.Clamp(pace, 1, 3);
        if (!(dt > 0)) return false;
        j.T += dt;
        GPose m = c.Mount;
        bool there = c.See(j, out GPose at, out Shape b);
        void To(ArmStage s) { j.Stage = s; j.T = 0; j.LiftV = 0; j.YawV = 0; }
        if (j.Hangs && !there) { if (j.T > 30) { j.Hangs = false; To(ArmStage.Open); } return false; }        // taken away, or gone
        if (j.Hangs && fresh) j.Apart = Math.Max(j.Apart, Math.Abs(at.Z - m.Z - Carriage(c) - j.Over));
        double pin = at.Z + b.Pin - m.Z, mount = -c.Aim, stand = Reach - c.Aim;          // the arms' turn with their middle on the mount, on the slot
        switch (j.Stage)
        {
            case ArmStage.Ready:
            {
                if (!there) return j.T > 10;
                if (j.Caught)
                {
                    j.Say = "waits for it to hang still";
                    if (!c.TakeOver()) return j.T > 120;
                    if (j.Up) c.Disconnect(j.Booster);          // straight to the mount: its hold-downs open, the ship's arm out of the way
                    Grip(j, c, b, at);
                    To(ArmStage.Settle);
                    return false;
                }
                c.Disconnect(j.Booster);
                bool open = Arms(c, !j.Booster && j.Up && (Carriage(c) > ClearTop || j.Yaw != 0) ? ShipGap : OpenGap);
                c.Drive("Rails", 0);
                // to a stand: over the top of what stands there, then round, then down about it
                bool round = !j.Up ? open && Swing(j, mount, dt) : j.Yaw == stand || open && Carriage(c) > ClearTop && Swing(j, stand, dt);
                bool low = open && Lift(j, c, round ? pin - Under : j.Up ? c.CatchZ : Carriage(c), FreeMax, dt);
                j.Say = !open ? "the arms open" : !round ? j.Up ? "the arms go round to the stand" : "the arms line up with it" : "the arms go to its pins";
                if (low && round && c.Disconnected) To(ArmStage.Close);
                return false;
            }
            case ArmStage.Settle:
            {
                // the catch shuts each arm on the hull where it hangs, off their middle and near the tower: carried out to the mount like that, an arm went through it (user 12-27)
                j.Say = "the arms take it in their middle";
                var (left, right, top) = Bearing(j.Booster);
                c.Rails(left, right);
                double over = top - b.Pin;          // the origin over the carriage, with its pins on the rails
                j.Over += Math.Clamp(over - j.Over, -0.12 * dt, 0.12 * dt);
                double shut = c.ArmsFor(ShutGap), l = c.Clip("ArmLeft"), r = c.Clip("ArmRight");
                if (l > shut + 0.0005 || r > shut + 0.0005) { c.Drive("ArmLeft", Math.Min(l, shut)); c.Drive("ArmRight", Math.Min(r, shut)); return false; }          // the one too near opens first
                Pt mid = Turn(new Pt(0, 0), -mount) - Pivot, d = new Pt(j.Dx, j.Dy) - Pivot;
                double along = (d.E * mid.E + d.N * mid.N) / (mid.Len * mid.Len);
                if (Math.Abs((j.Push ?? 0) - Pushed(j, c)) * PushWay > 0.05 && j.T < 20) return false;          // the pushers at it first
                if (!Draw(j, Pivot + new Pt(mid.E * along, mid.N * along), j.Dh, dt)) return false;
                if (Arms(c, ShutGap) && Math.Abs(j.Over - over) < 0.001 && j.T > 1) To(ArmStage.Raise);
                return false;
            }
            case ArmStage.Close:
                j.Say = "the arms close";
                if (Arms(c, ShutGap) && j.T > 1) To(ArmStage.Seat);
                return false;
            case ArmStage.Seat:
            {
                j.Say = "the arms take its weight";
                var (left, right, top) = Bearing(j.Booster);
                c.Rails(left, right);
                // not seen: it is loose already, under another name (12-27: an HLS leaves its stack as "S50_1"; the arms went home without it)
                if (there && !Lift(j, c, pin - top, 0.3, dt) && j.T < 300) return false;
                if (c.Take(j) is not { } name) { if (!there && j.T > 330) { To(ArmStage.Open); return false; } if (j.T > 8) j.Say = "waits to be let go: somebody must be at Starbase"; return false; }
                j.Vehicle = name;
                if (!c.See(j, out at, out b)) return false;
                Grip(j, c, b, at);
                c.Say(FormattableString.Invariant($"arms of pad {j.Pad} have '{name}' (rails {top:0.00} m, {at.Z + b.Pin - m.Z - Carriage(c) - top:+0.00;-0.00} m over them, off the axis {Math.Sqrt(j.Dx * j.Dx + j.Dy * j.Dy):0.00} m, {j.Dh * 180 / Math.PI:0.0} deg)"));
                To(ArmStage.Raise);
                return false;
            }
            case ArmStage.Raise:
            {
                double min = !j.Booster && (j.OverBooster || j.Up) ? ClearBooster : ClearRing;
                j.Say = "lifting";
                if (Lift(j, c, Math.Min(c.CatchZ, Math.Max(Carriage(c), min + b.Base - j.Over)), LiftMax, dt)) To(ArmStage.Swing);
                return false;
            }
            case ArmStage.Swing:
                j.Say = j.Up ? "over to the mount" : "over to the stand";
                // along the rails to where it will be set down, one caught nearer the tower too
                // and not lowered before it is there: one caught metres off went down crooked over the booster (GroundBench, 12-27)
                bool drawn = Draw(j, Turn(new Pt(0, 0), -mount), j.Up ? -mount : j.Dh, dt);
                if (Swing(j, j.Up ? mount : stand, dt) && drawn) To(j.Up ? ArmStage.Lower : ArmStage.Wait);
                return false;
            case ArmStage.Wait:
                j.Say = $"waits for a {(j.Booster ? "booster" : "ship")} stand";
                if (c.Ready(j) != null) To(ArmStage.Lower);
                return false;
            case ArmStage.Lower:
            {
                Stand? s = j.Up ? null : c.Ready(j);
                if (!j.Up && s == null) { j.Say = "waits for the stand"; j.LiftV = 0; return false; }
                GPose h = Hanging(j, c, b), end = j.Up ? OnMount(m, b) : new GPose(s!.E, s.N, c.Paving(s.E) + s.Seat + b.Base, h.H);
                double left = h.Z - end.Z;
                // the last metres slowly, and drawn to its exact place meanwhile
                Lift(j, c, Carriage(c) - left, left > 4 ? LiftMax : Math.Clamp(0.22 * left, 0.12, LiftMax), dt);
                bool still = left > 7 || Draw(j, Turn(Local(m, end.At), -j.Yaw), j.Up ? GroundYard.Wrap(j.Dh + end.H - h.H) : j.Dh, dt);
                j.Say = FormattableString.Invariant($"lowering, {Math.Max(0, left):0.0} m to go");
                if (left > 0.02 || !still) return false;
                j.Hangs = false;
                if (j.Up) c.OnMount(j); else c.OnStand(j, s!, h with { E = end.E, N = end.N, Z = end.Z });
                To(ArmStage.Open);
                return false;
            }
            case ArmStage.Open:
                j.Say = "the arms open";
                Lift(j, c, Carriage(c) - (j.T < 2 ? 0.5 : 0), 0.3, dt);
                if (j.T > 2) c.Rails(0, 0);
                if (j.T > 2 && Arms(c, j.Booster || j.Up ? OpenGap : ShipGap)) To(ArmStage.Away);
                return false;
            case ArmStage.Away:
                j.Say = "the arms go back";
                // over the top of what stands on the stand before they turn
                if (j.Yaw < 0) { Swing(j, 0, dt); return false; }
                if (j.Yaw > 0) { Lift(j, c, c.CatchZ, FreeMax, dt); if (Carriage(c) > ClearTop) Swing(j, 0, dt); return false; }
                bool up = Lift(j, c, c.CatchZ - Math.Clamp(j.Lift0, 0, 1) * Travel, FreeMax, dt);
                double rest = j is { Up: true, Booster: false } ? LaunchOpen : j.Arms0;          // a ship on its booster: wide open, ready for the launch
                if (up && (rest < 0 || ArmsTo(c, rest))) { j.Say = ""; To(ArmStage.Over); }
                return false;
            default:
                return true;
        }
    }
}
