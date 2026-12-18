using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using BepuUtilities.Memory;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Landing-leg suspension ported from the old part format (ModuleWheelSuspension + its VPWheelCollider). KSA has no wheels.
///
/// Physics: every physics step a ray is cast per deployed leg from the top of the stroke down through the foot
/// against the static world (terrain, pads). Compression c (0..suspensionDistance) gives a force along the leg
/// axis computed with old own law: spring = springTweakable * springRatio * vesselMass[t] * (c/travel) *
/// BoostCurve(...), clamped as the old part format clamps it (5000-10000 kN/m, never below what holds the leg's share of the
/// weight at full stroke, as Unity's wheel does); damper = sqrt(spring * damperRatio * fudge) * damperTweakable.
/// Plus foot friction. Forces go into KSA's force sum (PhysicsStates.ComputeDerivatives).
///
/// Visual, like the old part format: the suspension transform (piston + foot) rises by the compression and every look-at piston
/// of the leg re-aims at its target (the whole Falcon strut pivots towards its moving target point).
///
/// Data per leg part: mods/KittenJebParts/legs.json (tools/ksp2ksa). The leg's rigid colliders were lifted by the
/// converter so they only touch the ground when the suspension bottoms out.
/// </summary>
internal static class LegSuspension
{
    internal sealed record RotatorDef(string Sub, double3 Look, string TargetSub, double3 TargetPos, bool TargetMoves, string[] Kids);

    internal sealed record LegDef(double3 Foot, double3 Axis, string RefSub, double3 RefUp, double Travel,
        double SpringRatio, double DamperRatio, double BoostRatio, string[] Moving, RotatorDef[] Rotators,
        double3 Host, double3 HostUp, double Radius, double Offset, double Anchor, double3? SuspDefault, bool CreepHold = true);

    private static Dictionary<string, LegDef[]>? _defs;

    internal static Dictionary<string, LegDef[]> Defs
    {
        get
        {
            if (_defs != null) return _defs;
            var map = new Dictionary<string, LegDef[]>();
            string dllDir = Path.GetDirectoryName(typeof(LegSuspension).Assembly.Location) ?? ".";
            string modsDir = Path.GetDirectoryName(dllDir) ?? ".";
            string path = Path.Combine(modsDir, "KittenJebParts", "legs.json");
            try
            {
                if (File.Exists(path))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    foreach (var part in doc.RootElement.EnumerateObject())
                    {
                        var list = new List<LegDef>();
                        foreach (var f in part.Value.EnumerateArray())
                        {
                            if (!f.TryGetProperty("host", out _)) continue;      // old format
                            var rots = new List<RotatorDef>();
                            if (f.TryGetProperty("rotators", out var ra))
                            {
                                foreach (var r in ra.EnumerateArray())
                                {
                                    var kids = new List<string>();
                                    if (r.TryGetProperty("kids", out var ka)) foreach (var kk in ka.EnumerateArray()) kids.Add(kk.GetString() ?? "");
                                    rots.Add(new RotatorDef(r.GetProperty("sub").GetString() ?? "", V(r, "look"), r.GetProperty("tsub").GetString() ?? "",
                                        V(r, "tpos"), r.TryGetProperty("tmove", out var tm) && tm.GetBoolean(), kids.ToArray()));
                                }
                            }
                            var moving = new List<string>();
                            if (f.TryGetProperty("moving", out var ma))
                                foreach (var m in ma.EnumerateArray()) moving.Add(m.GetString() ?? "");
                            list.Add(new LegDef(V(f, "foot"), double3.Normalize(V(f, "axis")), f.GetProperty("refSub").GetString() ?? "",
                                double3.Normalize(V(f, "refUp")), f.GetProperty("travel").GetDouble(), f.GetProperty("springRatio").GetDouble(),
                                f.GetProperty("damperRatio").GetDouble(), f.GetProperty("boostRatio").GetDouble(), moving.ToArray(), rots.ToArray(),
                                V(f, "host"), double3.Normalize(V(f, "hostUp")), f.GetProperty("radius").GetDouble(),
                                f.GetProperty("offset").GetDouble(), f.GetProperty("anchor").GetDouble(),
                                f.TryGetProperty("suspDefault", out var sd) && sd.ValueKind == JsonValueKind.Array ? V(f, "suspDefault") : null,
                                // creepHold false: friction only stops the foot sliding, no pull back to where it planted
                                // (the HLS's four anchors pulled against each other and tipped it over, 10-25)
                                !f.TryGetProperty("creepHold", out var ch) || ch.ValueKind != JsonValueKind.False));
                        }
                        if (list.Count > 0) map[part.Name] = list.ToArray();
                    }
                    Log.Info($"leg suspension: {map.Count} leg part template(s) from {path}");
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"leg suspension: could not read {path}: {ex.Message}");
            }
            return _defs = map;

            static double3 V(JsonElement e, string k) { var a = e.GetProperty(k); return new double3(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble()); }
        }
    }

    public static bool IsSuspensionLeg(string templateId) => Defs.ContainsKey(templateId);

    // --------------------------------------------------------------------------------------------
    // Per-vehicle state
    // --------------------------------------------------------------------------------------------

    /// <summary>A subpart KittenJeb moves: its pose from the animation (base) and what KittenJeb last wrote.</summary>
    internal sealed class Driven
    {
        public required Part Sub;
        public double3 BasePos;
        public doubleQuat BaseRot;
        public double3 WrittenPos = new(double.NaN, 0, 0);
        public doubleQuat WrittenRot;
        public double3 NewPos;
        public doubleQuat NewRot;
    }

    internal sealed class Rotator
    {
        public required Driven Driven;
        public required RotatorDef Def;
        public Driven[] Kids = Array.Empty<Driven>();
        public Part? Target;
    }

    internal sealed class Foot
    {
        public required Part Leg;
        public required Part Ref;
        public required LegDef Def;
        public Driven[] Moving = Array.Empty<Driven>();
        public Rotator[] Rotators = Array.Empty<Rotator>();
        public Dictionary<Part, Driven> DrivenBySub = new();
        public KeyframeAnimationModule? Anim;
        public double DeployedSince = double.NaN;
        public volatile float RayHitT = -1;
        public volatile float DiagVt, DiagOmega;
        /// <summary>Static-friction anchor: where the foot planted, absolute bubble coordinates (NaN = sliding/airborne).</summary>
        public double3 Anchor = new(double.NaN, 0, 0);
        public bool AnchorSet;
        public StaticHandle AnchorStatic;
        public Vector3 AnchorLocal;
        /// <summary>creepHold false: where the foot planted, fixed to the planet (bubble origin + contact; planet-fixed
        /// in a Ccf bubble). NaN = not set.</summary>
        public double3 PlanetAnchor = new double3(double.NaN, 0, 0);
        public volatile float Slip;
        /// <summary>Diagnostics: planet anchor resets (no ground / friction limit) and the last j / jMax.</summary>
        public volatile int ResetLost, ResetSlide;
        public volatile float FricRatio;
        /// <summary>Latest compression (m) and load (N), written by the physics thread.</summary>
        public volatile float Compression;
        public volatile float Load;
        public volatile bool Active;
        /// <summary>Compression currently shown (smoothed a little so the piston does not jitter).</summary>
        public double Shown;
        /// <summary>PartScale linear scale of the leg part (legs.json is authored at scale 1).</summary>
        public double Scale = 1;
    }

    internal sealed class State
    {
        public Foot[] Feet = Array.Empty<Foot>();
        public int PartCount = -1;
        public double LastBuild = double.NegativeInfinity;
        public volatile Snapshot? Physics;
        public long LastContactStep = -1000;
        public long Step;
        public int GroundedLast;
        /// <summary>Deployed legs near the ground: KSA must run its Bepu (collision) steps every 1/60 s.</summary>
        public volatile bool WantConstrained;
        public long ConstrainedSteps;
        /// <summary>The physics bubble's frame (diagnostics: the HLS crept over the Moon with its feet still, 10-26).</summary>
        public volatile string FrameDiag = "";
        /// <summary>Diagnostics (LegTest): the bubble origin and the body's physics position, last step.</summary>
        public double3 OriginBubDiag, OriginVelDiag, BodyPhysDiag;
    }

    internal sealed class Snapshot
    {
        public FootSnap[] Feet = Array.Empty<FootSnap>();
        public double MassKg;
    }

    internal struct FootSnap
    {
        public Foot Owner;
        public double3 PosBody;      // wheel bottom at full extension, relative to the CoM
        public double3 UpBody;       // wheel "up" (the old part format: the deploy target's +Y), unit
        public double Travel, Radius;
        public double SpringRatio, DamperRatio, BoostRatio;
        public double SpringTweak, DamperTweak, Friction, MinDamping;
        public bool CreepHold;
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();

    public static State? Get(Vehicle v) => States.TryGetValue(v, out var s) ? s : null;

    public static bool Hooked { get; private set; }

    public static bool InContact(Vehicle v)
    {
        var st = Get(v);
        return st != null && st.LastContactStep >= 0 && st.Step - st.LastContactStep <= 3;
    }

    /// <summary>Lowest foot (full extension) below the CoM along the thrust axis (m), NaN without deployed legs.</summary>
    public static double LowestFoot(Vehicle v, double3 axisAsmb)
    {
        var snap = Get(v)?.Physics;
        if (snap == null || snap.Feet.Length == 0) return double.NaN;
        double best = double.NaN;
        foreach (var f in snap.Feet)
        {
            double d = -double3.Dot(f.PosBody, axisAsmb);
            if (!(d <= best)) best = d;
        }
        return best;
    }

    // --------------------------------------------------------------------------------------------
    // Main thread
    // --------------------------------------------------------------------------------------------

    public static void Update(Vehicle vehicle)
    {
        if (Defs.Count == 0) return;
        var st = States.GetOrCreateValue(vehicle);
        double now = KsaBridge.Now;
        int count;
        try { count = vehicle.Parts.Count; }
        catch { return; }
        if (count != st.PartCount || now - st.LastBuild > 3.0 || now < st.LastBuild)
        {
            Build(vehicle, st);
            st.PartCount = count;
            st.LastBuild = now;
        }
        Publish(vehicle, st);
        if (AnimateVisual) Animate(st);
        Diagnose(vehicle, st, now);
    }

    private static readonly ConditionalWeakTable<Vehicle, object> DiagAt = new();

    /// <summary>Every 2 s near the ground with legs on board: what the suspension sees (goes to KittenJeb.log).</summary>
    private static void Diagnose(Vehicle vehicle, State st, double now)
    {
        try
        {
            if (st.Feet.Length == 0) return;
            double radar = vehicle.GetRadarAltitude();
            if (!(radar < 150)) return;
            if (DiagAt.TryGetValue(vehicle, out var o) && now - (double)o < 2 && now >= (double)o) return;
            DiagAt.AddOrUpdate(vehicle, now);
            double3 axis = double3.Normalize(double3.UnitX.Transform(vehicle.Helm2Body));
            var snap = st.Physics;
            var sb = new System.Text.StringBuilder();
            sb.Append($"legs '{vehicle.Id}': forced {st.WantConstrained}/{StepForcing}, radar {radar:0.0} m, bottom {KsaBridge.BottomOffset(vehicle):0.00} m (foot {LowestFoot(vehicle, axis):0.00}), terrain contact {vehicle.Situation.HasTerrainContact()}, steps {st.Step}, grounded {st.GroundedLast}, frame {st.FrameDiag}");
            foreach (var f in st.Feet)
            {
                string anim = f.Anim == null ? "no anim" : $"goal {f.Anim.TimeGoal:0.0}/{f.Anim.Shared.Duration:0.0}";
                double3 fp = f.Def.Host.Transform(f.Leg.Asmb2VehicleAsmb) + f.Leg.PositionVehicleAsmb;
                sb.Append($" | {f.Leg.Template.Id}: {(f.Active ? "ACTIVE" : "inactive")} ({anim}) ray {f.RayHitT:0.00} comp {f.Compression:0.00} load {f.Load / 1000:0} kN host@({fp.X:0.0},{fp.Y:0.0},{fp.Z:0.0}) vt {f.DiagVt:0.000} m/s w {f.DiagOmega:0.0e0}");
            }
            Log.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            Log.Debug($"leg suspension: diagnose failed: {ex.Message}");
        }
    }

    private static Part? SubById(Part part, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        foreach (Part sp in part.SubParts)
            if (sp.Id == id) return sp;
        return null;
    }

    private static void Build(Vehicle vehicle, State st)
    {
        var old = new Dictionary<Part, Foot>();
        foreach (var f in st.Feet) old[f.Leg] = f;
        var feet = new List<Foot>();
        try
        {
            foreach (Part part in vehicle.Parts.Parts)
            {
                if (!Defs.TryGetValue(part.Template.Id, out var defs)) continue;
                if (old.TryGetValue(part, out var keep)) { feet.Add(keep); continue; }
                var d = defs[0];
                Part? refSub = SubById(part, d.RefSub);
                if (refSub == null) continue;
                var foot = new Foot { Leg = part, Ref = refSub, Def = d };
                var anims = part.Modules.Get<KeyframeAnimationModule>();
                for (int ai = 0; ai < anims.Length; ai++) if (anims[ai].ShowDeployRetract) { foot.Anim = anims[ai]; break; }
                Driven Drive(Part sp)
                {
                    if (!foot.DrivenBySub.TryGetValue(sp, out var dr))
                    {
                        dr = new Driven { Sub = sp, BasePos = sp.PositionParentAsmb, BaseRot = sp.Asmb2ParentAsmb };
                        foot.DrivenBySub[sp] = dr;
                    }
                    return dr;
                }
                var moving = new List<Driven>();
                foreach (string id in d.Moving)
                {
                    Part? sp = SubById(part, id);
                    if (sp != null) moving.Add(Drive(sp));
                }
                var rots = new List<Rotator>();
                foreach (var r in d.Rotators)
                {
                    Part? sp = SubById(part, r.Sub);
                    if (sp == null) continue;
                    var kidsD = new List<Driven>();
                    foreach (string kid in r.Kids)
                    {
                        Part? ks = SubById(part, kid);
                        if (ks != null) kidsD.Add(Drive(ks));
                    }
                    rots.Add(new Rotator { Driven = Drive(sp), Def = r, Target = SubById(part, r.TargetSub), Kids = kidsD.ToArray() });
                }
                foot.Moving = moving.ToArray();
                foot.Rotators = rots.ToArray();
                feet.Add(foot);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"leg suspension: scan failed: {ex.Message}");
        }
        st.Feet = feet.ToArray();
    }

    /// <summary>Where the clip really is now (not where it was told to go).</summary>
    private static double AnimAt(Vehicle v, KeyframeAnimationModule a)
    {
        try
        {
            if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
                return al.GetModuleAndState(a).State.TimeCurrent;
        }
        catch { }
        return 0;
    }

    private static doubleQuat BaseRotOf(Foot f, Part sp) =>
        f.DrivenBySub.TryGetValue(sp, out var dr) && !double.IsNaN(dr.WrittenPos.X) ? dr.BaseRot : sp.Asmb2ParentAsmb;

    private static void Publish(Vehicle vehicle, State st)
    {
        var cfg = Config.Current.Suspension;
        if (!cfg.Enabled || st.Feet.Length == 0)
        {
            st.Physics = null;
            st.WantConstrained = false;
            foreach (var f in st.Feet) { f.Active = false; f.Compression = 0; }
            return;
        }
        try
        {
            double3 com = vehicle.CenterOfMassAsmb;
            var list = new List<FootSnap>(st.Feet.Length);
            foreach (var f in st.Feet)
            {
                doubleQuat legRot = f.Leg.Asmb2VehicleAsmb;
                double ks = f.Scale = PartScale.Of(f.Leg);
                double travel = System.Math.Clamp(f.Def.Travel * cfg.TravelScale * ks, 0.05, 20 * ks);
                double3 up = double3.Normalize(f.Def.HostUp.Transform(legRot));
                double3 pos = (f.Def.Host * ks).Transform(legRot) + f.Leg.PositionVehicleAsmb - up * (travel + f.Def.Radius * ks);
                // Deployed, as old ModuleWheelDeployment: the deploy animation has been told to deploy and has had
                // its full duration to get there.
                bool active = true;
                if (f.Anim != null)
                {
                    float dur = f.Anim.Shared.Duration;
                    if (f.Anim.TimeGoal >= dur - 1e-3)
                    {
                        // already out (a loaded game: the clip is at its end): at once. Waiting the deploy time dropped a landed ship 3.4 m onto its hull and
                        // KSA broke it (11-06, ExcessiveGForce 4.2 s after the load)
                        if (double.IsNaN(f.DeployedSince))
                            f.DeployedSince = AnimAt(vehicle, f.Anim) >= dur - 1e-3 ? KsaBridge.Now - dur - 1 : KsaBridge.Now;
                        active = KsaBridge.Now - f.DeployedSince >= dur + 0.2;
                    }
                    else
                    {
                        f.DeployedSince = double.NaN;
                        active = false;
                    }
                }
                f.Active = active;
                if (!active)
                {
                    f.Compression = 0;
                    f.Load = 0;
                    continue;
                }
                list.Add(new FootSnap
                {
                    Owner = f,
                    PosBody = pos - com,
                    UpBody = up,
                    Travel = travel,
                    Radius = f.Def.Radius * ks,
                    SpringRatio = f.Def.SpringRatio,
                    DamperRatio = f.Def.DamperRatio,
                    BoostRatio = f.Def.BoostRatio,
                    SpringTweak = System.Math.Clamp(cfg.SpringScale, 0.05, 20),
                    DamperTweak = System.Math.Clamp(cfg.DamperScale, 0.05, 20),
                    Friction = System.Math.Clamp(cfg.Friction, 0, 3),
                    CreepHold = f.Def.CreepHold,
                    MinDamping = System.Math.Clamp(cfg.MinDamping, 0, 5),
                });
            }
            st.Physics = list.Count == 0 ? null : new Snapshot { Feet = list.ToArray(), MassKg = vehicle.TotalMass };
            if (list.Count > 0)
            {
                double maxReach = 0;
                foreach (var fs in list) maxReach = System.Math.Max(maxReach, fs.Travel + 2 * fs.Radius);
                double radar = vehicle.GetRadarAltitude();
                double bottom = KsaBridge.BottomOffset(vehicle);
                st.WantConstrained = double.IsFinite(radar) && radar - bottom < maxReach + 30;
            }
            else
            {
                st.WantConstrained = false;
            }
        }
        catch (Exception ex)
        {
            st.Physics = null;
            Log.Debug($"leg suspension: publish failed: {ex.Message}");
        }
    }

    /// <summary>old LateUpdate: suspension transform follows the wheel, look-at pistons re-aim.</summary>
    private static void Animate(State st)
    {
        foreach (var f in st.Feet)
        {
            try
            {
                if (f.DrivenBySub.Count == 0) continue;
                double target = f.Active ? f.Compression : 0;
                f.Shown += (target - f.Shown) * 0.5;
                if (System.Math.Abs(f.Shown) < 1e-4) f.Shown = 0;

                // Adopt a new base pose when something else (KSA's deploy animation) moved a subpart.
                foreach (var dr in f.DrivenBySub.Values)
                {
                    if (double.IsNaN(dr.WrittenPos.X) || !Same(dr.Sub.PositionParentAsmb, dr.WrittenPos) || !Same(dr.Sub.Asmb2ParentAsmb, dr.WrittenRot))
                    {
                        dr.BasePos = dr.Sub.PositionParentAsmb;
                        dr.BaseRot = dr.Sub.Asmb2ParentAsmb;
                    }
                    dr.NewPos = dr.BasePos;
                    dr.NewRot = dr.BaseRot;
                }
                if (!f.Active && f.Shown == 0)
                {
                    // stowed/deploying: leave the animation alone, just forget what we wrote
                    foreach (var dr in f.DrivenBySub.Values) dr.WrittenPos = new double3(double.NaN, 0, 0);
                    continue;
                }
                // the old part format: suspensionTransform.position = host + down * (contactDistance - travel*(1-anchor) + offset)
                double shownA = f.Shown / (f.Scale > 1e-6 ? f.Scale : 1);   // physical metres -> authored part units
                double3 lift = f.Def.Axis * shownA;
                if (f.Def.SuspDefault == null && f.Leg.Template.Id.StartsWith("KJHLS_LEG", StringComparison.Ordinal))
                {
                    // the physics foot hangs Travel x (TravelScale - 1) under the drawn one (pos = host - up x (travel +
                    // radius) with the scaled travel) and the spring is vertical while the rod slides along the strut:
                    // drawn as before the HLS pads floated 0.2 m over the ground (user 10-28; LegTest pad 0.24, ray 1.25)
                    double extra = f.Def.Travel * (Config.Current.Suspension.TravelScale - 1);
                    double vfac = System.Math.Max(double3.Dot(f.Def.Axis, f.Def.HostUp), 0.3);
                    lift = f.Def.Axis * ((shownA - extra) / vfac);
                }
                if (f.Def.SuspDefault is double3 sd0)
                {
                    var cfgS = Config.Current.Suspension;
                    double travelS = f.Def.Travel * cfgS.TravelScale;
                    double contactS = f.Active ? travelS - shownA : travelS;
                    double3 susp = f.Def.Host - f.Def.HostUp * (contactS - travelS * (1 - f.Def.Anchor) + f.Def.Offset);
                    lift = susp - sd0;
                }
                foreach (var dr in f.Moving) dr.NewPos = dr.BasePos + lift;
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (var r in f.Rotators)
                    {
                        double3 tp;
                        if (r.Target != null)
                        {
                            f.DrivenBySub.TryGetValue(r.Target, out var td);
                            double3 tpos = td != null ? td.NewPos : r.Target.PositionParentAsmb;
                            doubleQuat trot = td != null ? td.NewRot : r.Target.Asmb2ParentAsmb;
                            tp = r.Def.TargetPos.Transform(trot) + tpos;
                        }
                        else
                        {
                            tp = r.Def.TargetPos;
                        }
                        if (r.Def.TargetMoves) tp += lift;
                        var dr = r.Driven;
                        double3 lookCur = double3.Normalize(r.Def.Look.Transform(dr.NewRot));
                        double3 want = tp - dr.NewPos;
                        double wl = want.Length();
                        if (wl < 1e-6) continue;
                        // Unity LookAt on a transform moves its children with it: turn the piston by the smallest
                        // rotation that aims it, about its pivot, and carry every subpart below it along.
                        if (!WorldRotation(lookCur, want / wl, out doubleQuat q)) continue;
                        double3 pivot = dr.NewPos;
                        dr.NewRot = ApplyWorld(dr.NewRot, q);
                        foreach (var kd in r.Kids)
                        {
                            kd.NewPos = pivot + (kd.NewPos - pivot).Transform(q);
                            kd.NewRot = ApplyWorld(kd.NewRot, q);
                        }
                    }
                }
                foreach (var dr in f.DrivenBySub.Values)
                {
                    if (!Same(dr.NewPos, dr.Sub.PositionParentAsmb) || !Same(dr.NewRot, dr.Sub.Asmb2ParentAsmb))
                    {
                        dr.Sub.PositionParentAsmb = dr.NewPos;
                        dr.Sub.Asmb2ParentAsmb = dr.NewRot;
                        var cols = dr.Sub.Modules.Get<ColliderModule>();
                        for (int i = 0; i < cols.Length; i++) cols[i].NeedsColliderUpdate = true;
                    }
                    dr.WrittenPos = dr.Sub.PositionParentAsmb;
                    dr.WrittenRot = dr.Sub.Asmb2ParentAsmb;
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"leg suspension: animate failed: {ex.Message}");
            }
        }
    }

    /// <summary>Smallest rotation q (as used by double3.Transform) taking unit vector 'from' onto 'to'.</summary>
    private static bool WorldRotation(double3 from, double3 to, out doubleQuat q)
    {
        q = doubleQuat.Identity;
        double c = System.Math.Clamp(double3.Dot(from, to), -1, 1);
        if (c > 0.9999999) return false;
        double3 axis = double3.Cross(from, to);
        double al = axis.Length();
        if (al < 1e-9) return false;
        axis /= al;
        double ang = System.Math.Acos(c);
        foreach (double sgn in new[] { 1.0, -1.0 })
        {
            var cand = QuaternionEx.CreateFromAxisAngle(axis, sgn * ang);
            if (double3.Dot(from.Transform(cand), to) > 0.99999) { q = cand; return true; }
        }
        return false;
    }

    internal static double AnchorBeta = 0.3;
    /// <summary>creepHold false, planet-fixed bubble: gentle return of a foot to where it planted on the planet (1/s,
    /// capped at PlanetHoldMax m/s). The HLS stood still on the colliders while it crept 2.6 m over the Moon in 56 s
    /// (0.05 m/s, mostly south; 10-26) - the colliders' anchor cannot see that; a stiff pull tipped it over (10-25).</summary>
    internal static double PlanetHoldRate = 0.5, PlanetHoldMax = 0.1;
    /// <summary>Elastic give of a planted foot (m): beyond it the foot really slides and its planet anchor drags along.</summary>
    internal static double PlanetSlipGive = 0.05;

    /// <summary>The foot's ray starts this far above the leg's own length (m), so a foot pushed past its stroke still
    /// finds the ground (and the bump stop holds it).</summary>
    internal const double ExtraReach = 2.5;
    internal static bool AnimateVisual = System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(LegSuspension).Assembly.Location) ?? ".", "legtest-noanim")) == false;
    internal static double DampScale = 1.0;

    private static int _composeMode;   // 0 unknown, 1 = Concatenate(rot, q), 2 = Concatenate(q, rot)

    /// <summary>Orientation 'rot' followed by the world rotation q (KSA's composition order found numerically).</summary>
    private static doubleQuat ApplyWorld(doubleQuat rot, doubleQuat q)
    {
        if (_composeMode == 0)
        {
            var v = new double3(0.3, 0.5, 0.8);
            var ra = QuaternionEx.CreateFromAxisAngle(new double3(0, 0, 1), 0.7);
            var qb = QuaternionEx.CreateFromAxisAngle(new double3(1, 0, 0), 0.4);
            double3 want = v.Transform(ra).Transform(qb);
            _composeMode = (v.Transform(doubleQuat.Concatenate(ra, qb)) - want).LengthSquared() < 1e-9 ? 1 : 2;
        }
        return _composeMode == 1 ? doubleQuat.Concatenate(rot, q) : doubleQuat.Concatenate(q, rot);
    }

    private static bool Same(double3 a, double3 b) => (a - b).LengthSquared() < 1e-12;

    private static bool Same(doubleQuat a, doubleQuat b) =>
        System.Math.Abs(a.X - b.X) + System.Math.Abs(a.Y - b.Y) + System.Math.Abs(a.Z - b.Z) + System.Math.Abs(a.W - b.W) < 1e-9;

    // --------------------------------------------------------------------------------------------
    // Physics thread
    // --------------------------------------------------------------------------------------------

    [ThreadStatic] private static BufferPool? _pool;

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? simulate = AccessTools.Method(typeof(ConstraintSim), "Simulate");
            if (simulate == null)
            {
                Log.Warn("leg suspension: ConstraintSim.Simulate not found - legs will be rigid in this KSA version");
                return;
            }
            harmony.Patch(simulate, prefix: new HarmonyMethod(typeof(LegSuspension), nameof(SimulatePrefix)));
            // KSA only runs Bepu steps when its own collision test expects a contact of the rigid colliders; with
            // legs out, the wheels must be simulated every step before any rigid part is close (the old part format simulates
            // wheels every FixedUpdate). Keep the collision simulation on while deployed legs are near the ground.
            MethodInfo? certify = AccessTools.Method(typeof(PhysicsBubble), "CertifyTerrainClearance");
            MethodInfo? update = AccessTools.Method(typeof(ConstraintSim), "UpdateIsAnyConstrained");
            if (certify != null && update != null && ClearUntilRef != null && VehicleStatesRef != null)
            {
                harmony.Patch(certify, postfix: new HarmonyMethod(typeof(LegSuspension), nameof(CertifyPostfix)));
                harmony.Patch(update, postfix: new HarmonyMethod(typeof(LegSuspension), nameof(UpdateConstrainedPostfix)));
                StepForcing = true;
            }
            else
            {
                Log.Warn("leg suspension: cannot force collision steps in this KSA version - legs act only near rigid contact");
            }
            Hooked = true;
            Log.Info("leg suspension: physics hooks active (per Bepu step)");
        }
        catch (Exception ex)
        {
            Log.Error("leg suspension: hooking the physics failed - legs will be rigid", ex);
        }
    }

    private struct GroundHit : IRayHitHandler
    {
        public float T;
        public Vector3 Normal;
        public bool Hit;
        public CollidableReference Collidable;

        public bool AllowTest(CollidableReference collidable) => collidable.Mobility == CollidableMobility.Static;

        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, Vector3 normal, CollidableReference collidable, int childIndex)
        {
            if (t < maximumT)
            {
                maximumT = t;
                T = t;
                Normal = normal;
                Hit = true;
                Collidable = collidable;
            }
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * System.Math.Clamp(t, 0, 1);

    private static double InvLerp(double a, double b, double v) => b == a ? 0 : System.Math.Clamp((v - a) / (b - a), 0, 1);

    /// <summary>the old part format ModuleWheelSuspension.BoostCurve.</summary>
    private static double BoostCurve(double b, double power)
    {
        double x = System.Math.Pow(System.Math.Clamp(b, 0, 2), System.Math.Clamp(power, 0.01, 1.0));
        double v = System.Math.Clamp(1.0 / System.Math.Abs(1.0 - 2.0 / x), 0.01, 1e7);
        return System.Math.Round(v * 10) / 10;
    }

    /// <summary>old spring (kN/m) and damper (kN s/m) for a leg at compression fraction comp.</summary>
    internal static (double spring, double damper) BaseSpring(double vesselMassT, double comp, double gee, in FootSnap f)
    {
        double num = vesselMassT * comp;                               // sprungMassGravity
        double springClampMax = Lerp(5000, 10000, InvLerp(50, 200, vesselMassT));
        double damperClampMax = springClampMax;
        double boost = 1 + System.Math.Clamp(comp * BoostCurve(gee, 1), -1, 0.5);
        double damperFudge = Lerp(1, 15, InvLerp(10, 100, num));
        double spring = System.Math.Clamp(f.SpringTweak * f.SpringRatio * num * BoostCurve(boost, f.BoostRatio), 0.01, springClampMax);
        double damperTweak = gee < 1 ? 1.1 : Lerp(1, 2, InvLerp(1, 3, gee));
        double damper = System.Math.Sqrt(System.Math.Clamp(spring * f.DamperRatio * damperFudge, 0.01, damperClampMax)) * damperTweak * f.DamperTweak;
        if (gee > 1.5)
        {
            spring *= 3;
            damper *= 1.2;
        }
        return (spring, damper);
    }

    public static bool StepForcing { get; private set; }

    private static readonly AccessTools.FieldRef<PhysicsBubble, UniverseTime>? ClearUntilRef = TryRef<PhysicsBubble, UniverseTime>("_terrainClearUntil");
    private static readonly AccessTools.FieldRef<PhysicsBubble, List<VehicleUpdateState>>? VehicleStatesRef = TryRef<PhysicsBubble, List<VehicleUpdateState>>("_vehicleStates");

    private static AccessTools.FieldRef<TO, TF>? TryRef<TO, TF>(string name)
    {
        try { return AccessTools.FieldRefAccess<TO, TF>(name); }
        catch { return null; }
    }

    private static bool Wants(VehicleUpdateState vs) =>
        vs.ReadOnlyVehicle != null && (States.TryGetValue(vs.ReadOnlyVehicle, out var st) && st.WantConstrained || Tower.IsHeld(vs.ReadOnlyVehicle)
                                      || HlsDecks.Indoors(vs.ReadOnlyVehicle));

    private static void CertifyPostfix(PhysicsBubble __instance)
    {
        try
        {
            var list = VehicleStatesRef!(__instance);
            for (int i = 0; i < list.Count; i++)
            {
                if (Wants(list[i]))
                {
                    ClearUntilRef!(__instance) = UniverseTime.BeginningOfTime;
                    return;
                }
            }
        }
        catch { }
    }

    private static void UpdateConstrainedPostfix(ConstraintSim __instance)
    {
        try
        {
            if (__instance.IsAnyConstrained) return;
            foreach (var vs in __instance.HandleToState.Values)
            {
                if (Wants(vs))
                {
                    __instance.IsAnyConstrained = true;
                    return;
                }
            }
        }
        catch { }
    }

    /// <summary>Mass the body opposes to a push along unit u applied at offset r from its centre of mass.</summary>
    private static double EffectiveMass(BodyReference body, double3 r, double3 u)
    {
        double invM = body.LocalInertia.InverseMass;
        body.ComputeInverseInertia(out BepuUtilities.Symmetric3x3 invI);
        Vector3 ru = F(double3.Cross(r, u));
        BepuUtilities.Symmetric3x3.TransformWithoutOverlap(ru, invI, out Vector3 w);
        double inv = invM + Vector3.Dot(ru, w);
        return inv > 1e-12 ? 1.0 / inv : 1e12;
    }

    private static Vector3 F(double3 d) => new((float)d.X, (float)d.Y, (float)d.Z);
    private static double3 D(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>
    /// Runs before every Bepu timestep (<= 1/60 s): the suspension acts on the body's CURRENT pose and velocity,
    /// like old wheels in every FixedUpdate. (KSA's own force sum is evaluated once per larger step and held;
    /// a spring applied there lags and bounces.)
    /// </summary>
    private static void SimulatePrefix(ConstraintSim __instance, in SimStep simStep)
    {
        try
        {
            var sim = __instance.Simulation;
            if (sim == null) return;
            double dt = simStep.DeltaTime;
            if (!(dt > 0)) return;
            foreach (var kv in __instance.HandleToState)
            {
                VehicleUpdateState vs = kv.Value;
                Vehicle? v = vs.ReadOnlyVehicle;
                if (v != null && HlsPark.IsParked(v))
                {
                    HlsPark.NoteFullPhysics(v);
                    // on rails, Landed, still, asleep: KSA keeps it fixed to the ground from here on (the feet's anchors are on the
                    // planet, so they still fit when it wakes)
                    try
                    {
                        ref VehicleProperties pp = ref vs.GetNewProps();
                        pp.Situation = Situation.Landed;
                        var parkBody = sim.Bodies[kv.Key];
                        if (parkBody.Exists)
                        {
                            parkBody.Velocity.Linear = System.Numerics.Vector3.Zero;
                            parkBody.Velocity.Angular = System.Numerics.Vector3.Zero;
                            if (parkBody.Awake) parkBody.Awake = false;
                        }
                    }
                    catch { }
                    continue;
                }
                if (v == null || !States.TryGetValue(v, out var st)) continue;
                st.Step++;
                Snapshot? snap = st.Physics;
                if (snap == null) continue;
                BodyReference body = sim.Bodies[kv.Key];
                if (!body.Exists) continue;
                double3 g3 = vs.GetReadOnlyEnvironment().GravitationBub;
                double g = g3.Length();
                if (!(g > 0.01)) g = 9.81;
                ref readonly BubbleOrigin origin = ref vs.Origin;
                double3 omegaPlanet = origin.BubFrame.IsCci() ? origin.Parent.GetAngularVelocityCci() : double3.Zero;
                st.FrameDiag = origin.BubFrame.ToString();
                st.OriginBubDiag = origin.PositionBub;
                st.OriginVelDiag = origin.VelocityBub;
                st.BodyPhysDiag = D(body.Pose.Position);
                int grounded = StepLegs(sim, body, snap, st, dt, g, omegaPlanet, origin.PositionBub);
                st.GroundedLast = grounded;
                if (grounded > 0) st.LastContactStep = st.Step;
            }
        }
        catch
        {
            // never break KSA's physics
        }
    }

    private static int StepLegs(Simulation sim, BodyReference body, Snapshot snap, State st, double h, double g, double3 omegaPlanet, double3 originBub)
    {
        _pool ??= new BufferPool();
        double gee = g / 9.80665;
        double massT = snap.MassKg / 1000.0;
        Quaternion q = body.Pose.Orientation;
        double3 com = D(body.Pose.Position);
        double3 vel = D(body.Velocity.Linear);
        double3 omega = D(body.Velocity.Angular);
        int nShare = System.Math.Max(st.GroundedLast, 1);
        double mShare = snap.MassKg / nShare;
        int grounded = 0;
        for (int i = 0; i < snap.Feet.Length; i++)
        {
            ref readonly FootSnap f = ref snap.Feet[i];
            double3 r = D(Vector3.Transform(F(f.PosBody), q));
            double3 up = double3.Normalize(D(Vector3.Transform(F(f.UpBody), q)));
            double3 foot = com + r;
            // the old part format VPWheelCollider: ray from the wheel host + radius up, length travel + 2 radius - started ExtraReach
            // higher: a foot pushed past its stroke had its ray start under the ground, saw nothing and stopped holding
            // (the HLS sank 2 m into the Moon and fell over, 10-25)
            double3 top = foot + up * (f.Travel + 2 * f.Radius + ExtraReach);
            var hit = new GroundHit { T = float.MaxValue };
            float maxT = (float)(f.Travel + 2 * f.Radius + ExtraReach);
            sim.RayCast(F(top), F(-up), maxT, _pool, ref hit);
            double raw = hit.Hit ? hit.T - ExtraReach - 2 * f.Radius : f.Travel;
            double over = System.Math.Max(-raw, 0);                  // beyond the full stroke: on the bump stop
            double contact = System.Math.Clamp(raw, 0, f.Travel);
            f.Owner.RayHitT = hit.Hit ? (float)(hit.T - ExtraReach) : -1;
            if (!hit.Hit || contact >= f.Travel)
            {
                f.Owner.Compression = 0;
                f.Owner.Load = 0;
                f.Owner.AnchorSet = false;
                if (!double.IsNaN(f.Owner.PlanetAnchor.X)) f.Owner.ResetLost++;
                f.Owner.PlanetAnchor = new double3(double.NaN, 0, 0);
                continue;
            }
            grounded++;
            double c = f.Travel - contact;
            double3 n = D(hit.Normal);
            if (double3.Dot(n, up) < 0) n = -n;
            double nl = n.Length();
            n = nl > 1e-6 ? n / nl : up;

            double3 vFoot = vel + double3.Cross(omega, r);
            if (!omegaPlanet.IsExactlyZero()) vFoot -= double3.Cross(omegaPlanet, originBub + foot);
            f.Owner.DiagVt = (float)(vFoot - up * double3.Dot(vFoot, up)).Length();
            f.Owner.DiagOmega = (float)omegaPlanet.Length();
            double cdot = -double3.Dot(vFoot, up);

            // the old part format law (kN/m, kN s/m) with Unity's floor: the spring always holds the leg's share at full stroke.
            var (spring, damper) = BaseSpring(massT, c / f.Travel, gee, f);
            double k = System.Math.Max(spring, mShare / 1000.0 * g / f.Travel) * 1000.0;
            double cd = damper * 1000.0;
            double mUp = System.Math.Min(EffectiveMass(body, r, up), mShare);
            // old damper saturates at damperClampMax (sqrt(<=10000) kN s/m): tuned for old 5-50 t vessels. A
            // real-scale 150 t booster then keeps rocking for minutes. Floor: 60 % of critical for this foot's load.
            double cdFloor = 2 * f.MinDamping * System.Math.Sqrt(k * mUp) * f.DamperTweak;
            if (cd < cdFloor) cd = cdFloor;
            double kMax = mUp * (1.2 / h) * (1.2 / h);
            if (k > kMax) k = kMax;
            if (cd > 0.9 * mUp / h) cd = 0.9 * mUp / h;
            double fn = k * c + cd * cdot + System.Math.Min(10 * k, kMax) * over;
            if (fn < 0) fn = 0;
            double3 force = up * fn;

            // Normal force first (spring + damper along the leg)
            body.ApplyImpulse(F(force * h), F(r));

            // Friction as physics engines do it: a velocity-level impulse that stops the foot's sideways motion in
            // this step (plus a gentle pull back to where it planted, so a resting vehicle does not creep), using
            // the foot's real effective mass (body mass AND rotational inertia: a foot 30 m below the centre of
            // mass moves sideways by tilting the whole rocket). Limited to mu * load: beyond that the foot slides.
            if (f.Friction > 0 && fn > 0)
            {
                double3 ground = top - up * hit.T;                   // contact point (phys)
                var owner = f.Owner;
                StaticHandle sh = hit.Collidable.StaticHandle;
                RigidPose sp = sim.Statics[sh].Pose;
                if (!owner.AnchorSet || owner.AnchorStatic.Value != sh.Value)
                {
                    owner.AnchorSet = true;
                    owner.AnchorStatic = sh;
                    owner.AnchorLocal = Vector3.Transform(F(ground) - sp.Position, Quaternion.Conjugate(sp.Orientation));
                }
                double3 anchorPhys = D(sp.Position + Vector3.Transform(owner.AnchorLocal, sp.Orientation));
                double3 d = ground - anchorPhys;
                d -= n * double3.Dot(d, n);
                double3 hold = double3.Zero;                         // wanted velocity back to the planet anchor
                if (!f.CreepHold)
                {
                    d = double3.Zero;
                    if (omegaPlanet.IsExactlyZero())
                    {
                        double3 gp = originBub + ground;
                        if (double.IsNaN(owner.PlanetAnchor.X)) owner.PlanetAnchor = gp;
                        double3 dp = gp - owner.PlanetAnchor;
                        dp -= n * double3.Dot(dp, n);
                        hold = -dp * PlanetHoldRate;
                        double hl = hold.Length();
                        if (hl > PlanetHoldMax) hold *= PlanetHoldMax / hl;
                        owner.Slip = (float)dp.Length();
                    }
                }
                if (f.CreepHold) owner.Slip = (float)d.Length();
                // current foot velocity (after the impulses applied so far)
                double3 v2 = D(body.Velocity.Linear) + double3.Cross(D(body.Velocity.Angular), r);
                if (!omegaPlanet.IsExactlyZero()) v2 -= double3.Cross(omegaPlanet, originBub + foot);
                double3 vt2 = v2 - n * double3.Dot(v2, n);
                double3 dv = -(vt2 + d * (AnchorBeta / h)) + hold;    // velocity change wanted
                double dvl = dv.Length();
                if (dvl > 1e-6)
                {
                    double3 u = dv / dvl;
                    double mEff = EffectiveMass(body, r, u);
                    // shared between the feet on the ground: each one cancelling all of its slip in turn over-corrected
                    // a tall vehicle (the HLS: centre of mass 22 m up, four feet) into a growing rock until it tipped (10-25)
                    double j = mEff * dvl / nShare;
                    double jMax = f.Friction * fn * h;
                    owner.FricRatio = (float)(j / System.Math.Max(jMax, 1e-9));
                    if (j > jMax)
                    {
                        owner.ResetSlide++;
                        j = jMax;
                        // sliding: the anchor follows the foot
                        owner.AnchorLocal = Vector3.Transform(F(ground) - sp.Position, Quaternion.Conjugate(sp.Orientation));
                        if (!double.IsNaN(owner.PlanetAnchor.X))
                        {
                            // the planet-fixed point drags along only past the contact's elastic give (a bristle model,
                            // LuGre-like): one-step jolts over the friction limit (~100 a minute, up to 12x, 10-30) each
                            // moved it to where the foot was and the HLS crept 13 m over the Moon under warp
                            double3 e = originBub + ground - owner.PlanetAnchor;
                            e -= n * double3.Dot(e, n);
                            double el = e.Length();
                            if (el > PlanetSlipGive) owner.PlanetAnchor += e * (1 - PlanetSlipGive / el);
                        }
                    }
                    body.ApplyImpulse(F(u * j), F(r));
                }
            }
            f.Owner.Compression = (float)(c + over);
            f.Owner.Load = (float)fn;
        }
        if (grounded > 0) body.Awake = true;
        return grounded;
    }
}
