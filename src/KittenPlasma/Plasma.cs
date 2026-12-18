using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KittenPlasma;

/// <summary>One glowing volume: a sphere (start == end) or a capsule, in the parent body's rotating frame.</summary>
internal struct PlasmaBlob
{
    public double3 StartCcf, EndCcf;
    public double3 VelocityCcf;
    public float Radius;
    public float3 Color;
    public float Emission, Density, NoiseScale, EdgeSharpness, Fade;
}

/// <summary>The plasma of one vehicle this frame.</summary>
internal sealed class PlasmaVehicle
{
    public Vehicle Vehicle = null!;
    public Celestial? Parent;
    public readonly List<PlasmaBlob> Blobs = new();
    public double Intensity, HeatFlux, Airspeed, Density;
    public double Smoothed, LastTime = double.NaN;
    public string Status = "";
    public readonly VehicleShape Shape = new();
    public string LastNote = "";
    /// <summary>For the mesh effect: direction of travel through the air (CCE axes, unit), the vehicle's box centre
    /// (assembly frame), its bounding radius and size.</summary>
    public double3 FlowCce;
    public double3 CenterAsmb;
    public double Radius, Size;
    public float Seed = (float)new Random().NextDouble() * 100f;
    public readonly List<(double3 p, double3 n, double facing, float key)> Points = new();
    public readonly Dictionary<Part, float4x4> Matrices = new();
    /// <summary>Streak anchors (vehicle assembly frame): where the flow leaves the hull. Replaced whole each frame.</summary>
    public (double3 p, double3 n, float key)[] Anchors = Array.Empty<(double3, double3, float)>();
}

/// <summary>
/// Re-entry plasma, from what the vehicle goes through (never changes it):
///  - heating: Sutton-Graves stagnation flux q = 1.7415e-4 sqrt(rho / Rn) v^3 (Rn 9 m), with an ionisation threshold on
///    the airspeed - it lights up around 80-90 km on a Starship return, peaks at 60-70 km and dies out below ~45 km;
///  - the shock layer: glowing gas hugging each part's windward side (the belly, the flaps, the nose), brightest where the
///    wall faces the flow, a little off the wall (the shock stand-off);
///  - the wake: ionised gas streaming behind, widening, cooling from pink to orange and fading.
/// Drawn by KSA's explosion / plume trail raymarcher: CopySegmentsTo gets our volumes appended, and an invisible
/// explosion volume of ours keeps that pass on while there is plasma.
/// </summary>
internal static class Plasma
{
    private static readonly Dictionary<Vehicle, PlasmaVehicle> Vehicles = new();
    private static readonly List<PlasmaVehicle> Active = new();
    private static volatile PlasmaVehicle[] _render = Array.Empty<PlasmaVehicle>();
    private static ExplosionVolumeTemplate? _keepAlive;
    private static double _keepAliveUntil = double.NegativeInfinity;
    private static double _logAt;
    public static int LastSegments;

    public static IEnumerable<PlasmaVehicle> All => Active;
    /// <summary>Vehicles with plasma this frame, read by the renderers.</summary>
    public static PlasmaVehicle[] Render => _render;

    public static bool Install(Harmony h)
    {
        // 5707 rebuilt KSA's explosion volumes (a shape entry per ball, a new raymarcher): the volumetric glow is off until it is ported
        // to them; the mesh shells and the vapour do not use it
        Settings.Current.UseVolumes = false;
        Log.Warn("KSA 5707: volumetric plasma off (mesh plasma shells and vapour stay)");
        return true;
    }

    // ------------------------------------------------------------------ per frame

    private static double _updMaxMs;

    public static void Update()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { UpdateInner(); }
        finally
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _updMaxMs = Math.Max(_updMaxMs, ms);
            if (ms > 8) Log.Info($"SLOW plasma update {ms:0.0} ms");
        }
    }

    private static void UpdateInner()
    {
        var s = Settings.Current;
        Active.Clear();
        double now;
        try { now = Universe.GetElapsedSeconds(); } catch { return; }
        try
        {
            var system = Universe.CurrentSystem;
            if (system != null && s.Enabled)
            {
                foreach (Vehicle v in system.All.OfType<Vehicle>())
                {
                    if (v is KittenEva || v.Parts == null) continue;
                    if (!Vehicles.TryGetValue(v, out var pv)) { pv = new PlasmaVehicle { Vehicle = v }; Vehicles[v] = pv; }
                    if (Build(pv, now)) Active.Add(pv);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("update", ex);
        }
        // forget vehicles gone
        if (Vehicles.Count > Active.Count + 64) Vehicles.Clear();
        _render = Active.ToArray();
        if (_render.Length > 0 && s.UseVolumes) KeepPassOn(now);

        if (now - _logAt > 5 || now < _logAt)
        {
            _logAt = now;
            foreach (var pv in Active) Log.Info($"PLASMA '{pv.Vehicle.Id}' {pv.Status} | update max {_updMaxMs:0.00} ms");
            _updMaxMs = 0;
        }
    }

    /// <summary>KSA runs the volume pass only with an explosion volume alive: an invisible one of ours (fade 0).</summary>
    private static void KeepPassOn(double now)
    {
        try
        {
            return;
#pragma warning disable CS0162
            _keepAlive ??= CreateKeepAlive();
            var pv = _render[0];
            if (pv.Parent == null) return;
            // ExplosionVolumes.Spawn(_keepAlive, pv.Parent, pv.Blobs.Count > 0 ? pv.Blobs[0].StartCcf : default, default, 1f, 0f);
            _keepAliveUntil = now + _keepAlive.LifeSeconds * 0.8;
        }
        catch (Exception ex)
        {
            Log.Debug($"keep-alive: {ex.Message}");
            _keepAliveUntil = now + 5;
        }
    }

    private static ExplosionVolumeTemplate CreateKeepAlive()
    {
        var t = new ExplosionVolumeTemplate { Id = "KittenPlasmaKeepAlive", LifeSeconds = 30f };
        t.Radius.Start = t.Radius.Peak = t.Radius.End = 0.01f;
        t.Fade.Start = t.Fade.Peak = t.Fade.End = 0f;
        t.Emission.Start = t.Emission.Peak = t.Emission.End = 0f;
        t.Density.Start = t.Density.Peak = t.Density.End = 0f;
        try { t.ColorStops.OnDataLoad(KSA.Mod.Empty); } catch { }
        try { AccessTools.Method(typeof(ExplosionVolumeTemplate), "Sanitize")?.Invoke(t, null); } catch { }
        return t;
    }

    private static double Smooth(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static float3 Col(float[] c) => c.Length >= 3 ? new float3(c[0], c[1], c[2]) : new float3(1, 0.5f, 0.7f);

    /// <summary>The plasma of one vehicle this frame; false when there is none.</summary>
    private static bool Build(PlasmaVehicle pv, double now)
    {
        var s = Settings.Current;
        Vehicle v = pv.Vehicle;
        pv.Blobs.Clear();
        if (v.Parent is not Celestial parent) return false;
        pv.Parent = parent;

        // what the vehicle goes through
        double rho = v.PhysicsEnvironment.AtmosphericDensity;
        double3 vAirCci = v.GetSurfaceVelocityCci();
        double speed = vAirCci.Length();
        double qdot = 1.7415e-4 * Math.Sqrt(Math.Max(rho, 0) / 9.0) * speed * speed * speed;
        // (start above full - crossed sliders - would make a step: keep full at least a bit above start)
        double full = Math.Max(s.GlowFullFlux, s.GlowStartFlux * 1.5 + 1000);
        double intensity = Smooth(s.GlowStartFlux, full, qdot) * Smooth(s.IonisationSpeed, s.IonisationSpeed + 1800, speed);
        bool forced = s.ForceIntensity >= 0;
        if (forced) intensity = Math.Clamp(s.ForceIntensity, 0, 1);
        pv.HeatFlux = qdot;
        pv.Airspeed = speed;
        pv.Density = rho;
        // the glow builds up and dies down over a few seconds (gas heating, ionisation, recombination), never in a step
        double dt = double.IsFinite(pv.LastTime) ? Math.Clamp(now - pv.LastTime, 0, 5) : 0;
        pv.LastTime = now;
        double tau = intensity > pv.Smoothed ? 2.0 : 3.0;
        pv.Smoothed = dt > 0 ? pv.Smoothed + (intensity - pv.Smoothed) * (1 - Math.Exp(-dt / tau)) : (forced ? intensity : 0);
        intensity = pv.Smoothed;
        pv.Intensity = intensity;
        if (intensity < 0.01) return false;

        // frames: assembly -> body (CoM offset) -> CCE -> CCF (the parent's rotating frame)
        doubleQuat body2Cce = v.Body2Cce;
        doubleQuat cce2Ccf = parent.GetCce2Ccf();
        double3 posCce = v.GetPositionCce();
        double3 com = v.CenterOfMassAsmb;
        double3 ToCcf(double3 asmb) => (posCce + (asmb - com).Transform(body2Cce)).Transform(cce2Ccf);

        // the direction the vehicle moves through the air, in its assembly frame
        double3 flowAsmb;
        double3 velCcf;
        if (forced)
        {
            var f = s.ForceFlowAsmb;
            flowAsmb = new double3(f.Length > 0 ? f[0] : 0, f.Length > 1 ? f[1] : 0, f.Length > 2 ? f[2] : 1);
            velCcf = default;
        }
        else
        {
            double3 vAirCce = vAirCci.Transform(parent.GetCci2Cce());
            flowAsmb = vAirCce.Transform(body2Cce.Inverse());
            // the CCF frame turns with the planet: what moves the volumes there is the airspeed
            velCcf = vAirCce.Transform(cce2Ccf);
        }
        double fl = flowAsmb.Length();
        if (fl < 1e-6) return false;
        double3 u = flowAsmb / fl;
        pv.FlowCce = u.Transform(body2Cce);
        var (bbMin, bbMax) = v.Parts.ComputeBoundingBoxAsmb();
        pv.CenterAsmb = (bbMin + bbMax) * 0.5;
        pv.Radius = (bbMax - bbMin).Length() * 0.5;
        pv.Size = Math.Max(bbMax.X - bbMin.X, Math.Max(bbMax.Y - bbMin.Y, bbMax.Z - bbMin.Z));
        // the real shape: points over every part's surface, rebuilt when the vehicle changes (staging, docking)
        var shape = pv.Shape;
        if (shape.PartCount != v.Parts.Count) shape.Build(v, 3000);
        BuildAnchors(pv, u, s);
        if (!s.UseVolumes)
        {
            pv.Status = $"{(forced ? "FORCED " : "")}glow {intensity:0.00} q {qdot / 1000:0} kW/m2 v {speed:0} m/s rho {rho:0.00e0} | size {pv.Size:0} m, {pv.Anchors.Length} streaks";
            return true;
        }
        if (shape.Samples.Count == 0) { Note(pv, "no surface points (see the shape line)"); return false; }

        float3 core = Col(s.CoreColor), layer = Col(s.LayerColor), wakeCol = Col(s.WakeColor);
        float bright = (float)(s.Brightness * intensity);
        int budget = Math.Max(s.MaxSegments, 30);
        int wakeChains = Math.Clamp(budget / 12, 4, 18);
        const int puffs = 5;
        int layerBudget = Math.Max(budget - wakeChains * puffs, 10);

        // where each surface point is now and how squarely it faces the flow
        var pts = pv.Points;
        pts.Clear();
        pv.Matrices.Clear();
        double windArea = 0;
        int nWind = 0;
        double3 bmin = new(double.MaxValue), bmax = new(double.MinValue);
        foreach (var smp in shape.Samples)
        {
            if (!pv.Matrices.TryGetValue(smp.Owner, out var m))
            {
                m = float4x4.Pack(smp.Owner.MatrixAsmb2VehicleAsmb);
                pv.Matrices[smp.Owner] = m;
            }
            float3 pf = smp.Local.Transform(m);
            float3 nf = (smp.Local + smp.LocalNormal).Transform(m) - pf;
            double3 pp = new(pf.X, pf.Y, pf.Z);
            double3 nn = new(nf.X, nf.Y, nf.Z);
            double nl = nn.Length();
            if (nl < 1e-9) continue;
            nn /= nl;
            double facing = double3.Dot(nn, u);
            pts.Add((pp, nn, facing, smp.Key));
            bmin = new double3(Math.Min(bmin.X, pp.X), Math.Min(bmin.Y, pp.Y), Math.Min(bmin.Z, pp.Z));
            bmax = new double3(Math.Max(bmax.X, pp.X), Math.Max(bmax.Y, pp.Y), Math.Max(bmax.Z, pp.Z));
            if (facing > 0.15) { windArea += smp.Area; nWind++; }
        }
        if (nWind == 0) { Note(pv, $"no point faces the flow ({pts.Count} points, flow {u.X:0.00} {u.Y:0.00} {u.Z:0.00})"); return false; }
        double3 half = (bmax - bmin) * 0.5;
        double vehSize = Math.Max(half.X, Math.Max(half.Y, half.Z));
        int nLayer = Math.Min(layerBudget, nWind);
        double r = Math.Clamp(Math.Sqrt(windArea / nLayer) * 1.15, 0.25, 10);

        // the shock layer: hot gas hugging every wall that faces the flow, a little off it, boiling
        int placed = 0;
        foreach (var (p, n, facing, key) in pts)
        {
            if (placed >= nLayer) break;
            if (facing <= 0.15) continue;
            placed++;
            double ph = key * 6.2831853 * 7;
            double wob = Math.Sin(now * (4.0 + key * 9.0) + ph);
            double3 tan = double3.Cross(n, u);
            double tl = tan.Length();
            tan = tl > 1e-6 ? tan / tl : default;
            double3 pos = p + n * (r * (0.45 + 0.12 * wob)) + tan * (0.3 * r * Math.Sin(now * 3.1 + ph * 1.7));
            float hot = (float)(facing * facing);
            pv.Blobs.Add(new PlasmaBlob
            {
                StartCcf = ToCcf(pos),
                EndCcf = ToCcf(pos),
                VelocityCcf = velCcf,
                Radius = (float)(r * (0.9 + 0.2 * wob) * (0.85 + 0.3 * intensity)),
                Color = Lerp(layer, core, hot),
                Emission = bright * (2.5f + 9f * hot) * (float)(0.75 + 0.25 * wob),
                Density = (float)(s.Density * (0.04 + 0.1 * hot) * (0.4 + 0.6 * intensity)),
                NoiseScale = 1.8f,
                EdgeSharpness = 0.5f,
                Fade = 1f,
            });
        }

        // the wake: gas leaving the body where the flow separates (the silhouette edges), outside the hull, streaming
        // back in elongated pockets that widen and cool from pink to orange
        double length = s.WakeLength * vehSize * (1.5 + 4.5 * intensity);
        int chains = 0;
        foreach (var (p, n, facing, key) in pts)
        {
            if (chains >= wakeChains) break;
            if (facing < -0.08 || facing > 0.22) continue;
            chains++;
            double3 outward = n - u * double3.Dot(n, u);
            double ol = outward.Length();
            outward = ol > 1e-6 ? outward / ol : default;
            double3 start = p + n * (r * 0.8);
            double segLen = length / puffs * 1.3;
            for (int j = 0; j < puffs; j++)
            {
                double a = ((double)j / puffs + now * 0.85 + key) % 1.0;
                double dist = a * length;
                double3 c = start - u * dist + outward * (0.18 * dist);
                double fade = Math.Pow(1 - a, 1.5) * Smooth(0, 0.08, a) * (0.75 + 0.25 * Math.Sin(now * 9.0 + key * 40));
                pv.Blobs.Add(new PlasmaBlob
                {
                    StartCcf = ToCcf(c + u * (segLen * 0.5)),
                    EndCcf = ToCcf(c - u * (segLen * 0.5)),
                    VelocityCcf = velCcf,
                    Radius = (float)(r * (0.7 + 2.2 * a)),
                    Color = Lerp(layer, wakeCol, (float)Math.Min(a * 2.2, 1)),
                    Emission = bright * 6f * (float)fade,
                    Density = (float)(s.Density * 0.035 * fade * (0.4 + 0.6 * intensity)),
                    NoiseScale = 1.3f,
                    EdgeSharpness = 0.4f,
                    Fade = 1f,
                });
            }
        }
        pv.Status = $"{(forced ? "FORCED " : "")}glow {intensity:0.00} q {qdot / 1000:0} kW/m2 v {speed:0} m/s rho {rho:0.00e0} | {pv.Blobs.Count} volumes ({placed} layer, {chains} wake streams, r {r:0.0} m), wake {length:0} m, {shape.Samples.Count} surface points";
        return true;
    }

    /// <summary>Where the streaks start: surface points on the band where the wall turns away from the flow (the
    /// shoulders, flap and fin edges), picked in fixed key order so the same ones stay from frame to frame.</summary>
    private static void BuildAnchors(PlasmaVehicle pv, double3 u, Settings s)
    {
        var shape = pv.Shape;
        int want = Math.Clamp(s.StreakCount, 0, 256);
        if (want == 0 || shape.Samples.Count == 0) { pv.Anchors = Array.Empty<(double3, double3, float)>(); return; }
        var list = new List<(double3, double3, float)>(want);
        pv.Matrices.Clear();
        foreach (var smp in shape.Samples)
        {
            if (list.Count >= want) break;
            if (!pv.Matrices.TryGetValue(smp.Owner, out var m))
            {
                m = float4x4.Pack(smp.Owner.MatrixAsmb2VehicleAsmb);
                pv.Matrices[smp.Owner] = m;
            }
            float3 pf = smp.Local.Transform(m);
            float3 nf = (smp.Local + smp.LocalNormal).Transform(m) - pf;
            double3 nn = new(nf.X, nf.Y, nf.Z);
            double nl = nn.Length();
            if (nl < 1e-9) continue;
            nn /= nl;
            double facing = double3.Dot(nn, u);
            if (facing < -0.05 || facing > 0.3) continue;
            list.Add((new double3(pf.X, pf.Y, pf.Z), nn, smp.Key));
        }
        pv.Anchors = list.ToArray();
    }

    private static void Note(PlasmaVehicle pv, string why)
    {
        if (pv.LastNote == why) return;
        pv.LastNote = why;
        Log.Info($"no plasma on '{pv.Vehicle.Id}': {why}");
    }

    private static float3 Lerp(float3 a, float3 b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    // ------------------------------------------------------------------ into KSA's volume list

    private static void CopyPostfix(TrailSegmentData[] destination, TrailSegmentMotionData[] motion, int startIndex, Celestial parent,
        double3 cameraPositionCcf, double maxDistance, double3 parentPositionEgo, doubleQuat ccf2Cce, ref int __result)
    {
        var list = _render;
        if (list.Length == 0 || !Settings.Current.UseVolumes) return;
        try
        {
            int n = 0;
            float dt = Math.Max((float)Universe.GetLastSimStep().DeltaTime, 1e-4f);
            uint flags = 1u | PlasmaShader.FlagPlasma;
            foreach (var pv in list)
            {
                if (pv.Parent != parent) continue;
                foreach (var b in pv.Blobs)
                {
                    int idx = startIndex + __result + n;
                    if (idx >= destination.Length || idx >= motion.Length) break;
                    if ((b.StartCcf - cameraPositionCcf).Length() - b.Radius > maxDistance) continue;
                    float3 s0 = float3.Pack(parentPositionEgo + b.StartCcf.Transform(ccf2Cce));
                    float3 s1 = float3.Pack(parentPositionEgo + b.EndCcf.Transform(ccf2Cce));
                    double3 back = b.VelocityCcf * dt;
                    float3 p0 = float3.Pack(parentPositionEgo + (b.StartCcf - back).Transform(ccf2Cce));
                    float3 p1 = float3.Pack(parentPositionEgo + (b.EndCcf - back).Transform(ccf2Cce));
                    destination[idx] = new TrailSegmentData
                    {
                        Start = new float4(s0, b.Radius),
                        End = new float4(s1, b.Radius),
                        Properties = new float4(b.Radius, b.Fade, b.Radius, b.Fade),
                        Colors = new uint4(
                            KSA.Rendering.Utils.PackColorUint(b.Color, 1f),
                            TrailSegmentData.PackHalf2((float)(Universe.GetElapsedSeconds() * 0.6 % 512.0), 1f),
                            TrailSegmentData.PackHalf2(b.Emission, b.Density),
                            TrailSegmentData.PackFlagsEdgeSharpnessAndNoiseScale(flags, b.EdgeSharpness, b.NoiseScale)),
                    };
                    motion[idx] = new TrailSegmentMotionData { PreviousStart = new float4(p0, 0f), PreviousEnd = new float4(p1, 0f) };
                    n++;
                }
            }
            __result += n;
            LastSegments = n;
        }
        catch (Exception ex)
        {
            Log.Debug($"copy: {ex.Message}");
        }
    }

    public static void Clear()
    {
        Vehicles.Clear();
        Active.Clear();
        _render = Array.Empty<PlasmaVehicle>();
    }
}
