using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using KittenJeb.Core.Guidance;

namespace KittenJeb.Util;

/// <summary>Persistent settings (config.json next to the DLL).</summary>
internal sealed class Config
{
    public LandingSettings Landing { get; set; } = new();
    public AscentSettings Ascent { get; set; } = new();
    public ManeuverSettings Maneuver { get; set; } = new();
    public RendezvousSettings Rendezvous { get; set; } = new();
    public DockingSettings Docking { get; set; } = new();

    public bool WindowVisible { get; set; } = true;
    /// <summary>Our own flight screen instead of KSA's gauges (Game/Hud).</summary>
    public bool OwnHud { get; set; } = true;
    /// <summary>The kittens wear KittenJeb's own suits (Game/Suits.cs) instead of KSA's.</summary>
    public bool KittenSuits { get; set; } = true;
    /// <summary>The boss strolls about the Starfactory (Game/Plant/Tycoon.cs).</summary>
    public bool Boss { get; set; } = true;
    /// <summary>The real voices of SpaceX's control at each moment of a flight (Game/Radio), only with their files installed; the song at the ship's catch; how loud (0..1).</summary>
    public bool Voices { get; set; } = true;
    public bool CatchSong { get; set; } = true;
    public double VoiceVolume { get; set; } = 0.9;
    /// <summary>GO / NO GO: everything is looked at before a launch, and on the way down to the tower (Game/Poll).</summary>
    public bool LaunchChecks { get; set; } = true;
    public bool CatchChecks { get; set; } = true;
    /// <summary>The suit each kitten (by name) has on: "cabin" or "lunar". Only the player changes it.</summary>
    public Dictionary<string, string> KittenSuitOf { get; set; } = new();
    /// <summary>The kittens (by name) with their lunar helmet's lamps switched on.</summary>
    public HashSet<string> KittenLampsOn { get; set; } = new();
    public string Language { get; set; } = "en";           // the KittenJeb window: "en" or "es" (UI/Lang.cs)

    public bool BodyLift { get; set; } = true;

    /// <summary>Let LAND steer with body lift (attitude from RCS / reaction control) when there are no grid fins.</summary>
    public bool AeroSteeringWithoutFins { get; set; } = true;

    public bool LandOnCenterEngines { get; set; } = true;

    /// <summary>Give landing legs a realistic crash tolerance (stock legs break on gentle touchdowns).</summary>
    public bool ReinforceLegs { get; set; } = true;

    /// <summary>Crash tolerance applied to landing legs when reinforced (MPa).</summary>
    public double LegStrengthMPa { get; set; } = 60;

    /// <summary>Deploy landing legs automatically during LAND.</summary>
    public bool AutoDeployLegs { get; set; } = true;

    /// <summary>Height above ground at which LAND deploys the legs (m); they also deploy at landing-burn ignition.</summary>
    public double LegDeployHeight { get; set; } = 1500;
    public bool VerboseLog { get; set; } = true;

    /// <summary>KittenJeb's lines in the game's own log (on screen). Off: only KittenJeb's log file gets them (the
    /// flights can still be analysed from mods\KittenJeb\logs).</summary>
    public bool ShowInGameLog { get; set; } = true;

    /// <summary>KittenJeb's windows stay on screen when the game's interface is hidden with F2 (off by default, user 12-22:
    /// F2 hides every menu). KittenJeb keeps WORKING either way; this is only the drawing.</summary>
    public bool KeepWindowsOnF2 { get; set; } = false;

    public bool GridFinPanelLift { get; set; } = true;

    public double GridFinAuthority { get; set; } = 1.0;

    public AeroSettings Aero { get; set; } = new();

    public SuspensionSettings Suspension { get; set; } = new();

    /// <summary>Engine gimbal / fin actuator dynamics (KSA's are instantaneous).</summary>
    public GimbalSettings Gimbal { get; set; } = new();

    public bool RadialCrossfeed { get; set; } = false;

    /// <summary>Keep KSA's drag box in step with animated parts (legs, fins...). KSA only measures it when the vehicle
    /// is assembled or staged, so folded legs could count as spread for the whole flight.</summary>
    public bool AeroBoxFollowsAnimation { get; set; } = true;

    public bool AnchorLaunchTowers { get; set; } = true;

    /// <summary>Flight recorder: full-rate state of the controlled vehicle to logs/flight_*.csv (see FlightRecorder).</summary>
    public bool FlightRecorder { get; set; } = true;

    /// <summary>LAND drops time warp to x1 in the entry (q &gt; 20 Pa), during burns and for the landing.</summary>
    /// <summary>Waiting in orbit for the next reachable deorbit pass: time-warp there automatically.</summary>
    public bool AutoWarpToDeorbit { get; set; } = true;
    public bool LimitWarpInFlight { get; set; } = true;

    /// <summary>Clustered engines keep their own plume and Mach diamonds for at least this many nozzle radii before KSA
    /// merges them into one plume (0 = KSA's own behaviour, ~4 radii on a tight cluster).</summary>
    public double PlumeDiamondRadii { get; set; } = 16;

    /// <summary>Minimum Mach-diamond visibility (0..1) of each sea-level Raptor plume; KSA gives ~0.3 to a nozzle this
    /// close to ideal expansion, the real engine shows sharp diamonds. 0 = KSA's own value.</summary>
    public double PlumeShockVisibility { get; set; } = 0.9;

    /// <summary>Time warp allowed in the air while LAND glides (x); warp stops below WarpStopHeight (m above the target)
    /// and in every burn.</summary>
    public double MaxWarpInAir { get; set; } = 4;

    /// <summary>Time warp allowed in the thinnest top of the atmosphere (below 1 Pa, e.g. an orbit's perigee).</summary>
    public double MaxWarpThinAir { get; set; } = 50;

    /// <summary>Time warp while holding the deorbit or entry attitude, and in the upper air below MaxWarpUpperAirQ: the RCS still gives
    /// its full thrust at x10 (measured; x30 26/60). User 11-04: x4 there was very slow.</summary>
    public double MaxWarpHold { get; set; } = 10;
    public double MaxWarpUpperAirQ { get; set; } = 100;
    public double WarpStopHeight { get; set; } = 5000;

    /// <summary>In flight, RCS service tanks with no propellant assigned get their thrusters' mixture (MMH/NTO), full.</summary>
    public bool AutoFillRcsTanks { get; set; } = true;

    /// <summary>Starship recovery: how LAND brings back a Super Heavy / a Starship ship.</summary>
    public StarshipSettings Starship { get; set; } = new();

    /// <summary>Automated burns stay inside KSA's structural g limit (the vehicle is destroyed beyond it).</summary>
    public StructuralSafetySettings StructuralSafety { get; set; } = new();

    /// <summary>Trajectories (predicted path, impact point and target over the flight and map views).</summary>
    public TrajectoriesSettings Trajectories { get; set; } = new();

    /// <summary>VAB camera limits (KSA: 100 m zoom, view moves +-50 m): room for a Starship next to its tower.</summary>
    public EditorSettings Editor { get; set; } = new();

    /// <summary>The colony's game HUD (GameHud): where each panel was dragged to and whether it is locked there (user 11-12).</summary>
    public HudLayoutSettings HudLayout { get; set; } = new();
    /// <summary>The first base's tutorial (Game/Base/Tutorial) finished or skipped once: not shown again. The BASE window turns it back on.</summary>
    public bool TutorialOff { get; set; }

    public static Config Current { get; private set; } = new();

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static string FilePath => Path.Combine(Path.GetDirectoryName(typeof(Config).Assembly.Location) ?? ".", "config.json");

    private static string BackupDir => Path.Combine(Path.GetDirectoryName(FilePath) ?? ".", "config_backups");
    private const int BackupsKept = 30;
    private static bool backedUpThisSession;

    /// <summary>Copy of config.json into config_backups (once per game session, before the first change is written),
    /// keeping the newest <see cref="BackupsKept"/>.</summary>
    private static void Backup(string reason)
    {
        try
        {
            if (!File.Exists(FilePath) || new FileInfo(FilePath).Length < 16) return;
            Directory.CreateDirectory(BackupDir);
            string dest = Path.Combine(BackupDir, $"config_{DateTime.Now:yyyyMMdd_HHmmss}_{reason}.json");
            File.Copy(FilePath, dest, true);
            var old = new DirectoryInfo(BackupDir).GetFiles("config_*.json");
            Array.Sort(old, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (int i = BackupsKept; i < old.Length; i++) old[i].Delete();
        }
        catch (Exception ex)
        {
            Log.Warn($"settings backup failed: {ex.Message}");
        }
    }

    /// <summary>Newest backup that reads as a valid settings file, or null.</summary>
    private static Config? NewestValidBackup(out string? path)
    {
        path = null;
        try
        {
            if (!Directory.Exists(BackupDir)) return null;
            var files = new DirectoryInfo(BackupDir).GetFiles("config_*.json");
            Array.Sort(files, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            foreach (var f in files)
            {
                try
                {
                    var c = JsonSerializer.Deserialize<Config>(File.ReadAllText(f.FullName), Options);
                    if (c != null) { path = f.FullName; return c; }
                }
                catch { }
            }
        }
        catch { }
        return null;
    }

    /// <summary>A brand-new settings object already has every default the migrations below would set: mark them done,
    /// so a fresh file is not "migrated" later (a reset config.json used to come back with the 2.2 g landing burn).</summary>
    private static Config Fresh()
    {
        var c = new Config();
        var s = c.Starship;
        s.FlipEnginesReviewed = s.BurnGReverted = s.ApproachReviewed = s.ApproachReverted = s.CatchDefaultsReviewed = true;
        s.RcsTrimsReviewed = s.EntryTrimReviewed = s.EntryTransitionReviewed = s.FlipLeadReviewed = true;
        s.HullLiftReviewed = s.EntryRevertedTo79 = s.FlipLeadFastReviewed = true;
        return c;
    }

    public static void Load()
    {
        try
        {
            string? text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
            if (string.IsNullOrWhiteSpace(text))
            {
                // missing or emptied (a crash while saving): fall back to the newest backup instead of the defaults
                var restored = NewestValidBackup(out string? from);
                if (restored != null)
                {
                    Current = restored;
                    Log.Warn($"settings file {(text == null ? "missing" : "empty")}: restored from {from}");
                    Save();
                }
                else
                {
                    Current = Fresh();
                    Log.Info("settings: no settings file or backup, using defaults");
                }
            }
            else
            {
                Current = JsonSerializer.Deserialize<Config>(text, Options) ?? Fresh();
                Log.Info($"settings loaded from {FilePath}");
                Backup("start");
                // defaults re-measured in KSA (flight recorder): a value still equal to the OLD default was never
                // tuned by the pilot and follows the new one; anything else is kept
                if (Current.Landing.BellyNoseDragRatio is 0.25 or 0.12)
                {
                    Log.Info($"settings: Starship nose/belly drag ratio {Current.Landing.BellyNoseDragRatio} -> 0.08 (measured in flight)");
                    Current.Landing.BellyNoseDragRatio = 0.08;
                }
                if (Current.Landing.DriftLeadTime == 240) Current.Landing.DriftLeadTime = 420;
                // the flip starts on the centre 3 (lighting all 13 right after separation drove the booster into the ship);
                // the 13 light once it has turned, for the boostback burn
                if (!Current.Starship.FlipEnginesReviewed)
                {
                    Current.Starship.FlipEnginesReviewed = true;
                    if (Current.Starship.FlipEngines == KittenJeb.Game.ClusterSet.Inner13)
                    {
                        Current.Starship.FlipEngines = KittenJeb.Game.ClusterSet.Center3;
                        Log.Info("settings: Super Heavy flip on the centre 3 (13 for the boostback burn once turned)");
                    }
                }
                if (!Current.Starship.RealSequenceReviewed)
                {
                    Current.Starship.RealSequenceReviewed = true;
                    if (Current.Starship.FlipEngines == KittenJeb.Game.ClusterSet.Center3) Current.Starship.FlipEngines = KittenJeb.Game.ClusterSet.Best5;
                    if (Current.Starship.BoostbackEngines == KittenJeb.Game.ClusterSet.Inner13) Current.Starship.BoostbackEngines = KittenJeb.Game.ClusterSet.All33;
                    if (Current.Starship.FlipThrottle == 0.25) Current.Starship.FlipThrottle = 0.40;
                    Log.Info("settings: Super Heavy's real engine sequence: flip on 5, boostback on 33 then 3, landing burn on 13, 5 and 3");
                }
                if (!Current.Starship.BurnGReverted)
                {
                    Current.Starship.BurnGReverted = true;
                    if (Current.Starship.BoosterLandingBurnG == 2.2) Current.Starship.BoosterLandingBurnG = 1.6;
                }
                // the flight-5 approach (40 m, entry 52) put the landing burn hundreds of metres off: back to straight in
                Current.Starship.ApproachReviewed = true;
                if (!Current.Starship.ApproachReverted)
                {
                    Current.Starship.ApproachReverted = true;
                    if (Current.Starship.CatchApproachOffset == 40) Current.Starship.CatchApproachOffset = 0;
                }
                // catch defaults changed after the 12:08 flight (the pilot: come straight down, more like a suicide burn);
                // only values still equal to the old defaults follow
                if (!Current.Starship.CatchDefaultsReviewed)
                {
                    Current.Starship.CatchDefaultsReviewed = true;
                    if (Current.Starship.CatchApproachOffset == 25) Current.Starship.CatchApproachOffset = 0;
                    if (Current.Starship.BoosterLandingBurnG == 1.6) Current.Starship.BoosterLandingBurnG = 2.2;
                    Log.Info("settings: tower catch straight from above, landing burn 2.2 g");
                }
                // RCS trims were on by default for one day (2026-09-30) and made the Super Heavy's miss grow: once, off
                if (!Current.Starship.RcsTrimsReviewed)
                {
                    Current.Starship.RcsTrimsReviewed = true;
                    if (Current.Starship.RcsTrims) Log.Info("settings: Super Heavy RCS trims off (they made the miss grow in KSA)");
                    Current.Starship.RcsTrims = false;
                }
                // ship entry (2026-09-30): the belly-flop transition flown from 1500 down to 1100 m/s (it cannot hold a lower
                // angle of attack below that); only the old default follows
                // ship entry trims (2026-10-01): the RCS takes the kicks of the turns (no engine burn, no turn): more budget
                if (!Current.Starship.EntryTrimReviewed)
                {
                    Current.Starship.EntryTrimReviewed = true;
                    if (Current.Landing.EntryTrimMaxDv <= 6) Current.Landing.EntryTrimMaxDv = 20;
                    if (Current.Landing.EntryTrimMinMiss >= 20_000) Current.Landing.EntryTrimMinMiss = 5_000;
                    Log.Info("settings: ship entry RCS trims up to 20 m/s, from 5 km");
                }
                // Starlink spacing (2026-10-07, the pilot: the satellites came out too close): pair 4 -> 10 s, pairs
                // 30 -> 45 s (15 was left by an automated test)
                if (!Current.Starship.StarlinkSpacingReviewed)
                {
                    Current.Starship.StarlinkSpacingReviewed = true;
                    if (Current.Starship.StarlinkPairGap == 4) Current.Starship.StarlinkPairGap = 10;
                    if (Current.Starship.StarlinkPairInterval is 30 or 15) Current.Starship.StarlinkPairInterval = 45;
                    Log.Info("settings: Starlink 10 s within a pair, 45 s between pairs");
                }
                // more room between satellites (2026-10-07, the pilot: "salen super juntos"): 20 s in a pair, 60 s between
                if (!Current.Starship.StarlinkSpacing2Reviewed)
                {
                    Current.Starship.StarlinkSpacing2Reviewed = true;
                    if (Current.Starship.StarlinkPairGap is 4 or 10) Current.Starship.StarlinkPairGap = 20;
                    if (Current.Starship.StarlinkPairInterval is 15 or 30 or 45) Current.Starship.StarlinkPairInterval = 60;
                    Log.Info("settings: Starlink 20 s within a pair, 60 s between pairs");
                }
                if (!Current.Starship.EntryTransitionReviewed)
                {
                    Current.Starship.EntryTransitionReviewed = true;
                    if (Current.Landing.BellyAoALowSpeed == 400) Current.Landing.BellyAoALowSpeed = 1100;
                    Log.Info("settings: belly-flop transition 1500 -> 1100 m/s");
                }
                // ship entry back to the 23:55 flight (build 79): build 81's 2-axis RCS trims, 20 m/s budget from 5 km and
                // flaps-only attitude made the 01:51 flight worse (33 km); only build 81's own values follow
                // hull lift was saved as 0 while it was off by default (entries 86-90): switched on once (entry 91)
                if (!Current.Starship.FlipLeadReviewed)
                {
                    Current.Starship.FlipLeadReviewed = true;
                    if (Current.Starship.FlipLeadTime == 7) Current.Starship.FlipLeadTime = 12;
                    if (Current.Landing.FlipLeadTime == 7) Current.Landing.FlipLeadTime = 12;
                    Log.Info("settings: ship flip allowance 7 -> 12 s");
                }
                if (!Current.Starship.FlipLeadFastReviewed)
                {
                    Current.Starship.FlipLeadFastReviewed = true;
                    if (Current.Starship.FlipLeadTime == 12) Current.Starship.FlipLeadTime = 7;
                    if (Current.Landing.FlipLeadTime == 12) Current.Landing.FlipLeadTime = 7;
                    Log.Info("settings: ship flip allowance 12 -> 7 s (flip on the engines)");
                }
                if (!Current.Starship.HullLiftReviewed)
                {
                    Current.Starship.HullLiftReviewed = true;
                    if (Current.Starship.HullLift == 0) Current.Starship.HullLift = 1.0;
                    Log.Info("settings: ship hull lift on (bank-steered entry, belly-flop glide to the tower)");
                }
                if (!Current.Starship.EntryRevertedTo79)
                {
                    Current.Starship.EntryRevertedTo79 = true;
                    if (Current.Landing.EntryTrimMaxDv == 20) Current.Landing.EntryTrimMaxDv = 6;
                    if (Current.Landing.EntryTrimMinMiss == 5_000) Current.Landing.EntryTrimMinMiss = 20_000;
                    if (Current.Starship.RcsOffAboveQ == 2500) Current.Starship.RcsOffAboveQ = 0;
                    Log.Info("settings: ship entry as on the 23:55 flight (RCS trims along-track only, 6 m/s from 20 km; RCS on in the air)");
                }
            }
        }
        catch (Exception ex)
        {
            // keep the unreadable file for inspection; never write the defaults over the pilot's settings
            try { if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + $".broken-{DateTime.Now:yyyyMMdd_HHmmss}", true); } catch { }
            var restored = NewestValidBackup(out string? from);
            if (restored != null)
            {
                Current = restored;
                Log.Warn($"settings file unreadable ({ex.Message}): restored from {from}");
            }
            else
            {
                Current = Fresh();
                Log.Warn($"settings file unreadable, using defaults ({ex.Message})");
            }
        }
        Log.Verbose = Current.VerboseLog;
        Log.InGame = Current.ShowInGameLog;
    }

    public static void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Current, Options);
            if (File.Exists(FilePath) && File.ReadAllText(FilePath) == json) return;
            if (!backedUpThisSession) { backedUpThisSession = true; Backup("before-change"); }
            // write to a temporary file, then swap it in: a crash mid-save can no longer leave config.json empty
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex)
        {
            Log.Warn($"could not save settings: {ex.Message}");
        }
    }
}

internal sealed class TrajectoriesSettings
{
    public bool Enabled { get; set; } = false;   // off as all the 12-17 flights were flown
    public bool WindowVisible { get; set; }
    public bool ShowPath { get; set; } = true;
    public bool ShowImpact { get; set; } = true;
    public bool ShowTarget { get; set; } = true;
    public bool BodyFixed { get; set; } = true;
    public Game.Trajectories.Profile Profile { get; set; } = Game.Trajectories.Profile.Auto;
    public double UpdateHz { get; set; } = 4;
    public double LineWidth { get; set; } = 2;
    public bool HasTarget { get; set; }
    public double TargetLat { get; set; }
    public double TargetLon { get; set; }
}

internal sealed class StructuralSafetySettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Fraction of KSA's g limit the autopilots may use (thrust + drag).</summary>
    public double Margin { get; set; } = 0.85;
}

internal sealed class GimbalSettings
{
    /// <summary>
    /// Gimbals move like actuators instead of jumping to the commanded angle. OFF: KSA's attitude controller is
    /// tuned for instantaneous gimbals; the lag made big clusters oscillate and tumble (in-game RAPTOR ascent:
    /// 13.8 deg/s mean rate and 156 deg pitch error with it, 0.24 deg/s and 0.7 deg without). Renamed from
    /// "Smooth" so configs that saved it on do not bring it back.
    /// </summary>
    public bool SmoothActuators { get; set; } = false;

    public double ResponseSpeed { get; set; } = 10;

    /// <summary>Engine gimbal slew-rate limit (deg/s).</summary>
    public double MaxRateDegS { get; set; } = 20;

    /// <summary>The lunar HLS's Raptors (always smoothed, whatever SmoothActuators says): response (1/s), rate (deg/s).</summary>
    public double HlsResponseSpeed { get; set; } = 25;
    public double HlsMaxRateDegS { get; set; } = 45;

    /// <summary>Grid fin / thrustless gimbal response and slew limit.</summary>
    public double FinResponseSpeed { get; set; } = 12;
    public double FinMaxRateDegS { get; set; } = 40;
}

internal sealed class SuspensionSettings
{
    public bool Enabled { get; set; } = true;

    public double SpringScale { get; set; } = 1.0;

    public double DamperScale { get; set; } = 1.0;

    public double TravelScale { get; set; } = 1.0;

    /// <summary>Foot-ground friction coefficient.</summary>
    public double Friction { get; set; } = 0.9;

    public double MinDamping { get; set; } = 1.5;
}

internal sealed class AeroSettings
{
    public bool Enabled { get; set; } = false;

    public double DragScale { get; set; } = 1.0;

    /// <summary>Multiplies the lift of thin parts (fins, wings).</summary>
    public double LiftScale { get; set; } = 1.0;
}

public enum StarshipRecovery
{
    /// <summary>Land on the target (legs, or the engines on a pad).</summary>
    Pad,
    Tower,
    /// <summary>Splash down where the trajectory falls (booster: no boostback) or at the chosen ocean point (ship).</summary>
    Ocean,
}

public sealed class EditorSettings
{
    /// <summary>Farthest the editor camera can zoom out (m; KSA 100).</summary>
    public double MaxCameraDistance { get; set; } = 800;

    /// <summary>How far the mouse wheel moves the view up or down the vehicle (m; KSA 50).</summary>
    public double MaxCameraOffset { get; set; } = 400;

    /// <summary>Wheel step as a fraction of the camera distance (KSA: always 1 m).</summary>
    public double ScrollStepFraction { get; set; } = 0.05;

    public bool StrictConnectorSnap { get; set; } = true;
}

public sealed class StarshipSettings
{
    /// <summary>The player's own ascent target (m, deg) while a rideshare mission's is in its place; 0: it is not.</summary>
    public double RideKeptAlt { get; set; }
    public double RideKeptIncl { get; set; }

    /// <summary>Ship: vent the propellant above ShipVentTargetT before the deorbit, as soon as LAND is engaged in orbit.</summary>
    public bool ShipVentOnDeorbit { get; set; } = true;

    /// <summary>Ship: propellant (t) kept by the vent - what the proven catches started the return with (10-04: 91.8 t,
    /// 10-06: 94.6 t, ~92 t on the 146 t ship).</summary>
    public double ShipVentTargetT { get; set; } = 82;   // 10-20: the return used ~38 t of 92 (deorbit 146 m/s on the cheapest pass); the pilot keeps 82 t for a margin

    /// <summary>Ship: vent flow through the two RCS nozzles (kg/s; 1000 = 30 t in 30 s).</summary>
    public double ShipVentRateKgS { get; set; } = 1000;
    /// <summary>Ship-to-ship propellant transfer rate (kg/s of LOX + CH4), docked (PropTransfer).</summary>
    public double ShipTransferRateKgS { get; set; } = 1000;
    /// <summary>Transfer direction: true = from the active ship (docking drogues out) to the passive one.</summary>
    public bool ShipTransferActiveToPassive { get; set; } = true;
    /// <summary>Rendezvous launch: the insertion orbit this far under the target's (km): the lower orbit catches up.</summary>
    public double RdvInsertBelowKm { get; set; } = 50;
    /// <summary>What a target still gains (m) after a climb's engines cut, learned flight by flight (AscentMeet).</summary>
    public double RdvMeetTailM { get; set; } = 804.132235;   // learned 12-17 (ship 956 m, HLS 906 m); fixed since 407
    /// <summary>... and what is learned now: how much further behind than asked the last climbs ended (m).</summary>
    public double RdvMeetTrimM { get; set; }
    /// <summary>The load of RdvActiveCraft (t): the heavier, the later it reaches orbit.</summary>
    public double RdvActiveLoadT { get; set; }

    /// <summary>Time warp during the rendezvous' RCS trims (1-10). Measured 10-16: x4-x10 still give the jets' full push
    /// (60 mm/s2), x30 under half, so 10 is the top.</summary>
    public double RdvRcsWarp { get; set; } = 10;
    /// <summary>Rendezvous launch guesses (learnt after each flight): the insertion's angle along the plane from the pad
    /// (deg) and its time after T-0 (s).</summary>
    public double RdvDownrangeDeg { get; set; } = 11.368304;
    public double RdvAscentToOrbitS { get; set; } = 497.520215;
    /// <summary>Each craft's measured ascent (its name at liftoff): [deg along its plane from the pad, s from T-0] - a
    /// FULLSTACKACTIVE took ~700 s where the FULLSTACKPASIVE took 453 (10-20).</summary>
    // what the stock builds measured from Starbase (12-17): a new player's first rendezvous launch arrives as close as ours
    public System.Collections.Generic.Dictionary<string, double[]> RdvAscents { get; set; } = new()
    {
        ["STARLINK 58"] = new[] { 11.368304, 497.520215, 1.337096, -0.590148 },
        ["STARLINK 58@300"] = new[] { 11.368304, 497.520215, 1.337096, -0.590148 },
        ["STARLINK 58@300@N52.4"] = new[] { 11.368304, 497.520215, 1.337096, -0.590148 },
        ["STARLINK 50"] = new[] { 11.405077, 493.144515, 1.31578, -0.634067 },
        ["STARLINK 50@300"] = new[] { 11.405077, 493.144515, 1.31578, -0.634067 },
        ["STARLINK 50@300@N52.4"] = new[] { 11.405077, 493.144515, 1.31578, -0.634067 },
        ["FULLSTACKACTIVE"] = new[] { 10.824597, 463.960666, 0.579656, 0.382991 },
        ["FULLSTACKACTIVE@300"] = new[] { 10.824597, 463.960666, 0.579656, 0.382991 },
        ["FULLSTACKACTIVE@300@N28.3"] = new[] { 10.824597, 463.960666, 0.579656, 0.382991 },
        ["HLS_FULL_STACK"] = new[] { 10.722, 460.563307, 0.412792, 0.412825 },
        ["HLS_FULL_STACK@300"] = new[] { 10.722, 460.563307, 0.412792, 0.412825 },
        ["HLS_FULL_STACK@300@N28.3"] = new[] { 10.722, 460.563307, 0.412792, 0.412825 },
    };
    /// <summary>The last ascent measured, any craft (same layout): what a craft not measured yet is planned with - its node
    /// shift too (0 left a 2.5 deg node shift and a 150 m/s plane change, 10-20).</summary>
    public double[] RdvLastAscent { get; set; } = System.Array.Empty<double>();
    /// <summary>Mission menu: the ships it sets up are named by number (S42, S43...), the next one, and which build each was ("S42=STARLINK 58").</summary>
    public bool NumberShips { get; set; } = true;
    public int NextShipNumber { get; set; } = 42;
    public System.Collections.Generic.List<string> ShipCrafts { get; set; } = new();
    /// <summary>The craft last planned as the active ship (PREPARE MEETING plans for its ascent).</summary>
    public string RdvActiveCraft { get; set; } = "";
    /// <summary>The launch window PREPARE MEETING put the tanker on (game s of T-0), NaN: none.</summary>
    public double RdvPreparedT0 { get; set; } = 0;          // 0: none (NaN cannot be saved in JSON: every save failed, 10-20)
    /// <summary>The pad of the last launch from the ground (body id, lat, lon): PREPARE MEETING after a load (the launch
    /// sites are not in the save: "no launch site known", 10-22).</summary>
    public string RdvPadBody { get; set; } = "";
    public double[] RdvPadLatLon { get; set; } = System.Array.Empty<double>();

    /// <summary>Starlink from the PEZ: speed each satellite leaves the slot at (m/s, relative to the ship).</summary>
    public double StarlinkExitSpeed { get; set; } = 0.5;

    /// <summary>Starlink from the PEZ: seconds between the two satellites of a pair (one from each stack).</summary>
    public double StarlinkPairGap { get; set; } = 20;

    /// <summary>Free Starlinks hold their working attitude on their reaction wheels when the keys are released.</summary>
    public bool StarlinkNadirHold { get; set; } = true;

    /// <summary>Released Starlinks unfold their dishes and wings by themselves (off: the pilot's DEPLOY button).</summary>
    public bool StarlinkAutoDeploy { get; set; }

    /// <summary>Auto-deploy: seconds after leaving the PEZ, and the least distance from the ship (m); both must be met.</summary>
    public double StarlinkDeployDelay { get; set; } = 60;
    public double StarlinkDeployDistance { get; set; } = 50;

    /// <summary>How many free Starlinks may play their 60 s unfold animation at once; the others open in one step
    /// (no per-step re-posing of ~70 subparts each). The one being flown always animates. -1 = all animate.</summary>
    public int StarlinkMaxUnfolding { get; set; } = 1;

    /// <summary>In service, the satellites of a launch keep a train this far apart along the track (km): ~2 s apart as
    /// it crosses the sky, so it is still seen as a train from the ground (user 10-14: more apart than as they left).</summary>
    public double StarlinkTrainSpacingKm { get; set; } = 15;

    /// <summary>Between the tail of a plane's train and the next launch's train (km): each launch reads as its own train
    /// from the ground, and they never come within ~2 km (one KSA physics bubble: lag) - user 10-14.</summary>
    public double StarlinkTrainGapKm { get; set; } = 100;

    /// <summary>Before the STARLINK SEQUENCE the ship turns the PEZ slot horizontal toward prograde (nose up) and holds it
    /// through the release (user 10-14: the best way out, saves the satellites' argon). Off: released in any attitude.</summary>
    public bool StarlinkTurnForRelease { get; set; } = true;

    /// <summary>Starlink from the PEZ: where the piston stops each satellite, from the middle of the door skin along
    /// the ship's axis (m, + towards the nose).</summary>
    public double StarlinkSlotOffset { get; set; }

    /// <summary>Starlink from the PEZ: seconds from one pair to the next.</summary>
    public double StarlinkPairInterval { get; set; } = 60;

    public bool StarlinkSpacingReviewed { get; set; }
    public bool StarlinkSpacing2Reviewed { get; set; }

    /// <summary>Starship stack under ASCENT: hot staging when the Super Heavy is down to this fraction of its propellant
    /// (what it keeps for the boostback and the landing burn / catch), instead of burning it dry.</summary>
    public double BoosterStagingReserve { get; set; } = 0.10;

    /// <summary>Hot staging on (ship lights its engines while still on the booster, the booster keeps its centre three).</summary>
    public bool HotStaging { get; set; } = true;

    /// <summary>Super Heavy turns for the boostback with its centre engines gimballing (as the real one) instead of on RCS.</summary>
    public bool EngineFlip { get; set; } = true;

    /// <summary>Engines of the Super Heavy boostback burn (V3: all 33, and 3 for the end of it).</summary>
    public KittenJeb.Game.ClusterSet BoostbackEngines { get; set; } = KittenJeb.Game.ClusterSet.All33;

    /// <summary>Engines lighting the Super Heavy landing burn (V3: 13, down to the centre 3 once those can hold it).</summary>
    public KittenJeb.Game.ClusterSet LandingBurnEngines { get; set; } = KittenJeb.Game.ClusterSet.Inner13;

    /// <summary>Launch: Super Heavy lights centre, inner ring, outer ring one after the other and is released on full
    /// thrust (the real start-up sequence) instead of everything at once.</summary>
    public bool StaggeredStart { get; set; } = true;

    /// <summary>Seconds of the start-up sequence before the vehicle is released.</summary>
    public double StartupHoldSeconds { get; set; } = 3.0;

    /// <summary>Hot staging: throttle of the booster's centre 3 while the ship lights up on top of it.</summary>
    public double HotStagingThrottle { get; set; } = 0.35;

    /// <summary>Hot staging: seconds on the centre 3 before the ship lights and separates; then before the Raptor Vacuums.</summary>
    public double HotStagingLead { get; set; } = 1.0;
    public double VacuumLightDelay { get; set; } = 2.0;

    /// <summary>Engines the Super Heavy turns round on for the boostback (V3: the 13 gimballing ones) and their throttle.</summary>
    public KittenJeb.Game.ClusterSet FlipEngines { get; set; } = KittenJeb.Game.ClusterSet.Best5;   // 13 lit at once pushed the booster into the ship
    /// <summary>The real sequence (user 12-27): flip on 5, boostback 33 then 3, landing burn 13, 5, 3; the ship lands on 3 and shuts one for the last metres.</summary>
    public bool RealEngineSequence { get; set; } = true;
    public bool RealSequenceReviewed { get; set; }
    /// <summary>The boostback goes to 3 engines for the last of it (m/s).</summary>
    public double BoostbackTrimDv { get; set; } = 45;
    /// <summary>The ship hands one of its three over to the other two between these heights above the catch (m); not steady by the lower one, it comes in on three.</summary>
    public double ShipHandoverHeight { get; set; } = 30;
    public double ShipHandoverLowest { get; set; } = 20;
    public bool FlipEnginesReviewed { get; set; }
    public double FlipThrottle { get; set; } = 0.40;

    /// <summary>HLS lunar landing: height above the ground where the landing-thruster ring takes over from the Raptors
    /// (they shut down so they never blast the regolith, as on the real HLS).</summary>
    public double HlsRingHeight { get; set; } = 50;
    /// <summary>On the ring over a base pad: roll on the RCS so the cargo door (+Z) faces the pad's opening (user 11-10). Sign of the roll flags.</summary>
    public bool HlsPadRoll { get; set; } = true;
    public double HlsPadRollSign { get; set; } = 1;
    /// <summary>HLS landing zone: a zone this flat (deg) under the target is kept without looking further.</summary>
    public double HlsGoodSlope { get; set; } = 3.0;
    /// <summary>HLS landing zone: degrees of slope worth 100 m of divert (choosing among the safe zones).</summary>
    public double HlsDivertDegPer100m { get; set; } = 1.0;

    /// <summary>HLS lunar landing burn: how many of the 3 centre (sea-level) Raptors burn (vacuum ones off).</summary>
    public int HlsLandingSL { get; set; } = 2;

    /// <summary>... and only once the Raptors have slowed it below this (m/s down) - unless it is already below
    /// HlsRingLastHeight.</summary>
    public double HlsRingMaxSpeed { get; set; } = 4;
    public double HlsRingLastHeight { get; set; } = 15;

    /// <summary>HLS lunar landing: the RCS trim the sideways speed during the whole descent (burn, terminal, hover) down
    /// to contact - towards the chosen site at no more than HlsRcsMaxSpeed, gain HlsRcsGain (1/s) on the distance
    /// (user 10-26: "un poco de RCS para corregir la velocidad horizontal a lo mínimo posible mientras vamos bajando").</summary>
    public bool HlsRcsTrim { get; set; } = false;   // 10-26 first try: the translation spun the HLS round its axis (25 deg/s at 15 m), 72 m off
    public double HlsRcsGain { get; set; } = 0.2;
    public double HlsRcsMaxSpeed { get; set; } = 1.0;
    public double HlsRcsSign { get; set; } = 1;
    // 10-29: sideways on the RCS WITHOUT turning: the groups picked by the exact jet model (DockJets.Solve: the velocity
    // change wanted, no rate change), fired on top of KSA's own pointing (JetPulses overlay); off above this spin rate
    public bool HlsRcsTranslate { get; set; } = true;
    public double HlsRcsLinWeight { get; set; } = 1.0;
    public double HlsRcsMaxRateDeg { get; set; } = 3.0;

    /// <summary>HLS: the solar arrays come out by themselves once LAND has it standing on the Moon (tools/hls/solar.py).</summary>

    /// <summary>HLS crew elevator (tools/hls/elevator.py): cage speed (m/s) and its starts and stops (m/s2).</summary>
    public double HlsElevatorSpeed { get; set; } = 0.5;
    public double HlsElevatorAccel { get; set; } = 0.15;
    /// <summary>HLS elevator: the cage's gates open by themselves when it stops at the airlock (hull side) and on the
    /// ground (outer side); they always shut before it moves.</summary>
    public bool HlsElevatorAutoGates { get; set; } = true;
    /// <summary>EXPERIMENTAL (user 10-28, like KAS): below the airlock the cage is a vehicle of its own hung on four
    /// rope joints (HlsRope) - it swings, sets down, the ropes go slack. Off: the animated cage.</summary>
    public bool HlsElevatorRopes { get; set; } = true;
    /// <summary>HLS elevator: height of a riding kitten's centre of mass over the cage floor (m): its feet on the floor.</summary>
    public double SiteLight { get; set; } = 1;             // Starbase by night: x the brightness of its lamps (NightLights)
    public double BaseLight { get; set; } = 1;             // the base's lamps and work lights: x their brightness (BaseLights)
    public double BigBellLight { get; set; } = 0;          // the light KSA puts at a vacuum Raptor's exit: x its intensity, 0 = none (LightShadows)
    public double HlsElevatorKittenHeight { get; set; } = 0.41;   // measured 10-28: a kitten resting on a real floor (airlock, rope cage) has its body 0.41 m over it; 0.55 floated it over the drawn cage

    /// <summary>HLS landing-zone detector: searches HlsZoneSearch (m) round the target for a centre whose whole circle of
    /// HlsZoneRadius (m, the landing dispersion: it touched down 25 m off its spot on 10-26) is flat; heights every
    /// HlsZoneCell (m).</summary>
    public double HlsZoneSearch { get; set; } = 300;
    public double HlsZoneRadius { get; set; } = 30;
    public double HlsZoneCell { get; set; } = 5;
    /// <summary>A zone is safe for the HLS up to this slope (deg) and roughness (m) all over it: a safe target is kept, an
    /// unsafe one moves to the nearest safe zone (user 10-26: only avoid hills and what could really tip it over).</summary>
    public double HlsSafeSlope { get; set; } = 6;
    public double HlsSafeRough { get; set; } = 0.5;

    /// <summary>Prepared landing pads (a future lunar base): a target within HlsPadCapture (m) of one lands ON it, no
    /// hazard search (user 10-26: "poner una zona de aterrizaje cuando hagamos una base lunar").</summary>
    public List<HlsPad> HlsLandingPads { get; set; } = new();
    /// <summary>The trip to the Moon (HlsTrip, user 11-03): the landing site (Malapert region, our candidate, not an official
    /// Artemis site), the perilune of the capture and the low orbit.</summary>
    public double HlsSiteLat { get; set; } = -86;
    public double HlsSiteLon { get; set; } = 2.9;
    public double HlsTripPeriKm { get; set; } = 100;
    public double HlsTripLloKm { get; set; } = 20;
    /// <summary>The way home: the Earth orbit's height (user 11-03: 250-300 km) and the climb's acceleration off the Moon.</summary>
    public double HlsHomeKm { get; set; } = 275;
    /// <summary>POWER page: 0 auto, 1 normal, 2 saving, 3 extreme; light levels, 1 = as built.</summary>
    public int HlsPowerMode { get; set; } = 0;
    public double HlsLightInterior { get; set; } = 1;
    public double HlsLightExterior { get; set; } = 1;
    public double HlsAscentAccel { get; set; } = 6;
    public double HlsPadCapture { get; set; } = 2000;

    /// <summary>Super Heavy entry burn (the real booster has none: grid fins only, then the landing burn).</summary>
    public bool BoosterEntryBurn { get; set; } = false;

    /// <summary>Seconds between the ship's separation and the booster's flip + boostback (its centre 3 stay lit meanwhile).</summary>
    public double BoosterLandDelay { get; set; } = 0.3;

    /// <summary>Super Heavy descent: largest angle of attack the grid fins fly (deg) and the steering gain.</summary>
    public double BoosterFinMaxAoA { get; set; } = 25.0;
    public double BoosterFinGain { get; set; } = 3.5;

    /// <summary>Small coast corrections on RCS translation (off: in KSA the Super Heavy's jets made the miss grow
    /// whichever way they pushed - 248 -> 1164 m while trimming, steady once off).</summary>
    public bool RcsTrims { get; set; } = false;
    public bool RcsTrimsReviewed { get; set; }

    /// <summary>One-time migration of the belly-flop transition speed (2026-09-30).</summary>
    public bool EntryTransitionReviewed { get; set; }

    /// <summary>One-time migration of the ship entry RCS trim budget (2026-10-01).</summary>
    public bool EntryTrimReviewed { get; set; }

    /// <summary>One-time migration of the ship entry back to the 23:55 flight's behaviour (2026-10-01).</summary>
    public bool EntryRevertedTo79 { get; set; }

    /// <summary>One-time switch-on of the hull lift (2026-10-01, entry 91).</summary>
    public bool HullLiftReviewed { get; set; }

    /// <summary>One-time flip allowance 7 -> 12 s (2026-10-02, entry 92).</summary>
    public bool FlipLeadReviewed { get; set; }

    /// <summary>Super Heavy: no engine correction burns below this height (m); thrust acceleration the landing burn is
    /// planned with (g): lower = lit higher and longer.</summary>
    public double BoosterNoBurnBelow { get; set; } = 20_000;

    /// <summary>Super Heavy: allow engine correction burns between the boostback and the landing burn (the real one has none).</summary>
    public bool BoosterCorrectionBurns { get; set; } = false;

    /// <summary>Landing burn 13 -> centre 3: below this speed (m/s) or height above the catch (m).</summary>
    public double CenterSwitchSpeed { get; set; } = 60;
    public double CenterSwitchHeight { get; set; } = 150;
    /// <summary>Super Heavy goes to the centre 3 when stopping the fall needs at most this share of their thrust (was 0.6).</summary>
    public double CenterSwitchReserve { get; set; } = 0.7;
    /// <summary>...and only once settled over the target: sideways speed below this (m/s)...</summary>
    public double CenterSwitchSideSpeed { get; set; } = 1.0;
    /// <summary>...and closer than this to it (m). Until then the 13 keep the attitude authority to stop the drift.</summary>
    public double CenterSwitchSettledLateral { get; set; } = 3.0;

    /// <summary>Once caught, seconds over which the centre 3 throttle down to zero.</summary>
    public double CatchThrottleDownSeconds { get; set; } = 4.0;

    /// <summary>Chopsticks: pre-close (height above the catch, m; room left round the hull, m), then shut to the hull +
    /// clearance (m; 0 = touching, like the real catches) below CatchCloseHeight.</summary>
    public double CatchPreCloseHeight { get; set; } = 30;
    public double CatchPreCloseGap { get; set; } = 3.0;
    public double CatchCloseHeight { get; set; } = 10;
    public double CatchArmClearance { get; set; } = 1.4;   // 0 squeezed the booster once the arm table was measured (10-13); 1.0 still pressed it 2.4 m up the arms with the engines off (10-15 05:50, user: "unos centímetros de cortesía")
    public bool BoosterArmsFollow { get; set; } = true;
    /// <summary>Booster catch: once caught it is left to the physics on the landing rails (not pinned); the rails come down with it.</summary>
    public bool BoosterFreeAfterCatch { get; set; } = true;
    /// <summary>While the Mechazilla clips move, re-place every collision shape of the tower (KSA left the chopsticks'
    /// collision closed in the middle after a booster catch, invisible: Tower.RefreshCollidersWhileMoving).</summary>
    public bool TowerColliderRefresh { get; set; } = true;

    /// <summary>Catch height: booster bottom this far above the launch mount (the arms ride up before the approach).</summary>
    public double CatchHeightAboveMount { get; set; } = 40;

    /// <summary>Ship catch: its bottom this far above the launch mount when caught (m). 65 puts the arms where they catch
    /// the booster (40 + its pins 61.9 m - the ship's 37.3 m): high on the tower, as the real ship catch; with the
    /// booster's 40 the ship was caught 25 m lower (user 10-13).</summary>
    public double ShipCatchHeightAboveMount { get; set; } = 65;

    /// <summary>Catch pins above the booster's bottom used to set the chopsticks before it returns (m; LAND then measures
    /// the real booster and trims it).</summary>
    public double CatchPinsGuess { get; set; } = 61.9;   // 20 until 2026-09-30 13:50 (the pilot: catch higher, arms up)

    /// <summary>After the catch: lower the booster onto the launch mount (off: the rails stay, holding it).</summary>
    public bool LowerAfterCatch { get; set; } = false;

    /// <summary>After the catch (engines out) let the booster settle onto the arms instead of holding it frozen in place.</summary>
    public bool RestOnArmsAfterCatch { get; set; } = true;

    /// <summary>Take a caught vehicle's weight out of its dynamics (off: the weight goes through its grid fins onto the
    /// arms, as in reality; the Starship parts are made strong enough for it - fix_crash_tolerance.py).</summary>
    public bool TowerCarriesWeight { get; set; } = false;

    /// <summary>A caught vehicle is held only while the chopsticks hold it: an arm opened by more than HeldArmOpen (m)
    /// lets it fall, and it rides the carriage up and down (12-17).</summary>
    public bool HeldOnlyByArms { get; set; } = true;
    /// <summary>Starbase's ground (tank farm, plants, roads) drawn round the launch mount, and its vents and water jets (12-17).</summary>
    public bool StarbaseSite { get; set; } = true;
    /// <summary>The site at its real place and heading: our pad on the real Pad 2, arms opening south (12-17). Off = the old place, trench north-south,
    /// arms opening to the sea (the confirmed catches). Needs a game restart.</summary>
    public bool StarbaseRealPlace { get; set; } = true;
    public bool SiteEffects { get; set; } = true;
    /// <summary>The other pad of Starbase gets a real tower as soon as a stack stands on one (12-17).</summary>
    public bool StarbaseTwoTowers { get; set; } = true;
    public double HeldArmOpen { get; set; } = 0.6;
    /// <summary>Seconds the RCS keeps steadying a vehicle after it lands in the chopsticks, before it is switched off (user 12-17: some margin).</summary>
    public double CaughtRcsSeconds { get; set; } = 8;

    /// <summary>How well centred (m) the booster must be before it goes down between the arms.</summary>
    public double CatchEntryTolerance { get; set; } = 1.0;

    /// <summary>Hold above the arms until centred before going down between them (off: the behaviour of the catches
    /// that worked - terminal at the normal gate, the closing arms centre the booster).</summary>
    public bool CatchEntryGate { get; set; } = false;
    /// <summary>Booster into the chopsticks: steered from where it will be once it has done what it was already told, and holding above the arms until within BoosterOverTheGap (m) of the middle.</summary>
    public bool BoosterSteerAhead { get; set; } = true;
    public double BoosterOverTheGap { get; set; } = 2.5;

    /// <summary>Tower catch: until the landing burn, aim this far in front of the chopsticks (open end, arms' axis) so
    /// the burn brings the booster in along the arms (m; 0 = straight down onto the catch point).</summary>
    public double CatchApproachOffset { get; set; } = 0;     // 0 = straight onto the catch point (what caught); >0 = flight-5 style entry from beyond the arms
    public bool ApproachReviewed { get; set; }
    public bool ApproachReverted { get; set; }

    /// <summary>Come in on the open side of the chopsticks: aim point out along the arms, CatchOutsideOffset metres at
    /// CatchApproachHeight, shrinking to 0 at 100 m (the last metres are a diagonal entry along the arms).</summary>
    public bool CatchFromOutside { get; set; } = true;
    // 12-13 user: "deberia ir de fuera hacia dentro ... se encendieron los motores y daban a la torre las plumes": 40 m from
    // 2000 m left only ~6 m outside at the ~400 m ignition (lit right over the tower); 25 m from 700 m = ~12 m outside at
    // ignition, carried in along the arms by the burn, straight by ~100 m (the terminal phase starts at ~97 m)
    public double CatchOutsideOffset { get; set; } = 25;
    public double CatchApproachHeight { get; set; } = 700;

    /// <summary>The boostback aims short of the tower, on the open side (user 12-15: "desde fuera hacia dentro"): by the push of the
    /// turn that follows it (m/s along the return, learned from every flight) over the whole fall, plus a margin (m). The grid fins
    /// take out up to ~900 m at 12 km (28 flights).</summary>
    public bool BoosterAimOutside { get; set; } = true;
    public double BoosterTurnPush { get; set; } = 4.31382;
    public double BoosterOutsideMargin { get; set; } = 300;

    /// <summary>After separation the flip starts on the centre 3 for this long (s, clear of the ship), then the other 10
    /// light while it is still turning.</summary>
    public double FlipCenterSeconds { get; set; } = 2.0;

    /// <summary>Roll the booster so its grid fins come down on the chopsticks, from this height above the catch (m).</summary>
    public bool AlignFinsWithArms { get; set; } = true;
    public double FinAlignBelow { get; set; } = 8000;
    /// <summary>... from the vacuum on, as soon as the turn after the boostback is over (12-15), at this rate (deg/s).</summary>
    public bool FinAlignInVacuum { get; set; } = true;
    public double FinAlignRateDeg { get; set; } = 6;
    public double BoosterLandingBurnG { get; set; } = 2.2;   // 2.2 lit at 273 m, 34 m off, no time to centre (13:31)
    public bool BurnGReverted { get; set; }

    /// <summary>The terminal phase starts this far above the height where the booster's bottom reaches the arms (m).</summary>
    public double CatchGateAboveArms { get; set; } = 35;   // 12-13: -25 = terminal 42 m above the catch (3 engines ~8 s before it); -5 = 57 m (07:37 flight: 3 at 58 m, 10.5 s before, caught 0.39 m / 1.5 m along); user "otros 5 segundos antes" -> 35 = ~97 m

    /// <summary>Tower catch descent in the terminal phase: speed onto the arms (m/s) and extra per metre of height.</summary>
    public double CatchTouchdownSpeed { get; set; } = 2.0;
    public double CatchDescentSlope { get; set; } = 0.35;
    public bool CatchDefaultsReviewed { get; set; }

    /// <summary>Super Heavy glide: how hard the grid fins lean towards the tower from high up (x the glide slope
    /// needed to remove the miss in the height left).</summary>
    public double BoosterGlideSlopeGain { get; set; } = 2.0;

    /// <summary>Below this height the grid fins bring the booster over the tower with no sideways speed for the burn (m).</summary>
    public double BoosterFinTerminalHeight { get; set; } = 3000;

    /// <summary>13 -> 3 only within this distance of the catch point (m).</summary>
    public double CenterSwitchLateral { get; set; } = 10;

    /// <summary>Engines-first drag prior x this (KSA's box area gave 0.00098 m2/kg, measured high up ~0.0016).</summary>
    public double BoosterDragPriorScale { get; set; } = 1.6;

    /// <summary>Longest the booster may translate over to the tower at the end (s); propellant still limits it.</summary>
    public double BoosterTranslateSeconds { get; set; } = 60;

    /// <summary>Fastest turn of the commanded belly-flop attitude (deg/s): no jumps for the attitude loop.</summary>
    public double MaxAttitudeRateDeg { get; set; } = 6;

    /// <summary>Belly attitude turn rate above the air (deg/s). The ship's attitude jets are unbalanced in KSA: the 12 s
    /// turn to the entry attitude kicked it ~80 km off its entry (22:55 flight: 7.5 km after the deorbit burn, 87 km after
    /// the turn). The kick scales with the rate: turn slowly, there are ~25 min.</summary>
    public double VacuumAttitudeRateDeg { get; set; } = 0.5;

    /// <summary>Belly-first, engines off, above this dynamic pressure (Pa): the flaps alone hold the attitude and KSA's
    /// attitude control (its RCS) is released; back below 70 % of it. 0 = always both (as on the 23:55 flight; 2500 was
    /// build 81's default, never shown to help in the game).</summary>
    public double RcsOffAboveQ { get; set; } = 0;

    /// <summary>Lift of the ship's hull (x the cross-flow model, KittenJeb.Core.Physics.HullModel); 0 = KSA's own aero, where
    /// bodies do not lift and a ship on its belly cannot glide. With it the entry is steered by bank like the real ship
    /// and the belly flop glides towards the tower.</summary>
    // on from 2026-10-01 night (entry 91): the 23:11 flight showed the ship needs body lift to glide to the tower
    public double HullLift { get; set; } = 1.0;

    /// <summary>A Starship ship in the air keeps KSA's drag box (it no longer follows the flaps' motion).</summary>
    public bool FreezeShipDragBox { get; set; } = true;

    /// <summary>Ship drag prior (belly-on box drag) x this, before the entry measures the real drag (18:52 flight: 0.86 at
    /// 53 deg, 0.90 at 67.6 deg).</summary>
    public double ShipDragPriorScale { get; set; } = 0.88;

    public StarshipRecovery BoosterRecovery { get; set; } = StarshipRecovery.Tower;
    /// <summary>"Recover the booster after stage separation" ticked on every Starship stack unless the pilot unticks it (user 12-17).</summary>
    public bool RecoverBoosterByDefault { get; set; } = true;
    public StarshipRecovery ShipRecovery { get; set; } = StarshipRecovery.Tower;
    /// <summary>Belly-flop angle of attack (deg, 90 = flat).</summary>
    public double BellyFlopAoADeg { get; set; } = 88;
    /// <summary>Entry angle of attack (deg).</summary>
    public double EntryAoADeg { get; set; } = 65;
    /// <summary>Flip time allowance before the landing burn (s).</summary>
    // 12 (was 7): the 00:01 flight's ship needed 9+ s to stand up at 1 % thrust; at 7 s the burn had to push with the nose
    // still 63 deg over and threw the ship 55 m off the tower (the belly flop had brought it to 1.3 m)
    // back to 7 (10-03): with the 13 % engine floor the flip takes 5.2 s; 12 s lit it at 739 m, 32 s of burn and hover
    public double FlipLeadTime { get; set; } = 7;
    /// <summary>Lowest thrust fraction of the ship's engines while lit (one sea-level Raptor at 40 % of three = 0.13, like
    /// the real one and the simulator). KSA lets them idle at 0.5 %: lit right over the tower, the burn plan asked for
    /// almost nothing, the gimbals had no thrust to turn it and the flip took 10-11 s instead of 4-5 s (10-02 flights).</summary>
    public double ShipMinThrottle { get; set; } = 0.13;
    /// <summary>Ship tower catch: the belly flop aims this far from the catch point on the TOWER side of the arms' axis (m),
    /// high above the tower; the flip's kick along the nose (pointed out) carries it out to the catch point. 0 = straight
    /// onto the catch point.</summary>
    public double ShipFlipOffset { get; set; } = 72;   // (12-17: 67 -> 72, eight catches in a row ended the burn 1-15 m out, +6 on average, and waited over the arms)  74 in the drops; the 10-04 02:18 real flight kicked 7 m shorter and hit the tower side (short = tower, long = open air)
    /// <summary>Ship catch, during the flip: most lean across the arms (deg); 0 = as before 12-17 (no limit).</summary>
    public double ShipFlipAcrossLeanDeg { get; set; } = 3;
    /// <summary>Ship mass (t, at the flip) ShipFlipOffset was measured at; the offset scales as (this / mass)^2 (0 = fixed).</summary>
    public double ShipFlipOffsetRefMassT { get; set; } = 195;
    /// <summary>Belly-flop descent speed (m/s, ~1 km up) ShipFlipOffset was measured at (Oct drops: 51); the offset scales as
    /// this / the speed of the fall (0 = fixed).</summary>
    public double ShipFlipOffsetRefSpeed { get; set; } = 51;
    /// <summary>KSA 6067+: vehicles with our flaps / grid fins fly KSA's classic box drag plus our hull lift and flaps (the
    /// physics the catch was tuned on), not KSA's panel aero (supersonic-only for now, even subsonic).</summary>
    public bool ClassicAeroOnOurShips { get; set; } = true;
    /// <summary>KSA destroys a whole vehicle above a g limit that only depends on its size (50 g at 5 m radius, down to
    /// 5 g for anything over 50 m radius). Starship stacks / boosters (vehicles with our flaps or grid fins) get at least
    /// this limit instead (g). 12-12: booster lost at 6.8 g on re-entry in 6067's thinner upper atmosphere.</summary>
    public double StarshipMaxGLoad { get; set; } = 10;
    /// <summary>KSA 6067 comms network: at most this many virtual Starlinks relay as nodes (VirtualComms: neighbour mesh,
    /// solved once a second). 0 = none.</summary>
    public int MaxVirtualCommsNodes { get; set; } = 100000;
    /// <summary>Virtual satellites: a shared position cache (1/8 exact a frame on all cores, the rest extrapolated) and
    /// the sprites drawn on all cores (12-13, towards a million). Off = the exact orbit of every satellite every frame.</summary>
    public bool VirtualFastPath { get; set; } = true;
    /// <summary>Draw the Starlink laser links (each satellite's beam to its next hop home): real ones are infrared and
    /// invisible, these are for the picture.</summary>
    public bool StarlinkLasers { get; set; } = false;   // the real ones are infrared: off = realistic; the STARLINK tab ticks it
    /// <summary>Beams are drawn within this distance of the camera (km), fading out towards it.</summary>
    public double StarlinkLaserRangeKm { get; set; } = 4000;
    /// <summary>At most this many beams a frame.</summary>
    public int StarlinkLaserMax { get; set; } = 2000;
    /// <summary>The beams as thin tubes in the 3D scene (behind nearer vehicles); false = 2D lines over the picture.</summary>
    public bool StarlinkLaser3D { get; set; } = true;
    /// <summary>Three geostationary data relays as NASA TDRS (41 W, 174 W, 85 E): a vehicle in a low orbit always has signal.</summary>
    public bool GeoRelays { get; set; } = true;
    /// <summary>Ship catch: aim the belly flop this far to the side (m, + = up x outward) - it came in ~5 m to the other side.</summary>
    public double ShipFlipAcrossBias { get; set; } = 5;   // the PERFECT drops
    /// <summary>Full offset below this height (m), faded in over the 2 km above.</summary>
    public double ShipFlipOffsetHeight { get; set; } = 6000;
    /// <summary>Below this height above the pad (m) the belly-flopping ship points its nose out along the chopsticks.</summary>
    // 3000: above it the nose follows the miss so the hull glide can steer (locked to the arms from 6 km the glide could
    // not fix a cross-axis miss: 300 m left uncorrected in the 10-03 drop test); a half turn (36 s) still fits below it
    public double ShipFinalHeadingHeight { get; set; } = 3000;
    /// <summary>Below this height (m) the nose lines up with the arms whatever the miss; above it (up to
    /// ShipFinalHeadingHeight) only once the miss across the arms is under 20 m, else it keeps gliding at the miss.</summary>
    public double ShipFinalHeadingLockHeight { get; set; } = 1500;
    /// <summary>Ship belly flop: the nose keeps turning onto the miss from the start of the fall and lines up out along the
    /// chopsticks only once the miss across them is under ShipBellyAcrossTolerance (or the turn would not finish before the
    /// burn) - replaces the ShipFinalHeadingHeight / LockHeight heights. Flat on its belly it is pushed only along its nose.</summary>
    public bool ShipBellyByConvergence { get; set; } = true;
    public double ShipBellyAcrossTolerance { get; set; } = 3;
    /// <summary>Ship catch burn: sideways braking really available at the end of the burn / terminal (m/s2, measured ~2);
    /// the speed towards the catch point is capped so it can turn round and stop on it (0 = off).</summary>
    public double ShipBurnStopBrakeAccel { get; set; } = 2.0;
    /// <summary>Miss across the arms (m) under which the nose may line up with them above ShipFinalHeadingLockHeight. 20 left
    /// the ship ~7 m to one side of the arms at the terminal phase in 6 drop tests in a row (10-03).</summary>
    public double ShipFinalCrossTolerance { get; set; } = 20;   // 5 tried (test 16), back to the test-14 value
    /// <summary>Stop lateral corrections once the arms shut (tried in tests 15-16, off until validated).</summary>
    public bool ShipFreezeLateralInArms { get; set; }
    public double ShipCatchPinsFromTop { get; set; } = 13.6;
    public double ShipCaughtBelow { get; set; } = 0.8;
    public double ShipHullDiameterAtPins { get; set; } = 9.65;
    /// <summary>Ship catch: the catch height (0 m) is this far over the converter's catch point: its pins on the raised landing rails, where ArmsLogic.Bearing has them (1.10). At -0.2 (until 350)
    /// a ship was held with its pins half a metre inside the arms, and they shook it.</summary>
    public double ShipSeatAboveCatchPoint { get; set; } = 1.02;
    /// <summary>A caught ship comes to its seat in the arms by itself: upright, in the middle, its pins on the rails (CatchSeat). Off: held as it was caught.</summary>
    public bool ShipSettlesInArms { get; set; } = true;
    /// <summary>Ship catch: the arms close in only below this height above the catch (m): its aft flaps (lowest ~14 m of the
    /// ship) must be below the arms first. They shut to the hull at CatchCloseHeight (10 m).</summary>
    public double ShipCatchPreCloseHeight { get; set; } = 15;
    /// <summary>Ship catch, powered and upright: flaps this far below their stop (deg) so they can roll it onto the arms.</summary>
    public double ShipFlapRollMargin { get; set; } = 0;   // 18 + roll-only flap allocation: roll stuck 37 deg off (test 8)
    /// <summary>Ship catch: the arms shut (with ShipCatchArmClearance) this far above the pins' catch height (m): late,
    /// so the pins come down onto just-closed arms instead of sliding 10 m between them.</summary>
    public double ShipCatchCloseHeight { get; set; } = 8;
    /// <summary>Ship catch: room left round the hull once caught (m, total) - the arms finish closing.</summary>
    public double ShipCaughtArmClearance { get; set; } = 0.3;
    /// <summary>Ship catch: room round the hull while the arms close in (m, total), before they shut at 5 m.</summary>
    public double ShipCatchPreCloseGap { get; set; } = 8;
    /// <summary>Ship catch: room round the hull (m, total) with the arms open while the ship comes down to them (14 =
    /// the booster's; 22 tried 10-15 when an aft flap was blamed - the ship stopped dead at 37.7 m all the same).</summary>
    public double ShipCatchOpenGap { get; set; } = 14;
    /// <summary>Ship catch roll control: which RCS roll flag turns the ship positively about its nose (+1 RollRight, -1 RollLeft).</summary>
    public double ShipRcsRollSign { get; set; } = 1;
    /// <summary>Ship catch: our own manual RCS roll flags (flip spin brake, fast spins). Off: KSA rolls the ship on its RCS
    /// itself since the roll was handed to the jets (10-04); the manual flags then fought it.</summary>
    public bool ShipManualRcsRoll { get; set; } = true;
    /// <summary>Ship catch: after the flip, roll on our RCS flags while KSA's roll is idle (it rolls only within 15 deg of
    /// its pointing; 10-08 17:44/18:55 drops reached the arms 22-25 deg off).</summary>
    public bool ShipRollWhileKsaIdle { get; set; } = false;
    /// <summary>Ship catch: below this height (m above the catch; the ship's bottom passes the arms at ~36 m) KSA rolls the
    /// ship on its RCS to line the pins up before the arms close. 0 = never.</summary>
    public double ShipRcsRollHeight { get; set; } = 1000;   // 35 (between the arms only) left a real flight 93 deg off
    /// <summary>Ship catch final descent: the target is moved this far towards the tower (m) against the steady outward
    /// drift (caught 2.6-5.5 m out, mean 3.7, over 6 drops).</summary>
    /// <summary>Ship catch burn: while it still has to go out along the arms, keep only this share of the attitude-lag
    /// braking and cover the distance in the burn time left (adapts to the flip's kick, which depends on the mass).</summary>
    public double ShipBurnOutwardLagScale { get; set; } = 0.3;
    /// <summary>Ship catch: in the last part of the belly flop (nose locked along the arms) push a miss across the
    /// chopsticks out on the RCS (the flaps cannot steer across the hull's axis).</summary>
    public bool ShipFinalAcrossTrim { get; set; } = true;
    /// <summary>Ship catch burn: sideways speed limit across the chopsticks (m/s).</summary>
    public double ShipBurnAcrossSpeed { get; set; } = 2.5;
    public double ShipTerminalInset { get; set; } = 0;   // 3.5: it hovered at 25 m, never within the gate of the moved target
    /// <summary>Ship catch terminal phase: estimate and lean against the steady side push the lean model misses (it drifted
    /// 3-6 m outwards, 10-04 drops).</summary>
    public bool ShipLateralBiasObserver { get; set; } = false;
    /// <summary>Ship catch: KSA's roll target is put this many times the missing roll ahead (1 = off), so its slow angle roll
    /// lines the pins up seconds before the arms close.</summary>
    public double ShipRollLeadGain { get; set; } = 1;
    /// <summary>Ship catch: largest extra roll asked of KSA on top of the missing roll (deg).</summary>
    public double ShipRollLeadMaxDeg { get; set; } = 40;
    /// <summary>After the flip the manual RCS roll is used only while spinning faster than this (deg/s); below, KSA's own
    /// roll control (stronger, angle-tracking) holds the pins on the arms.</summary>
    /// <summary>Manual RCS roll also while the pins are more than this off the arms (deg).</summary>
    public double ShipRcsRollAlignDeg { get; set; } = 999;   // 2 (manual RCS roll whenever > 2 deg off) gave endless hover and the ship spinning by the arms (21:4x): off
    /// <summary>Ship catch: the final RCS twist of the pins onto the arms starts this high above the catch (m) - just before
    /// the arms shut (at 5 m), after the centring.</summary>
    public double ShipRollAlignHeight { get; set; } = 0;
    public double ShipRcsRollSpinLimit { get; set; } = 1.5;   // 4 let the flip spin overshoot 25 deg (18:43); 1.5 brakes it to nearly 0 first
    /// <summary>Swing the tower's crew access arm (white) clear (to 1) the first time the tower is seen.</summary>
    public bool AutoRetractCrewArm { get; set; } = true;
    /// <summary>Ship catch: tilt limit of the terminal descent to the arms (deg): upright and steady, no sway.</summary>
    public double ShipTerminalMaxTiltDeg { get; set; } = 0;     // 5 tried (10-03 15:45 runs): worse
    public bool ShipTerminalCentring { get; set; } = true;
    /// <summary>Ship catch: below ShipFinalHeadingLockHeight the flaps steer along the arms only (no bank): the flip then
    /// pitches up straight along them instead of throwing the ship to one side (10-10 drops).</summary>
    public bool ShipLevelBellyForFlip { get; set; } = true;
    /// <summary>Ship catch: arms close progressively with height from ShipCatchPreCloseHeight down.</summary>
    public bool ShipProgressiveArms { get; set; }     // tried 10-03 15:45: worse
    /// <summary>Ship catch: each arm closes centred on the ship's real position across the gap.</summary>
    public bool ShipArmsFollowShip { get; set; } = true;
    /// <summary>Ship catch: centre on the chopsticks with RCS translation below this height above the pins (m).</summary>
    /// <summary>Ship catch: the landing burn ends (terminal phase) this far above the pins' height (m, negative = below it:
    /// part of the body already between the open arms).</summary>
    public double ShipCatchGateAboveArms { get; set; } = 3;   // -10 ended the burn with the lower body between the arms: 10 m off it hit one (17:17)
    /// <summary>Ship catch gate: above ShipCatchEntryHeight (+3 m) above the catch it stops until within
    /// ShipCatchEntryTolerance (m) of the centre of the arms; the arms shut only on a centred ship.</summary>
    /// <summary>Ship catch terminal: position gain scale and sideways speed limit (m/s) - damped, no overshoot.</summary>
    public double ShipTerminalPosGainScale { get; set; } = 0.5;
    public double ShipTerminalLeadScale { get; set; } = 2.0;
    public double ShipCatchLateralSpeed { get; set; } = 2;
    /// <summary>Ship catch: tilt limit of the landing burn (deg) - brakes the flip's sideways kick quickly.</summary>
    /// <summary>Ship catch landing burn: sideways speed (m/s) and braking factor - the burn removes the belly flop's error.</summary>
    public double ShipBurnLateralSpeed { get; set; } = 6;
    public double ShipBurnBrakeFactor { get; set; } = 0.6;
    /// <summary>Ship catch landing burn: braking towards the target at most this x the deceleration that stops right on it
    /// (0 = off) - the full lag-shortened stop 8-13 m short turned the ship back into the tower (10-08).</summary>
    public double ShipBurnBrakeCapScale { get; set; } = 1.5;
    /// <summary>Ship catch landing burn: lean sized for the hard stop's thrust once it starts within the attitude time.</summary>
    public bool ShipBurnLeanForStop { get; set; } = true;
    /// <summary>Ship catch landing burn: in the hard stop, zero-velocity intercept of the target over the time to the gate.</summary>
    public bool ShipBurnStopIntercept { get; set; } = false;
    /// <summary>Ship catch landing burn: lean limit (deg) after the flip until the hard stop - useless at minimum throttle,
    /// harmful once the throttle rises (10-08 19:57).</summary>
    public double ShipBurnFloorLeanMaxDeg { get; set; } = 3;
    /// <summary>Ship catch landing burn: lean asked from the ship's measured sideways response (gimbals + air, learnt in
    /// flight) - false = thrust x sin(lean) alone, as up to 2026-10-08.</summary>
    public bool ShipBurnResponseModel { get; set; } = false;
    public double ShipBurnMaxTiltDeg { get; set; } = 20;   // 35 only shortened the kick 74 -> 64 m and left the pins ~90 deg off (18:04-18:09)
    public bool ShipCatchEntryGate { get; set; } = true;   // safety only: holds above the arms if > ShipCatchEntryTolerance off (perfect runs arrive 3.5-3.8 m: no hold)
    public double ShipCatchEntryHeight { get; set; } = 5;    // above the pins: it holds 3 m higher (~44 m), where the terminal phase starts - no climbing back
    public double ShipCatchEntryTolerance { get; set; } = 4.5;   // 0.7 made every catch hover and swing; 8 m off crashed (real flight / 21:13)
    /// <summary>Ship catch: the arms shut only with the ship at most this far (m) on the TOWER side along the arms -
    /// closing, they pushed a ship 6.2 m in on towards the tower (10-08 17:34). Outwards 8 m is allowed.</summary>
    public double ShipCatchArmsInwardTolerance { get; set; } = 3;
    public bool StarbasePadInTrench { get; set; } = true;

    /// <summary>The Gulf comes as near the towers as in Earth's own height map (2.5 km), without KSA's hills on it (they reach 5.5 km out). Read when the game starts.</summary>
    public bool StarbaseSea { get; set; } = true;
    public bool PlumeGroundFx { get; set; } = true;
    public double PlumeGroundFxScale { get; set; } = 1.0;
    /// <summary>Volumetric particles (smoke, steam) ray-marched at 1/N screen resolution per axis: KSA uses 4 (pixelated,
    /// dark-fringed clouds), 2 = half resolution. Needs a game restart (Game/VolumetricResolution.cs).</summary>
    public int VolumetricParticleDownscale { get; set; } = 4;   // 2 cost 40 -> 17 fps at the pad (10-09)
    /// <summary>Ship catch: the arms shut only with the ship within this (m) across the gap (hull 8.8 m in a 10.4 m gap).</summary>
    public double ShipCatchCloseAcross { get; set; } = 5.4;   // 1.2 kept the arms open while the ship sank 20 m below the catch (10-08 21:18)
    /// <summary>Ship catch gate: roll error (deg) of the pins vs the arms allowed before going in.</summary>
    public double ShipCatchRollTolerance { get; set; } = 3;
    /// <summary>Also hold for the roll (off: holding for the pins' angle made it hover and swing).</summary>
    public bool ShipCatchRollHold { get; set; }
    public bool ShipRcsCentering { get; set; } = false;   // 10-04: with the roll lined up it ran in the last metres and the ship drifted out; only while the roll is within tolerance (it twisted the ship and starved the roll, 17:12)
    public double ShipRcsCenterHeight { get; set; } = 1000;   // the whole landing burn (60 = only the last metres)
    public double ShipRcsCenterGain { get; set; } = 0.5;
    public double ShipRcsCenterMaxSpeed { get; set; } = 1.5;
    /// <summary>Direction of the RCS translation flags for the centring (+1 as mapped, -1 reversed).</summary>
    public double ShipRcsCenterSign { get; set; } = 1;
    /// <summary>Ship catch: after the pins reach the arms the tower lowers it this fast (m/s) for this long (s) - it settles
    /// onto them instead of stopping dead in the air.</summary>
    public double ShipCatchSettleSpeed { get; set; } = 0.5;
    public double ShipCatchSettleTime { get; set; } = 0;     // 1 s tried (test 15), off until validated
    /// <summary>Ship catch descent: extra speed per metre above the arms (m/s per m) on top of ShipCatchTouchdownSpeed.</summary>
    public double ShipCatchDescentSlope { get; set; } = 0.5;
    /// <summary>Ship tower catch: room left round the hull when the arms shut (m, total), less than the catch pins.</summary>
    public double ShipCatchArmClearance { get; set; } = 1.6;   // 0.4 pinched a ship 2 m off-centre for 7 s (10-03 test 6)
    /// <summary>Ship tower catch: speed onto the arms (m/s); plus CatchDescentSlope per metre above them. The real one
    /// (flight 11 return simulation) comes in at ~4 m/s and does not hover.</summary>
    public double ShipCatchTouchdownSpeed { get; set; } = 2.0;   // 4 caught at ~5 m/s: the pilot wants it softer (10-03)
    /// <summary>One-off: flip allowance 12 -> 7 s once the flip is flown on the engines (5.2 s on 10-03).</summary>
    public bool FlipLeadFastReviewed { get; set; }
}

/// <summary>A prepared HLS landing pad (lunar base): name, body and position.</summary>
public sealed class HlsPad
{
    public string Name { get; set; } = "";
    /// <summary>One of the lunar base's pads (BasePads.Sync): replaced from the base each session, never left behind.</summary>
    public bool Base { get; set; }
    public string Body { get; set; } = "Luna";
    public double Lat { get; set; }
    public double Lon { get; set; }
}

/// <summary>A HUD panel's place: its offset from where it is drawn by default (pixels), and locked or free to drag.</summary>
public sealed class HudPanelPlace
{
    public float X { get; set; }
    public float Y { get; set; }
    public bool Locked { get; set; } = true;
}

/// <summary>The colony HUD's panels (GameHud): the resource bar, the build bar, the production / construction panel.</summary>
public sealed class HudLayoutSettings
{
    /// <summary>The player's size on top of the automatic one (screen height / 1000 px): 1 = automatic.</summary>
    public float Scale { get; set; } = 1f;
    public HudPanelPlace Resources { get; set; } = new();
    public HudPanelPlace Build { get; set; } = new();
    public HudPanelPlace Colony { get; set; } = new();
    /// <summary>The panels that open (a machine, a tank, the reactor, research, crew, objectives): where the player dragged each one; none = its own place.</summary>
    public Dictionary<string, HudPanelPlace> Floats { get; set; } = new();
}
