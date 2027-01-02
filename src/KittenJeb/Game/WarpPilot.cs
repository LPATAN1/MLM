using System;
using HarmonyLib;
using KittenJeb.Modules;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Time warp under an automatic phase, with the pilot's hand on it (user 11-04: "no puedo bajarlo ni subirlo a mi antojo"). The phases
/// used to set their warp every frame, over any key press. Now: press a warp key and it is yours, up or down, up to the phase's limit
/// (what still stops on time); the phase takes it back at its next event. It stays at x1 while our booster is still flying and for a
/// moment after: it went to the top just before the catch.
/// The pilot is the key press itself (InputEvents.SimSpeedBuffer): telling him from the mod's own warp commands by watching the speed
/// flipped back and forth every frame. Read round InputEvents.ApplyInputEvents: the first hook, on SimSpeedData.Apply, never fired once
/// (12-16: no line of it in any log - a method that small is compiled into its caller), so the automatic always won.
/// His speed is kept: a limit may hold it down for a while (a turn at x1) and it comes back to what he chose, not to x1 for good.
/// Pressing "faster" against the limit gives the warp back to the automatic.
/// And the number is what the game does: at x3000000000 with full physics running the clock moved far slower than the screen said
/// (user 11-04). A key-set warp the game cannot keep comes down to what it really reaches.
/// </summary>
internal static class WarpPilot
{
    private static bool _pilot;
    private static double _level = 1, _cap = double.PositiveInfinity, _want = 1, _applyAt = -1e9;   // his speed; the last Apply's limit and choice
    private static double _before;
    private static int _keys;
    private static double _boosterAt = -1e9;
    private const double BoosterTailS = 15;

    // the real rate
    private static double _rateWall, _rateGame, _keyedSpeed;
    private static int _slow;
    public static double RealRate { get; private set; } = 1;

    public static bool PilotHasIt => _pilot;

    public static void Hook(Harmony h)
    {
        var ap = AccessTools.Method(typeof(InputEvents), "ApplyInputEvents");
        if (ap == null) { Util.Log.Warn("warp: InputEvents.ApplyInputEvents not found - the automatic phases will not hear the warp keys"); return; }
        h.Patch(ap, prefix: new HarmonyMethod(typeof(WarpPilot), nameof(KeysBefore)), postfix: new HarmonyMethod(typeof(WarpPilot), nameof(KeysAfter)));
        var gauges = AccessTools.Method(typeof(Program), "UpdateGauges");
        if (gauges != null) h.Patch(gauges, postfix: new HarmonyMethod(typeof(WarpPilot), nameof(GaugesAfter)));
        else Util.Log.Warn("warp: Program.UpdateGauges not found - the warp gauge shows the speed asked, not the real one");
    }

    /// <summary>Program.UpdateGauges postfix: the warp gauge shows the speed the game really runs at (user 12-17: "marca un warp que no es"),
    /// not the one asked for: the game keeps the asked one and does what its computers allow.</summary>
    private static void GaugesAfter()
    {
        try
        {
            double asked = Universe.GetSimulationSpeed(), real = asked * Universe.GetAchivedSpeedFraction();
            if (asked > 1 && real < asked * 0.95) Program.GameSpeedRoller.SetTarget((long)(Math.Max(real, 1) * 10.0));
        }
        catch { }
    }

    private static void KeysBefore()
    {
        _keys = InputEvents.SimSpeedBuffer.Count;
        if (_keys > 0) _before = Universe.GetSimulationSpeed();
    }

    private static void KeysAfter()
    {
        if (_keys <= 0) return;
        _keys = 0;
        double now = Universe.GetSimulationSpeed();
        bool phase = Environment.TickCount64 / 1000.0 - _applyAt < 0.5;          // an automatic phase is holding the warp right now
        _keyedSpeed = now;
        _slow = 0;
        if (phase && now > _before && _before >= _cap - 0.01 && _want >= _cap - 0.01)
        {
            if (_pilot) Util.Log.Info($"warp: faster asked at the limit (x{_cap:0}): automatic again");
            _pilot = false;
            return;
        }
        if (!_pilot || Math.Abs(now - _level) > 0.5) Util.Log.Info($"warp: the pilot's now (x{_before:0} -> x{now:0})");
        _pilot = true;
        _level = now;
    }

    /// <summary>Once a frame: how fast the clock really runs; a key-set warp far over it comes down.</summary>
    public static void Tick()
    {
        double wall = Environment.TickCount64 / 1000.0, game = KsaBridge.Now;
        if (_rateWall <= 0) { _rateWall = wall; _rateGame = game; return; }
        double dt = wall - _rateWall;
        if (dt < 1) return;
        RealRate = Math.Max((game - _rateGame) / dt, 0);
        _rateWall = wall;
        _rateGame = game;
        double speed = Universe.GetSimulationSpeed();
        if (speed < 100 || _keyedSpeed <= 0 || Math.Abs(speed - _keyedSpeed) > 0.5 || speed < RealRate * 5) { _slow = 0; return; }
        if (++_slow < 3) return;
        _slow = 0;
        double q = Math.Max(Universe.GetNearestQuickSpeed(RealRate), 1);
        Util.Log.Info($"warp: x{speed:0} asked, the game runs at x{RealRate:0} (shown on the gauge, the asked speed kept)");
        try
        {
            var sb = new System.Text.StringBuilder();
            int n = 0;
            foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
                if (!v.IsDisposed && !v.Situation.IsOnRails() && ++n <= 8) sb.Append($" '{v.Id}' ({v.Situation})");
            Util.Log.Info($"warp: {n} vehicle(s) in full physics:{sb}; last full step: {HlsPark.LastFullReason}");
        }
        catch { }
        _keyedSpeed = -1;                                                         // said once per key press
    }

    /// <summary>The next event is here (or a new phase): the warp is the automatic's again.</summary>
    public static void Reset()
    {
        if (_pilot) Util.Log.Info("warp: back to automatic");
        _pilot = false;
    }

    /// <summary>Every frame: the automatic's choice and the most allowed.</summary>
    public static void Apply(double want, double cap)
    {
        // another flight's meeting warped through a countdown and fought the ascent (01-01-2027: x50 asked again every frame from T-10 on): while one of ours counts or climbs the warp is the pilot's and the ascent's alone
        if (Launching()) return;
        bool booster = BoosterFlying();
        if (booster) { want = Math.Min(want, 1); cap = Math.Min(cap, 1); }
        double speed = Universe.GetSimulationSpeed();
        if (speed <= 0) return;                        // paused: stays paused
        _cap = cap; _want = want; _applyAt = Environment.TickCount64 / 1000.0;
        // the pilot's speed, but never over a booster coming home: his x2 was put back every frame against the booster's x1 and
        // KSA said "Simulation real time" 1964 times in 90 s (12-17 23:50)
        if (_pilot) want = Math.Min(_level, cap);
        if (Math.Abs(speed - want) > (want < 2 ? 0.01 : 0.5)) Set(want);
    }

    /// <summary>A hard limit that is not the pilot's doing (the RCS firing, a burn).</summary>
    public static void Set(double x) => Universe.SetSimulationSpeed(x, false);

    /// <summary>One of ours is in its last seconds on the mount, or climbs.</summary>
    public static bool Launching()
    {
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o.IsDisposed || o is KittenEva || o.Parts == null) continue;
            if (PadLaunch.Running(o) || Autopilots.TryGet(o, out var ap) && ap is { DriverKind: DriverKind.Ascent }) return true;
        }
        return false;
    }

    /// <summary>A booster of ours on its way back, and BoosterTailS after it stops being one.</summary>
    public static bool BoosterFlying()
    {
        double wall = Environment.TickCount64 / 1000.0;
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o.IsDisposed || o is KittenEva || o.Parts == null) continue;
            if (Autopilots.TryGet(o, out var ap) && ap != null && ap.DriverKind == DriverKind.Landing && StarshipControl.IsBooster(o)) { _boosterAt = wall; break; }
        }
        return wall - _boosterAt < BoosterTailS;
    }
}
