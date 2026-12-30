using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using KSA.Rendering.Particles;

namespace KittenJeb.Game;

internal static class PlumeGround
{
    private sealed class Emitter
    {
        public ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle Handle;
        public float BaseRate;
        public float2 BaseSize;
        public float3 BaseVelocity;
        public double Weight = 1;
        public bool Steam;            // white steam: big in the first seconds, thinning out (static-fire video)
    }

    private sealed class State
    {
        public Vehicle? Owner;
        public Celestial? Planet;
        public readonly List<Emitter> Emitters = new();
        public double Level, LastT = double.NaN;
        public double3 HitCcf;     // where the current emitters are anchored (planet-fixed: CCI points move as Earth turns)
        public double DiagAt;
        public readonly List<double3> GlowCcf = new();
        public double SpawnedAt, TrenchSeenAt = double.NaN;
        public double Big = 1;
        public double[]? FireJets;    // trench mouths for KittenPlasma's ground fire: pos CCF, dir CCF, width, length, -
        public bool Trench;
        public bool Massey;           // a ship's static fire over Massey's trench (GroundCrew.TestFx)
        public bool Placed;           // anchored at a strike point (the emitters, or KittenPlasma's steam without any)
        public bool Volumes;          // KittenPlasma draws the steam
        public double3[]? Vents;      // planet-fixed: per mouth fire / cloud / rising places, then the middle (Volumes, trench)
        public double3 OutCcf, UpCcf;
        public double WetUntil = double.NaN, Peak;     // the soaked trench keeps steaming a little after the engines
        public bool SteamFed;
        public string? FireKey;       // KittenPlasma ground-fire key fed for this vehicle
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    private static readonly List<(Celestial planet, ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle h, double killAt)> Retired = new();
    private static readonly Dictionary<ulong, double4x4> LastPartMatrix = new();
    private static readonly List<State> Active = new();

    private const double OlmGroundX = -3.95, OlmFootprint = 30, TrenchZMin = -46.5, TrenchZMax = 47.1, TrenchHalfWidth = 9.8, PyramidHalfLength = 18;
    // a strike point moving further than this (the rocket drifting off the pad) re-anchors the emitters
    private const double ReanchorDistance = 15;
    // the fire leaves the trench mouths angled up a little, not flat (user 10-09); heavier than air, it then arcs down
    private const double FireTilt = 0.1;   // 0.2 sent the fire up into the sky (10-09 shots); the video: nearly flat

    // fire glow on the pad (no shadow): orange, follows the effect's level
    private const float GlowRange = 120f, GlowIntensity = 15000f;
    private static readonly float3 GlowColor = new(1.0f, 0.42f, 0.12f);

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(Vehicle), nameof(Vehicle.UpdateExhaustLights));
            if (m == null) { Log.Warn("plume ground: exhaust light hook not found - no fire glow"); return; }
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(PlumeGround), nameof(GlowPostfix)));
        }
        catch (Exception ex)
        {
            Log.Error("plume ground: hooking failed", ex);
        }
    }

    /// <summary>Per frame, vehicles in view: the orange glow of the fire under the burning vehicle.</summary>
    private static void GlowPostfix(Vehicle __instance, Camera camera, IViewport viewport)
    {
        try
        {
            for (int i = 0; i < Active.Count; i++)
            {
                State s = Active[i];
                if (!ReferenceEquals(s.Owner, __instance) || s.Level < 0.02 || s.Planet == null) continue;
                doubleQuat ccf2cci = s.Planet.GetCcf2Cci(), cci2cce = s.Planet.GetCci2Cce();
                double3 egoV = camera.GetPositionEgo(__instance), posV = __instance.Orbit.StateVectors.PositionCci;
                float k = (float)(s.Level * Math.Max(Config.Current.Starship.PlumeGroundFxScale, 0.2));
                foreach (double3 g in s.GlowCcf)
                {
                    double3 ego = egoV + (g.Transform(ccf2cci) - posV).Transform(cci2cce);
                    Program.LightSystem.CreateLightInstance(Light.CreatePointLight(ego, GlowRange, GlowColor, GlowIntensity * k, ELightFlags.None), viewport);
                }
            }
        }
        catch
        {
        }
    }

    /// <summary>Main thread, every vehicle, before each physics step.</summary>
    public static void Update(Vehicle v)
    {
        var cfg = Config.Current.Starship;
        State s = States.GetOrCreateValue(v);
        double now = KsaBridge.Now;
        double dt = double.IsNaN(s.LastT) ? 0 : Math.Clamp(now - s.LastT, 0, 0.5);
        s.LastT = now;
        try
        {
            double target = 0, sizeScale = 1;
            double3 hitCci = default;
            Part? trenchOlm = null;
            Vehicle? trenchVessel = null;
            bool massey = GroundCrew.TestFx.Over(v);
            if (cfg.PlumeGroundFx && Burning(v, out double thrust, out double3 exitAsmb, out double3 exhaustAsmb))
                if (massey) { target = 1; sizeScale = GroundCrew.TestFx.Size(thrust); if (!s.Placed && v.Orbit.Parent is Celestial earth) SpawnMassey(s, v, earth, sizeScale); }
                else target = Trace(v, thrust, exitAsmb, exhaustAsmb, out hitCci, out sizeScale, out trenchOlm, out trenchVessel);
            // ease in / out (~0.3 s): engine start-up, shut-down and the climb away
            s.Level += (target - s.Level) * Math.Min(1, dt * 3.5);
            if (target <= 0 && s.Level < 0.01) s.Level = 0;

            double3 hitCcf = target > 0 && v.Orbit.Parent is Celestial pl ? hitCci.Transform(pl.GetCcf2Cci().Inverse()) : default;
            if (trenchOlm != null) s.TrenchSeenAt = now;
            // the moment the rocket is released the mount changes vehicle and is briefly not found: keep the trench
            bool keepTrench = s.Trench && trenchOlm == null && now - s.TrenchSeenAt < 3;
            if (!massey && !keepTrench && target > 0 && s.Level > 0.005 && (!s.Placed || (hitCcf - s.HitCcf).Length() > ReanchorDistance))
            {
                Retire(s);
                if (v.Orbit.Parent is Celestial planet)
                {
                    if (trenchOlm != null && trenchVessel != null) SpawnTrench(s, v, planet, hitCci, trenchOlm, trenchVessel);
                    else Spawn(s, v, planet, hitCci);
                }
            }
            else if (s.Level == 0 && s.Placed && !(s.Massey && now < s.WetUntil))
            {
                Retire(s);
            }

            float share = s.Emitters.Count > 0 ? PadQuality.Share(v) : 1f, big = PadQuality.SizeFor(share);
            double k = s.Level * Math.Max(cfg.PlumeGroundFxScale, 0) * share;
            double age = now - s.SpawnedAt;
            double steam = age < 10 ? 1 : Math.Max(0.3, 1 - (age - 10) / 8);
            float vel = (float)(0.6 + 0.4 * sizeScale);
            foreach (var e in s.Emitters)
            {
                var pe = e.Handle.TryGet();
                if (pe == null) continue;
                pe.SpawnRate = (float)(e.BaseRate * k * e.Weight * (e.Steam ? steam : 1));
                pe.ParticleInfo.Size = e.BaseSize * (float)sizeScale * big;
                pe.ParticleInfo.Velocity = e.BaseVelocity * vel;
            }
            FeedFire(v, s, sizeScale);
            FeedSteam(v, s, sizeScale, now, age);
            if (s.Level > 0 && now - s.DiagAt > 5)
            {
                s.DiagAt = now;
                int live = 0;
                foreach (var e in s.Emitters) live += e.Handle.TryGet()?.ActiveParticles ?? 0;
                Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"PLUMEFX '{v.Id}': level {s.Level:0.00} size {sizeScale:0.00}, {s.Emitters.Count} emitters, {live} particles"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"plume ground '{v.Id}': {ex.Message}");
        }
        Sweep(now);
    }

    /// <summary>Sum of the burning main nozzles (lit exhaust, RCS-sized jets ignored): thrust (N), thrust-weighted exit
    /// point and mean exhaust direction (assembly frame of <paramref name="v"/>).</summary>
    private static bool Burning(Vehicle v, out double thrust, out double3 exitAsmb, out double3 exhaustAsmb)
    {
        thrust = 0;
        exitAsmb = default;
        exhaustAsmb = default;
        var nozzles = v.Parts?.RocketNozzles;
        if (nozzles == null) return false;
        double3 sumPos = default, sumDir = default;
        var en = nozzles.ModulesAndAllStates.GetEnumerator();
        while (en.MoveNext())
        {
            var cur = en.Current;
            RocketNozzleState st = cur.State;
            if (cur.FxState.VolumetricExhaust?.IsActive != true || st.ThrustFraction < 0.01) continue;
            double f = st.Performance.TotalThrust * st.ThrustFraction;
            if (!(f > 50_000)) continue;
            double3 pos = new(st.ThrustLocationVehicleAsmb.X, st.ThrustLocationVehicleAsmb.Y, st.ThrustLocationVehicleAsmb.Z);
            double3 dir = new(st.ThrustDirectionVehicleAsmb.X, st.ThrustDirectionVehicleAsmb.Y, st.ThrustDirectionVehicleAsmb.Z);
            if (dir.Length() < 1e-6) continue;
            thrust += f;
            sumPos += pos * f;
            sumDir += double3.Normalize(dir) * f;
        }
        if (thrust < 300_000 || sumDir.Length() < 1e-6) return false;
        exitAsmb = sumPos / thrust;
        exhaustAsmb = double3.Normalize(sumDir);
        // the exhaust leaves opposite to the vehicle's control "up" (+X of the control frame); not the centre of mass:
        // a rocket still clamped to its 383,000 t launch mount has it BELOW the nozzles
        double3 upAsmb = double3.UnitX.Transform(v.GetHelm2Cci()).Transform(v.GetBody2Cci().Inverse());
        if (double3.Dot(exhaustAsmb, upAsmb) > 0) exhaustAsmb = -exhaustAsmb;
        return true;
    }

    /// <summary>Where the plume strikes the surface (CCI) and how strongly; 0 when it points sideways / up or is too high.</summary>
    private static double Trace(Vehicle v, double thrust, double3 exitAsmb, double3 exhaustAsmb, out double3 hitCci, out double sizeScale,
        out Part? trenchOlm, out Vehicle? trenchVessel)
    {
        hitCci = default;
        trenchOlm = null;
        trenchVessel = null;
        // 33 Raptors (~74 MN) full size; a ship (3 SL, ~7 MN) ~40 %
        sizeScale = Math.Clamp(Math.Sqrt(thrust / 74e6), 0.35, 1.0);
        var body = v.Orbit.Parent;
        doubleQuat b2c = v.GetBody2Cci();
        double3 posCci = v.Orbit.StateVectors.PositionCci;
        double3 com = v.CenterOfMassAsmb;
        double3 c = posCci + (exitAsmb - com).Transform(b2c);
        double3 d = double3.Normalize(exhaustAsmb.Transform(b2c));
        double3 up = double3.Normalize(c);
        double cos = -double3.Dot(d, up);
        if (cos < 0.3) return 0;
        double reach = 22 * Math.Sqrt(thrust / 1e6);
        double R = body.MeanRadius;
        double alt = c.Length() - R - KsaBridge.TerrainHeight(body, KsaBridge.V(up));
        if (alt > reach * 1.2 + 50) return 0;

        // terrain along the plume (a few fixed-point steps on the height under the moving point)
        double t = Math.Max(alt, 0) / cos;
        for (int i = 0; i < 4; i++)
        {
            double3 p = c + d * t;
            double h = p.Length() - R - KsaBridge.TerrainHeight(body, KsaBridge.V(double3.Normalize(p)));
            t = Math.Max(0, t + h / cos);
        }
        Vehicle? tower = Tower.NearestGround(KsaBridge.V(c + d * t), 250);
        Part? olm = FindOlm(tower, out Vehicle? ov) ?? FindOlm(v, out ov);
        if (olm != null && ov != null && TryPartMatrix(olm, out double4x4 m))
        {
            doubleQuat ob2c = ov.GetBody2Cci();
            double3 ocom = ov.CenterOfMassAsmb, opos = ov.Orbit.StateVectors.PositionCci;
            double3 o = new double3(0, 0, 0).Transform(m);
            double3 planeCci = opos + (new double3(OlmGroundX, 0, 0).Transform(m) - ocom).Transform(ob2c);
            double3 oupCci = double3.Normalize((new double3(1, 0, 0).Transform(m) - o).Transform(ob2c));
            double3 axisCci = opos + (o - ocom).Transform(ob2c);
            double den = double3.Dot(d, oupCci);
            if (den < -0.2)
            {
                double tp = double3.Dot(planeCci - c, oupCci) / den;
                double3 pp = c + d * tp;
                double3 off = pp - axisCci;
                double lateral = (off - oupCci * double3.Dot(off, oupCci)).Length();
                if (tp > -5 && lateral < OlmFootprint)
                {
                    t = Math.Max(tp, 0);
                    // the flame trench takes the exhaust and sends it out of both its mouths
                    trenchOlm = olm;
                    trenchVessel = ov;
                }
            }
        }
        hitCci = c + d * t;
        double x = Math.Clamp(1 - t / reach, 0, 1);
        return Math.Pow(x, 1.3);
    }

    // KittenPlasma's additive fire tongues (optional mod, called by reflection)
    private static Action<string, Celestial, double[]>? _fireSet;
    private static Action<string>? _fireClear;
    private static bool _fireLooked;

    private static void FeedFire(Vehicle v, State s, double sizeScale)
    {
        if (!_fireLooked)
        {
            _fireLooked = true;
            try
            {
                // mods load in their own contexts: look through the loaded assemblies, not by assembly-qualified name
                Type? t = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    if (asm.GetName().Name == "KittenPlasma") { t = asm.GetType("KittenPlasma.GroundFire"); if (t != null) break; }
                if (t == null) Log.Info("plume ground: KittenPlasma ground fire not loaded - volumetric fire only");
                if (t != null)
                {
                    _fireSet = (Action<string, Celestial, double[]>)Delegate.CreateDelegate(typeof(Action<string, Celestial, double[]>), t.GetMethod("Set")!);
                    _fireClear = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), t.GetMethod("Clear")!);
                    Log.Info("plume ground: KittenPlasma ground fire found");
                }
            }
            catch (Exception ex) { Log.Warn($"plume ground: KittenPlasma ground fire not usable: {ex.Message}"); }
        }
        if (_fireSet == null) return;
        string key = "KittenJeb:" + v.Id;
        s.FireKey = key;
        if (s.FireJets == null || s.Planet == null || s.Level < 0.02) { _fireClear?.Invoke(key); return; }
        double k = s.Level * Math.Max(Config.Current.Starship.PlumeGroundFxScale, 0);
        var d = (double[])s.FireJets.Clone();
        for (int j = 0; j + 9 < d.Length; j += 10)
        {
            // the ~45 m inside the trench + the river outside; under simulated steam only the bright root of it - the steam carries the glow on
            // (the long tongues stuck out behind it as flat orange sheets, 12-23)
            if (!s.Massey) d[j + 7] = s.Volumes ? 45 + 30 * sizeScale : 45 + 150 * sizeScale;
            d[j + 8] = Math.Clamp(k, 0, 1) * (s.Volumes ? 0.65 : 1);
        }
        _fireSet(key, s.Planet, d);
    }

    /// <summary>KittenPlasma's simulated steam: out of both trench mouths along the ground, up over them, out from under the mount - or in a ring
    /// round the strike point without a trench - and the fire that lights it.</summary>
    private static void FeedSteam(Vehicle v, State s, double sizeScale, double now, double age)
    {
        if (!s.Volumes || s.Planet == null) return;
        string key = "KJ:plume:" + v.Id;
        double k = s.Level * Math.Max(Config.Current.Starship.PlumeGroundFxScale, 0);
        if (k > 0.02) { s.Peak = Math.Max(s.Peak, k); s.WetUntil = now + 14; }
        double wet = k > 0.02 || double.IsNaN(s.WetUntil) ? 0 : Math.Clamp((s.WetUntil - now) / 14, 0, 1);
        if (k <= 0.02 && (wet <= 0 || !s.Trench && !s.Massey))
        {
            if (s.SteamFed) { s.SteamFed = false; s.Peak = 0; PadFxLink.Steam(key, s.Planet, null); PadFxLink.Lights(key, s.Planet, null); }
            return;
        }
        s.SteamFed = true;
        if (s.Massey)
        {
            if (k > 0.02) s.Big = sizeScale;
            GroundCrew.TestFx.Feed(key, s.Planet, k, s.Big, age, wet, PadQuality.Share(v));
            return;
        }
        double share = PadQuality.Share(v), size = 0.45 + 0.55 * sizeScale, q = k * share * (0.4 + 0.6 * sizeScale);
        var to = new List<double>();
        var lights = new List<double>();
        void Light(double3 p, double strength) { lights.Add(p.X); lights.Add(p.Y); lights.Add(p.Z); lights.Add(strength); }
        if (s.Trench && s.Vents is { Length: >= 7 } vents)
        {
            for (int m = 0; m < 2; m++)
            {
                double3 o = m == 0 ? -s.OutCcf : s.OutCcf;
                double3 fire = vents[m * 3], cloud = vents[m * 3 + 1], rise = vents[m * 3 + 2];
                if (k > 0.02)
                {
                    // the fire itself: a dense, fast, short-lived stream (9 puffs a second at 92 m/s came out 10 m apart, as separate bursts, 12-23)
                    PadFxLink.AddSteam(to, fire, double3.Normalize(o + s.UpCcf * 0.04), 150 * (0.55 + 0.45 * k) * size, 3.6 * size, 34 * q, 1, 2.4, 2, 3, 1, 1, 0.09);
                    PadFxLink.AddSteam(to, fire, double3.Normalize(o + s.UpCcf * 0.06), 135 * (0.55 + 0.45 * k) * size, 4.2 * size, 11 * q, 0.9, 36, 3, 3, 1, 1.4, 0.15);
                    PadFxLink.AddSteam(to, cloud, double3.Normalize(o + s.UpCcf * 0.10), 58 * size, 5 * size, 7 * q, 0.35, 38, 7, 2.5, 1, 1.6, 0.75);
                    PadFxLink.AddSteam(to, rise, double3.Normalize(o * 0.5 + s.UpCcf), 20, 6 * size, 2 * q, 0.1, 40, 9, 2, 0.95, 2.6, 0.4);
                    Light(vents[m * 3] + s.UpCcf * 1.5 + o * 10, 2.6 * k * size);
                }
                else PadFxLink.AddSteam(to, rise, s.UpCcf, 4, 3.0, 2.2 * wet * s.Peak * share, 0, 13, 9, 1, 0.55, 2.5, 0.5);
            }
            if (k > 0.02)
            {
                PadFxLink.AddSteam(to, vents[6], s.UpCcf, 38 * size, 4 * size, 6 * q, 0.15, 34, 6, 3, 0.9, 1.2, 2.0);
                Light(vents[6] + s.UpCcf * 4, 2.1 * k * size);
            }
            else PadFxLink.AddSteam(to, vents[6], s.UpCcf, 3, 2.4, 2.0 * wet * s.Peak * share, 0, 10, 8, 1, 0.45, 2.0, 0.6);
        }
        else if (k > 0.02)
        {
            // open ground: a wall jet all round the strike point, and the column that rises off it
            PadFxLink.AddSteam(to, s.HitCcf + s.UpCcf * 2, s.UpCcf, 90 * size, 2.6 * size, 18 * q, 0.5, 16, 3, 2, 0.85, 2.5, 2.0);
            PadFxLink.AddSteam(to, s.HitCcf + s.UpCcf * 3, s.UpCcf, 8, 4 * size, 2.5 * q, 0.1, 20, 14, 3, 0.8, 4, 0.6);
            Light(s.HitCcf + s.UpCcf * 6, 2.4 * k * size);
        }
        PadFxLink.Steam(key, s.Planet, to);
        PadFxLink.Lights(key, s.Planet, lights);
    }

    private static Part? FindOlm(Vehicle? v, out Vehicle? owner)
    {
        owner = null;
        if (v?.Parts == null) return null;
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id.StartsWith("KJGSE_PAD", StringComparison.Ordinal)) { owner = v; return p; }
        return null;
    }

    /// <summary>Part assembly -> vehicle assembly. KSA's cached matrix throws DivideByZero right after a staging (the
    /// ignition stages the rocket): recompute, fall back to the last good one.</summary>
    private static bool TryPartMatrix(Part p, out double4x4 m)
    {
        try
        {
            m = p.ComputeMatrixAsmb2VehicleAsmb();
            LastPartMatrix[p.InstanceId] = m;
            return true;
        }
        catch
        {
            return LastPartMatrix.TryGetValue(p.InstanceId, out m);
        }
    }

    /// <summary>Both emitters anchored to the planet at the strike point (KSA's ground-impact pattern: a planet-fixed
    /// origin, +X of the emitter = the surface normal; PlaneCollision collides with the plane through that origin).</summary>
    private static void Spawn(State s, Vehicle v, Celestial planet, double3 hitCci)
    {
        doubleQuat cci2ccf = planet.GetCcf2Cci().Inverse();
        double3 hitCcf = hitCci.Transform(cci2ccf);
        double3 upCcf = double3.Normalize(hitCcf);
        var origin = new BubbleOrigin
        {
            Time = Universe.GetElapsedTime(),
            Parent = planet,
            BubFrame = BubbleFrame.Ccf,
            PositionBub = hitCcf,
            VelocityBub = double3.Zero,
        };
        s.Owner = v;
        s.Planet = planet;
        s.HitCcf = hitCcf;
        s.Trench = false;
        s.Placed = true;
        s.UpCcf = upCcf;
        s.Volumes = PadFxLink.Ready && KsaBridge.Planet(planet).HasAtmosphere;
        s.SpawnedAt = KsaBridge.Now;
        s.GlowCcf.Clear();
        s.GlowCcf.Add(hitCcf + upCcf * 8);
        // the gas comes DOWN the plume: the impinging emitter's +X points into the ground, its cone spreads it
        if (!s.Volumes)
        {
            Add(s, planet, origin, "KJ_Plume_Impinge", Rotation(-upCcf));
            Add(s, planet, origin, "KJ_Plume_Billow", Rotation(upCcf));
        }
        if (!Active.Contains(s)) Active.Add(s);
        Log.Info($"plume ground '{v.Id}': {s.Emitters.Count} emitters anchored at the plume strike point");
    }

    private static void SpawnTrench(State s, Vehicle v, Celestial planet, double3 hitCci, Part olm, Vehicle ov)
    {
        if (!TryPartMatrix(olm, out double4x4 m)) { Spawn(s, v, planet, hitCci); return; }
        doubleQuat ob2c = ov.GetBody2Cci();
        double3 ocom = ov.CenterOfMassAsmb, opos = ov.Orbit.StateVectors.PositionCci;
        doubleQuat cci2ccf = planet.GetCcf2Cci().Inverse();
        double3 o = new double3(0, 0, 0).Transform(m);
        double3 ToCcf(double3 partPos) => (opos + (partPos.Transform(m) - ocom).Transform(ob2c)).Transform(cci2ccf);
        double3 DirCcf(double3 partDir) => double3.Normalize((partDir.Transform(m) - o).Transform(ob2c).Transform(cci2ccf));
        double3 upCcf = DirCcf(new double3(1, 0, 0));
        double3 axisCcf = DirCcf(new double3(0, 0, 1));
        s.Owner = v;
        s.Planet = planet;
        s.HitCcf = hitCci.Transform(cci2ccf);
        s.Trench = true;
        s.Placed = true;
        s.OutCcf = axisCcf;
        s.UpCcf = upCcf;
        s.Volumes = PadFxLink.Ready;
        if (s.Volumes)
        {
            s.Vents = new double3[7];
            for (int i = 0; i < 2; i++)
            {
                double sg = i == 0 ? -1 : 1;
                s.Vents[i * 3] = ToCcf(new double3(OlmGroundX + 3, 0, sg * 24));
                s.Vents[i * 3 + 1] = ToCcf(new double3(OlmGroundX + 2.5, 0, sg * 50));
                s.Vents[i * 3 + 2] = ToCcf(new double3(OlmGroundX + 2, 0, sg * 46));
            }
            s.Vents[6] = ToCcf(new double3(OlmGroundX + 3, 0, 0));
        }
        s.SpawnedAt = KsaBridge.Now;
        var jets = new List<double>();
        foreach (double z in new[] { TrenchZMin, TrenchZMax })
        {
            double sign = Math.Sign(z);
            double3 outCcf = axisCcf * sign;
            // the fire starts INSIDE the pad - in the trench under the booster - and runs along it out of both mouths
            // (user 10-09: "es dentro, porque es el pad")
            jets.AddRange(new[] { 0.0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            {
                // the fire starts under the booster, inside the trench (the mount hides it), and comes out of the mouth
                double3 mouth = ToCcf(new double3(OlmGroundX + 1.0, 0, sign * 4));
                // half the tilt: the tongue starts 43 m back, inside the trench, and the shader bends it up on its own
                double3 dirF = double3.Normalize(outCcf * Math.Cos(FireTilt * 0.5) + upCcf * Math.Sin(FireTilt * 0.5));
                int b0 = jets.Count - 10;
                jets[b0] = mouth.X; jets[b0 + 1] = mouth.Y; jets[b0 + 2] = mouth.Z;
                jets[b0 + 3] = dirF.X; jets[b0 + 4] = dirF.Y; jets[b0 + 5] = dirF.Z;
                jets[b0 + 6] = 2 * TrenchHalfWidth; jets[b0 + 7] = 120; jets[b0 + 9] = PyramidHalfLength - 4;     // hidden only under the mount's pyramid: it shows over the pad
            }
            if (s.Volumes) continue;
            // the volumetric fire body from the edge of the mount's pyramid: out of the pad, not over the pyramid
            Add(s, planet, Origin(planet, ToCcf(new double3(OlmGroundX + 1.5, 0, sign * PyramidHalfLength))), "KJ_Plume_TrenchFire",
                Rotation(double3.Normalize(outCcf * Math.Cos(FireTilt) + upCcf * Math.Sin(FireTilt))));
            Add(s, planet, Origin(planet, ToCcf(new double3(OlmGroundX, 0, z + sign * 25))), "KJ_Plume_TrenchCloud", Rotation(upCcf));
            // steam lifting off the river of fire
            Add(s, planet, Origin(planet, ToCcf(new double3(OlmGroundX, 0, z + sign * 75))), "KJ_Plume_RiverSteam", Rotation(upCcf));
        }
        if (!s.Volumes) Add(s, planet, Origin(planet, ToCcf(new double3(OlmGroundX, 0, 0))), "KJ_Plume_Billow", Rotation(upCcf), 0.6);
        s.GlowCcf.Clear();
        foreach (double z in new[] { TrenchZMin, TrenchZMax })
            s.GlowCcf.Add(ToCcf(new double3(OlmGroundX + 8, 0, z + Math.Sign(z) * 12)));
        s.FireJets = jets.ToArray();
        if (!Active.Contains(s)) Active.Add(s);
        Log.Info($"plume ground '{v.Id}': flame trench, {s.Emitters.Count} emitters at both mouths");
    }

    /// <summary>The static fire of a ship at Massey's: down through the stand into the trench, out at its mouth and up the ramp.</summary>
    private static void SpawnMassey(State s, Vehicle v, Celestial planet, double size)
    {
        s.Owner = v;
        s.Planet = planet;
        s.HitCcf = GroundCrew.TestFx.Hit;
        s.UpCcf = double3.Normalize(s.HitCcf);
        s.Trench = false;
        s.Massey = s.Placed = true;
        s.Volumes = PadFxLink.Ready;
        s.SpawnedAt = KsaBridge.Now;
        s.WetUntil = double.NaN;
        s.FireJets = GroundCrew.TestFx.River(size);
        s.GlowCcf.Clear();
        s.GlowCcf.AddRange(GroundCrew.TestFx.Glow());
        if (!s.Volumes)
        {
            double3 dir = new(s.FireJets[3], s.FireJets[4], s.FireJets[5]);
            Add(s, planet, Origin(planet, s.GlowCcf[0] - s.UpCcf * 6), "KJ_Plume_TrenchFire", Rotation(dir), 0.6);
            Add(s, planet, Origin(planet, s.GlowCcf[2]), "KJ_Plume_TrenchCloud", Rotation(s.UpCcf), 0.6);
        }
        if (!Active.Contains(s)) Active.Add(s);
        Log.Info($"plume ground '{v.Id}': Massey's trench, {(s.Volumes ? "simulated steam" : s.Emitters.Count + " emitters")}");
    }

    private static BubbleOrigin Origin(Celestial planet, double3 posCcf) => new()
    {
        Time = Universe.GetElapsedTime(),
        Parent = planet,
        BubFrame = BubbleFrame.Ccf,
        PositionBub = posCcf,
        VelocityBub = double3.Zero,
    };

    private static void Add(State s, Celestial planet, BubbleOrigin origin, string id, float4x4 rotation, double weight = 1)
    {
        var ps = Program.Instance.ParticleSystem;
        if (!ps.GetAndInitializeEmitters(id, out var handles)) { Log.Warn($"plume ground: emitter '{id}' not available"); return; }
        foreach (var h in handles)
        {
            var pe = h.TryGet();
            if (pe == null) continue;
            pe.LocalOffset = rotation;
            pe.Context.Astronomical = planet;
            pe.Context.Vehicle = null;
            pe.Origin = origin;
            planet.AddEmitter(h);
            s.Emitters.Add(new Emitter { Handle = h, BaseRate = pe.SpawnRate, BaseSize = pe.ParticleInfo.Size, BaseVelocity = pe.ParticleInfo.Velocity, Weight = weight,
                Steam = id is "KJ_Plume_TrenchCloud" or "KJ_Plume_Billow" });
            pe.SpawnRate = 0;
        }
    }

    private static float4x4 Rotation(double3 xAxis)
    {
        double3 x = new(1, 0, 0), d = double3.Normalize(xAxis);
        double c = double3.Dot(x, d);
        doubleQuat q = c > 0.999999 ? doubleQuat.Identity
            : c < -0.999999 ? doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), Math.PI)
            : doubleQuat.CreateFromAxisAngle(double3.Normalize(double3.Cross(x, d)), Math.Acos(Math.Clamp(c, -1, 1)));
        return float4x4.Pack(double4x4.CreateFromQuaternion(q));
    }

    /// <summary>Stop spawning; the emitters go once their longest-lived particles (billows, 18 s) are gone.</summary>
    private static void Retire(State s)
    {
        double now = KsaBridge.Now;
        foreach (var e in s.Emitters)
        {
            var pe = e.Handle.TryGet();
            if (pe != null) pe.SpawnRate = 0;
            if (s.Planet != null) Retired.Add((s.Planet, e.Handle, now + 20));
        }
        s.Emitters.Clear();
        s.Placed = s.Massey = false;
        s.FireJets = null;
        Active.Remove(s);
    }

    /// <summary>The vehicle is gone (removed mid-flight, destroyed): its planet-anchored smoke and fire would otherwise
    /// keep spawning at their last rate forever - nothing updates them any more (user 10-13).</summary>
    public static void OnVehicleDisposed(Vehicle v)
    {
        for (int i = Active.Count - 1; i >= 0; i--)
            if (ReferenceEquals(Active[i].Owner, v)) Abandon(Active[i], "vehicle removed");
    }

    private static void Abandon(State s, string why)
    {
        int n = s.Emitters.Count;
        Retire(s);
        s.Level = 0;
        if (s.FireKey != null) { try { _fireClear?.Invoke(s.FireKey); } catch { } s.FireKey = null; }
        Log.Info($"plume ground '{s.Owner?.Id}': {n} emitters retired ({why})");
    }

    private static void Sweep(double now)
    {
        // safety net: an effect whose vehicle has stopped updating (removed without a Dispose we saw)
        for (int i = Active.Count - 1; i >= 0; i--)
            if (!double.IsNaN(Active[i].LastT) && (now - Active[i].LastT > 5 || now < Active[i].LastT - 60)) Abandon(Active[i], "vehicle no longer updated");
        for (int i = Retired.Count - 1; i >= 0; i--)
        {
            var (planet, h, killAt) = Retired[i];
            if (now < killAt && now > killAt - 60) continue;     // (a time jump backwards / reload: clean up too)
            try
            {
                planet.RemoveEmitter(h);
                h.TryGet()?.Kill();
            }
            catch
            {
            }
            Retired.RemoveAt(i);
        }
    }
}
