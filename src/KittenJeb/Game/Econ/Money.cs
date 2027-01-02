using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Econ;

/// <summary>
/// The company's money (user 12-25, docs/PLAN_STARFACTORY.md A): dollars per saved game. Out: ships, boosters, satellites, propellant, what a cargo ship
/// carries. In: every Starlink V3 in service pays by the day, NASA's contracts (Contracts), results sent home (Findings). Hardware caught by the tower goes
/// back to the hangar and flies again for the price of its propellant. Off (a switch in COMPANY): everything is free, nothing is counted.
/// </summary>
internal static class Money
{
    public const double M = 1e6, Day = 86400;
    public const double StartUsd = 1000 * M, SatPerDay = 0.1 * M;
    public const double LoanUsd = 300 * M, LoanOwed = 330 * M;

    public sealed class Line { public double T { get; set; } public string What { get; set; } = ""; public double Usd { get; set; } }

    /// <summary>What a saved game keeps. A game from before 12-25 has none: it starts with the first budget.</summary>
    public sealed class Saved
    {
        public bool Off { get; set; }
        public double Usd { get; set; } = StartUsd;
        public double Loan { get; set; }
        public double Earned { get; set; }
        public double Spent { get; set; }
        /// <summary>Only in games of 12-25 before the names: turned into crafts when read.</summary>
        public int Boosters { get; set; }
        public int Ships { get; set; }
        public List<Craft> Crafts { get; set; } = new();
        public int NextBooster { get; set; } = 32;
        public int Launches { get; set; }
        public int BoostersCaught { get; set; }
        public int ShipsCaught { get; set; }
        public int Rep { get; set; }
        public int Modules { get; set; }
        public List<Line> Book { get; set; } = new();
        public Dictionary<string, double> Results { get; set; } = new();
        public Dictionary<string, double> Tests { get; set; } = new();
        public int ResultsSent { get; set; }
        public int TestsRun { get; set; }
        public Dictionary<string, Cargo.Load> Loads { get; set; } = new();
        public Cargo.Load? Plan { get; set; }
        public List<Contract> Contracts { get; set; } = new();
        public List<string> Programme { get; set; } = new();
        public int NextContract { get; set; } = 1;
        public double BoardAt { get; set; }
        /// <summary>The transporters, the stands and what stands on them (Ground/GroundOps).</summary>
        public GroundCrew.GroundSaved? Ground { get; set; }
        /// <summary>What is being built in the Starfactory (Plant/PlantOps).</summary>
        public Starfactory.PlantWorks? Works { get; set; }
        /// <summary>The rideshare missions: the next number, when the next offer comes, the satellites that are out.</summary>
        public Rideshare.RideBook.Saved? Rides { get; set; }
        /// <summary>The big satellites: how many of each have been given out, those that are out.</summary>
        public BigSats.BigBook.Saved? Big { get; set; }
        public double RideAt { get; set; }
    }

    public static Saved S = new();
    public static bool On => !S.Off;

    public static void Reset() { S = new Saved(); _last = double.NaN; Sats = 0; _scan = null; Contracts.Forget(); Fleet.Forget(); }

    private static object? _system;
    private static bool _loaded;           // a save was read since the last system: a load may swap the system frames or minutes later
    private static double Wall => Environment.TickCount64 / 1000.0;

    /// <summary>A game being loaded (StarAntSave): the old one's money goes; then what the file holds.</summary>
    public static void BeginLoad() { Reset(); _loaded = true; }
    public static void Load(Saved? s)
    {
        Reset();
        _loaded = true;
        if (s == null) return;
        S = s;
        S.Contracts.RemoveAll(c => c == null || !Contracts.Known(c));
        if (S.Big is { } big) BigSats.BigBook.Mend(big);
        if (S.Rides is { } rides) { rides.Flown ??= new(); rides.Flown.RemoveAll(f => f == null || f.Sats == null || f.N < 1); foreach (var f in rides.Flown) f.Sats.RemoveAll(q => q == null || q.Length < 12 || q.Any(x => !double.IsFinite(x))); }
        if (!double.IsFinite(S.Usd)) S.Usd = StartUsd;
        S.Crafts.RemoveAll(c => c == null || c.Name.Length == 0);
        foreach (Craft c in S.Crafts) { c.Flaws ??= new(); c.Flaws.RemoveAll(f => f == null || f.At < 0); }
        Fleet.FromCounts();
    }

    // ------------------------------------------------------------------ the account
    public static bool CanPay(double usd) => !On || S.Usd >= usd - 0.5;

    public static bool Pay(double usd, string what)
    {
        if (!On || usd <= 0) return true;
        if (!CanPay(usd)) return false;
        S.Usd -= usd; S.Spent += usd;
        Note(what, -usd);
        return true;
    }

    /// <summary>Money in. Half of what comes in pays the loan back, while there is one.</summary>
    public static void Gain(double usd, string what, bool income = true)
    {
        if (!On || !(usd > 0) || !double.IsFinite(usd)) return;
        S.Usd += usd;
        if (income) S.Earned += usd; else S.Spent = Math.Max(0, S.Spent - usd);
        Note(what, usd);
        if (!income || S.Loan <= 0) return;
        double back = Math.Min(S.Loan, usd / 2);
        S.Usd -= back; S.Loan -= back;
        Note("Loan paid back", -back);
        if (S.Loan < 1) { S.Loan = 0; Say("The loan is paid back."); }
    }

    /// <summary>What a failed contract takes back: never leaves the account below zero.</summary>
    public static void Fine(double usd, string what)
    {
        usd = Math.Min(usd, S.Usd);
        if (On && usd > 0) { S.Usd -= usd; S.Spent += usd; Note(what, -usd); }
    }

    public static bool TakeLoan()
    {
        if (!On || S.Loan > 0) return false;
        S.Loan = LoanOwed; S.Usd += LoanUsd;
        Note("Bank loan", LoanUsd);
        Log.Info("money: loan taken");
        return true;
    }

    private static void Note(string what, double usd)
    {
        double now = Now;
        // the same thing within a day is one line (the satellites pay all the time)
        for (int i = S.Book.Count - 1; i >= 0 && i >= S.Book.Count - 6; i--)
        {
            Line l = S.Book[i];
            if (l.What == what && (what is Rent or "Loan paid back") && Math.Floor(l.T / Day) == Math.Floor(now / Day)) { l.Usd += usd; return; }
        }
        S.Book.Add(new Line { T = now, What = what, Usd = usd });
        if (S.Book.Count > 80) S.Book.RemoveAt(0);
        if (Math.Abs(usd) >= 1000 && what != Rent) Log.Info(FormattableString.Invariant($"money: {what} {usd / M:+0.###;-0.###} M$, balance {S.Usd / M:0.0} M$"));
    }

    public const string Rent = "Starlink connection";
    public static double Now => KsaBridge.Now;

    /// <summary>The balance at this very moment: what the satellites have earned since the last count is in it.</summary>
    public static double Live => S.Usd + (On && !double.IsNaN(_last) ? PerDay * Math.Clamp(Now - _last, 0, 2) / Day * (S.Loan > 0 ? 0.5 : 1) : 0);

    /// <summary>To the last dollar: "$ 1,107,312,450".</summary>
    public static string Exact(double usd) => (usd < 0 ? "-$ " : "$ ") + Math.Floor(Math.Abs(usd)).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"$ 1,234.5 M", "$ 850 k".</summary>
    public static string Str(double usd)
    {
        double a = Math.Abs(usd);
        string s = a >= 1e10 ? FormattableString.Invariant($"{a / 1e9:#,0.0} B") : a >= 0.9995e6 ? FormattableString.Invariant($"{a / 1e6:#,0.#} M") : a >= 1000 ? FormattableString.Invariant($"{a / 1000:0} k") : FormattableString.Invariant($"{a:0}");
        return (usd < 0 ? "-$ " : "$ ") + s;
    }

    /// <summary>What only repeats the order just given: it is seen moving, so it is not said on the screen, only written down.</summary>
    public static void Note(string s) => Log.Info("company: " + s);

    public static void Say(string s, bool good = true)
    {
        Log.Info("company: " + s);
        try { if (good) Notices.Say(s); else TimedAlert.CreateWarning(s, 7); } catch { }
    }

    // ------------------------------------------------------------------ the satellites
    /// <summary>Starlink V3 in service now (open, on a shell, not coming down): 1 PB of connection each.</summary>
    public static int Sats;
    /// <summary>In service per shell name.</summary>
    public static readonly Dictionary<string, int> OnShell = new();
    public static double PerDay => On ? Sats * SatPerDay : 0;
    private static Constellation.GroupScan? _scan;
    private static double _last = double.NaN, _scanAt;

    private static void Count()
    {
        if (_scan == null) { if (Wall < _scanAt) return; _scan = new Constellation.GroupScan(); }
        if (!Constellation.Step(_scan, 0.3)) return;
        int n = 0;
        OnShell.Clear();
        foreach (var (g, list) in _scan.G)
        {
            if (ConstellationControl.ModeOf(g) == ConstellationControl.Mode.Deorbit) continue;
            foreach (var s in list)
            {
                if (s.State != Constellation.State.InService || ConstellationControl.Deorbiting(s.Id)) continue;
                n++;
                if (s.On is { } sh) OnShell[sh.Name] = OnShell.GetValueOrDefault(sh.Name) + 1;
            }
        }
        Sats = n;
        _scan = null;
        _scanAt = Wall + 5;
    }

    /// <summary>Main thread, once a frame.</summary>
    public static void Tick()
    {
        object? sys = Universe.CurrentSystem;
        if (sys == null) return;
        InSystem(sys);
        Count();
        Accrue(Now);
        try { Fleet.Tick(Wall, MissionMenu.Busy); } catch (Exception ex) { Log.Debug($"fleet: {ex.Message}"); }
        try { WearBook.Tick(Wall); } catch (Exception ex) { Log.Debug($"wear: {ex.Message}"); }
        Contracts.Tick();
    }

    /// <summary>Another system: its own money came with its save; without one (somebody else's game) it starts from the first budget.</summary>
    internal static void InSystem(object sys)
    {
        if (ReferenceEquals(_system, sys)) return;
        if (_system != null && !_loaded) Reset();
        _loaded = false;
        _system = sys;
    }

    /// <summary>The connection sold since the last frame, by the game's clock (any warp).</summary>
    internal static void Accrue(double now)
    {
        if (double.IsNaN(_last) || now < _last) { _last = now; return; }
        double dt = now - _last;
        if (dt < 1) return;
        _last = now;
        if (Sats > 0) Gain(PerDay * dt / Day, Rent);
    }
}
