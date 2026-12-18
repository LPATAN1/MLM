using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>
/// The jets of the two vehicles of a docking, flown by pulse time per thruster group (JetPulses) with KSA's own exact
/// RCS model (each group's force and torque about the centre of mass; checked in game: legtest jetprobe=1, 19 groups
/// of a the old ship parts ship within 0.1-0.5 mm/s and 1 %). KSA's flight computer is in MANUAL.
///
/// Every control period both vehicles' pulses come out of one bounded least-squares problem: the relative velocity
/// change wanted (CCI), the rotation-rate change each vehicle wants (body), and a small price on propellant. It is
/// one problem because a the old ship parts ship has no jet that pushes it backwards, and its port side is reached cleanly only by a
/// few jet pairs (groups 7 + 10): the other ship's forward push gives the same relative change.
/// </summary>
internal sealed class DockJets
{
    public const double Period = 0.1;               // s, one plan per period (about 6 physics steps)
    private const double MaxRateDeg = 0.5, AttDeadDeg = 0.05, Lever = 30;

    public readonly Vehicle V;
    private readonly VehicleControl _ctl;
    private List<JetPulses.Jet> _jets = new();
    private double _modelAt = double.NegativeInfinity;
    public double[] Pulse = System.Array.Empty<double>();

    public DockJets(Vehicle v)
    {
        V = v;
        _ctl = Autopilots.For(v).Control;
    }

    public List<JetPulses.Jet> Jets => _jets;


    public void TakeControl(double now, bool engineOff = true)
    {
        _ctl.Acquire();
        _ctl.TranslationFlags = ThrusterMapFlags.None;
        FlightComputer fc = V.FlightComputer;
        if (fc.AttitudeMode != FlightComputerAttitudeMode.Manual) fc.AttitudeMode = FlightComputerAttitudeMode.Manual;
        if (fc.RCSMode != FlightComputerRCSMode.Enabled) fc.RCSMode = FlightComputerRCSMode.Enabled;
        if (engineOff) _ctl.SetEngine(false, 0);
        Refresh(now);
    }

    /// <summary>The jet model again every second (the centre of mass moves as propellant burns), control untouched.</summary>
    public void Refresh(double now)
    {
        if (now - _modelAt > 1.0 || _jets.Count == 0)
        {
            bool first = _jets.Count == 0;
            _jets = JetPulses.Model(V);
            _modelAt = now;
            if (first) JetPulses.LogModel(V, _jets);
        }
    }

    public void Fire() => JetPulses.Fire(V, Pulse, Period * 0.5);

    /// <summary>The game time one plan covers, from the gap since the last one: under time warp a frame is longer than Period
    /// (x10: ~0.16 s) and plans of one Period gave a tenth of the push (10-16). A first plan or a long pause: one Period.</summary>
    public static double Horizon(double gap) => gap > 0 && gap <= 1.0 ? System.Math.Max(gap, Period) : Period;

    /// <summary>Fire these pulses on top of KSA's own attitude control (the flight computer keeps flying).</summary>
    public void FireOverlay() => JetPulses.Fire(V, Pulse, Period * 0.5, overlay: true);

    public void Stop() => JetPulses.Stop(V);

    /// <summary>Fire with the flight computer woken at this interval (time warp: one plan per frame).</summary>
    public void Fire(double horizon) => JetPulses.Fire(V, Pulse, System.Math.Min(Period, horizon) * 0.5);

    /// <summary>Back to KSA, holding still (inertial rate hold).</summary>
    public void Release()
    {
        JetPulses.Stop(V);
        _ctl.Release(false, restoreAttitude: false);
    }

    /// <summary>The body rate change (rad/s) wanted now to turn by 'eBody' (rotation vector, rad, body) and stop there,
    /// on top of 'follow' (body, rad/s): the rate the target attitude itself turns at (a target held radial out turns
    /// once per orbit).</summary>
    public double3 RateChange(double3 eBody, double3 follow = default, double maxRateDeg = MaxRateDeg, bool axisAlpha = false)
    {
        if (eBody.Length() < AttDeadDeg * System.Math.PI / 180) eBody = double3.Zero;
        double alpha = axisAlpha && eBody.Length() > 1e-9 ? System.Math.Max(Alpha(), AlphaAbout(double3.Normalize(eBody))) : Alpha();
        double eMag = eBody.Length(), maxRate = maxRateDeg * System.Math.PI / 180;
        double rate = System.Math.Min(maxRate, System.Math.Min(0.3 * eMag, System.Math.Sqrt(alpha * eMag)));
        double3 wDes = eMag > 1e-9 ? eBody * (rate / eMag) : double3.Zero;
        return wDes + follow - V.BodyRates;
    }

    /// <summary>The turning acceleration about one body axis (rad/s2) with margin: 30 % of what all the groups that turn
    /// that way give together. The smallest group's third (Alpha) made a big ship's last 50 deg of a turn take 2 min.</summary>
    public double AlphaAbout(double3 axisBody)
    {
        double sum = 0;
        foreach (var j in _jets) sum += System.Math.Max(0, double3.Dot(j.Ang, axisBody));
        return 0.3 * sum;
    }

    /// <summary>A safe turning acceleration for the braking law (rad/s2): a third of the smallest group's turn.</summary>
    public double Alpha()
    {
        double a = double.PositiveInfinity;
        foreach (var j in _jets) { double m = j.Ang.Length(); if (m > 1e-4) a = System.Math.Min(a, m); }
        return double.IsFinite(a) ? a / 3 : 0.002;
    }

    /// <summary>The acceleration (m/s2) this vehicle really gets along a CCI direction without turning: the solver's
    /// best mix for a velocity change it cannot reach in one period, divided by the period. Cached for a second.</summary>
    public double CleanAccel(double3 dirCci, double now)
    {
        if (dirCci.Length() < 1e-9) return 0;
        double3 d = double3.Normalize(dirCci);
        string key = System.FormattableString.Invariant($"{d.X:0.00},{d.Y:0.00},{d.Z:0.00}");
        if (now - _cleanAt > 1.0) { _clean.Clear(); _cleanAt = now; }
        if (_clean.TryGetValue(key, out double a)) return a;
        var saved = Pulse;
        // a weak linear weight: the turn rows dominate, so the mix really does not turn (an honest braking estimate;
        // with the full weight it took mixes that turned the ship and the approach overshot 11 m along the hull)
        Solve(this, null, d * 10, 0.0004, double3.Zero, double3.Zero);
        a = System.Math.Max(double3.Dot(Effect(Pulse).Dv, d) / Period, 0);
        Pulse = saved;
        _clean[key] = a;
        return a;
    }

    private readonly Dictionary<string, double> _clean = new();
    private double _cleanAt = double.NegativeInfinity;

    /// <summary>The largest acceleration (m/s2) this vehicle's groups can give along a CCI direction, all at once.</summary>
    public double AccelAlong(double3 dirCci)
    {
        double3 d = dirCci.Transform(V.GetBody2Cci().Inverse());
        double s = 0;
        foreach (var j in _jets) s += System.Math.Max(0, double3.Dot(j.Lin, d));
        return s;
    }

    /// <summary>Pulse times (s, 0..Period) for both vehicles: relative velocity change dvRel (a minus b, CCI, m/s) and
    /// body rate changes dwA / dwB (rad/s), by projected coordinate descent.</summary>
    public static void Solve(DockJets a, DockJets? b, double3 dvRel, double linWeight, double3 dwA, double3 dwB, double horizon = Period, double turnWeight = 1)
    {
        int na = a._jets.Count, nb = b?._jets.Count ?? 0, n = na + nb;
        var col = new double[n][];
        doubleQuat qa = a.V.GetBody2Cci(), qb = b?.V.GetBody2Cci() ?? doubleQuat.Identity;
        double wl = System.Math.Sqrt(linWeight), wa = Lever * System.Math.Sqrt(turnWeight);
        // rows: 0-2 relative velocity (CCI, m/s), 3-5 our rate, 6-8 their rate (rad/s x Lever: m/s at Lever metres)
        for (int i = 0; i < n; i++)
        {
            bool isA = i < na;
            var j = isA ? a._jets[i] : b!._jets[i - na];
            double3 lin = j.Lin.Transform(isA ? qa : qb) * (isA ? 1 : -1);
            var c = new double[9];
            c[0] = wl * lin.X; c[1] = wl * lin.Y; c[2] = wl * lin.Z;
            int o = isA ? 3 : 6;
            c[o] = wa * j.Ang.X; c[o + 1] = wa * j.Ang.Y; c[o + 2] = wa * j.Ang.Z;
            col[i] = c;
        }
        var r = new double[9]
        {
            wl * dvRel.X, wl * dvRel.Y, wl * dvRel.Z, wa * dwA.X, wa * dwA.Y, wa * dwA.Z, wa * dwB.X, wa * dwB.Y, wa * dwB.Z,
        };
        var t = new double[n];
        const double Lambda = 1e-5;                         // propellant price (keeps idle groups off)
        for (int sweep = 0; sweep < 80; sweep++)
        {
            double moved = 0;
            for (int i = 0; i < n; i++)
            {
                var c = col[i];
                double cc = Lambda, cr = 0;
                for (int k = 0; k < 9; k++) { cc += c[k] * c[k]; cr += c[k] * r[k]; }
                double ti = System.Math.Clamp(t[i] + (cr - Lambda * t[i]) / cc, 0, horizon);
                double d = ti - t[i];
                if (d == 0) continue;
                for (int k = 0; k < 9; k++) r[k] -= c[k] * d;
                t[i] = ti;
                moved += System.Math.Abs(d);
            }
            if (moved < 1e-7) break;
        }
        // under the 5 ms minimum pulse a group gives more than asked
        a.Pulse = new double[na];
        if (b != null) b.Pulse = new double[nb];
        for (int i = 0; i < n; i++)
        {
            // 2.5-5 ms: the minimum pulse (dropped, the last centimetres along the weak axis never closed: 10-15 test)
            double ti = t[i] >= 0.005 ? t[i] : t[i] >= 0.0025 ? 0.005 : 0;
            if (i < na) a.Pulse[i] = ti; else b!.Pulse[i - na] = ti;
        }
    }

    /// <summary>What a set of pulses gives: velocity change (CCI, m/s) and body rate change (rad/s).</summary>
    public (double3 Dv, double3 Dw) Effect(double[] pulse)
    {
        double3 dv = double3.Zero, dw = double3.Zero;
        for (int i = 0; i < _jets.Count && i < pulse.Length; i++) { dv += _jets[i].Lin * pulse[i]; dw += _jets[i].Ang * pulse[i]; }
        return (dv.Transform(V.GetBody2Cci()), dw);
    }

    /// <summary>The local orbital frame (body to CCI form): X radial out, Y along the track, Z the orbit normal.</summary>
    public static doubleQuat Lvlh(Vehicle v)
    {
        double3 r = double3.Normalize(v.GetPositionCci()), h = double3.Normalize(double3.Cross(v.GetPositionCci(), v.GetVelocityCci()));
        double3 t = double3.Cross(h, r);
        return FromAxes(r, t, h);
    }

    /// <summary>The attitude (body to CCI) whose body X, Y, Z lie along these CCI axes.</summary>
    public static doubleQuat FromAxes(double3 x, double3 y, double3 z) => doubleQuat.CreateFromRotationMatrix(new double4x4(
        x.X, x.Y, x.Z, 0.0, y.X, y.Y, y.Z, 0.0, z.X, z.Y, z.Z, 0.0, 0.0, 0.0, 0.0, 1.0));

    /// <summary>Rotation vector (body frame of 'from', rad) that turns body attitude 'from' into 'to' (both body to CCI).</summary>
    public static double3 RotationVector(doubleQuat from, doubleQuat to)
    {
        // KSA order (a.Concatenate(b): a first): to = q then from, so q = to then from^-1 - a rotation of from's body frame
        doubleQuat q = to.Concatenate(from.Inverse());
        double qw = q.W, s = System.Math.Sqrt(System.Math.Max(0, 1 - qw * qw));
        if (qw < 0) { qw = -qw; s = -s; }
        double ang = 2 * System.Math.Acos(System.Math.Clamp(qw, -1, 1));
        if (System.Math.Abs(s) < 1e-9) return double3.Zero;
        return new double3(q.X, q.Y, q.Z) / s * ang;
    }
}
