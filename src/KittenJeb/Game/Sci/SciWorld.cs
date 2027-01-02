using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>Where a thing of the kit is.</summary>
/// <summary>Locker: in a compartment of the HLS's science cabinets (Slot). InCase: in its transport case (CaseId).</summary>
internal enum Where { Locker, Held, Cart, Cage, Ground, Deck, InCase }

/// <summary>One thing of the kit (an instrument, a tool, a box, the cart, a reel).</summary>
internal sealed class Thing
{
    public int Id;
    public Kind K;
    public Where W;
    public string Host = "";              // Locker / Cage / Deck: the HLS
    public string Holder = "";            // Held: the kitten
    public int CartId = -1;               // Cart: on which cart
    public string Body = "";              // Ground: the body; At its CCF ground point, Yaw from north
    public double3 At;
    public double Yaw;
    public bool Lit;                      // work light: on
    public int Bright;                    // work light: 0 low, 1 normal, 2 high
    public double MastT;                  // LED tower: its unfolding, 0 folded .. 1 standing
    public bool Folding;                  // LED tower: on its way back
    public double LitT, StandT;           // lights: seconds since it was switched on / since the mast stopped
    public double O2, H2O, Co2;           // air station: kg, kg, kitten-days
    public int Tip;                       // Deck / Cage / Ground: 0 upright, 1 on its back, 2 on its side (SciPlace)
    public double3 Local;                 // Cage: its place in the cage's frame; Deck: (h, y, z) in the nose frame
    // instrument state
    public bool Deployed;                 // set up (its mini game done): drawn deployed, works when wired
    public double Quality;                // 0-1 how well it was set up
    public double AimYaw;                 // solar panel / spectrometer: where it was turned (yaw from north); station / retro: aimed
    public double AimEl;                  // station dish / retro: the elevation it was aimed at
    public bool Fuelled;                  // RTG
    public double FuelledAt;
    public bool CaskEmpty;                // RTG cask
    public double ChargeJ;                // battery
    public double Data;                   // science points it has made
    public double Hours;                  // hours of good data
    public double Water = 0, Growth = 0;  // LEAF
    public double Depth;                  // core tube driven (m)
    public bool InGround;                 // core tube standing in the ground
    public List<double3> Holes = new();   // heat flow: its bore holes (CCF)
    public List<double3> Spots = new();   // dielectric analyzer: where it measured
    public bool Calibrated;               // magnetometer
    public double CalibS;
    public List<int> Samples = new();     // sample / cold box: its samples
    public int Number;                    // flag / box number
    public double ReelLeft = SciWorld.ReelM;
    public double Dust;                   // dust detector: dust on its cells (mg/cm2)
    public double Spin;                   // cart: its wheels' turn (rad)
    public bool Powered;                  // this second: on a live, powered network
    public bool Linked;                   // this second: that network has a deployed central station (its data goes home)
    public double3 LastAt;                // cart: where it was last frame (wheels)
    public int Pf;                        // pushed cart: the floor it rolls on (0 the ground: Local is CCF; 1 the HLS's deck: nose frame; 2 the cage: cage frame)
    public double3 Head;                  // pushed cart: its heading in that frame
    public double3 GrabOff;
    public int Slot = -1;                 // Locker: the cabinets' compartment (SciStow)
    public int CaseId = -1;               // InCase: its case
    public bool Open;                     // a case: its lid open (LidT eases to it)
    public double LidT;               // pushed cart: where its handle was when taken, relative to the hands (fades out: no jump)
}

internal sealed class Sample
{
    public int No;
    public Rock Type;
    public double Kg;
    public string Body = "";
    public double3 At;
    public double Doc;                    // documentation 0-1 (photo, gnomon, bag number)
    public string Holder = "";            // in a kitten's bag pouch
    public int Box = -1;                  // in a box
    public bool Returned;
    public double Pts;
    public double WarmS;                  // icy samples: seconds out of the cold box
    public double TakenAt;
}

internal sealed class Cable
{
    public int Id;
    public int A, B = -1;                 // the things at its ends (B: -1 while being laid)
    public int Reel;                      // the reel it came off
    public int Port = -1;                 // at the central station: which of its sockets (0-5 experiments, 6 the power input)
    public string Holder = "";            // the kitten laying it
    public string Body = "";
    public List<double3> Pts = new();     // CCF, along the ground
    public double Length;
}

internal sealed class RockSpot
{
    public string Key = "";
    public Rock R;
    public double3 At;
    public double Yaw, Scale;
    public bool Under;                                   // under something built: looked at now and then
    public long LookAt;
}

/// <summary>
/// The HLS surface science (user 12-14): the kit in the airlock's locker and its cart, what kittens carry, set out and wire, the samples they
/// collect and bring home, the central station's power and data. Things are drawn models (Game/Sci/SciDraw.cs), never KSA vehicles. Saved
/// with the game (StarAntSave's file, "Sci").
/// </summary>
internal static class SciWorld
{
    public const double ReelM = 40;                      // m of cable on a reel
    public const double RtgW = 73, SolarW = 240, StationW = 12, BatteryJ = 2000 * 3600;
    public const double RtgWarmS = 1800;                 // the RTG's output builds up as it heats

    public static readonly List<Thing> Things = new();
    public static readonly List<Sample> Samples = new();
    public static readonly List<Cable> Cables = new();
    public static readonly HashSet<string> Kits = new();          // HLS ids that got their kit
    public static readonly HashSet<string> TakenRocks = new();
    public static readonly Dictionary<string, List<RockSpot>> Rocks = new();
    private static int _nextId = 1, _nextSample = 1, _nextCable = 1;

    public static Thing? ById(int id) => Things.FirstOrDefault(t => t.Id == id);
    public static IEnumerable<Thing> HeldBy(string kitten) => Things.Where(t => t.W == Where.Held && t.Holder == kitten);
    public static Thing? Held(string kitten) => Things.FirstOrDefault(t => t.W == Where.Held && t.Holder == kitten);
    public static IEnumerable<Thing> OnCart(int cart) => Things.Where(t => t.W == Where.Cart && t.CartId == cart).OrderBy(t => t.Id);
    public static IEnumerable<Sample> Bags(string kitten) => Samples.Where(s => s.Holder == kitten && !s.Returned);
    public static Cable? Laying(string kitten) => Cables.FirstOrDefault(c => c.B < 0 && c.Holder == kitten);

    // ------------------------------------------------------------------ messages
    public static string Msg = "";
    public static double MsgAt = -1e9;

    public static void Say(string s)
    {
        Msg = s;
        MsgAt = Environment.TickCount64 / 1000.0;
        Log.Info("science: " + s);
    }

    public static bool MsgFresh => Environment.TickCount64 / 1000.0 - MsgAt < 7;

    // ------------------------------------------------------------------ the kit
    /// <summary>The airlock deck spot where the cart waits (nose frame h, y, z): beside the stowed cage, clear of the suits and the locker.</summary>
    public static readonly double3 CartHome = new(SciFrames.Deck0, -1.70, 2.05);
    /// <summary>The science locker on the airlock wall (nose frame: its floor middle) and its footprint (y and z ranges).</summary>
    public static readonly double3 LockerAt = new(SciFrames.Deck0, -1.90, 0.80 + 0.26 * SciCatalog.KS);
    public const double LockerY0 = -1.90 - 0.66 * SciCatalog.KS, LockerY1 = -1.90 + 0.66 * SciCatalog.KS, LockerZ0 = 0.80, LockerZ1 = 0.80 + 0.53 * SciCatalog.KS, LockerTop = 1.72 * SciCatalog.KS;

    /// <summary>The big things stand on the lower deck's floor (user 12-14: "distribuirlo bien en la planta baja, hay un mogollón de sitio"); the
    /// small ones (tools, reels, flags, core tubes) are in the locker.</summary>
    public static bool OnFloor(Kind k) => k is Kind.Station or Kind.Rtg or Kind.RtgCask or Kind.Battery or Kind.Solar or Kind.Seismo or Kind.Retro
        or Kind.HeatFlow or Kind.Drill or Kind.Magneto or Kind.SolarWind or Kind.Leaf or Kind.LdaBox or Kind.SampleBox or Kind.ColdBox;

    // ---- a ship changes its id in flight (user 12-15, HLS_FULL_STACK: at hot staging the HLS became "..._2", the booster kept the old id and
    // the cabinets with it; docking with the depot and leaving it do the same): the kit goes with the airlock it is in, not with the name
    private static readonly Dictionary<string, long> _kitSeen = new();     // kit's ship -> when its airlock was last seen (ms)
    private static readonly HashSet<string> _relaid = new();

    /// <summary>The id whose kit is really this ship's: a vehicle that has the kit but no airlock any more, or one that has just gone.</summary>
    private static string? KitLeftBehind(Vehicle hls, long ms)
    {
        string? gone = null;
        foreach (string id in Kits)
        {
            Vehicle? owner = null;
            foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (v.Id == id && !v.IsDisposed) { owner = v; break; }
            if (owner != null) { if (owner != hls && !HlsAirlock.Has(owner)) return id; }
            else if (_kitSeen.TryGetValue(id, out long at) && ms - at < 5000) gone = id;
        }
        return gone;
    }

    private static void MoveKit(string old, Vehicle hls)
    {
        Kits.Remove(old);
        Kits.Add(hls.Id);
        _kitSeen.Remove(old);
        int n = 0;
        foreach (Thing t in Things) if (t.Host == old) { t.Host = hls.Id; n++; }
        if (SciStow.Cabinets.Remove(old, out var cabs)) SciStow.Cabinets[hls.Id] = cabs;
        Log.Info($"science: '{old}' is now '{hls.Id}': its kit and {cabs?.Count ?? 0} cabinets go with it ({n} things)");
    }

    /// <summary>A ship that has its kit and no cabinet (saved after the fault above): cabinets again, and what lay on the deck back in them.</summary>
    private static void Relay(Vehicle hls)
    {
        if (SciStow.Layout(hls).Count == 0) return;
        int n = 0;
        foreach (Thing t in Things.Where(t => t.Host == hls.Id && t.W == Where.Deck && t.K != Kind.Cart).OrderByDescending(t => t.K is Kind.CaseTall or Kind.CaseLong).ThenByDescending(t => Size(t.K).x * Size(t.K).y).ToList())
            if (SciStow.Store(t, hls)) n++;
        Log.Info($"science: '{hls.Id}' had no cabinets: fitted again, {n} things put back in them");
    }

    private static void GiveKit(Vehicle hls)
    {
        Kits.Add(hls.Id);
        SciStow.Layout(hls);
        int n = 0, cased = 0, loose = 0;
        var leftovers = new List<Thing>();
        Things.Add(new Thing { Id = _nextId++, K = Kind.Cart, W = Where.Deck, Host = hls.Id, Local = CartHome, Yaw = 0 });
        n++;
        // each instrument in its case, the cases (and the boxes, the cask, the small things) in the cabinets' compartments: big ones first
        var toStore = new List<Thing>();
        foreach (KindDef d in All)
        {
            if (d.K == Kind.Cart || IsCase(d.K)) continue;
            for (int i = 0; i < d.Stock; i++)
            {
                var t = new Thing { Id = _nextId++, K = d.K, W = Where.Locker, Host = hls.Id, Number = i + 1 };
                if (d.K == Kind.Battery) t.ChargeJ = BatteryJ;
                Things.Add(t);
                n++;
                if (CaseOf(d.K) is Kind ck)
                {
                    var c = new Thing { Id = _nextId++, K = ck, W = Where.Locker, Host = hls.Id, Number = i + 1 };
                    Things.Add(c);
                    t.W = Where.InCase;
                    t.CaseId = c.Id;
                    toStore.Add(c);
                    cased++;
                }
                else toStore.Add(t);
            }
        }
        foreach (Thing t in toStore.OrderByDescending(x => x.K is Kind.CaseTall or Kind.CaseLong).ThenByDescending(x => Size(x.K).x * Size(x.K).y))
            if (!SciStow.Store(t, hls)) { leftovers.Add(t); loose++; }
        int placed = leftovers.Count > 0 ? StowOnDeck(hls, leftovers) : 0;
        Log.Info($"science: the surface science kit is in '{hls.Id}' ({n} things, {cased} instruments in their cases; in the cabinets: {toStore.Count - loose}, on the deck floor: {placed}, nowhere: {loose - placed}; the cart by the elevator)");
    }

    /// <summary>The case a thing is in, open with it inside (or null).</summary>
    public static Thing? Content(Thing box) => Things.FirstOrDefault(x => x.W == Where.InCase && x.CaseId == box.Id);

    /// <summary>A free spot on the lower deck for each big thing, by the walls, its front to the middle: clear of the walls and furniture (HlsDecks's
    /// own rules), the ways (the inner hatch, the ladder, the locker's front, the elevator's cage and its door, the life-support panel) and each other.</summary>
    private static int StowOnDeck(Vehicle hls, List<Thing> items)
    {
        // the stowed cage's middle in the nose frame (or the airlock's middle)
        double cy = 0, cz = 2.6;
        try { if (HlsElevator.CageToNose(hls, new double3(SciFrames.CageFloorX, 0, 0)) is double3 cn && cn.X < SciFrames.Deck0 + 2.5) { cy = cn.Y; cz = cn.Z; } } catch { }
        double hullR = HlsDecks.HullR(SciFrames.Deck0 + 0.5) - 0.12;
        bool Blocked(double y, double z)
        {
            if (y * y + z * z > hullR * hullR) return true;
            if (Math.Abs(y - cy) < 1.55 && z > cz - 1.25) return true;                                   // the cage, its ramps, the way to the outer door
            if (y > 0.65 && y < 2.35 && z > -1.6 && z < 2.1) return true;                                // through the inner hatch
            if (Seg(y, z, 1.5, 0.5, 0.0, -0.9) < 0.75) return true;                                      // hatch to ladder
            if (Math.Sqrt(y * y + (z + 1.0) * (z + 1.0)) < 1.0) return true;                              // the ladder's foot
            if (y > LockerY0 - 0.2 && y < LockerY1 + 0.2 && z > 0.6 && z < LockerZ1 + 0.75) return true;    // the locker and its front
            if (Math.Sqrt((y + 3.7) * (y + 3.7) + z * z) < 1.0) return true;                               // the life-support station
            if (Math.Abs(y - CartHome.Y) < 0.75 && Math.Abs(z - CartHome.Z) < 0.95) return true;          // the cart's place
            return false;
        }
        var spots = new List<(double y, double z, double r)>();
        var cands = new List<(double y, double z)>();
        for (double y = -4.3; y <= 4.3; y += 0.1)
            for (double z = -4.3; z <= 4.3; z += 0.1)
                if (!Blocked(y, z) && HlsDecks.Free(SciFrames.Deck0, y, z)) cands.Add((y, z));
        cands.Sort((a, b) => (b.y * b.y + b.z * b.z).CompareTo(a.y * a.y + a.z * a.z));       // by the walls first
        var set = new HashSet<(int, int)>(cands.Select(c => ((int)Math.Round(c.y * 10), (int)Math.Round(c.z * 10))));
        bool FreeCell(double y, double z) => set.Contains(((int)Math.Round(y * 10), (int)Math.Round(z * 10)));
        int placed = 0;
        foreach (Thing t in items.OrderByDescending(x => Math.Max(Size(x.K).x, Size(x.K).y)))
        {
            var (sx, sy, _) = Size(t.K);
            double r = 0.5 * Math.Max(sx, sy) * KS + 0.04;
            double inner = Math.Max(0, r - 0.28);                // HlsDecks's free cells already keep a kitten's 0.28 m off
            foreach (var (y, z) in cands)
            {
                bool ok = spots.All(o => (o.y - y) * (o.y - y) + (o.z - z) * (o.z - z) > (o.r + r + 0.22) * (o.r + r + 0.22));
                if (!ok) continue;
                for (int k = 0; k < 8 && ok && inner > 0.05; k++)
                {
                    double a = k * Math.PI / 4;
                    ok = FreeCell(y + inner * Math.Cos(a), z + inner * Math.Sin(a));
                }
                if (!ok) continue;
                t.W = Where.Deck;
                t.Tip = SciPlace.DefaultTip(t.K);
                t.Local = new double3(SciFrames.Deck0, y, z);
                t.Yaw = Math.Atan2(-y, -z);                           // its front to the middle of the deck
                spots.Add((y, z, r));
                placed++;
                break;
            }
        }
        return placed;
    }

    private static double Seg(double py, double pz, double ay, double az, double by, double bz)
    {
        double dy = by - ay, dz = bz - az, l2 = dy * dy + dz * dz;
        double u = Math.Clamp(((py - ay) * dy + (pz - az) * dz) / l2, 0, 1);
        double ey = ay + u * dy - py, ez = az + u * dz - pz;
        return Math.Sqrt(ey * ey + ez * ez);
    }

    /// <summary>The things standing on HLS decks as discs (y, z, radius) for the kittens' and the cart's collisions (refreshed each frame).</summary>
    public static readonly List<(double y, double z, double r, string host, int id, double h0)> DeckDiscs = new();

    private static void RefreshDeckDiscs()
    {
        DeckDiscs.Clear();
        foreach (Thing t in Things)
        {
            if (t.W != Where.Deck || t.K == Kind.Cart || !SciPlace.Solid(t)) continue;
            DeckDiscs.Add((t.Local.Y, t.Local.Z, SciPlace.DiscR(t), t.Host, t.Id, t.Local.X));
        }
    }

    // ------------------------------------------------------------------ moves
    public static void Take(Thing t, KittenEva k)
    {
        t.W = Where.Held;
        t.Holder = k.Id;
        t.CartId = -1;
        t.Tip = SciPlace.DefaultTip(t.K);
        if (SciLamp.Is(t)) SciLamp.Fold(t);
        if (t.K == Kind.Air) SciAir.Drop(t);
        DropCables(t, "you picked it up");
    }

    /// <summary>A thing that was not in the kit (a core, a bottle): made on the ground there, to be taken.</summary>
    public static Thing Make(Kind k, Celestial body, double3 ccf, int number)
    {
        var t = new Thing { Id = _nextId++, K = k, Number = number, Bright = 1 };
        Things.Add(t);
        PutOnGround(t, body, ccf, 0);
        return t;
    }

    public static void PutOnGround(Thing t, Celestial body, double3 ccf, double yaw)
    {
        t.W = Where.Ground;
        t.Holder = "";
        t.Body = body.Id;
        t.At = SciFrames.Ground(body, ccf);
        t.Yaw = yaw;
        t.CartId = -1;
        t.LastAt = t.At;
    }

    public static bool PutOnCart(Thing t, Thing cart)
    {
        if (!SciCart.Fits(cart, t)) return false;
        t.W = Where.Cart;
        t.CartId = cart.Id;
        t.Holder = "";
        return true;
    }

    public static void PutInLocker(Thing t, Vehicle hls, int slot)
    {
        t.W = Where.Locker;
        t.Host = hls.Id;
        t.Slot = slot;
        t.Holder = "";
        t.CartId = -1;
    }

    public static void PutOnDeck(Thing t, Vehicle hls, double y, double z, double yaw)
    {
        t.W = Where.Deck;
        t.Host = hls.Id;
        t.Holder = "";
        t.CartId = -1;
        t.Local = new double3(SciFrames.Deck0, y, z);
        t.Yaw = yaw;
    }

    public static void PutOnCage(Thing t, Vehicle hls, double3 local)
    {
        t.W = Where.Cage;
        t.Host = hls.Id;
        t.Holder = "";
        t.Local = local;
        t.CartId = -1;
    }

    /// <summary>Turn a thing standing on the ground to face a yaw with its front (-Y): its cables' ends follow its sockets.</summary>
    public static void TurnFront(Thing t, double frontYaw)
    {
        t.Yaw = frontYaw + Math.PI;
        foreach (Cable c in Cables)
        {
            if (c.A == t.Id && c.Pts.Count > 0) c.Pts[0] = SciPorts.Foot(t, t.K == Kind.Station ? c.Port : -1);
            if (c.B == t.Id && c.Pts.Count > 0) c.Pts[^1] = SciPorts.Foot(t, t.K == Kind.Station ? c.Port : -1);
        }
    }

    /// <summary>A thing moved from where it was wired: its cables come out (the cable stays on the ground, unplugged at that end).</summary>
    public static void DropCables(Thing t, string why)
    {
        int n = Cables.RemoveAll(c => c.B >= 0 && (c.A == t.Id || c.B == t.Id));
        if (n > 0) Say($"{SciCatalog.Of(t.K).Name}: {n} cable(s) disconnected ({why})");
        t.Powered = false;
    }

    // ------------------------------------------------------------------ cables
    public static void StartCable(KittenEva k, Thing reel, Thing from)
    {
        if (reel.ReelLeft < 1) { Say("The reel is empty: take another from the science cabinets."); return; }
        var (feet, _) = SciFrames.KittenCcf(k);
        var c = new Cable { Id = _nextCable++, A = from.Id, Reel = reel.Id, Holder = k.Id, Body = from.Body };
        if (from.K == Kind.Station)
        {
            c.Port = SciPorts.FreeStationPort(from, Kind.Station);
            if (c.Port < 0) { Say("The central station has no free sockets left."); return; }
        }
        c.Pts.Add(SciPorts.Foot(from, c.Port));
        c.Pts.Add(feet);
        Cables.Add(c);
        Say($"Cable plugged into {SciCatalog.Of(from.K).Name}: walk to the other device paying it out ({reel.ReelLeft:0} m on the reel).");
    }

    public static void EndCable(Cable c, Thing to)
    {
        if (to.K == Kind.Station)
        {
            Thing? other = ById(c.A);
            c.Port = SciPorts.FreeStationPort(to, other?.K ?? Kind.Seismo);
            if (c.Port < 0) { Say("The central station has no free sockets left."); return; }
        }
        c.B = to.Id;
        c.Holder = "";
        c.Pts.Add(SciPorts.Foot(to, to.K == Kind.Station ? c.Port : -1));
        c.Length = 0;
        for (int i = 1; i < c.Pts.Count; i++) c.Length += (c.Pts[i] - c.Pts[i - 1]).Length();
        Thing? a = ById(c.A);
        Say($"Cable connected: {(a != null ? SciCatalog.Of(a.K).Name : "?")} - {SciCatalog.Of(to.K).Name} ({c.Length:0.0} m).");
    }

    public static void CancelCable(Cable c)
    {
        Cables.Remove(c);
        if (ById(c.Reel) is Thing r)
        {
            double len = 0;
            for (int i = 1; i < c.Pts.Count; i++) len += (c.Pts[i] - c.Pts[i - 1]).Length();
            r.ReelLeft = Math.Min(ReelM, r.ReelLeft + len);
        }
        Say("Cable wound back on the reel.");
    }

    /// <summary>The cable being laid follows the kitten: a point every 0.4 m of the way it walks, off the reel.</summary>
    private static void PayOut(KittenEva k, Cable c)
    {
        if (k.Parent is not Celestial body) return;
        var (feet, _) = SciFrames.KittenCcf(k);
        double3 g = SciFrames.Ground(body, feet);
        double3 last = c.Pts[^2];
        double d = (g - last).Length();
        c.Pts[^1] = g;
        if (d < 0.4) return;
        Thing? reel = ById(c.Reel);
        if (reel == null || reel.W != Where.Held || reel.Holder != k.Id) { CancelCable(c); return; }
        if (reel.ReelLeft < d)
        {
            Say("The reel has run out of cable: go back or cancel the cable.");
            return;
        }
        reel.ReelLeft -= d;
        c.Pts.Add(g);
    }

    // ------------------------------------------------------------------ rocks
    /// <summary>The stones lie on the whole ground, in tiles of 80 m with five each: always the same ones in a place, for whoever comes by, and wherever that is. (Until 433 they lay round the middle of a cell
    /// of 0.004 rad: up to 9 km from the rover on Mars, so the tongs had nothing to pick up.)</summary>
    public const double StoneTile = 80, StoneReach = 165;
    private const int PerTile = 5;
    public static List<RockSpot> RocksNear(Celestial body, double3 ccf) => StonesAt(body.Id, body.MeanRadius, ccf, p => SciFrames.Ground(body, p));

    internal static List<RockSpot> StonesAt(string body, double radius, double3 ccf, Func<double3, double3> ground)
    {
        double3 up = double3.Normalize(ccf);
        double lat = Math.Asin(Math.Clamp(up.Z, -1, 1)), lon = Math.Atan2(up.Y, up.X);
        int rows = Math.Max(4, (int)Math.Round(Math.PI * radius / StoneTile));
        int Cols(int r) => Math.Max(1, (int)Math.Round(2 * Math.PI * Math.Cos(((r + 0.5) / rows - 0.5) * Math.PI) * radius / StoneTile));
        int Row(double la) => Math.Clamp((int)((la / Math.PI + 0.5) * rows), 0, rows - 1);
        int row = Row(lat), col = Math.Clamp((int)((lon / (2 * Math.PI) + 0.5) * Cols(row)), 0, Cols(row) - 1);
        string here = $"{body}:near:{row}:{col}";
        if (Rocks.TryGetValue(here, out var list)) return list;
        if (Rocks.Count > 1500) Rocks.Clear();               // a long drive: what lies behind is laid again when they come back
        list = new List<RockSpot>();
        for (int r = Math.Max(0, row - 3); r <= Math.Min(rows - 1, row + 3); r++)
        {
            int n = Cols(r), mid = (int)((lon / (2 * Math.PI) + 0.5) * n), k = n <= 24 ? n / 2 : 3;
            for (int q = mid - k; q <= mid + k; q++)
            {
                int c = ((q % n) + n) % n;
                if (q > mid - k && n <= 2 * k && c == (((mid - k) % n) + n) % n) continue;         // round a pole: a row with few tiles, each once
                string key = $"{body}:t:{r}:{c}";
                if (!Rocks.TryGetValue(key, out var tile)) Rocks[key] = tile = Tile(key, body, r, c, rows, n, radius, ground);
                list.AddRange(tile);
            }
        }
        return Rocks[here] = list;
    }

    private static List<RockSpot> Tile(string key, string body, int r, int c, int rows, int cols, double radius, Func<double3, double3> ground)
    {
        var tile = new List<RockSpot>();
        var rnd = new Random(unchecked(r * 73856093 ^ c * 19349663));
        bool mars = body == "Mars";
        for (int i = 0; i < PerTile; i++)
        {
            double la = ((r + rnd.NextDouble()) / rows - 0.5) * Math.PI, lo = ((c + rnd.NextDouble()) / cols - 0.5) * 2 * Math.PI, u = rnd.NextDouble();
            bool polar = Math.Abs(la) > 80 * Math.PI / 180;
            // Mars: lava plains and what the impacts welded; its ice is just under the soil from the middle latitudes on, so now and then a lump lies about
            Rock kind = mars ? Math.Abs(la) > 35 * Math.PI / 180 && u < 0.08 ? Rock.Ice : u < 0.36 ? Rock.Breccia : Rock.Basalt
                : polar && u < 0.10 ? Rock.Ice : u < 0.16 ? Rock.Glass : u < 0.45 ? Rock.Breccia : u < 0.80 ? Rock.Anorthosite : Rock.Basalt;
            double3 p = new double3(Math.Cos(la) * Math.Cos(lo), Math.Cos(la) * Math.Sin(lo), Math.Sin(la)) * radius;
            tile.Add(new RockSpot { Key = $"{key}:{i}", R = kind, At = ground(p), Yaw = rnd.NextDouble() * 6.28, Scale = 0.6 + rnd.NextDouble() * 0.9 });
        }
        return tile;
    }

    /// <summary>The stones that can be seen and picked up from a ship or a rover: those not taken, and not under a ship nor under what has been built.</summary>
    public static IEnumerable<RockSpot> Stones(Celestial body, Vehicle host)
    {
        double3 c = SciFrames.Ccf(host);
        bool ship = !Rover.RoverOps.Is(host);
        foreach (RockSpot r in RocksNear(body, c))
        {
            double d = (r.At - c).Length();
            if (d > StoneReach || ship && d < StoneReach && SideM(r.At, c) < 11 || TakenRocks.Contains(r.Key) || Buried(body, r)) continue;
            yield return r;
        }
    }

    /// <summary>How far to the side of a point (a ship's place is high over its feet).</summary>
    private static double SideM(double3 at, double3 c) { double3 up = double3.Normalize(c), d = at - c; return (d - up * double3.Dot(d, up)).Length(); }

    private static bool Buried(Celestial body, RockSpot r)
    {
        long now = Environment.TickCount64;
        if (now < r.LookAt) return r.Under;
        r.LookAt = now + 3000 + (r.Key.GetHashCode() & 1023);
        r.Under = false;
        foreach (Base.BaseWorld.Site s in Base.BaseWorld.Sites)
        {
            if (s.Kind == "pipe" || s.Body != body.Id) continue;
            bool zone = s.Kind == "zone";
            double hx = zone ? s.ZoneHx : s.Bp.PadHalf.X, hy = zone ? s.ZoneHy : s.Bp.PadHalf.Y;
            double rad = Math.Sqrt(hx * hx + hy * hy) + (zone ? 0 : Math.Abs(s.Bp.PadCentre.X) + Math.Abs(s.Bp.PadCentre.Y) + (s.Bp.HasPad ? Base.BaseWorld.Berm(s) : 0)) + 0.5;
            if ((s.Origin - r.At).Length() < rad) { r.Under = true; break; }
        }
        return r.Under;
    }

    public static Sample NewSample(Rock r, double kg, Celestial body, double3 at, double doc, string holder)
    {
        var s = new Sample { No = _nextSample++, Type = r, Kg = kg, Body = body.Id, At = at, Doc = doc, Holder = holder, TakenAt = KsaBridge.Now };
        Samples.Add(s);
        return s;
    }

    // ------------------------------------------------------------------ every frame
    private static double _simT = double.NaN;

    private static readonly HashSet<string> _lampsGiven = new();

    public static void FrameUpdate()
    {
        if (Universe.CurrentSystem == null) return;
        // a kit for every HLS (its airlock, its locker)
        long ms = Environment.TickCount64;
        foreach (Vehicle v in Program.VehiclesInFrame)
        {
            if (v.IsDisposed || v is KittenEva || !HlsAirlock.Has(v)) continue;
            if (!Kits.Contains(v.Id))
            {
                if (KitLeftBehind(v, ms) is string old) MoveKit(old, v); else GiveKit(v);
            }
            else if (SciStow.Cabinets.TryGetValue(v.Id, out var cabs) && cabs.Count == 0 && _relaid.Add(v.Id)) Relay(v);
            // a kit from before the work lights (12-16), and the second half of a new one
            if (Kits.Contains(v.Id) && !Things.Any(t => t.K == Kind.Air && t.Host == v.Id) && _lampsGiven.Add(v.Id))
                SciLamp.Give(v, (kind, no) => { var t = new Thing { Id = _nextId++, K = kind, W = Where.Locker, Slot = -1, Host = v.Id, Number = no }; Things.Add(t); return t; }, StowOnDeck);
            _kitSeen[v.Id] = ms;
        }
        RefreshDeckDiscs();
        SciStow.Animate(Math.Clamp(Brutal.ImGuiApi.ImGui.GetIO().DeltaTime, 0, 0.1));
        SciLamp.Animate(Math.Clamp(Brutal.ImGuiApi.ImGui.GetIO().DeltaTime, 0, 0.1));
        SciAir.Update(Math.Clamp(Brutal.ImGuiApi.ImGui.GetIO().DeltaTime, 0, 0.1));
        foreach (Thing t in Things.Where(x => x.W == Where.Locker && x.Slot < 0).ToList())
            foreach (Vehicle v in Program.VehiclesInFrame)
                if (v.Id == t.Host && SciStow.Cabinets.ContainsKey(v.Id)) { if (!SciStow.Store(t, v)) { t.W = Where.Deck; t.Local = CartHome + new double3(0, 0.3, -0.6); } break; }
        if (Program.ControlledVehicle is KittenEva k)
        {
            if (Laying(k.Id) is Cable c) PayOut(k, c);
            SciCart.Follow(k);
        }
        double now = KsaBridge.Now;
        if (double.IsNaN(_simT) || now < _simT) _simT = now;
        double dt = now - _simT;
        if (dt >= 1.0)
        {
            _simT = now;
            try { Simulate(Math.Min(dt, 30 * 86400)); SciLamp.Step(Math.Min(dt, 30 * 86400)); } catch (Exception ex) { Log.Debug($"science sim: {ex.Message}"); }
        }
    }

    // ------------------------------------------------------------------ power and data
    public sealed class Net
    {
        public Thing Station = null!;     // the central station, or (HasStation false) the first thing of a power-only network
        public bool HasStation = true;
        public List<Thing> Members = new();
        public double GenW, LoadW, StoreJ, CapJ;
        public bool Live;
        public double EarthEl = double.NaN;
    }

    public static readonly List<Net> Nets = new();

    private static IEnumerable<Thing> Neighbours(Thing t)
    {
        foreach (Cable c in Cables)
        {
            if (c.B < 0) continue;
            if (c.A == t.Id && ById(c.B) is Thing b) yield return b;
            else if (c.B == t.Id && ById(c.A) is Thing a) yield return a;
        }
    }

    public static Celestial? BodyById(string id) =>
        Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(id, out Astronomical? a) ? a as Celestial : null;

    public static Celestial? BodyOf(Thing t) => t.W == Where.Ground ? BodyById(t.Body) : null;

    /// <summary>How well a sun-facing thing faces the Sun now (0-1): above the horizon and turned toward it.</summary>
    public static double SunOn(Thing t)
    {
        if (BodyOf(t) is not Celestial b || SciFrames.Sky(b, t.At, "Sol") is not var (el, yaw)) return 0;
        if (el < -0.005) return 0;
        return Math.Max(0, Math.Cos(yaw - t.AimYaw)) * Math.Min(1, 0.3 + el / 0.1);
    }

    public static double EarthEl(Thing t) => BodyOf(t) is Celestial b && SciFrames.Sky(b, t.At, "Earth") is var (el, _) ? el : double.NaN;

    private static void Simulate(double dt)
    {
        double hours = dt / 3600;
        SciLedger.PayMissions();
        foreach (Thing t in Things) { t.Powered = false; t.Linked = false; }
        Nets.Clear();
        var seen = new HashSet<int>();
        foreach (Thing st in Things.Where(x => x.K == Kind.Station && x.W == Where.Ground && x.Deployed))
        {
            if (seen.Contains(st.Id)) continue;
            var net = new Net { Station = st };
            var q = new Queue<Thing>();
            q.Enqueue(st);
            seen.Add(st.Id);
            while (q.Count > 0)
            {
                Thing t = q.Dequeue();
                net.Members.Add(t);
                foreach (Thing nb in Neighbours(t))
                    if (nb.W == Where.Ground && seen.Add(nb.Id)) q.Enqueue(nb);
            }
            Nets.Add(net);
        }
        // (user 12-14: "cableé un RTG con combustible a un par de baterías y máquinas y sale SIN CONEXIÓN": only a station made a network)
        // the rest of the cabled ground things make power-only networks: generators feed batteries and machines; their data waits for a station
        foreach (Thing st in Things.Where(x => x.W == Where.Ground && !seen.Contains(x.Id) && Neighbours(x).Any()).ToList())
        {
            if (seen.Contains(st.Id)) continue;
            var net = new Net { Station = st, HasStation = false };
            var q = new Queue<Thing>();
            q.Enqueue(st);
            seen.Add(st.Id);
            while (q.Count > 0)
            {
                Thing t = q.Dequeue();
                net.Members.Add(t);
                foreach (Thing nb in Neighbours(t))
                    if (nb.W == Where.Ground && seen.Add(nb.Id)) q.Enqueue(nb);
            }
            Nets.Add(net);
        }
        double now = KsaBridge.Now;
        foreach (Net net in Nets)
        {
            double gen = 0, load = net.HasStation ? StationW : 0;
            var bats = new List<Thing>();
            foreach (Thing t in net.Members)
            {
                switch (t.K)
                {
                    case Kind.Rtg when t.Fuelled: gen += RtgW * Math.Clamp((now - t.FuelledAt) / RtgWarmS, 0, 1); break;
                    case Kind.Solar when t.Deployed: gen += SolarW * t.Quality * SunOn(t); break;
                    case Kind.Battery: bats.Add(t); break;
                    case Kind.Lamp: case Kind.Flood: load += SciLamp.LoadW(t); break;
                    case Kind.HeatFlow when t.Deployed && t.Holes.Count == 0: break;
                    case Kind.Leaf when t.Deployed && t.Water <= 0: load += 3; break;
                    default:
                        if (t.Deployed || t.K == Kind.LdaBox || t.K == Kind.HeatFlow) load += SciCatalog.Of(t.K).PowerW;
                        break;
                }
            }
            double net0 = (gen - load) * dt;
            double cap = bats.Count * BatteryJ, store = bats.Sum(b => b.ChargeJ);
            bool live;
            if (net0 >= 0) { store = Math.Min(cap, store + net0); live = true; }
            else if (store >= -net0) { store += net0; live = true; }
            else { store = 0; live = false; }
            foreach (Thing b in bats) b.ChargeJ = cap > 0 ? store * BatteryJ / cap : 0;
            net.GenW = gen; net.LoadW = load; net.StoreJ = store; net.CapJ = cap; net.Live = live && (gen > 0 || store > 0);
            net.EarthEl = net.HasStation ? EarthEl(net.Station) : double.NaN;
            if (!net.Live) continue;
            double made = 0;
            foreach (Thing t in net.Members)
            {
                t.Powered = true;
                t.Linked = net.HasStation;
                if (!t.Deployed && t.K != Kind.HeatFlow) continue;
                double rate = SciCatalog.Of(t.K).PtsPerHour * t.Quality;
                switch (t.K)
                {
                    case Kind.HeatFlow: rate = SciCatalog.Of(t.K).PtsPerHour * Math.Min(1, t.Holes.Count / 2.0) * (t.Holes.Count > 0 ? 1 : 0); break;
                    case Kind.Magneto: rate *= t.Calibrated ? 1 : 0.25; break;
                    case Kind.SolarWind: rate *= 0.15 + 0.85 * SunOn(t); break;
                    case Kind.Dust: t.Dust += hours * 0.0004; break;
                    case Kind.Leaf:
                        if (t.Water <= 0) rate = 0;
                        else
                        {
                            t.Water = Math.Max(0, t.Water - dt / (5 * 86400));
                            t.Growth = Math.Min(1, t.Growth + dt / (7 * 86400));
                            if (t.Growth >= 1) rate *= 0.3;
                        }
                        break;
                }
                if (rate <= 0) continue;
                t.Data += rate * hours;
                t.Hours += hours;
                made += rate * hours;
            }
            // the station sends what it gathered while the Earth is over the horizon and its dish is on it
            if (made > 0 && net.HasStation)
            {
                bool earth = !double.IsNaN(net.EarthEl) && net.EarthEl > -0.003;
                double sent = earth ? made * (0.5 + 0.5 * net.Station.Quality) : 0;
                net.Station.Data += sent;
                SciLedger.Add(sent, "data from the station");
            }
        }
        // the reflector: lasers from the Earth bounce off it whenever the Earth sees it
        foreach (Thing r in Things.Where(x => x.K == Kind.Retro && x.W == Where.Ground && x.Deployed))
        {
            double el = EarthEl(r);
            if (double.IsNaN(el) || el < 0) continue;
            double pts = SciCatalog.Of(Kind.Retro).PtsPerHour * r.Quality * hours;
            r.Data += pts;
            r.Hours += hours;
            SciLedger.Add(pts, "laser measurements of the retroreflector");
        }
        // the magnetometer calibrates while nobody stands near it
        foreach (Thing m in Things.Where(x => x.K == Kind.Magneto && x.W == Where.Ground && x.Deployed && !x.Calibrated && x.CalibS > 0))
        {
            if (NearestKittenM(m) > 15) m.CalibS -= dt;
            if (m.CalibS <= 0) { m.Calibrated = true; Say("Magnetometer calibrated: it is measuring the Moon's magnetic field."); }
        }
        // icy samples out of the cold box sublimate
        foreach (Sample s in Samples.Where(x => x.Type == Rock.Ice && !x.Returned))
        {
            Thing? box = s.Box >= 0 ? ById(s.Box) : null;
            if (box == null || box.K != Kind.ColdBox) s.WarmS += dt;
        }
        CheckReturned();
    }

    public static double NearestKittenM(Thing t)
    {
        double best = 1e9;
        if (BodyOf(t) is not Celestial b) return best;
        foreach (Vehicle v in Program.VehiclesInFrame)
            if (v is KittenEva k && k.Parent == b) best = Math.Min(best, (SciFrames.Ccf(k) - t.At).Length());
        return best;
    }

    /// <summary>Sample boxes in an HLS's locker in the Earth's sphere: the samples are home.</summary>
    private static void CheckReturned()
    {
        foreach (Thing box in Things.Where(x => (x.K == Kind.SampleBox || x.K == Kind.ColdBox) && x.W == Where.Locker && x.Samples.Count > 0))
        {
            Vehicle? hls = null;
            foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>()) if (v.Id == box.Host) { hls = v; break; }
            if (hls == null || hls.Orbit.Parent is not Celestial c || c.Id != "Earth") continue;
            double total = 0, kg = 0;
            foreach (int id in box.Samples)
            {
                Sample? s = Samples.FirstOrDefault(x => x.No == id);
                if (s == null || s.Returned) continue;
                double keep = s.Type == Rock.Ice ? Math.Clamp(1 - s.WarmS / (6 * 3600), 0.15, 1) : 1;
                s.Pts = s.Kg * SciCatalog.PtsPerKg(s.Type) * (0.6 + 0.4 * s.Doc) * keep;
                s.Returned = true;
                total += s.Pts;
                kg += s.Kg;
            }
            if (kg > 0)
            {
                SciLedger.Add(total, $"samples on Earth ({kg:0.00} kg)");
                SciLedger.ReturnedKg += kg;
                Say($"Samples on Earth! {kg:0.00} kg from box {box.Number}: {total:0} science points.");
            }
        }
    }

    // ------------------------------------------------------------------ save
    public sealed class Saved
    {
        public List<double[]> Things { get; set; } = new();
        public List<string[]> ThingText { get; set; } = new();
        public List<double[][]> ThingLists { get; set; } = new();
        public List<int[]> ThingSamples { get; set; } = new();
        public List<double[]> Samples { get; set; } = new();
        public List<string> SampleText { get; set; } = new();
        public List<double[]> Cables { get; set; } = new();
        public List<string> CableBody { get; set; } = new();
        public List<double[][]> CablePts { get; set; } = new();
        public List<string> Kits { get; set; } = new();
        public List<string> Taken { get; set; } = new();
        public SciLedger.Saved? Ledger { get; set; }
        public List<double[]>? Cabs { get; set; }
        public List<string>? CabHosts { get; set; }
    }

    private static double[] A(double3 v) => new[] { v.X, v.Y, v.Z };
    private static double3 V(double[] a) => new(a[0], a[1], a[2]);
    private static double B(bool b) => b ? 1 : 0;

    public static Saved Save()
    {
        var s = new Saved { Kits = Kits.ToList(), Taken = TakenRocks.ToList(), Ledger = SciLedger.Save() };
        s.Cabs = SciStow.Save(out var cabHosts);
        s.CabHosts = cabHosts;
        foreach (Thing t in Things)
        {
            s.Things.Add(new[] { t.Id, (double)(int)t.K, (int)t.W, t.CartId, t.At.X, t.At.Y, t.At.Z, t.Yaw, t.Local.X, t.Local.Y, t.Local.Z, B(t.Deployed), t.Quality,
                t.AimYaw, B(t.Fuelled), t.FuelledAt, B(t.CaskEmpty), t.ChargeJ, t.Data, t.Hours, t.Water, t.Growth, t.Depth, B(t.InGround), B(t.Calibrated), t.CalibS,
                t.Number, t.ReelLeft, t.Dust, t.AimEl, t.Slot, t.CaseId, B(t.Open), t.Tip, B(t.Lit), t.Bright, t.O2, t.H2O, t.Co2 });
            s.ThingText.Add(new[] { t.Host, t.Holder, t.Body });
            s.ThingLists.Add(new[] { t.Holes.SelectMany(A).ToArray(), t.Spots.SelectMany(A).ToArray() });
            s.ThingSamples.Add(t.Samples.ToArray());
        }
        foreach (Sample x in Samples)
        {
            s.Samples.Add(new[] { x.No, (double)(int)x.Type, x.Kg, x.At.X, x.At.Y, x.At.Z, x.Doc, x.Box, B(x.Returned), x.Pts, x.WarmS, x.TakenAt });
            s.SampleText.Add(x.Body + "|" + x.Holder);
        }
        foreach (Cable c in Cables.Where(c => c.B >= 0))
        {
            s.Cables.Add(new double[] { c.Id, c.A, c.B, c.Reel, c.Length, c.Port });
            s.CableBody.Add(c.Body);
            s.CablePts.Add(c.Pts.Select(A).ToArray());
        }
        return s;
    }

    private static List<double3> Triples(double[] a) { var l = new List<double3>(); for (int i = 0; i + 2 < a.Length; i += 3) l.Add(new double3(a[i], a[i + 1], a[i + 2])); return l; }

    public static void ResetForLoad()
    {
        Things.Clear(); Samples.Clear(); Cables.Clear(); Kits.Clear(); TakenRocks.Clear(); Rocks.Clear(); Nets.Clear(); SciStow.Cabinets.Clear(); _kitSeen.Clear(); _relaid.Clear(); _lampsGiven.Clear(); SciAir.Clear();
        _nextId = _nextSample = _nextCable = 1;
        _simT = double.NaN;
        SciLedger.Reset();
    }

    public static void Load(Saved? s)
    {
        if (s == null) return;
        try
        {
            foreach (string k in s.Kits) Kits.Add(k);
            foreach (string k in s.Taken) TakenRocks.Add(k);
            for (int i = 0; i < s.Things.Count; i++)
            {
                double[] r = s.Things[i];
                var t = new Thing
                {
                    Id = (int)r[0], K = (Kind)(int)r[1], W = (Where)(int)r[2], CartId = (int)r[3], At = new double3(r[4], r[5], r[6]), Yaw = r[7],
                    Local = new double3(r[8], r[9], r[10]), Deployed = r[11] > 0, Quality = r[12], AimYaw = r[13], Fuelled = r[14] > 0, FuelledAt = r[15],
                    CaskEmpty = r[16] > 0, ChargeJ = r[17], Data = r[18], Hours = r[19], Water = r[20], Growth = r[21], Depth = r[22], InGround = r[23] > 0,
                    Calibrated = r[24] > 0, CalibS = r[25], Number = (int)r[26], ReelLeft = r[27], Dust = r[28], AimEl = r.Length > 29 ? r[29] : 0, Slot = r.Length > 30 ? (int)r[30] : -1, CaseId = r.Length > 31 ? (int)r[31] : -1, Open = r.Length > 32 && r[32] > 0,
                };
                string[] tx = s.ThingText[i];
                t.Host = tx[0]; t.Holder = tx[1]; t.Body = tx[2];
                t.Holes = Triples(s.ThingLists[i][0]);
                t.Spots = Triples(s.ThingLists[i][1]);
                t.Samples = s.ThingSamples[i].ToList();
                t.LastAt = t.At;
                t.LidT = t.Open ? 1 : 0;
                t.Tip = r.Length > 33 ? (int)r[33] : SciPlace.DefaultTip(t.K);
                t.Lit = r.Length > 34 && r[34] > 0;
                t.Bright = r.Length > 35 ? (int)r[35] : 1;
                t.MastT = t.Deployed ? 1 : 0;
                t.LitT = t.StandT = 100;
                if (r.Length > 38) { t.O2 = r[36]; t.H2O = r[37]; t.Co2 = r[38]; }
                // what a kitten was holding when the game was saved goes back where it can be found: at its feet is unknown now, so in its HLS's locker
                if (t.W == Where.Held && t.Host.Length == 0 && t.Body.Length > 0) t.W = Where.Ground;            // it never was in a locker: where it was made (12-23)
                if (t.W == Where.Held && t.K != Kind.Cart) { t.W = Where.Locker; t.Slot = -1; }
                if (t.W == Where.Held && t.K == Kind.Cart) t.W = Where.Deck;
                Things.Add(t);
                _nextId = Math.Max(_nextId, t.Id + 1);
            }
            for (int i = 0; i < s.Samples.Count; i++)
            {
                double[] r = s.Samples[i];
                string[] tx = s.SampleText[i].Split('|');
                var x = new Sample
                {
                    No = (int)r[0], Type = (Rock)(int)r[1], Kg = r[2], At = new double3(r[3], r[4], r[5]), Doc = r[6], Box = (int)r[7], Returned = r[8] > 0, Pts = r[9],
                    WarmS = r[10], TakenAt = r[11], Body = tx[0], Holder = tx.Length > 1 ? tx[1] : "",
                };
                Samples.Add(x);
                _nextSample = Math.Max(_nextSample, x.No + 1);
            }
            for (int i = 0; i < s.Cables.Count; i++)
            {
                double[] r = s.Cables[i];
                var c = new Cable { Id = (int)r[0], A = (int)r[1], B = (int)r[2], Reel = (int)r[3], Length = r[4], Port = r.Length > 5 ? (int)r[5] : -1, Body = s.CableBody[i], Pts = s.CablePts[i].Select(V).ToList() };
                Cables.Add(c);
                _nextCable = Math.Max(_nextCable, c.Id + 1);
            }
            SciLedger.Load(s.Ledger);
            SciStow.Load(s.Cabs, s.CabHosts);
            Log.Info($"science: back as saved: {Things.Count} things, {Samples.Count} samples, {Cables.Count} cables, {SciLedger.Points:0} science points");
        }
        catch (Exception ex) { Log.Error("science: loading failed", ex); }
    }
}
