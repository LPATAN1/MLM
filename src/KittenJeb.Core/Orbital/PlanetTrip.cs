using System;
using System.Globalization;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Orbital;

/// <summary>The legs of a trip to another planet, in their order (saved by number: new ones at the end).</summary>
public enum TripLeg { Off, Window, Wait, Raise, Turn, Leave, Escape, Mid1, Mid2, Mid3, Reach, Trim, Brake, Round, Down, Done, Straight, Slow }

/// <summary>Where the ship is: round its home, round the star, round the planet it goes to, or passing by another body.</summary>
public enum TripPlace { Home, Star, There, Else }

public enum TripDo { Coast, Burn, Arrived, Fail }

/// <summary>What to do next: wait until a moment, or a burn (its velocity change in the axes of the state it was asked with).</summary>
public readonly record struct TripOrder(TripDo Do, double Time = 0, Vec3 DeltaV = default, string Say = "");

/// <summary>
/// The whole trip's decisions, without the game: asked after every wait and every burn, from the real state, it says what comes next (PlanetTransfer does the sums). The game flies them, tools/MarsSim too.
/// </summary>
public sealed class PlanetTrip
{
    public TripLeg Leg = TripLeg.Window;
    public double Departure, Arrival, Apogee;
    public int Tries;
    public WindowPlan Plan;

    public PlanetTrip Copy() => (PlanetTrip)MemberwiseClone();

    /// <summary>The turn before a burn, s.</summary>
    public const double Lead = 420;
    /// <summary>A burn is over at 0.1 m/s from its end: one of that size is none (S93, 01-01-2027: asked for seven times in a row). What is left is seen again nearer, where it costs more and is worth it.</summary>
    public const double LeastTrim = 0.15;
    /// <summary>Straight in: the landing computer takes it this long before the low point, s.</summary>
    public const double HandOver = 2700;
    private const double Day = 86400, Early = 6 * 3600;
    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static TripOrder Wait(double until, string say) => new(TripDo.Coast, until, default, say);
    private static TripOrder No(string why) => new(TripDo.Fail, 0, default, why);

    public void Take(WindowPlan p) { Plan = p; Departure = p.Departure; Arrival = p.Arrival; Apogee = p.Apogee; Leg = TripLeg.Wait; Tries = 0; }

    /// <summary>From wherever it is already: false, a window has to be looked for.</summary>
    public bool Join(PlanetWorld w, TripPlace at, Vec3 r, Vec3 v, double t)
    {
        Tries = 0;
        if (at == TripPlace.There) { Leg = OrbitMath.Elements(r, v, w.MuThere).IsBound ? TripLeg.Round : TripLeg.Trim; return true; }
        if (at != TripPlace.Star) { if (at == TripPlace.Home && !OrbitMath.Elements(r, v, w.MuHome).IsBound) { var x = PlanetTransfer.Exit(w, r, v, t); Arrival = Cheapest(w, x.r, x.v, x.t); Leg = TripLeg.Escape; return true; } return false; }
        var hit = LunarTransfer.Predict(PlanetTransfer.Bodies(w, 1), r, v, t, 450 * Day); Arrival = hit.Hit ? hit.TimePeri : Cheapest(w, r, v, t); Leg = TripLeg.Mid1; return true;
    }
    /// <summary>The day to meet the planet that costs the least from a way round the star.</summary>
    private static double Cheapest(PlanetWorld w, Vec3 r, Vec3 v, double t)
    {
        double best = double.PositiveInfinity, at = t + 200 * Day; for (double d = 30; d < 500; d += 2) if (OrbitMath.Lambert(r, w.There(t + d * Day).r, d * Day, w.MuSun, true, out Vec3 a, out Vec3 b)) { double c = (a - v).Length + PlanetTransfer.Brake(w, (b - w.There(t + d * Day).v).Length); if (c < best) { best = c; at = t + d * Day; } }
        return at;
    }

    /// <summary>After each wait and each burn.</summary>
    public TripOrder Next(PlanetWorld w, TripPlace at, Vec3 r, Vec3 v, double t, BurnEngine e)
    {
        if (at == TripPlace.Else) return Wait(t + 3600, "passing by another body");
        if (at == TripPlace.There && Leg < TripLeg.Trim) Leg = TripLeg.Trim;
        if (at == TripPlace.Star && Leg < TripLeg.Mid1) Leg = TripLeg.Mid1;
        for (int go = 0; go < 20; go++)
            switch (Leg)
            {
                case TripLeg.Wait:
                {
                    double a = (r.Length + Apogee) / 2, first = Departure - (Apogee > 0 ? 2 * System.Math.PI * System.Math.Sqrt(a * a * a / w.MuHome) : 0) - Early;
                    if (t < first - 60) return Wait(first, "to the window");
                    Leg = Apogee > 0 ? TripLeg.Raise : TripLeg.Leave; break;
                }
                case TripLeg.Raise:
                {
                    var p = PlanetTransfer.Raise(w, r, v, t, Departure, Arrival, Apogee, Lead + e.Seconds(3100) / 2); if (!p.Ok) return No(p.Message);
                    p = PlanetTransfer.AimRaise(w, r, v, t, p, Apogee, e); Leg = TripLeg.Turn; return new(TripDo.Burn, p.Time, p.DeltaV, F($"up to {(Apogee - w.HomeRadius) / 1e6:0} thousand km, where the turn is cheap"));
                }
                case TripLeg.Turn:
                {
                    if (!OrbitMath.Elements(r, v, w.MuHome).IsBound) { Leg = TripLeg.Escape; break; }
                    double go_ = t + OrbitMath.TimeToPeriapsis(r, v, w.MuHome); Arrival = PlanetTransfer.Nearby(w, go_, Arrival, x => { var q = PlanetTransfer.Turn(w, r, v, t, x, Lead + 60); return q.Ok ? q.DeltaV.Length + q.Rest : double.PositiveInfinity; }); var p = PlanetTransfer.Turn(w, r, v, t, Arrival, Lead + 60); if (!p.Ok) return No(p.Message);
                    Leg = TripLeg.Leave; if (p.DeltaV.Length < 1) break; return new(TripDo.Burn, p.Time, p.DeltaV, F($"into the plane of the way out, {p.Rest:0} m/s left to leave"));
                }
                case TripLeg.Leave:
                {
                    var el = OrbitMath.Elements(r, v, w.MuHome); if (!el.IsBound) { Leg = TripLeg.Escape; break; }
                    double per = el.Period, half = e.Seconds(el.Eccentricity > 0.3 ? 1000 : 3900) / 2, from = Lead + half; LeavePlan best = default; var say = "";
                    for (int k = 0; k < 24; k++)          // the moon in the way: a turn or some hours later
                    {
                        double f = from + k * (el.Eccentricity > 0.3 ? per : System.Math.Max(per, 7200)); if (k > 3 && el.Eccentricity > 0.3) break; double when = PlanetTransfer.Nearby(w, t + f + (el.Eccentricity > 0.3 ? OrbitMath.TimeToPeriapsis(r, v, w.MuHome) : per / 2), Arrival, x => { var q = PlanetTransfer.Leave(w, r, v, t, x, f, per, 120); return q.Ok ? q.DeltaV.Length : double.PositiveInfinity; });
                        var p = PlanetTransfer.Leave(w, r, v, t, when, f, per); if (!p.Ok) { say = p.Message; continue; } p = PlanetTransfer.BestLeave(w, r, v, t, p, when, e, out bool moon); if (!best.Ok || !moon) { best = p; Arrival = when; } if (!moon) break;
                    }
                    if (!best.Ok) return No(say); Leg = TripLeg.Escape; return new(TripDo.Burn, best.Time, best.DeltaV, F($"off, {(Arrival - best.Time) / Day:0} days to arrive"));
                }
                case TripLeg.Escape:
                {
                    if (at == TripPlace.Star) { Leg = TripLeg.Mid1; break; }
                    if (OrbitMath.Elements(r, v, w.MuHome).IsBound) { if (++Tries > 3) return No("it did not get away"); Leg = TripLeg.Leave; break; }
                    return Wait(PlanetTransfer.Exit(w, r, v, t).t + 120, "out of the planet's reach");
                }
                case TripLeg.Mid1: case TripLeg.Mid2: case TripLeg.Mid3:
                {
                    double before = Leg == TripLeg.Mid1 ? double.PositiveInfinity : Leg == TripLeg.Mid2 ? 70 * Day : 9 * Day; if (Arrival - t > before + 3600) return Wait(Arrival - before, "to the next correction");
                    double lead = Lead + 480; var (p, u) = OrbitMath.Propagate(r, v, w.MuSun, lead); var c = PlanetTransfer.Correct(w, p, u, t + lead, Arrival); var was = Leg; if (!c.Ok) { if (was == TripLeg.Mid3) return No(c.Message); Leg++; Arrival = Cheapest(w, r, v, t); break; }
                    Arrival = c.Arrival.TimePeri; Leg++; if (c.DeltaV.Length < 0.4) break; return new(TripDo.Burn, t + lead, c.DeltaV, F($"correction, {(Arrival - t) / Day:0} days to arrive"));
                }
                case TripLeg.Reach:
                {
                    if (at == TripPlace.There) { Leg = TripLeg.Trim; break; }
                    var a = LunarTransfer.Predict(PlanetTransfer.Bodies(w, 1), r, v, t, System.Math.Max(Arrival - t, 0) + 20 * Day); if (!a.Hit) { if (++Tries > 3) return No("the way misses the planet"); Leg = TripLeg.Mid3; Arrival = System.Math.Max(Arrival, t + 5 * Day); break; }
                    return Wait(a.TimeEntry + 120, "into the planet's reach");
                }
                case TripLeg.Trim:
                {
                    var a = LunarTransfer.FromBodyState(new TransferBodies { MuBody = w.MuThere }, r, v, t); if (!a.Hit)
                    {
                        // home, after its brake: the planet holds it now, and it falls into the air all the same
                        if (w.Straight is { Edge: > 0 } && OrbitMath.Elements(r, v, w.MuThere) is { IsBound: true } b && b.PeriapsisRadius < w.ThereRadius + 110e3) { Arrival = t + OrbitMath.TimeToPeriapsis(r, v, w.MuThere); Leg = TripLeg.Straight; break; }
                        Leg = TripLeg.Round; break;
                    }
                    Arrival = a.TimePeri;
                    if (w.Straight != null)
                    {
                        // three looks at it: on coming into the planet's reach, five hours and an hour and a half before; then the landing computer has it, with its jets and in the air with its lift
                        double left = Arrival - t, next = left > 7 * 3600 ? 5 * 3600 : left > 2.2 * 3600 ? 5400 : 0; bool fast = r.Length > w.Straight.SlowAt && w.Straight.SlowCost(a.VInf) > 0; if (!fast && left < HandOver + 2 * Lead) { Leg = TripLeg.Straight; break; }
                        var q = PlanetTransfer.TrimStraight(w, r, v, t, Lead + 300, out double along, out double across); if (!q.Ok) return No(q.Message); double big = q.DeltaV.Length;
                        if (big > LeastTrim && (System.Math.Abs(across) > 2e3 || !(System.Math.Abs(along) < 20e3)) && ++Tries < 8) return new(TripDo.Burn, q.Time, q.DeltaV, F($"aiming at the landing place, {(double.IsFinite(along) ? F($"{along / 1000:0} km along, {across / 1000:0} km across off") : "it would miss the air")}"));
                        if (fast && left <= (w.Straight.Edge > 0 ? 2.2 : 5.2) * 3600) { Leg = TripLeg.Slow; Tries = 0; break; }          // (home: the brake is some minutes before the air, one more look fits in)
                        if (next > 0) return Wait(Arrival - next, "falling towards the planet"); Leg = TripLeg.Straight; break;
                    }
                    if (Arrival - t < 4 * Lead || System.Math.Abs(a.PeriRadius - w.LowOrbit) < 45e3 || ++Tries > 6) { Leg = TripLeg.Brake; break; }
                    var p = PlanetTransfer.Trim(w, r, v, t, Lead + 480); if (!p.Ok || p.DeltaV.Length < 0.15) { Leg = TripLeg.Brake; break; }
                    if (Arrival - t > 5 * 3600) { } else Leg = TripLeg.Brake;
                    return new(TripDo.Burn, p.Time, p.DeltaV, F($"the low point from {(a.PeriRadius - w.ThereRadius) / 1000:0} to {(w.LowOrbit - w.ThereRadius) / 1000:0} km"));
                }
                case TripLeg.Slow:
                {
                    // too fast for the air: the engines brake it half an hour before, and it is aimed once more after it
                    var p = PlanetTransfer.SlowDown(w, r, v, t, e); if (!p.Ok) return No(p.Message); Leg = TripLeg.Trim; if (p.DeltaV.Length < 1) break;
                    return new(TripDo.Burn, p.Time, p.DeltaV, w.Straight!.Edge > 0 ? F($"braking before the air, to {w.Straight.Edge / 1000:0.0} km/s in it") : "braking before the air");
                }
                case TripLeg.Brake:
                {
                    if (OrbitMath.Elements(r, v, w.MuThere).IsBound) { Leg = TripLeg.Round; break; }
                    var p = PlanetTransfer.Capture(w, r, v, t, e); if (!p.Ok) return No(p.Message); Leg = TripLeg.Round; Tries = 0;
                    if (p.Time - e.Seconds(p.DeltaV.Length) / 2 - t < 90) { if (p.Time < t) return No("the low point is behind it"); }
                    return new(TripDo.Burn, p.Time, p.DeltaV, F($"braking into the low orbit, {(w.LowOrbit - w.ThereRadius) / 1000:0} km"));
                }
                case TripLeg.Round:
                {
                    var el = OrbitMath.Elements(r, v, w.MuThere);
                    if (!el.IsBound) { if (++Tries > 2) return No("it is not held by the planet"); var (p, u) = OrbitMath.Propagate(r, v, w.MuThere, Lead); return new(TripDo.Burn, t + Lead, u.Normalized() * (0.97 * System.Math.Sqrt(2 * w.MuThere / p.Length) - u.Length), "it was not held: braking again"); }
                    double pe = el.PeriapsisRadius, ap = el.SemiMajorAxis * (1 + el.Eccentricity); if (pe > w.LowOrbit - 70e3 && ap < w.LowOrbit + 90e3 || Tries > 5) { Leg = TripLeg.Down; return new(TripDo.Arrived, t, default, F($"in orbit, {(pe - w.ThereRadius) / 1000:0} x {(ap - w.ThereRadius) / 1000:0} km")); }
                    Tries++; bool low = System.Math.Abs(pe - w.LowOrbit) < System.Math.Abs(ap - w.LowOrbit) && pe > w.LowOrbit - 120e3; double dt = low ? OrbitMath.TimeToPeriapsis(r, v, w.MuThere) : OrbitMath.TimeToApoapsis(r, v, w.MuThere); if (dt < Lead + 60) dt += el.Period;
                    var (q, s) = OrbitMath.Propagate(r, v, w.MuThere, dt); return new(TripDo.Burn, t + dt, OrbitMath.SetOppositeApsisDv(q, s, w.MuThere, w.LowOrbit), F($"the orbit, {(pe - w.ThereRadius) / 1000:0} x {(ap - w.ThereRadius) / 1000:0} km, made round"));
                }
                case TripLeg.Straight:
                {
                    if (Arrival - t > HandOver + 60) return Wait(Arrival - HandOver, "falling towards the planet"); Leg = TripLeg.Down; return new(TripDo.Arrived, t, default, F($"straight in, the air in {(Arrival - t) / 60 - 4:0} min"));
                }
                case TripLeg.Down: return new(TripDo.Arrived, t, default, "in orbit");
                default: return No("no trip");
            }
        return No("the plan goes round in circles");
    }
}
