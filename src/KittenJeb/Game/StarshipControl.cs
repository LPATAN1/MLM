using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Starship ship in flight: the heat-shield side (belly) from mods/KittenJebParts/starship.json, the flaps as
/// <see cref="FlapModel"/>s from their sampled travel, and the host side of LAND's belly-flop mode: desired
/// attitude (belly into the flow, tilted for the glide), PD torque, flap allocation, and the roll reference that
/// lets KSA's own attitude control (RCS, gimbals) pull the same way. Same law as the offline StarshipSimulation.
/// </summary>
internal static class StarshipControl
{
    private static Dictionary<string, (double3 belly, double tileArea)>? _bellies;

    private sealed class Cache
    {
        public double At = double.NegativeInfinity;
        public int PartCount = -1;
        public Vec3 BellyBody;
        public bool HasBelly;
        public Mat3 LastDesired;
        public double LastDesiredAt = double.NegativeInfinity;
        public bool FlipDone;
        public bool FlapsOnly;
        public double DiagAt = double.NegativeInfinity;
        public ThrusterMapFlags RollFlags;
        public double RollErrDeg = double.NaN;
    }

    /// <summary>Last roll error of the ship-catch roll control (deg, belly vs the arms' axis), NaN when not flying it.</summary>
    public static double RollErrorDeg(Vehicle v) => Caches.TryGetValue(v, out var c) ? c.RollErrDeg : double.NaN;

    /// <summary>RCS roll commands of the ship-catch roll control (or None), OR-ed into the thruster flags by LANDING.</summary>
    public static ThrusterMapFlags RollFlags(Vehicle v) => Caches.TryGetValue(v, out var c) ? c.RollFlags : ThrusterMapFlags.None;

    private static readonly ConditionalWeakTable<Vehicle, Cache> Caches = new();

    public static double Wn = 0.9, Zeta = 0.9;

    private static Dictionary<string, (double3 belly, double tileArea)> Bellies
    {
        get
        {
            if (_bellies != null) return _bellies;
            var map = new Dictionary<string, (double3 belly, double tileArea)>();
            string dllDir = Path.GetDirectoryName(typeof(StarshipControl).Assembly.Location) ?? ".";
            string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "starship.json");
            try
            {
                if (File.Exists(path))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var b = p.Value.GetProperty("belly");
                        map[p.Name] = (new double3(b[0].GetDouble(), b[1].GetDouble(), b[2].GetDouble()),
                            p.Value.TryGetProperty("tileArea", out var t) ? t.GetDouble() : 0);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"starship: could not read {path}: {ex.Message}");
            }
            return _bellies = map;
        }
    }

    /// <summary>Belly direction in the body frame: the heat shield of the part with the most tiles.</summary>
    /// <summary>Belly direction (vehicle assembly frame) of a part tree not yet flying (LegTest belly-flat release).</summary>
    public static bool TryBellyAsmb(PartTree tree, out double3 belly)
    {
        belly = double3.Zero;
        double best = 0;
        foreach (Part part in tree.Parts)
        {
            if (!Bellies.TryGetValue(part.Template.Id, out var b) || b.tileArea <= best) continue;
            if (Flaps.Defs.ContainsKey(part.Template.Id)) continue;
            best = b.tileArea;
            belly = double3.Normalize(b.belly.Transform(part.Asmb2VehicleAsmb));
        }
        return best > 0;
    }

    public static bool TryBelly(Vehicle v, out Vec3 bellyBody)
    {
        var c = Caches.GetOrCreateValue(v);
        int count = v.Parts.Count;
        if (count != c.PartCount || KsaBridge.Now - c.At > 5)
        {
            c.PartCount = count;
            c.At = KsaBridge.Now;
            c.HasBelly = false;
            double best = 0;
            foreach (Part part in v.Parts.Parts)
            {
                if (!Bellies.TryGetValue(part.Template.Id, out var b) || b.tileArea <= best) continue;
                // flaps carry tiles too: a flap is not the heat shield of the ship
                if (Flaps.Defs.ContainsKey(part.Template.Id)) continue;
                best = b.tileArea;
                c.BellyBody = KsaBridge.V(b.belly.Transform(part.Asmb2VehicleAsmb)).Normalized();
                c.HasBelly = true;
            }
        }
        bellyBody = c.BellyBody;
        return c.HasBelly;
    }

    /// <summary>A Super Heavy (booster core aboard).</summary>
    /// <summary>A whole stack: a Super Heavy with something above it (not the booster flying alone).</summary>
    public static bool HasBoosterBelow(Vehicle v) => HasBoosterBelow(v, null);

    /// <summary>Booster and ship parts across one vehicle or the two pieces of a split (12-19: the split hook runs AFTER the split,
    /// when the ship alone has no booster below; judged on both pieces the default recovery holds for every launch path).</summary>
    public static bool HasBoosterBelow(Vehicle v, Vehicle? other2)
    {
        bool booster = false, other = false;
        foreach (var veh in new[] { v, other2 })
        {
            if (veh == null) continue;
            try
            {
                foreach (Part p in veh.Parts.Parts)
                {
                    if (IsBoosterPart(p.Template.Id)) booster = true;
                    else if (p.Template.Id.StartsWith("KJV3_SHIP", StringComparison.Ordinal) || p.Template.Id.StartsWith("KJHLS", StringComparison.Ordinal) || p.Template.Id.StartsWith("KJ_DEPOT", StringComparison.Ordinal) || p.Template.Id.StartsWith("KJ_CARGO", StringComparison.Ordinal)) other = true;
                }
            }
            catch { }
        }
        return booster && other;
    }

    public static bool IsBooster(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
        {
            string id = p.Template.Id;
            if (ShipParts.IsStarship(id) && id.Contains("BOOSTER_CORE")) return true;
        }
        return false;
    }

    /// <summary>Super Heavy tank / engine parts.</summary>
    public static bool IsBoosterPart(string id) =>
        ShipParts.IsStarship(id) && id.Contains("BOOSTER");

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<double>> BoosterFull = new();

    /// <summary>Propellant left in the Super Heavy of a full stack, as a fraction of the most it has held (NaN: no booster).</summary>
    public static double BoosterPropellantFraction(Vehicle v)
    {
        try
        {
            PartTree tree = v.Parts;
            var moles = tree.Moles.States;
            double m = 0;
            bool any = false;
            foreach (Tank tank in tree.Modules.Get<Tank>())
            {
                if (!IsBoosterPart(tank.FullPart.Template.Id)) continue;
                m += tank.ComputeSubstanceMass(moles);
                any = true;
            }
            if (!any) return double.NaN;
            var full = BoosterFull.GetValue(v, _ => new System.Runtime.CompilerServices.StrongBox<double>(0));
            if (m > full.Value) full.Value = m;
            return full.Value > 0 ? m / full.Value : double.NaN;
        }
        catch
        {
            return double.NaN;
        }
    }

    /// <summary>A vehicle LAND should fly as a Starship ship (flaps + heat shield).</summary>
    public static bool IsShip(Vehicle v) => Flaps.Get(v) != null && TryBelly(v, out _);

    /// <summary>A Starship HLS (the lunar Starship, tools/hls: its KJHLS_TANK main tank aboard). No flaps, no heat shield:
    /// it flies up on a Super Heavy like a ship and is never LANDed on Earth.</summary>
    public static bool IsHls(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id.StartsWith("KJHLS_TANK", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>The upper stage of a Starship stack for the ascent, hot staging and the pad: a ship or an HLS (user 10-24:
    /// without flaps the HLS was not taken for a ship and every engine lit at liftoff).</summary>
    public static bool IsShipStage(Vehicle v) => IsShip(v) || IsHls(v) || IsDepot(v);

    /// <summary>The propellant depot (tools/hls/build_depot.py): an HLS with no cabin, ring or legs, passive port built in.</summary>
    public static bool IsDepot(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id.StartsWith("KJ_DEPOT_TANK", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Flap models in the body frame (relative to the CoM) from the converter's samples.</summary>
    public static List<FlapModel> Models(Vehicle v, Flaps.State st, Vec3 noseBody)
    {
        var list = new List<FlapModel>();
        double3 com = v.CenterOfMassAsmb;
        foreach (var u in st.Units)
        {
            doubleQuat r = u.Part.Asmb2VehicleAsmb;
            double3 p0 = u.Part.PositionVehicleAsmb;
            double ks = PartScale.Of(u.Part);
            var samples = u.Def.Samples;
            var m = new FlapModel { Area = u.Def.Area * ks * ks, Lo = u.Def.Lo, Hi = u.Def.Hi };
            if (samples.Length >= 2)
            {
                m.Angles = new double[samples.Length];
                m.Centers = new Vec3[samples.Length];
                m.Normals = new Vec3[samples.Length];
                for (int i = 0; i < samples.Length; i++)
                {
                    var sm = samples[i];
                    m.Angles[i] = sm[0];
                    m.Centers[i] = KsaBridge.V(p0 + (new double3(sm[1], sm[2], sm[3]) * ks).Transform(r) - com);
                    m.Normals[i] = KsaBridge.V(new double3(sm[4], sm[5], sm[6]).Transform(r)).Normalized();
                }
            }
            else
            {
                // no samples (old pack): current pose only
                m.Angles = new[] { u.Def.Lo, u.Def.Hi };
                m.Centers = new[] { u.CenterBody, u.CenterBody };
                m.Normals = new[] { u.NormalBody, u.NormalBody };
            }
            m.Fore = System.Math.Sign(Vec3.Dot(KsaBridge.V(p0 - com), noseBody));
            list.Add(m);
        }
        return list;
    }

    private static Mat3 Rot(doubleQuat q) => new(KsaBridge.V(double3.UnitX.Transform(q)), KsaBridge.V(double3.UnitY.Transform(q)), KsaBridge.V(double3.UnitZ.Transform(q)));

    /// <summary>
    /// Host of LAND's belly-flop mode. Rewrites the command's direction/roll reference for KSA's attitude control
    /// and drives the flaps. Returns false when this vehicle is not a Starship ship.
    /// </summary>
    public static bool Fly(Vehicle v, LandingGuidance guidance, ref GuidanceCommand cmd, in VehicleState s)
    {
        var st = Flaps.Get(v);
        if (st == null || !TryBelly(v, out Vec3 bellyBody)) return false;
        doubleQuat b2c = v.GetBody2Cci();
        Mat3 R = Rot(b2c);                                  // body -> CCI
        Vec3 vRel = KsaBridge.V(v.GetSurfaceVelocityCci());
        Vec3 airBody = -R.TransposeTimes(vRel);
        Vec3 omega = KsaBridge.V(v.BodyRates);
        double rho = v.PhysicsEnvironment.AtmosphericDensity;
        double mass = v.TotalMass;
        Vec3 noseBody = R.TransposeTimes(s.ThrustAxis).Normalized();
        if (noseBody.LengthSquared < 0.5) noseBody = KsaBridge.V(double3.UnitX.Transform(v.Helm2Body)).Normalized();
        var flaps = Models(v, st, noseBody);
        var current = new double[flaps.Count];
        for (int i = 0; i < current.Length; i++) current[i] = st.Units[i].Command;

        // hull lift: the guidance plans and steers the entry with it (lift over KSA's belly-on drag)
        if (st.Hull.Valid)
        {
            var hull = st.Hull;
            double cda90 = KsaBridge.KsaDragArea(v, KsaBridge.D(bellyBody));
            guidance.HullLiftOverDrag = (aoa, speed) => StarshipAero.HullLiftOverDrag(hull, cda90, aoa, speed);
        }
        else guidance.HullLiftOverDrag = null;

        bool belly = cmd.Belly.LengthSquared > 0.5;
        Mat3 desired = R;
        if (cmd.HoldAttitude && cmd.Direction.LengthSquared > 0.5)
        {
            if (belly)
            {
                Vec3 nose = cmd.Direction, bel = cmd.Belly;
                if (rho >= 1e-6)
                {
                    // authority from the flaps at their belly trim, NOT their current angles: those follow this very
                    // command (algebraic loop tilt -> flaps -> force -> tilt: a flap wobbling every tick)
                    var trimAngles = new double[flaps.Count];
                    for (int i = 0; i < trimAngles.Length; i++) trimAngles[i] = st.Units[i].Def.Deploy;
                    double auth;
                    (nose, bel, auth) = FlapControl.SteerBellyModel(nose, bel, cmd.AeroAccel, vRel, flaps, trimAngles, rho, mass, noseBody, bellyBody,
                        maxTiltDeg: st.Hull.Valid ? guidance.Settings.HullGlideMaxTiltDeg : 25,
                        bankOnly: vRel.Length > guidance.Settings.BellyAoAHighSpeed, up: s.Position.Normalized(), hull: st.Hull,
                        bodyAero: KsaPanelAero.ForceModel(v));
                    guidance.AeroSteeringAvailable = true;
                    guidance.AeroAuthority = auth;
                    guidance.Diag.FinAuthority = auth;
                }
                desired = Mat3.FromTwoVectors(noseBody, bellyBody, nose, bel);
                var cache = Caches.GetOrCreateValue(v);
                double nowT = KsaBridge.Now, dtD = nowT - cache.LastDesiredAt;
                double rateDeg = rho < 1e-6 ? Config.Current.Starship.VacuumAttitudeRateDeg : Config.Current.Starship.MaxAttitudeRateDeg;
                // a stale previous target (the last belly command was minutes ago: deorbit burn in between) starts from the
                // attitude the ship HAS: jumping to the new target turned it at 7.6 deg/s and kicked it 150 km off (23:12)
                if (!(dtD > 0 && dtD < 2)) { cache.LastDesired = R; dtD = 0.02; }
                desired = FlapControl.RateLimit(cache.LastDesired, desired, rateDeg * MathUtil.Deg2Rad * dtD);
                cache.LastDesired = desired;
                cache.LastDesiredAt = nowT;
            }
            else
            {
                guidance.AeroSteeringAvailable = false;
                Vec3 noseNow = R * noseBody;
                Vec3 axis = Vec3.Cross(noseNow, cmd.Direction);
                double ang = Vec3.Angle(noseNow, cmd.Direction);
                if (axis.LengthSquared < 1e-12) axis = ang > 1 ? R * Vec3.Cross(noseBody, bellyBody) : noseNow;
                desired = (Mat3.AxisAngle(axis.Normalized(), ang) * R).Orthonormalized();
                // tower catch: roll the belly onto the chopsticks' axis, facing out (the back and its quick disconnect to the
                // tower), so the flaps and the catch pins face the arms. Left alone the roll drifted 52 -> 111 deg in 30 s (07:43 flight)
                // with an aft flap pointing at the tower
                // not during the flip (the ship rolls 10-16 deg/s there whatever is asked: physical, test 7); after it
                Vec3 ax = guidance.UprightBellyAxis;
                var rc0 = Caches.GetOrCreateValue(v);
                if (ax.IsFinite && ax.LengthSquared > 0.5 && (rc0.FlipDone || !cmd.EngineOn))
                {
                    Vec3 noseWant = (desired * noseBody).Normalized();
                    Vec3 bw = ax.RejectFrom(noseWant);
                    Vec3 bNow = (R * bellyBody).RejectFrom(noseWant);
                    if (bw.LengthSquared > 0.01 && bNow.LengthSquared > 0.01)
                    {
                        // exactly this way round (belly out, quick disconnect to the tower), not "whichever is closer"
                        bw = bw.Normalized(); bNow = bNow.Normalized();
                        // KSA's own angle roll goes the right way but slowly (~1 deg/s from 24 deg off: the pins reached
                        // the arms 15-30 deg off, 10-03/04); ask it for more than is missing so it gets there seconds
                        // earlier. The lead shrinks with the error, KSA's rate damping does the braking
                        double lg = Config.Current.Starship.ShipRollLeadGain;
                        if (cmd.EngineOn && lg > 1)
                        {
                            double errL = System.Math.Atan2(Vec3.Dot(Vec3.Cross(bNow, bw), noseWant), Vec3.Dot(bNow, bw));
                            double maxL = Config.Current.Starship.ShipRollLeadMaxDeg * MathUtil.Deg2Rad;
                            double extra = System.Math.Clamp((lg - 1) * errL, -maxL, maxL);
                            bw = (Mat3.AxisAngle(noseWant, extra) * bw).Normalized();
                        }
                        // the whole way at once: a 15 deg lead left it 15-24 deg off for good (10-03 test 7)
                        desired = Mat3.FromTwoVectors(noseBody, bellyBody, noseWant, bw);
                    }
                }
            }
        }

        // PD torque (body), inertia of a slender body: lateral m L^2 / 12, axial m r^2 / 2
        Vec3 h = KsaBridge.V(v.BoundingBoxHalfExtentsAsmb);
        double length = 2 * (System.Math.Abs(noseBody.X) * h.X + System.Math.Abs(noseBody.Y) * h.Y + System.Math.Abs(noseBody.Z) * h.Z);
        double radius = System.Math.Max(2, System.Math.Min(System.Math.Min(h.X, h.Y), h.Z) * 0.6);
        double iLat = mass * length * length / 12, iAx = mass * radius * radius / 2;
        Vec3 e = (R.Transpose() * desired).RotationVector();
        Vec3 alpha = e * (Wn * Wn) - omega * (2 * Zeta * Wn);
        Vec3 aAx = noseBody * Vec3.Dot(alpha, noseBody);
        Vec3 torque = aAx * iAx + (alpha - aAx) * iLat;

        // flap trim by phase (the old ship parts: belly 50 deg / flip: fore 0, aft 90 / landing: the part's landing angle)
        double errDeg = e.Length * MathUtil.Rad2Deg;
        bool burning = cmd.EngineOn;
        // the flip trim (fore folded, aft out) pitches the nose up once: after the ship has come upright it would only
        // push it over the other way (the V2 overshot 40-75 deg past vertical in the simulator)
        var flipCache = Caches.GetOrCreateValue(v);
        if (belly || !burning) flipCache.FlipDone = false;
        // ... and it ends early enough for the flaps (~2 s to swing) to brake the spin it built up (38 deg/s)
        else if (errDeg <= 20 + 2 * omega.Length * MathUtil.Rad2Deg) flipCache.FlipDone = true;
        bool flipping = burning && !flipCache.FlipDone && errDeg > 20;
        var trim = new double[flaps.Count];
        for (int i = 0; i < trim.Length; i++)
        {
            var d = st.Units[i].Def;
            trim[i] = belly ? d.Deploy : flipping ? (flaps[i].Fore > 0 ? d.Lo : d.Hi) : d.Landing;
            // tower catch: the the old ship parts V3 landing angle is the flaps' stop (78): with all four there they give no roll at all
            // (the roll then hung 15-24 deg off the arms, 10-03 tests 6-7); some margin below it
            if (!belly && !flipping && guidance.UprightBellyAxis.IsFinite && Config.Current.Starship.ShipFlapRollMargin > 0)
                trim[i] = System.Math.Max(d.Lo, System.Math.Min(trim[i], d.Hi - Config.Current.Starship.ShipFlapRollMargin));
        }
        // powered and upright (landing burn, walk, touchdown): the flaps sit at their landing angle and the gimbals fly
        // the ship, as the real one; allocating them at low dynamic pressure only set them see-sawing
        // (and nearly still: the end of the flip still spins fast, releasing the flaps then let the V2 overshoot
        // and tumble in the simulator)
        bool poweredUpright = burning && errDeg <= 10 && omega.Length < 3 * MathUtil.Deg2Rad;
        // powered and upright the flaps fly only the roll for a tower catch (pitch/yaw is the gimbals'): see-sawing came
        // from pitch/yaw at low dynamic pressure
        Vec3 flapTorque = torque;
        bool rollOnly = poweredUpright && guidance.UprightBellyAxis.IsFinite && Config.Current.Starship.ShipFlapRollMargin > 0;
        if (rollOnly) flapTorque = noseBody * Vec3.Dot(torque, noseBody);
        // tower catch, flipping: the flaps stay at their symmetric flip trim (the gimbals and the trim pitch it up). Allocated,
        // they went asymmetric (aft 76/73) and rolled the ship 10-16 deg/s in every flip - its RCS can hardly roll it back
        // (KSA rolls only within 15 deg of pointing, little authority): it reached the arms 15-75 deg off (10-03 tests)
        bool symmetricFlip = flipping && guidance.UprightBellyAxis.IsFinite;
        double[] angles = rho >= 1e-6 && airBody.Length > 5 && (!poweredUpright || rollOnly) && !symmetricFlip
            ? FlapControl.Allocate(flaps, trim, flapTorque, airBody, omega, rho, current) : trim;
        Flaps.Command(st, angles);

        // ship catch: our own roll control on the RCS (KSA only rolls once it points within 15 deg, i.e. never in the flip,
        // and the flip leaves the ship rolling ~10 deg/s: it reached the arms still turning, 10-03 tests). In the flip the
        // roll is stopped; after it the belly is turned onto the arms' axis at up to 4 deg/s. The manual RCS roll flags
        // override KSA's roll axis even in AUTO (FlightComputer.ManualAxisOverride)
        {
            var rcR = Caches.GetOrCreateValue(v);
            rcR.RollFlags = ThrusterMapFlags.None;
            rcR.RollErrDeg = double.NaN;
            Vec3 axR = guidance.UprightBellyAxis;
            // ship catch: KSA rolls it on the RCS (see Patches.RcsRollConfig) only once it is between the chopsticks and
            // before they close - the pilot's PERFECTO flight unchanged above that, the pins lined up on the jets in there
            double hbW = guidance.Diag.HeightBottom;
            // ... and from the end of the flip: in a real flight the flip left it spinning at 7 deg/s that nothing stopped
            // above the arms (roll on the engines), 11 -> 93 deg off at the catch (10-04 02:43). The flip itself unchanged
            bool rcsRollWindow = burning && !flipping && Caches.GetOrCreateValue(v).FlipDone && axR.IsFinite && axR.LengthSquared > 0.5
                                 && double.IsFinite(hbW) && hbW < Config.Current.Starship.ShipRcsRollHeight && hbW > -5;
            try
            {
                object cfgR = v.FlightComputer.VehicleConfig;
                if (rcsRollWindow)
                {
                    Patches.RcsRollConfig = cfgR;
                    System.Threading.Interlocked.Exchange(ref Patches.RcsRollUntilMs, Environment.TickCount64 + 500);
                }
                // a real flight may come in with the RCS switched off: the pins can only be lined up on the jets
                if (rcsRollWindow && v.FlightComputer.RCSMode != FlightComputerRCSMode.Enabled)
                {
                    v.FlightComputer.RCSMode = FlightComputerRCSMode.Enabled;
                    Log.Info($"'{v.Id}': RCS switched on to line the catch pins up with the chopsticks");
                }
                else if (ReferenceEquals(Patches.RcsRollConfig, cfgR)) Patches.RcsRollConfig = null;
            }
            catch { }
            if (burning && axR.IsFinite && axR.LengthSquared > 0.5)
            {
                Vec3 noseW = R * noseBody;
                double rateR = Vec3.Dot(omega, noseBody);                       // rad/s about the nose
                double wantRate = 0;
                if (!flipping)
                {
                    Vec3 bNowR = (R * bellyBody).RejectFrom(noseW), bWantR = axR.RejectFrom(noseW);
                    if (bNowR.LengthSquared > 1e-6 && bWantR.LengthSquared > 1e-6)
                    {
                        bNowR = bNowR.Normalized(); bWantR = bWantR.Normalized();
                        double errR = System.Math.Atan2(Vec3.Dot(Vec3.Cross(bNowR, bWantR), noseW.Normalized()), Vec3.Dot(bNowR, bWantR));
                        rcR.RollErrDeg = errR * MathUtil.Rad2Deg;
                        if (System.Math.Abs(errR) > 0.5 * MathUtil.Deg2Rad)
                            wantRate = System.Math.Clamp(0.8 * errR, -4 * MathUtil.Deg2Rad, 4 * MathUtil.Deg2Rad);
                    }
                }
                double dRate = wantRate - rateR;
                double dead = 0.3 * MathUtil.Deg2Rad;
                double sign = Config.Current.Starship.ShipRcsRollSign >= 0 ? 1 : -1;
                // manual roll flags only in the flip (KSA does not roll there: >15 deg off its pointing) or to stop a fast
                // spin: a manual flag turns KSA's roll into a small fixed-rate command, too weak - it hung 37 deg off the
                // arms for the whole terminal phase (18:23). Otherwise KSA's own roll (angle-tracking, gimbals + RCS)
                // brings the belly onto the arms' axis given as its roll reference
                // ... and whenever the pins are more than ShipRcsRollAlignDeg off: KSA's roll alone left them 15-17 deg off for
                // the whole terminal phase and the closing arms twisted the ship into place at the last instant (21:36 drop)
                // the final twist onto the arms, just before they shut: the last ShipRollAlignHeight metres above the catch,
                // when the centring is done (on the RCS the whole way down it starved the centring: endless hover, 21:4x)
                double hbR = guidance.Diag.HeightBottom;
                bool finalTwist = double.IsFinite(hbR) && hbR < Config.Current.Starship.ShipRollAlignHeight && hbR > 0.5;
                // KSA now rolls the ship on its RCS itself (Patches.RcsRollConfig); our manual flags then fight it: KSA's roll axis
                // is the opposite way to ours, a manual flag became a 45 deg/s command the wrong way and spun it to 65 deg/s (01:17 drop)
                // ... but KSA rolls only within 15 deg of its pointing: after the flip the ship still swings 10-20 deg/s and
                // stays 23-69 deg off for ~5 s, KSA's roll error reads exactly 0 and nothing rolls - it reached the arms 22-25 deg
                // off and hit an arm / the tower (10-08 17:44, 18:55 drops; the 18:46 one settled within ~20 deg and KSA rolled).
                // While KSA is not rolling, our flags do it (as in the flip); as soon as KSA rolls, they stop.
                bool ksaIdle = false;
                if (rcsRollWindow && !flipping && Config.Current.Starship.ShipRollWhileKsaIdle)
                    try { ksaIdle = System.Math.Abs(v.FlightComputer.ErrorAngles.X) < 1e-5; } catch { }
                bool fillGap = ksaIdle && double.IsFinite(rcR.RollErrDeg) && System.Math.Abs(rcR.RollErrDeg) > 5;
                bool useFlags = Config.Current.Starship.ShipManualRcsRoll && (fillGap || !rcsRollWindow && (flipping || System.Math.Abs(rateR) > Config.Current.Starship.ShipRcsRollSpinLimit * MathUtil.Deg2Rad
                                || double.IsFinite(rcR.RollErrDeg) && System.Math.Abs(rcR.RollErrDeg) > Config.Current.Starship.ShipRcsRollAlignDeg
                                || finalTwist && double.IsFinite(rcR.RollErrDeg) && System.Math.Abs(rcR.RollErrDeg) > 2));
                if (useFlags && dRate * sign > dead) rcR.RollFlags = ThrusterMapFlags.RollRight;
                else if (useFlags && dRate * sign < -dead) rcR.RollFlags = ThrusterMapFlags.RollLeft;
            }
        }

        // diagnosis of the roll once the engines are lit (ship catch): desired vs actual belly about the nose, roll rate,
        // the PD's roll torque and what the flaps get (10-03: the flip left the ship rolling at 16 deg/s)
        if (burning && guidance.UprightBellyAxis.IsFinite)
        {
            var dc = Caches.GetOrCreateValue(v);
            double nowD = KsaBridge.Now;
            if (nowD - dc.DiagAt >= 0.25 || nowD < dc.DiagAt)
            {
                dc.DiagAt = nowD;
                Vec3 noseW = R * noseBody, bellyW = R * bellyBody, bellyD = desired * bellyBody;
                double RollAbout(Vec3 a, Vec3 b)
                {
                    Vec3 aa = a.RejectFrom(noseW), bb = b.RejectFrom(noseW);
                    if (aa.LengthSquared < 1e-9 || bb.LengthSquared < 1e-9) return double.NaN;
                    return System.Math.Atan2(Vec3.Dot(Vec3.Cross(aa, bb), noseW.Normalized()), Vec3.Dot(aa, bb)) * MathUtil.Rad2Deg;
                }
                double rollErr = RollAbout(bellyW, bellyD);
                double rollOut = RollAbout(bellyW, guidance.UprightBellyAxis);
                double rate = Vec3.Dot(omega, noseBody) * MathUtil.Rad2Deg;
                double tq = Vec3.Dot(torque, noseBody);
                // KSA's own view of the roll (its error/rate are about the control X axis: if that is not our nose the signs
                // differ), which system it rolls with and how much torque each has - the RCS roll flags misbehaved (10-04)
                string ksa = "";
                try
                {
                    var fcD = v.FlightComputer;
                    Vec3 cX = KsaBridge.V(double3.UnitX.Transform(v.Helm2Body)).Normalized();
                    Vec3 wLat = omega - noseBody * Vec3.Dot(omega, noseBody);
                    ksa = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $", KSA roll err {fcD.ErrorAngles.X * MathUtil.Rad2Deg:0.0} deg rate err {fcD.ErrorRates.X * MathUtil.Rad2Deg:0.0} deg/s, roll by {fcD.ActiveControlSystem.X}, roll accel TVC {fcD.TvcTorqueAuthority.X * MathUtil.Rad2Deg:0.00} RCS {fcD.RcsTorqueAuthority.X * MathUtil.Rad2Deg:0.00} deg/s2, RCS {fcD.RCSMode}, deadband {fcD.RateDeadband.X * MathUtil.Rad2Deg:0.00} deg/s, nose.ctrlX {Vec3.Dot(noseBody, cX):0.00}, pitch/yaw rate {wLat.Length * MathUtil.Rad2Deg:0.0} deg/s");
                }
                catch { }
                Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"'{v.Id}': ROLLDIAG err {errDeg:0} deg, belly->desired {rollErr:0} deg, belly->arms {rollOut:0} deg, roll rate {rate:0.0} deg/s, PD roll torque {tq / 1000:0} kNm, RCS roll {dc.RollFlags}, flipping {flipping}, upright {poweredUpright}, flaps [{string.Join(" ", System.Array.ConvertAll(angles, a => a.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}]{ksa}"));
            }
        }

        // KSA's attitude control pulls the same way: point the control X axis where the desired frame puts it,
        // with the control Y axis as roll reference
        Vec3 ctrlX = KsaBridge.V(double3.UnitX.Transform(v.Helm2Body)).Normalized();
        Vec3 ctrlY = KsaBridge.V(double3.UnitY.Transform(v.Helm2Body)).Normalized();
        if (cmd.HoldAttitude)
        {
            Vec3 dir = desired * ctrlX;
            Vec3 roll = desired * ctrlY;
            if (belly)
            {
                cmd.Direction = dir;
                cmd.RollReference = roll;
            }
            else
            {
                cmd.RollReference = roll;
            }
        }
        // In thick enough air the flaps hold the belly attitude by themselves (sim: same precision with no RCS torque above
        // 2 kPa). Handing it to KSA's attitude control as well fired the RCS at 20-110 kg/s through the whole entry: 18-25 t
        // of the landing propellant, and a push the predictor does not know (00:35 flight, the range swung 7 -> 78 km).
        double q = 0.5 * rho * vRel.LengthSquared;
        double qOff = Config.Current.Starship.RcsOffAboveQ;
        var rc = Caches.GetOrCreateValue(v);
        // ... while they manage: a heavy ship (216 t, sim) went 26 deg past its angle with the flaps at their stops and
        // no jets; the RCS helps again as soon as the attitude error grows
        if (!belly || burning || qOff <= 0 || errDeg > 15) rc.FlapsOnly = false;
        else if (q > qOff && errDeg < 8) rc.FlapsOnly = true;
        else if (q < 0.7 * qOff) rc.FlapsOnly = false;
        if (rc.FlapsOnly)
        {
            cmd.HoldAttitude = false;
            cmd.Drift = true;                          // KSA in MANUAL: its RCS stays quiet, the flaps fly the ship
        }
        guidance.Diag.FinTiltDeg = errDeg;
        return true;
    }
}
