using System;
using System.Reflection;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Harmony hooks into KSA. Each one is resolved by reflection and validated first, so a game update that
/// renames something disables that feature with a log line instead of crashing the game.
/// </summary>
internal static class Patches
{
    private static Harmony? _harmony;
    internal static Harmony? Instance => _harmony;

    public static bool TickHooked { get; private set; }
    public static bool RcsHooked { get; private set; }
    public static bool SplitHooked { get; private set; }
    public static bool MenuHooked { get; private set; }

    public static void Apply()
    {
        if (Mod.OldGame) return;
        _harmony = new Harmony("com.kittenjeb.flightcomputer");

        TickHooked = TryPatch("Vehicle.PrepareWorker", AccessTools.Method(typeof(Vehicle), "PrepareWorker", new[] { typeof(SimStep) }),
            prefix: nameof(PrepareWorkerPrefix), postfix: nameof(PrepareWorkerPostfix));

        RcsHooked = TryPatch("VehicleUpdateState.PrepareFromVehicle",
            AccessTools.Method(typeof(VehicleUpdateState), "PrepareFromVehicle", new[] { typeof(bool), typeof(ManualControlInputs) }),
            prefix: nameof(PrepareFromVehiclePrefix));

        TryPatch("Vehicle.Dispose", AccessTools.Method(typeof(Vehicle), "Dispose", new[] { typeof(bool) }),
            postfix: nameof(DisposePostfix));

        SplitHooked = TryPatch("Vehicle.Split", AccessTools.Method(typeof(Vehicle), "Split", new[]
            {
                typeof(Part.Connection), typeof(Part.Connection.IConnector), typeof(double), typeof(PoseChange).MakeByRefType(), typeof(string),
            }),
            prefix: nameof(SplitNamePrefix), postfix: nameof(SplitPostfix));

        // our own flight screen: KSA's gauges are not drawn meanwhile (Game/Hud/FlightHud.cs)
        TryPatch("PartModelRenderer.DepthData.AddCommandsCSM", AccessTools.Method(typeof(PartModelRenderer.DepthData), "AddCommandsCSM"), prefix: nameof(ShadowLayerPrefix), postfix: nameof(ShadowLayerPostfix));
        TryPatch("GaugeCanvas.OnDrawUi", AccessTools.Method(typeof(GaugeCanvas), "OnDrawUi"), prefix: nameof(GaugePrefix));
        TryPatch("GaugeCanvas.Render", AccessTools.Method(typeof(GaugeCanvas), "Render"), prefix: nameof(GaugePrefix));

        TryPatch("FlightComputer.UpdateActiveControlSystems",
            AccessTools.Method(typeof(FlightComputer), "UpdateActiveControlSystems"),
            postfix: nameof(UpdateActiveControlSystemsPostfix));

        JetPulses.Apply(_harmony);

        HlsRing.Apply(_harmony);
        HlsPark.Apply(_harmony);
        GroundCrew.GroundHold.Apply(_harmony);
        GroundCrew.StackSwap.Apply(_harmony);
        EngineModes.Apply(_harmony);
        GroundCrew.GroundCam.Apply(_harmony);
        StarAnt.Apply(_harmony);
        try { Rover.RoverCrew.Apply(_harmony); Rover.RoverCargo.Apply(_harmony); } catch (Exception ex) { Log.Error("rover: hooks failed", ex); }
        NoVehicleSiblings.Apply(_harmony);
        VirtualAnts.Apply(_harmony);
        StarAntRts.Apply(_harmony);
        NoAirSleep.Apply(_harmony);
        Ksa5707Fixes.Apply(_harmony);
        HlsRadiation.Apply(_harmony);
        GridFins.Apply(_harmony);
        Flaps.Apply(_harmony);
        KsaPanelAero.Apply(_harmony);   // after the flap / fin physics hooks: it reads their Hooked flags
        StructuralLimits.Apply(_harmony);
        RegenScrubber.Apply(_harmony);
        Base.Fridges.Apply(_harmony);
        CabinAir.Apply(_harmony);
        Suits.Apply(_harmony);
        BatteryEdit.Apply(_harmony);
        Sci.SciDraw.Apply(_harmony);
        try { SafeCreate.Apply(_harmony); } catch (Exception ex) { Log.Error("safe create hook failed", ex); }
        try { BigSats.ScopeOps.InstallHooks(_harmony); } catch (Exception ex) { Log.Error("telescope hooks failed", ex); }
        try { Rideshare.RideDraw.Apply(_harmony); Rideshare.RideOps.InstallHooks(_harmony); } catch (Exception ex) { Log.Error("rideshare hooks failed", ex); }
        HungSuits.Apply(_harmony);
        Sci.SciCollide.Apply(_harmony);
        Sci.SciPlace.Apply(_harmony);
        WindowFocus.Apply(_harmony);
        ViewportCloak.Apply(_harmony);
        VirtualComms.Apply(_harmony);
        Tower.Apply(_harmony);
        LightGroups.Apply(_harmony);
        PadFueling.Apply(_harmony);
        PropTransfer.Apply(_harmony);
        MixtureFix.Apply(_harmony);
        StarbasePad.Apply(_harmony);
        LegSuspension.Apply(_harmony);
        AeroCubes.Apply(_harmony);
        SatelliteControl.Apply(_harmony);
        HallPlume.Apply(_harmony);
        Vent.Apply(_harmony);
        PartScale.Apply(_harmony);
        GimbalActuator.Apply(_harmony);
        RadialCrossfeed.Apply(_harmony);
        SaveCompat.Apply(_harmony);
        ExitTrace.Apply(_harmony);
        EditorCamera.Apply(_harmony);
        EditorSnap.Apply(_harmony);
        NestedSubparts.Apply(_harmony);
        AnimationSiblings.Apply(_harmony);
        HlsElevator.Apply(_harmony);
        FastBounds.Apply(_harmony);
        GroundPick.Apply(_harmony);
        PartFailureLog.Apply(_harmony);
        LightShadows.Apply(_harmony);
        PlumeGround.Apply(_harmony);
        VolumetricResolution.Apply(_harmony);
        ExhaustDiamonds.Apply(_harmony);
        BubbleMergeCache.Apply(_harmony);
        SoundGuard.Apply(_harmony);
        VirtualConstellation.Apply(_harmony);
        VirtualConstellation.HookSaves(_harmony);
        StarAntSave.Hook(_harmony);
        FlightMemo.Hook(_harmony);
        OrderMemo.Hook(_harmony);
        OptimusCrate.Apply(_harmony);
        Optimus.Apply(_harmony);
        Base.BaseWorld.Apply(_harmony);

        try { Starlink.InstallHooks(_harmony!); } catch (Exception ex) { Log.Error("starlink hooks failed", ex); }
        try { Payload.PayloadBay.InstallHooks(_harmony!); Payload.PayloadDeploy.InstallHooks(_harmony!); Payload.PayloadEditor.InstallHooks(_harmony!); } catch (Exception ex) { Log.Error("payload hooks failed", ex); }
        try { Thumbnails.Install(_harmony!); } catch (Exception ex) { Log.Error("thumbnail hook failed", ex); }

        TryPatch("VehicleEditor.IsAllowedAsRootPart", AccessTools.Method(typeof(VehicleEditor), "IsAllowedAsRootPart", new[] { typeof(PartTemplate) }),
            postfix: nameof(RootPartPostfix));

        MenuHooked = TryPatch("Program.DrawProgramMenusHook", AccessTools.Method(typeof(Program), "DrawProgramMenusHook", Type.EmptyTypes),
            postfix: nameof(MenuPostfix));

        Log.Info($"hooks: tick={TickHooked} rcs={RcsHooked} split={SplitHooked} menu={MenuHooked}");
        if (!TickHooked) Log.Error("the physics tick hook failed: autopilots cannot fly in this KSA version");
    }

    public static void Remove()
    {
        try { _harmony?.UnpatchAll("com.kittenjeb.flightcomputer"); } catch { }
        _harmony = null;
    }

    private static bool TryPatch(string name, MethodInfo? target, string? prefix = null, string? postfix = null)
    {
        if (target == null)
        {
            Log.Error($"hook target {name} not found - game version changed?");
            return false;
        }
        try
        {
            _harmony!.Patch(target,
                prefix: prefix != null ? new HarmonyMethod(typeof(Patches), prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(typeof(Patches), postfix) : null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"hooking {name} failed", ex);
            return false;
        }
    }

    // ---- Hooks -------------------------------------------------------------------------------------

    /// <summary>KSA has its copy: what the ground crew holds is again where the picture has it.</summary>
    private static void PrepareWorkerPostfix(Vehicle __instance, KinematicStates? __state) => GroundCrew.GroundHold.Back(__instance, __state);

    /// <summary>Runs right before KSA snapshots a vehicle's controls for the next physics step.</summary>
    private static void PrepareWorkerPrefix(Vehicle __instance, SimStep simStep, out KinematicStates? __state)
    {
        __state = GroundCrew.GroundHold.Shown(__instance);
        OrderMemo.Apply(false);
        try { GroundCrew.GroundHold.BeforeStep(__instance, simStep.DeltaTime); } catch (Exception ex) { Log.Debug($"ground hold: {ex.Message}"); }
        try { Tower.BeforeStep(__instance); } catch (Exception ex) { Log.Debug($"tower crane: {ex.Message}"); }
        StarAnt.Physics(__instance, simStep.DeltaTime);
        Rover.RoverOps.Physics(__instance, simStep.DeltaTime);
        StarAntCarry.CratePhysics(__instance, simStep.DeltaTime);
        try
        {
            if (__instance is KittenEva) return;
            if (Program.ControlledVehicle == __instance)
            {
                LaunchSites.UpdateIfLanded(__instance);
                Perf.Frame(__instance);
                KsaProfiler.Report();
                VolumetricResolution.RebuildOnce();
                FlightRecorder.Update(__instance);
            }
            long t = Perf.Start();
            GridFins.Update(__instance);
            Flaps.Update(__instance);
            Perf.Add("fins+flaps", t); t = Perf.Start();
            Tower.Update(__instance);
            PadEffects.Update(__instance);
            PlumeGround.Update(__instance);
            RaptorFx.Update(__instance);
            Poll.LaunchPoll.Update(__instance);
            PadLaunch.Update(__instance);
            PadLaunch.CheckRelease(__instance);
            EngineModes.Update(__instance);
            HlsRing.Update(__instance);
            if (StarshipControl.IsHls(__instance)) { HlsPower.GroundPower(__instance); HlsLights.Update(__instance); HlsSolar.Update(__instance); HlsElevator.Update(__instance); HlsAirlock.Update(__instance); }
            if (StarshipControl.IsDepot(__instance)) HlsSolar.Update(__instance);
            CargoLift.Update(__instance);
            UpperStageGuard.Update(__instance);
            RcsTanks.Update(__instance);
            if (Program.ControlledVehicle == __instance) MixtureFix.Report();
            LegSuspension.Update(__instance);
            Starlink.PhysicsTick(__instance);
            Payload.PayloadDeploy.PhysicsTick(__instance);
            BigSats.ScopeOps.PhysicsTick(__instance);
            SatelliteControl.PhysicsTick(__instance);
            Vent.PhysicsTick(__instance);
            Perf.Add("tower+rcs+legs", t); t = Perf.Start();
            AeroCubes.Update(__instance);
            AeroBox.Update(__instance);
            Perf.Add("aero", t); t = Perf.Start();
            // stage hand-over right away (from the UI frame alone it once took 13-18 s: the booster coasted unpowered)
            Separation.Update();
            FlightMemo.Tick(__instance);
            if (Autopilots.TryGet(__instance, out var ap) && ap != null) ap.Tick();
            Perf.Add("autopilot", t);
        }
        catch (Exception ex)
        {
            Log.Error($"tick failed for '{__instance?.Id}'", ex);
        }
    }

    /// <summary>What the player holds down is not for the craft; its engines go on as they were told. Until 375 these went out too, for every craft, whenever the ground's cameras or mission control
    /// were open: a static fire that was looked at never lit (user 12-28, B32 and S81: "no se ven las llamas"), and a flight watched from the room would have lost its engines.</summary>
    internal static ManualControlInputs NoKeys(in ManualControlInputs m) => new() { EngineOn = m.EngineOn, EngineThrottle = m.EngineThrottle };

    /// <summary>Injects RCS translation commands into the inputs handed to the physics worker.</summary>
    private static void PrepareFromVehiclePrefix(VehicleUpdateState __instance, ref ManualControlInputs manualControlInputs)
    {
        // in the RTS view the keys move the camera (user 11-05: they moved the ship as well)
        // (not an Optimus walking to its order: its forward is ours, not a key - 11-06 "no se mueven cuando estoy en modo RTS")
        if (GroundCrew.GroundCam.On || StarAntRts.On && !(__instance.ReadOnlyVehicle is KittenEva k && Optimus.Of(k)?.Goal != null)) manualControlInputs = NoKeys(manualControlInputs);
        try
        {
            Vehicle v = __instance.ReadOnlyVehicle;
            if (v != null && Autopilots.TryGet(v, out var ap) && ap != null && ap.Control.TranslationFlags != ThrusterMapFlags.None)
            {
                manualControlInputs.ThrusterCommandFlags |= ap.Control.TranslationFlags;
            }
        }
        catch
        {
            // never break the physics hand-off
        }
    }

    /// <summary>The flight computer (by its shared VehicleConfig) that must roll on its RCS: the ship in its catch burn.
    /// KSA rolls with the engines whenever their roll torque is a tenth of the jets' - for the ship's three central
    /// Raptors next to nothing, and the jets' roll is then switched off (10-04 drops: roll by Tvc, the pins never lined up).</summary>
    public static volatile object? RcsRollConfig;

    /// <summary>Until when (Environment.TickCount64, ms) the ship's roll goes on the RCS. Matching the flight computer by its
    /// VehicleConfig worked in the drop tests but not in a real flight (10-04 02:43: "roll by Tvc" all the way down, caught
    /// 93 deg off); during a ship catch no other vehicle with roll jets is flying, so a short-lived flag is enough.</summary>
    public static long RcsRollUntilMs;

    private static void UpdateActiveControlSystemsPostfix(FlightComputer __instance)
    {
        try
        {
            bool mine = RcsRollConfig != null && ReferenceEquals(__instance.VehicleConfig, RcsRollConfig)
                        || Environment.TickCount64 < System.Threading.Interlocked.Read(ref RcsRollUntilMs);
            if (mine && __instance.RCSMode == FlightComputerRCSMode.Enabled && __instance.RcsTorqueAuthority.X > 0f)
                __instance.ActiveControlSystem.X = AttitudeControlSystem.Rcs;
        }
        catch
        {
            // never break the flight computer
        }
    }

    private static void DisposePostfix(Vehicle __instance)
    {
        try { Autopilots.OnVehicleDisposed(__instance); } catch { }
        try { PlumeGround.OnVehicleDisposed(__instance); } catch { }
    }

    /// <summary>Only a stopwatch round the vehicles' part of each layer of the sun's shadow (GpuMeter).</summary>
    private static void ShadowLayerPrefix(Brutal.VulkanApi.CommandBuffer inCmdBuffer) => GpuMeter.Begin(inCmdBuffer);
    private static void ShadowLayerPostfix(Brutal.VulkanApi.CommandBuffer inCmdBuffer) => GpuMeter.End(inCmdBuffer);

    /// <summary>Stage separation: upper stage keeps ASCENT, booster released to the pilot (or to LAND when armed).</summary>
    private static bool GaugePrefix(GaugeCanvas __instance) => Hud.FlightHud.Lets(__instance);

    /// <summary>A booster leaves its ship under its own name, B32 (user 12-25), and so does a ship that undocks.</summary>
    private static void SplitNamePrefix(Vehicle __instance, Part.Connection splitConnection, ref string? splitVehicleId)
    {
        try
        {
            if (!string.IsNullOrEmpty(splitVehicleId) || Econ.Fleet.In(__instance.Id).Count == 0) return;
            Part root = Part.FindSplitRoot(splitConnection.Connectors[0].ConnectionPart, splitConnection.Connectors[1].ConnectionPart);
            var ids = new System.Collections.Generic.List<string>();
            var it = new PartTreeIterator(root);
            while (it.GetNextNode() is Part p) ids.Add(p.Template.Id);
            splitVehicleId = Econ.Fleet.NameOfPiece(__instance.Id, Econ.Fleet.CountOf(__instance), Econ.Fleet.Count(ids)) ?? splitVehicleId;
        }
        catch (Exception ex) { Log.Debug($"split: name: {ex.Message}"); }
    }

    private static void SplitPostfix(Vehicle __instance, Vehicle? __result)
    {
        try
        {
            if (__result == null) return;
            try { if (Econ.Fleet.In(__instance.Id).Count > 0) Econ.Fleet.OnSplit(__instance.Id, Econ.Fleet.CountOf(__instance), __result.Id, Econ.Fleet.CountOf(__result)); }
            catch (Exception ex) { Log.Debug($"split: fleet: {ex.Message}"); }
            Separation.OnSplit(__instance, __result);
        }
        catch (Exception ex)
        {
            Log.Error("separation hook failed", ex);
        }
    }

    private static void RootPartPostfix(PartTemplate part, ref bool __result)
    {
        // KSA 6067: PartTemplate.Control is gone; the root-part category (whitelist tag) is what marks a command part
        if (__result || !part.HasEditorTagFlag(EditorTagFlags.RootPartWhitelist) || part.Connectors.Count == 0) return;
        foreach (Part.Connector.TemplateBase c in part.Connectors)
            if (((int)c.Flags & 6) == 0) { __result = true; return; }   // at least one stack node
    }

    private static void MenuPostfix()
    {
        try { UI.MainWindow.DrawMenu(); } catch (Exception ex) { Log.Debug($"menu draw failed: {ex.Message}"); }
    }
}
