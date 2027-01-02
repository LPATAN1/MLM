namespace KittenJeb.Core.Guidance;

public sealed class LandingSettings
{
    // --- Touchdown ---------------------------------------------------------------------------------
    /// <summary>Vertical speed at contact (m/s, positive number).</summary>
    public double TouchdownSpeed { get; set; } = 1.0;

    /// <summary>Terminal descent: extra sink rate per metre of height above 3 m (m/s per m).</summary>
    public double TerminalDescentSlope { get; set; } = 0.22;

    /// <summary>Thrust-to-weight kept on the engines at the moment of contact, released linearly (0 = cut at contact).</summary>
    public double TouchdownCushionTwr { get; set; } = 0.9;

    /// <summary>Seconds over which the cushion thrust is released after contact.</summary>
    public double TouchdownCushionTime { get; set; } = 1.5;

    /// <summary>Maximum horizontal speed in the last ~12 m before touchdown (m/s).</summary>
    public double MaxLateralSpeed { get; set; } = 6.0;

    /// <summary>
    /// Maximum horizontal speed while walking over to the target higher up (landing burn end, translation at
    /// the terminal gate), m/s. Separate from the touchdown limit so a cautious touchdown setting does not make
    /// the vehicle crawl sideways for minutes.
    /// </summary>
    public double ApproachLateralSpeed { get; set; } = 6.0;

    /// <summary>Height above the pad where the landing burn hands over to the terminal descent (m).</summary>
    public double GateHeight { get; set; } = 40.0;

    /// <summary>Descent speed through the gate (m/s).</summary>
    public double GateSpeed { get; set; } = 6.0;

    /// <summary>Hover before the final descent (only if the engines can throttle below hover).</summary>
    public bool HoverEnabled { get; set; } = false;

    public double HoverHeight { get; set; } = 25.0;

    /// <summary>Maximum seconds spent hovering/translating before descending anyway.</summary>
    public double HoverMaxTime { get; set; } = 25.0;

    /// <summary>Horizontal distance to the target accepted for the final vertical descent (m).</summary>
    public double PositionTolerance { get; set; } = 2.0;

    /// <summary>Tower catch: height above the catch point where the vehicle starts passing between the arms (m, 0 =
    /// no tower) and how well centred it must be to go below it (m). Above it, it holds and centres first.</summary>
    public double CatchEntryHeight { get; set; } = 0;
    public double CatchLateralTolerance { get; set; } = 1.0;
    /// <summary>Booster into the arms: steered from where it will be once what is already ordered has happened (LagSteering), in the landing burn and down between the arms.</summary>
    public bool SteerAhead { get; set; }
    /// <summary>Steering ahead: metres its middle is thrown the other way per radian of lean, while the engines at its foot swing it over (inertia / (mass x arm of the engines); B33 with 517 t: 12 - 14 m).</summary>
    public double SwingArm { get; set; } = 13;

    /// <summary>Extra height added to the measured leg offset (m).</summary>
    public double ExtraBottomOffset { get; set; } = 0.0;

    // --- Landing burn ------------------------------------------------------------------------------
    /// <summary>
    /// Fraction of available thrust kept in reserve when choosing the ignition point (0.2 = light when the
    /// ideal burn needs 80 % of max thrust). Larger = earlier, gentler, more fuel.
    /// </summary>
    public double BurnMargin { get; set; } = 0.2;

    /// <summary>
    /// Largest thrust acceleration the landing burn is planned with (in g). Keeps powerful stages from waiting
    /// until the last moment and braking violently; the burn starts earlier and lasts longer.
    /// </summary>
    public double MaxBrakingG { get; set; } = 3.0;

    /// <summary>Seconds of engine spool-up/ignition latency to anticipate.</summary>
    public double IgnitionLeadTime { get; set; } = 0.6;

    /// <summary>Starship ship: fall belly-first through the atmosphere (flaps), flip and land. Set by the STARSHIP
    /// module for a ship with flaps.</summary>
    public bool BellyFlop { get; set; }

    /// <summary>Belly-first angle of attack at hypersonic speed (deg, nose above the velocity).</summary>
    public double EntryAoADeg { get; set; } = 65.0;

    /// <summary>Starship: engine corrections before entry only for misses beyond this (m); smaller ones are the drag
    /// modulation's job (the smallest Raptor impulse moves the impact by ~100 km).</summary>
    public double BellyBurnCorrectionMiss { get; set; } = 400_000;

    /// <summary>Least entry angle of attack the drag modulation may fly (deg): less drag, longer range.</summary>
    public double EntryMinAoADeg { get; set; } = 40.0;

    /// <summary>Most entry angle of attack the drag modulation may fly at hypersonic speed (deg). 90 only comes with
    /// the belly flop at low speed (with the velocity horizontal, 90 would stand the ship up broadside).</summary>
    public double EntryMaxAoADeg { get; set; } = 80.0;

    /// <summary>Drag of the body nose-first relative to belly-first (KSA box: nose face vs belly face).</summary>
    public double BellyNoseDragRatio { get; set; } = 0.08;   // measured in KSA (flight recorder, clean V3 entry: 0.081)

    /// <summary>Below this altitude the drag modulation stops and the belly flop takes over (m).</summary>
    public double DragModulationMinAltitude { get; set; } = 18_000;

    /// <summary>Air speed (m/s) below which the drag modulation stops (the belly-flop attitude is flown).</summary>
    public double DragModulationMinSpeed { get; set; } = 500;

    /// <summary>Below this air speed (m/s) the drag modulation refines on the angle flown now (regula falsi) instead of
    /// a straight line between its two ends.</summary>
    public double DragModulationRefineSpeed { get; set; } = 99999;

    /// <summary>Angle of attack of the subsonic belly flop (deg): 90 = nose horizontal.</summary>
    public double BellyFlopAoADeg { get; set; } = 88.0;
    /// <summary>Landing burn: brake at once when stopping at the gate needs more than this share of the thrust (0 = off).</summary>
    public double StopReserveFraction { get; set; } = 0.5;

    /// <summary>Airspeeds between which the attitude goes from the entry AoA to the belly-flop AoA (m/s).</summary>
    public double BellyAoAHighSpeed { get; set; } = 1500.0;
    public double BellyAoALowSpeed { get; set; } = 1100.0;

    /// <summary>No landing burn while the air decelerates the vehicle harder than this (in g): through the entry pulse
    /// the structural limit leaves no room for thrust, the stop prediction said "cannot stop" and a Super Heavy lit up
    /// at 24 km / 1128 m/s / 36 kPa and broke up. The air slows it more than the engines could meanwhile.</summary>
    public double IgnitionMaxDragG { get; set; } = 0;   // off; Super Heavy: 2 (set by LAND)

    /// <summary>Starship: no flip / landing burn above this airspeed (m/s) - the belly flop brings it down to ~50-100 m/s.</summary>
    public double BellyIgnitionMaxSpeed { get; set; } = 300.0;

    /// <summary>Thin air (Mars; set by ThinAir.Tune): the landing burn starts fast and shallow, so the glide aims beyond the landing place by
    /// what the burn will stop short, and the burn starts as soon as a straight brake only just stops above the gate.</summary>
    public bool BurnAhead { get; set; }

    /// <summary>Time the flip from belly to engines-down takes; the landing burn is started this much earlier (s).</summary>
    public double FlipLeadTime { get; set; } = 12.0;

    /// <summary>
    /// Belly-flop ships: the most sideways acceleration the engines may give while the ship is still turning upright
    /// for the landing burn (m/s2; 0 = only the cos share). Scales by itself with mass and thrust: a heavy ship never
    /// reaches it, a light one (Starlink missions come back with little propellant) no longer flips 60 m/s out.
    /// </summary>
    public double FlipSideAccelMax { get; set; } = 4.0;

    /// <summary>Maximum thrust tilt from vertical near the ground (deg).</summary>
    public double MaxTiltDeg { get; set; } = 20.0;

    /// <summary>Maximum thrust tilt while the landing burn cancels large horizontal velocity (deg).</summary>
    public double BurnMaxTiltDeg { get; set; } = 60.0;

    public double MinThrottle { get; set; } = 0.0;
    public double MaxThrottle { get; set; } = 1.0;

    public bool AutoLandingBurn { get; set; } = true;

    /// <summary>Extra height kept above the gate when deciding the ignition (m).</summary>
    public double IgnitionSafetyHeight { get; set; } = 10.0;

    /// <summary>
    /// If the landing burn cannot reach the target, land where the vehicle can stop instead of crashing
    /// while trying. Highly recommended.
    /// </summary>
    public bool AllowRetarget { get; set; } = true;

    // --- Boostback / corrections -------------------------------------------------------------------
    public bool AutoBoostback { get; set; } = true;

    /// <summary>Predicted miss above which a boostback is flown (m).</summary>
    public double BoostbackThreshold { get; set; } = 1500.0;

    /// <summary>Boostback ends when the predicted miss is below this (m).</summary>
    public double BoostbackTolerance { get; set; } = 60.0;

    public double BoostbackMaxThrottle { get; set; } = 1.0;

    /// <summary>Super Heavy: turn for the boostback with the (centre) engines lit and gimballing, as the real booster
    /// does after hot staging, instead of waiting for its RCS to line it up.</summary>
    public bool EngineFlip { get; set; }

    /// <summary>Throttle of the engines during that turn (their gimbal gives the torque).</summary>
    public double EngineFlipThrottle { get; set; } = 0.4;

    /// <summary>
    /// Aim point bias along track (m). Negative = aim short of the pad (safer: the landing burn walks the
    /// vehicle onto the pad instead of over it). Real boosters aim slightly offshore for the same reason.
    /// </summary>
    public double BoostbackAimBias { get; set; } = 0.0;

    /// <summary>Delta-v always kept for the landing burn (m/s). The real reserve is max(this, estimate).</summary>
    public double MinLandingReserveDv { get; set; } = 250.0;

    public bool CoastCorrections { get; set; } = true;

    /// <summary>Trim small predicted misses during the coast with RCS translation instead of lighting the engines.</summary>
    public bool RcsCorrections { get; set; } = true;

    /// <summary>Largest correction handed to the RCS (m/s); bigger ones are engine burns.</summary>
    public double RcsCorrectionMaxDv { get; set; } = 15.0;

    /// <summary>Predicted miss above which the RCS starts trimming (m).</summary>
    public double RcsTrimMiss { get; set; } = 15.0;

    /// <summary>No RCS trims below this height (m): the landing burn walks the rest.</summary>
    public double RcsCorrectionMinHeight { get; set; } = 1500.0;

    /// <summary>A boostback / correction burn stops when what is left is below this (m/s) and the RCS finishes it.</summary>
    public double RcsHandoffDv { get; set; } = 2.0;

    /// <summary>Measured fin efficiency below which the glide is given up (0 = never: keep steering on the fins).</summary>
    public double FinGlideMinEfficiency { get; set; } = 0.4;

    /// <summary>With FinGlideMinEfficiency 0 (Super Heavy): the side force of a tilted body before it has been measured,
    /// +1 towards the side the nose leans to, -1 away from it (what KSA's booster does).</summary>
    public double FinTiltPriorSign { get; set; } = -1;

    /// <summary>Above the air after the boostback, hold the engines-down entry attitude (local vertical) instead of
    /// following retrograde through the apogee (a 150 deg swing whose RCS pushes cost the booster kilometres).</summary>
    public bool HoldEntryAttitudeInVacuum { get; set; } = false;

    /// <summary>Super Heavy glide: lateral acceleration asked for = this x g x miss / height left (the glide slope a
    /// lean gives in dense air is ~ a_lat / g). 0 = time-based law only.</summary>
    public double FinGlideSlopeGain { get; set; } = 0;

    /// <summary>Below this height (m; blended in from 1.5x) the fins steer to arrive over the target with no sideways speed
    /// at the ignition height, instead of aiming the ballistic impact. 0 = off.</summary>
    public double FinTerminalHeight { get; set; } = 0;

    /// <summary>Powered phases count the body's lean side force (Super Heavy: against the lean).</summary>
    public bool LeanCompensation { get; set; } = true;

    /// <summary>Seconds before the landing burn over which the fins' lean fades out, so it lights upright (0 = off).</summary>
    public double FinUprightLead { get; set; } = 0;

    /// <summary>Predicted miss above which a coast correction burn is flown (m).</summary>
    public double CorrectionThreshold { get; set; } = 150.0;

    public double CorrectionMaxThrottle { get; set; } = 0.5;

    /// <summary>Misses larger than this are a boostback's job, not a coast correction's (m).</summary>
    public double MaxCorrectionMiss { get; set; } = 25_000.0;

    /// <summary>No corrections below this altitude above the pad (m); the landing burn takes over.</summary>
    public double CorrectionMinHeight { get; set; } = 2500.0;

    /// <summary>Above this dynamic pressure (Pa) a correction whose turn stops making progress for 6 s is abandoned: a long
    /// booster cannot swing sideways in dense air (it stays broadside and drifts away); fins and the landing burn take over.</summary>
    public double CorrectionMaxQ { get; set; } = 2500.0;

    /// <summary>A correction that has not managed to point its burn within this time is abandoned (s).</summary>
    public double CorrectionTurnTimeout { get; set; } = 30.0;

    /// <summary>Burn only once pointing within this angle of the command (deg).</summary>
    public double AlignToleranceDeg { get; set; } = 8.0;

    // --- Grid fins ---------------------------------------------------------------------------------
    /// <summary>Largest angle of attack the grid fins may trim the booster to for steering (deg).</summary>
    public double FinMaxTiltDeg { get; set; } = 15.0;

    /// <summary>Steering gain on the predicted miss (2 = exactly cancel it with constant acceleration).</summary>
    public double FinSteeringGain { get; set; } = 2.5;

    /// <summary>Glide gain of a belly-flopping Starship (its lateral drift is limited by the drag of the fall).</summary>
    public double BellyGlideGain { get; set; } = 25;

    /// <summary>Belly-flop ship: height (m) by which the flaps must have taken the miss out (below it the ship falls flat
    /// and cannot drift); 0 = spread over the whole fall.</summary>
    public double BellyGlideEndAltitude { get; set; } = 20_000;

    /// <summary>Gain of that law: lateral acceleration = gain x miss / (time to BellyGlideEndAltitude)^2.</summary>
    public double BellyGlideEndGain { get; set; } = 3;

    /// <summary>Time constant (s) of the measured lift over drag of a belly-flopping ship.</summary>
    public double LiftLearnTau { get; set; } = 10;

    /// <summary>Give the entry predictor the flap lift measured in flight (per 5 deg of angle of attack).</summary>
    public bool LearnFlapLift { get; set; } = true;

    /// <summary>Belly-flop ship falling flat: yaw rate (deg/s) to put the remaining miss across the ship, where its flaps
    /// can push it; 0 = keep the heading it came in with.</summary>
    public double BellyFallYawRateDeg { get; set; } = 0;

    /// <summary>Belly-flop ship: turn to the entry-interface attitude right after the deorbit burn (once) and drift in it,
    /// trimming the turn's kick on the RCS with time to spare; false = turn DriftLeadTime before the air.</summary>
    public bool EarlyEntryAttitude { get; set; } = true;

    /// <summary>RCS entry trim only for an along-track miss above this (m): smaller ones are the drag modulation's.</summary>
    // 20 km as on the 23:55 flight (best one); 5 km came with the 2-axis trims of build 81 (01:51: worse)
    public double EntryTrimMinMiss { get; set; } = 20_000;

    /// <summary>RCS entry trim also across the track (above EntryTrimMinCross). Off: in the game the cross-track pulses
    /// made the miss grow twice (22:21, 01:51); along-only pulses worked (23:55, 00:35).</summary>
    public bool EntryTrimCrossTrack { get; set; } = false;

    /// <summary>RCS entry trim across the track above this cross-track miss (m) (only with EntryTrimCrossTrack).</summary>
    public double EntryTrimMinCross { get; set; } = 1_000;

    /// <summary>Most delta-v (m/s) the RCS entry trim may fire in total (the jets push dirty in KSA).</summary>
    // 6 m/s: 22:55 it made things worse (fast turn, kick still going), 23:55 it took -406 km to 1.5 km after a slow turn
    public double EntryTrimMaxDv { get; set; } = 6;

    /// <summary>Belly-flop ship above the air: no engine correction while the RCS trim could still take the miss
    /// ("RCS first", build 81). Off = as on the 23:55 flight: the engine corrects big misses, the RCS trims after the turn.</summary>
    public bool EntryRcsFirst { get; set; } = false;

    /// <summary>Belly-flop ship out of the air (q &lt; 1 Pa): keep the drag the plan was made with instead of following
    /// KSA's drag box, which changes whenever the flaps move.</summary>
    public bool FreezeVacuumDrag { get; set; } = true;

    /// <summary>Belly-flop ship: learn the real drag from this dynamic pressure (Pa) on (others: 150 Pa).</summary>
    public double DragLearnMinQ { get; set; } = 20;

    /// <summary>Belly-flop ship: flap lift over drag assumed at 35-70 deg of angle of attack until measured (game 18:52:
    /// 0.02-0.03; earlier flights 0.04-0.05).</summary>
    // 0.025 (the game) made the sim land 13-74 km short (its flaps lift less): measured early instead (LiftLearnMinQ)
    public double FlapLiftPrior { get; set; } = 0;

    /// <summary>Belly-flop ship: learn the flaps' lift from this dynamic pressure (Pa) on.</summary>
    public double LiftLearnMinQ { get; set; } = 40;

    /// <summary>Belly-flop ship with hull lift (the host gives <c>HullLiftOverDrag</c>): steer the hypersonic entry with
    /// the lift like the real Starship / Shuttle. Its up part sets the range, its side part the cross-track: the bank
    /// rolls it about the air velocity, and a higher angle of attack (towards 90) gives less of it when less is needed.</summary>
    public bool BankSteering { get; set; } = true;

    /// <summary>Thin air: most thrust (share) the landing burn's flip may turn the ship over with; what it takes grows with the air's pressure. 0 = the engines at their least.</summary>
    public double ThinFlipThrottle { get; set; } = 0.5;
    /// <summary>Thin air, a free landing: this near the place (m) and low, it only takes the sideways speed away. Chasing the last 4 m on Mars
    /// it swung from side to side and touched at 2.2 m/s across, then slid 12 m on its legs (S93, 01-01-2027). 0 = to the metre.</summary>
    public double ThinStillWithin { get; set; } = 10;
    /// <summary>1/s: how hard the sideways speed is taken away there; the ship takes more than a second to lean.</summary>
    public double ThinStillGain { get; set; } = 0.35;
    /// <summary>How far ahead (times the time it takes to lean) it looks at its own sideways speed.</summary>
    public double ThinLead { get; set; } = 0.4;
    /// <summary>The same in the landing burn, for the place, the speed and the time left together.</summary>
    public double ThinAhead { get; set; } = 0.4;

    /// <summary>Thin air, on its own legs: from this height (m) it comes down slowly, SoftSpeed there and SoftTouch at the ground, engines on until a foot feels it (user 01-01-2027:
    /// "muchisimo más lento y controlado al menos en los ultimos segundos": it passed 10 m at 9 m/s, shut down 0.7 m up and hit at 2.8). 0 = a last stop straight to the ground.</summary>
    public double SoftHeight { get; set; } = 10;
    public double SoftSpeed { get; set; } = 2.5;
    public double SoftTouch { get; set; } = 0.5;
    /// <summary>The least throttle of those seconds: with one Raptor's 40 % (0.13 of the three) a ship with its tanks nearly empty weighs less on Mars than it is pushed, and cannot come down slowly.</summary>
    public double SoftFloor { get; set; } = 0.04;

    /// <summary>Range of the up share of the lift the entry may use: 1 = all up (longest), below 0 = partly down
    /// (shortest). The plan takes the middle, for margin both ways.</summary>
    public double BankCosMin { get; set; } = -0.3;
    public double BankCosMax { get; set; } = 1.0;
    /// <summary>The up share the entry is planned with; 0 = the middle of the two. Straight in from another planet: 0.7, what is left over brings a long arrival down and the ship stops higher.</summary>
    public double BankCosPlan { get; set; }

    /// <summary>Highest angle of attack (deg) the lift steering may fly to shed lift it does not need.</summary>
    public double LiftSteerMaxAoADeg { get; set; } = 85;

    /// <summary>Most bank rate (deg/s) the entry lift steering commands.</summary>
    public double BankRateDeg { get; set; } = 5;

    /// <summary>Hull lift, falling on the belly: most tilt (deg) of the glide (the hull lifts best near 50-60 deg of angle
    /// of attack, 30-40 deg off the flat belly).</summary>
    public double HullGlideMaxTiltDeg { get; set; } = 40;

    /// <summary>Learn the hull lift in flight (scale on the model). Off: in the game the model is exact.</summary>
    public bool LearnHullLift { get; set; } = false;

    /// <summary>Hull lift, falling on the belly: yaw rate (deg/s) that turns the nose along the miss (the hull lifts when
    /// it pitches).</summary>
    public double HullGlideYawRateDeg { get; set; } = 5;

    /// <summary>Waiting for a deorbit window: turn to the burn attitude only this long (s) before it (drifting before).</summary>
    public double DeorbitTurnLead { get; set; } = 150;

    /// <summary>Belly-flop ship: altitude (m) its entry is timed from (and below which it steers in the air); capped by
    /// the atmosphere top.</summary>
    public double EntryInterfaceAltitude { get; set; } = 120_000;

    /// <summary>Belly-flop ship above the air: engine correction burn for a predicted miss above this (m)...</summary>
    public double BellyVacuumCorrectionMiss { get; set; } = 60_000;

    /// <summary>... when at least this long (s) is left before the entry interface (burn + slow turn back).</summary>
    public double BellyVacuumCorrectionLead { get; set; } = 300;

    /// <summary>... or for a cross-track miss above this (m): little flap authority across, cheap for an engine.</summary>
    public double BellyVacuumCorrectionCross { get; set; } = 1_500;

    /// <summary>Belly-flop ship: once the entry trim is done, no more engine corrections and no turns - it drifts in its
    /// entry attitude down to the entry interface and the drag modulation takes the rest.</summary>
    public bool NoCorrectionAfterTrim { get; set; } = true;

    /// <summary>Belly-flop ship: the deorbit burn aims this far (m) short of the target, so that the entry trim (RCS, which
    /// in the entry attitude can only push forward) takes the rest. 0 = aim at the target.</summary>
    public double DeorbitAimShort { get; set; } = 150_000;

    /// <summary>Plan the deorbit and the coast corrections of a belly-flop ship at the middle of the entry's drag range.</summary>
    public bool PlanAtNominalEntryAoA { get; set; } = true;

    /// <summary>That planning angle of attack (deg); 0 = the middle of the drag range.</summary>
    public double NominalEntryAoADeg { get; set; } = 0;

    /// <summary>Fastest change of the commanded belly-flop angle of attack (deg/s).</summary>
    public double BellyAoARate { get; set; } = 3;

    /// <summary>Starship: light the landing burn early enough to walk to the target when the glide leaves more than
    /// this lateral miss (m).</summary>
    public double BellyDivertMinMiss { get; set; } = 250;

    /// <summary>How far ahead (s) the divert-aware ignition checks that the target stays reachable.</summary>
    public double BellyDivertCheckAhead { get; set; } = 2.0;

    /// <summary>Tower catch: never divert to a reachable point elsewhere; light early enough to walk the lateral
    /// error over to the target on the engines (the booster once came down 167 m beside the tower).</summary>
    public bool WalkToTarget { get; set; }

    /// <summary>Largest tilt of the Starship landing-burn walk (deg).</summary>
    public double WalkMaxTiltDeg { get; set; } = 35;

    /// <summary>Powered walk: fastest sideways speed (m/s) and the share of the tilt-limit acceleration the braking is
    /// planned with (the rest is margin: drag, a weaker engine set, the turn to the other side).</summary>
    public double WalkMaxSpeed { get; set; } = 25;
    public double WalkBrakeFraction { get; set; } = 0.5;

    /// <summary>Waits in orbit longer than this (s) are spent drifting (no attitude hold, no RCS): the vehicle turns
    /// to the burn / entry attitude only this long before it.</summary>
    public double DriftLeadTime { get; set; } = 420;

    /// <summary>Most delta-v (m/s) a deorbit burn may add to the retrograde part to fix the target's offset from the
    /// orbital plane; a pass that would need more is skipped for a closer one.</summary>
    public double DeorbitMaxCrossTrackDv { get; set; } = 150;
    /// <summary>Cross-track distance a deorbit burn moves the entry per m/s across the track (m): 266.6 km for 346 m/s
    /// in the game (10-04 02:09), with a 10 % margin.</summary>
    public double DeorbitCrossTrackPerDv { get; set; } = 690;
    /// <summary>How far ahead the next reachable deorbit pass is searched (s).</summary>
    public double DeorbitPassHorizon { get; set; } = 48 * 3600;
    /// <summary>What an hour of waiting in orbit is worth (m/s) when the deorbit pass is chosen: the cheapest pass in
    /// cross-track m/s plus this per hour (the pilot: 1 m/s = 1 h for the rendezvous, 10-20).</summary>
    public double DeorbitWaitDvPerHour { get; set; } = 1;

    /// <summary>With delta-v to spare the cross-track budget grows to what is left after the retrograde part and this
    /// much kept for the entry and landing (m/s; 0 = fixed DeorbitMaxCrossTrackDv). 2026-09-30: a ship in orbit with
    /// 1590 m/s skipped every pass 280-680 km off the track (budget 150) and waited until it fell in.</summary>
    public double DeorbitLandingKeepDv { get; set; } = 600;

    /// <summary>Upper bound of that grown cross-track budget (m/s).</summary>
    public double DeorbitMaxCrossTrackDvSpare { get; set; } = 3000;   // 600 skipped a 1006 km pass with 1740 m/s on board (10-04): the pilot prefers to spend it

    // --- Entry burn --------------------------------------------------------------------------------
    public bool AutoEntryBurn { get; set; } = true;

    /// <summary>Entry burn starts below this altitude (m above mean radius) ...</summary>
    public double EntryBurnAltitude { get; set; } = 45_000.0;

    /// <summary>... if the airspeed exceeds this (m/s).</summary>
    public double EntryBurnSpeedLimit { get; set; } = 1100.0;

    /// <summary>Entry burn stops at this airspeed (m/s).</summary>
    public double EntryBurnTargetSpeed { get; set; } = 800.0;

    public double EntryBurnThrottle { get; set; } = 1.0;

    // --- Deorbit -----------------------------------------------------------------------------------
    /// <summary>Periapsis height (fraction of atmosphere height, or metres below surface when airless) for deorbit.</summary>
    public double DeorbitPeriapsisFraction { get; set; } = 0.3;

    /// <summary>Periapsis height above the highest terrain for airless deorbits (m).</summary>
    public double DeorbitPeriapsisAirless { get; set; } = 12_000;

    // --- Prediction --------------------------------------------------------------------------------
    /// <summary>Seconds between full trajectory predictions.</summary>
    public double PredictionInterval { get; set; } = 0.5;

    /// <summary>Initial guess for drag area / mass (m^2/kg) before it is measured in flight.</summary>
    public double DefaultBallisticCoefficient { get; set; } = 3.0e-4;

    public LandingSettings Clone() => (LandingSettings)MemberwiseClone();
}
