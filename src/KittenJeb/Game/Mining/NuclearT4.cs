using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>The T4 power unit (user 11-18, docs/T4_NUCLEAR.md): a molten-salt thorium breeder in one cargo crate, ~160 MW thermal, two sCO2
/// Brayton turbo-alternators, ~60 MWe at full power; run remotely from the Earth (1.28 s light delay each way) or from a habitat on its grid, no
/// crew. A real-enough plant to operate: one-group point kinetics with the prompt-jump approximation (delayed neutrons set the pace), the rods'
/// S-curve worth, a strong negative temperature coefficient, iodine and xenon (sparged out of the salt by the off-gas system, so far less than in
/// a solid-fuel reactor), four groups of decay heat after a shutdown, automatic rod control holding a power set-point (LOW / MED / HIGH / LOAD
/// FOLLOW), the start-up sequence (preheat the frozen salt in its drain tank, fill the core, the approach to criticality, the power ascension at
/// 5 %/min), the trips (high temperature, short period, low salt temperature) and the passive drain (a power failure thaws the freeze valve and
/// the salt drains into its tank). Its electricity is limited by the radiator panels built on the Moon round it (~3.3 MW rejected each).
/// The fuel: the salt's fissile U-233 bred from its thorium (breeding ratio ~1.03); the thorium topped up from the fuel salt plant (lunar
/// thorium and uranium from the refinery's slag).</summary>
internal sealed class Reactor
{
    public int SiteId;

    // ------------------------------------------------------------------ the design
    public static double EtaMax => Math.Min(0.52, 0.38 * Research.M(Stat.ReactorEta));
    public const double RatedThW = 160e6, HouseBaseW = 0.25e6, HouseFrac = 0.012, PumpW = 0.35e6, IcW = 0.05e6;
    public const double PreheatW = 1.2e6, TraceW = 0.15e6;
    public const double CoreJK = 80e6, DrainJK = 60e6, LatentJ = 21000 * 460e3;            // the salt and the structure; FLiBe's latent heat
    public const double FreezeC = 459, TinC = 560, TavgRatedC = 630, ToutRatedC = 700, TripHighC = 760, TripLowC = 480;
    public const double Beta = 0.0032, Lambda = 0.08, RodWorthPcm = 4000, ExcessPcm = 2050, AlphaPcmK = -6.0, XeWorthPcm = 280;
    public const double Kx = RatedThW / (TavgRatedC - TinC);                                 // W/K: the primary loop's heat removal
    public static double PanelRejectW => 3.4e6 * Research.M(Stat.Radiator);
    public const double FissionShare = 0.939, RampPerS = 0.05 / 60, RodSpeed = 0.002, NMin = 1e-9, HzpN = 1e-3;
    public const double FissileKgPerMWd = 1.1e-3, BreedingRatio = 1.03, U0Kg = 520, Th0Kg = 9000, ThCapKg = 9500;
    public const double EarthDelayS = 1.28;
    public static readonly string[] ModeNames = { "OFF", "LOW 30 %", "MED 60 %", "HIGH 100 %", "LOAD FOLLOW" };
    public static readonly double[] ModeTargets = { 0, 0.30, 0.60, 1.00, -1 };

    public enum Ph { Cold, Preheat, Drained, Filling, Shutdown, Startup, Power, Draining }

    // ------------------------------------------------------------------ the state
    public Ph Phase = Ph.Cold;
    public double SaltC = -20, N = NMin, C = NMin, Rod, I, Xe, D1, D2, D3, D4, PhaseT, MeltJ, NSet, LowPowerT;
    public int Mode = 3;
    public bool Delivered, StartWanted, FromHabitat;
    public string Trip = "";
    public double U233Kg = U0Kg, ThKg = Th0Kg, UFedKg, ThFedKg, MWd, FpRemovedKg;
    public readonly List<(double at, string cmd)> Queue = new();
    public readonly List<string> Events = new();

    // ------------------------------------------------------------------ outputs (for the grid and the panel)
    public double ThW, GrossW, NetW, HouseW, RejectW, RejectCapW, RhoPcm, PeriodS = double.PositiveInfinity, FollowW, Supply = 1;
    public int Panels, PanelsMax;

    public bool InCore => Phase is Ph.Shutdown or Ph.Startup or Ph.Power or Ph.Filling;
    public double DecayW => (D1 + D2 + D3 + D4) * RatedThW;
    public double Flux => 2.4e14 * N;
    public double ModeTarget => Mode == 4 ? Math.Clamp((FollowW + HouseBaseW + PumpW) / (EtaMax * RatedThW), 0.10, 1.0) : ModeTargets[Mode];
    /// <summary>The power the radiators allow (the rated thermal power includes the decay heat: 6 % of it at full power).</summary>
    public double CapN => RejectCapW <= 0 ? 0 : Math.Clamp(0.98 * RejectCapW / (1 - EtaMax) / RatedThW, 0, 1.0);
    public bool RadLimited => Phase == Ph.Power && StartWanted && Mode > 0 && ModeTarget > CapN + 1e-3;
    public string PhaseName => Phase switch
    {
        Ph.Cold => SaltC < FreezeC ? "COLD - salt frozen in the drain tank" : "COLD",
        Ph.Preheat => "PREHEATING the drain tank",
        Ph.Drained => "DRAINED - salt molten in its tank",
        Ph.Filling => "FILLING the core",
        Ph.Shutdown => Trip.Length > 0 ? $"TRIPPED - {Trip}" : "SHUT DOWN - subcritical, rods in",
        Ph.Startup => "STARTUP - approach to criticality",
        Ph.Power => N < HzpN * 3 ? "CRITICAL - hot zero power" : "AT POWER",
        Ph.Draining => "DRAINING to the drain tank",
        _ => "",
    };

    private void Ev(string s)
    {
        Events.Insert(0, s);
        if (Events.Count > 8) Events.RemoveAt(Events.Count - 1);
        Log.Info($"Nuclear: {s}");
    }

    // ------------------------------------------------------------------ the commands (from the Earth: they arrive 1.28 s later)
    public void Command(string cmd, double now)
    {
        double at = now + (FromHabitat ? 0 : EarthDelayS);
        Queue.Add((at, cmd));
    }

    private void Execute(string cmd, Site s)
    {
        switch (cmd)
        {
            case "start":
                if (!Delivered) { Ev("START refused: no reactor module installed"); return; }
                Trip = "";
                StartWanted = true;
                if (Phase == Ph.Cold) { Phase = Ph.Preheat; PhaseT = 0; Ev("START: preheating the frozen salt in the drain tank"); }
                else Ev("START");
                break;
            case "shutdown":
                StartWanted = false;
                if (Phase is Ph.Power or Ph.Startup) Ev("SHUTDOWN: power down at 5 %/min, then the rods in");
                break;
            case "scram": Scram("manual SCRAM"); break;
            case "drain":
                if (InCore && Phase != Ph.Filling && N < 0.01) { Phase = Ph.Draining; PhaseT = 0; StartWanted = false; Ev("DRAIN: freeze valve thawed, the salt draining to its tank"); }
                else if (InCore) Ev("DRAIN refused: shut the reactor down first (or SCRAM)");
                break;
            case "reset": if (Trip.Length > 0 && Phase == Ph.Shutdown) { Ev($"trip reset ({Trip})"); Trip = ""; } break;
            default:
                if (cmd.StartsWith("mode") && int.TryParse(cmd[4..], out int m) && m >= 0 && m < ModeNames.Length) { Mode = m; Ev($"mode {ModeNames[m]}"); if (m == 0) StartWanted = false; }
                break;
        }
    }

    private void Scram(string why)
    {
        if (!InCore) return;
        Trip = why;
        StartWanted = false;
        Rod = 0;
        NSet = 0;
        if (Phase is Ph.Power or Ph.Startup or Ph.Filling) Phase = Ph.Shutdown;
        Ev($"SCRAM: {why} - the rods dropped");
    }

    // ------------------------------------------------------------------ physics
    private static double S(double r) { r = Math.Clamp(r, 0, 1); return r * r * (3 - 2 * r); }
    private static double DS(double r) { r = Math.Clamp(r, 0, 1); return 6 * r * (1 - r); }
    public double RodPcm => -RodWorthPcm * (1 - S(Rod));
    public double TempPcm => AlphaPcmK * (SaltC - 600);
    public double XePcm => -XeWorthPcm * Xe;
    public double FuelPcm => ExcessPcm + 8000 * (U233Kg / U0Kg - 1);

    /// <summary>The reactor for dt seconds of game time (any warp): fine steps up to two minutes, then quasi-static equilibrium.</summary>
    public void Step(Site s, double dt, double now)
    {
        if (dt <= 0) return;
        for (int i = Queue.Count - 1; i >= 0; i--) if (Queue[i].at <= now) { Execute(Queue[i].cmd, s); Queue.RemoveAt(i); }
        Panels = CountPanels(s, out PanelsMax);
        if (!Delivered && Nuclear.ModuleIn(s)) { Delivered = true; Phase = Ph.Cold; SaltC = -20; Ev("reactor module installed (first fuel: 520 kg U-233 equivalent, 9 t thorium in 21 t of salt)"); }
        RejectCapW = Panels * PanelRejectW;
        if (dt <= 120)
        {
            int n = (int)Math.Ceiling(dt / 0.1);
            double h = dt / n;
            for (int k = 0; k < n; k++) Fine(s, h);
        }
        else Coarse(s, dt);
        Fuel(s, dt);
    }

    private void Fine(Site s, double h)
    {
        PhaseT += h;
        bool powered = Supply > 0.3;
        // ---- the sequence
        switch (Phase)
        {
            case Ph.Cold: break;
            case Ph.Preheat:
            case Ph.Drained:
                if (Phase == Ph.Preheat && SaltC >= FreezeC + 50) { Phase = Ph.Drained; PhaseT = 0; Ev($"salt molten at {SaltC:0} C"); }
                if (Phase == Ph.Drained && StartWanted && SaltC >= FreezeC + 40) { Phase = Ph.Filling; PhaseT = 0; Ev("FILL: pressurising the drain tank, the salt rising into the core"); }
                break;
            case Ph.Filling:
                if (PhaseT >= 1200) { Phase = Ph.Shutdown; PhaseT = 0; Ev("core full: subcritical, rods in"); }
                break;
            case Ph.Shutdown:
                if (StartWanted && Trip.Length == 0) { Phase = Ph.Startup; PhaseT = 0; NSet = HzpN; Ev("STARTUP: withdrawing the rods - approach to criticality"); }
                break;
            case Ph.Startup:
                if (N >= HzpN * 0.9) { Phase = Ph.Power; PhaseT = 0; NSet = HzpN; Ev($"CRITICAL at {Rod * 100:0} % rods out - power ascension at 5 %/min"); }
                break;
            case Ph.Draining:
                if (PhaseT >= 600) { Phase = Ph.Drained; PhaseT = 0; Ev("drained: the salt in its tank"); }
                break;
        }
        // ---- the passive drain: no power to the pumps and the freeze valve's cooling for a minute
        if (InCore && !powered) { LowPowerT += h; if (LowPowerT > 60) { Scram("loss of power"); Phase = Ph.Draining; PhaseT = 0; Ev("freeze valve thawed by itself: the salt draining (passive)"); } }
        else LowPowerT = 0;
        // ---- the set-point and the rods
        double target = Phase == Ph.Power ? (StartWanted && Mode > 0 ? Math.Max(HzpN, Math.Min(ModeTarget, CapN)) : 0) : Phase == Ph.Startup ? HzpN : 0;
        if (Phase == Ph.Power && !StartWanted && N < 0.005 && NSet <= 0.005) { Rod = Math.Max(0, Rod - 0.01 * h); if (Rod <= 0.001) { Phase = Ph.Shutdown; PhaseT = 0; Ev("shut down: rods in, subcritical"); } }
        NSet += Math.Clamp(target - NSet, -RampPerS * h, RampPerS * h);
        // the runback: the salt too hot (the radiators cannot take it all) - the set-point down before the high-temperature trip
        if (Phase == Ph.Power && SaltC > 690) { NSet = Math.Max(HzpN, NSet - 0.002 * (SaltC - 690) * h); if (Events.Count == 0 || !Events[0].StartsWith("RUNBACK")) Ev($"RUNBACK: salt at {SaltC:0} C, power reduced"); }
        if (Phase == Ph.Power && target > NSet && NSet < 0.02) NSet = Math.Min(target, Math.Max(NSet, HzpN));
        double rho = (RodPcm + TempPcm + XePcm + FuelPcm) * 1e-5;
        if (Phase is Ph.Startup or Ph.Power && !(Phase == Ph.Power && !StartWanted && NSet <= 0.005 && N < 0.005))
        {
            // reactivity control: a demanded reactivity from the power error (a 50 s period at most), the rods driven toward it
            double err = NSet - N;
            double want = Math.Clamp(300e-5 * err / Math.Max(N, Phase == Ph.Startup ? 1e-6 : 0.03), -150e-5, Phase == Ph.Startup ? 80e-5 : 60e-5);
            double dRdt = (want - rho) / Math.Max(1e-5, RodWorthPcm * 1e-5 * DS(Math.Clamp(Rod, 0.02, 0.98))) / 2.0;
            Rod = Math.Clamp(Rod + Math.Clamp(dRdt, -RodSpeed * 3, RodSpeed) * h, 0, 1);
        }
        else if (InCore) Rod = Math.Max(0, Rod - 0.05 * h);
        rho = InCore ? (RodPcm + TempPcm + XePcm + FuelPcm) * 1e-5 : -0.1;
        RhoPcm = rho * 1e5;
        // ---- point kinetics, prompt jump: N = beta C / (beta - rho); C' = lambda (N - C)
        if (rho >= 0.9 * Beta) { Scram("prompt-critical guard"); rho = (RodPcm + TempPcm + XePcm + FuelPcm) * 1e-5; }
        double a = Beta / (Beta - rho);
        C *= Math.Exp(Lambda * (a - 1) * h);
        C = Math.Max(C, NMin);
        N = InCore ? Math.Max(a * C, NMin) : NMin;
        if (!InCore) C = NMin;
        PeriodS = Math.Abs(rho) < 1e-7 ? double.PositiveInfinity : (Beta - rho) / (Lambda * rho);
        if (InCore && PeriodS > 0 && PeriodS < 10 && N > 1e-4) Scram("short period");
        // ---- iodine and xenon (normalised to their full-power equilibrium); the off-gas sparging takes the xenon out
        const double lI = 2.93e-5, aXe = 6.1e-5, bXe = 3.5e-5;
        I += (lI * (N - I)) * h;
        Xe += (I * (aXe + bXe) - Xe * (aXe + bXe * N)) * h;
        if (!InCore) { Xe *= Math.Exp(-aXe * h); }
        // ---- decay heat
        DecayStep(h, InCore ? N : 0);
        // ---- heat: the fission and decay heat into the salt, the loop out to the turbines and the radiators
        ThW = InCore ? N * RatedThW * FissionShare + DecayW : DecayW * 0.3;
        double qMax = RejectCapW / (1 - EtaMax);
        // the secondary loop's flow follows the heat made (a constant average temperature programme, 630 C at any power): the turbines'
        // valves and the radiator bypass; it can take no more than the radiators reject
        double flow = Math.Max(Math.Max(NSet, ThW / RatedThW), 0.003);
        double q = InCore && powered ? Math.Clamp(Kx * flow * Math.Max(0, SaltC - TinC), 0, Math.Max(0, qMax)) : 0;
        bool turbines = Phase == Ph.Power && N > 0.02;
        double eta = turbines ? EtaMax * Math.Clamp((SaltC - 520) / (TavgRatedC - 520), 0, 1) : 0;
        GrossW = eta * q;
        RejectW = q - GrossW;
        double heat = Supply * HeaterW();
        double amb = 50e3 * Math.Clamp((SaltC + 20) / 720, 0, 2);
        double jk = InCore ? CoreJK : DrainJK;
        double dQ = (ThW - q + heat - amb) * h;
        // the salt freezing / melting: its latent heat held at the freezing point
        if (SaltC >= FreezeC - 0.01 && SaltC <= FreezeC + 0.01 && (MeltJ > 0 && MeltJ < LatentJ || dQ != 0))
        {
            double m = MeltJ + dQ;
            if (m >= 0 && m <= LatentJ) { MeltJ = m; SaltC = FreezeC; dQ = 0; }
            else if (m > LatentJ) { dQ = m - LatentJ; MeltJ = LatentJ; }
            else { dQ = m; MeltJ = 0; }
        }
        double t0 = SaltC;
        SaltC += dQ / jk;
        if (t0 < FreezeC && SaltC > FreezeC) { MeltJ = (SaltC - FreezeC) * jk; SaltC = FreezeC; if (MeltJ > LatentJ) { SaltC = FreezeC + (MeltJ - LatentJ) / jk; MeltJ = LatentJ; } }
        if (t0 > FreezeC && SaltC < FreezeC) { MeltJ = LatentJ + (SaltC - FreezeC) * jk; SaltC = FreezeC; if (MeltJ < 0) { SaltC = FreezeC + MeltJ / jk; MeltJ = 0; } }
        if (SaltC > FreezeC + 0.01) MeltJ = LatentJ;
        if (SaltC < FreezeC - 0.01) MeltJ = 0;
        SaltC = Math.Max(-40, SaltC);
        if (Phase == Ph.Drained && SaltC < FreezeC && MeltJ <= 0) { Phase = Ph.Cold; Ev("the salt froze in its tank (no heating): preheat again to restart"); }
        // ---- trips
        if (InCore && SaltC > TripHighC) Scram($"high salt temperature {SaltC:0} C");
        if (InCore && Phase != Ph.Filling && SaltC < TripLowC && N < 0.02) { Phase = Ph.Draining; PhaseT = 0; StartWanted = false; Ev($"salt at {SaltC:0} C: drained before it freezes in the core"); }
        // ---- the electricity
        HouseW = HouseNeedW();
        NetW = GrossW - HouseW;
    }

    private double HeaterW() => Phase switch
    {
        Ph.Preheat => PreheatW,
        Ph.Drained => TraceW * 2 * Math.Clamp((560 - SaltC) / 20, 0, 1),
        Ph.Filling or Ph.Shutdown or Ph.Startup => TraceW * 3 * Math.Clamp((605 - SaltC) / 10, 0, 1),
        Ph.Draining => TraceW,
        Ph.Power => N < 0.02 ? TraceW * 3 * Math.Clamp((605 - SaltC) / 10, 0, 1) : 0,
        _ => 0,
    };

    private double HouseNeedW() => IcW + (InCore ? PumpW : 0) + HeaterW() + (GrossW > 0 ? HouseBaseW + HouseFrac * GrossW : 0);

    private void DecayStep(double h, double n)
    {
        static double G(double d, double f, double l, double n, double h) { double e = Math.Exp(-l * h); return d * e + f * n * (1 - e); }
        // (the four groups' shares add up to the 6.1 % of the rated power the decay heat is at full power)
        D1 = G(D1, 0.024, 1 / 80.0, n, h); D2 = G(D2, 0.016, 1 / 1500.0, n, h); D3 = G(D3, 0.012, 1 / 30000.0, n, h); D4 = G(D4, 0.009, 1 / 6e5, n, h);
    }

    /// <summary>A long step (high warp): the sequence runs through, the plant at its equilibrium.</summary>
    private void Coarse(Site s, double dt)
    {
        PhaseT += dt;
        bool powered = Supply > 0.3;
        if (InCore && !powered) { Scram("loss of power"); Phase = Ph.Drained; Ev("freeze valve thawed: the salt drained (passive)"); }
        if (Phase == Ph.Preheat)
        {
            // the heaters' energy: up to the freezing point, then the latent heat, then on up (as the fine step does it)
            double e = Supply * PreheatW * dt;
            if (SaltC < FreezeC) { double n1 = (FreezeC - SaltC) * DrainJK; if (e < n1) { SaltC += e / DrainJK; e = 0; } else { e -= n1; SaltC = FreezeC; MeltJ = 0; } }
            if (e > 0 && MeltJ < LatentJ) { double m = Math.Min(e, LatentJ - MeltJ); MeltJ += m; e -= m; }
            if (e > 0 && MeltJ >= LatentJ) SaltC += e / DrainJK;
            if (SaltC >= FreezeC + 50) { SaltC = FreezeC + 50; MeltJ = LatentJ; Phase = Ph.Drained; Ev("salt molten (preheated)"); }
        }
        if (Phase == Ph.Drained && StartWanted && powered) Phase = Ph.Filling;
        if (Phase == Ph.Filling) { Phase = Ph.Shutdown; }
        if (Phase == Ph.Draining) Phase = Ph.Drained;
        if (Phase == Ph.Shutdown && StartWanted && Trip.Length == 0) Phase = Ph.Startup;
        if (Phase == Ph.Startup) { Phase = Ph.Power; Ev("CRITICAL (fast-forward): power ascension"); }
        double target = Phase == Ph.Power && StartWanted && Mode > 0 ? Math.Min(ModeTarget, CapN) : 0;
        if (Phase == Ph.Power && target <= 0.0) { Phase = Ph.Shutdown; Ev("shut down (fast-forward)"); }
        if (Phase == Ph.Power)
        {
            NSet = N = Math.Max(target, HzpN);
            C = N; I = N; Xe = (aXe0 + bXe0) * N / (aXe0 + bXe0 * N);
            D1 = 0.024 * N; D2 = 0.016 * N; D3 = 0.012 * N; D4 = 0.009 * N;
            ThW = N * RatedThW * FissionShare + DecayW;
            SaltC = Math.Min(TavgRatedC, TinC + ThW / (Kx * Math.Max(N, 0.003)));
            // the rods where the reactor is critical now
            double need = -(TempPcm + XePcm + FuelPcm);           // the rods' worth that balances the rest
            double f = Math.Clamp(1 + need / RodWorthPcm, 0, 1);
            Rod = InvS(f);
            if (f >= 1 && need > 0) { /* the fuel is short: the rods all out and the power lower */ N = Math.Max(HzpN, N * 0.9); }
            double q = Math.Min(ThW, RejectCapW / (1 - EtaMax));
            GrossW = EtaMax * q; RejectW = q - GrossW;
            RhoPcm = 0; PeriodS = double.PositiveInfinity;
        }
        else
        {
            N = InCore ? NMin : NMin; C = N; NSet = 0;
            if (InCore) Rod = 0;
            Xe *= Math.Exp(-6.1e-5 * dt); I *= Math.Exp(-2.93e-5 * dt);
            DecayStep(dt, 0);
            ThW = DecayW; GrossW = 0; RejectW = 0;
            // the trace heaters hold the salt molten while there is power; without it (and once the decay heat is gone) it freezes
            if (Phase is Ph.Drained or Ph.Shutdown && powered) SaltC = Phase == Ph.Drained ? 560 : 605;
            if (Phase == Ph.Drained && !powered && DecayW < 60e3) { SaltC = -20; MeltJ = 0; Phase = Ph.Cold; Ev("the salt froze in its tank (no heating)"); }
        }
        HouseW = HouseNeedW();
        NetW = GrossW - HouseW;
    }

    private const double aXe0 = 6.1e-5, bXe0 = 3.5e-5;
    private static double InvS(double f) { double lo = 0, hi = 1; for (int i = 0; i < 40; i++) { double m = (lo + hi) / 2; if (S(m) < f) lo = m; else hi = m; } return (lo + hi) / 2; }

    /// <summary>The fuel: the fissions burn U-233, the thorium breeds it back (BR 1.03 while there is thorium); the fuel plant's casks top it up.</summary>
    private void Fuel(Site s, double dt)
    {
        double mwd = N * RatedThW * dt / 8.64e10;
        if (!InCore || N < 1e-6) mwd = 0;
        MWd += mwd;
        double burn = mwd * FissileKgPerMWd;
        double br = BreedingRatio * Math.Clamp(ThKg / 1000, 0, 1);
        U233Kg = Math.Max(0, U233Kg - burn + burn * br);
        ThKg = Math.Max(0, ThKg - burn * br);
        FpRemovedKg += burn;                                                        // the fission products the online cleanup takes out
        // the fuel salt canisters the Optimus set down at the fuel port (user 11-18: "que se inyecte a la central"): melted into the salt
        if (s.Slots.Count == 0) MiningWorld.MakeSlotsFor(s);
        foreach (Slot sl in s.Slots)
            while (sl.Item == Item.FuelCanister && sl.Count > 0 && Delivered)
            {
                sl.Count--;
                if (sl.Count == 0) sl.Item = Item.None;
                ThKg += FuelPlant.CanThKg; ThFedKg += FuelPlant.CanThKg;
                UFedKg += FuelPlant.CanUKg; U233Kg += FuelPlant.CanUKg * 0.0072; ThKg += FuelPlant.CanUKg * 0.6;     // natural uranium: its U-235 burns as fissile, its U-238 breeds like the thorium
                CanistersIn++;
                Ev($"fuel salt canister {CanistersIn} injected: +{FuelPlant.CanThKg:0} kg thorium, +{FuelPlant.CanUKg:0.0} kg uranium (lunar)");
            }
    }

    public int CanistersIn;

    public double BurnKgPerDay => N * RatedThW * 86400 / 8.64e10 * FissileKgPerMWd;
    public double ThDaysLeft => BurnKgPerDay * BreedingRatio > 1e-9 ? (ThKg - 1000) / (BurnKgPerDay * BreedingRatio) : double.PositiveInfinity;

    /// <summary>The radiator panels done (an element of the "Radiators" stage with the panel's model).</summary>
    private static int CountPanels(Site s, out int max)
    {
        int n = 0;
        max = 0;
        for (int si = 0; si < s.Bp.Stages.Count; si++)
            for (int i = 0; i < s.Bp.Stages[si].Elements.Count; i++)
                if (s.Bp.Stages[si].Elements[i].Model == BaseGeo.NkRadPanel) { max++; if (si < s.Stage || s.Elements[si][i].Done) n++; }
        return n;
    }

    // ------------------------------------------------------------------ saved
    public double[] SaveV() => new[] { (double)Phase, SaltC, N, C, Rod, I, Xe, D1, D2, D3, D4, PhaseT, MeltJ, NSet, Mode, Delivered ? 1 : 0, StartWanted ? 1 : 0, FromHabitat ? 1 : 0,
        U233Kg, ThKg, UFedKg, ThFedKg, MWd, FpRemovedKg };

    public void LoadV(double[] v)
    {
        int i = 0;
        double Nx() => i < v.Length ? v[i++] : 0;
        if (v.Length < 24) return;
        Phase = (Ph)(int)Nx(); SaltC = Nx(); N = Math.Max(NMin, Nx()); C = Math.Max(NMin, Nx()); Rod = Nx(); I = Nx(); Xe = Nx(); D1 = Nx(); D2 = Nx(); D3 = Nx(); D4 = Nx(); PhaseT = Nx();
        MeltJ = Nx(); NSet = Nx(); Mode = (int)Nx(); Delivered = Nx() > 0.5; StartWanted = Nx() > 0.5; FromHabitat = Nx() > 0.5;
        U233Kg = Nx(); ThKg = Nx(); UFedKg = Nx(); ThFedKg = Nx(); MWd = Nx(); FpRemovedKg = Nx();
    }
}

/// <summary>The fuel salt plant (user 11-18: "el fabricador de uranio para poder extraer uranio de la Luna"): it takes the MRE refineries' slag
/// (the thorium and uranium oxides do not reduce at the cells' voltage: they stay in the slag, ~1.7 x the regolith's grade - Malapert's highland
/// regolith ~1.2 ppm Th and ~0.33 ppm U), crushes and mills it, fluorinates it (the fluorine electrolysed back out and recycled), separates the
/// ThF4 and UF4 (the uranium volatilised as UF6 and frozen out in the cold traps), and casts them into fuel salt in its hot cell; the casks go to
/// the reactors on the body. Run remotely, no crew. ~15 t of slag an hour gives ~0.6 kg of thorium a day: one plant feeds ~3 reactors.</summary>
internal sealed class FuelPlant
{
    public int SiteId;
    // game balance (11-18): thorium and uranium x3 (KREEP-rich ground, as round Imbrium, reaches 5-10 ppm Th)
    public const double PowerW = 1.6e6, ThPpmSlag = 3 * 1.2 / 0.58, UPpmSlag = 3 * 0.33 / 0.58, ReachM = 3000;
    public static double SlagKgH => 15000 * Research.M(Stat.FuelSlag);
    public static double Recovery => Math.Min(0.97, 0.8 * Research.M(Stat.FuelRecovery));
    public double ThKg, UKg, SlagDoneKg, ShippedKg, RateKgH, Supply = 1, Spin;
    public string Status = "";
    /// <summary>A canister: 4 kg of thorium (and the uranium that comes with it, ~1.1 kg) cast into ~25 kg of fuel salt in a 90 kg canister.</summary>
    public const double CanThKg = 4.0, CanUKg = 1.1;
    public int Cast;

    public double DemandW(Site s) => s.Complete ? (RateKgH > 1 || AnySlag(s) ? PowerW : 0.08e6) : 0;

    private static IEnumerable<(Site site, RefineryT2 r)> Sources(Site s)
    {
        foreach (Site o in Sites)
            if (o.Bp.Id == "refinery_t2" && o.Body == s.Body && (o.Origin - s.Origin).Length() < ReachM && MiningWorld.T2Of(o) is RefineryT2 r) yield return (o, r);
    }

    private static bool AnySlag(Site s) => Sources(s).Any(x => x.r.PitKg > 10);

    public void Step(Site s, double dt)
    {
        RateKgH = 0;
        if (!s.Complete) { Status = "being built"; return; }
        if (Supply < 0.3) { Status = "NO POWER: needs 1.6 MW (the fluorine cell and the mill)"; return; }
        var src = Sources(s).Where(x => x.r.PitKg > 10).ToList();
        if (src.Count == 0) { Status = Sources(s).Any() ? "IDLE: no slag in the refinery T2's pit yet" : "IDLE: no refinery T2 within 3 km (it works its slag)"; return; }
        double want = SlagKgH * Supply * dt / 3600, got = 0;
        foreach (var (_, r) in src)
        {
            double k = Math.Min(r.PitKg, want - got);
            r.PitKg -= k; got += k;
            if (got >= want) break;
        }
        SlagDoneKg += got;
        ThKg += got * ThPpmSlag * 1e-6 * Recovery;
        UKg += got * UPpmSlag * 1e-6 * Recovery;
        RateKgH = got / Math.Max(1e-9, dt) * 3600;
        Spin += dt * 0.35 * Math.PI * 2 * Math.Min(1, RateKgH / SlagKgH);
        // a canister cast once there is enough thorium for one, set down in the yard (the Optimus carry them to the reactors)
        if (s.Slots.Count == 0) MiningWorld.MakeSlotsFor(s);
        if (ThKg >= CanThKg && s.Slots.FirstOrDefault(x => x.Item == Item.None && x.Count == 0 && x.Incoming == 0) is Slot free)
        {
            ThKg -= CanThKg;
            double u = Math.Min(UKg, CanUKg);
            UKg -= u;
            free.Item = Item.FuelCanister; free.Count = 1;
            Cast++;
            ShippedKg += CanThKg + u;
            KittenJeb.Util.Log.Info($"Nuclear: {s.Name} cast fuel salt canister {Cast} ({CanThKg:0} kg Th, {u:0.0} kg U)");
        }
        int ready = s.Slots.Count(x => x.Item == Item.FuelCanister && x.Count > 0);
        Status = ready >= s.Slots.Count ? $"YARD FULL: {ready} canisters wait for the Optimus (a reactor needing fuel takes them)"
               : $"WORKING: {RateKgH / 1000:0.0} t/h of slag - next canister {ThKg / CanThKg * 100:0} % ({ThKg * 1000:0} g of {CanThKg * 1000:0} g thorium), {ready} in the yard";
    }
}

/// <summary>The registry of the T4 plants, their step, save and load (MiningWorld calls these).</summary>
internal static class Nuclear
{
    public static readonly Dictionary<int, Reactor> Reactors = new();
    public static readonly Dictionary<int, FuelPlant> FuelPlants = new();

    public static Reactor? Of(Site s) => s.Bp.Id == "nuke_t4" ? (Reactors.TryGetValue(s.Id, out Reactor? r) ? r : Reactors[s.Id] = new Reactor { SiteId = s.Id }) : null;
    public static FuelPlant? FuelOf(Site s) => s.Bp.Id == "fuel_plant" ? (FuelPlants.TryGetValue(s.Id, out FuelPlant? f) ? f : FuelPlants[s.Id] = new FuelPlant { SiteId = s.Id }) : null;

    /// <summary>The reactor's electricity can reach the grid once its switchyard is up (the radiators can come later: they set how much).</summary>
    public static bool Online(Site s) => MiningWorld.StageBuilt(s, "Switchyard");

    /// <summary>The module is on its cradle (its delivery element done, or its stage passed: also a debug instant build).</summary>
    public static bool ModuleIn(Site s)
    {
        int si = s.StageIndex(x => x.Name == "Reactor module");
        if (si < 0 || s.Stage < si) return false;
        if (s.Stage > si) return true;
        var els = s.Bp.Stages[si].Elements;
        for (int i = 0; i < els.Count; i++) if (els[i].Delivery) return s.Elements[si][i].Done;
        return false;
    }

    public static double GenW(Site s) => Of(s) is Reactor r && Online(s) ? Math.Max(0, r.NetW) : 0;

    public static double DemandW(Site s)
    {
        if (Of(s) is Reactor r) return r.Delivered && Online(s) ? Math.Max(0, -r.NetW) : 0;
        if (FuelOf(s) is FuelPlant f) return f.DemandW(s);
        return 0;
    }

    public static void SetSupply(Site s, double ratio)
    {
        if (Of(s) is Reactor r) r.Supply = r.NetW >= 0 && r.GrossW > 0 ? 1 : ratio;
        if (FuelOf(s) is FuelPlant f) f.Supply = ratio;
    }

    /// <summary>The whole clock (the reactor is cheap to step and must see every second of it: its fuel, its xenon, its salt cooling).</summary>
    public static void Update(double clock, double now)
    {
        foreach (Site s in Sites)
        {
            if (Of(s) is Reactor r) { try { r.Step(s, clock, now); } catch (Exception ex) { Log.Debug($"reactor: {ex.Message}"); } }
            else if (FuelOf(s) is FuelPlant f) f.Step(s, clock);
        }
    }

    /// <summary>The module set down from the cargo onto a waiting T4 site (BUILD > POWER > the reactor module).</summary>
    public static string Deliver()
    {
        Site? s = Sites.FirstOrDefault(x => x.Bp.Id == "nuke_t4" && !x.Complete && x.Current?.Elements.Any(e => e.Delivery) == true);
        if (s == null)
        {
            var t4 = Sites.Where(x => x.Bp.Id == "nuke_t4").ToList();
            if (t4.Count == 0) return "place a T4 power unit first (BUILD > POWER), the module is set down on its cradle";
            // a site whose module stage is behind it (or built in one go with instant) already has its module
            if (t4.All(x => x.Complete || x.Bp.Stages.FindIndex(st => st.Elements.Any(e => e.Delivery)) < x.Stage))
                return "every T4 power unit already has its reactor module (open its CONTROL ROOM and press START)";
            return "the T4 site is not ready for its module yet (finish the cradle first)";
        }
        int idx = s.Current!.Elements.FindIndex(e => e.Delivery);
        if (Of(s) is Reactor r) { r.Delivered = true; r.Phase = Reactor.Ph.Cold; r.SaltC = -20; }
        BaseWorld.Finish(s, s.Stage, idx);
        Log.Info($"Nuclear: the reactor module set down on {s.Name}'s cradle");
        return $"the reactor module is down on {s.Name}'s cradle: the Optimus open its doors and connect it";
    }

    public sealed class SavedNuke { public int Site { get; set; } public int Kind { get; set; } public double[] V { get; set; } = Array.Empty<double>(); }

    public static List<SavedNuke> Save()
    {
        var l = new List<SavedNuke>();
        foreach (Reactor r in Reactors.Values) l.Add(new SavedNuke { Site = r.SiteId, Kind = 0, V = r.SaveV() });
        foreach (FuelPlant f in FuelPlants.Values) l.Add(new SavedNuke { Site = f.SiteId, Kind = 1, V = new[] { f.ThKg, f.UKg, f.SlagDoneKg, f.ShippedKg } });
        return l;
    }

    public static void Load(List<SavedNuke>? l)
    {
        Reactors.Clear(); FuelPlants.Clear();
        if (l == null) return;
        foreach (SavedNuke n in l)
        {
            if (n.Kind == 0) { var r = new Reactor { SiteId = n.Site }; r.LoadV(n.V); Reactors[n.Site] = r; }
            else if (n.V.Length >= 4) FuelPlants[n.Site] = new FuelPlant { SiteId = n.Site, ThKg = n.V[0], UKg = n.V[1], SlagDoneKg = n.V[2], ShippedKg = n.V[3] };
        }
    }
}
