using System;
using System.Linq;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;
using StarMap.API;

namespace KittenJeb;

/// <summary>StarMap entry point. StarMap instantiates this class and calls the attributed methods.</summary>
[StarMapMod]
public sealed class Mod
{
    public const string TestedGameVersion = "v2026.9.22.5482";

    /// <summary>Before KSA's Program is built: things sized in its constructor (the bindless texture table).</summary>
    [StarMapBeforeMain]
    public void OnBeforeMain()
    {
        KittenJeb.Game.BindlessPool.Apply();
        // the window mode is applied in Program's constructor too (before OnAllModsLoaded)
        KittenJeb.Game.BorderlessWorkArea.Apply(new HarmonyLib.Harmony("KittenJeb.BorderlessWorkArea"));
    }

    [StarMapAllModsLoaded]
    public void OnAllModsLoaded()
    {
        try
        {
            Config.Load();
            string version = VersionInfo.Current.VersionString;
            Log.Info($"KittenJeb {typeof(Mod).Assembly.GetName().Version} loading on KSA {version}");
            if (version != TestedGameVersion)
            {
                Log.Warn($"built and tested against KSA {TestedGameVersion}; this is {version}. Hooks are validated at start-up.");
            }
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "AdvancedFlightComputer"))
            {
                Log.Warn("AdvancedFlightComputer is also loaded: don't let both autopilots fly the same vehicle at once.");
            }
            Patches.Apply();
            HookNoHud();
            ApplyLegStrength();
            Log.Info("KittenJeb ready");
        }
        catch (Exception ex)
        {
            Log.Error("start-up failed", ex);
        }
    }

    private static bool _legsApplied;

    /// <summary>Applies (or reverts) the landing-leg reinforcement. Retried until the part templates exist.</summary>
    public static void ApplyLegStrength()
    {
        int n = LandingLegs.SetStrength(Config.Current.ReinforceLegs ? Config.Current.LegStrengthMPa * 1e6 : double.NaN);
        if (n > 0)
        {
            int sp = LandingLegs.StrengthenPackSubparts();
            Log.Info($"Starship / tower pack subparts: {sp} template(s) set to 1 GPa crash tolerance");
            _legsApplied = true;
            Log.Info(Config.Current.ReinforceLegs
                ? $"landing legs reinforced: {n} part template(s) at {Config.Current.LegStrengthMPa:0} MPa"
                : $"landing legs restored to stock strength ({n} template(s))");
        }
    }

    private static bool _selfTestDone;

    /// <summary>
    /// Development check: with a file named "selftest" next to the DLL, build every part template once (what the
    /// editor does for its part list) so malformed part data shows in the log instead of crashing the VAB.
    /// </summary>
    private static void RunSelfTest()
    {
        _selfTestDone = true;
        string dir = System.IO.Path.GetDirectoryName(typeof(Mod).Assembly.Location) ?? ".";
        if (System.IO.File.Exists(System.IO.Path.Combine(dir, "tweakscaletest")))
        {
            try { PartScale.SelfTest(); } catch (Exception ex) { Log.Error("PartScale self-test crashed", ex); }
        }
        if (!System.IO.File.Exists(System.IO.Path.Combine(dir, "selftest"))) return;
        Log.Info("SELFTEST: constructing every part template");
        try
        {
            PartArchetypes.WarnOnMalformedParts();
        }
        catch (Exception ex)
        {
            Log.Error("SELFTEST crashed", ex);
        }
        Log.Info("SELFTEST done");
    }

    private static HarmonyLib.Harmony? _hudHarmony;

    /// <summary>
    /// F2 (KSA's "hide the interface") stops the UI pass StarMap calls us from (Program.OnDrawUiViewports), so our
    /// window, staging separation and Trajectories stopped with it. Program.DrawFps runs every frame whatever F2 says:
    /// with the HUD hidden we run from there instead (the autopilot itself is a physics hook, never affected).
    /// </summary>
    private static void HookNoHud()
    {
        try
        {
            _hudHarmony = new HarmonyLib.Harmony("com.kittenjeb.nohud");
            _hudHarmony.Patch(HarmonyLib.AccessTools.Method(typeof(Program), "DrawFps"),
                postfix: new HarmonyLib.HarmonyMethod(typeof(Mod), nameof(DrawFpsPostfix)));
        }
        catch (Exception ex) { Log.Warn($"no-HUD hook failed: KittenJeb hides with F2 ({ex.Message})"); }
    }

    private static void DrawFpsPostfix()
    {
        if (Program.DrawUI || !(Config.Current.ShowWithoutHud || Game.Film.On)) return;
        Frame();
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt) => Frame();

    private static void Frame()
    {
        try
        {
            if (!_legsApplied) ApplyLegStrength();
            GlassShader.Apply();
            try { WindowFocus.Update(); HlsCrew.Update(); } catch (Exception ex) { Log.Debug($"hls crew: {ex.Message}"); }
            try { using (Perf.T("f.hls")) { HlsDecks.FrameUpdate(); HlsHelmet.Update(); HlsInteract.Update(); HlsScreens.Update(); } using (Perf.T("f.ant")) { StarAnt.DrawDisplays(); CargoLift.FrameUpdate(); } using (Perf.T("f.crates")) OptimusCrate.FrameUpdate(); using (Perf.T("f.optimus")) Optimus.FrameUpdate(); Game.Base.BaseWorld.FrameUpdate(); using (Perf.T("f.cratescreens")) CrateScreens.Update(); using (Perf.T("f.rts")) StarAntRts.Update(); } catch (Exception ex) { Log.Debug($"hls interact: {ex.Message}"); }
            try { using (Perf.T("f.science")) { Game.Sci.SciWorld.FrameUpdate(); Game.Sci.SciScreens.Update(); Game.Sci.SciInteract.Update(); } } catch (Exception ex) { Log.Debug($"science: {ex.Message}"); }
            if (!_selfTestDone && _legsApplied) RunSelfTest();
            Separation.Update();
            try { Starlink.Update(); } catch (Exception ex) { Log.Debug($"starlink: {ex.Message}"); }
            try { ConstellationControl.Update(); } catch (Exception ex) { Log.Debug($"constellation: {ex.Message}"); }
            try { ConstellationPlanner.Update(); } catch (Exception ex) { Log.Debug($"planner: {ex.Message}"); }
            try { VirtualConstellation.Update(); } catch (Exception ex) { Log.Debug($"virtual constellation: {ex.Message}"); }
            try { SatelliteControl.Update(); } catch (Exception ex) { Log.Debug($"satellites: {ex.Message}"); }
            try { MassReport.Update(); } catch (Exception ex) { Log.Debug($"mass report: {ex.Message}"); }
            try { Vent.Update(); } catch (Exception ex) { Log.Debug($"vent: {ex.Message}"); }
            try { PropTransfer.Update(); } catch (Exception ex) { Log.Debug($"transfer: {ex.Message}"); }
            try { RendezvousMission.Update(); } catch (Exception ex) { Log.Debug($"rendezvous: {ex.Message}"); }
            try { RendezvousLaunch.Update(); } catch (Exception ex) { Log.Debug($"rendezvous launch: {ex.Message}"); }
            UI.SitePicker.Update();
            Game.LegTest.Update();
            Game.HlsTrip.Update();
            Game.HlsWarpDiag.Update();
            Game.HlsPark.Update();
            Game.Film.Update();
            Game.Trailer.Update();
            if (Program.IsEditorOpen) return;
            // the Starlink lasers are part of the picture: drawn while filming too
            try { LaserTerminals.Update(); } catch (Exception ex) { Log.Debug($"laser terminals: {ex.Message}"); }
            try { LifeSupplyFix.Update(); } catch (Exception ex) { Log.Debug($"life supplies: {ex.Message}"); }
            try { VirtualComms.DrawLasers(); } catch (Exception ex) { Log.Debug($"lasers: {ex.Message}"); }
            if (Game.Film.On || Game.Trailer.On) return;   // filming: nothing of ours on the picture (windows, trajectory lines)
            try { Trajectories.Update(); } catch (Exception ex) { Log.Debug($"trajectories: {ex.Message}"); }
            UI.MainWindow.Draw();
            UI.TrajectoriesWindow.Draw();
        }
        catch (Exception ex)
        {
            Log.Error("UI failed", ex);
        }
    }

    [StarMapUnload]
    public void OnUnload()
    {
        try
        {
            Autopilots.ReleaseAll("mod unloading");
            Patches.Remove();
            _hudHarmony?.UnpatchAll("com.kittenjeb.nohud");
            Config.Save();
            Log.Info("KittenJeb unloaded");
        }
        catch (Exception ex)
        {
            Log.Error("unload failed", ex);
        }
        Log.Shutdown();
    }
}
