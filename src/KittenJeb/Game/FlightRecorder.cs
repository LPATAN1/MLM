using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Flight recorder ("black box") of the controlled vehicle: everything needed to replay a flight offline and fit
/// the simulator to what KSA really does - full state (position, velocity, attitude quaternion, body rates),
/// the measured non-gravitational acceleration, air data (density, dynamic pressure, angle of attack, sideslip,
/// bank), engines and flaps, and what KittenJeb commanded and predicted (phase, command, target, predicted miss).
///
/// Records while KittenJeb flies (any autopilot) or while the vehicle is in the atmosphere below 150 km; 10 Hz,
/// 25 Hz in the last 5 km of a landing. One CSV per flight in mods/KittenJeb/logs/flight_*.csv, with a JSON
/// sidecar describing the vehicle (parts, masses, flap layout, heat-shield side). tools/flight_analysis.py reads it.
/// </summary>
internal static class FlightRecorder
{
    private sealed class Session
    {
        public Vehicle Vehicle = null!;
        public StreamWriter Writer = null!;
        public string Path = "";
        public double LastRow = double.NegativeInfinity;
        public double LastSeen;
        public Vec3 LastV = new(double.NaN, double.NaN, double.NaN);
        public double LastVT = double.NaN;
        public int Rows;
        public int FlapCount = -1;
    }

    private static Session? _s;
    private static readonly string[] Cols =
    {
        "t", "driver", "phase", "alt", "radar", "mass", "prop",
        "rx", "ry", "rz", "vx", "vy", "vz", "vrx", "vry", "vrz",
        "qw", "qx", "qy", "qz", "wx", "wy", "wz",
        "rho", "q", "airspeed", "aoa", "sideslip", "bank",
        "ax", "ay", "az", "abx", "aby", "abz",
        "nosex", "nosey", "nosez", "bellyx", "bellyy", "bellyz",
        "throttle", "engine_on", "max_thrust",
        "cmd_dirx", "cmd_diry", "cmd_dirz", "cmd_bellyx", "cmd_bellyy", "cmd_bellyz", "cmd_throttle", "cmd_engine",
        "cmd_aerox", "cmd_aeroy", "cmd_aeroz",
        "sitex", "sitey", "sitez", "miss", "miss_along", "miss_cross", "impact_t", "belly_aoa_cmd", "glide_reach", "aero_auth",
        "stop_height", "com_x", "com_y", "com_z", "box_x", "box_y", "box_z",
    };

    public static void Update(Vehicle v)
    {
        if (!Config.Current.FlightRecorder) return;
        try
        {
            double t = KsaBridge.Now;
            var planet = KsaBridge.Planet(v.Orbit.Parent);
            Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
            Vec3 vel = KsaBridge.V(v.Orbit.StateVectors.VelocityCci);
            double alt = r.Length - planet.Radius;
            Autopilots.TryGet(v, out var ap);
            var driver = ap?.DriverKind ?? DriverKind.None;
            bool flying = driver != DriverKind.None;
            bool inAir = planet.HasAtmosphere && alt < System.Math.Max(planet.AtmosphereHeight, 150_000) && !KsaBridge.OnGround(v);
            if (!flying && !inAir)
            {
                Close(t);
                return;
            }
            // one file per flight: time warp makes big gaps, only another vehicle or time going backwards (a load)
            // starts a new one (the warp split the pilot's entry into a dozen 1-row files)
            if (_s == null || _s.Vehicle != v || t < _s.LastSeen - 1) Open(v, t);
            var s = _s!;
            s.LastSeen = t;
            bool landingLow = ap?.DriverKind == DriverKind.Landing && alt < 5000;
            double interval = landingLow ? 0.04 : 0.1;
            if (t - s.LastRow < interval) return;

            // raw non-gravitational acceleration over the row interval (model free)
            Vec3 aNg = new(double.NaN, double.NaN, double.NaN);
            if (double.IsFinite(s.LastVT) && t > s.LastVT + 1e-3 && t - s.LastVT < 1.0)
                aNg = (vel - s.LastV) / (t - s.LastVT) - planet.Gravity(r);
            s.LastV = vel;
            s.LastVT = t;
            s.LastRow = t;

            doubleQuat b2c = v.GetBody2Cci();
            Mat3 R = new(KsaBridge.V(double3.UnitX.Transform(b2c)), KsaBridge.V(double3.UnitY.Transform(b2c)), KsaBridge.V(double3.UnitZ.Transform(b2c)));
            Vec3 aBody = aNg.IsFinite ? R.TransposeTimes(aNg) : aNg;
            Vec3 vRel = KsaBridge.V(v.GetSurfaceVelocityCci());
            double rho = v.PhysicsEnvironment.AtmosphericDensity;
            double speed = vRel.Length;
            double q = 0.5 * rho * speed * speed;
            Vec3 nose = KsaBridge.ThrustAxis(v);
            Vec3 belly = StarshipControl.TryBelly(v, out Vec3 bb) ? R * bb : new Vec3(double.NaN, double.NaN, double.NaN);
            double aoa = double.NaN, beta = double.NaN, bank = double.NaN;
            if (speed > 1)
            {
                Vec3 u = vRel / speed;
                aoa = Vec3.Angle(nose, u) * MathUtil.Rad2Deg;
                if (belly.IsFinite)
                {
                    // sideslip: flow out of the nose-belly plane; bank: belly tilt about the flow, from the vertical plane
                    Vec3 side = Vec3.Cross(belly, nose).Normalized();
                    beta = System.Math.Asin(System.Math.Clamp(Vec3.Dot(u, side), -1, 1)) * MathUtil.Rad2Deg;
                    Vec3 up = r.Normalized();
                    Vec3 lift0 = up.RejectFrom(u).Normalized();                 // "up" across the flow
                    Vec3 bellyAcross = (-belly).RejectFrom(u);
                    if (bellyAcross.LengthSquared > 1e-6 && lift0.LengthSquared > 0.5)
                        bank = Vec3.Angle(bellyAcross.Normalized(), lift0) * MathUtil.Rad2Deg * System.Math.Sign(Vec3.Dot(Vec3.Cross(lift0, bellyAcross), u));
                }
            }

            var mem = KsaBridge.MemoryOf(v);
            var st = ap?.LastState ?? default;
            var land = ap?.Landing;
            var g = land?.Guidance;
            var d = g?.Diag ?? default;
            GuidanceCommand cmd = land != null && driver == DriverKind.Landing ? land.LastCommand : default;
            Vec3 site = land != null ? land.LastSite : Vec3.Zero;
            double3 com = v.CenterOfMassAsmb;
            float3 box = v.BoundingBoxHalfExtentsAsmb;

            var flaps = Flaps.Get(v);
            int nf = flaps?.Units.Length ?? 0;
            if (s.FlapCount < 0)
            {
                s.FlapCount = nf;
                var head = new StringBuilder(string.Join(",", Cols));
                for (int i = 0; i < nf; i++) head.Append(",flap").Append(i).Append("_cmd");
                s.Writer.WriteLine(head.ToString());
                WriteSidecar(v, s, flaps);
            }

            var sb = new StringBuilder(640);
            void N(double x) { sb.Append(','); if (double.IsFinite(x)) sb.Append(x.ToString("R", CultureInfo.InvariantCulture)); }
            void V3(Vec3 x) { N(x.X); N(x.Y); N(x.Z); }
            sb.Append(t.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(',').Append(driver);
            sb.Append(',').Append(g?.Phase.ToString() ?? "");
            N(alt); N(v.GetRadarAltitude()); N(v.TotalMass); N(v.PropellantMass);
            V3(r); V3(vel); V3(vRel);
            N(b2c.W); N(b2c.X); N(b2c.Y); N(b2c.Z);
            V3(KsaBridge.V(v.BodyRates));
            N(rho); N(q); N(speed); N(aoa); N(beta); N(bank);
            V3(aNg); V3(aBody);
            V3(nose); V3(belly);
            N(mem.CommandedThrottle); N(KsaBridge.EngineThrusting(v) ? 1 : 0); N(st.MaxThrust);
            V3(cmd.Direction); V3(cmd.Belly); N(cmd.Throttle); N(cmd.EngineOn ? 1 : 0);
            V3(cmd.AeroAccel);
            V3(site); N(d.Miss); N(d.MissAlongTrack); N(d.MissCrossTrack); N(d.HasImpact ? d.ImpactTime : double.NaN);
            N(d.BellyAoA); N(d.GlideReach); N(g?.AeroAuthority ?? double.NaN); N(d.PredictedStopHeight);
            N(com.X); N(com.Y); N(com.Z); N(box.X); N(box.Y); N(box.Z);
            for (int i = 0; i < s.FlapCount; i++) N(flaps != null && i < flaps.Units.Length ? flaps.Units[i].Command : double.NaN);
            s.Writer.WriteLine(sb.ToString());
            if (++s.Rows % 50 == 0)
            {
                // timed: a hitch every ~1 s in re-entry (10-06), and this flush runs about that often
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                s.Writer.Flush();
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (ms > 8) Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SLOWFLUSH flight CSV write took {ms:0.0} ms (row {s.Rows})"));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"flight recorder: {ex.Message}");
        }
    }

    private static void Open(Vehicle v, double t)
    {
        Close(t);
        try
        {
            string safe = string.Concat(v.Id.Split(Path.GetInvalidFileNameChars()));
            string path = Path.Combine(Log.Folder, $"flight_{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            _s = new Session { Vehicle = v, Path = path, Writer = new StreamWriter(path, false, new UTF8Encoding(false)), LastSeen = t };
            Log.Info($"flight recorder: recording '{v.Id}' to {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"flight recorder disabled: {ex.Message}");
            _s = null;
        }
    }

    public static void Close(double t = double.NaN)
    {
        if (_s == null) return;
        try
        {
            _s.Writer.Flush();
            _s.Writer.Dispose();
            Log.Info($"flight recorder: '{_s.Vehicle.Id}' saved, {_s.Rows} rows, {_s.Path}");
        }
        catch { }
        _s = null;
    }

    /// <summary>Vehicle description for the analysis: parts, masses, flap layout (body frame), heat shield.</summary>
    private static void WriteSidecar(Vehicle v, Session s, Flaps.State? flaps)
    {
        try
        {
            var parts = new List<object>();
            foreach (Part p in v.Parts.Parts)
            {
                double3 pos = p.PositionVehicleAsmb;
                parts.Add(new { id = p.Template.Id, pos = new[] { pos.X, pos.Y, pos.Z } });
            }
            var flapList = new List<object>();
            if (flaps != null)
                foreach (var u in flaps.Units)
                {
                    double3 hp = u.Part.PositionVehicleAsmb;
                    doubleQuat pr = u.Part.Asmb2VehicleAsmb;
                    flapList.Add(new
                    {
                        part = u.Part.Template.Id,
                        pos = new[] { hp.X, hp.Y, hp.Z },
                        rot = new[] { pr.W, pr.X, pr.Y, pr.Z },
                        area = u.Def.Area, lo = u.Def.Lo, hi = u.Def.Hi,
                        samples = u.Def.Samples,
                    });
                }
            double3 com = v.CenterOfMassAsmb;
            Vec3 belly = StarshipControl.TryBelly(v, out Vec3 bb) ? bb : Vec3.Zero;
            var doc = new
            {
                vehicle = v.Id,
                mass = v.TotalMass,
                propellant = v.PropellantMass,
                com = new[] { com.X, com.Y, com.Z },
                bellyBody = new[] { belly.X, belly.Y, belly.Z },
                parts,
                flaps = flapList,
                note = "positions in the vehicle assembly frame (= body frame), metres; flap samples: [deg, centre xyz, normal xyz] in the flap part frame",
            };
            File.WriteAllText(Path.ChangeExtension(s.Path, ".json"), JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Debug($"flight recorder sidecar: {ex.Message}");
        }
    }
}
