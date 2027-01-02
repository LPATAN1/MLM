using System;
using System.Linq;
using Brutal.ImGuiApi;
using KittenJeb.Core.Crafts;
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
    public const string TestedGameVersion = "v" + GameBuild.NeededText;

    private static bool? _oldGame;
    /// <summary>The game is older than MLM needs: half our hooks would not go in. Nothing of ours runs, only a window that says so (installed by hand; Borea refuses it).</summary>
    public static bool OldGame
    {
        get
        {
            if (_oldGame is { } known) return known;
            bool old = false;
            try { old = GameBuild.TooOld(VersionInfo.Current.VersionString); } catch (Exception ex) { Log.Warn($"game version not read: {ex.Message}"); }
            _oldGame = old;
            return old;
        }
    }

    private static bool _oldSeen;
    private static void OldGameWindow()
    {
        if (_oldSeen) return;
        ImGui.SetNextWindowSize(new Brutal.Numerics.float2(560, 0));
        bool open = true;
        if (ImGui.Begin("MLM needs a newer version of the game###mlm_old_game", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            ImGui.TextWrapped($"This version of MLM only works with Kitten Space Agency {GameBuild.NeededText} or newer. You are playing {VersionInfo.Current.VersionString}.");
            ImGui.Spacing();
            ImGui.TextWrapped("Update the game, or go back to MLM 1.0.2. The MLM flight computer is off until then. Do not save over a game that has a colony.");
            ImGui.Spacing();
            if (ImGui.Button("OK")) open = false;
        }
        ImGui.End();
        if (!open) _oldSeen = true;
    }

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
            if (OldGame)
            {
                Log.Error($"MLM needs KSA {GameBuild.NeededText} or newer: this is {version}. Nothing of KittenJeb is started.");
                return;
            }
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
        if (Program.DrawUI) return;
        Frame();   // always: the logic must run under F2 (separation, trajectories...); UI.Gui.Hidden keeps the windows away
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt)
    {
        if (!OldGame) { Frame(); return; }
        try { OldGameWindow(); } catch (Exception ex) { _oldSeen = true; Log.Error("old game window", ex); }
    }

    private static void Frame()
    {
        try
        {
            if (!_legsApplied) ApplyLegStrength();
            if (!Ksa5707Fixes.PadsLastDone) Ksa5707Fixes.PadsLast();   // the templates were not loaded yet at start-up
            GlassShader.Apply();
            Game.Starfactory.PlantShader.Apply();
            try { WindowFocus.Update(); HlsCrew.Update(); } catch (Exception ex) { Log.Debug($"hls crew: {ex.Message}"); }
            try { using (Perf.T("f.hls")) { HlsDecks.FrameUpdate(); CabinAir.Update(); HlsHelmet.Update(); HlsInteract.Update(); HlsScreens.Update(); } using (Perf.T("f.ant")) { StarAnt.DrawDisplays(); CargoLift.FrameUpdate(); } using (Perf.T("f.rover")) Game.Rover.RoverOps.FrameUpdate(); using (Perf.T("f.crates")) OptimusCrate.FrameUpdate(); using (Perf.T("f.optimus")) Optimus.FrameUpdate(); Game.Base.BaseWorld.FrameUpdate(); using (Perf.T("f.cratescreens")) CrateScreens.Update(); using (Perf.T("f.rts")) StarAntRts.Update(); } catch (Exception ex) { Log.Debug($"hls interact: {ex.Message}"); }
            try { using (Perf.T("f.science")) { Game.Sci.SciWorld.FrameUpdate(); Game.Sci.SciScreens.Update(); Game.Sci.SciInteract.Update(); } } catch (Exception ex) { Log.Debug($"science: {ex.Message}"); }
            if (!_selfTestDone && _legsApplied) RunSelfTest();
            OrderMemo.Apply(true);
            Separation.Update();
            try { using (Perf.T("u.starlink")) Starlink.Update(); } catch (Exception ex) { Log.Debug($"starlink: {ex.Message}"); }
            try { using (Perf.T("u.payload")) Game.Payload.PayloadDeploy.Update(); } catch (Exception ex) { Log.Debug($"payload: {ex.Message}"); }
            try { using (Perf.T("u.scopes")) Game.BigSats.ScopeOps.Update(); } catch (Exception ex) { Log.Debug($"telescopes: {ex.Message}"); }
            try { using (Perf.T("u.bigsats")) Game.BigSats.BigOps.Update(); } catch (Exception ex) { Log.Debug($"big satellites: {ex.Message}"); }
            try { using (Perf.T("u.ride")) Game.Rideshare.RideOps.Update(); } catch (Exception ex) { Log.Debug($"rideshare: {ex.Message}"); }
            try { using (Perf.T("u.constell")) ConstellationControl.Update(); } catch (Exception ex) { Log.Debug($"constellation: {ex.Message}"); }
            try { using (Perf.T("u.planner")) ConstellationPlanner.Update(); } catch (Exception ex) { Log.Debug($"planner: {ex.Message}"); }
            try { using (Perf.T("u.virtual")) VirtualConstellation.Update(); } catch (Exception ex) { Log.Debug($"virtual constellation: {ex.Message}"); }
            try { using (Perf.T("u.sats")) SatelliteControl.Update(); } catch (Exception ex) { Log.Debug($"satellites: {ex.Message}"); }
            try { MassReport.Update(); } catch (Exception ex) { Log.Debug($"mass report: {ex.Message}"); }
            try { Vent.Update(); } catch (Exception ex) { Log.Debug($"vent: {ex.Message}"); }
            try { using (Perf.T("u.transfer")) PropTransfer.Update(); } catch (Exception ex) { Log.Debug($"transfer: {ex.Message}"); }
            try { using (Perf.T("u.rdv")) RendezvousMission.Update(); } catch (Exception ex) { Log.Debug($"rendezvous: {ex.Message}"); }
            try { using (Perf.T("u.rdvlaunch")) RendezvousLaunch.Update(); } catch (Exception ex) { Log.Debug($"rendezvous launch: {ex.Message}"); }
            UI.SitePicker.Update();
            Game.LegTest.Update();
            using (Perf.T("u.hlstrip")) Game.HlsTrip.Update();
            using (Perf.T("u.marstrip")) Game.MarsBase.MarsTrip.Update();
            Game.HlsWarpDiag.Update();
            using (Perf.T("u.hlspark")) Game.HlsPark.Update();
            Game.Film.Update();
            Game.Trailer.Update();
            if (Program.IsEditorOpen) { if (!UI.Gui.Hidden) Game.MissionMenu.DrawInEditor(); return; }
            // the Starlink lasers are part of the picture: drawn while filming too
            try { using (Perf.T("u.lasers")) LaserTerminals.Update(); } catch (Exception ex) { Log.Debug($"laser terminals: {ex.Message}"); }
            try { LifeSupplyFix.Update(); } catch (Exception ex) { Log.Debug($"life supplies: {ex.Message}"); }
            try { using (Perf.T("u.drawlasers")) VirtualComms.DrawLasers(); } catch (Exception ex) { Log.Debug($"lasers: {ex.Message}"); }
            if (Game.Film.On || Game.Trailer.On) return;   // filming: nothing of ours on the picture (windows, trajectory lines)
            try { using (Perf.T("u.traject")) Trajectories.Update(); } catch (Exception ex) { Log.Debug($"trajectories: {ex.Message}"); }
            if (UI.Gui.Hidden) { UI.Gui.SaveIfDirty(); return; }   // F2: no menus
            using (Perf.T("ui.main")) UI.MainWindow.Draw();
            using (Perf.T("ui.traject")) UI.TrajectoriesWindow.Draw();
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
