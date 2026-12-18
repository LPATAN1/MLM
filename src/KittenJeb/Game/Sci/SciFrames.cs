using System;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// Frames of the science kit. Every model is drawn in a frame X right, Y forward, Z up (tools/hls/blender/sci_props.py):
///  - the ground's: a point in the body's fixed frame (CCF), its up the body's radius there, Y turned by a yaw from north;
///  - a kitten's: its feet, Y the way it faces, Z up (the Optimus' "robot" frame over the KittenEva body: body forward +X, up -Z);
///  - the HLS nose's: h along the ship (over the vehicle base), y, z (HlsDecks); the elevator cage's: x up from its railing, y across, z out.
/// </summary>
internal static class SciFrames
{
    public const double NoseX0 = -37.9233;          // the nose part's X of the vehicle base (HlsInteract)
    public const double Deck0 = 34.98;              // the airlock deck's floor (tools/hls/iva_decks.py D0)

    private static readonly double3 Xa = new(1, 0, 0), Ya = new(0, 1, 0), Za = new(0, 0, 1);
    public static readonly doubleQuat RobotToBody = KittenJeb.Modules.DockJets.FromAxes(Ya, Xa, -Za);

    // ------------------------------------------------------------------ the body's fixed frame
    public static double3 Ccf(Vehicle v) => StarAnt.CcfOf(v);

    /// <summary>A kitten's feet in CCF and its frame (X right, Y facing, Z up) to CCF.</summary>
    public static (double3 feet, doubleQuat rot) KittenCcf(KittenEva k)
    {
        doubleQuat b2c = StarAnt.Body2Ccf(k);
        double3 com = StarAnt.CcfOf(k);
        double3 feet = com - k.CenterOfMassAsmb.Transform(b2c);
        return (feet, doubleQuat.Concatenate(RobotToBody, b2c));
    }

    /// <summary>A point of a kitten's frame (m) in CCF.</summary>
    public static double3 KittenPointCcf(KittenEva k, double3 local)
    {
        var (feet, rot) = KittenCcf(k);
        return feet + local.Transform(rot);
    }

    /// <summary>The ground (the terrain's surface, with the base's pads) under a CCF point.</summary>
    public static double3 Ground(Celestial body, double3 ccf) => Base.MiningWorld.Ground(body, ccf);

    /// <summary>North and east on the ground at a CCF point (the body's axis is CCF Z).</summary>
    public static (double3 north, double3 east, double3 up) Compass(double3 ccf)
    {
        double3 up = double3.Normalize(ccf);
        double3 n = Za - up * double3.Dot(Za, up);
        if (n.Length() < 1e-6) n = Xa - up * double3.Dot(Xa, up);
        n = double3.Normalize(n);
        double3 e = double3.Normalize(double3.Cross(n, up));
        return (n, e, up);
    }

    /// <summary>A ground frame (X right, Y forward = yaw from north toward east, Z up) to CCF.</summary>
    public static doubleQuat GroundRot(double3 ccf, double yaw)
    {
        var (n, e, up) = Compass(ccf);
        double3 fwd = n * Math.Cos(yaw) + e * Math.Sin(yaw);
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        return KittenJeb.Modules.DockJets.FromAxes(right, fwd, up);
    }

    /// <summary>The yaw (from north toward east) of a direction on the ground.</summary>
    public static double YawOf(double3 ccf, double3 dir)
    {
        var (n, e, _) = Compass(ccf);
        return Math.Atan2(double3.Dot(dir, e), double3.Dot(dir, n));
    }

    /// <summary>The unit direction from a CCF point to another body ("Earth", "Sol"), or null.</summary>
    public static double3? SkyDir(Celestial body, double3 ccf, string id)
    {
        try
        {
            if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet(id, out Astronomical? a) || a == null) return null;
            double3 p = body.GetPositionCceFromEcl(a.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - ccf;
            return double3.Normalize(p);
        }
        catch { return null; }
    }

    /// <summary>A sky direction's elevation (rad) and its yaw (from north toward east) at a ground point.</summary>
    public static (double el, double yaw)? Sky(Celestial body, double3 ccf, string id)
    {
        if (SkyDir(body, ccf, id) is not double3 d) return null;
        var (n, e, up) = Compass(ccf);
        return (Math.Asin(Math.Clamp(double3.Dot(d, up), -1, 1)), Math.Atan2(double3.Dot(d, e), double3.Dot(d, n)));
    }

    // ------------------------------------------------------------------ to the camera (ego frame)
    /// <summary>A frame given in CCF (origin, rotation to CCF) to the camera's ego frame.</summary>
    public static double4x4 CcfToEgo(Camera cam, Celestial body, double3 origin, doubleQuat rot)
    {
        doubleQuat ccf2Cce = body.GetCcf2Cce();
        double3 ego = cam.EclToEgo(body.GetPositionEcl()) + origin.Transform(ccf2Cce);
        return double4x4.CreateFromQuaternion(doubleQuat.Concatenate(rot, ccf2Cce)) * double4x4.CreateTranslation(ego);
    }

    /// <summary>A kitten's frame (feet, X right, Y facing, Z up) to ego, as it is drawn now.</summary>
    public static double4x4 KittenToEgo(Camera cam, KittenEva k)
    {
        doubleQuat b2c = k.Body2Cce;
        double3 ego = cam.GetPositionEgo(k);
        double3 feet = ego - k.CenterOfMassAsmb.Transform(b2c);
        return double4x4.CreateFromQuaternion(doubleQuat.Concatenate(RobotToBody, b2c)) * double4x4.CreateTranslation(feet);
    }

    /// <summary>A part's own frame (vehicle v) to CCI: origin and rotation.</summary>
    public static (double3 o, doubleQuat r) PartCci(Vehicle v, Part p)
    {
        doubleQuat a2c = v.GetAsmb2Cci();
        double3 o = v.Orbit.StateVectors.PositionCci + (p.PositionVehicleAsmb - v.CenterOfMassAsmb).Transform(a2c);
        return (o, doubleQuat.Concatenate(p.Asmb2VehicleAsmb, a2c));
    }

    public static double4x4? CciToEgo(Camera cam, IParentBody body, double3 o, doubleQuat r)
    {
        if (body is not IPosition bp) return null;
        doubleQuat cci2Cce = body.GetCci2Cce();
        double3 ego = cam.EclToEgo(bp.GetPositionEcl()) + o.Transform(cci2Cce);
        return double4x4.CreateFromQuaternion(doubleQuat.Concatenate(r, cci2Cce)) * double4x4.CreateTranslation(ego);
    }

    /// <summary>The HLS nose frame turned to a model frame (model Z = up the ship = nose h, model -Y = nose +z: a thing on the airlock deck
    /// facing the outer door) with its origin at (h, y, z) of the nose frame.</summary>
    public static double4x4 NoseModel(double h, double y, double z, double yawFromDoor = 0)
    {
        // model axes in the nose part's frame (X = ship axis): X_m = -Y_n, Y_m = -Z_n, Z_m = +X_n, then turned about the ship axis
        double c = Math.Cos(yawFromDoor), s = Math.Sin(yawFromDoor);
        double3 xm = new double3(0, -c, s), ym = new double3(0, -s, -c), zm = Xa;
        double4x4 r = new(xm.X, xm.Y, xm.Z, 0, ym.X, ym.Y, ym.Z, 0, zm.X, zm.Y, zm.Z, 0, h + NoseX0, y, z, 1);
        return r;
    }

    /// <summary>The cage frame (x up from the railing, y across, z out) turned to a model frame standing on its floor at (local), turned by
    /// yaw (0: the model's forward = -z, into the ship).</summary>
    public static double4x4 CageModel(double3 local, double yaw)
    {
        double c = Math.Cos(yaw), s = Math.Sin(yaw);
        double3 xm = new(0, -c, -s), ym = new(0, s, -c), zm = Xa;
        return new double4x4(xm.X, xm.Y, xm.Z, 0, ym.X, ym.Y, ym.Z, 0, zm.X, zm.Y, zm.Z, 0, local.X, local.Y, local.Z, 1);
    }

    /// <summary>The cage's frame to ego (null: no cage).</summary>
    public static double4x4? CageToEgo(Camera cam, Vehicle host)
    {
        if (CageCci(host) is not var (o, r)) return null;
        return CciToEgo(cam, host.Orbit.Parent, o, r);
    }

    /// <summary>The nose part's frame to ego (null: no nose).</summary>
    public static double4x4? NoseToEgo(Camera cam, Vehicle host)
    {
        if (HlsElevator.NosePart(host) is not Part np) return null;
        var (o, r) = PartCci(host, np);
        return CciToEgo(cam, host.Orbit.Parent, o, r);
    }

    /// <summary>The elevator cage's frame (x up from its railing, y across, z out) to CCI, on its ropes or in the nose.</summary>
    public static (double3 o, doubleQuat r)? CageCci(Vehicle host)
    {
        if (HlsRope.Pod(host) is Vehicle pod && pod.Parts.Parts.Length > 0) return PartCci(pod, pod.Parts.Parts[0]);
        if (HlsElevator.CagePart(host) is not Part c) return null;
        return PartCci(host, c);
    }

    /// <summary>A CCI point in the cage's frame (null: no cage).</summary>
    public static double3? CciToCage(Vehicle host, double3 cci)
    {
        if (CageCci(host) is not var (o, r)) return null;
        return (cci - o).Transform(r.Inverse());
    }

    /// <summary>The cage floor's top under its railing (m, the cage frame's x).</summary>
    public const double CageFloorX = -1.00;
    public const double CageHalfY = 1.05, CageHalfZ = 0.70;

    /// <summary>A kitten's place in the cage's frame (null: no cage, or another body).</summary>
    public static double3? KittenInCage(Vehicle host, KittenEva k)
    {
        if (k.Orbit.Parent != host.Orbit.Parent) return null;
        return CciToCage(host, k.Orbit.StateVectors.PositionCci);
    }

    public static bool OnCage(Vehicle host, KittenEva k) =>
        KittenInCage(host, k) is double3 q && Math.Abs(q.Y) < 1.1 && Math.Abs(q.Z) < 0.8 && q.X > -1.1 && q.X < 0.95;

    // ------------------------------------------------------------------ the screen
    public static bool Project(Camera cam, IGameViewport vp, double3 ego, out float2 at)
    {
        at = default;
        if (!cam.IsPointWithinFov(ego)) return false;
        float2 s = cam.EgoToScreen(ego);
        if (float.IsNaN(s.X) || float.IsNaN(s.Y)) return false;
        at = vp.Position + s;
        return true;
    }

    public static double3 Pos(double4x4 m) => new(m.M41, m.M42, m.M43);
}
