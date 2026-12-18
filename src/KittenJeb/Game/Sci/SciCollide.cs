using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using BepuPhysics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The kit is solid (user 12-14: "el carrito no tiene colisiones ... lo pongo en el ascensor y lo atraviesa"):
///  - the pushed cart may not go through the elevator cage's side walls (only in and out over a lowered ramp), the airlock's walls and
///    furniture, the instruments set out on the ground, or another cart: where it would, it stops - and the kitten pushing it stops too
///    (the handle holds it back);
///  - kittens walk round what stands on the ground (the instruments, a parked cart); small things (tools, flags, a gnomon) they step over.
/// Kittens are held as the base's habitat walls hold them: their bodies moved before each physics step (ConstraintSim.Simulate prefix).
/// </summary>
internal static class SciCollide
{
    private const double KittenR = 0.28;
    private const double CW2 = 1.10, CD2 = 0.75, RampW2 = 1.04;         // the cage (HlsElevator)
    // the outer door's opening in the hull (nose y, from z on: the chamber's door-side end; as HlsDecks.Constrain's doorway)
    private const double DoorHalfW = 1.20, DoorZ0 = 3.0;

    /// <summary>The cart's outline (its frame): corners, sides, the wheels, the handle's ends.</summary>
    private static readonly double3[] OutlineM =
    {
        new(-0.44, -0.56, 0), new(0.44, -0.56, 0), new(-0.44, 0.60, 0), new(0.44, 0.60, 0), new(-0.44, 0.02, 0), new(0.44, 0.02, 0),
        new(-0.50, -0.38, 0), new(0.50, -0.38, 0), new(-0.50, 0.38, 0), new(0.50, 0.38, 0), new(-0.26, -0.70, 0), new(0.26, -0.70, 0),
    };
    private static readonly double3[] Outline = OutlineM.Select(p => p * SciCatalog.KS).ToArray();

    public static readonly Dictionary<int, double> BlockedAt = new();     // cart id -> wall clock it last stopped

    public static void Apply(Harmony h)
    {
        h.Patch(AccessTools.Method(typeof(ConstraintSim), "Simulate"), prefix: new HarmonyMethod(typeof(SciCollide), nameof(SimulatePrefix)));
    }

    private static double Now => Environment.TickCount64 / 1000.0;
    public static bool Blocked(Thing cart) => BlockedAt.TryGetValue(cart.Id, out double t) && Now - t < 0.25;

    /// <summary>How big a thing on the ground is for walking into it (m; 0: stepped over).</summary>
    public static double SolidR(Thing t) => t.K switch
    {
        Kind.Cart => 0,                                     // (its own outline)
        Kind.Solar when t.Deployed => 0.42,
        Kind.Magneto when t.Deployed => 0.50,
        Kind.Seismo when t.Deployed => 0.20,                // the skirt is walked on
        Kind.Retro when t.Deployed => 0.34,
        Kind.Station when t.Deployed => 0.32,
        Kind.Flood => 0,
        Kind.Lamp when t.Deployed => 0.17,                  // its column; the legs are stepped over
        Kind.CoreTube or Kind.Flag or Kind.Gnomon or Kind.Tongs or Kind.Scoop or Kind.Rake or Kind.Hammer or Kind.Lda or Kind.Dust or Kind.Reel => 0,
        _ => Math.Max(0, SciCatalog.Of(t.K).Radius * 0.85),
    } * SciCatalog.KS;

    // ------------------------------------------------------------------ the pushed cart
    /// <summary>May the cart stand here (middle c, heading h, both CCF)? Checked before each move (SciCart.Follow).</summary>
    public static bool CartFits(Thing cart, double3 c, double3 h, Celestial body, KittenEva k)
    {
        double3 up = double3.Normalize(c);
        double3 right = double3.Normalize(double3.Cross(h, up));
        double3 P(double3 l) => c + right * l.X + h * l.Y;
        // instruments on the ground, other carts
        foreach (Thing t in SciWorld.Things)
        {
            if (t == cart || t.W != Where.Ground || t.Body != body.Id) continue;
            if ((t.At - c).Length() > 3) continue;
            if (t.K == Kind.Cart)
            {
                var (n, e, _) = SciFrames.Compass(t.At);
                double3 oh = double3.Normalize(n * Math.Cos(t.Yaw) + e * Math.Sin(t.Yaw));
                foreach (double y in new[] { -0.45 * SciCatalog.KS, 0.05 * SciCatalog.KS, 0.5 * SciCatalog.KS })
                    foreach (double3 l in Outline)
                        if ((P(l) - (t.At + oh * y)).Length() < 0.48 * SciCatalog.KS) return false;
                continue;
            }
            double r = SolidR(t);
            if (r <= 0) continue;
            foreach (double3 l in Outline) if ((Flat(P(l) - t.At, up)).Length() < r) return false;
        }
        // the HLS: its cage (wherever it is) and its airlock
        Vehicle? hls = HlsElevator.NearbyHls(k, 80);
        if (hls == null) return true;
        doubleQuat toCci = CcfToCci(body);
        if (SciFrames.CageCci(hls) is var (co, cr))
        {
            doubleQuat cri = cr.Inverse();
            double3 Q(double3 ccf) => (ccf.Transform(toCci) - co).Transform(cri);
            double3 qc = Q(c);
            double floorX = SciFrames.CageFloorX;
            if (Math.Abs(qc.X - floorX) < 0.9 && Math.Abs(qc.Y) < CW2 + 1.5 && Math.Abs(qc.Z) < CD2 + 1.6)
            {
                bool inOpen = HlsElevator.Opening(hls, HlsElevator.GateIn) > 0.95, outOpen = HlsElevator.Opening(hls, HlsElevator.GateOut) > 0.95;
                bool centreIn = Math.Abs(qc.Y) < CW2 && Math.Abs(qc.Z) < CD2;
                foreach (double3 l in Outline)
                {
                    double3 q = Q(P(l));
                    bool inBox = Math.Abs(q.Y) < CW2 && Math.Abs(q.Z) < CD2;
                    if (centreIn)
                    {
                        if (inBox) continue;
                        bool outRamp = q.Z <= -CD2 && inOpen || q.Z >= CD2 && outOpen;
                        if (!(outRamp && Math.Abs(q.Y) < RampW2)) return false;          // through a side wall or a shut gate
                    }
                    else if (inBox)
                    {
                        bool viaRamp = qc.Z <= -CD2 && inOpen || qc.Z >= CD2 && outOpen;
                        if (!(viaRamp && Math.Abs(q.Y) < RampW2)) return false;          // into the cage other than over a ramp
                    }
                }
            }
        }
        // the airlock deck: its walls, the locker and the furniture (HlsDecks's own rules, for a body of the kitten's size: the outline drawn in by it)
        if (HlsElevator.NosePart(hls) is Part np)
        {
            var (no, nr) = SciFrames.PartCci(hls, np);
            doubleQuat nri = nr.Inverse();
            double3 N(double3 ccf) { double3 l = (ccf.Transform(toCci) - no).Transform(nri); return new double3(l.X - SciFrames.NoseX0, l.Y, l.Z); }
            double3 nc = N(c);
            if (nc.X > SciFrames.Deck0 - 0.5 && nc.X < SciFrames.Deck0 + 1.0)
            {
                // the outer door's opening while the cage hangs at it with its hull ramp down: the way out to the cage, not hull
                // (user 12-14: "el carro sigue chocando contra ... la puerta de metal que baja ... no puedo meterlo dentro del
                // ascensor" - the kittens had this doorway since 10-31, HlsDecks.Constrain; the cart only had the lining as a wall)
                bool doorway = HlsElevator.AtAirlock(hls) && HlsElevator.Opening(hls, HlsElevator.GateIn) > 0.95;
                foreach (double3 l in Outline)
                {
                    double3 inward = new(l.X - Math.Sign(l.X) * Math.Min(Math.Abs(l.X), KittenR * 0.8), l.Y - Math.Sign(l.Y) * Math.Min(Math.Abs(l.Y), KittenR * 0.5), 0);
                    double3 nq = N(P(inward));
                    // (on the stowed cage its own walls rule: HlsDecks knows the airlock, not the cage)
                    if (SciFrames.CageCci(hls) is var (cc2, crr2))
                    {
                        double3 qq = (P(inward).Transform(toCci) - cc2).Transform(crr2.Inverse());
                        if (Math.Abs(qq.Y) < CW2 && Math.Abs(qq.Z) < CD2 + 0.6 && Math.Abs(qq.X - SciFrames.CageFloorX) < 0.9) continue;
                    }
                    if (doorway && Math.Abs(nq.Y) < DoorHalfW && nq.Z > DoorZ0) continue;
                    if (!HlsDecks.Free(SciFrames.Deck0, nq.Y, nq.Z)) return false;
                }
                // and the kit standing on the deck (the outline itself, not drawn in)
                foreach (double3 l in Outline)
                {
                    double3 nq = N(P(l));
                    foreach (var d in SciWorld.DeckDiscs)
                        if (d.host == hls.Id && d.h0 < SciFrames.Deck0 + 0.5 && (nq.Y - d.y) * (nq.Y - d.y) + (nq.Z - d.z) * (nq.Z - d.z) < d.r * d.r) return false;
                    foreach (var bx in SciStow.Boxes())
                        if (bx.host == hls.Id && nq.Y > bx.y0 && nq.Y < bx.y1 && nq.Z > bx.z0 && nq.Z < bx.z1) return false;
                }
            }
        }
        return true;
    }

    private static double3 Flat(double3 v, double3 up) => v - up * double3.Dot(v, up);

    private static doubleQuat CcfToCci(Celestial c) => doubleQuat.Concatenate(c.GetCcf2Cce(), c.GetCci2Cce().Inverse());

    // ------------------------------------------------------------------ the kittens
    private static void SimulatePrefix(ConstraintSim __instance)
    {
        if (SciWorld.Things.Count == 0) return;
        try
        {
            var sim = __instance.Simulation;
            foreach (var kv in __instance.HandleToState)
            {
                if (kv.Value.ReadOnlyVehicle is not KittenEva k || k.Parent is not Celestial body) continue;
                if (Optimus.Is(k)) continue;
                BodyReference kb = sim.Bodies[kv.Key];
                if (!kb.Exists) continue;
                double3 abs = kv.Value.Origin.PositionBub + new double3(kb.Pose.Position.X, kb.Pose.Position.Y, kb.Pose.Position.Z);
                double3 up = double3.Normalize(abs);
                double3 moved = abs;
                Thing? pushed = SciCart.PushedBy(k.Id);
                foreach (Thing t in SciWorld.Things)
                {
                    if (t.W != Where.Ground && !(t.W == Where.Held && t.K == Kind.Cart && t != pushed)) continue;
                    if (t.Body != body.Id || (t.At - moved).Length() > 3.5) continue;
                    // only at the thing's own level (not a kitten on the deck far above, nor under the ground)
                    double dh = double3.Dot(moved - t.At, up);
                    if (dh < -0.3 || dh > 2.0) continue;
                    if (t.K == Kind.Cart)
                    {
                        if (t == pushed) continue;
                        var (n, e, _) = SciFrames.Compass(t.At);
                        double3 oh = double3.Normalize(n * Math.Cos(t.Yaw) + e * Math.Sin(t.Yaw));
                        foreach (double y in new[] { -0.45, 0.0, 0.45 }) moved = PushOut(moved, t.At + oh * (y * SciCatalog.KS), 0.48 * SciCatalog.KS + KittenR, up);
                        continue;
                    }
                    double r = SolidR(t);
                    if (r > 0) moved = PushOut(moved, t.At, r + KittenR, up);
                }
                // a kitten pushing a cart that cannot move on: the handle holds it back
                if (pushed != null && Blocked(pushed) && SciCart.NowCcf(pushed) is var (pc, ph))
                {
                    double3 h = ph;
                    double3 handle = pc + h * (SciCart.HandleY * SciCatalog.KS);
                    double need = SciCart.AheadOf(k) + SciCart.HandleY * SciCatalog.KS;
                    double d = double3.Dot(handle - moved, h);
                    if (d < need - 0.02) moved -= h * (need - d);
                }
                // on a hose of the air station: held at its end
                if (SciAir.Tether(k.Id) is var (hat, reach) && (moved - hat) is double3 hd && hd.Length() > reach && hd.Length() < reach + 3) moved = hat + hd * (reach / hd.Length());
                if ((moved - abs).LengthSquared() < 1e-10) continue;
                double3 na = moved - kv.Value.Origin.PositionBub;
                kb.Pose.Position = new System.Numerics.Vector3((float)na.X, (float)na.Y, (float)na.Z);
                // no speed on into it
                double3 dir = double3.Normalize(moved - abs);
                double3 v = new(kb.Velocity.Linear.X, kb.Velocity.Linear.Y, kb.Velocity.Linear.Z);
                double into = double3.Dot(v, -dir);
                if (into > 0) v += dir * into;
                kb.Velocity.Linear = new System.Numerics.Vector3((float)v.X, (float)v.Y, (float)v.Z);
                kb.Awake = true;
            }
        }
        catch { }
    }

    private static double3 PushOut(double3 p, double3 centre, double r, double3 up)
    {
        double3 d = Flat(p - centre, up);
        double len = d.Length();
        if (len >= r) return p;
        if (len < 1e-4) d = Flat(new double3(1, 0, 0), up);
        return p + double3.Normalize(d) * (r - len);
    }
}
