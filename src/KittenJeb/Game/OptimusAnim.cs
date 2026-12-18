using System;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using O = KittenJeb.Game.OptimusGeo;

namespace KittenJeb.Game;

/// <summary>A rigid transform: rotation then translation (as Blender's matrices; Then = "this @ b").</summary>
internal readonly struct ORt
{
    public readonly doubleQuat R;
    public readonly double3 T;
    public ORt(doubleQuat r, double3 t) { R = r; T = t; }
    public static ORt Id => new(doubleQuat.Identity, double3.Zero);
    public static ORt Tr(double3 t) => new(doubleQuat.Identity, t);
    public static ORt Tr(double x, double y, double z) => new(doubleQuat.Identity, new double3(x, y, z));
    public static ORt Rot(double3 axis, double a) => new(doubleQuat.CreateFromAxisAngle(axis, a), double3.Zero);
    /// <summary>this ∘ b: b first, then this.</summary>
    public ORt Then(ORt b) => new(doubleQuat.Concatenate(b.R, R), b.T.Transform(R) + T);
    public double3 Apply(double3 p) => p.Transform(R) + T;
    public ORt Inverse() { doubleQuat ri = R.Inverse(); return new ORt(ri, (-T).Transform(ri)); }
    public double4x4 Matrix() => double4x4.CreateFromQuaternion(R) * double4x4.CreateTranslation(T);
    public static readonly double3 X = new(1, 0, 0), Y = new(0, 1, 0), Z = new(0, 0, 1);
    /// <summary>Normalised lerp of two rotations (the shorter way).</summary>
    public static doubleQuat Nlerp(doubleQuat a, doubleQuat b, double t)
    {
        double d = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
        double s = d < 0 ? -1 : 1;
        var q = new doubleQuat(a.X + (s * b.X - a.X) * t, a.Y + (s * b.Y - a.Y) * t, a.Z + (s * b.Z - a.Z) * t, a.W + (s * b.W - a.W) * t);
        double n = Math.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W);
        return n > 1e-12 ? new doubleQuat(q.X / n, q.Y / n, q.Z / n, q.W / n) : b;
    }
    public static ORt Blend(ORt a, ORt b, double t) => new(Nlerp(a.R, b.R, t), double3.Lerp(a.T, b.T, t));
    /// <summary>Blender's Euler XYZ: X first, then Y, then Z.</summary>
    public static ORt Euler(double x, double y, double z) => Rot(Z, z).Then(Rot(Y, y)).Then(Rot(X, x));
}

/// <summary>
/// The Optimus' body, posed by code every frame (user 11-06: "que caminen de manera suave como si fuera un kitten pero adaptado"): a walk cycle whose stride and cadence
/// follow the real speed, the feet placed by a two-bone IK (planted while in stance, lifted on an arc in swing), the pelvis bobbing and swaying over the stance foot,
/// the arms swinging against the legs, the torso turning against the hips; standing, it breathes, shifts its weight and looks about; and the poses of its jobs:
/// hanging in its place in the crate, plugged in to charge, reaching for a port.
/// Everything in the robot's own frame (X right, Y forward, Z up, origin on the ground between its feet); 15 segments in OptimusGeo.Segments' order.
/// </summary>
internal sealed class OptimusAnim
{
    public enum Pose { Stand, Hang, Charge }

    // segment indices (OptimusGeo.Segments)
    public const int Pelvis = 0, Torso = 1, Head = 2, UaR = 3, UaL = 4, FaR = 5, FaL = 6, HdR = 7, HdL = 8, ThR = 9, ThL = 10, ShR = 11, ShL = 12, FtR = 13, FtL = 14, Count = 15;

    public readonly ORt[] Seg = new ORt[Count];
    /// <summary>Hide the head (first person: the camera is inside it).</summary>
    public bool HideHead;

    // the gait
    private double _phase, _speed, _stride, _amp, _lean, _turn, _yawLast = double.NaN;
    private double3 _dir = new(0, 1, 0);
    // standing about
    private double _t, _breath, _nextLook = 3, _lookYaw, _lookYawGoal, _lookPitch, _lookPitchGoal, _shift, _shiftGoal, _nextShift = 5;
    private double _poseW, _hangW, _chargeW, _reach;
    private int _action;                         // 0 none, 1 looks at its hand, 2 waves
    private double _actionT, _nextAction = 25;
    private readonly Random _rnd;

    public OptimusAnim(int seed) { _rnd = new Random(seed); _nextAction = 20 + _rnd.NextDouble() * 30; _nextLook = 2 + _rnd.NextDouble() * 4; }

    private static readonly double ThighL = (O.Hip - O.Knee).Length(), ShinL = (O.Knee - O.Ankle).Length();

    /// <summary>One step of the animation. vel: the robot's velocity over the ground in its own frame (m/s); yaw: its heading (rad, for the turn rate);
    /// grounded: feet on something; dt in game seconds (warp included).</summary>
    public void Update(double dt, double3 vel, double yaw, bool grounded, Pose pose, double reach = 0)
    {
        if (!(dt > 0)) dt = 0;
        dt = Math.Min(dt, 0.25);
        _t += dt;
        // turning (a robot turning on the spot steps too)
        double turn = 0;
        if (!double.IsNaN(_yawLast) && dt > 0)
        {
            double d = yaw - _yawLast;
            while (d > Math.PI) d -= 2 * Math.PI;
            while (d < -Math.PI) d += 2 * Math.PI;
            turn = d / dt;
        }
        _yawLast = yaw;
        _turn += (turn - _turn) * Math.Min(1, dt * 6);
        double3 h = new(vel.X, vel.Y, 0);
        double sp = h.Length();
        _speed += (sp - _speed) * Math.Min(1, dt * 5);
        if (sp > 0.05) _dir = double3.Normalize(double3.Lerp(_dir, h / sp, Math.Min(1, dt * 8)));
        double moving = Math.Max(_speed, Math.Abs(_turn) * 0.22);
        double wGoal = moving > 0.06 && grounded && pose == Pose.Stand ? 1 : 0;
        _amp += (wGoal - _amp) * Math.Min(1, dt * (wGoal > _amp ? 4 : 2.5));
        // stride (one step) and cadence: longer steps, faster
        double strideGoal = Math.Clamp(0.16 + 0.30 * moving, 0.14, 0.52);
        _stride += (strideGoal - _stride) * Math.Min(1, dt * 3);
        double cadence = Math.Max(moving, 0.25) / (2 * Math.Max(_stride, 0.1));      // cycles a second: two steps a cycle
        // the cycle finishes its step back to both feet together when it stops (it does not freeze mid-stride)
        if (_amp > 0.02) _phase += cadence * dt;
        else _phase = Math.Round(_phase * 2) / 2;
        _phase -= Math.Floor(_phase);
        _lean += ((_speed > 1.6 ? 0.10 : 0.04 * Math.Min(1, _speed)) - _lean) * Math.Min(1, dt * 3);
        _poseW += ((pose == Pose.Stand ? 0 : 1) - _poseW) * Math.Min(1, dt * 2);
        _hangW += ((pose == Pose.Hang ? 1 : 0) - _hangW) * Math.Min(1, dt * 2);
        _chargeW += ((pose == Pose.Charge ? 1 : 0) - _chargeW) * Math.Min(1, dt * 1.5);
        _reach += (reach - _reach) * Math.Min(1, dt * 3);
        // the jump: crouch (set by Optimus), straightening fast as it pushes off; in the air; the landing taken in the knees, harder the faster it came down
        _crouch = JumpCrouch > _crouch ? JumpCrouch : _crouch + (JumpCrouch - _crouch) * Math.Min(1, dt * 14);
        if (Air) { _airVz = Vz; _landT = -1; }
        else if (_wasAir) { _landAmp = Math.Clamp(-_airVz * 0.07, 0.03, 0.15); _landT = 0; }
        _wasAir = Air;
        _airW += ((Air ? 1 : 0) - _airW) * Math.Min(1, dt * 8);
        double tuckGoal = !Air ? 0 : Vz > 0.15 ? 0.11 : Vz > -0.4 ? 0.07 : 0.025;      // knees up rising, legs reaching down for the ground falling
        _tuck += (tuckGoal - _tuck) * Math.Min(1, dt * 5);
        if (_landT >= 0) { _landT += dt; if (_landT > 1.2) _landT = -1; }
        // working (the base, user 11-10: each tool its own motion) and carrying
        _workT += dt;
        if (Work != _lastWork) { _workT = 0; _lastWork = Work; }
        _workW += ((Work != KittenJeb.Game.Base.Work.None ? 1 : 0) - _workW) * Math.Min(1, dt * 4);
        _carryW += ((CarryKind != 0 ? 1 : 0) - _carryW) * Math.Min(1, dt * 4);
        if (CarryKind != 0) _carryKind = CarryKind;
        bool kneel = Work is KittenJeb.Game.Base.Work.Stake or KittenJeb.Game.Base.Work.Place;
        _kneel += ((kneel ? 1 : 0) - _kneel) * Math.Min(1, dt * 3);
        Idle(dt, pose);
        Build();
        // fallen (user 11-10): limbs out, bracing, while the body tumbles; then getting up, then back to the normal body
        _fallW += ((Falling ? 1 : 0) - _fallW) * Math.Min(1, dt * 5);
        if (GetUpT >= 0)
        {
            if (_getUpFrom == null) { _getUpFrom = (ORt[])Seg.Clone(); }
            var normal = (ORt[])Seg.Clone();
            BuildGetUp(GetUpT);
            double a = Smooth(GetUpT / BlendS), z = Smooth((GetUpLength - GetUpT) / BlendS);
            for (int i = 0; i < Count; i++)
            {
                ORt s = Seg[i];
                if (a < 1) s = ORt.Blend(_getUpFrom[i], s, a);
                if (z < 1) s = ORt.Blend(normal[i], s, z);
                Seg[i] = s;
            }
        }
        else
        {
            _getUpFrom = null;
            if (_fallW > 0.01)
            {
                var normal = (ORt[])Seg.Clone();
                BuildKey(FallKey, false);
                for (int i = 0; i < Count; i++) Seg[i] = ORt.Blend(normal[i], Seg[i], _fallW);
            }
        }
    }

    // ------------------------------------------------------------------ falling and getting up (user 11-10: "una animacion decente para levantarse")
    /// <summary>Set by Optimus: the body is tumbling (the drawn robot follows the body's tilt, bracing).</summary>
    public bool Falling;
    /// <summary>Set by Optimus: seconds into getting up (-1: not getting up); and which way it lies.</summary>
    public double GetUpT = -1;
    public bool GetUpProne;
    public double GetUpLength => (GetUpProne ? Prone : Supine)[^1].T;
    /// <summary>Where its pelvis lies at the start, ahead of where its feet end up (m, along the way it ends up facing).</summary>
    public double GetUpPelvisY => (GetUpProne ? Prone : Supine)[0].PelY;
    private double _fallW;
    private ORt[]? _getUpFrom;

    // ------------------------------------------------------------------ working with tools (user 11-10: "las herramientas tienen que tener sus animaciones")
    /// <summary>Set by Optimus: the work it does now, over its head or not; what it carries (0 nothing, 1 in both hands in front, 2 on its right shoulder).</summary>
    public KittenJeb.Game.Base.Work Work;
    public bool High;
    public int CarryKind;
    private KittenJeb.Game.Base.Work _lastWork;
    private double _workT, _workW, _carryW, _kneel;
    private int _carryKind = 1;
    /// <summary>Seconds into its work (the tool's motion: hammer swings, driver turns, weld sweeps).</summary>
    public double WorkT => _workT;
    public double WorkW => _workW;

    /// <summary>The arm (s 0 right, 1 left) for the work: shoulder (forward), abduction (- out), elbow, wrist twist; and how far the head looks up (+) or down.</summary>
    private (double sh, double ab, double el, double tw, double head) WorkArm(int s)
    {
        double t = _workT, ph = 2 * Math.PI;
        bool r = s == 0;
        switch (Work)
        {
            case KittenJeb.Game.Base.Work.Survey:          // sighting through the instrument, a hand on its drives
                return r ? (1.15, -0.10, 0.55, 0.2 * Math.Sin(t * 0.7), 0.0) : (0.35, 0.0, 0.45, 0, 0.0);
            case KittenJeb.Game.Base.Work.Stake:           // kneeling, the left hand holding the stake, the right swinging the mallet
            {
                double sw = Math.Sin(t * ph * 1.3);
                return r ? (0.95 + 0.75 * sw, -0.12, 0.75 + 0.45 * Math.Sin(t * ph * 1.3 + 0.7), 0, -0.45) : (1.0, 0.06, 0.25, 0, -0.45);
            }
            case KittenJeb.Game.Base.Work.Compact:         // both hands on the compactor's bar, arms braced
                return (0.62, -0.04, 0.50, 0, -0.15);
            case KittenJeb.Game.Base.Work.Bolt:            // the driver at the joint; the wrist turns the bolt in bursts
            {
                double burst = Math.Sin(t * ph * 0.5) > 0 ? Math.Sin(t * ph * 3.0) : 0;
                if (High) return r ? (2.55, -0.15, 0.30, 0.45 * burst, 0.55) : (2.35, -0.20, 0.40, 0, 0.55);
                return r ? (1.25, -0.10, 0.45, 0.45 * burst, -0.05) : (1.10, 0.05, 0.65, 0, -0.05);
            }
            case KittenJeb.Game.Base.Work.Weld:            // the gun along the seam, a slow sweep, the other hand steadying
            {
                double sweep = 0.07 * Math.Sin(t * ph * 0.35);
                if (High) return r ? (2.40 + sweep, -0.12, 0.35, 0, 0.55) : (2.05, -0.25, 0.60, 0, 0.55);
                return r ? (1.00 + sweep, -0.08, 0.70, 0, -0.10) : (0.85, 0.05, 1.00, 0, -0.10);
            }
            case KittenJeb.Game.Base.Work.Place:           // crouched, setting the part down / picking it up
                return (0.95, -0.06, 0.25, 0, -0.50);
            case KittenJeb.Game.Base.Work.Rack:            // reaching up to the rack over its place
                return r ? (2.55, -0.10, 0.25, 0.3 * Math.Sin(t * 4), 0.55) : (2.45, -0.05, 0.30, 0, 0.55);
            case KittenJeb.Game.Base.Work.Test:            // at the airlock's panel, keying the test
                return r ? (1.20, -0.08, 0.95 + 0.1 * Math.Sin(t * ph * 1.5), 0, 0.05) : (0.15, 0, 0.3, 0, 0.05);
        }
        return (0, -0.06, 0.16, 0, 0);
    }

    // ------------------------------------------------------------------ jumping (user 11-10: realistic, for the Moon)
    /// <summary>Set by Optimus: crouching before the push (0..1); in the air; its vertical speed (m/s, + up).</summary>
    public double JumpCrouch, Vz;
    public bool Air;
    private double _crouch, _airW, _tuck, _airVz, _landT = -1, _landAmp;
    private bool _wasAir;

    /// <summary>The landing in the knees: down fast (0.08 s), back up slowly (low gravity: it settles, it does not bounce).</summary>
    private double LandDip() => _landT < 0 ? 0 : _landT < 0.08 ? _landAmp * _landT / 0.08 : _landAmp * Math.Exp(-(_landT - 0.08) / 0.22);
    private const double BlendS = 0.35;

    private static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }

    /// <summary>A key of the get-up: the pelvis' place along Y and its pitch (rad about X, + = leaning back: -pi/2 lies face down, head to +Y),
    /// spine, hips (+ = thigh forward), knees (bend), ankles (+ = toes up), shoulders (+ = arm forward), abduction (- = out), elbows, head (+ = looks up);
    /// FeetFlat: the soles flat on the ground (else they follow the shins); FeetAnchor: the feet held at the origin (else the pelvis is at PelY).</summary>
    private readonly record struct GKey(double T, double PelY, double Pitch, double Spine, double Hip, double Knee, double Ankle,
        double Sh, double Ab, double El, double Head, double FeetFlat, double FeetAnchor);

    // face down: hands under the shoulders, push up, knees under (on hands and knees), back onto its feet in a crouch, stand
    private static readonly GKey[] Prone =
    {
        new(0.00, 0.30, -1.52, 0.00, 0.00, 0.05, 0.00, 0.25, -0.15, 0.30, 0.25, 0, 0),
        new(0.55, 0.30, -1.52, 0.00, 0.00, 0.05, 0.00, 0.55, -0.25, 1.00, 0.40, 0, 0),
        new(1.25, 0.30, -1.05, 0.00, -0.50, 0.10, 0.00, 1.05, -0.15, 0.15, 0.50, 0, 0),
        new(2.10, 0.30, -1.40, 0.05, 1.40, 1.57, -0.30, 1.45, -0.12, 0.10, 0.45, 0, 0),
        new(2.90, -0.05, -0.60, 0.00, 2.30, 2.40, 0.00, 1.50, -0.10, 0.40, 0.15, 1, 1),
        new(3.70, 0.00, 0.00, 0.00, 0.00, 0.02, 0.00, 0.00, -0.06, 0.16, 0.00, 1, 1),
    };
    // face up: sits up on its hands, knees up with the feet flat, leans forward over the feet into a crouch, stand
    private static readonly GKey[] Supine =
    {
        new(0.00, -0.35, 1.52, 0.00, 0.00, 0.05, 0.00, 0.20, -0.20, 0.30, -0.30, 0, 0),
        new(0.85, -0.35, 0.35, 0.00, 1.22, 0.10, 0.00, -0.95, -0.20, 0.10, -0.10, 0, 0),
        new(1.55, -0.35, 0.30, 0.00, 2.10, 2.30, 0.00, -0.90, -0.20, 0.10, 0.00, 1, 0.5),
        new(2.45, -0.05, -0.60, 0.00, 2.30, 2.40, 0.00, 1.50, -0.10, 0.40, 0.15, 1, 1),
        new(3.30, 0.00, 0.00, 0.00, 0.00, 0.02, 0.00, 0.00, -0.06, 0.16, 0.00, 1, 1),
    };
    // tumbling: knees and elbows bent, arms out to break the fall
    private static readonly GKey FallKey = new(0, 0, 0, -0.15, 0.45, 0.70, 0.10, 0.60, -0.60, 0.70, -0.20, 0, 0);

    private void BuildGetUp(double t)
    {
        GKey[] keys = GetUpProne ? Prone : Supine;
        int k = 0;
        while (k < keys.Length - 2 && t > keys[k + 1].T) k++;
        GKey a = keys[k], b = keys[k + 1];
        double u = Smooth((t - a.T) / Math.Max(1e-3, b.T - a.T));
        double L(double x, double y) => x + (y - x) * u;
        BuildKey(new GKey(t, L(a.PelY, b.PelY), L(a.Pitch, b.Pitch), L(a.Spine, b.Spine), L(a.Hip, b.Hip), L(a.Knee, b.Knee), L(a.Ankle, b.Ankle),
            L(a.Sh, b.Sh), L(a.Ab, b.Ab), L(a.El, b.El), L(a.Head, b.Head), L(a.FeetFlat, b.FeetFlat), L(a.FeetAnchor, b.FeetAnchor)), true);
    }

    /// <summary>The body from joint angles (forward kinematics); on the ground: lowered or raised so that its lowest point touches Z = 0.</summary>
    private void BuildKey(GKey g, bool ground)
    {
        ORt P = ORt.Tr(O.Pelvis + new double3(0, g.PelY, 0)).Then(ORt.Euler(g.Pitch, 0, 0));
        Seg[Pelvis] = P;
        ORt T = P.Then(ORt.Tr(O.Waist - O.Pelvis)).Then(ORt.Euler(g.Spine, 0, 0));
        Seg[Torso] = T;
        Seg[Head] = T.Then(ORt.Tr(O.Neck - O.Waist)).Then(ORt.Euler(g.Head, 0, 0));
        for (int s = 0; s < 2; s++)
        {
            double sx = s == 0 ? 1 : -1;
            double3 shp = new(sx * O.Shoulder.X, O.Shoulder.Y, O.Shoulder.Z);
            ORt U = T.Then(ORt.Tr(shp - O.Waist)).Then(Side(sx, g.Sh, g.Ab, 0));
            Seg[s == 0 ? UaR : UaL] = U;
            ORt F = U.Then(ORt.Tr(new double3(0, O.Elbow.Y - O.Shoulder.Y, O.Elbow.Z - O.Shoulder.Z))).Then(Side(sx, g.El, 0, 0));
            Seg[s == 0 ? FaR : FaL] = F;
            Seg[s == 0 ? HdR : HdL] = F.Then(ORt.Tr(new double3(0, O.Wrist.Y - O.Elbow.Y, O.Wrist.Z - O.Elbow.Z))).Then(Side(sx, 0.05, 0, 0));
            double3 hipAt = new(sx * O.Hip.X, O.Hip.Y, O.Hip.Z);
            ORt Th = P.Then(ORt.Tr(hipAt - O.Pelvis)).Then(Side(sx, g.Hip, -0.03, 0));
            Seg[s == 0 ? ThR : ThL] = Th;
            ORt Sh = Th.Then(ORt.Tr(new double3(sx * (O.Knee.X - O.Hip.X), O.Knee.Y - O.Hip.Y, O.Knee.Z - O.Hip.Z))).Then(Side(sx, -g.Knee, 0, 0));
            Seg[s == 0 ? ShR : ShL] = Sh;
            ORt ankle = Sh.Then(ORt.Tr(new double3(sx * (O.Ankle.X - O.Knee.X), O.Ankle.Y - O.Knee.Y, O.Ankle.Z - O.Knee.Z)));
            doubleQuat follow = ankle.Then(Side(sx, g.Ankle, 0, 0)).R;
            Seg[s == 0 ? FtR : FtL] = new ORt(ORt.Nlerp(follow, doubleQuat.Identity, g.FeetFlat), ankle.T);
        }
        if (!ground) return;
        // feet held at the origin (standing up, crouched), else the pelvis where the key puts it
        double feetY = (Seg[FtR].T.Y + Seg[FtL].T.Y) / 2 - O.Ankle.Y;
        double dy = -feetY * g.FeetAnchor;
        // the lowest point on the ground
        double low = double.MaxValue;
        foreach (var (seg, rest, r) in Contacts)
        {
            double3 joint = Joint(seg);
            double3 local = new(rest.X, rest.Y, rest.Z);
            double z = Seg[seg].Apply(local - joint).Z - r;
            if (z < low) low = z;
        }
        ORt shift = ORt.Tr(0, dy, -low);
        for (int i = 0; i < Count; i++) Seg[i] = shift.Then(Seg[i]);
    }

    /// <summary>The joint each segment turns about (its local origin), at rest; right side (the left ones are mirrored in Contacts).</summary>
    private static double3 Joint(int seg) => seg switch
    {
        Pelvis => O.Pelvis, Torso => O.Waist, Head => O.Neck,
        UaR => O.Shoulder, UaL => new double3(-O.Shoulder.X, O.Shoulder.Y, O.Shoulder.Z),
        FaR => O.Elbow, FaL => new double3(-O.Elbow.X, O.Elbow.Y, O.Elbow.Z),
        HdR => O.Wrist, HdL => new double3(-O.Wrist.X, O.Wrist.Y, O.Wrist.Z),
        ThR => O.Hip, ThL => new double3(-O.Hip.X, O.Hip.Y, O.Hip.Z),
        ShR => O.Knee, ShL => new double3(-O.Knee.X, O.Knee.Y, O.Knee.Z),
        FtR => O.Ankle, _ => new double3(-O.Ankle.X, O.Ankle.Y, O.Ankle.Z),
    };

    /// <summary>The points that can touch the ground (segment, point at rest, radius of the shell there).</summary>
    private static readonly (int seg, double3 rest, double r)[] Contacts = MakeContacts();

    private static (int, double3, double)[] MakeContacts()
    {
        var l = new System.Collections.Generic.List<(int, double3, double)>
        {
            (Pelvis, O.Pelvis, 0.11), (Pelvis, O.Pelvis + new double3(0, -0.08, -0.04), 0.06),
            (Torso, new double3(0, 0.10, 0.90), 0.04), (Torso, new double3(0, -0.10, 0.90), 0.04),
            (Head, new double3(0, 0.0, 1.22), 0.05), (Head, new double3(0, 0.10, 1.12), 0.03),
        };
        for (int s = 0; s < 2; s++)
        {
            double sx = s == 0 ? 1 : -1;
            double3 M(double3 v) => new(sx * v.X, v.Y, v.Z);
            l.Add((s == 0 ? ShR : ShL, M(O.Knee + new double3(0, 0.06, 0)), 0.03));
            l.Add((s == 0 ? FtR : FtL, M(new double3(O.Ankle.X, 0.16, 0)), 0.0));
            l.Add((s == 0 ? FtR : FtL, M(new double3(O.Ankle.X, -0.06, 0)), 0.0));
            l.Add((s == 0 ? HdR : HdL, M(O.Wrist + new double3(0, 0, -0.10)), 0.03));
            l.Add((s == 0 ? FaR : FaL, M(O.Elbow + new double3(0, -0.04, 0)), 0.04));
        }
        return l.ToArray();
    }

    private void Idle(double dt, Pose pose)
    {
        _breath = Math.Sin(_t * 2 * Math.PI * 0.22);
        bool still = _amp < 0.05 && pose == Pose.Stand;
        if (_t > _nextLook)
        {
            _nextLook = _t + 2.5 + _rnd.NextDouble() * 5;
            _lookYawGoal = still ? (_rnd.NextDouble() * 2 - 1) * 0.7 : 0;
            _lookPitchGoal = still ? (_rnd.NextDouble() * 2 - 1) * 0.15 : 0.05;
        }
        if (!still) { _lookYawGoal = Math.Clamp(_turn * 0.35, -0.5, 0.5); _lookPitchGoal = 0.04; }
        if (pose == Pose.Hang) { _lookYawGoal = 0; _lookPitchGoal = 0.30; }        // asleep in its place: head down
        if (pose == Pose.Charge) { _lookYawGoal = 0; _lookPitchGoal = 0.18; }
        double k = Math.Min(1, dt * 2.5);
        _lookYaw += (_lookYawGoal - _lookYaw) * k;
        _lookPitch += (_lookPitchGoal - _lookPitch) * k;
        if (_t > _nextShift) { _nextShift = _t + 4 + _rnd.NextDouble() * 6; _shiftGoal = still ? (_rnd.NextDouble() * 2 - 1) : 0; }
        if (!still) _shiftGoal = 0;
        _shift += (_shiftGoal - _shift) * Math.Min(1, dt * 0.8);
        // now and then, standing about: it looks at its hand, or waves
        if (_action == 0 && still && _t > _nextAction) { _action = _rnd.NextDouble() < 0.6 ? 1 : 2; _actionT = 0; }
        if (_action != 0)
        {
            _actionT += dt;
            if (!still || _actionT > (_action == 1 ? 4.5 : 3.2)) { _action = 0; _nextAction = _t + 30 + _rnd.NextDouble() * 40; }
        }
    }

    /// <summary>0..1..0 over an action's length, eased in and out.</summary>
    private double ActionW(double len)
    {
        double a = Math.Clamp(_actionT / 0.8, 0, 1), b = Math.Clamp((len - _actionT) / 0.8, 0, 1);
        double w = Math.Min(a, b);
        return w * w * (3 - 2 * w);
    }

    private void Build()
    {
        double w = _amp;
        double p = _phase * 2 * Math.PI;
        // the pelvis: down a little (knees never locked), lower and bobbing walking (lowest as the feet pass), swaying over the stance foot
        double bob = -0.012 * w * Math.Cos(2 * p);
        double sway = 0.016 * w * Math.Sin(p) + 0.012 * _shift * (1 - w);
        // jumping: crouched before the push, knees taking the landing (the feet stay planted: the IK bends the knees)
        double dip = LandDip();
        dip += 0.30 * _kneel + (Work == KittenJeb.Game.Base.Work.Compact ? 0.003 * Math.Sin(_workT * 2 * Math.PI * 27) * _workW : 0);   // kneeling (stakes, parts); the compactor's buzz
        double bend = _crouch + dip / 0.15 * 0.7;
        double3 pel = O.Pelvis + new double3(sway, 0.01 * w, -0.018 - 0.02 * w + bob + 0.002 * _breath * (1 - w) - 0.03 * _chargeW - 0.15 * _crouch - dip);
        double pelRoll = -0.05 * w * Math.Sin(p) - 0.03 * _shift * (1 - w);
        double pelYaw = 0.07 * w * Math.Sin(p) * Math.Min(1, _stride / 0.35);
        // (Euler X: + leans back; leaning into the walk and over the knees is -)
        ORt P = ORt.Tr(pel).Then(ORt.Euler(-_lean * 0.3 - 0.22 * bend, pelRoll, pelYaw));
        Seg[Pelvis] = P;

        // legs: feet on the ground (stance) or on an arc (swing), along the way it goes; a step: from +stride/2 to -stride/2 and back
        for (int s = 0; s < 2; s++)
        {
            double sx = s == 0 ? 1 : -1;
            double lp = _phase + (s == 0 ? 0 : 0.5);
            lp -= Math.Floor(lp);
            const double stance = 0.58;
            double f, lift;
            if (lp < stance) { f = 0.5 - lp / stance; lift = 0; }
            else
            {
                double q = (lp - stance) / (1 - stance);
                double e = q * q * (3 - 2 * q);
                f = -0.5 + e;
                lift = Math.Sin(Math.PI * q);
            }
            double reach = f * _stride * w;
            double3 foot = new double3(sx * (O.Ankle.X + 0.004), 0, O.Ankle.Z) + _dir * reach + new double3(0, 0, lift * (0.05 + 0.05 * Math.Min(1, _speed)) * w)
                + new double3(0, -0.03 * _airW, _tuck);                                  // in the air: feet drawn up a little behind, reaching down before it lands
            double toe = lp >= stance ? -0.25 * Math.Sin(Math.PI * Math.Min(1, (lp - stance) / 0.45)) * w : (lp > stance - 0.12 ? 0.12 * (lp - (stance - 0.12)) / 0.12 * w : 0);
            if (_hangW > 0.01)
            {
                // hanging: legs straight down, feet together, toes a little down
                foot = double3.Lerp(foot, new double3(sx * O.Ankle.X, 0.02, O.Ankle.Z - 0.0), _hangW);
                toe = toe * (1 - _hangW) - 0.1 * _hangW;
            }
            Leg(P, s, foot, toe);
        }

        // torso: turning against the hips, leaning into the walk, breathing
        ORt T = P.Then(ORt.Tr(O.Waist - O.Pelvis)).Then(ORt.Euler(-_lean * 0.7 - 0.18 * bend + 0.012 * _breath + 0.05 * _chargeW, -pelRoll * 0.6, -pelYaw * 1.6));
        Seg[Torso] = T;
        // head: steady (against the torso's turn and lean), looking about; ahead at where it will land while jumping
        double hy = _lookYaw + pelYaw * 1.6 * 0.8;
        double workLook = _workW * WorkArm(0).head;
        Seg[Head] = T.Then(ORt.Tr(O.Neck - O.Waist)).Then(ORt.Euler(_lookPitch * 0.8 + _lean + 0.30 * bend - 0.12 * _airW + workLook, pelRoll * 0.4, hy));

        // arms: against the legs, elbows a little bent; hanging: by its sides; charging: relaxed; a look at the hand; a wave
        double armSwing = 0.32 * w * Math.Min(1, 0.4 + _stride / 0.4);
        double lookHand = _action == 1 ? ActionW(4.5) : 0, wave = _action == 2 ? ActionW(3.2) : 0;
        for (int s = 0; s < 2; s++)
        {
            double sx = s == 0 ? 1 : -1;
            double lp = _phase + (s == 0 ? 0 : 0.5);
            // the arm swings with the other leg: forward as this side's leg goes back
            double sw = -armSwing * Math.Sin(lp * 2 * Math.PI - Math.PI / 2) * -1;
            double sh = sw, ab = -0.06 - 0.02 * w, tw = 0, el = 0.16 + 0.22 * w + 0.03 * _breath;
            double hand = 0;
            if (s == 0 && lookHand > 0)
            {
                sh = sh * (1 - lookHand) + 0.55 * lookHand;
                el = el * (1 - lookHand) + 1.75 * lookHand;
                ab = ab * (1 - lookHand) + 0.25 * lookHand;
                tw = -0.6 * lookHand;
                hand = 0.4 * Math.Sin(_actionT * 2.2) * lookHand;
            }
            if (s == 0 && wave > 0)
            {
                sh = sh * (1 - wave) + 0.35 * wave;
                ab = ab * (1 - wave) - 1.25 * wave;
                el = el * (1 - wave) + 1.35 * wave;
                tw = -0.3 * wave;
                hand = 0.35 * Math.Sin(_actionT * 9) * wave;
            }
            // jumping: arms swung back in the crouch, forward and a little out in the air (balance), forward taking the landing
            sh += -0.55 * _crouch + 0.45 * _airW + 0.30 * dip / 0.15;
            ab += -0.22 * _airW;
            el += 0.25 * _crouch + 0.20 * _airW;
            // carrying: in both hands in front (kits, plates, footings) or a beam on the right shoulder; working: the tool's motion (WorkArm)
            if (_carryW > 0.01)
            {
                double c = _carryW * (1 - _workW);
                (double csh, double cab, double cel) = _carryKind switch
                {
                    2 => s == 0 ? (0.45, -0.28, 2.30) : (sh, ab, el),               // a beam on the shoulder
                    3 => s == 0 ? (-1.15, -0.08, 0.20) : (sh, ab, el),              // the pallet jack's tiller behind, in the right hand
                    _ => (0.42, 0.10, 1.30),
                };
                sh += (csh - sh) * c; ab += (cab - ab) * c; el += (cel - el) * c;
            }
            if (_workW > 0.01)
            {
                var wa = WorkArm(s);
                sh += (wa.sh - sh) * _workW; ab += (wa.ab - ab) * _workW; el += (wa.el - el) * _workW;
                hand += (wa.tw - hand) * _workW;
            }
            if (_hangW > 0) { sh *= 1 - _hangW; el = el * (1 - _hangW) + 0.12 * _hangW; ab = ab * (1 - _hangW) - 0.08 * _hangW; }
            if (_chargeW > 0) { sh = sh * (1 - _chargeW) + 0.05 * _chargeW; el = el * (1 - _chargeW) + 0.25 * _chargeW; }
            if (s == 0 && _reach > 0) { sh = sh * (1 - _reach) - 0.55 * _reach; ab = ab * (1 - _reach) - 0.30 * _reach; el = el * (1 - _reach) + 0.9 * _reach; tw = 0.9 * _reach; }
            int ua = s == 0 ? UaR : UaL, fa = s == 0 ? FaR : FaL, hd = s == 0 ? HdR : HdL;
            double3 shp = new(sx * O.Shoulder.X, O.Shoulder.Y, O.Shoulder.Z);
            ORt U = T.Then(ORt.Tr(shp - O.Waist)).Then(Side(sx, sh, ab, tw));
            Seg[ua] = U;
            ORt F = U.Then(ORt.Tr(new double3(0, O.Elbow.Y - O.Shoulder.Y, O.Elbow.Z - O.Shoulder.Z))).Then(Side(sx, el, 0, 0));
            Seg[fa] = F;
            Seg[hd] = F.Then(ORt.Tr(new double3(0, O.Wrist.Y - O.Elbow.Y, O.Wrist.Z - O.Elbow.Z))).Then(Side(sx, 0.05 + hand * 0.3, hand, 0));
        }
    }

    /// <summary>An Euler rotation given for the right side (X forward swing, Y / Z: the right side's sense); the left side is its mirror image (Y and Z negated).</summary>
    private static ORt Side(double sx, double x, double y, double z) => ORt.Euler(x, sx * y, sx * z);

    /// <summary>Two-bone IK, the knee forward: thigh, shin and foot of side s so that the ankle is at 'foot' (robot frame), the sole flat (plus toe).</summary>
    private void Leg(ORt P, int s, double3 foot, double toe)
    {
        double sx = s == 0 ? 1 : -1;
        double3 hipAt = new(sx * O.Hip.X, O.Hip.Y, O.Hip.Z);
        ORt hipW = P.Then(ORt.Tr(hipAt - O.Pelvis));
        // the target in the hip's frame (unturned): mirrored to the right side's sense
        double3 d = foot.Transform(hipW.R.Inverse()) - hipW.T.Transform(hipW.R.Inverse());
        d = new double3(d.X * sx, d.Y, d.Z);
        double a = ThighL, b = ShinL;
        double down = Math.Sqrt(d.X * d.X + d.Z * d.Z);
        double D = Math.Clamp(Math.Sqrt(down * down + d.Y * d.Y), 0.05, (a + b) * 0.9995);
        double roll = Math.Atan2(-d.X, -d.Z);                         // the leg's plane leans out or in
        double alpha = Math.Atan2(d.Y, down);
        double beta = Math.Acos(Math.Clamp((a * a + D * D - b * b) / (2 * a * D), -1, 1));
        double gamma = Math.Acos(Math.Clamp((a * a + b * b - D * D) / (2 * a * b), -1, 1));
        double th = alpha + beta, kn = -(Math.PI - gamma);
        // the pelvis' own lean and roll are in hipW: the foot is made flat against the ground (robot frame) below
        ORt Th = hipW.Then(Side(sx, th, roll, 0));
        Seg[s == 0 ? ThR : ThL] = Th;
        ORt Sh = Th.Then(ORt.Tr(new double3(sx * (O.Knee.X - O.Hip.X), O.Knee.Y - O.Hip.Y, O.Knee.Z - O.Hip.Z))).Then(Side(sx, kn, 0, 0));
        Seg[s == 0 ? ShR : ShL] = Sh;
        ORt ankle = Sh.Then(ORt.Tr(new double3(sx * (O.Ankle.X - O.Knee.X), O.Ankle.Y - O.Knee.Y, O.Ankle.Z - O.Knee.Z)));
        // flat on the ground: the foot's rotation in the robot frame = the pelvis' yaw only, then the toe; i.e. undo the chain's rotation
        doubleQuat flat = ORt.Euler(toe, 0, 0).R;
        doubleQuat yawOnly = doubleQuat.CreateFromAxisAngle(ORt.Z, Yaw(P.R));
        doubleQuat want = doubleQuat.Concatenate(flat, yawOnly);
        Seg[s == 0 ? FtR : FtL] = new ORt(want, ankle.T);
    }

    private static double Yaw(doubleQuat q)
    {
        double3 f = ORt.Y.Transform(q);
        return Math.Atan2(-f.X, f.Y);
    }
}
