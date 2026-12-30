using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BepuPhysics;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static class Tower
{
    internal sealed class ClipInfo
    {
        public string Clip = "";
        public string[] Modules = Array.Empty<string>();
        public double MaxExtension;
    }

    internal sealed class CatchInfo
    {
        public double[] ArmFrac = Array.Empty<double>();
        public double[] Gap = Array.Empty<double>();
        public double3[] Center = Array.Empty<double3>();
        public double3 Trolley;
    }

    internal sealed record Still(Part Mount, GroundCrew.GPose At);

    internal sealed class State
    {
        public bool Ground;
        public bool Anchored;
        public Part? Mechazilla;
        public double LastCheck = double.NegativeInfinity;
        public int PartCount = -1;
        public volatile bool AnchorPhysics;
        // time warp with nothing happening: parked on rails (Landed), no physics at all (physics thread obeys)
        public volatile bool Park;
        public bool ParkLogged;
        // hard pin (physics thread): the anchored pose in the bubble frame, turned with the planet every step
        public bool HasPin;
        public double3 PinPos;
        public double UprightLog = double.NegativeInfinity, GroundR = double.NaN, GroundRAt = double.NegativeInfinity;
        public int Uprights;
        /// <summary>Where the mount stands, imposed at the end of every step while the arms work or time is accelerated; the most a step had moved it (m).</summary>
        public volatile Still? Level;
        /// <summary>Its arms work while it is on rails (warp): a clip running does not wake it.</summary>
        public volatile bool Crane;
        public Still? LevelAt;
        public double Shook;
        public int Steps;
        public double3 PinCom;                     // the centre of mass the pin was taken for (assembly)
        public System.Numerics.Quaternion PinRot;
        public WeakReference<Vehicle>? Self;
        public Part? Mount;
        public Vehicle? Rider;                     // the caught vehicle parked with it for time warp
        public double FreefallLogged = double.NegativeInfinity;
        public double HomeLogged = double.NegativeInfinity;
        public double PinRadius = double.NaN;      // height the pin is taken at (a pad with no ground under it), NaN = as it stands
        public double AnchoredAt = double.NegativeInfinity;
        public bool TrolleyPreset, PresetLogged;
        public double Push = double.NaN, PushSeen = double.NaN;
        public bool PushBooster;
        public double ClipSig = double.NaN;      // sum of the Mechazilla clip positions last frame
        public int RefreshTail;
        public bool CrewArmRetracted;
        public Sequence? Seq;
    }

    /// <summary>After a catch: hold, lower the vehicle onto the launch mount, let go, raise the arms back.</summary>
    internal sealed class Sequence
    {
        public required Vehicle Held;
        public double BottomOffset;
        public double Diameter;
        public int Stage;                   // 1 hold, 2 lower, 3 release, 4 raise
        public double T0;
        public double CatchTrolley;
        public double LastTick = double.NaN;
        public string Status = "";
        public bool DiagLogged;
        public double SettleGap;            // pins still above the arms when caught (m): lowered onto them, then held
        public double StillSince = double.NaN;   // settling: resting on the lowered rails since
        public double HoldAt = double.NaN;       // pinned since
        public double ShutL = double.NaN, ShutR = double.NaN;   // the arms as they shut on it
        public double LiftRef = double.NaN, HeightRef;          // where the carriage and the vehicle stood when it began to ride with it
        public bool ByOrigin;                                   // HeightRef is of its assembly's origin (366), not of its centre of mass, which moves as its tanks are emptied
        public double ComUp = double.NaN;                       // its centre of mass over that origin when BottomOffset was read
        public bool Riding;                       // settling: let go onto the rails, riding them down    // settling: where the landing rails are sent (1 up, 0 down)
    }

    private static Dictionary<string, Dictionary<string, ClipInfo>>? _clips;
    private static Dictionary<string, CatchInfo>? _catch;
    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    private static readonly List<WeakReference<Vehicle>> Towers = new();
    public static bool Hooked { get; private set; }

    private static readonly string[] GroundPrefixes = { "KJGSE_" };

    /// <summary>Clips of packs converted before our own names (12-17: tools/tower/names.py), read as ours.</summary>
    private static readonly Dictionary<string, string> OldClips = new()
    {
        ["MechazillaLeft"] = "ArmLeft", ["MechazillaRight"] = "ArmRight", ["MechazillaTrolleys"] = "Lift", ["MechazillaPushers1"] = "Pushers",
        ["LandingRails"] = "Rails", ["Stabilizers"] = "Stays",
    };

    private static void Load()
    {
        if (_clips != null) return;
        _clips = new Dictionary<string, Dictionary<string, ClipInfo>>();
        _catch = new Dictionary<string, CatchInfo>();
        string dllDir = Path.GetDirectoryName(typeof(Tower).Assembly.Location) ?? ".";
        string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "anims.json");
        try
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var part in doc.RootElement.EnumerateObject())
            {
                var map = new Dictionary<string, ClipInfo>();
                foreach (var clip in part.Value.EnumerateObject())
                {
                    if (clip.Name == "_catch")
                    {
                        var ci = new CatchInfo();
                        var fr = new List<double>();
                        var gp = new List<double>();
                        var ct = new List<double3>();
                        foreach (var row in clip.Value.GetProperty("arms").EnumerateArray())
                        {
                            var r = new List<double>();
                            foreach (var x in row.EnumerateArray()) r.Add(x.GetDouble());
                            if (r.Count < 5 || r[0] < 0.04) continue;      // arm position 0 is a degenerate pose
                            fr.Add(r[0]);
                            gp.Add(r[1]);
                            ct.Add(new double3(r[2], r[3], r[4]));
                        }
                        var t = clip.Value.GetProperty("trolley");
                        ci.Trolley = new double3(t[0].GetDouble(), t[1].GetDouble(), t[2].GetDouble());
                        ci.ArmFrac = fr.ToArray();
                        ci.Gap = gp.ToArray();
                        ci.Center = ct.ToArray();
                        _catch[part.Name] = ci;
                        continue;
                    }
                    var mods = new List<string>();
                    foreach (var m in clip.Value.GetProperty("modules").EnumerateArray()) mods.Add(m.GetString() ?? "");
                    string cn = OldClips.GetValueOrDefault(clip.Name, clip.Name);
                    map[cn] = new ClipInfo
                    {
                        Clip = cn,
                        Modules = mods.ToArray(),
                        MaxExtension = clip.Value.TryGetProperty("maxExtension", out var me) && me.ValueKind == JsonValueKind.Number ? me.GetDouble() : 0,
                    };
                }
                _clips[part.Name] = map;
            }
            Log.Info($"tower: animations of {_clips.Count} tower part(s), catch geometry for {_catch.Count}");
        }
        catch (Exception ex)
        {
            Log.Warn($"tower: could not read {path}: {ex.Message}");
        }
    }

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? editorAnim = AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.EditorUpdateModules));
            if (editorAnim != null)
                harmony.Patch(editorAnim, prefix: new HarmonyMethod(typeof(Tower), nameof(EditorAnimPrefix)));
        }
        catch (Exception ex)
        {
            Log.Warn($"tower: editor animation sync not hooked: {ex.Message}");
        }
        try
        {
            MethodInfo? simulate = AccessTools.Method(typeof(ConstraintSim), "Simulate");
            if (simulate == null)
            {
                Log.Warn("tower: ConstraintSim.Simulate not found - towers will not be anchored");
                return;
            }
            harmony.Patch(simulate, prefix: new HarmonyMethod(typeof(Tower), nameof(SimulatePrefix)));
            var endFrame = AccessTools.Method(typeof(PhysicsBubble), "FullPhysicsEndFrame");
            if (endFrame != null && BubbleStates != null) harmony.Patch(endFrame, prefix: new HarmonyMethod(typeof(Tower), nameof(EndFramePrefix)), postfix: new HarmonyMethod(typeof(Tower), nameof(EndFramePostfix)));
            else Log.Warn("tower: PhysicsBubble.FullPhysicsEndFrame not found - a pad clear of the ground may count as flying");
            var split = AccessTools.GetDeclaredMethods(typeof(Vehicle)).Find(q => q.Name == "Split" && q.GetParameters().Length > 0 && q.GetParameters()[0].ParameterType == typeof(Part.Connection));
            if (split != null) harmony.Patch(split, prefix: new HarmonyMethod(typeof(Tower), nameof(SplitPrefix)), postfix: new HarmonyMethod(typeof(Tower), nameof(SplitPostfix)));
            else Log.Warn("tower: Vehicle.Split not found - the rocket may leave the mount with a sideways push");
            Hooked = true;
            MethodInfo? compute = AccessTools.Method(typeof(PhysicsStates), "ComputeDerivatives", new[]
            {
                typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree),   // KSA 6067 added the PartTree
            });
            if (compute != null)
                harmony.Patch(compute, postfix: new HarmonyMethod(AccessTools.Method(typeof(Tower), nameof(HeldDerivativesPostfix))) { priority = Priority.Last });
            else
                Log.Warn("tower: PhysicsStates.ComputeDerivatives not found - a caught vehicle hangs on its contacts");
            // a parked tower in time warp: KSA's flight computer must not wake it (see ParkedControlPostfix)
            MethodInfo? single = AccessTools.Method(typeof(PhysicsBubble), "ApplySingleVehicleMotion");
            MethodInfo? control = AccessTools.Method(typeof(FlightComputer), nameof(FlightComputer.ComputeControl));
            if (single != null && control != null)
            {
                harmony.Patch(single, prefix: new HarmonyMethod(typeof(Tower), nameof(SinglePrefix)), finalizer: new HarmonyMethod(typeof(Tower), nameof(SingleFinalizer)));
                harmony.Patch(control, postfix: new HarmonyMethod(typeof(Tower), nameof(ParkedControlPostfix)));
                if (AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.AnyAnimating)) is { } any) harmony.Patch(any, prefix: new HarmonyMethod(typeof(Tower), nameof(AnimatingPrefix)));
                else Log.Warn("tower: KeyframeAnimationModule.AnyAnimating not found - the arms work slowly under warp");
            }
            else Log.Warn("tower: flight computer hooks not found - time warp on the pad stays slow");
        }
        catch (Exception ex)
        {
            Log.Error("tower: hook failed", ex);
        }
    }

    private static bool IsGroundPart(string id)
    {
        foreach (var p in GroundPrefixes)
            if (id.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The arms stood 1.128 deg out of plumb in every stack (set down so when the first was put together; tower and mount are exact): their carriage ran down a slanted line, 0.4 m
    /// beside what hung in them at 25 m, 1.1 m at a stand, one rail inside the hull and the other away from it (user 12-27: "sigue sin coger bien la ship"). Put upright where they are,
    /// also in the saved games; everything about the arms is read from this part.</summary>
    private static void Plumb(Vehicle v, Part arms, Part foot)
    {
        try
        {
            if (!arms.Template.Id.StartsWith("KJGSE_ARMS", StringComparison.Ordinal)) return;
            double3 up = new double3(1, 0, 0).Transform(foot.Asmb2VehicleAsmb).Normalized();
            if (!Upright(new double3(0, 0, 1).Transform(arms.Asmb2VehicleAsmb), up, out doubleQuat turn, out double lean)) return;
            arms.Asmb2ParentAsmb = arms.Asmb2ParentAsmb.Concatenate(turn).Normalized();
            void Fresh(Part p) { p.ResetCachedPosMatrixValues(); DirtyClips(p); foreach (Part q in p.SubParts) Fresh(q); }
            Fresh(arms);
            arms.UpdateBounds();
            ForceColliderRefresh(v);
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"tower '{v.Id}': its arms stood {lean:0.000} deg out of plumb, put upright"));
        }
        catch (Exception ex) { Log.Debug($"tower: arms not put upright: {ex.Message}"); }
    }

    /// <summary>The turn that brings an axis onto `up`. False: it is there already (0.02 deg), or so far off that it was meant (3 deg).</summary>
    internal static bool Upright(double3 axis, double3 up, out doubleQuat turn, out double lean)
    {
        turn = doubleQuat.Identity;
        axis = axis.Normalized();
        double3 k = double3.Cross(axis, up);
        double s = k.Length(), a = System.Math.Atan2(s, double3.Dot(axis, up));
        lean = a * 180 / System.Math.PI;
        if (!(lean > 0.02 && lean < 3)) return false;
        turn = doubleQuat.CreateFromAxisAngle(k * (1 / s), a);
        return true;
    }

    private static void ScanParts(Vehicle v, State st, int count, double now)
    {
        st.PartCount = count;
        st.LastCheck = now;
        st.Ground = false;
        st.Mechazilla = null;
        foreach (Part p in v.Parts.Parts)
        {
            string id = p.Template.Id;
            if (IsGroundPart(id)) st.Ground = true;
            if (_catch != null && _catch.ContainsKey(id)) st.Mechazilla = p;
            if (id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) st.Mount = p;
        }
        if (st.Mechazilla is { } arms && st.Mount is { } foot) Plumb(v, arms, foot);
        if (st.Ground && st.Self == null)
        {
            st.Self = new WeakReference<Vehicle>(v);
            lock (Towers) Towers.Add(st.Self);
        }
    }

    /// <summary>Main thread, every vehicle before its physics step.</summary>
    public static void Update(Vehicle v)
    {
        Load();
        try { SyncClips(v.Parts.Parts); }
        catch { }
        var st = States.GetOrCreateValue(v);
        double now = KsaBridge.Now;
        int count;
        try { count = v.Parts.Count; }
        catch { return; }
        if (count != st.PartCount || now - st.LastCheck > 3) ScanParts(v, st, count, now);
        // the crew access arm (white) swung out of the way once, the first time the tower is seen (on the pad, before
        // launch): left at 0 it is hit by the stack at launch and by a ship coming down to the chopsticks - the pilot
        // always moved it to 1 by hand. A later manual change is respected.
        if (st.Ground && !st.CrewArmRetracted && Config.Current.Starship.AutoRetractCrewArm)
        {
            st.CrewArmRetracted = true;
            try
            {
                int n = 0;
                foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
                {
                    if (a.TemplateId != "KJGSE_CREW_ARM") continue;      // (no crew arm on our tower yet)
                    a.TimeGoal = a.Shared.Duration;
                    n++;
                }
                if (n > 0) Log.Info($"tower '{v.Id}': crew access arm swung clear ({n})");
            }
            catch (Exception ex)
            {
                Log.Warn($"tower '{v.Id}': could not move the crew arm: {ex.Message}");
            }
        }
        if (!st.Ground || !Config.Current.AnchorLaunchTowers)
        {
            st.Anchored = false;
            st.AnchorPhysics = false;
            return;
        }
        // diagnosis: an anchored tower must never be off-physics in free fall (it sinks through the planet)
        try
        {
            var sit = v.Situation;
            if (st.Anchored && sit.IsOnRails() && !sit.HasTerrainContact() && now - st.FreefallLogged > 30)
            {
                st.FreefallLogged = now;
                Log.Warn($"tower '{v.Id}': off physics in free fall ({sit}) - it will not stay on the ground");
            }
        }
        catch
        {
        }
        // (before the anchor too: a save made with a tower 330 m from its pit loads it there, near no pad)
        if (st.Seq == null) KeepHome(v, st);
        // anchor once it stands on the ground (not while being carried / falling)
        if (!st.Anchored)
        {
            try
            {
                double radar = v.GetRadarAltitude();
                double speed = KsaBridge.V(v.GetSurfaceVelocityCci()).Length;
                if (radar < 60 && speed < 1.5 && (KsaBridge.OnGround(v) || st.Mount != null && StarbasePad.FreeStanding(v)))
                {
                    st.PinRadius = double.NaN;
                    if (st.Mount != null && StarbasePad.FreeStanding(v))
                    {
                        double want = StarbasePad.StandingRadius(v, st.Mount), off = want - v.GetPositionCci().Length();
                        if (Math.Abs(off) < 3) { st.PinRadius = want; Log.Info(System.FormattableString.Invariant($"tower '{v.Id}': set at its height ({off:+0.00;-0.00} m)")); }
                        else Log.Warn(System.FormattableString.Invariant($"tower '{v.Id}': {off:0.0} m off its height - anchored as it stands"));
                    }
                    st.HasPin = false;
                    st.Anchored = true;
                    st.AnchoredAt = now;
                    Log.Info($"tower '{v.Id}': anchored to the ground ({count} parts{(st.Mechazilla != null ? ", Mechazilla" : "")})");
                }
            }
            catch
            {
            }
        }
        st.AnchorPhysics = st.Anchored;
        if (st.Anchored && st.Seq == null) KeepUpright(v, st, now);
        KeepStill(v, st);
        // Time warp on the pad (user 10-14: "tiene que poder usarse bastante warp", days): with full physics the whole
        // stack ran at the warp's pace (x100 14 fps, x1000 5). KSA never parks it by itself: the trench is below sea
        // level, KSA sees it in the ocean and its "floating still" test never passes. Parked here while warping with
        // nothing happening; back to physics at x1, or as soon as an engine fires or the tower moves.
        // (a tower left by its rocket keeps the rocket's throttle: only engines that are lit count. It never parked then, and without ground
        // under it KSA cannot put it to sleep either: the whole game ran at x16 under any warp, 12-17)
        // a caught vehicle secured and still in the arms is parked with its tower (12-17: left there, the two held every warp at x11)
        Vehicle? rider = st.Seq != null && Rests(st.Seq) ? st.Seq.Held : null;
        bool park = st.Anchored && Universe.GetSimulationSpeed() > 1.5 && (st.Seq == null || rider != null) && !GroundCrew.GroundOps.ArmsTake(v) && !Burning(v);
        Vehicle? was = st.Rider;
        if (was != null && (!park || !ReferenceEquals(was, rider)))
        {
            st.Rider = null;
            RiderParked.Remove(was);
            if (!was.IsDisposed) try { was.GetPhysicsStatesMutable().Props.SetOnRails(isOnRails: false); } catch { }
            Log.Info($"tower '{v.Id}': '{was.Id}' back to physics in the arms");
        }
        if (park && rider != null && st.Rider == null)
        {
            st.Rider = rider;
            RiderParked.AddOrUpdate(rider, RiderMark);
            Log.Info($"tower '{v.Id}': '{rider.Id}' parked in the arms for time warp");
        }
        if (park) _parkSeen = Environment.TickCount64;
        if (park != st.Park)
        {
            st.Park = park;
            if (!park)
            {
                try { v.GetPhysicsStatesMutable().Props.SetOnRails(isOnRails: false); } catch { }
            }
            if (!st.ParkLogged || !park) Log.Info($"tower '{v.Id}': {(park ? "parked on the ground for time warp" : "back to physics")}");
            st.ParkLogged = true;
        }
        // every parked pad of Starbase, not only one whose arms work: KSA puts a vehicle on rails from the contact solver's step, and with nothing touching anything there is none. A stack just made
        // on the pad, its flight computer busy, never got there, and one off its rails holds the whole bubble in full physics (S66, 12-27: "short physics", x1100 whatever was asked)
        // held from its very first step: a stack just joined fell free for the 0.39 s of that one (0.75 m), and in the long step after it both towers of Starbase stayed behind by
        // what the Earth turns, some 330 m, and were anchored there (S67, 12-27: "y ahora esto xd")
        if (st.Park && st.Level == null) KeepStill(v, st);
        st.Crane = st.Park && st.Level != null;
        if (!GroundCrew.GroundOps.ArmsBusy(v)) PresetCatchHeight(v, st, now);
        if (st.Seq != null && st.Mechazilla != null) StepSequence(v, st, st.Mechazilla, st.Seq);
        if (st.Mechazilla is { } pushing) try { Pushers(v, st, pushing); } catch (Exception ex) { Log.Debug($"tower pushers: {ex.Message}"); }
        RefreshCollidersWhileMoving(v, st);
    }

    /// <summary>
    /// The chopsticks go to the catch height BEFORE the booster comes back, not while it lands (the pilot): once the tower
    /// stands alone (the rocket gone, 15 s after it left the pad, still in physics range so the trolley animates), the
    /// trolley rides to where a booster's bottom is CatchHeightAboveMount above the launch mount.
    /// </summary>
    private static void PresetCatchHeight(Vehicle v, State st, double now)
    {
        if (st.TrolleyPreset || !st.Anchored || st.Seq != null || st.Mechazilla == null || st.Mount == null) return;
        if (now - st.AnchoredAt < 15) return;
        try
        {
            if (KsaBridge.EngineCount(v) > 0) return;               // still the whole stack on the pad
            foreach (Part p in v.Parts.Parts)
            {
                if (!p.Template.Id.StartsWith("KJGSE_QD", StringComparison.Ordinal)) continue;
                Drive(p, "Plate", 1);
                Drive(p, "Deck", 0);
                Drive(p, "Slew", 1);
            }
            var mz = st.Mechazilla;
            if (HasClip(mz, "Rails")) Drive(mz, "Rails", 1);
            if (double.IsNaN(st.Push)) Drive(mz, "Pushers", 0);
            double closed = ArmsForGap(mz, 9.0);
            if (!CatchPoint(v, mz, closed, out Vec3 arms)) return;
            Vec3 up = arms.Normalized();
            Vec3 bottom = arms - up * Config.Current.Starship.CatchPinsGuess;
            double goal = TrolleyForClearance(v, mz, bottom, Config.Current.Starship.CatchHeightAboveMount);
            if (!double.IsFinite(goal)) { st.TrolleyPreset = true; return; }
            Drive(mz, "Lift", goal);
            double tr = Current(mz, "Lift");
            if (!st.PresetLogged)
            {
                st.PresetLogged = true;
                Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"tower '{v.Id}': chopsticks up to the catch height before the return (trolley {goal:0.000})"));
            }
            if (!double.IsNaN(tr) && System.Math.Abs(tr - goal) < 0.003) st.TrolleyPreset = true;
        }
        catch
        {
        }
    }

    /// <summary>
    /// KSA re-places a vehicle's collision shapes only when one of them is flagged (ColliderModule.NeedsColliderUpdate),
    /// and an animation flags only the colliders its own part's subtree registers - not the chopsticks, which hang one
    /// level deeper from the trolley (NestedSubparts registers them). Their collision then moved only when something
    /// else re-placed the shapes: closed on a booster while the landing rails moved, they stayed CLOSED in the middle once
    /// reopened, invisible (10-15: the ship stopped dead on them at 37.7 m in the flight and in 3 chained tests). While any
    /// Mechazilla clip moves (and 2 frames after), every collider of the tower is flagged.
    /// </summary>
    private static void RefreshCollidersWhileMoving(Vehicle v, State st)
    {
        if (!Config.Current.Starship.TowerColliderRefresh || st.Mechazilla == null) return;
        var mz = st.Mechazilla;
        double sig = 0;
        foreach (string c in new[] { "ArmLeft", "ArmRight", "Lift", "Rails" })
        {
            double x = Current(mz, c);
            if (!double.IsNaN(x)) sig += x * (c.Length + 1);
        }
        bool moved = double.IsFinite(st.ClipSig) && System.Math.Abs(sig - st.ClipSig) > 1e-6;
        st.ClipSig = sig;
        if (moved) st.RefreshTail = 2;
        if (st.RefreshTail <= 0) return;
        st.RefreshTail--;
        // (not ReapplyClips here: re-posing the rails on every step while the arms shut on a ship brought them in with
        // the arms against its hull - 1.6 m/s sideways and 12 deg of roll 3 m above the catch, 10-15 08:08 test. They are
        // re-posed only with the arms open: LandingModule's rails cycle and the 60 m probe)
        ForceColliderRefresh(v);
    }

    private static readonly AccessTools.FieldRef<KeyframeAnimationModule, bool>? TransformsDirty =
        AccessTools.FieldRefAccess<KeyframeAnimationModule, bool>("_transformsDirty");

    /// <summary>
    /// Every clip of the Mechazilla re-posed by KSA on its next step (a clip at rest is only re-applied when flagged).
    /// The landing rails (A1-A7 / A15-..., LandingRails clip) stayed where the arms had shut on a booster once the arms
    /// reopened: measured 10-15 5.5-5.9 m from the ship's axis, under its hull, where the ship sat at 37.9 m.
    /// </summary>
    public static int ReapplyClips(Part mz)
    {
        int n = 0;
        if (TransformsDirty == null) return 0;
        try
        {
            // the whole vehicle's list: the rails' clips sit on subparts below the first level (NestedSubparts), not in
            // the Mechazilla's SubtreeModules (that list held 3 clips and left the rails out, 10-15 07:54 test)
            string pre = mz.Template.Id;
            var tree = mz.Tree;
            if (tree == null) return 0;
            foreach (KeyframeAnimationModule a in tree.Modules.Get<KeyframeAnimationModule>())
                if (a.TemplateId.StartsWith(pre, StringComparison.Ordinal)) { TransformsDirty(a) = true; n++; }
        }
        catch { }
        return n;
    }

    /// <summary>Flag every collider of the vehicle: KSA re-places all its collision shapes on the next physics step.</summary>
    public static int ForceColliderRefresh(Vehicle v)
    {
        int n = 0;
        try
        {
            if (Module<ColliderModule>.TryGetFrom(v.Parts.Modules, out Module<ColliderModule>.List list))
                foreach (ColliderModule c in list.Modules) { c.NeedsColliderUpdate = true; n++; }
        }
        catch { }
        return n;
    }

    /// <summary>Status of the automatic catch sequence of a tower ("" when idle).</summary>
    public static string SequenceStatus(Vehicle tower) => States.TryGetValue(tower, out var st) && st.Seq != null ? st.Seq.Status : "";

    /// <summary>A tower is busy putting a vehicle down (a new catch must wait).</summary>
    public static bool Busy(Vehicle tower) => States.TryGetValue(tower, out var st) && st.Seq != null;

    /// <summary>LAND caught a vehicle with this tower's Mechazilla: start the put-down sequence.</summary>
    public static void OnCaught(Vehicle tower, Part mz, Vehicle caught, double bottomOffset, double diameter, double gap = 0)
    {
        if (!States.TryGetValue(tower, out var st)) return;
        double tr = Current(mz, "Lift");
        st.Seq = new Sequence
        {
            Held = caught,
            BottomOffset = bottomOffset,
            Diameter = diameter,
            Stage = 1,
            T0 = KsaBridge.Now,
            CatchTrolley = double.IsNaN(tr) ? 0 : tr,
            SettleGap = double.IsFinite(gap) ? System.Math.Clamp(gap, 0, 1.5) : 0,
            Status = "caught: holding",
        };
        // a booster is NOT held (user 10-13: "deja la física funcionar"): pinned, its grid fins went through the landing
        // rails and every contact read 1e8-1e9 Pa; let go it rests on the rails on its own weight (measured: settles
        // 0.46 m, nothing breaks). The rails then come down slowly with it on them
        if (Config.Current.Starship.BoosterFreeAfterCatch && IsBoosterSafe(caught))
        {
            st.Seq.Stage = 7;
            st.Seq.Status = "resting on the rails";
            st.Seq.SettleGap = 0;
            st.Seq.StillSince = double.NaN;
            HeldPins.Remove(caught);
            Log.Info($"tower '{tower.Id}': caught '{caught.Id}' - free on the rails (physics), rails coming down");
            return;
        }
        CatchSeat? seat = null;
        try { seat = SeatFor(tower, mz, caught); } catch (Exception ex) { Log.Warn($"tower '{tower.Id}': no seat for '{caught.Id}', held as it is: {ex.Message}"); }
        HeldPins.Remove(caught);
        if (seat != null) HeldPins.Add(caught, new HeldPin { Seat = seat });
        Held.AddOrUpdate(caught, new StrongBox<double>(0));
        st.Seq.HoldAt = KsaBridge.Now;
        Log.Info($"tower '{tower.Id}': caught '{caught.Id}' - holding, then onto the launch mount");
    }

    /// <summary>Where a caught ship is to hang: its pins on the raised landing rails, midway between the arms, upright. Null: not a ship whose pins are known.</summary>
    private static CatchSeat? SeatFor(Vehicle tower, Part mz, Vehicle ship)
    {
        if (!Config.Current.Starship.ShipSettlesInArms || !HasClip(mz, "Rails") || GroundCrew.Body.Of(ship) is not { Booster: false } b) return null;
        if (!CatchPoint(tower, mz, ArmsForGap(mz, GroundCrew.ArmsLogic.ShutGap), out Vec3 at)) return null;
        Vec3 up = at.Normalized(), across = Vec3.Cross(up, TowardsTower(tower, mz, at));
        if (across.LengthSquared < 0.5) return null;
        across = across.Normalized();
        double3 nose = new double3(1, 0, 0).Transform(b.Ref.Asmb2VehicleAsmb), pins = b.Ref.PositionVehicleAsmb + nose * b.Pin - ship.CenterOfMassAsmb;
        doubleQuat q = ship.GetBody2Cci();
        Vec3 p = KsaBridge.V(ship.Orbit.StateVectors.PositionCci) + KsaBridge.V(pins.Transform(q));
        double seat = at.Length + GroundCrew.ArmsLogic.Bearing(false).top, off = Vec3.Dot(p - at, across);
        Log.Info(System.FormattableString.Invariant($"tower '{tower.Id}': '{ship.Id}' to its seat: pins {p.Length - seat:+0.00;-0.00} m over the rails, {off:+0.00;-0.00} m off the middle, leaning {Vec3.Angle(KsaBridge.V(nose.Transform(q)), up) * 180 / Math.PI:0.0} deg"));
        return new CatchSeat { Pins = pins, Nose = nose, Across = KsaBridge.D(across).Transform(q.Inverse()), Off = off, SeatRadius = seat };
    }

    /// <summary>A ship the arms caught: it comes to its seat by itself, nothing pushes it.</summary>
    internal static bool Seated(Vehicle v) => Held.TryGetValue(v, out _) && HeldPins.TryGetValue(v, out var pin) && pin.Seat != null;
    /// <summary>...and is still on its way there.</summary>
    internal static bool Seating(Vehicle v) => Held.TryGetValue(v, out _) && HeldPins.TryGetValue(v, out var pin) && pin.Seat is { Done: false };

    private static IEnumerable<string> ClipNames(Part p)
    {
        Load();
        return _clips != null && _clips.TryGetValue(p.Template.Id, out var map) ? map.Keys : Array.Empty<string>();
    }

    public const double DamperTravel = 1.0;
    public static double DamperRaise(Part mz) => HasClip(mz, "Rails") ? DamperTravel : 0;
    /// <summary>LAND's pins sit this far under the lowest grid-fin edge (its margin): lowered too after the catch.</summary>
    private const double FinMargin = 0.3;

    private static bool HasClip(Part p, string clip)
    {
        foreach (var _ in ClipModules(p, clip)) return true;
        return false;
    }

    private static bool IsBoosterSafe(Vehicle v)
    {
        try { return StarshipControl.IsBooster(v); } catch { return false; }
    }

    private static Vec3 PosCci(Vehicle tower, double3 asmb)
    {
        double3 rel = asmb - tower.CenterOfMassAsmb;
        return KsaBridge.V(tower.Orbit.StateVectors.PositionCci) + KsaBridge.V(rel.Transform(tower.GetBody2Cci()));
    }

    private static double Length(double3 v) => System.Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

    /// <summary>Top of the launch mount (its release connector), CCI.</summary>
    /// <summary>
    /// Trolley position (clip fraction) that puts a point riding with the arms - the caught booster's bottom - the
    /// given height above the launch mount top; NaN when the tower has no mount or no catch data.
    /// </summary>
    public static double TrolleyForClearance(Vehicle tower, Part mz, Vec3 bottomCci, double clearance)
    {
        try
        {
            if (!States.TryGetValue(tower, out var st) || st.Mount == null) return double.NaN;
            Load();
            if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci)) return double.NaN;
            Vec3 up = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
            Vec3 travelW = KsaBridge.V(ci.Trolley.Transform(mz.Asmb2VehicleAsmb).Transform(tower.GetBody2Cci()));
            double perFrac = Vec3.Dot(travelW, up);                 // height change for the full travel
            if (System.Math.Abs(perFrac) < 1) return double.NaN;
            double tr = Current(mz, "Lift");
            if (double.IsNaN(tr)) tr = 0;
            double h = Vec3.Dot(bottomCci - MountTop(tower, st.Mount), up);
            return System.Math.Clamp(tr + (clearance - h) / perFrac, 0, 1);
        }
        catch
        {
            return double.NaN;
        }
    }

    public static Vec3 ArmsOutward(Vehicle tower, Vec3 catchCci)
    {
        try
        {
            Part? core = null;
            foreach (Part p in tower.Parts.Parts)
            {
                string id = p.Template.Id;
                if (id.StartsWith("KJGSE_TOWER", StringComparison.Ordinal)) { core = p; break; }
            }
            if (core == null) return Vec3.Zero;
            Vec3 c = PosCci(tower, core.PositionVehicleAsmb);
            Vec3 up = catchCci.Normalized();
            Vec3 d = (catchCci - c).RejectFrom(up);
            return d.LengthSquared > 1 ? d.Normalized() : Vec3.Zero;
        }
        catch
        {
            return Vec3.Zero;
        }
    }

    /// <summary>Horizontal direction from a point to the Mechazilla carriage on the tower (CCI), zero if unknown. The tower
    /// VEHICLE's position is its centre of mass - with Pad B and the launch mount in it, well off the arms' axis.</summary>
    public static Vec3 TowardsTower(Vehicle tower, Part mz, Vec3 fromCci)
    {
        Vec3 t = PosCci(tower, mz.PositionVehicleAsmb);
        Vec3 up = fromCci.Normalized();
        Vec3 d = (t - fromCci).RejectFrom(up);
        return d.LengthSquared > 1 ? d.Normalized() : Vec3.Zero;
    }

    private static Vec3 MountTop(Vehicle tower, Part mount)
    {
        foreach (var c in mount.Connectors)
            if (c.Id.Contains("node_stack_top", StringComparison.Ordinal) || c.Id.Contains("RocketSeat", StringComparison.Ordinal) || c.Id.Contains("MountNode", StringComparison.Ordinal)) return PosCci(tower, c.PositionVehicleAsmb);
        return PosCci(tower, mount.PositionVehicleAsmb);
    }

    /// <summary>
    /// A caught vehicle is held only while the arms hold it (user 12-17: it hung in the air with the arms open). Either
    /// arm opened by more than the pins' seat: it is let go and falls on its own weight. Once it is secured it rides the
    /// carriage: raised or lowered with it, and left on the launch mount or the ground when it gets there.
    /// True when it was let go (the sequence is over).
    /// </summary>
    private static bool HoldByArms(Vehicle tower, State st, Part mz, Sequence q, CatchInfo ci, double now, double tr)
    {
        var cfg = Config.Current.Starship;
        if (!cfg.HeldOnlyByArms || q.Stage is not (1 or 5) || double.IsNaN(q.HoldAt) || !Held.TryGetValue(q.Held, out var speed)) return false;
        const double ArmsSettled = 6; double rideAfter = cfg.CaughtRcsSeconds + 4;      // s: LAND still shuts the arms on it, then sets the held speed itself
        double since = now - q.HoldAt;
        if (since < ArmsSettled) return false;
        double l = Current(mz, "ArmLeft"), r = Current(mz, "ArmRight");
        if (double.IsNaN(l) || double.IsNaN(r)) return false;
        if (double.IsNaN(q.ShutL)) { q.ShutL = l; q.ShutR = r; }
        q.ShutL = System.Math.Max(q.ShutL, l);
        q.ShutR = System.Math.Max(q.ShutR, r);
        double openL = (q.ShutL - l) * ArmMetresPerFraction, openR = (q.ShutR - r) * ArmMetresPerFraction;
        if (System.Math.Max(openL, openR) > cfg.HeldArmOpen)
        {
            Release(tower, st, q, System.FormattableString.Invariant($"the arms opened ({openL:0.0} m left, {openR:0.0} m right)"));
            return true;
        }
        bool secured = q.Stage == 5 ? q.Status == "secured on the chopsticks" : double.IsPositiveInfinity(q.T0);
        if (!secured || since < rideAfter || !HeldPins.TryGetValue(q.Held, out var pin) || !pin.Has || !(pin.Height > 0)) return false;
        Vec3 up = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
        Vec3 travelW = KsaBridge.V(ci.Trolley.Transform(mz.Asmb2VehicleAsmb).Transform(tower.GetBody2Cci()));
        if (double.IsNaN(q.LiftRef) || !q.ByOrigin) { q.LiftRef = tr; q.HeightRef = pin.Height; q.ByOrigin = true; }
        double want = q.HeightRef + Vec3.Dot(travelW, up) * (tr - q.LiftRef);
        speed.Value = System.Math.Clamp((want - pin.Height) / 0.15, -10, 10);
        if (System.Math.Abs(want - pin.Height) < 0.002) speed.Value = 0;
        if (speed.Value < 0)
        {
            Vec3 at = KsaBridge.V(q.Held.Orbit.StateVectors.PositionCci);
            string? onto = null;
            if (st.Mount != null)
            {
                Vec3 d = at - MountTop(tower, st.Mount);
                double h = Vec3.Dot(d, up) - Bottom(q, up);
                if (h <= 0.1 && h > -3 && d.RejectFrom(up).Length < 2) onto = "the launch mount";
            }
            if (onto == null && q.Held.GetRadarAltitude() - Bottom(q, up) < 0.1) onto = "the ground";
            if (onto != null) { Release(tower, st, q, "set down on " + onto); return true; }
        }
        return false;
    }

    /// <summary>From its centre of mass to its lowest point: read as it was caught, and that centre moves as what is left in its tanks is vented.</summary>
    private static double Bottom(Sequence q, Vec3 up)
    {
        double c = Vec3.Dot(KsaBridge.V(q.Held.CenterOfMassAsmb.Transform(q.Held.GetBody2Cci())), up);
        if (double.IsNaN(q.ComUp)) q.ComUp = c;
        return q.BottomOffset + c - q.ComUp;
    }

    /// <summary>What hangs at rest in the arms of any tower, and may be emptied there.</summary>
    internal static IEnumerable<Vehicle> AtRest()
    {
        foreach (Vehicle t in Known())
        {
            if (!States.TryGetValue(t, out var st) || st.Seq is not { } q || !Rests(q)) continue;
            Bottom(q, KsaBridge.V(t.Orbit.StateVectors.PositionCci).Normalized());          // from here on its centre of mass moves
            yield return q.Held;
        }
    }

    /// <summary>Metres one arm's end moves at the hull for a whole clip (the table's gap is both arms': 73.5 m per unit round the catch).</summary>
    private const double ArmMetresPerFraction = 36.7;

    internal static Part? MechazillaOf(Vehicle tower) => States.TryGetValue(tower, out var st) ? st.Mechazilla : null;

    private static void Release(Vehicle tower, State st, Sequence q, string why)
    {
        LetGo(q.Held);
        st.Seq = null;
        Log.Info($"tower '{tower.Id}': '{q.Held.Id}' let go - {why}");
    }

    private static void StepSequence(Vehicle tower, State st, Part mz, Sequence q)
    {
        double now = KsaBridge.Now;
        double dt = double.IsNaN(q.LastTick) ? 0 : System.Math.Clamp(now - q.LastTick, 0, 0.5);
        q.LastTick = now;
        Load();
        if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci))
        {
            st.Seq = null;
            return;
        }
        double travel = System.Math.Max(Length(ci.Trolley), 1);
        double tr = Current(mz, "Lift");
        if (double.IsNaN(tr)) tr = 0;
        bool heldGone;
        try { heldGone = q.Held.IsDisposed; }
        catch { heldGone = true; }
        // gone (recovered / deleted by the pilot): open the arms and get ready for the next catch from any stage - in
        // "secured on the chopsticks" (stage 5) the tower stayed busy with a booster that no longer existed (10-15 flight)
        if (heldGone && (q.Stage < 3 || q.Stage >= 5))
        {
            if (q.Stage >= 5) Log.Info($"tower '{tower.Id}': the caught vehicle is gone - opening the arms for the next catch");
            q.Stage = 3;
            q.T0 = now;
        }
        if (!heldGone && HoldByArms(tower, st, mz, q, ci, now, tr)) return;
        switch (q.Stage)
        {
            case 1:
                if (!q.DiagLogged && now - q.T0 > 0.5)
                {
                    q.DiagLogged = true;
                    Log.Info($"tower '{tower.Id}': catch settle check - mz '{mz.Template.Id}', dampers {HasClip(mz, "Rails")}, booster {IsBoosterSafe(q.Held)}, lower {Config.Current.Starship.LowerAfterCatch}, clips [{string.Join(",", ClipNames(mz))}], modules [{string.Join(",", System.Linq.Enumerable.Select(mz.SubtreeModules.Get<KeyframeAnimationModule>().ToArray(), a => a.TemplateId))}]");
                }
                if (now - q.T0 > 0.3 && !Config.Current.Starship.LowerAfterCatch && IsBoosterSafe(q.Held))
                {
                    // the booster is lowered the last centimetres onto the arms (caught with its pins up to 0.4 m above
                    // them - "unos centimetros volando", user 10-09) and stays held: let go onto its grid fins, 300 t on
                    // their contacts broke a fin and it slid about
                    q.Stage = 5;
                    q.T0 = now;
                    q.Status = "settling onto the arms";
                    Log.Info($"tower '{tower.Id}': {q.Status}");
                    break;
                }
                if (now - q.T0 > 4 && !Config.Current.Starship.LowerAfterCatch)
                {
                    // the pilot's rule: once caught the rails stay where they are. The booster is then let go onto the
                    // arms (its engines are out by now): held by us it hung frozen in the air above them ("se ha
                    // quedado volando"); its weight now rests on its grid fins on the chopsticks, as the real one
                    q.T0 = double.PositiveInfinity;
                    // a Super Heavy settles on its grid fins; a ship stays held by its catch pins: let go with room round
                    // its hull it slid down between the arms and was lost (10-03 drop test)
                    bool booster = false;
                    try { booster = StarshipControl.IsBooster(q.Held); } catch { }
                    if (Config.Current.Starship.RestOnArmsAfterCatch && booster)
                    {
                        try { Held.Remove(q.Held); } catch { }
                        q.Status = "resting on the chopsticks";
                    }
                    else
                    {
                        q.Status = "holding at the catch height";
                    }
                    Log.Info($"tower '{tower.Id}': {q.Status}");
                }
                else if (now - q.T0 > 4)
                {
                    q.Stage = st.Mount != null ? 2 : 1;
                    if (st.Mount == null) q.T0 = double.PositiveInfinity;
                    q.Status = st.Mount != null ? "lowering onto the launch mount" : "holding (no launch mount on this tower)";
                    Log.Info($"tower '{tower.Id}': {q.Status}");
                }
                break;
            case 5:
            {
                // caught over the raised landing rails: the rails come down, the booster follows them down until it
                // sits on them. It is pinned (pose imposed every step), so it is only moved down while nothing of it
                // touches: lowered pinned at 0.5 m/s into a contact the grid fin broke at 1.3 GPa, and the fixed
                // distance (gap + margin) left it 0.46 m in the air above the lowered rails ("se queda volando",
                // user 10-13; both seen in drop tests)
                if (q.Status == "secured on the chopsticks") break;
                // caught over the raised landing rails: the rails come down, the booster follows them down until it sits
                // on them. It is pinned (pose imposed every step), so it is only moved down while nothing of it presses:
                // lowered pinned at 0.5 m/s into a contact a grid fin broke at 1.3 GPa, and the old fixed distance left it
                // 0.46 m in the air above the lowered rails ("se queda volando", user 10-13). Clean in the 06:41 / 06:44
                // drop tests; letting it go to ride the rails (06:51) bounced it about at up to 6 m/s - not that.
                const double SettleSpeed = 0.2, Touching = 1e7;   // m/s; Pa (the hull rubs an arm at ~3e5; fails at 1e9)
                double el = now - q.T0;
                bool rails = HasClip(mz, "Rails");
                if (rails) Drive(mz, "Rails", System.Math.Clamp(1 - el / 2.0, 0, 1));   // down over 2 s
                double railsNow = rails ? Current(mz, "Rails") : 0;
                double press = PartFailureLog.ContactPressure(q.Held);
                bool touching = press > Touching;
                if (Held.TryGetValue(q.Held, out var hd)) hd.Value = touching ? 0 : -SettleSpeed;
                if (touching && !(railsNow > 0.01)) { if (double.IsNaN(q.StillSince)) q.StillSince = now; }
                else q.StillSince = double.NaN;
                if (!double.IsNaN(q.StillSince) && now - q.StillSince > 1.0 || el > 15)
                {
                    if (Held.TryGetValue(q.Held, out var hs)) hs.Value = 0;
                    q.Status = "secured on the chopsticks";
                    Log.Info(System.FormattableString.Invariant($"tower '{tower.Id}': '{q.Held.Id}' {q.Status} after {el:0.0} s ({(el > 15 ? "time-out" : "resting on the rails")}, contact {press:0.###e0} Pa)"));
                }
                break;
            }
            case 7:
            {
                // free booster on the rails: they come down at RailsSpeed and it rides them down by its own weight
                const double RailsSpeed = 0.25;   // m/s
                double el = now - q.T0;
                bool rails = HasClip(mz, "Rails");
                double goal = rails ? System.Math.Clamp(1 - el * RailsSpeed / DamperTravel, 0, 1) : 0;
                if (rails) Drive(mz, "Rails", goal);
                // rails fully down: frozen where it rests (user 10-13; left free it slid out along the arms ~0.4 m/s)
                double railsNow = rails ? Current(mz, "Rails") : 0;
                Vec3 dvs = KsaBridge.V(q.Held.Orbit.StateVectors.VelocityCci) - KsaBridge.V(tower.Orbit.StateVectors.VelocityCci);
                // ...and not bouncing: frozen mid-bounce (4.4 m/s) it stayed tilted (user 10-13). Only the vertical
                // motion counts - left free it never stops sliding out along the rails (~0.4 m/s, 10-13 drop test)
                Vec3 upv = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
                bool still = !(railsNow > 0.001) && System.Math.Abs(Vec3.Dot(dvs, upv)) < 0.1;
                if (still) { if (double.IsNaN(q.StillSince)) q.StillSince = now; }
                else q.StillSince = double.NaN;
                if (!double.IsNaN(q.StillSince) && now - q.StillSince > 0.3 || el > 12)
                {
                    Held.AddOrUpdate(q.Held, new StrongBox<double>(0));
                    HeldPins.Remove(q.Held);
                    q.HoldAt = now;
                    q.Stage = 5;
                    q.Status = "secured on the chopsticks";
                    Vec3 dv0 = KsaBridge.V(q.Held.Orbit.StateVectors.VelocityCci) - KsaBridge.V(tower.Orbit.StateVectors.VelocityCci);
                    Log.Info(System.FormattableString.Invariant($"tower '{tower.Id}': rails down after {el:0.0} s - '{q.Held.Id}' {q.Status} ({dv0.Length:0.00} m/s when frozen)"));
                    break;
                }
                if (el - q.SettleGap >= 0.5 && el < 30)
                {
                    q.SettleGap = el;           // (reused as the last diagnostic time)
                    Vec3 dv = KsaBridge.V(q.Held.Orbit.StateVectors.VelocityCci) - KsaBridge.V(tower.Orbit.StateVectors.VelocityCci);
                    // where it sits against the carriage: height and horizontal distance (does it slide or just shake?)
                    Vec3 rel = KsaBridge.V(q.Held.Orbit.StateVectors.PositionCci) - PosCci(tower, mz.PositionVehicleAsmb);
                    Vec3 up = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
                    Log.Info(System.FormattableString.Invariant($"tower '{tower.Id}': FREE t {el:0} s rails {(rails ? Current(mz, "Rails") : 0):0.00}, booster {dv.Length:0.00} m/s, {Vec3.Dot(rel, up):0.00} m up / {rel.RejectFrom(up).Length:0.00} m out from the carriage"));
                }
                break;
            }
            case 2:
            {
                Vec3 up = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
                Vec3 travelW = KsaBridge.V(ci.Trolley.Transform(mz.Asmb2VehicleAsmb).Transform(tower.GetBody2Cci()));
                double sign = Vec3.Dot(travelW, up) < 0 ? 1 : -1;       // +fraction goes down
                Vec3 top = MountTop(tower, st.Mount!);
                Vec3 held = KsaBridge.V(q.Held.Orbit.StateVectors.PositionCci);
                double hAbove = Vec3.Dot(held - top, up) - Bottom(q, up);
                double lateral = (held - top).RejectFrom(up).Length;
                if (lateral > 6)
                {
                    q.Stage = 1;
                    q.T0 = double.PositiveInfinity;       // stays held: it is not over the mount
                    q.Status = $"holding: {lateral:0.0} m off the launch mount";
                    Log.Warn($"tower '{tower.Id}': caught vehicle is {lateral:0.0} m off the launch mount - holding it");
                    break;
                }
                if (Held.TryGetValue(q.Held, out var hz)) hz.Value = 0;
                if (hAbove <= 0.25 || tr <= 0.0005 && sign < 0 || tr >= 0.9995 && sign > 0)
                {
                    q.Stage = 3;
                    q.T0 = now;
                    q.Status = "on the launch mount: releasing";
                    Log.Info($"tower '{tower.Id}': '{q.Held.Id}' on the launch mount ({hAbove:0.00} m) - opening the arms");
                    break;
                }
                double speed = hAbove > 5 ? 2.0 : 0.4;                   // m/s, slow for the last metres
                Drive(mz, "Lift", System.Math.Clamp(tr + sign * speed * dt / travel, 0, 1));
                if (Held.TryGetValue(q.Held, out var hs)) hs.Value = -speed * (dt > 0 ? 1 : 0);
                q.Status = $"lowering: {hAbove:0.0} m above the mount";
                break;
            }
            case 3:
            {
                try { Held.Remove(q.Held); }                         // on the mount: its own contacts from here
                catch { }
                double open = ArmsForGap(mz, q.Diameter + 14);
                Drive(mz, "ArmLeft", open);
                Drive(mz, "ArmRight", open);
                q.Status = "releasing";
                if (q.T0 > now || double.IsNaN(q.T0)) q.T0 = now;
                if (now - q.T0 > 4)
                {
                    q.Stage = 4;
                    q.Status = "arms open: back up to the catch height";
                }
                break;
            }
            case 4:
            {
                double step = 2.0 * dt / travel;
                Drive(mz, "Lift", tr + System.Math.Clamp(q.CatchTrolley - tr, -step, step));
                q.Status = "raising the arms to the catch height";
                if (System.Math.Abs(q.CatchTrolley - tr) < 0.002)
                {
                    Log.Info($"tower '{tower.Id}': ready for the next catch");
                    st.Seq = null;
                }
                break;
            }
        }
    }

    /// <summary>Before every Bepu step: anchored ground equipment moves with the ground only.</summary>
    /// <summary>Next physics step logs every body in the bubble (BODIES line).</summary>
    public static bool CensusRequested;
    private static readonly HashSet<ConstraintSim> CensusDone = new();
    private static double _censusAt = double.NaN;
    /// <summary>Vertical speed (m/s, + up) of each vehicle a tower holds in its chopsticks.</summary>
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<double>> Held = new();

    /// <summary>Pose a held vehicle is pinned to (bubble frame), taken when it was caught.</summary>
    private sealed class HeldPin
    {
        public bool Has;
        public double3 Pos;
        public double Height;      // its assembly's origin to the planet's centre (read by the game thread; Pos is the physics thread's)
        public double3 Com;        // its centre of mass (assembly) that Pos is the place of
        public System.Numerics.Quaternion Rot;
        public CatchSeat? Seat;
    }
    private static readonly ConditionalWeakTable<Vehicle, HeldPin> HeldPins = new();

    /// <summary>A tower holds this vehicle (caught, being lowered onto the launch mount).</summary>
    public static bool IsHeld(Vehicle v) => Held.TryGetValue(v, out _);
    private static readonly AccessTools.FieldRef<PhysicsBubble, List<VehicleUpdateState>>? BubbleStates = MakeBubbleStates();
    private static AccessTools.FieldRef<PhysicsBubble, List<VehicleUpdateState>>? MakeBubbleStates()
    {
        try { return AccessTools.FieldRefAccess<PhysicsBubble, List<VehicleUpdateState>>("_vehicleStates"); }
        catch { return null; }
    }

    /// <summary>An anchored tower stands on the ground whatever its contacts say: KSA clears the flag at the end of every frame without
    /// one, and then the launch skipped its countdown and a tower left alone would have been let fall (12-17, pad clear of the pit).</summary>
    private static void EndFramePostfix(PhysicsBubble __instance)
    {
        try
        {
            foreach (VehicleUpdateState s in BubbleStates!(__instance))
            {
                if (s.ReadOnlyVehicle is not Vehicle v || !IsAnchored(v)) continue;
                ref VehicleProperties p = ref s.GetNewProps();
                if (!p.Situation.HasTerrainContact()) p.Situation = p.Situation.WithTerrainContact(true);
            }
        }
        catch
        {
            // never break KSA's physics
        }
    }

    /// <summary>Somebody is in its arms or being caught by it.</summary>
    public static bool IsBusy(Vehicle tower, Vehicle than) => States.TryGetValue(tower, out var st) && st.Seq?.Held is { IsDisposed: false } held && !ReferenceEquals(held, than);

    private static long _parkSeen = long.MinValue / 2;
    /// <summary>A tower is parked for the warp (seen in the last second).</summary>
    public static bool AnyParked => Environment.TickCount64 - _parkSeen < 1000;
    /// <summary>A parked tower, or what rests in its arms: HlsPark steps a bubble of several the cheap way when they are all like this (12-23: the two
    /// towers of Starbase share a bubble: two vehicles, so full physics and a slow clock with nothing happening on either pad).</summary>
    public static bool IsParked(Vehicle v) => States.TryGetValue(v, out var st) && st.Park || RiderParked.TryGetValue(v, out _);

    private static readonly object RiderMark = new();
    private static readonly ConditionalWeakTable<Vehicle, object> RiderParked = new();

    /// <summary>Caught, secured, the carriage standing, no engine of its own: nothing to compute until somebody touches it.</summary>
    private static bool Rests(Sequence q)
    {
        if (q.Held == null || q.Held.IsDisposed || !(q.Stage == 5 ? q.Status == "secured on the chopsticks" : double.IsPositiveInfinity(q.T0))) return false;
        if (!Held.TryGetValue(q.Held, out var speed) || speed.Value != 0 || Seating(q.Held)) return false;
        if (Modules.Autopilots.TryGet(q.Held, out var ap) && ap != null && ap.DriverKind != Modules.DriverKind.None) return false;
        return !(KsaBridge.EngineThrusting(q.Held) && KsaBridge.EngineStatus(q.Held).Item1 > 0);
    }

    /// <summary>KSA wakes a vehicle while a clip of it runs and moves it a little in every step; put back in the next one, its concrete dipped under the site's and out again: parts of the ground
    /// flickered while the arms worked (user 12-27). Here is only said where it stands; EndFramePrefix imposes it. Not with something caught or coming, nor with an engine lit.</summary>
    private static void KeepStill(Vehicle v, State st)
    {
        try
        {
            if (st.Anchored && st.Seq == null && st.Mount is { } m && (st.Park || GroundCrew.GroundOps.ArmsBusy(v)) && double.IsFinite(st.GroundR) && !Burning(v) && GroundCrew.GroundSite.Ready(out _) && StarbasePad.FreeStanding(v))
            {
                if (st.LevelAt == null || !ReferenceEquals(st.LevelAt.Mount, m))
                    st.LevelAt = new Still(m, GroundCrew.GroundSite.Of(v, m) with { Z = st.GroundR - GroundCrew.GroundSite.Radius - StarbasePad.GroundX });
                st.Level = st.LevelAt;
                return;
            }
        }
        catch (Exception ex) { Log.Debug($"tower still: {ex.Message}"); }
        if (st.Level == null) return;
        st.Level = null; st.LevelAt = null; st.HasPin = false; st.PinRadius = double.NaN;
        if (st.Steps > 0) Log.Info(System.FormattableString.Invariant($"tower '{v.Id}': kept still for {st.Steps} steps, one had moved it {st.Shook * 1000:0.0} mm at the most"));
        st.Steps = 0; st.Shook = 0;
    }

    private static readonly Action<VehicleUpdateState, bool>? Analytic = AccessTools.Method(typeof(PhysicsBubble), "PopulateAnalyticStatesFromKinematicStates") is { } pa ? AccessTools.MethodDelegate<Action<VehicleUpdateState, bool>>(pa) : null;

    /// <summary>Before KSA closes the frame of a bubble: the towers whose arms work, exactly where they stand.</summary>
    private static void EndFramePrefix(PhysicsBubble __instance)
    {
        try
        {
            foreach (VehicleUpdateState s in BubbleStates!(__instance))
            {
                if (s.ReadOnlyVehicle is not Vehicle v || !States.TryGetValue(v, out var st) || st.Level is not { } l || v.Parent is not Celestial c) continue;
                PhysicsStates ns = s.GetNewStates();
                GroundCrew.GroundSite.StateFor(l.Mount, l.At, double3.Unpack(ns.Props.CenterOfMassAsmb), out double3 pos, out doubleQuat q);
                double3 was = ns.Kinematic.PositionPhys;
                ns.UpdateFromSurface(__instance.SimStep.NextTime, c, pos, q, ns.Props.Situation);
                double d = (ns.Kinematic.PositionPhys - was).Length();
                if (double.IsFinite(d)) { st.Shook = Math.Max(st.Shook, d); st.Steps++; }
                Analytic?.Invoke(s, false);
            }
        }
        catch
        {
            // never break KSA's physics
        }
    }

    /// <summary>A tower of Starbase out of its pit goes back into it: whatever moved it (a step of the game counted twice or not at all, an old save), it has one place in the world. Never while
    /// something is caught, nor with an engine lit.</summary>
    private static void KeepHome(Vehicle v, State st)
    {
        try
        {
            if (st.Mount is not { } mount || Burning(v) || v.Parent is not Celestial c || !GroundCrew.GroundSite.Ready(out Celestial site) || !ReferenceEquals(site, c)) return;
            GroundCrew.GPose here = GroundCrew.GroundSite.Of(v, mount);
            int pad = StarbasePad.Astray(here, StarbasePad.Home(0), StarbasePad.Home(1));
            if (pad < 0) return;
            double ground = StarbasePad.GroundRadius(c, pad);
            if (!double.IsFinite(ground)) return;
            GroundCrew.GPose home = StarbasePad.Home(pad) with { Z = ground - GroundCrew.GroundSite.Radius - StarbasePad.GroundX };
            PhysicsStates ps = v.GetPhysicsStatesMutable();
            GroundCrew.GroundSite.StateFor(v, mount, home, out double3 pos, out doubleQuat q);
            ps.UpdateFromSurface(ps.Origin.Time, c, pos, q, ps.Props.Situation);
            st.HasPin = false; st.PinRadius = double.NaN; st.LevelAt = null; st.Level = null; st.GroundR = ground; st.GroundRAt = KsaBridge.Now;
            if (KsaBridge.Now - st.HomeLogged is >= 0 and < 5) return;
            st.HomeLogged = KsaBridge.Now;
            Log.Warn(System.FormattableString.Invariant($"tower '{v.Id}': stood at E {here.E:0.00} N {here.N:0.00} heading {here.H * 180 / Math.PI:0.00}, out of its pit: back to {(pad == 0 ? "Pad 2" : "Pad 1")}, E {home.E:0.00} N {home.N:0.00} (warp x{Universe.GetSimulationSpeed():0}, step {Universe.GetNextSimStep().DeltaTime:0.000} s, {ps.Origin.BubFrame}, state {(Universe.GetElapsedTime() - ps.Origin.Time).Seconds():0.000} s old)"));
        }
        catch (Exception ex) { Log.Debug($"tower home: {ex.Message}"); }
    }

    /// <summary>A pad of Starbase stands straight, its ground at the ground's height, whatever KSA did to it: asleep on its rails (no physics step, so no pin) it leaned with the Earth's
    /// turn and rose as it was emptied (12-26: 0.35 deg in 92 s, 0.77 m). Never while something is caught, nor with an engine lit.</summary>
    private static void KeepUpright(Vehicle v, State st, double now)
    {
        try
        {
            if (st.Mount is not { } mount || !StarbasePad.FreeStanding(v) || Burning(v)) return;
            if (!(Math.Abs(now - st.GroundRAt) < 5) || double.IsNaN(st.GroundR)) { st.GroundR = StarbasePad.GroundRadius(v); st.GroundRAt = now; }
            if (!double.IsFinite(st.GroundR)) return;
            PhysicsStates ps = v.GetPhysicsStatesMutable();
            double3 bub = v.BubbleOrigin.PositionBub, pos = bub + ps.Kinematic.PositionPhys, com = v.CenterOfMassAsmb;
            doubleQuat q = ps.Kinematic.Body2Phys;
            double3 foot = mount.PositionVehicleAsmb + new double3(StarbasePad.GroundX, 0, 0).Transform(mount.Asmb2VehicleAsmb) - com;
            double lean = Straighten(ref pos, ref q, foot, new double3(1, 0, 0).Transform(mount.Asmb2VehicleAsmb), MostLean);
            double3 at = pos + foot.Transform(q);
            double off = st.GroundR - at.Length();
            if (lean < 0 || Math.Abs(off) > 3 || lean < 0.01 * Math.PI / 180 && Math.Abs(off) < 0.01) return;
            pos += at.Normalized() * off;
            ps.Kinematic.PositionPhys = pos - bub;
            ps.Kinematic.Body2Phys = q;
            st.HasPin = false; st.PinRadius = double.NaN;
            st.Uprights++;
            if (now - st.UprightLog < 60 && now >= st.UprightLog) return;
            st.UprightLog = now;
            double3 w = ps.Kinematic.AngularVelocityPhys;
            Log.Info(System.FormattableString.Invariant($"tower '{v.Id}': set upright ({lean * 180 / Math.PI:0.000} deg) and at its height ({off:+0.000;-0.000} m), {st.Uprights} times so far, mount at E {GroundCrew.GroundSite.Of(v, mount).E:0.00} N {GroundCrew.GroundSite.Of(v, mount).N:0.00}; {v.Situation}, {v.BubbleOrigin.BubFrame}, turning {w.Length() * 1e5:0.00}e-5 rad/s"));
        }
        catch (Exception ex) { Log.Debug($"tower upright: {ex.Message}"); }
    }

    /// <summary>What a pad may lean and still be put straight (deg): it can only have crept there. Was 1.5, and S61_1 had crept to 1.545 by the time it was looked at: left so for good.</summary>
    internal const double MostLean = 8;

    /// <summary>An engine of its own is lit. Not the engine switch alone: the pad keeps the switch and the throttle of the rocket that left it, for good, and with that it was never kept
    /// straight nor still (S61_1, user 12-27: "el pad se mueve un poco, si pongo warp se nota aun mas").</summary>
    internal static bool Burning(Vehicle v) => KsaBridge.EngineThrusting(v) && KsaBridge.EngineStatus(v).active > 0;

    /// <summary>Where a centre of mass is once it has moved inside a hull that stays where it is.</summary>
    internal static double3 Moved(double3 pos, double3 was, double3 now, doubleQuat rot) => pos + (now - was).Transform(rot);

    private static doubleQuat FromBepu(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    /// <summary>Turned about its foot until its axis points up from the planet's middle. pos: the centre of mass, from that middle; foot: from the centre of mass, and axis (assembly).
    /// Gives how far it leaned (rad); negative: more than `most` degrees, left as it is.</summary>
    internal static double Straighten(ref double3 pos, ref doubleQuat rot, double3 foot, double3 axis, double most)
    {
        double3 at = pos + foot.Transform(rot), up = at.Normalized(), now = axis.Transform(rot).Normalized(), turn = double3.Cross(now, up);
        double s = turn.Length(), lean = Math.Atan2(s, double3.Dot(now, up));
        if (lean < 1e-7) return 0;
        if (lean > most * Math.PI / 180) return -lean;
        turn = turn * (Math.Sin(lean / 2) / s);
        rot = rot.Concatenate(new doubleQuat(turn.X, turn.Y, turn.Z, Math.Cos(lean / 2))).Normalized();
        pos = at - foot.Transform(rot);
        return lean;
    }

    /// <summary>Held fixed to the ground by us.</summary>
    public static bool IsAnchored(Vehicle v) => States.TryGetValue(v, out var st) && st.Anchored;

    /// <summary>
    /// The launch mount lets the rocket go at rest. The stack is held by its pinned tower, but the contacts of the pad with the
    /// terrain still left a velocity in its state every step, and KSA hands that to the rocket when they part: 1.6 m/s sideways and
    /// 23 m off at 200 m, next to a chopstick (12-17); 0.1-0.9 m/s in other flights.
    /// </summary>
    private static void SplitPrefix(Vehicle __instance, out bool __state)
    {
        __state = false;
        try
        {
            if (!IsAnchored(__instance)) return;
            __state = true;
            PhysicsStates ps = __instance.GetPhysicsStatesMutable();
            BubbleOrigin o = __instance.BubbleOrigin;
            double3 w = o.BubFrame.IsCci() ? o.Parent.GetAngularVelocityCci() : double3.Zero;
            double3 ground = double3.Cross(w, o.PositionBub + ps.Kinematic.PositionPhys) - o.VelocityBub;
            double3 off = ps.Kinematic.VelocityPhys - ground;
            if (off.Length() > 20) { Log.Warn(System.FormattableString.Invariant($"tower '{__instance.Id}': {off.Length():0.0} m/s off the ground's motion at the separation - left as it is")); return; }
            ps.Kinematic.VelocityPhys = ground;
            ps.Kinematic.AngularVelocityPhys = w;
            Log.Info(System.FormattableString.Invariant($"tower '{__instance.Id}': separation at rest ({off.Length():0.00} m/s of contact push taken out)"));
        }
        catch (Exception ex) { Log.Warn($"tower: separation at rest: {ex.Message}"); }
    }

    /// <summary>The tower stays held through the separation: it used to be free for some frames, pushed by the ground, and shoved the
    /// rocket still inside its ring (12-17).</summary>
    private static void SplitPostfix(Vehicle __instance, Vehicle? __result, bool __state)
    {
        if (!__state || __result == null) return;
        try
        {
            double now = KsaBridge.Now;
            PadFueling.Left(__instance);
            foreach (Vehicle v in new[] { __instance, __result })
            {
                var st = States.GetOrCreateValue(v);
                ScanParts(v, st, v.Parts.Count, now);
                st.HasPin = false;
                if (st.Ground && !st.Anchored) { st.AnchoredAt = now; Log.Info($"tower '{v.Id}': stays anchored through the separation ({v.Parts.Count} parts)"); }
                st.Anchored = st.AnchorPhysics = st.Ground;
            }
        }
        catch (Exception ex) { Log.Warn($"tower: anchoring at the separation: {ex.Message}"); }
    }

    /// <summary>Test only (LegTest letgo=1): stop holding a caught vehicle, to measure how far it drops onto the arms.</summary>
    public static void LetGo(Vehicle v) { Held.Remove(v); HeldPins.Remove(v); }

    // ---- saved with the game (OrderMemo): what the arms are doing and what hangs in them
    internal static Sequence? SequenceOf(Vehicle tower) => States.TryGetValue(tower, out var st) ? st.Seq : null;
    internal static bool HeldBySequence(Vehicle v, out double speed, out CatchSeat? seat)
    {
        speed = 0; seat = null;
        if (!Held.TryGetValue(v, out var s) || !Known().Exists(t => ReferenceEquals(SequenceOf(t)?.Held, v))) return false;
        speed = s.Value;
        if (HeldPins.TryGetValue(v, out var pin)) seat = pin.Seat;
        return true;
    }
    private static List<Vehicle> Known()
    {
        var l = new List<Vehicle>();
        lock (Towers) foreach (var w in Towers) if (w.TryGetTarget(out Vehicle? t) && !t.IsDisposed) l.Add(t);
        return l;
    }
    internal static void Resume(Vehicle tower, System.Text.Json.JsonElement memo)
    {
        var q = (Sequence)Activator.CreateInstance(typeof(Sequence), true)!;
        DeepMemo.Give(q, memo);
        if (q.Held == null) return;
        States.GetOrCreateValue(tower).Seq = q;
        Log.Info($"tower '{tower.Id}': goes on with '{q.Held.Id}': {q.Status}");
    }
    internal static void HoldAgain(Vehicle v, double speed, System.Text.Json.JsonElement? seat)
    {
        Held.AddOrUpdate(v, new StrongBox<double>(speed));
        HeldPins.Remove(v);
        if (seat is not { } e) return;
        var s = new CatchSeat();
        DeepMemo.Give(s, e);
        s.Again();
        HeldPins.Add(v, new HeldPin { Seat = s });
    }

    /// <summary>Held by the ground crew (Ground/GroundHold): pinned in this frame's steps where it was just put.</summary>
    internal static void HoldFresh(Vehicle v)
    {
        if (!Held.TryGetValue(v, out var speed)) Held.AddOrUpdate(v, new StrongBox<double>(0)); else speed.Value = 0;
        if (HeldPins.TryGetValue(v, out var pin)) pin.Has = false;
    }

    /// <summary>The ground crew takes what the arms caught: the sequence after the catch ends here, the arms stay shut on it. False: not at rest yet.</summary>
    internal static bool TakeOver(Vehicle tower)
    {
        if (!States.TryGetValue(tower, out var st)) return false;
        if (st.Seq == null) return true;
        if (!Rests(st.Seq)) return false;
        if (st.Rider != null) { RiderParked.Remove(st.Rider); st.Rider = null; }
        Log.Info($"tower '{tower.Id}': '{st.Seq.Held.Id}' handed to the ground crew");
        try { if (Modules.Autopilots.TryGet(st.Seq.Held, out var ap)) ap?.Disengage("handed to the ground crew"); } catch { }       // it no longer moves the arms
        st.Seq = null;
        return true;
    }

    /// <summary>What rests in this tower's arms after a catch.</summary>
    internal static Vehicle? Caught(Vehicle tower) => States.TryGetValue(tower, out var st) && st.Seq is { } q && Rests(q) ? q.Held : null;

    /// <summary>The clips of this part posed again on KSA's next step.</summary>
    internal static void DirtyClips(Part p)
    {
        if (TransformsDirty != null) foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>()) TransformsDirty(a) = true;
    }

    /// <summary>Vertical speed (m/s, up +) the held vehicle is moved at while held (0 = held still).</summary>
    public static void SetHeldSpeed(Vehicle v, double up)
    {
        if (Held.TryGetValue(v, out var b)) b.Value = up;
    }

    /// <summary>
    /// The arms carry a caught vehicle: its weight (gravity and every other force and torque) is taken out of its own
    /// dynamics while it is held. With only the velocity reset, the full 250 t hung on the grid-fin contacts every step
    /// and KSA broke two fins and the engines off once the thrust was gone.
    /// </summary>
    private static void HeldDerivativesPostfix(ref Disturbances __result)
    {
        try
        {
            Vehicle? v = GridFins.CurrentPhysicsVehicle;
            if (v == null) return;
            // an anchored tower is ours to hold: with no ground under it its weight pulled it down g dt^2 in every step before the pin put
            // it back - 2 mm to 2 cm, changing with the frame time: it shook (user 12-17)
            bool anchored = States.TryGetValue(v, out var st) && st.AnchorPhysics;
            if (!anchored && (!Config.Current.Starship.TowerCarriesWeight || !Held.TryGetValue(v, out _))) return;
            __result.AddAccelPhys(-__result.AccelPhys);
            __result.AddForceBody(double3.Zero, -__result.ForceBody);
            __result.AddPureTorqueBody(-__result.TorqueBody);
        }
        catch
        {
            // never break KSA's physics
        }
    }

    // KSA's cheap time warp for one vehicle (ApplySingleVehicleMotion) falls back to full physics in small steps whenever
    // the vehicle's flight computer asks to be woken soon or commands an actuator. On the pad it always did (measured
    // 10-14: wake-up 0.05 s, actuator commanded every step - the attitude control chasing a target the clamped stack
    // cannot reach), so the warp cost grew with the warp (x1000 7 fps, x100000 0.7). While a tower is parked nothing may
    // move: the computer's commands are dropped and it does not ask to be woken.
    [ThreadStatic] private static bool _parkedNow;
    internal static bool ParkedNow { get => _parkedNow; set => _parkedNow = value; }

    // The clips advance in KSA's cheap step as in the full one (VehicleUpdateState.UpdateModules); it only leaves it because one runs, and then the whole game went at x18 whatever was asked
    // (user 12-27: "por mucho que ponia warp tardaba lo mismo"). Not for a tower whose arms work as a crane, nor for what the ground crew holds: they are put in their place before every step
    [ThreadStatic] private static bool _craneNow;
    private static bool AnimatingPrefix(ref bool __result) { if (!_craneNow) return true; __result = false; return false; }

    /// <summary>Before KSA copies the vehicle for its next step: a tower that works on rails, where it stands.</summary>
    internal static void BeforeStep(Vehicle v)
    {
        if (!States.TryGetValue(v, out var st) || !st.Crane || st.Level is not { } l || v.Parent is not Celestial c) return;
        PhysicsStates ps = v.GetPhysicsStatesMutable();
        ps.Props.Situation = Situation.Landed;
        GroundCrew.GroundSite.StateFor(v, l.Mount, l.At, out double3 pos, out doubleQuat q);
        ps.UpdateFromSurface(Universe.GetElapsedTime(), c, pos, q, Situation.Landed);
    }

    private static void SinglePrefix(VehicleUpdateState vehicleState)
    {
        try { _craneNow = vehicleState.ReadOnlyVehicle is Vehicle w && (States.TryGetValue(w, out var cs) && cs.Crane || GroundCrew.GroundHold.Is(w)); }
        catch { _craneNow = false; }
        try { _parkedNow = vehicleState.ReadOnlyVehicle is Vehicle v && (States.TryGetValue(v, out var st) && st.Park || RiderParked.TryGetValue(v, out _) || HlsPark.IsParked(v)); }
        catch { _parkedNow = false; }
    }

    private static Exception? SingleFinalizer(Exception? __exception)
    {
        _parkedNow = _craneNow = false;
        return __exception;
    }

    private static void ParkedControlPostfix(ref FlightComputerOutput outputs)
    {
        if (!_parkedNow) return;
        try
        {
            var g = outputs.Gimbals.GetModulesAndNewStates().GetEnumerator();
            while (g.MoveNext()) { g.Current.State.CommandY = 0f; g.Current.State.CommandZ = 0f; }
            var r = outputs.Thrusters.GetModulesAndNewStates().GetEnumerator();
            while (r.MoveNext()) r.Current.State.CommandPulseTime = 0f;
            outputs.AnyActuatorCommanded = false;
            outputs.ManualTranslationFired = false;
            outputs.NextWakeupDeltaTime = double.PositiveInfinity;
        }
        catch
        {
            // never break KSA's physics
        }
    }

    private static void SimulatePrefix(ConstraintSim __instance, ref SimStep simStep)
    {
        try
        {
            var sim = __instance.Simulation;
            if (sim == null) return;
            if (CensusRequested && !CensusDone.Contains(__instance))
            {
                // every body in each physics bubble: whose it is, whether that vehicle still exists, where (bubble frame)
                CensusDone.Add(__instance);
                if (double.IsNaN(_censusAt)) _censusAt = KsaBridge.Now;
                var sb = new System.Text.StringBuilder();
                foreach (var kv in __instance.HandleToState)
                {
                    Vehicle? cv = kv.Value.ReadOnlyVehicle;
                    BodyReference cb = sim.Bodies[kv.Key];
                    string id = "?"; bool gone = false;
                    try { id = cv?.Id ?? "(none)"; gone = cv == null || cv.IsDisposed; } catch { gone = true; }
                    double3 bp = cb.Exists ? kv.Value.Origin.PositionBub + new double3(cb.Pose.Position.X, cb.Pose.Position.Y, cb.Pose.Position.Z) : double3.Zero;
                    sb.Append(System.FormattableString.Invariant($" [{id}{(gone ? " GONE" : "")}{(cb.Exists ? "" : " no-body")}{(cv != null && Held.TryGetValue(cv, out _) ? " HELD" : "")} at {bp.X:0.0},{bp.Y:0.0},{bp.Z:0.0}]"));
                }
                Log.Info($"BODIES in the bubble ({__instance.HandleToState.Count}):{sb}");
                // statics (terrain blocks, clutter, launch pad objects) whose box comes within 40 m of a ship in this bubble
                try
                {
                    foreach (var kv in __instance.HandleToState)
                    {
                        Vehicle? sv = kv.Value.ReadOnlyVehicle;
                        if (sv == null || States.TryGetValue(sv, out var svs) && svs.Ground) continue;
                        BodyReference sb2 = sim.Bodies[kv.Key];
                        if (!sb2.Exists) continue;
                        var sp = sb2.Pose.Position;
                        var st = new System.Text.StringBuilder();
                        int near = 0;
                        for (int i = 0; i < sim.Statics.Count; i++)
                        {
                            var h = sim.Statics.IndexToHandle[i];
                            var sr = sim.Statics[h];
                            var bb = sr.BoundingBox;
                            Vector3 mn = bb.Min, mx = bb.Max;
                            var c = Vector3.Clamp(sp, mn, mx);
                            float d = Vector3.Distance(c, sp);
                            if (d > 40) continue;
                            near++;
                            if (near <= 12)
                                st.Append(System.FormattableString.Invariant($" [static {h.Value} type {sr.Shape.Type} box {mn.X - sp.X:0.0},{mn.Y - sp.Y:0.0},{mn.Z - sp.Z:0.0} .. {mx.X - sp.X:0.0},{mx.Y - sp.Y:0.0},{mx.Z - sp.Z:0.0} from '{sv.Id}', {d:0.0} m]"));
                        }
                        Log.Info($"STATICS near '{sv.Id}': {near} of {sim.Statics.Count}:{st}");
                    }
                }
                catch (Exception ex) { Log.Info($"STATICS census failed: {ex.Message}"); }
                foreach (var kv in __instance.HandleToState)
                {
                    Vehicle? tv = kv.Value.ReadOnlyVehicle;
                    if (tv == null || !States.TryGetValue(tv, out var tvs) || !tvs.Ground) continue;
                    try
                    {
                        ref BepuHandles th = ref kv.Value.BepuHandles;
                        if (th.CollisionGeomBody.Type != BepuPhysics.Collidables.BigCompound.TypeId) continue;
                        ref BepuPhysics.Collidables.BigCompound bc = ref sim.Shapes.GetShape<BepuPhysics.Collidables.BigCompound>(th.CollisionGeomBody.Index);
                        if (!Module<ColliderModule>.TryGetFrom(tv.Parts.Modules, out Module<ColliderModule>.List cl)) continue;
                        var cols = cl.Modules;
                        int n = System.Math.Min(bc.Children.Length, cols.Length), stale = 0;
                        double worst = 0; string worstId = "";
                        var com = th.CenterOfMassAsmb;
                        for (int i = 0; i < n; i++)
                        {
                            double3 want = cols[i].PositionVehicleAsmb - new double3(com.X, com.Y, com.Z);
                            var lp = bc.Children[i].LocalPosition;
                            double d = (want - new double3(lp.X, lp.Y, lp.Z)).Length();
                            if (d > 0.3) stale++;
                            if (d > worst) { worst = d; worstId = cols[i].Parent?.Template?.Id ?? "?"; }
                        }
                        Log.Info(System.FormattableString.Invariant($"COLLIDERS '{tv.Id}': {n} shapes ({cols.Length} colliders), {stale} more than 0.3 m from their part, worst {worst:0.00} m ({worstId})"));
                        // the tower's collision shapes nearest each other vehicle in this bubble, in the physics as they are
                        BodyReference tb = sim.Bodies[kv.Key];
                        if (!tb.Exists) continue;
                        foreach (var ov in __instance.HandleToState)
                        {
                            Vehicle? sv = ov.Value.ReadOnlyVehicle;
                            if (sv == null || States.TryGetValue(sv, out var svs) && svs.Ground) continue;
                            BodyReference ob = sim.Bodies[ov.Key];
                            if (!ob.Exists) continue;
                            Vector3 sp = ob.Pose.Position;
                            Vector3 upB = Vector3.Normalize(new Vector3((float)(kv.Value.Origin.PositionBub.X + tb.Pose.Position.X), (float)(kv.Value.Origin.PositionBub.Y + tb.Pose.Position.Y), (float)(kv.Value.Origin.PositionBub.Z + tb.Pose.Position.Z)));
                            var near = new List<(float d, string txt)>();
                            for (int i = 0; i < n; i++)
                            {
                                ref var ch = ref bc.Children[i];
                                Vector3 wp = tb.Pose.Position + Vector3.Transform(ch.LocalPosition, tb.Pose.Orientation);
                                var wr = Quaternion.Concatenate(ch.LocalOrientation, tb.Pose.Orientation);
                                sim.Shapes.UpdateBounds(new RigidPose(wp, wr), ch.ShapeIndex, out var bb);
                                Vector3 c = Vector3.Clamp(sp, bb.Min, bb.Max);
                                float d = Vector3.Distance(c, sp);
                                Vector3 lo = bb.Min - sp, hi = bb.Max - sp;
                                // height of the shape's box against the vehicle's centre (along the local vertical)
                                float topUp = System.Math.Max(Vector3.Dot(lo, upB), Vector3.Dot(hi, upB));
                                float ctr = Vector3.Dot((bb.Min + bb.Max) * 0.5f - sp, upB);
                                Vector3 horiz = (bb.Min + bb.Max) * 0.5f - sp; horiz -= upB * Vector3.Dot(horiz, upB);
                                near.Add((d, System.FormattableString.Invariant($" [{cols[i].Parent?.Template?.Id} {d:0.0} m: box {(bb.Max - bb.Min).X:0.0}x{(bb.Max - bb.Min).Y:0.0}x{(bb.Max - bb.Min).Z:0.0}, centre {horiz.Length():0.0} m sideways {ctr:+0.0;-0.0} m up, top {topUp:+0.0;-0.0} m]")));
                            }
                            near.Sort((a, b) => a.d.CompareTo(b.d));
                            var ns = new System.Text.StringBuilder();
                            for (int i = 0; i < System.Math.Min(10, near.Count); i++) ns.Append(near[i].txt);
                            Log.Info($"NEAREST tower shapes to '{sv.Id}' (from its centre of mass):{ns}");
                        }
                    }
                    catch (Exception ex) { Log.Debug($"collider census: {ex.Message}"); }
                }
            }
            if (CensusRequested && !double.IsNaN(_censusAt) && KsaBridge.Now - _censusAt > 0.5)
            {
                CensusRequested = false;
                CensusDone.Clear();
                _censusAt = double.NaN;
            }
            foreach (var kv in __instance.HandleToState)
            {
                Vehicle? v = kv.Value.ReadOnlyVehicle;
                if (v == null) continue;
                // a caught vehicle moves with the arms (the ground plus the trolley's lowering): KSA's contacts on two
                // animated boxes are not relied on to hold 250 t
                if (Held.TryGetValue(v, out var hv))
                {
                    BodyReference hb = sim.Bodies[kv.Key];
                    if (!hb.Exists) continue;
                    ref readonly BubbleOrigin ho = ref kv.Value.Origin;
                    double3 hom = ho.BubFrame.IsCci() ? ho.Parent.GetAngularVelocityCci() : double3.Zero;
                    // Hard pin (user 10-09: the caught booster "se mueve en la torre"): with only its velocity set, the
                    // contacts with the arms pushed it about. The pose taken at the catch turns with the planet, moves
                    // down at the commanded lowering speed and is imposed every step - like the anchored tower.
                    var pin = HeldPins.GetValue(v, _ => new HeldPin());
                    if (RiderParked.TryGetValue(v, out _))
                    {
                        // as its tower: on rails, standing, asleep; the pin is taken again when it wakes
                        try { kv.Value.GetNewProps().Situation = Situation.Landed; } catch { }
                        pin.Has = false;
                        hb.Velocity.Linear = Vector3.Zero;
                        hb.Velocity.Angular = Vector3.Zero;
                        if (hb.Awake) hb.Awake = false;
                        continue;
                    }
                    double3 seatV = double3.Zero, seatW = double3.Zero;
                    double3 hcom = double3.Unpack(kv.Value.GetNewProps().CenterOfMassAsmb);
                    double3 hcur = ho.PositionBub + new double3(hb.Pose.Position.X, hb.Pose.Position.Y, hb.Pose.Position.Z);
                    if (!pin.Has)
                    {
                        pin.Pos = hcur;
                        pin.Rot = hb.Pose.Orientation;
                        pin.Com = hcom;
                        pin.Has = true;
                        if (pin.Seat is { Begun: true }) pin.Seat.Leave();
                        else pin.Seat?.Begin(hcur, FromBepu(pin.Rot), new double3(hb.Velocity.Linear.X, hb.Velocity.Linear.Y, hb.Velocity.Linear.Z) + ho.VelocityBub - double3.Cross(hom, hcur), new double3(hb.Velocity.Angular.X, hb.Velocity.Angular.Y, hb.Velocity.Angular.Z) - hom);
                    }
                    else
                    {
                        double hdt = simStep.DeltaTime;
                        double hw = System.Math.Sqrt(hom.X * hom.X + hom.Y * hom.Y + hom.Z * hom.Z);
                        if (hw > 0 && hdt > 0)
                        {
                            var haxis = new Vector3((float)(hom.X / hw), (float)(hom.Y / hw), (float)(hom.Z / hw));
                            var hdq = System.Numerics.Quaternion.CreateFromAxisAngle(haxis, (float)(hw * hdt));
                            double ang = hw * hdt, c = System.Math.Cos(ang), sn = System.Math.Sin(ang);
                            double3 k = new double3(hom.X / hw, hom.Y / hw, hom.Z / hw);
                            double3 p0 = pin.Pos;
                            double kd = k.X * p0.X + k.Y * p0.Y + k.Z * p0.Z;
                            double3 kx = new double3(k.Y * p0.Z - k.Z * p0.Y, k.Z * p0.X - k.X * p0.Z, k.X * p0.Y - k.Y * p0.X);
                            pin.Pos = new double3(p0.X * c + kx.X * sn + k.X * kd * (1 - c),
                                                  p0.Y * c + kx.Y * sn + k.Y * kd * (1 - c),
                                                  p0.Z * c + kx.Z * sn + k.Z * kd * (1 - c));
                            pin.Rot = System.Numerics.Quaternion.Normalize(hdq * pin.Rot);
                        }
                        double plen = System.Math.Max(System.Math.Sqrt(pin.Pos.X * pin.Pos.X + pin.Pos.Y * pin.Pos.Y + pin.Pos.Z * pin.Pos.Z), 1);
                        if (hdt > 0) pin.Pos += pin.Pos * (hv.Value * hdt / plen);       // lowering (up +)
                        // as the pad's pin: it holds the centre of mass, and vented that one moves inside the hull, which stays where it is (366)
                        if (hcom != pin.Com) { pin.Pos = Moved(pin.Pos, pin.Com, hcom, FromBepu(pin.Rot)); pin.Com = hcom; }
                        if (pin.Seat is { Done: false } seat)
                        {
                            doubleQuat at = FromBepu(pin.Rot);
                            seat.Step(hdt, ref pin.Pos, ref at, out seatV, out seatW);
                            pin.Rot = new System.Numerics.Quaternion((float)at.X, (float)at.Y, (float)at.Z, (float)at.W);
                        }
                        double3 hlocal = pin.Pos - ho.PositionBub;
                        hb.Pose.Position = new Vector3((float)hlocal.X, (float)hlocal.Y, (float)hlocal.Z);
                        hb.Pose.Orientation = pin.Rot;
                    }
                    pin.Height = (pin.Pos - hcom.Transform(FromBepu(pin.Rot))).Length();
                    double3 upv = pin.Pos * (1.0 / System.Math.Max(pin.Pos.Length(), 1));
                    double3 hvel = double3.Cross(hom, pin.Pos) + upv * hv.Value + seatV;
                    if (pin.Seat != null) hvel -= ho.VelocityBub;
                    hb.Awake = true;
                    hb.Velocity.Linear = new Vector3((float)hvel.X, (float)hvel.Y, (float)hvel.Z);
                    hb.Velocity.Angular = new Vector3((float)(hom.X + seatW.X), (float)(hom.Y + seatW.Y), (float)(hom.Z + seatW.Z));
                    continue;
                }
                if (!States.TryGetValue(v, out var st) || !st.AnchorPhysics)
                {
                    if (st != null) st.HasPin = false;
                    continue;
                }
                // An anchored tower is held by us, not by its contacts, so KSA never saw it touch the ground: once the
                // active vehicle went far (booster over 100 km away) KSA put it "on rails" in FREE FALL and it sank
                // through the planet - the tower vanished mid-flight. Flag it as resting on the terrain: off-physics it
                // then sleeps where it stands (Landed).
                try
                {
                    ref VehicleProperties np = ref kv.Value.GetNewProps();
                    if (!np.Situation.HasTerrainContact()) np.Situation = np.Situation.WithTerrainContact(true);
                }
                catch
                {
                }
                BodyReference body = sim.Bodies[kv.Key];
                if (!body.Exists) continue;
                if (st.Park)
                {
                    // on rails, resting on the terrain only (not "in the ocean"), still, asleep: KSA then keeps it fixed
                    // to the ground analytically. The pin is taken again when it wakes (the ground has turned meanwhile).
                    try
                    {
                        ref VehicleProperties pp = ref kv.Value.GetNewProps();
                        pp.Situation = Situation.Landed;
                    }
                    catch
                    {
                    }
                    st.HasPin = false;
                    body.Velocity.Linear = Vector3.Zero;
                    body.Velocity.Angular = Vector3.Zero;
                    if (body.Awake) body.Awake = false;
                    continue;
                }
                ref readonly BubbleOrigin origin = ref kv.Value.Origin;
                double3 omega = origin.BubFrame.IsCci() ? origin.Parent.GetAngularVelocityCci() : double3.Zero;
                // Hard pin (user 10-09: "fija la plataforma, se mueve SIEMPRE"): zeroing the velocity left the contact
                // solver free to push the pad metres up out of the ground. The pose taken when it was anchored turns with
                // the planet (omega x dt per step) and is imposed every step.
                double3 cur = origin.PositionBub + new double3(body.Pose.Position.X, body.Pose.Position.Y, body.Pose.Position.Z);
                if (!st.HasPin)
                {
                    st.PinPos = double.IsFinite(st.PinRadius) ? cur * (st.PinRadius / cur.Length()) : cur;
                    st.PinRadius = double.NaN;
                    st.PinRot = body.Pose.Orientation;
                    st.PinCom = double3.Unpack(kv.Value.GetNewProps().CenterOfMassAsmb);
                    st.HasPin = true;
                    // a launch pad of Starbase stands straight up, on its foot as it is
                    if (st.Mount is { } foot && StarbasePad.FreeStanding(v))
                    {
                        doubleQuat straight = FromBepu(st.PinRot);
                        double lean = Straighten(ref st.PinPos, ref straight, foot.PositionVehicleAsmb - st.PinCom, new double3(1, 0, 0).Transform(foot.Asmb2VehicleAsmb), st.Seq == null ? MostLean : 1.5);
                        if (lean > 0) st.PinRot = body.Pose.Orientation = new System.Numerics.Quaternion((float)straight.X, (float)straight.Y, (float)straight.Z, (float)straight.W);
                        if (Math.Abs(lean) > 0.02 * Math.PI / 180) Log.Info(System.FormattableString.Invariant($"tower '{v.Id}': leaned {Math.Abs(lean) * 180 / Math.PI:0.000} deg as it was anchored{(lean > 0 ? ", set upright" : " - left so")}"));
                    }
                    double3 first = st.PinPos - origin.PositionBub;
                    body.Pose.Position = new Vector3((float)first.X, (float)first.Y, (float)first.Z);
                }
                else
                {
                    double dtp = simStep.DeltaTime;
                    double w = System.Math.Sqrt(omega.X * omega.X + omega.Y * omega.Y + omega.Z * omega.Z);
                    if (w > 0 && dtp > 0)
                    {
                        var axis = new Vector3((float)(omega.X / w), (float)(omega.Y / w), (float)(omega.Z / w));
                        var dq = System.Numerics.Quaternion.CreateFromAxisAngle(axis, (float)(w * dtp));
                        // position in double: rotate about the planet axis by w dt (Rodrigues)
                        double ang = w * dtp, c = System.Math.Cos(ang), sn = System.Math.Sin(ang);
                        double3 k = new double3(omega.X / w, omega.Y / w, omega.Z / w);
                        double3 p0 = st.PinPos;
                        double kd = k.X * p0.X + k.Y * p0.Y + k.Z * p0.Z;
                        double3 kx = new double3(k.Y * p0.Z - k.Z * p0.Y, k.Z * p0.X - k.X * p0.Z, k.X * p0.Y - k.Y * p0.X);
                        st.PinPos = new double3(p0.X * c + kx.X * sn + k.X * kd * (1 - c),
                                                p0.Y * c + kx.Y * sn + k.Y * kd * (1 - c),
                                                p0.Z * c + kx.Z * sn + k.Z * kd * (1 - c));
                        st.PinRot = System.Numerics.Quaternion.Normalize(dq * st.PinRot);
                    }
                    // the pin holds the centre of mass: filled or emptied that one moves, and the whole pad went with it (12-26: 0.77 m up as the stack was emptied)
                    double3 com = double3.Unpack(kv.Value.GetNewProps().CenterOfMassAsmb);
                    if (com != st.PinCom) { st.PinPos = Moved(st.PinPos, st.PinCom, com, FromBepu(st.PinRot)); st.PinCom = com; }
                    double3 local = st.PinPos - origin.PositionBub;
                    body.Pose.Position = new Vector3((float)local.X, (float)local.Y, (float)local.Z);
                    body.Pose.Orientation = st.PinRot;
                }
                body.Awake = true;
                double3 pos = st.PinPos;
                double3 vg = double3.Cross(omega, pos);
                body.Velocity.Linear = new Vector3((float)vg.X, (float)vg.Y, (float)vg.Z);
                body.Velocity.Angular = new Vector3((float)omega.X, (float)omega.Y, (float)omega.Z);
            }
        }
        catch
        {
            // never break KSA's physics
        }
    }


    private static readonly ConditionalWeakTable<KeyframeAnimationModule, StrongBox<float>> LastGoal = new();

    private static void EditorAnimPrefix(PartTree tree)
    {
        try { SyncClips(tree.Parts); }
        catch { }
    }

    public static void SyncClips(ReadOnlySpan<Part> parts)
    {
        Load();
        if (_clips == null) return;
        foreach (Part p in parts)
        {
            if (!_clips.TryGetValue(p.Template.Id, out var map)) continue;
            foreach (var info in map.Values)
            {
                var mods = ClipModules(p, info.Clip);
                if (mods.Count < 2) continue;
                float? moved = null;
                foreach (var a in mods)
                {
                    var box = LastGoal.GetValue(a, x => new StrongBox<float>(x.TimeGoal));
                    if (a.TimeGoal != box.Value && moved == null) moved = a.TimeGoal / System.Math.Max(a.Shared.Duration, 1e-6f);
                }
                foreach (var a in mods)
                {
                    if (moved != null) a.TimeGoal = (float)(moved.Value * a.Shared.Duration);
                    LastGoal.GetValue(a, x => new StrongBox<float>(x.TimeGoal)).Value = a.TimeGoal;
                }
            }
        }
    }

    public static List<(Part part, string[] clips)> AnimatedParts(Vehicle v)
    {
        Load();
        var list = new List<(Part, string[])>();
        if (_clips == null) return list;
        foreach (Part p in v.Parts.Parts)
            if (_clips.TryGetValue(p.Template.Id, out var map) && map.Count > 0)
            {
                // clips merged by the converter keep their old names as aliases of one module: list each module once
                var names = new List<string>();
                foreach (var kv in map)
                {
                    bool alias = false;
                    foreach (var o in map)
                        if (o.Key != kv.Key && o.Value.Modules.Length == 1 && kv.Value.Modules.Length == 1 &&
                            o.Value.Modules[0] == kv.Value.Modules[0] && o.Value.Modules[0].EndsWith("_" + o.Key, StringComparison.Ordinal) &&
                            !kv.Value.Modules[0].EndsWith("_" + kv.Key, StringComparison.Ordinal))
                        { alias = true; break; }
                    if (!alias) names.Add(kv.Key);
                }
                names.Sort(StringComparer.Ordinal);
                list.Add((p, names.ToArray()));
            }
        return list;
    }

    public static Vehicle? NearestGround(Vec3 posCci, double range = 20_000)
    {
        Vehicle? best = null;
        double bestD = range;
        lock (Towers)
        {
            for (int i = Towers.Count - 1; i >= 0; i--)
            {
                if (!Towers[i].TryGetTarget(out var v)) { Towers.RemoveAt(i); continue; }
                double d;
                try { d = (KsaBridge.V(v.Orbit.StateVectors.PositionCci) - posCci).Length; }
                catch { continue; }
                if (d < bestD) { bestD = d; best = v; }
            }
        }
        return best;
    }

    // ---------------------------------------------------------------------------------------------
    // Mechazilla
    // ---------------------------------------------------------------------------------------------

    private static List<KeyframeAnimationModule> ClipModules(Part mz, string clip)
    {
        Load();
        var list = new List<KeyframeAnimationModule>();
        if (_clips == null || !_clips.TryGetValue(mz.Template.Id, out var map) || !map.TryGetValue(clip, out var info)) return list;
        var ids = new HashSet<string>(info.Modules);
        var seen = new HashSet<KeyframeAnimationModule>();
        void Walk(Part p, int depth)
        {
            foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>())
                if (ids.Contains(a.TemplateId) && seen.Add(a)) list.Add(a);
            if (depth > 16) return;
            foreach (Part c in p.SubParts) Walk(c, depth + 1);
        }
        foreach (KeyframeAnimationModule a in mz.SubtreeModules.Get<KeyframeAnimationModule>())
            if (ids.Contains(a.TemplateId) && seen.Add(a)) list.Add(a);
        Walk(mz, 0);
        return list;
    }

    /// <summary>Moves a Mechazilla clip towards `fraction` (0..1) of its travel; returns its current fraction.</summary>
    public static double Drive(Part mz, string clip, double fraction)
    {
        double cur = double.NaN;
        foreach (var a in ClipModules(mz, clip))
        {
            float d = a.Shared.Duration;
            float goal = (float)(System.Math.Clamp(fraction, 0, 1) * d);
            if (System.Math.Abs(a.TimeGoal - goal) > 1e-4f) a.TimeGoal = goal;
            LastGoal.GetValue(a, x => new StrongBox<float>(x.TimeGoal)).Value = a.TimeGoal;
            if (double.IsNaN(cur)) cur = CurrentFraction(mz, a);
        }
        return cur;
    }

    private static double CurrentFraction(Part mz, KeyframeAnimationModule a)
    {
        try
        {
            Part? owner = a.Parent;
            if (owner != null && owner.Tree.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList list))
                return list.GetModuleAndState(a).State.TimeCurrent / System.Math.Max(a.Shared.Duration, 1e-6f);
        }
        catch
        {
        }
        return a.TimeGoal / System.Math.Max(a.Shared.Duration, 1e-6f);
    }

    /// <summary>The landing rails of the left (A14) and the right (A0) arm, each to its own height.</summary>
    public static void DriveRails(Part mz, double left, double right)
    {
        DrivePair(mz, "Rails", left, right);
    }

    /// <summary>The pushers of the left and the right arm, each to its own place.</summary>
    public static void DrivePushers(Part mz, double left, double right) => DrivePair(mz, "Pushers", left, right);

    /// <summary>Where the left arm's pusher is, 0..1; NaN: it has none.</summary>
    public static double PusherAt(Part mz)
    {
        foreach (var a in ClipModules(mz, "Pushers"))
            if (a.TemplateId.Contains("_A14_")) return CurrentFraction(mz, a);
        return double.NaN;
    }

    /// <summary>What the catch left in the arms has the pushers at it, and they go back when it is gone. Only looks (ArmsLogic.PushTo).</summary>
    private static void Pushers(Vehicle tower, State st, Part mz)
    {
        double now = KsaBridge.Now, dt = double.IsNaN(st.PushSeen) ? 0 : System.Math.Clamp(now - st.PushSeen, 0, 30);
        st.PushSeen = now;
        if (GroundCrew.GroundOps.ArmsBusy(tower)) { st.Push = PusherAt(mz); return; }          // the ground crew's job moves them; called off half way, they go back from where they are
        Vehicle? held = st.Seq is { Stage: not (3 or 4) } q && !q.Held.IsDisposed ? q.Held : null;
        if (held == null && double.IsNaN(st.Push)) return;
        bool booster = st.PushBooster;
        double to = 0;
        if (held != null && GroundCrew.Body.Of(held) is { } b)
        {
            booster = st.PushBooster = b.Booster;
            Vec3 up = KsaBridge.V(tower.Orbit.StateVectors.PositionCci).Normalized();
            to = GroundCrew.ArmsLogic.PushTo((PosCci(held, b.Ref.PositionVehicleAsmb) - PosCci(tower, mz.PositionVehicleAsmb)).RejectFrom(up).Length, booster);
        }
        if (double.IsNaN(st.Push)) { st.Push = PusherAt(mz); if (double.IsNaN(st.Push)) return; }
        if (System.Math.Abs(to - st.Push) > 0.001) st.Push = GroundCrew.ArmsLogic.PushStep(st.Push, to, dt);          // 1 cm: what hangs still leaves them still, and the tower may park
        DrivePushers(mz, st.Push, GroundCrew.ArmsLogic.PushRight(st.Push, booster));
        if (held == null && st.Push <= 0.001) { DrivePushers(mz, 0, 0); st.Push = double.NaN; }
    }

    private static void DrivePair(Part mz, string clip, double left, double right)
    {
        foreach (var a in ClipModules(mz, clip))
        {
            float goal = (float)(System.Math.Clamp(a.TemplateId.Contains("_A14_") ? left : right, 0, 1) * a.Shared.Duration);
            if (System.Math.Abs(a.TimeGoal - goal) > 1e-4f) a.TimeGoal = goal;
            LastGoal.GetValue(a, x => new StrongBox<float>(x.TimeGoal)).Value = a.TimeGoal;
        }
    }

    /// <summary>Seconds a clip takes from end to end.</summary>
    public static double Length(Part mz, string clip)
    {
        foreach (var a in ClipModules(mz, clip)) return System.Math.Max(a.Shared.Duration, 1e-6f);
        return 1;
    }

    /// <summary>Where a clip will be (0..1) after a step of dt seconds.</summary>
    public static double Soon(Part mz, string clip, double dt)
    {
        foreach (var a in ClipModules(mz, clip))
        {
            double d = System.Math.Max(a.Shared.Duration, 1e-6f), cur = CurrentFraction(mz, a), r = dt / d;
            return cur + System.Math.Clamp(a.TimeGoal / d - cur, -r, r);
        }
        return double.NaN;
    }

    /// <summary>Commanded position (0..1) of a clip.</summary>
    public static double Goal(Part part, string clip)
    {
        foreach (var a in ClipModules(part, clip)) return a.TimeGoal / System.Math.Max(a.Shared.Duration, 1e-6f);
        return double.NaN;
    }

    public static double Current(Part mz, string clip)
    {
        foreach (var a in ClipModules(mz, clip)) return CurrentFraction(mz, a);
        return double.NaN;
    }

    /// <summary>Arm position (0..1) whose inner gap is `gap` metres (closing side of the travel).</summary>
    /// <summary>Gap of the converter's table at an arm fraction (m), NaN if none.</summary>
    public static double GapAt(Part mz, double frac)
    {
        Load();
        if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return double.NaN;
        int k = 0;
        for (int i = 0; i < ci.ArmFrac.Length; i++)
            if (System.Math.Abs(ci.ArmFrac[i] - frac) < System.Math.Abs(ci.ArmFrac[k] - frac)) k = i;
        return ci.Gap[k];
    }

    public static double ArmsForGap(Part mz, double gap)
    {
        Load();
        if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length < 2) return 0.5;
        // the closing branch: gap decreasing from open to the first crossing
        double best = ci.ArmFrac[0];
        for (int i = 1; i < ci.ArmFrac.Length; i++)
        {
            if (ci.Gap[i] > ci.Gap[i - 1]) break;
            if (ci.Gap[i] <= gap)
            {
                double f = (gap - ci.Gap[i]) / System.Math.Max(ci.Gap[i - 1] - ci.Gap[i], 1e-6);
                return ci.ArmFrac[i] + (ci.ArmFrac[i - 1] - ci.ArmFrac[i]) * f;
            }
            best = ci.ArmFrac[i];
        }
        return best;
    }

    /// <summary>Catch point (CCI) of a Mechazilla with its arms at `armFrac` and its trolley where it is now.</summary>
    public static bool CatchPoint(Vehicle tower, Part mz, double armFrac, out Vec3 pointCci)
    {
        pointCci = Vec3.Zero;
        Load();
        if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return false;
        int k = 0;
        for (int i = 0; i < ci.ArmFrac.Length; i++)
            if (System.Math.Abs(ci.ArmFrac[i] - armFrac) < System.Math.Abs(ci.ArmFrac[k] - armFrac)) k = i;
        double tr = Current(mz, "Lift");
        if (double.IsNaN(tr)) tr = 0;
        double3 local = ci.Center[k] + ci.Trolley * tr;
        double3 asmb = mz.PositionVehicleAsmb + local.Transform(mz.Asmb2VehicleAsmb);
        // vehicle asmb -> CCI: position of the vehicle + body rotation of (asmb - CoM)
        double3 rel = asmb - tower.CenterOfMassAsmb;
        pointCci = KsaBridge.V(tower.Orbit.StateVectors.PositionCci) + KsaBridge.V(rel.Transform(tower.GetBody2Cci()));
        return true;
    }

    /// <summary>
    /// Real gap between the chopsticks (m), measured on their render meshes: rays from the catch point (raised by `dz`) out
    /// to each arm, across the arms' axis. The converter's gap table said 9.2 m at the ship's closing fraction, yet a
    /// ship fell 19 m between "closed" arms without touching them (10-13 drop). Returns (to the left arm, to the right).
    /// </summary>
    /// <summary>Height (m, above the catch point) of the first chopstick / rail surface under a point `side` metres from the
    /// catch point across the arms (+ towards the left arm), from a ray cast straight down from 6 m up; NaN = nothing.</summary>
    public static double MeasureTopAt(Vehicle tower, Part mz, double side)
    {
        try
        {
            Load();
            if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return double.NaN;
            var (ctr, upA, lat) = CatchFrame(mz, ci);
            if (double3.Dot(lat, lat) < 1e-6) return double.NaN;
            double3 o = ctr + lat * side + upA * 6;
            double hit = CastAll(mz, new Ray(o, -upA));
            return double.IsFinite(hit) ? 6 - hit : double.NaN;
        }
        catch { return double.NaN; }
    }

    /// <summary>The catch point with the trolley at the top (vehicle assembly frame), the arms at this fraction.</summary>
    public static double3 CatchAsmb(Part mz, double armFrac)
    {
        Load();
        if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return mz.PositionVehicleAsmb;
        int k = 0;
        for (int i = 0; i < ci.ArmFrac.Length; i++) if (System.Math.Abs(ci.ArmFrac[i] - armFrac) < System.Math.Abs(ci.ArmFrac[k] - armFrac)) k = i;
        return mz.PositionVehicleAsmb + ci.Center[k].Transform(mz.Asmb2VehicleAsmb);
    }

    /// <summary>How far the tower reaches out toward a ship in the arms: rays cast horizontally from 40 m out, back along
    /// the arms' axis toward the tower column, `dz` above the catch point and `acr` across it; returns the distance
    /// from the catch point to the first tower surface hit (m, toward the tower), NaN when nothing is hit.</summary>
    public static double MeasureTowerFace(Vehicle tower, Part mz, double dz, double acr)
    {
        try
        {
            Load();
            if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return double.NaN;
            var (ctr, upA, lat) = CatchFrame(mz, ci);
            if (double3.Dot(lat, lat) < 1e-6) return double.NaN;
            Part? core = null;
            foreach (Part p in tower.Parts.Parts) if (p.Template.Id.StartsWith("KJGSE_TOWER", StringComparison.Ordinal)) { core = p; break; }
            if (core == null) return double.NaN;
            double3 outA = double3.Normalize(double3.Cross(upA, lat));
            if (double3.Dot(ctr - core.PositionVehicleAsmb, outA) < 0) outA = -outA;
            double3 o = ctr + upA * dz + lat * acr + outA * 40;
            var ray = new Ray(o, -outA);
            double4x4 id = double4x4.Identity;
            double best = double.PositiveInfinity;
            void Walk(Part p, int depth)
            {
                if (p.RayCastEgoSubPart(in id, ray, out double mn, out _, out _, out _, out _, out _) && mn > 0 && mn < best) best = mn;
                if (depth > 16) return;
                foreach (Part c in p.SubParts) Walk(c, depth + 1);
            }
            foreach (Part p in tower.Parts.Parts) { Walk(p, 0); }
            return double.IsFinite(best) ? 40 - best : double.NaN;
        }
        catch { return double.NaN; }
    }

    private static (double3 ctr, double3 up, double3 lat) CatchFrame(Part mz, CatchInfo ci)
    {
        double armNow = Current(mz, "ArmLeft");
        int k = 0;
        for (int i = 0; i < ci.ArmFrac.Length; i++)
            if (System.Math.Abs(ci.ArmFrac[i] - armNow) < System.Math.Abs(ci.ArmFrac[k] - armNow)) k = i;
        double tr = Current(mz, "Lift");
        if (double.IsNaN(tr)) tr = 0;
        double3 upA = double3.Normalize(new double3(0, 0, 1).Transform(mz.Asmb2VehicleAsmb));
        double3 ctr = mz.PositionVehicleAsmb + (ci.Center[k] + ci.Trolley * tr).Transform(mz.Asmb2VehicleAsmb);
        double3 Centroid(string clip)
        {
            double3 sum = double3.Zero; int n = 0;
            if (_clips == null || !_clips.TryGetValue(mz.Template.Id, out var map) || !map.TryGetValue(clip, out var info)) return sum;
            var ids = new HashSet<string>(info.Modules);
            void Walk(Part p, int depth)
            {
                foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>())
                    if (ids.Contains(a.TemplateId)) { foreach (Part c in p.SubParts) { sum += c.PositionVehicleAsmb; n++; } break; }
                if (depth > 16) return;
                foreach (Part c in p.SubParts) Walk(c, depth + 1);
            }
            Walk(mz, 0);
            return n > 0 ? sum / n : sum;
        }
        double3 lat = Centroid("ArmLeft") - Centroid("ArmRight");
        lat -= upA * double3.Dot(lat, upA);
        return (ctr, upA, double3.Dot(lat, lat) > 1e-6 ? double3.Normalize(lat) : double3.Zero);
    }

    private static double CastAll(Part mz, Ray ray)
    {
        double4x4 id = double4x4.Identity;
        double best = double.PositiveInfinity;
        void Walk(Part p, int depth)
        {
            if (p.RayCastEgoSubPart(in id, ray, out double mn, out _, out _, out _, out _, out _) && mn > 0 && mn < best) best = mn;
            if (depth > 16) return;
            foreach (Part c in p.SubParts) Walk(c, depth + 1);
        }
        foreach (Part c in mz.SubParts) Walk(c, 0);
        return best;
    }

    public static (double left, double right) MeasureArmGap(Vehicle tower, Part mz, double dz)
    {
        try
        {
            Load();
            if (_catch == null || !_catch.TryGetValue(mz.Template.Id, out var ci) || ci.ArmFrac.Length == 0) return (double.NaN, double.NaN);
            double armNow = Current(mz, "ArmLeft");
            int k = 0;
            for (int i = 0; i < ci.ArmFrac.Length; i++)
                if (System.Math.Abs(ci.ArmFrac[i] - armNow) < System.Math.Abs(ci.ArmFrac[k] - armNow)) k = i;
            double tr = Current(mz, "Lift");
            if (double.IsNaN(tr)) tr = 0;
            double3 upA = new double3(0, 0, 1).Transform(mz.Asmb2VehicleAsmb);
            double3 ctr = mz.PositionVehicleAsmb + (ci.Center[k] + ci.Trolley * tr).Transform(mz.Asmb2VehicleAsmb) + upA * dz;
            double3 Centroid(string clip)
            {
                double3 sum = double3.Zero; int n = 0;
                if (_clips == null || !_clips.TryGetValue(mz.Template.Id, out var map) || !map.TryGetValue(clip, out var info)) return sum;
                var ids = new HashSet<string>(info.Modules);
                void Walk(Part p, int depth)
                {
                    foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>())
                        if (ids.Contains(a.TemplateId)) { foreach (Part c in p.SubParts) { sum += c.PositionVehicleAsmb; n++; } break; }
                    if (depth > 16) return;
                    foreach (Part c in p.SubParts) Walk(c, depth + 1);
                }
                Walk(mz, 0);
                return n > 0 ? sum / n : sum;
            }
            double3 lat = Centroid("ArmLeft") - Centroid("ArmRight");
            lat -= upA * double3.Dot(lat, upA);
            if (double3.Dot(lat, lat) < 1e-6) return (double.NaN, double.NaN);
            lat = double3.Normalize(lat);
            double4x4 id = double4x4.Identity;
            double Cast(double3 dir)
            {
                var ray = new Ray(ctr, dir);
                double best = double.PositiveInfinity;
                void Walk(Part p, int depth)
                {
                    if (p.RayCastEgoSubPart(in id, ray, out double mn, out _, out _, out _, out _, out _) && mn > 0 && mn < best) best = mn;
                    if (depth > 16) return;
                    foreach (Part c in p.SubParts) Walk(c, depth + 1);
                }
                foreach (Part c in mz.SubParts) Walk(c, 0);
                return best;
            }
            return (Cast(lat), Cast(-lat));
        }
        catch (Exception ex)
        {
            Log.Warn($"arm gap: {ex.Message}");
            return (double.NaN, double.NaN);
        }
    }

    /// <summary>Positions (CCI) of the landing-rail pieces (subparts moved by a LandingRails clip); empty if none.</summary>
    public static List<Vec3> RailPoints(Vehicle tower, Part mz)
    {
        var pts = new List<Vec3>();
        try
        {
            void Walk(Part p, int depth)
            {
                foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>())
                    if (a.TemplateId.Contains("Rails", StringComparison.Ordinal))
                    {
                        foreach (Part c in p.SubParts) pts.Add(PosCci(tower, c.PositionVehicleAsmb));
                        break;
                    }
                if (depth > 16) return;
                foreach (Part c in p.SubParts) Walk(c, depth + 1);
            }
            Walk(mz, 0);
        }
        catch
        {
        }
        return pts;
    }

    /// <summary>Position (CCI) of one chopstick (the subpart whose id contains `clip`, e.g. "ArmLeft"), or NaN.</summary>
    public static Vec3 ArmPosition(Vehicle tower, Part mz, string clip)
    {
        Part? Find(Part p, int depth)
        {
            foreach (Part sp in p.SubParts)
            {
                if (sp.Template.Id.Contains(clip, StringComparison.Ordinal)) return sp;
                if (depth < 6 && Find(sp, depth + 1) is Part f) return f;
            }
            return null;
        }
        try
        {
            Part? arm = Find(mz, 0);
            if (arm != null) return PosCci(tower, arm.PositionVehicleAsmb);
            Load();
            if (_clips != null && _clips.TryGetValue(mz.Template.Id, out var map) && map.TryGetValue(clip, out var info))
            {
                var ids = new HashSet<string>(info.Modules);
                Vec3 sum = Vec3.Zero;
                int n = 0;
                void Walk(Part p, int depth)
                {
                    foreach (KeyframeAnimationModule a in p.Modules.Get<KeyframeAnimationModule>())
                        if (ids.Contains(a.TemplateId))
                        {
                            foreach (Part c in p.SubParts) { sum += PosCci(tower, c.PositionVehicleAsmb); n++; }
                            break;
                        }
                    if (depth > 16) return;
                    foreach (Part c in p.SubParts) Walk(c, depth + 1);
                }
                Walk(mz, 0);
                if (n > 0) return sum / n;
            }
        }
        catch
        {
        }
        return new Vec3(double.NaN, double.NaN, double.NaN);
    }

    /// <summary>Every tower with a Mechazilla on this body, whatever build or save it came from: the vehicles of the
    /// system scanned now (a tower is otherwise only known once its physics step has run this session).</summary>
    public static List<(Vehicle tower, Part mz)> CatchTowers(IParentBody body)
    {
        Load();
        var list = new List<(Vehicle, Part)>();
        var system = Universe.CurrentSystem;
        if (system == null) return list;
        foreach (Vehicle v in system.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed || v.Orbit.Parent != body) continue;
            var st = States.GetOrCreateValue(v);
            int count;
            try { count = v.Parts.Count; } catch { continue; }
            if (count != st.PartCount) { try { ScanParts(v, st, count, KsaBridge.Now); } catch { continue; } }
            if (st.Mechazilla != null) list.Add((v, st.Mechazilla));
        }
        return list;
    }

    /// <summary>This Mechazilla still stands in this vehicle.</summary>
    public static bool Has(Vehicle tower, Part mz)
    {
        try { return !tower.IsDisposed && States.TryGetValue(tower, out var st) && st.PartCount == tower.Parts.Count && ReferenceEquals(st.Mechazilla, mz); }
        catch { return false; }
    }

    /// <summary>The vehicle this very Mechazilla is in now, or null.</summary>
    public static (Vehicle tower, Part mz)? Holding(IParentBody body, Part mz)
    {
        foreach (var t in CatchTowers(body)) if (ReferenceEquals(t.mz, mz)) return t;
        return null;
    }

    /// <summary>The vehicle a Mechazilla is in now; made anew with its stack: the one that stands at the same place (the two towers are 378 m apart).</summary>
    public static (Vehicle tower, Part mz)? Follow(IParentBody body, Part mz, Vec3 siteCci)
    {
        (Vehicle, Part)? near = null;
        double best = 150;
        foreach (var t in CatchTowers(body))
        {
            if (ReferenceEquals(t.mz, mz)) return t;
            double d = (KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci) - siteCci).RejectFrom(siteCci.Normalized()).Length;          // sideways: a tower's own centre is under the ground
            if (d < best) { best = d; near = t; }
        }
        return near;
    }

    /// <summary>The catch tower with this vehicle id on this body (the pilot's choice), or null.</summary>
    public static (Vehicle tower, Part mz)? CatchTower(IParentBody body, string id)
    {
        foreach (var t in CatchTowers(body)) if (t.tower.Id == id) return t;
        return null;
    }

    /// <summary>Nearest anchored tower with a Mechazilla within `range` metres of a position (CCI).</summary>
    public static (Vehicle tower, Part mz)? Nearest(Vec3 posCci, double range = 20_000)
    {
        (Vehicle, Part)? best = null;
        double bestD = range;
        lock (Towers)
        {
            for (int i = Towers.Count - 1; i >= 0; i--)
            {
                if (!Towers[i].TryGetTarget(out var v))
                {
                    Towers.RemoveAt(i);
                    continue;
                }
                if (!States.TryGetValue(v, out var st) || st.Mechazilla == null) continue;
                double d;
                try { d = (KsaBridge.V(v.Orbit.StateVectors.PositionCci) - posCci).Length; }
                catch { continue; }
                if (d < bestD)
                {
                    bestD = d;
                    best = (v, st.Mechazilla);
                }
            }
        }
        return best;
    }
}
