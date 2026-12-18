using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// EXPERIMENTAL the old part format-style part aerodynamics for KSA (off by default: Config.Aero.Enabled).
///
/// KSA models one drag force per vehicle, at the centre of mass, from its bounding box: no lift, no
/// aerodynamic stability (a rocket without fins does not flip, fins do nothing). the old part format computes aero per PART:
/// drag cubes (six faces, occluded by the parts attached to them), body lift, lifting surfaces and a transonic
/// drag rise, each applied at the part - so the vehicle has a centre of pressure, fins stabilise, wings lift.
///
/// This does the same with KSA's physics (real atmosphere, real-scale planet):
///  * every part gets a "drag cube": the box of its meshes in its own frame; faces touching another part are
///    occluded (area covered by that part removed), like the old part format;
///  * windward faces feel Newtonian pressure q*C*A*cos^2 along their inward normal (drag + lift of inclined
///    bodies), thin parts (fins, wings, panels) use a plate normal-force model (lift ~ sin alpha, stall);
///  * skin friction on the exposed area; transonic drag rise with Mach;
///  * forces at each face's centre -> torques -> centre of pressure;
///  * KSA's own atmospheric drag force is removed while this is on (its rotation damping is kept).
/// Forces go into KSA's force sum (PhysicsStates.ComputeDerivatives), like the grid fins.
/// </summary>
internal static class AeroCubes
{
    internal struct Face
    {
        public double3 CenterBody;   // relative to the vehicle CoM (body/asmb axes)
        public double3 Normal;       // outward, body axes
        public double Area;          // exposed area (m^2)
        public double C;             // pressure coefficient
        public bool Plate;           // thin lifting part: plate normal-force model
        public double PlateCNa;      // normal-force slope (1/rad) for plates
    }

    internal sealed class Snapshot
    {
        public Face[] Faces = Array.Empty<Face>();
        public double WettedArea;
    }

    internal sealed class State
    {
        public volatile Snapshot? Physics;
        public int PartCount = -1;
        public double LastBuild = double.NegativeInfinity;
        public int Parts, Occluded;
        /// <summary>Last drag and lift (N), for the UI.</summary>
        public volatile float LastDrag, LastLift;
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();

    private static Dictionary<string, double[]>? _fill;

    /// <summary>Per part template: fill of its six drag-cube faces (+X,-X,+Y,-Y,+Z,-Z), from mods/KittenJebParts/aero.json.</summary>
    private static Dictionary<string, double[]> Fill
    {
        get
        {
            if (_fill != null) return _fill;
            var map = new Dictionary<string, double[]>();
            try
            {
                string dll = System.IO.Path.GetDirectoryName(typeof(AeroCubes).Assembly.Location) ?? ".";
                string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dll) ?? ".", "KittenJebParts", "aero.json");
                if (System.IO.File.Exists(path))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
                    foreach (var e in doc.RootElement.EnumerateObject())
                    {
                        var a = new double[6];
                        int i = 0;
                        foreach (var x in e.Value.EnumerateArray()) if (i < 6) a[i++] = x.GetDouble();
                        if (i == 6) map[e.Name] = a;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"drag-cube aero: aero.json unreadable: {ex.Message}");
            }
            return _fill = map;
        }
    }

    public static State? Get(Vehicle v) => States.TryGetValue(v, out var s) ? s : null;

    public static bool Hooked { get; private set; }

    public static bool Active => Hooked && Config.Current.Aero.Enabled;

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? compute = AccessTools.Method(typeof(PhysicsStates), "ComputeDerivatives", new[]
            {
                typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
                typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
                typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree),   // KSA 6067 added the PartTree
            });
            if (compute == null || !GridFins.PhysicsHooked)
            {
                Log.Warn("drag-cube aero: physics hook not available in this KSA version");
                return;
            }
            harmony.Patch(compute, postfix: new HarmonyMethod(typeof(AeroCubes), nameof(ComputeDerivativesPostfix)));
            Hooked = true;
            Log.Info("drag-cube aero (experimental): hook ready, " + (Config.Current.Aero.Enabled ? "ENABLED" : "disabled in settings"));
        }
        catch (Exception ex)
        {
            Log.Error("drag-cube aero: hooking failed", ex);
        }
    }

    // --------------------------------------------------------------------------------------------
    // Main thread: drag cubes
    // --------------------------------------------------------------------------------------------

    private readonly struct Box
    {
        public readonly Part Part;
        public readonly double3 Min, Max;     // part frame
        public readonly doubleQuat Rot;       // part -> vehicle asmb
        public readonly double3 Pos;          // part origin in vehicle asmb
        public Box(Part p, double3 min, double3 max, doubleQuat rot, double3 pos) { Part = p; Min = min; Max = max; Rot = rot; Pos = pos; }
        public double3 ToVehicle(double3 local) => local.Transform(Rot) + Pos;
        public double3 ToLocal(double3 veh) => (veh - Pos).Transform(Rot.Inverse());
    }

    public static void Update(Vehicle vehicle)
    {
        if (!Active) return;
        var st = States.GetOrCreateValue(vehicle);
        double now = KsaBridge.Now;
        int count;
        try { count = vehicle.Parts.Count; }
        catch { return; }
        if (count == st.PartCount && now - st.LastBuild < 1.0 && now >= st.LastBuild) return;
        st.PartCount = count;
        st.LastBuild = now;
        try
        {
            st.Physics = Build(vehicle, st);
        }
        catch (Exception ex)
        {
            st.Physics = null;
            Log.Debug($"drag-cube aero: build failed: {ex.Message}");
        }
    }

    private static Snapshot Build(Vehicle vehicle, State st)
    {
        var boxes = new List<Box>();
        foreach (Part part in vehicle.Parts.Parts)
        {
            if (GridFins.IsFinTemplate(part.Template.Id)) continue;     // grid fins have their own aerodynamics
            doubleQuat rot = part.Asmb2VehicleAsmb;
            double3 pos = part.PositionVehicleAsmb;
            doubleQuat inv = rot.Inverse();
            var lo = new double3(double.MaxValue); var hi = new double3(double.MinValue);
            bool any = false;
            void Add(Part sp)
            {
                var views = sp.Modules.Get<MeshViewModule>();
                if (views.IsEmpty) return;
                double4x4 m = sp.MatrixAsmb2VehicleAsmb;
                for (int v = 0; v < views.Length; v++)
                {
                    MeshReference mesh = views[v].MeshView.Get();
                    if (mesh.HostPrimitives == null || mesh.HostPrimitives.Length == 0) continue;
                    double3 a = mesh.HostMesh.PositionMinimum, b = mesh.HostMesh.PositionMaximum;
                    for (int i = 0; i < 8; i++)
                    {
                        var c = new double3((i & 1) != 0 ? b.X : a.X, (i & 2) != 0 ? b.Y : a.Y, (i & 4) != 0 ? b.Z : a.Z);
                        double3 l = (c.Transform(m) - pos).Transform(inv);
                        lo = double3.Min(lo, l);
                        hi = double3.Max(hi, l);
                        any = true;
                    }
                }
            }
            Add(part);
            foreach (Part sp in part.SubParts) Add(sp);
            if (!any) continue;
            boxes.Add(new Box(part, lo, hi, rot, pos));
        }

        double3 com = vehicle.CenterOfMassAsmb;
        var faces = new List<Face>();
        double wetted = 0;
        int occl = 0;
        var cfg = Config.Current.Aero;
        foreach (var b in boxes)
        {
            double3 ext = b.Max - b.Min;
            double lmax = System.Math.Max(ext.X, System.Math.Max(ext.Y, ext.Z));
            double lmin = System.Math.Min(ext.X, System.Math.Min(ext.Y, ext.Z));
            if (!(lmax > 0.01)) continue;
            // fin / wing / panel: ONE small dimension (a plate). A slender body - a long tank - has two small
            // dimensions and is not a wing: comparing with the largest extent classed F9 tanks as 100 m2 wings.
            double lmid = ext.X + ext.Y + ext.Z - lmax - lmin;
            bool thin = lmin < 0.15 * lmid && lmid > 0.3 * lmax;
            Fill.TryGetValue(b.Part.Template.Id, out double[]? fill);
            for (int axis = 0; axis < 3; axis++)
            {
                for (int sgn = -1; sgn <= 1; sgn += 2)
                {
                    int u = (axis + 1) % 3, w = (axis + 2) % 3;
                    double area = Get(ext, u) * Get(ext, w);
                    if (!(area > 1e-4)) continue;
                    double plane = sgn > 0 ? Get(b.Max, axis) : Get(b.Min, axis);
                    // occlusion by any other part touching this face (the old part format removes the covered drag-cube area)
                    double covered = 0;
                    double tol = System.Math.Max(0.05, 0.03 * lmax);
                    foreach (var o in boxes)
                    {
                        if (o.Part == b.Part) continue;
                        var olo = new double3(double.MaxValue); var ohi = new double3(double.MinValue);
                        for (int i = 0; i < 8; i++)
                        {
                            var c = new double3((i & 1) != 0 ? o.Max.X : o.Min.X, (i & 2) != 0 ? o.Max.Y : o.Min.Y, (i & 4) != 0 ? o.Max.Z : o.Min.Z);
                            double3 l = b.ToLocal(o.ToVehicle(c));
                            olo = double3.Min(olo, l);
                            ohi = double3.Max(ohi, l);
                        }
                        // the other part must start at this face and extend outwards from it
                        bool touches = sgn > 0
                            ? Get(olo, axis) > plane - tol && Get(olo, axis) < plane + tol
                            : Get(ohi, axis) < plane + tol && Get(ohi, axis) > plane - tol;
                        if (!touches) continue;
                        double ou = System.Math.Max(0, System.Math.Min(Get(ohi, u), Get(b.Max, u)) - System.Math.Max(Get(olo, u), Get(b.Min, u)));
                        double ow = System.Math.Max(0, System.Math.Min(Get(ohi, w), Get(b.Max, w)) - System.Math.Max(Get(olo, w), Get(b.Min, w)));
                        covered += ou * ow;
                    }
                    double exposed = System.Math.Max(0, area - covered);
                    if (covered > 0.05 * area) occl++;
                    if (exposed < 1e-4) continue;
                    wetted += exposed;
                    // pressure coefficients (subsonic, the old part format-like magnitudes): flat plate ~1.2, the round side of a
                    // tank ~0.6 per box face, the end of a tank (rounded shoulder) ~0.7
                    double ru = Get(ext, u), rw = Get(ext, w);
                    double c0 = thin && Get(ext, axis) == lmin ? 1.2 : (axis == 0 ? 0.7 : 0.6);
                    // converted parts know how much of each face they fill (nose tips ~0.1, tank sides ~0.45)
                    if (fill != null && !(thin && Get(ext, axis) == lmin))
                        c0 = 1.2 * (0.25 + 0.75 * System.Math.Clamp(fill[axis * 2 + (sgn > 0 ? 0 : 1)], 0, 1));
                    double3 nLocal = axis == 0 ? new double3(sgn, 0, 0) : axis == 1 ? new double3(0, sgn, 0) : new double3(0, 0, sgn);
                    double3 fcLocal = new double3(
                        axis == 0 ? plane : 0.5 * (b.Min.X + b.Max.X),
                        axis == 1 ? plane : 0.5 * (b.Min.Y + b.Max.Y),
                        axis == 2 ? plane : 0.5 * (b.Min.Z + b.Max.Z));
                    bool plateFace = thin && Get(ext, axis) == lmin;
                    double ar = plateFace ? System.Math.Max(ru, rw) / System.Math.Max(System.Math.Min(ru, rw), 0.01) : 1;
                    faces.Add(new Face
                    {
                        CenterBody = b.ToVehicle(fcLocal) - com,
                        Normal = double3.Normalize(nLocal.Transform(b.Rot)),
                        Area = exposed * cfg.DragScale,
                        C = c0,
                        Plate = plateFace,
                        PlateCNa = 2 * System.Math.PI / (1 + 2 / System.Math.Max(ar, 0.5)) * cfg.LiftScale,
                    });
                }
            }
        }
        st.Parts = boxes.Count;
        st.Occluded = occl;
        return new Snapshot { Faces = faces.ToArray(), WettedArea = wetted * cfg.DragScale };
    }

    private static double Get(double3 v, int i) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;

    // --------------------------------------------------------------------------------------------
    // Physics thread
    // --------------------------------------------------------------------------------------------

    /// <summary>the old part format-like transonic drag rise.</summary>
    private static double MachFactor(double m)
    {
        if (m < 0.8) return 1.0;
        if (m < 1.05) return 1.0 + 0.8 * (m - 0.8) / 0.25;
        if (m < 2.0) return 1.8 - 0.6 * (m - 1.05) / 0.95;
        if (m < 4.0) return 1.2 - 0.2 * (m - 2.0) / 2.0;
        return 1.0;
    }

    /// <summary>Pressure forces and torque (about the CoM, body axes) of every face for a flow along -vDirBody.</summary>
    internal static (double3 force, double3 torque) FaceForces(Snapshot snap, double3 vDirBody, double speed, double3 omegaBody, double rho, double mf)
    {
        double3 total = double3.Zero, torque = double3.Zero;
        foreach (ref readonly var f in snap.Faces.AsSpan())
        {
            // local flow at the face includes the rotation (gives pitch damping, as in the old part format)
            double3 vFace = vDirBody * speed + double3.Cross(omegaBody, f.CenterBody);
            double vf2 = vFace.LengthSquared();
            if (vf2 < 1e-6) continue;
            double vfl = System.Math.Sqrt(vf2);
            double3 vhat = vFace / vfl;
            double cosn = double3.Dot(vhat, f.Normal);                    // > 0: face meets the flow
            if (cosn <= 0) continue;
            double qf = 0.5 * rho * vf2;
            double3 force;
            if (f.Plate)
            {
                // plate normal force (windward side only): linear lift + crossflow (stall region)
                double sinA = cosn;
                double cosA = System.Math.Sqrt(System.Math.Max(0, 1 - sinA * sinA));
                double cn = f.PlateCNa * sinA * cosA + 1.2 * sinA * sinA;
                force = -f.Normal * (qf * f.Area * cn * mf);
            }
            else
            {
                force = -f.Normal * (qf * f.Area * f.C * cosn * cosn * mf);
            }
            total += force;
            torque += double3.Cross(f.CenterBody, force);
        }
        return (total, torque);
    }

    /// <summary>
    /// Static stability report (test harness): pitch moment at a few angles of attack for nose-first and
    /// engines-first flight, as angular acceleration, next to the attitude control authority KSA reports.
    /// </summary>
    internal static void Analyze(Vehicle v, Action<string> log)
    {
        var st = States.GetOrCreateValue(v);
        var snap = Build(v, st);
        double iyy = 0;
        try { iyy = v.TotalMassPropsAsmb.Props.Inertia.YY; } catch { }
        var fc = v.FlightComputer;
        log($"AERO {v.Id}: {st.Parts} parts, {snap.Faces.Length} faces ({st.Occluded} occluded), plates {snap.Faces.Count(f => f.Plate)}, Iyy {iyy:0.###e0} kg m2, TVC max {fc.TvcTorqueAuthorityMax.Y * 57.3:0.0}/{fc.TvcTorqueAuthorityMax.Z * 57.3:0.0} deg/s2, RCS {fc.RcsTorqueAuthority.Y * 57.3:0.0}/{fc.RcsTorqueAuthority.Z * 57.3:0.0} deg/s2");
        foreach (var f in snap.Faces)
            if (f.Plate) log($"AERO plate at x {f.CenterBody.X:0.0} y {f.CenterBody.Y:0.0} z {f.CenterBody.Z:0.0} m, area {f.Area:0.0} m2, CNa {f.PlateCNa:0.00}, n {f.Normal.X:0.00},{f.Normal.Y:0.00},{f.Normal.Z:0.00}");
        const double q = 20000, speed = 500;
        double rho = 2 * q / (speed * speed);
        foreach (int dir in new[] { 1, -1 })
        {
            foreach (double aDeg in new[] { 2.0, 5.0, 10.0, 20.0 })
            {
                double a = aDeg * System.Math.PI / 180;
                // moving along +X (nose first) or -X (engines first), tilted by alpha in the X-Y plane
                double3 vDir = new double3(dir * System.Math.Cos(a), System.Math.Sin(a), 0);
                var (force, torque) = FaceForces(snap, vDir, speed, double3.Zero, rho, 1);
                // a positive torque about Z turns +X towards +Y, i.e. towards the velocity when dir=+1 (stabilising)
                double acc = iyy > 0 ? torque.Z / iyy * 57.3 : double.NaN;
                bool stab = dir > 0 ? torque.Z > 0 : torque.Z < 0;
                log($"AERO {(dir > 0 ? "nose-first" : "engines-first")} AoA {aDeg:0} deg @20 kPa: side force {force.Y / 1000:0} kN, pitch torque {torque.Z / 1e6:0.00} MN m = {acc:0.00} deg/s2 {(stab ? "stabilising" : "DESTABILISING")}");
            }
        }
    }

    private static void ComputeDerivativesPostfix(ref Disturbances __result, in BubbleOrigin origin, in KinematicStates kinematic,
        in VehicleProperties props, in PhysicsEnvironment environment, double dt, double3 positionOriginBub, double3 velocityOriginBub)
    {
        try
        {
            if (!Config.Current.Aero.Enabled) return;
            Vehicle? v = GridFins.CurrentPhysicsVehicle;
            if (v == null || !States.TryGetValue(v, out var st)) return;
            Snapshot? snap = st.Physics;
            if (snap == null || snap.Faces.Length == 0) return;
            double rho = environment.AtmosphericDensity;
            if (!environment.InPhysicsRadius || !(rho > 0)) return;

            double3 pos = positionOriginBub + kinematic.PositionPhys;
            double3 vel = velocityOriginBub + kinematic.VelocityPhys;
            if (origin.BubFrame.IsCci()) vel -= double3.Cross(origin.Parent.GetAngularVelocityCci(), pos);
            double v2 = vel.LengthSquared();
            if (v2 < 1e-6) return;
            double speed = System.Math.Sqrt(v2);
            doubleQuat phys2Body = kinematic.Body2Phys.Inverse();
            double3 vDirBody = (vel / speed).Transform(phys2Body);           // vehicle motion through the air
            double3 omegaBody = kinematic.AngularVelocityPhys.Transform(phys2Body);

            // 1. remove KSA's own atmospheric drag force (same formula as PhysicsStates.ComputeDrag)
            double cdaKsa = props.AerodynamicCdABody.ComputeCdA(vDirBody);
            double surf = System.Math.Max(0.0, (double)props.TotalSurfaceArea - environment.OceanSurfaceArea);
            double vol = System.Math.Max(0.0, (double)props.TotalVolume - environment.OceanVolume);
            if (cdaKsa > 0 && (surf > 0 || vol > 0))
            {
                double qk = 0.5 * rho * v2;
                double fk = (cdaKsa + 0.1 * surf) * qk;
                fk /= 1.0 + fk * dt / (props.TotalMass * speed);
                __result.AddForceBody(double3.Zero, vDirBody * fk);          // cancels KSA's -fk * vDir
            }

            // 2. the old part format-style part aerodynamics
            double p = environment.AtmosphericPressure;
            double a = p > 0 ? System.Math.Sqrt(1.4 * p / rho) : 340;
            double mach = speed / System.Math.Max(a, 50);
            double mf = MachFactor(mach);
            double q = 0.5 * rho * v2;
            var (total, torque) = FaceForces(snap, vDirBody, speed, omegaBody, rho, mf);
            // skin friction over the exposed surface (the old part format: small, speed-dependent)
            double cf = mach < 1 ? 0.003 : 0.0025;
            double3 friction = -vDirBody * (q * cf * snap.WettedArea);
            total += friction;

            if (!total.IsFinite() || !torque.IsFinite()) return;
            __result.AddForceBody(double3.Zero, total);
            __result.AddPureTorqueBody(torque);
            double drag = -double3.Dot(total, vDirBody);
            st.LastDrag = (float)drag;
            st.LastLift = (float)(total + vDirBody * drag).Length();
        }
        catch
        {
            // never break KSA's physics
        }
    }
}
