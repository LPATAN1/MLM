using System;
using System.Collections.Generic;
using KittenJeb.Core.Guidance;

namespace KittenJeb.Game.Radio;

/// <summary>What a craft of ours is doing at this moment, as its autopilot knows it.</summary>
internal record struct Snap
{
    /// <summary>s of game time.</summary>
    public double Time;
    public bool Stack, Booster, Ship;
    public double Alt, VUp, Speed, Mach, Q;
    public AscentPhase? Ascent;
    public LandingPhase? Landing;
    /// <summary>m over the arms' rails (or the ground), while it lands.</summary>
    public double Bottom;
    /// <summary>It is to end in the arms.</summary>
    public bool Arms;
    /// <summary>"" not asked, open, go, sea.</summary>
    public string Call;
    public double LastCall, Miss, Reach;
    /// <summary>s of game time to the booster's cut-off before the hot staging, NaN: not known.</summary>
    public double Cutoff;
    public double DeorbitIn;
    public bool DeorbitBurns;
    public int Lit, Engines;
    public bool InOrbit;
}

/// <summary>
/// Listens to one craft and says, on the frame it happens, what a controller would. Nothing by the clock of the mission: every moment is one the craft tells (an engine that lights, a phase, a height)
/// or one that is known ahead because it never changes: from each height the booster needs the same time to its landing burn (0.6 s of difference in eight flights) and the ship to the arms (0.6 s; 0.2
/// under 40 m). Pure, so the recorded flights can be played to it.
/// </summary>
internal sealed class FlightEar
{
    // ---- measured in the flights of 12-27..29: height (m) and s to the touch / to the booster's landing burn
    private static readonly double[] ShipH = { .6, 1, 1.5, 2, 3, 4, 5, 7, 10, 15, 20, 30, 40, 50, 60, 80, 100, 150, 200, 300, 400, 500, 600, 800, 1000, 1500, 2000, 3000, 4000, 5000, 6000, 8000, 10000, 12000, 14000, 16000, 20000 };
    private static readonly double[] ShipT = { 0, .3, .62, .9, 1.33, 1.64, 1.89, 2.3, 2.8, 3.49, 4.19, 5.58, 7.09, 8.27, 8.82, 9.58, 10.18, 11.49, 12.95, 15.14, 17.11, 19.06, 21.01, 24.88, 28.64, 38.01, 47.23, 64.79, 81.48, 97.25, 112.03, 138.85, 162.37, 182.84, 200.16, 214.7, 237.54 };
    private static readonly double[] BoostH = { 495, 600, 800, 1000, 1500, 2000, 2500, 3000, 4000, 5000, 6000, 8000, 10000, 12000, 15000, 20000 };
    private static readonly double[] BoostT = { 0, 1.01, 2.98, 4.89, 9.54, 14, 18.28, 22.4, 30.47, 38.05, 45.01, 56.34, 63.8, 68.71, 73.73, 79.39 };
    /// <summary>The ship's landing burn, s before the touch.</summary>
    internal const double ShipBurn = 18.6;

    private static double At(double[] h, double[] t, double x)
    {
        if (!(x < h[^1])) return double.NaN;
        if (x <= h[0]) return t[0];
        int i = Array.BinarySearch(h, x); if (i < 0) i = ~i;
        return t[i - 1] + (t[i] - t[i - 1]) * (x - h[i - 1]) / (h[i] - h[i - 1]);
    }
    /// <summary>What the table falls at there (m/s), without steps from one line of it to the next.</summary>
    private static double Falls(double[] h, double[] t, double x)
    {
        double Of(int i) => (h[i] - h[i - 1]) / (t[i] - t[i - 1]);
        double Mid(int i) => (h[i] + h[i - 1]) / 2;
        if (x <= Mid(1)) return Of(1);
        for (int i = 2; i < h.Length; i++) if (x <= Mid(i)) return Of(i - 1) + (Of(i) - Of(i - 1)) * (x - Mid(i - 1)) / (Mid(i) - Mid(i - 1));
        return Of(h.Length - 1);
    }

    /// <summary>s to the touch of the arms.</summary>
    internal static double ToTouch(in Snap s)
    {
        if (!s.Ship || s.Landing is not (LandingPhase.Coast or LandingPhase.Correction or LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover) || s.VUp > 2) return double.NaN;
        double t = At(ShipH, ShipT, s.Bottom);
        if (s.Landing is LandingPhase.Coast or LandingPhase.Correction && s.VUp < -20 && t > ShipBurn && s.Bottom < 6000) t = ShipBurn + (t - ShipBurn) * Math.Clamp(Falls(ShipH, ShipT, s.Bottom) / -s.VUp, .7, 1.4);
        return t;
    }

    /// <summary>s to its landing burn, falling.</summary>
    internal static double ToBurn(in Snap s)
    {
        if (s.Landing is not (LandingPhase.Coast or LandingPhase.Correction) || s.VUp > -20) return double.NaN;
        if (s.Ship) return ToTouch(s) - ShipBurn;
        return s.Booster ? At(BoostH, BoostT, s.Bottom) * Math.Clamp(Falls(BoostH, BoostT, s.Bottom) / -s.VUp, .7, 1.4) : double.NaN;
    }

    private Snap _was;
    private bool _first = true;
    private double _burn = double.NaN, _liftoff = double.NaN, _apart = double.NaN, _heat, _qAt = double.NaN, _qOld, _seco = double.NaN;
    private readonly HashSet<string> _done = new();

    /// <summary>What is about to happen: (how much it matters, game s from now).</summary>
    internal readonly List<(int rank, double inS)> Due = new();
    /// <summary>The touch of the arms is this far away (game s), NaN: no ship on its way into them.</summary>
    internal double Touch = double.NaN;

    /// <summary>It has just come off its booster; or the booster off its ship.</summary>
    internal void Apart(double time) => _apart = time;

    /// <summary>One frame. say(key, in how many game s).</summary>
    internal void Step(in Snap s, Action<string, double> say)
    {
        Due.Clear();
        Snap w = _was;
        double burn = ToBurn(s), wasBurn = _burn;
        Touch = s.Arms && s.Call != "sea" ? ToTouch(s) : double.NaN;
        if (!_first && s.Time > w.Time)
        {
            void Once(string key, double inS = 0) { if (_done.Add(key)) say(key, inS); }
            // passed just now; not something a time warp jumped over
            bool Down(double was, double now, double at, double slack) => was > at && now <= at && now > at - slack;

            // ---- up
            if (s.Ascent is { } up)
            {
                if (s.Stack)
                {
                    if (double.IsNaN(_liftoff) && s.VUp > 3) _liftoff = s.Time;
                    if (s.Time - _liftoff > 12 && s.Time - _liftoff < 25 && s.Engines > 0 && s.Lit == s.Engines) Once("pressure");
                    if (w.Mach < 1 && s.Mach >= 1) Once("supersonic");
                    if (up == AscentPhase.GravityTurn && w.Ascent is AscentPhase.VerticalClimb or AscentPhase.Liftoff) Once("pitch");
                    // Max Q: the pressure still grows, but ever less: some 6 s before the top
                    if (double.IsNaN(_qAt)) (_qAt, _qOld) = (s.Time, s.Q);
                    else if (s.Time - _qAt >= 1)
                    {
                        double grow = (s.Q - _qOld) / (s.Time - _qAt);
                        if (s.Q > 8000 && s.VUp > 100 && grow < .0175 * s.Q) { if (grow > 0) Once("maxq"); else _done.Add("maxq"); }
                        (_qAt, _qOld) = (s.Time, s.Q);
                    }
                    if (double.IsFinite(s.Cutoff))
                    {
                        Due.Add((9, s.Cutoff - MecoLead));
                        // said so that its last word falls on the cut-off
                        if (s.Cutoff <= MecoLead) Once("meco");
                    }
                }
                else if (s.Ship)
                {
                    if (s.Time - _apart > 14 && s.Time - _apart < 40 && s.Lit > 0 && s.Lit == s.Engines) Once("shippressure");
                    if (w.Alt < 100_000 && s.Alt >= 100_000) Once("views");
                    if (s.Time - _apart > 110 && s.Time - _apart < 200 && up == AscentPhase.Insertion) Once("nominal");
                }
                if (!s.Stack && up is AscentPhase.Coast or AscentPhase.Circularize && w.Ascent == AscentPhase.Insertion) { Once("seco"); Once("shipfts", 4); _seco = s.Time; }
                if (!s.Stack && s.InOrbit && up == AscentPhase.Done && w.Ascent is AscentPhase.Coast or AscentPhase.Circularize or AscentPhase.Insertion) Once("orbit");
            }
            else if (w.Ascent is AscentPhase.Coast or AscentPhase.Circularize && !s.Stack && s.Landing == null && s.InOrbit && double.IsFinite(_seco)) Once("orbit");          // the ascent lets go on the very step it is done

            // ---- down
            if (s.Landing is { } land)
            {
                if (s.Booster && !s.Stack)
                {
                    if (land == LandingPhase.Boostback && s.Lit >= 12 && w.Lit < 12) Once("boostback");
                    if (w.Landing == LandingPhase.Boostback && land == LandingPhase.Coast) Once("boostbackoff");
                    if (land == LandingPhase.Coast && w.VUp >= 0 && s.VUp < 0 && s.Alt > 30_000) Once("comingback");
                    if (s.Call == "open" && w.Call != "open") Once("asked", 3.8);          // after "making its way back down"
                    if (s.Call != "open" && w.Call == "open") say("-asked", 0);
                    if (s.Call == "go" && w.Call == "open") say("boostergo", 0);
                    if (s.Call == "sea" && w.Call != "sea") Once("boosternogo");
                    if (double.IsFinite(burn))
                    {
                        Due.Add((9, burn));
                        if (Down(wasBurn, burn, 34, 4)) Once("fts");
                        if (Down(wasBurn, burn, 21, 3)) Once("burn20");
                    }
                    if (land == LandingPhase.LandingBurn && w.Landing is LandingPhase.Coast or LandingPhase.Correction) Once("boosterburn");
                    if (land is LandingPhase.Touchdown or LandingPhase.Landed && w.Landing is not (LandingPhase.Touchdown or LandingPhase.Landed)) { if (s.Call == "sea") Once("splash", 1); else if (s.Arms || w.Arms) Once("boostercaught"); }
                }
                if (s.Ship)
                {
                    if (land == LandingPhase.Deorbit)
                    {
                        if (Down(w.DeorbitIn, s.DeorbitIn, 125, 10)) Once("deorbit2");
                        if (double.IsFinite(s.DeorbitIn) && !s.DeorbitBurns) Due.Add((7, s.DeorbitIn));
                    }
                    if (s.DeorbitBurns && !w.DeorbitBurns) Once("relight");
                    if (!s.DeorbitBurns && w.DeorbitBurns) say("relightoff", 0);
                    if (land == LandingPhase.Coast && s.VUp < 0)
                    {
                        if (Down(w.Alt, s.Alt, 100_000, 3000)) Once("entry");
                        if (Down(w.Alt, s.Alt, 88_000, 3000)) Once("attitude");
                        if (Down(w.Alt, s.Alt, 80_000, 3000) && s.Speed > 6000) Once("plasma");
                        if (w.Q < 700 && s.Q >= 700) Once("flaps");
                        if (Down(w.Alt, s.Alt, 62_000, 3000) && s.Miss < s.Reach) Once("trajectory");
                        double heat = Math.Sqrt(Math.Max(s.Q, 0)) * s.Speed * s.Speed;          // as Sutton and Graves: the root of the density by the cube of the speed
                        _heat = Math.Max(_heat, heat);
                        if (_heat > 1e8 && s.Speed > 1500 && heat < .5 * _heat) Once("cooling");
                        if (w.Mach >= 1 && s.Mach < 1) Once("transonic");
                        if (s.Call == "go" && Down(w.Alt, s.Alt, s.LastCall, 2500)) Once("gate");
                    }
                    if (s.Call == "go" && w.Call == "open") say("shipgo", 0);
                    if (s.Call == "sea" && w.Call != "sea") Once("shipnogo");
                    if (double.IsFinite(burn))
                    {
                        Due.Add((9, burn));
                        if (Down(wasBurn, burn, 180, 5)) Once("min3");
                        if (Down(wasBurn, burn, 61, 3)) Once("min1");
                        if (Down(wasBurn, burn, 46, 3)) Once("sec45");
                        if (Down(wasBurn, burn, 20.5, 3)) Once("sec20");
                        if (Down(wasBurn, burn, 9, 2) && s.Miss < 300) Once("target");
                    }
                    if (land == LandingPhase.LandingBurn && w.Landing is LandingPhase.Coast or LandingPhase.Correction) { Once("shipburn"); Once("flip", 1.9); }
                    if (land is LandingPhase.Touchdown or LandingPhase.Landed && w.Landing is not (LandingPhase.Touchdown or LandingPhase.Landed) && (s.Arms || w.Arms) && s.Call != "sea") Once("shipcaught");
                }
            }
        }
        (_was, _burn, _first) = (s, burn, false);
    }

    /// <summary>"Booster engine cut off" lasts 1.65 s: it begins so long before.</summary>
    internal const double MecoLead = 1.65;
}
