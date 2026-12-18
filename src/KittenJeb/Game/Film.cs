using System;
using KittenJeb.Core.Guidance;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// LegTest film=1: the HLS landing from lunar orbit flown for a video (user 10-29: "you fly it, the warps and the
/// cameras are yours, F2 and no logs; I record with OBS"). The HUD is hidden, our windows are not drawn, the time warp
/// is set by the flight's stage, and the stage is published as a cue in the AppDomain slot "Kitten.FilmCue" for
/// KittenToolCam's shot list (no reference between the two mods): orbit, turn, brake, descent, landingburn, terminal,
/// landed, done. At "done" the HUD comes back and the pilot has the vehicle (the kittens are the user's).
/// </summary>
internal static class Film
{
    private const string CueKey = "Kitten.FilmCue";

    public static bool On { get; private set; }

    /// <summary>Real seconds at x1 in orbit before the warp to the burn (the orbit shots).</summary>
    public static double OrbitSeconds = 110;
    /// <summary>Real seconds the landed shots run before the HUD comes back.</summary>
    public static double LandedSeconds = 80;

    private static double _armedAt = double.NaN, _landedAt = double.NaN;
    private static string _cue = "";
    private static int _warpStage = -1;

    private static double Wall => Environment.TickCount64 / 1000.0;

    public static void Arm()
    {
        On = true;
        _armedAt = Wall;
        Cue("orbit");
        Log.Info($"FILM: armed, {OrbitSeconds:0} s of orbit at x1, {LandedSeconds:0} s after the landing");
    }

    public static void Update()
    {
        if (!On) return;
        try
        {
            Vehicle? v = Program.ControlledVehicle;
            if (v == null) return;
            if (Wall - _armedAt > 3) Hud(false);
            if (!Autopilots.TryGet(v, out var ap) || ap == null) return;
            LandingModule land = ap.Landing;
            LandingPhase? phase = land.Guidance?.Phase;
            double burnIn = land.HlsBrakeIn;
            string cue = land.HlsBrakeState switch
            {
                0 or 1 when !(burnIn < 75) => "orbit",
                0 or 1 => "turn",
                2 => "brake",
                _ => phase switch
                {
                    LandingPhase.LandingBurn => "landingburn",
                    LandingPhase.Terminal or LandingPhase.Hover => "terminal",
                    LandingPhase.Touchdown or LandingPhase.Landed => "landed",
                    _ => "descent",
                },
            };
            if (_cue == "landed" && cue != "landed") cue = "landed";   // a hop after the contact stays on the landed shots
            if (cue == "landed" && double.IsNaN(_landedAt)) _landedAt = Wall;
            if (!double.IsNaN(_landedAt) && Wall - _landedAt > LandedSeconds)
            {
                Cue("done");
                Hud(true);
                On = false;
                Log.Info("FILM: done - the HUD is back, the vehicle is the pilot's");
                return;
            }
            Cue(cue);
            Warp(cue, burnIn);
        }
        catch (Exception ex)
        {
            Log.Debug($"film: {ex.Message}");
        }
    }

    /// <summary>x1 for the orbit shots, x50 on to ~7 min before the burn, x10 through the turn to retrograde, x1 from 80 s
    /// before the burn to the end (each stage set once: the landing's own warp limit is not fought).</summary>
    private static void Warp(string cue, double burnIn)
    {
        int stage = cue != "orbit" && cue != "turn" ? 3
            : Wall - _armedAt < OrbitSeconds ? 0
            : !(burnIn < 420) ? 1
            : burnIn > 80 ? 2 : 3;
        if (stage == _warpStage) return;
        _warpStage = stage;
        double want = stage switch { 1 => 50, 2 => 10, _ => 1 };
        if (Universe.IsAutoWarpActive) Universe.AutoWarpStop(true);
        Universe.SetNearestSimulationSpeed(want);
        Log.Info(FormattableString.Invariant($"FILM: warp x{Universe.SimulationSpeed:0} ({cue}, burn in {burnIn:0} s)"));
    }

    private static void Cue(string cue)
    {
        if (cue == _cue) return;
        _cue = cue;
        AppDomain.CurrentDomain.SetData(CueKey, cue);
        Log.Info($"FILM: cue {cue}");
    }

    /// <summary>KSA's F2 (Program.DrawUI), set only when it differs (the user can still press F2).</summary>
    private static bool _hudSet, _hudHidden;
    internal static void Hud(bool show)
    {
        if (!show && _hudSet && _hudHidden) return;
        _hudSet = true;
        _hudHidden = !show;
        try
        {
            var f = HarmonyLib.AccessTools.Field(typeof(Program), "DrawUI");
            if (f != null) { if ((bool)f.GetValue(null)! != show) f.SetValue(null, show); return; }
            var p = HarmonyLib.AccessTools.Property(typeof(Program), "DrawUI");
            if (p?.CanWrite == true && (bool)p.GetValue(null)! != show) p.SetValue(null, show);
        }
        catch (Exception ex) { Log.Debug($"film hud: {ex.Message}"); }
    }
}
