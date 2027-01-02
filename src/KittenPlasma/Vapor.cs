using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>One vapour collar: where it starts on the vehicle (assembly frame), the hull radius there, how strong.</summary>
internal struct VaporCollar
{
    public double3 StationAsmb;
    public double Radius, Strength;
    /// <summary>0 a pointed nose (the radius grows over several radii), 1 a blunt end (a flat base: full radius at once).</summary>
    public double Blunt;
    /// <summary>A pointed nose: its length from the tip to this shoulder (m), 0 otherwise. The fog wraps the nose cone and
    /// the hull cover is a cone of this shape (a cylinder closed by a disc at the shoulder drew a dark disc there and left
    /// the nose bare on the ship going up, user 10-24).</summary>
    public double NoseLen;
    /// <summary>Distance from the end facing the flow to this collar's station (m).</summary>
    public double FromTip;
}

internal sealed class VaporVehicle
{
    public Vehicle Vehicle = null!;
    public double Intensity, Smoothed, LastTime = double.NaN, Mach, Height, Q, Airspeed;
    /// <summary>Direction of travel through the air (CCE axes, unit).</summary>
    public double3 FlowCce;
    public readonly List<VaporCollar> Collars = new();
    public int ProfileParts = -1;
    public double ProfileAt = double.NegativeInfinity;
    public double3 AxisAsmb;
    /// <summary>The vehicle's envelope every 0.5 m from the end facing the flow: the widest any piece reaches up to there
    /// (flaps and fins included). The nose's vapour cone follows it: it opens where the vehicle widens (user 10-24: it
    /// did not follow the ship's shape, the forward flaps went through it).</summary>
    public double[] Envelope = Array.Empty<double>();
    public double Length;
    /// <summary>Hull radius every 0.5 m from the end facing the flow (the skin, not flaps or parts inside) and that end
    /// (assembly frame).</summary>
    public double[] Hull = Array.Empty<double>();
    public double3 TipAsmb;
    public double HullMax;
    /// <summary>The computed cloud (Vapor.Field): extinction (1/m) on FieldNX x FieldNR cells (column after column) over
    /// x0..x1 m downstream of the tip and 0..FieldR m from the axis, the hull radius per column, and its peak.</summary>
    public float[] Grid = Array.Empty<float>(), GridHull = Array.Empty<float>();
    public double X0, X1, FieldR, MaxSigma, FieldAt = double.NegativeInfinity, FieldMach = double.NaN, Humidity;
    public string Status = "";
    public readonly VehicleShape Shape = new();
    public float Seed = (float)new Random().NextDouble() * 100f;
}

/// <summary>
/// Transonic vapour cones / shock collars ("Prandtl-Glauert" clouds): around Mach 1 the air expanding round a vehicle's
/// shoulders (nose to body, fairing, hot-staging ring, fins) cools below its dew point and condenses into a white
/// collar trailing from each shoulder. Seen on rockets near max-Q between ~5 and 15 km, gone past Mach ~1.6 or higher up.
/// Works for any vehicle: the shoulders are found from the radius profile of its parts along its long axis. Visual only.
/// Drawn by FxRenderer (a cone per collar made in the vertex shader, alpha-blended white lit by the sun).
/// </summary>
internal static class Vapor
{
    private static readonly Dictionary<Vehicle, VaporVehicle> Vehicles = new();
    private static readonly List<VaporVehicle> Active = new();
    private static VaporVehicle[] _render = Array.Empty<VaporVehicle>();
    private static double _logAt = double.NegativeInfinity;
    public static VaporVehicle[] Render => _render;

    /// <summary>Speed of sound (m/s) at a height, from the standard atmosphere's temperature.</summary>
    public static double SpeedOfSound(double heightM)
    {
        double h = heightM / 1000;
        double t = h < 11 ? 288.15 - 6.5 * h : h < 20 ? 216.65 : h < 32 ? 216.65 + (h - 20) : h < 47 ? 228.65 + 2.8 * (h - 32) : 270.65;
        return 20.05 * Math.Sqrt(t);
    }

    /// <summary>A world with a sea has damp air.</summary>
    private static bool Damp(Celestial c) { try { return c.GetOceanReference() != null; } catch { return true; } }

    private static double Smooth(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    public static void Update()
    {
        var s = Settings.Current;
        Active.Clear();
        double now;
        try { now = Universe.GetElapsedSeconds(); } catch { return; }
        if (s.VaporEnabled)
        {
            try
            {
                var system = Universe.CurrentSystem;
                if (system != null)
                    foreach (Vehicle v in system.All.OfType<Vehicle>())
                    {
                        if (v is KittenEva || v.Parts == null) continue;
                        if (!Vehicles.TryGetValue(v, out var vv)) { vv = new VaporVehicle { Vehicle = v }; Vehicles[v] = vv; }
                        if (Build(vv, now)) Active.Add(vv);
                    }
            }
            catch (Exception ex) { Log.Error("vapour update", ex); }
        }
        if (Vehicles.Count > Active.Count + 64) Vehicles.Clear();
        _render = Active.ToArray();
        if (now - _logAt > 5 || now < _logAt)
        {
            _logAt = now;
            foreach (var vv in Active) Log.Info($"VAPOR '{vv.Vehicle.Id}' {vv.Status}");
        }
    }

    private static bool Build(VaporVehicle vv, double now)
    {
        var s = Settings.Current;
        Vehicle v = vv.Vehicle;
        if (v.Parent is not Celestial parent) return false;
        double3 vAirCci = v.GetSurfaceVelocityCci();
        double speed = vAirCci.Length();
        double rho = 0;
        try { rho = v.PhysicsEnvironment.AtmosphericDensity; } catch { }
        double height = v.GetPositionCce().Length() - parent.MeanRadius;
        double mach = speed / SpeedOfSound(Math.Max(height, 0));
        double q = 0.5 * rho * speed * speed;
        bool forced = s.VaporForceMach > 0;
        if (forced) { mach = s.VaporForceMach; q = 20000; height = 9000; }
        // no hand-made timing or shape any more: the cloud is computed from the flow over the hull (Field). Outside this
        // range of Mach and height there is no condensation worth the computation.
        vv.Mach = mach;
        vv.Airspeed = forced ? 300 : speed;
        vv.Height = height;
        vv.Q = q;
        // no air, no cloud: the Mach number above is against Earth's speed of sound at that height, so on an airless body
        // (the HLS braking on the Moon, 10-29 video) it crossed "Mach 1" near the ground and drew collars in vacuum
        // nor without water: the collar is the air's own damp, and Mars has next to none (user 01-01-2027: "los vapor cone estan en Marte xd")
        if (!forced && !Damp(parent)) { vv.Intensity = 0; vv.MaxSigma = 0; vv.Status = "no water in this air: no collars"; return false; }
        if (!forced && rho < 0.005) { vv.Intensity = 0; vv.MaxSigma = 0; vv.Status = $"no air ({rho:0.####} kg/m3): no collars"; return false; }
        if (mach < 0.6 || mach > 1.8 || height > 20000) { vv.Intensity = 0; vv.MaxSigma = 0; return false; }

        doubleQuat body2Cce = v.Body2Cce;
        // the shoulders, rebuilt when the vehicle changes (staging) and every few seconds (animated parts)
        if (vv.ProfileParts != v.Parts.Count || now - vv.ProfileAt > 5 || now < vv.ProfileAt) Profile(vv);
        if (vv.Collars.Count == 0) { vv.Status = "no shoulders found"; return false; }

        double3 flowAsmb;
        if (forced || speed < 1) flowAsmb = vv.AxisAsmb;
        else flowAsmb = vAirCci.Transform(parent.GetCci2Cce()).Transform(body2Cce.Inverse());
        double fl = flowAsmb.Length();
        if (fl < 1e-6) return false;
        double3 u = flowAsmb / fl;
        // collars wrap the body only when the air flows along it (a belly-flopping ship makes none)
        double along = double3.Dot(u, vv.AxisAsmb);
        if (Math.Abs(along) < 0.75) { vv.Status = $"flow across the body (cos {along:0.00}): no collars"; return false; }
        // the profile walks from the end facing the flow: re-order if the vehicle flies the other way round
        if (along < 0) { vv.AxisAsmb = -vv.AxisAsmb; Profile(vv); }
        vv.FlowCce = u.Transform(body2Cce);
        if (now - vv.FieldAt > 0.1 || now < vv.FieldAt || !(Math.Abs(mach - vv.FieldMach) < 0.003)) Field(vv, mach, Math.Max(height, 0), s.VaporHumidity);
        vv.Intensity = Math.Clamp(vv.MaxSigma / 0.02, 0, 1);
        if (vv.MaxSigma < 1e-3) { vv.Status = FormattableString.Invariant($"Mach {mach:0.00}, {height / 1000:0.0} km, RH {vv.Humidity * 100:0}%: the air round the hull stays above its dew point"); return false; }
        vv.Status = FormattableString.Invariant($"Mach {mach:0.00}, {height / 1000:0.0} km, RH {vv.Humidity * 100:0}%, cloud {vv.X0:0}..{vv.X1:0} m from the tip, out to {vv.FieldR:0} m, peak {vv.MaxSigma:0.000}/m (visibility {1 / vv.MaxSigma:0} m), {vv.Collars.Count} collar(s): ")
                    + string.Join(" ", vv.Collars.Select(c => FormattableString.Invariant($"[r {c.Radius:0.0} m, upstream of CoM {double3.Dot(c.StationAsmb - v.CenterOfMassAsmb, u):+0.0;-0.0} m, {c.Strength:0.00}, blunt {c.Blunt:0.00}]")))
                    + FormattableString.Invariant($" | flow.axis {along:+0.00;-0.00}, axis ({vv.AxisAsmb.X:0.0},{vv.AxisAsmb.Y:0.0},{vv.AxisAsmb.Z:0.0}), flow ({u.X:0.00},{u.Y:0.00},{u.Z:0.00}), length {vv.Length:0}");
        return true;
    }

    /// <summary>
    /// Radius profile of the HULL along the vehicle's long axis, from points over its real surface (the meshes, the same
    /// samples as the plasma), walked from the end facing the flow (the nose). In each 0.5 m slice the radius is a high
    /// percentile of the surface points' distances from the axis: the hull, not the flaps or fins (a part-box profile
    /// took the flaps for the hull - 7.4 m instead of 4.5 - and the collars floated off the walls, user 10-15). A
    /// shoulder is where the radius has just grown by a good step and stops growing (the end of a nose cone, a ring).
    /// </summary>
    private static void Profile(VaporVehicle vv)
    {
        var s = Settings.Current;
        Vehicle v = vv.Vehicle;
        vv.ProfileParts = v.Parts.Count;
        vv.ProfileAt = Universe.GetElapsedSeconds();
        vv.Collars.Clear();
        if (vv.Shape.PartCount != v.Parts.Count) vv.Shape.Build(v, 16000);
        if (vv.Shape.Samples.Count < 32) return;
        var pts = new List<double3>(vv.Shape.Samples.Count);
        var mats = new Dictionary<Part, float4x4>();
        double3 bbMin = new(double.MaxValue), bbMax = new(double.MinValue);
        foreach (var smp in vv.Shape.Samples)
        {
            if (!mats.TryGetValue(smp.Owner, out var m)) { m = float4x4.Pack(smp.Owner.MatrixAsmb2VehicleAsmb); mats[smp.Owner] = m; }
            float3 pf = smp.Local.Transform(m);
            double3 pp = new(pf.X, pf.Y, pf.Z);
            pts.Add(pp);
            bbMin = double3.Min(bbMin, pp);
            bbMax = double3.Max(bbMax, pp);
        }
        double3 ext = bbMax - bbMin;
        if (vv.AxisAsmb.LengthSquared() < 0.5)
            vv.AxisAsmb = ext.X >= ext.Y && ext.X >= ext.Z ? new double3(1, 0, 0) : ext.Y >= ext.Z ? new double3(0, 1, 0) : new double3(0, 0, 1);
        double3 ax = vv.AxisAsmb;
        // the axis line: through the middle of the points across it (median of the two other coordinates)
        double3 p1 = Math.Abs(ax.X) > 0.5 ? new double3(0, 1, 0) : new double3(1, 0, 0);
        double3 p2 = double3.Cross(ax, p1);
        p1 = double3.Cross(p2, ax);
        var c1 = pts.Select(q => double3.Dot(q, p1)).OrderBy(x => x).ToList();
        var c2 = pts.Select(q => double3.Dot(q, p2)).OrderBy(x => x).ToList();
        double3 centre = p1 * c1[c1.Count / 2] + p2 * c2[c2.Count / 2];
        double aMax = pts.Max(q => double3.Dot(q, ax)), aMin = pts.Min(q => double3.Dot(q, ax));
        vv.Length = aMax - aMin;
        if (!(vv.Length > 1)) return;
        const double Bin = 0.5;
        int n = (int)Math.Ceiling(vv.Length / Bin) + 1;
        // per slice, the outermost point in each of 16 sectors round the axis: the skin, not the parts inside (a payload
        // dispenser, satellites, header tanks: a percentile of all the points gave the ship 1.9 m instead of 4.5 and
        // missed its nose, user 10-24); the hull radius is the median over the sectors (flaps and fins fill only a few).
        // Their ring also re-centres the axis (the median of all points leant towards the chines and flaps).
        const int Sectors = 16;
        var outer = new double[n * Sectors];
        var outerAt = new double3[n * Sectors];
        var r0 = new double[n];
        var rWide = new double[n];
        for (int pass = 0; pass < 3; pass++)
        {
            Array.Clear(outer);
            foreach (var q in pts)
            {
                double3 d = q - centre;
                double a = double3.Dot(d, ax);
                double3 radial = d - ax * a;
                double r = radial.Length();
                int i = Math.Clamp((int)((aMax - a) / Bin), 0, n - 1);
                double ang = Math.Atan2(double3.Dot(radial, p2), double3.Dot(radial, p1));
                int sec = Math.Clamp((int)((ang + Math.PI) / (2 * Math.PI) * Sectors), 0, Sectors - 1);
                if (r > outer[i * Sectors + sec]) { outer[i * Sectors + sec] = r; outerAt[i * Sectors + sec] = radial; }
            }
            double3 shift = default;
            int ringPts = 0;
            var filled = new List<double>(Sectors);
            for (int i = 0; i < n; i++)
            {
                filled.Clear();
                for (int k = 0; k < Sectors; k++) if (outer[i * Sectors + k] > 0) filled.Add(outer[i * Sectors + k]);
                if (filled.Count < Sectors / 2) { r0[i] = i > 0 ? r0[i - 1] : 0; continue; }
                filled.Sort();
                // the low quartile: the skin is all round, appendages only on some sectors (4 grid fins fill half of
                // them: the median took them for the hull, 6.5 m instead of 4.4, and made a false cloud ring, user 10-24)
                r0[i] = filled[filled.Count / 4];
                rWide[i] = filled[filled.Count - 1];
                // the skin all round (not a flap): its points average to the true axis
                if (filled.Count < Sectors - 2) continue;
                for (int k = 0; k < Sectors; k++)
                {
                    double r = outer[i * Sectors + k];
                    if (r > 0 && Math.Abs(r - r0[i]) < 0.12 * r0[i]) { shift += outerAt[i * Sectors + k]; ringPts++; }
                }
            }
            if (ringPts < 32) break;
            shift /= ringPts;
            centre += shift;
            if (shift.Length() < 0.02) break;
        }
        // a light smoothing (3 slices) against sampling noise
        var rs = new double[n];
        for (int i = 0; i < n; i++) rs[i] = (r0[Math.Max(i - 1, 0)] + r0[i] + r0[Math.Min(i + 1, n - 1)]) / 3;
        var found = new List<(int i, double jump, double r)>();
        int look = (int)(4 / Bin);
        for (int i = 1; i < n - 1; i++)
        {
            double before = double.MaxValue;
            for (int j = Math.Max(0, i - look); j < i; j++) before = Math.Min(before, rs[j]);
            if (i - look < 0) before = 0;   // the nose itself grows from nothing
            double jump = rs[i] - before;
            bool stops = rs[i + 1] <= rs[i] + 0.04;
            if (stops && jump > Math.Max(0.3, 0.08 * rs[i])) found.Add((i, jump, rs[i]));
        }
        found.Sort((x, y) => y.jump.CompareTo(x.jump));
        var kept = new List<(int i, double jump, double r)>();
        foreach (var f in found)
        {
            if (kept.Any(k => Math.Abs(k.i - f.i) * Bin < 4)) continue;
            kept.Add(f);
            if (kept.Count >= Math.Clamp(s.VaporMaxCollars, 1, 6)) break;
        }
        // the collar nearest the end facing the flow first: it is the strong one (the shader weights it so)
        kept.Sort((x, y) => x.i.CompareTo(y.i));
        double rMax = rs.Max();
        vv.Hull = rs;
        vv.HullMax = rMax;
        vv.TipAsmb = centre + ax * aMax;
        vv.FieldAt = double.NegativeInfinity;
        vv.Envelope = new double[n];
        for (int i = 0; i < n; i++) vv.Envelope[i] = Math.Max(i > 0 ? vv.Envelope[i - 1] : 0, Math.Max(rWide[i], rs[i]));
        foreach (var k in kept)
        {
            double a = aMax - k.i * Bin;
            // how quickly the end facing the flow reaches its full radius: within half a radius = a blunt base
            int first = 0;
            while (first < n && rs[first] < 0.15 * k.r) first++;
            double grow = (k.i - first) * Bin;
            double blunt = Math.Clamp(1.0 - (grow - 0.5 * k.r) / (2.0 * k.r), 0, 1);
            // a blunt end (a booster's base): the cone starts at the very end (user 10-15: "el cono sale de más abajo")
            if (blunt > 0.5 && vv.Collars.Count == 0) a = aMax - first * Bin;
            if (vv.Collars.Count == 0)
                Log.Info(FormattableString.Invariant($"VAPORSHAPE: first collar {aMax - a:0.0} m from the end (bin {k.i}, first {first}, r {k.r:0.00}, blunt {blunt:0.00}); radius every 0.5 m from the end: {string.Join(" ", rs.Take(80).Select(x => x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}"));
            // the cone's radius at a blunt end: the hull's full radius over the first few metres (the engine skirt is
            // narrower, 4.0 vs 4.5 m on the booster: the cone's hull cover was too thin and the fog sat on the steel
            // above the skirt, user 10-15 "algo raro en la base")
            double rad = k.r;
            if (blunt > 0.5 && vv.Collars.Count == 0)
                for (int j = first; j < Math.Min(n, first + (int)(6 / Bin)); j++) rad = Math.Max(rad, rs[j]);
            vv.Collars.Add(new VaporCollar
            {
                StationAsmb = centre + ax * a,
                Radius = rad,
                Strength = Math.Clamp(k.jump / Math.Max(rMax, 0.1) * 1.5, 0.25, 1),
                Blunt = blunt,
                NoseLen = blunt <= 0.5 && vv.Collars.Count == 0 ? Math.Max(grow, 0) : 0,
                FromTip = aMax - a,
            });
        }
    }

    // ---- the physics of the cloud
    private const double Gamma = 1.4, Rv = 461.5;

    /// <summary>Standard atmosphere: temperature (K) and pressure (Pa).</summary>
    private static (double T, double p) Atmosphere(double h)
    {
        double hk = h / 1000;
        if (hk < 11) { double t = 288.15 - 6.5 * hk; return (t, 101325 * Math.Pow(t / 288.15, 5.2559)); }
        return (216.65, 22632 * Math.Exp(-(h - 11000) / 6341.6));
    }

    /// <summary>Typical relative humidity of the air (a humid coastal launch site, drying with height).</summary>
    public static double RelativeHumidity(double h) => Math.Max(0.05, 0.75 - 0.045 * h / 1000);

    /// <summary>Saturation vapour pressure over water (Pa), Magnus formula.</summary>
    private static double Saturation(double t) { double c = t - 273.15; return 611.2 * Math.Exp(17.67 * c / (c + 243.5)); }

    public const int FieldNX = 64, FieldNR = 24;

    /// <summary>
    /// The condensation cloud round the vehicle, computed - not drawn by hand (user 10-24: "realista, no formas puestas de
    /// manera random"). The flow: linearised potential flow over the real hull (slender-body theory: a line of sources
    /// along the axis whose strengths are the growth of the hull's cross-section, area never decreasing from the tip - a
    /// semi-infinite body, no sink at the far end) with the Prandtl-Glauert stretch sqrt|1 - M^2| (kept above 0.3 near
    /// Mach 1, where linear theory blows up): the pressure coefficient Cp = -2u - v^2 at every point round the body. The
    /// air: isentropic, p/p_inf = 1 + 0.7 M^2 Cp and T/T_inf = (p/p_inf)^(2/7), from the standard atmosphere at the
    /// vehicle's height with a typical humidity. Where the vapour's partial pressure (it scales with p) exceeds the
    /// saturation pressure at the cooled temperature, the excess condenses: liquid water e_excess / (Rv T), seen as
    /// droplets of ~1 um, extinction 3 LWC / (2 rho_w r). Where the flow compresses again the air warms and the cloud
    /// ends by itself; at the tip (stagnation) there is none. A coarse pass finds where the cloud is, a finer grid covers it.
    /// </summary>
    private static void Field(VaporVehicle vv, double mach, double h, double humidityScale)
    {
        vv.FieldAt = Universe.GetElapsedSeconds();
        vv.FieldMach = mach;
        vv.MaxSigma = 0;
        var hull = vv.Hull;
        int n = hull.Length;
        if (n < 4) return;
        const double Bin = 0.5;
        var xs = new List<double>();
        var dA = new List<double>();
        double aPrev = 0;
        for (int i = 0; i < n; i++)
        {
            double a = Math.PI * hull[i] * hull[i];
            if (a > aPrev + 1e-4) { xs.Add((i + 0.5) * Bin); dA.Add(a - aPrev); aPrev = a; }
        }
        if (xs.Count == 0) return;
        double beta2 = Math.Max(Math.Abs(1 - mach * mach), 0.09);
        var (t0, p0) = Atmosphere(h);
        vv.Humidity = Math.Clamp(RelativeHumidity(h) * humidityScale, 0, 1);
        double e0 = vv.Humidity * Saturation(t0);
        double m2 = mach * mach;
        double HullAt(double x) { int k = (int)Math.Floor(x / Bin); return k < 0 ? 0 : hull[Math.Min(k, n - 1)]; }
        double Sigma(double x, double r)
        {
            if (r < HullAt(x)) return 0;
            double u = 0, v = 0, br2 = beta2 * r * r + 0.25;
            for (int j = 0; j < xs.Count; j++)
            {
                double dx = x - xs[j];
                double d2 = dx * dx + br2;
                double inv = dA[j] / (d2 * Math.Sqrt(d2));
                u += dx * inv;
                v += inv;
            }
            u /= 4 * Math.PI;
            v *= beta2 * r / (4 * Math.PI);
            double cp = -2 * u - v * v;
            double pr = Math.Clamp(1 + 0.5 * Gamma * m2 * cp, 0.3, 3);
            double t = t0 * Math.Pow(pr, (Gamma - 1) / Gamma);
            double excess = e0 * pr - Saturation(t);
            if (excess <= 0) return 0;
            double lwc = excess / (Rv * t);
            return 3 * lwc / (2 * 1000 * 1e-6);
        }
        // coarse: where is there any cloud?
        double len = Math.Min(n * Bin, 400);
        double rg0 = vv.HullMax * 8 + 5;
        const int CX = 48, CR = 16;
        double xa = double.MaxValue, xb = double.MinValue, rb = 0;
        for (int i = 0; i < CX; i++)
        {
            double x = -5 + (len + 10) * (i + 0.5) / CX;
            for (int j = 0; j < CR; j++)
            {
                double r = rg0 * (j + 0.5) / CR;
                if (Sigma(x, r) > 2e-4) { xa = Math.Min(xa, x); xb = Math.Max(xb, x); rb = Math.Max(rb, r); }
            }
        }
        if (xa > xb) { vv.Grid = Array.Empty<float>(); return; }
        double cx = (len + 10) / CX, cr = rg0 / CR;
        vv.X0 = xa - 2 * cx;
        vv.X1 = xb + 2 * cx;
        vv.FieldR = Math.Max(rb + 2 * cr, vv.HullMax + 2);
        if (vv.Grid.Length != FieldNX * FieldNR) vv.Grid = new float[FieldNX * FieldNR];
        if (vv.GridHull.Length != FieldNX) vv.GridHull = new float[FieldNX];
        double peak = 0;
        for (int i = 0; i < FieldNX; i++)
        {
            double x = vv.X0 + (vv.X1 - vv.X0) * i / (FieldNX - 1);
            vv.GridHull[i] = (float)HullAt(x);
            for (int j = 0; j < FieldNR; j++)
            {
                double sg = Sigma(x, vv.FieldR * j / (FieldNR - 1));
                vv.Grid[i * FieldNR + j] = (float)sg;
                peak = Math.Max(peak, sg);
            }
        }
        vv.MaxSigma = peak;
    }

    public static void Clear()
    {
        Vehicles.Clear();
        Active.Clear();
        _render = Array.Empty<VaporVehicle>();
    }
}

/// <summary>Development test: with a file "vaportest" next to the DLL, a screenshot every 3 s while collars are drawn
/// (at most 10), each logged with the vehicle's state.</summary>
internal static class VaporTest
{
    private static bool _checked, _on;
    private static int _shots;
    private static double _lastShot = double.NegativeInfinity, _winStart = double.NaN;
    private static int _frames;

    public static void Update()
    {
        if (!_checked)
        {
            _checked = true;
            _on = System.IO.File.Exists(System.IO.Path.Combine(Log.Folder, "vaportest"));
            if (_on) Log.Info("VAPORTEST: armed");
        }
        if (!_on || _shots >= 10 || FxRenderer.LastCollars == 0 || Vapor.Render.Length == 0) return;
        double now = Environment.TickCount64 / 1000.0;
        // fps over the last second before each screenshot only (the screenshot itself costs a lot)
        if (now - _lastShot >= 1 && double.IsNaN(_winStart)) { _winStart = now; _frames = 0; }
        if (!double.IsNaN(_winStart)) _frames++;
        if (now - _lastShot < 2) return;
        double fps = !double.IsNaN(_winStart) && now > _winStart ? _frames / (now - _winStart) : double.NaN;
        _winStart = double.NaN;
        _lastShot = now;
        _shots++;
        try
        {
            // from below and to the side, looking up: the sky behind (from above the vapour sat on the white cloud deck
            // and could not be seen, 10-15)
            if (_shots == 1) HarmonyLib.AccessTools.Method(typeof(Program), "SetOrbitCamera")?.Invoke(null, new object[] { 0.7, 0.45, 1.3 });
            // and from above from the 5th: the nose and the flaps in front of the fog (user 10-24 screenshot)
            if (_shots == 5) HarmonyLib.AccessTools.Method(typeof(Program), "SetOrbitCamera")?.Invoke(null, new object[] { 0.7, -0.35, 1.0 });
            HarmonyLib.AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" });
            Log.Info($"VAPORTEST: screenshot {_shots}: {fps:0.0} fps (before the shot), {FxRenderer.LastCollars} collar(s); {Vapor.Render[0].Status}");
        }
        catch (Exception ex) { Log.Info($"VAPORTEST: screenshot failed {ex.Message}"); }
    }
}
