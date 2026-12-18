using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The science cart (tools/hls/blender/sci_props.py cart): what goes where on it (the tray packed row by row by each thing's real size, the hand
/// tools in the four holsters, two reels on the side pegs) and pushing it: a kitten takes the handle, the cart rolls ahead of it, its wheels turn
/// with the way it goes; let go, it stays on the ground, on the airlock deck or on the elevator's cage (and rides with the cage).
/// </summary>
internal static class SciCart
{
    public const double Deck = 0.26;                       // the tray floor's top (sci_props CART_Z)
    public const double TrayX = 0.84, TrayY = 1.06;        // inside the walls
    public const double HandleY = -0.70, HandleZ = 0.36, GripHalf = 0.18;
    public const double WheelR = 0.13;
    public static readonly (double x, double y)[] Wheels = { (-0.465, -0.38), (0.465, -0.38), (-0.465, 0.38), (0.465, 0.38) };
    public static readonly double[] HolsterX = { -0.21, -0.07, 0.07, 0.21 };
    public const double HolsterY = 0.582, HolsterTop = Deck + 0.105;
    public static readonly double[] PegY = { -0.20, 0.20 };
    public const double PegX = -0.47;
    /// <summary>How far ahead of a kitten's feet the cart's middle rolls while pushed: its handle where the kitten's hands reach, forward and down.</summary>
    public static double AheadOf(KittenEva k) => 0.06 + 0.8 * SciArms.DimsOf(k).Reach - HandleY * SciCatalog.KS;

    public readonly record struct Slot(Thing T, double3 At, double Yaw, bool Lying);

    /// <summary>Where each thing on the cart sits (cart frame), and whether all fit.</summary>
    public static (List<Slot> slots, bool fit) Layout(Thing cart, Thing? extra = null)
    {
        var list = SciWorld.OnCart(cart.Id).ToList();
        if (extra != null) list.Add(extra);
        var slots = new List<Slot>();
        bool fit = true;
        int holster = 0, peg = 0;
        double rowY = -TrayY / 2, rowDepth = 0, x = -TrayX / 2;
        foreach (Thing t in list)
        {
            if (SciCatalog.InHolster(t.K))
            {
                if (holster >= 8) { fit = false; continue; }
                int h = holster % 4;
                double up = holster < 4 ? 0.78 : 0.70;            // a second tool in a holster rides a little lower, beside the first
                double dx = holster < 4 ? 0 : 0.018;
                slots.Add(new Slot(t, new double3(HolsterX[h] + dx, HolsterY, HolsterTop + up - 0.10), 0, false));
                holster++;
                continue;
            }
            if (t.K == Kind.Reel && peg < 2)
            {
                slots.Add(new Slot(t, new double3(PegX, PegY[peg], Deck - 0.18), Math.PI / 2, false));
                peg++;
                continue;
            }
            var (sx, sy, _) = SciCatalog.Size(t.K);
            if (x + sx > TrayX / 2 + 1e-6) { rowY += rowDepth; rowDepth = 0; x = -TrayX / 2; }
            if (sx > TrayX + 1e-6 || rowY + sy > TrayY / 2 + 1e-6) { fit = false; continue; }
            bool lying = t.K == Kind.Drill;
            slots.Add(new Slot(t, new double3(x + sx / 2, rowY + sy / 2, Deck), 0, lying));
            x += sx;
            rowDepth = Math.Max(rowDepth, sy);
        }
        return (slots, fit);
    }

    public static bool Fits(Thing cart, Thing t) => t.K != Kind.Cart && Layout(cart, t).fit;

    public static Thing? PushedBy(string kitten) => SciWorld.Things.FirstOrDefault(t => t.K == Kind.Cart && t.W == Where.Held && t.Holder == kitten);

    // ------------------------------------------------------------------ pushing
    // (user 12-14: "sin moverse ruedan las ruedas", "no es realista", "está bugeadísimo"): the pushed cart is a body of its own on the floor
    // it rolls on - the HLS's airlock deck, the elevator's cage or the ground - its middle and heading kept in THAT floor's frame (kept in the
    // Moon's fixed frame it fell behind an HLS in orbit by kilometres a second). It steers as a real push cart: the back wheels (fixed, at
    // y -0.38) cannot slide sideways, so the handle pushes it along its heading and swinging the handle turns it about them; the wheels turn
    // with how far it rolls on its floor. Taken, its handle eases into the kitten's hands (no jump).
    private const double RearY = -0.38;

    private static Vehicle? HostOf(Thing c)
    {
        foreach (Vehicle v in Program.VehiclesInFrame) if (v.Id == c.Host) return v;
        return null;
    }

    /// <summary>A floor's frame in CCI: 0 the ground (its local = CCF), 1 the HLS's nose (deck), 2 the cage.</summary>
    private static (double3 o, doubleQuat r)? Floor(int pf, Vehicle? hls, Celestial body)
    {
        if (pf == 0) return (double3.Zero, CcfToCciQ(body));
        if (hls == null) return null;
        if (pf == 1) return HlsElevator.NosePart(hls) is Part np ? SciFrames.PartCci(hls, np) : null;
        return SciFrames.CageCci(hls);
    }

    private static double3 UpLocal(int pf, double3 local) => pf == 0 ? double3.Normalize(local) : new double3(1, 0, 0);

    /// <summary>Which floor a kitten stands on.</summary>
    private static int FloorOf(KittenEva k, Vehicle? hls)
    {
        if (hls == null) return 0;
        if (SciFrames.OnCage(hls, k)) return 2;
        if (HlsDecks.NoseLocal(hls, k) is var (h, y, z) && h > SciFrames.Deck0 - 0.3 && h < SciFrames.Deck0 + 2.4
            && y * y + z * z < HlsDecks.HullR(h) * HlsDecks.HullR(h)) return 1;
        return 0;
    }

    /// <summary>Where a cart is now (its middle and heading, CCI), wherever it stands.</summary>
    public static (double3 c, double3 h)? PoseCci(Thing cart)
    {
        if (cart.W == Where.Held)
        {
            if (SciWorld.BodyById(cart.Body) is not Celestial b || Floor(cart.Pf, HostOf(cart), b) is not var (o, r)) return null;
            return (o + cart.Local.Transform(r), cart.Head.Transform(r));
        }
        if (CartCcf(cart) is not var (ccf, yaw, body)) return null;
        doubleQuat q = CcfToCciQ(body);
        var (n, e, _) = SciFrames.Compass(ccf);
        return (ccf.Transform(q), (n * Math.Cos(yaw) + e * Math.Sin(yaw)).Transform(q));
    }

    /// <summary>The pushed cart's frame (X right, Y heading, Z its floor's up) in CCI, for drawing it.</summary>
    public static (double3 c, doubleQuat rot)? DrawCci(Thing cart)
    {
        if (cart.W != Where.Held || SciWorld.BodyById(cart.Body) is not Celestial b || Floor(cart.Pf, HostOf(cart), b) is not var (o, r)) return null;
        double3 c = o + cart.Local.Transform(r);
        double3 up = (cart.Pf == 0 ? double3.Normalize(cart.Local) : new double3(1, 0, 0)).Transform(r);
        double3 h = cart.Head.Transform(r);
        h = double3.Normalize(h - up * double3.Dot(h, up));
        double3 right = double3.Normalize(double3.Cross(h, up));
        return (c, KittenJeb.Modules.DockJets.FromAxes(right, h, up));
    }

    /// <summary>The pushed cart now, in the body's fixed frame (for the collisions and the drawing).</summary>
    public static (double3 c, double3 h)? NowCcf(Thing cart)
    {
        if (PoseCci(cart) is not var (c, h) || SciWorld.BodyById(cart.Body) is not Celestial b) return null;
        doubleQuat qi = CcfToCciQ(b).Inverse();
        return (c.Transform(qi), h.Transform(qi));
    }

    /// <summary>Where a cart is now in the body's fixed frame (its middle, heading yaw), wherever it stands (deck, cage, ground).</summary>
    public static (double3 ccf, double yaw, Celestial body)? CartCcf(Thing c)
    {
        if (c.W == Where.Ground) return SciWorld.BodyOf(c) is Celestial b0 ? (c.At, c.Yaw, b0) : null;
        Vehicle? h = HostOf(c);
        if (h == null || h.Parent is not Celestial body) return null;
        (double3 o, doubleQuat r)? fr = null;
        double4x4 m;
        if (c.W == Where.Deck && HlsElevator.NosePart(h) is Part np) { fr = SciFrames.PartCci(h, np); m = SciFrames.NoseModel(c.Local.X, c.Local.Y, c.Local.Z, c.Yaw); }
        else if (c.W == Where.Cage && SciFrames.CageCci(h) is var cf && cf != null) { fr = cf; m = SciFrames.CageModel(c.Local, c.Yaw); }
        else return null;
        var (o, rot) = fr.Value;
        double3 cci = o + SciFrames.Pos(m).Transform(rot);
        double3 fwd = new double3(m.M21, m.M22, m.M23).Transform(rot);
        doubleQuat toCcf = CcfToCciQ(body).Inverse();
        double3 ccf = cci.Transform(toCcf);
        return (ccf, SciFrames.YawOf(ccf, fwd.Transform(toCcf)), body);
    }

    /// <summary>A kitten takes the handle: the cart becomes a pushed body where it stands (no jump).</summary>
    public static void Grab(KittenEva k, Thing cart)
    {
        if (k.Parent is not Celestial body || PoseCci(cart) is not var (c, h)) { SciWorld.Say("I cannot reach the cart well."); return; }
        Vehicle? hls = HlsElevator.NearbyHls(k, 80);
        if (cart.W != Where.Ground && HostOf(cart) is Vehicle ch) hls = ch;
        int pf = FloorOf(k, hls);
        if (Floor(pf, hls, body) is not var (o, r)) return;
        doubleQuat ri = r.Inverse();
        cart.W = Where.Held;
        cart.Holder = k.Id;
        cart.Body = body.Id;
        if (hls != null) cart.Host = hls.Id;
        cart.Pf = pf;
        cart.Local = (c - o).Transform(ri);
        cart.Head = h.Transform(ri);
        var (hand, _) = Hands(k, pf, o, r);
        double3 handle = cart.Local + cart.Head * (HandleY * SciCatalog.KS);
        cart.GrabOff = handle - hand;
        SciWorld.Say("Pushing the cart: it pivots on its back wheels, like a real one. Let go of it with LET GO OF THE CART.");
    }

    /// <summary>Where the kitten's hands want the handle (floor frame), and its facing there.</summary>
    private static (double3 hand, double3 fwd) Hands(KittenEva k, int pf, double3 o, doubleQuat r)
    {
        doubleQuat ri = r.Inverse();
        doubleQuat r2c = doubleQuat.Concatenate(SciFrames.RobotToBody, KittenCci(k));
        double3 feet = (FeetCci(k) - o).Transform(ri);
        double3 up = UpLocal(pf, feet);
        double3 fwd = new double3(0, 1, 0).Transform(r2c).Transform(ri);
        fwd = Flat(fwd, up);
        fwd = fwd.Length() > 1e-6 ? double3.Normalize(fwd) : new double3(0, 1, 0);
        double handDist = AheadOf(k) + HandleY * SciCatalog.KS;
        return (feet + fwd * handDist, fwd);
    }

    private static double3 Flat(double3 v, double3 up) => v - up * double3.Dot(v, up);

    /// <summary>Once a frame for the controlled kitten: the pushed cart follows its hands as a real cart would.</summary>
    public static void Follow(KittenEva k)
    {
        if (PushedBy(k.Id) is not Thing cart || k.Parent is not Celestial body || cart.Body != body.Id) return;
        Vehicle? hls = HostOf(cart) ?? HlsElevator.NearbyHls(k, 80);
        int pf = FloorOf(k, hls);
        if (pf != cart.Pf)
        {
            // onto another floor (off the cage onto the ground, into the airlock): the same pose in the new floor's frame
            if (Floor(cart.Pf, hls, body) is var (o0, r0) && Floor(pf, hls, body) is var (o1, r1))
            {
                doubleQuat r1i = r1.Inverse();
                cart.Local = (o0 + cart.Local.Transform(r0) - o1).Transform(r1i);
                cart.Head = cart.Head.Transform(r0).Transform(r1i);
                cart.GrabOff = cart.GrabOff.Transform(r0).Transform(r1i);
                cart.Pf = pf;
            }
        }
        if (Floor(cart.Pf, hls, body) is not var (o, r)) return;
        const double KS = SciCatalog.KS;
        var (hNew, fwdK) = Hands(k, cart.Pf, o, r);
        double3 feet = hNew - fwdK * (AheadOf(k) + HandleY * KS);
        double3 up = UpLocal(cart.Pf, feet);
        // (user 12-14: "como al principio ... el carrito siempre quedaba por adelante"): held straight out in front of the kitten, its handle in
        // its hands, turned with it; just taken, it eases there from where it stood (half a second)
        double dt = Math.Clamp(Brutal.ImGuiApi.ImGui.GetIO().DeltaTime, 0, 0.1);
        double ease = Math.Exp(-dt * 7);
        cart.GrabOff *= ease;
        double3 hOld0 = Flat(cart.Head, up);
        hOld0 = hOld0.Length() > 1e-6 ? double3.Normalize(hOld0) : fwdK;
        double3 h2 = double3.Normalize(fwdK + (hOld0 - fwdK) * ease);
        double3 c2 = hNew + cart.GrabOff - h2 * (HandleY * KS);
        double s = double3.Dot(Flat(c2 - cart.Local, up), h2);         // how far it rolled (on its own floor: standing still is standing still)
        if (Math.Abs(s) > 1.0) s = 0;
        // on its floor, level with the kitten's feet
        if (cart.Pf == 0) c2 = double3.Normalize(c2) * feet.Length();
        else c2 = new double3(feet.X, c2.Y, c2.Z);
        // pushed from the airlock deck onto the cage hanging at the door (user 12-14: "si hay una altura tipo escalón delante no sube el carro
        // ya que yo sigo en una baja"): over the cage or its hull ramp it rides on the cage's floor, not at the kitten's feet ~9 cm lower
        if (cart.Pf == 1 && hls != null && HlsElevator.AtAirlock(hls) && SciFrames.CciToCage(hls, o + c2.Transform(r)) is double3 qc
            && Math.Abs(qc.Y) < 1.10 && Math.Abs(qc.Z) < 0.75 + 1.0 && SciFrames.CageCci(hls) is var (co, cr))
        {
            double3 onFloor = co + new double3(SciFrames.CageFloorX, qc.Y, qc.Z).Transform(cr);
            double fx = (onFloor - o).Transform(r.Inverse()).X;
            if (fx > c2.X && fx - c2.X < 0.4) c2 = new double3(fx, c2.Y, c2.Z);
        }
        // solid (SciCollide): where it would go through something it stays, and holds the kitten back
        doubleQuat qi = CcfToCciQ(body).Inverse();
        double3 cCcf = (o + c2.Transform(r)).Transform(qi), hCcf = h2.Transform(r).Transform(qi);
        bool fits = SciCollide.CartFits(cart, cCcf, hCcf, body, k);
        // near the elevator's cage: where the kitten and the cart are in the cage's frame, once a second (12-14: a kitten fell there pushing it)
        double wall = Environment.TickCount64 / 1000.0;
        if (hls != null && wall - _diagAt > 1.0 && SciFrames.CciToCage(hls, FeetCci(k)) is double3 kq && Math.Abs(kq.Z) < 3.5 && Math.Abs(kq.Y) < 2.5)
        {
            _diagAt = wall;
            double3 cq = SciFrames.CciToCage(hls, o + c2.Transform(r)) ?? default;
            Log.Info(FormattableString.Invariant($"science cart: kitten feet in cage frame x {kq.X - SciFrames.CageFloorX:0.00} y {kq.Y:0.00} z {kq.Z:0.00}; cart middle x {cq.X - SciFrames.CageFloorX:0.00} y {cq.Y:0.00} z {cq.Z:0.00}, floor {cart.Pf}, {(fits ? "rolls" : "BLOCKED")}, gates in {HlsElevator.Opening(hls, HlsElevator.GateIn):0.00} out {HlsElevator.Opening(hls, HlsElevator.GateOut):0.00}"));
        }
        if (!fits)
        {
            SciCollide.BlockedAt[cart.Id] = wall;
            return;
        }
        cart.Local = c2;
        cart.Head = h2;
        cart.At = cCcf;
        cart.Yaw = SciFrames.YawOf(cCcf, hCcf);
        cart.Spin += s / (WheelR * KS);
    }

    /// <summary>The cart's handle grips in a kitten's frame (its hands go there).</summary>
    public static (double3 l, double3 r) Grips(KittenEva k, Thing cart)
    {
        if (DrawCci(cart) is not var (c, rot) || SciWorld.BodyById(cart.Body) is not Celestial b) return (default, default);
        doubleQuat qi = CcfToCciQ(b).Inverse();
        double ks = SciCatalog.KS;
        double3 G(double x) => (c + (new double3(x, HandleY, HandleZ) * ks).Transform(rot)).Transform(qi);
        return (SciGames.InKitten(k, G(-0.12)), SciGames.InKitten(k, G(0.12)));
    }

    /// <summary>Let go of the cart where it stands: on the cage if it stands over the cage's floor, on the airlock deck if it is on the deck, else on the ground.</summary>
    public static void Release(KittenEva k, Thing cart)
    {
        if (k.Parent is not Celestial body || PoseCci(cart) is not var (cartCci, fwdCci)) return;
        Vehicle? hls = HostOf(cart) ?? HlsElevator.NearbyHls(k, 60);
        // on the cage if the cart itself stands on its floor (the kitten may stay on the ramp: both do not fit in a row)
        if (hls != null && SciFrames.CciToCage(hls, cartCci) is double3 q && Math.Abs(q.Y) < 1.10 && Math.Abs(q.Z) < 0.75 && Math.Abs(q.X - SciFrames.CageFloorX) < 0.9
            && SciFrames.CageCci(hls) is var (_, cr))
        {
            double3 f = fwdCci.Transform(cr.Inverse());
            cart.W = Where.Cage;
            cart.Host = hls.Id;
            cart.Holder = "";
            cart.Local = new double3(SciFrames.CageFloorX, q.Y, q.Z);
            cart.Yaw = Math.Atan2(f.Y, -f.Z);
            SciWorld.Say("Cart parked in the elevator cage: it goes down with it.");
            return;
        }
        if (hls != null && cart.Pf == 1 && HlsElevator.NosePart(hls) is Part np)
        {
            var (no, nr) = SciFrames.PartCci(hls, np);
            double3 c = (cartCci - no).Transform(nr.Inverse());
            double3 f = fwdCci.Transform(nr.Inverse());
            cart.W = Where.Deck;
            cart.Host = hls.Id;
            cart.Holder = "";
            cart.Local = new double3(SciFrames.Deck0, c.Y, c.Z);
            cart.Yaw = Math.Atan2(-f.Y, -f.Z);
            SciWorld.Say("Cart parked on the deck.");
            return;
        }
        doubleQuat qi = CcfToCciQ(body).Inverse();
        double3 ccf = cartCci.Transform(qi);
        SciWorld.PutOnGround(cart, body, ccf, SciFrames.YawOf(ccf, fwdCci.Transform(qi)));
        SciWorld.Say("Cart parked.");
    }

    private static doubleQuat CcfToCciQ(Celestial c) => doubleQuat.Concatenate(c.GetCcf2Cce(), c.GetCci2Cce().Inverse());

    private static doubleQuat KittenCci(KittenEva k) => doubleQuat.Concatenate(StarAnt.Body2Ccf(k), CcfToCci(k));

    private static doubleQuat CcfToCci(Vehicle v) => v.Parent is Celestial c ? doubleQuat.Concatenate(c.GetCcf2Cce(), c.GetCci2Cce().Inverse()) : doubleQuat.Identity;

    private static double _diagAt;

    public static double3 FeetCci(KittenEva k) =>
        k.Orbit.StateVectors.PositionCci - k.CenterOfMassAsmb.Transform(KittenCci(k));
}
