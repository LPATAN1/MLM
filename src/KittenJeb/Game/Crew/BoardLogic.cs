using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KittenJeb.Game.GroundCrew;

namespace KittenJeb.Game.Crew;

/// <summary>A place in the tower's own plan: metres to the right, up the plan, and over the tower's foot (tools/crew/arm.py).</summary>
internal readonly record struct P3(double X, double Y, double Z)
{
    public static P3 operator +(P3 a, P3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static P3 operator -(P3 a, P3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static P3 operator *(P3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Len => Math.Sqrt(X * X + Y * Y + Z * Z);
}

/// <summary>What tools/crew/pack.py writes to crew.json: where the arm, the lift and the cars' ways are.</summary>
internal sealed class CrewPlan
{
    public double Floor, Cage0, Ang, Run, Turn, Reach, Lobby;
    public (double X, double Y) C, A, B, H, Cab;
    /// <summary>The hatch's two leaves: their hinge in the sliding part's frame, its axis, which way it opens.</summary>
    public (P3 at, P3 axis, double sign)[] Leaf = Array.Empty<(P3, P3, double)>();
    /// <summary>For each kind of car, its doors and wheels: name to place.</summary>
    public readonly Dictionary<string, Dictionary<string, P3>> Parts = new();
    public sealed class Road { public int Stop; public double Gap; public Pt[] P = Array.Empty<Pt>(); public double[] Z = Array.Empty<double>(), V = Array.Empty<double>(); }
    public Road[] Roads = Array.Empty<Road>();

    /// <summary>The paving over the tower's foot, the lift floor over the room's when it is down (its ramp lies on the floor then), the clip's time there.</summary>
    public const double Paving = 0.055, Rest = 0.083, AtDoor = 16.0;
    public double DownAt => AtDoor + Cage0 - Floor - Rest;

    public static CrewPlan Load(string file)
    {
        using var d = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement r = d.RootElement;
        double N(string k) => r.GetProperty(k).GetDouble();
        static (double, double) Two(JsonElement e) => (e[0].GetDouble(), e[1].GetDouble());
        static P3 Three(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());
        var p = new CrewPlan { Floor = N("FL"), Cage0 = N("CAGE0"), Ang = N("ANG"), Run = N("RUN"), Turn = N("TURN"), Reach = N("R"), Lobby = N("GZ") + 0.022, C = Two(r.GetProperty("C")), A = Two(r.GetProperty("a")), B = Two(r.GetProperty("b")), H = Two(r.GetProperty("H")), Cab = Two(r.GetProperty("cab")) };
        double hs = N("HS");
        p.Leaf = new[] { "hatchL", "hatchR" }.Select(k => r.GetProperty("hinge").GetProperty(k)).Select(h => (Three(h[0]), Three(h[1]), -h[2].GetDouble() * hs)).ToArray();
        foreach (string k in new[] { "truck", "roadster" }) if (r.TryGetProperty(k, out JsonElement t)) p.Parts[k] = t.EnumerateObject().ToDictionary(q => q.Name, q => Three(q.Value));
        p.Roads = r.GetProperty("cars").EnumerateArray().Select(c =>
        {
            var w = c.GetProperty("way").EnumerateArray().ToList();
            var o = new Road { Stop = c.GetProperty("stop").GetInt32(), Gap = c.GetProperty("gap").GetDouble(), P = w.Select(q => new Pt(q[0].GetDouble(), q[1].GetDouble())).ToArray(), Z = w.Select(q => q[2].GetDouble()).ToArray() };
            o.V = Speeds(o.P);
            return o;
        }).ToArray();
        return p;
    }

    /// <summary>How fast a car goes at each metre: the highway, the yard, slower in the bends, and never harder than it can brake.</summary>
    internal static double[] Speeds(Pt[] p)
    {
        int n = p.Length;
        var v = new double[n];
        for (int i = 0; i < n; i++)
        {
            Pt a = p[Math.Max(i - 4, 0)], b = p[i], c = p[Math.Min(i + 4, n - 1)], u = b - a, w = c - b;
            double turn = i == 0 || i == n - 1 ? 0 : Math.Abs(GroundYard.Wrap(w.Head - u.Head)), len = Math.Max((u.Len + w.Len) / 2, 1), r = turn < 1e-4 ? 1e4 : len / turn;
            v[i] = Math.Min(b.E < -150 ? 24 : 9.5, Math.Sqrt(1.7 * r));
        }
        for (int i = n - 2; i >= 0; i--) v[i] = Math.Min(v[i], Math.Sqrt(v[i + 1] * v[i + 1] + 2 * 1.6));
        return v;
    }

    // ------------------------------------------------------------------ the plan and the site
    /// <summary>The mount's part in the plan (HLS_FULL_STACK, both pads).</summary>
    public const double MountX = 19.665, MountY = -26.360, MountUp = 3.904;
    /// <summary>The heading of the plan's X on the site, for a mount's own.</summary>
    public static double PlanHead(double mount) => mount + Math.PI / 2;
    public static Pt ToSite(double e, double n, double mount, double x, double y)
    {
        double h = PlanHead(mount), c = Math.Cos(h), s = Math.Sin(h);
        x -= MountX; y -= MountY;
        return new Pt(e + x * c - y * s, n + x * s + y * c);
    }
    public static (double x, double y) FromSite(double e, double n, double mount, Pt p)
    {
        double h = PlanHead(mount), c = Math.Cos(h), s = Math.Sin(h), a = p.E - e, b = p.N - n;
        return (a * c + b * s + MountX, -a * s + b * c + MountY);
    }

    /// <summary>A place before the ship's airlock: so far out from its axis, so far across.</summary>
    public P3 Out(double p, double q, double z) => new(C.X + A.X * p + B.X * q, C.Y + A.Y * p + B.Y * q, z);
    /// <summary>A place along the arm when it is at the ship.</summary>
    public P3 Along(double x, double y, double z) { double c = Math.Cos(Ang), s = Math.Sin(Ang); return new(H.X + x * c - y * s, H.Y + x * s + y * c, z); }

    /// <summary>The place of a car's middle and where it points, s metres along its way.</summary>
    public static (Pt at, double head, double z, double steer) Pose(Road r, double s)
    {
        const double Half = 1.8175;
        Pt a = On(r, s - Half), b = On(r, s + Half), c = On(r, s + 3 * Half);
        double h = (b - a).Head;
        return ((a + b) * 0.5, h, Height(r, s), Math.Clamp(GroundYard.Wrap((c - b).Head - h), -0.6, 0.6));
    }
    private static Pt On(Road r, double s)
    {
        int n = r.P.Length;
        if (s <= 0) return r.P[0] + (r.P[1] - r.P[0]) * s;
        if (s >= n - 1) return r.P[n - 1] + (r.P[n - 1] - r.P[n - 2]) * (s - n + 1);
        int i = (int)s;
        return r.P[i] + (r.P[i + 1] - r.P[i]) * (s - i);
    }
    private static double Height(Road r, double s) { s = Math.Clamp(s, 0, r.Z.Length - 1.001); int i = (int)s; return r.Z[i] + (r.Z[i + 1] - r.Z[i]) * (s - i); }
}

/// <summary>The access arm of one tower: 1 turned away .. 0 at the ship; 0 in .. 1 run out; 0 shut .. 1 open.</summary>
internal sealed class AccessArm
{
    public double Turn { get; set; } = 1;
    public double Run { get; set; }
    public double Hatch { get; set; }
    public double Speed { get; set; }

    public bool Away => Turn >= 1 && Run <= 0 && Hatch <= 0;
    public bool There => Turn <= 0 && Run >= 1;
    public bool Open => There && Hatch >= 1;

    /// <summary>On: turned in, run out, the hatch open. Off: the hatch shut, run in, and only then turned away: run out it would touch the hull.</summary>
    public void Step(bool on, double dt)
    {
        if (on)
        {
            if (Turn > 0) { if (Hatch > 0) Hatch = Go(Hatch, 0, 0.2, dt); else if (Run > 0) Run = Go(Run, 0, 1 / 11.0, dt); else Turn = Ease(Turn, 0, dt); }
            else if (Run < 1) Run = Go(Run, 1, 1 / 11.0, dt);
            else Hatch = Go(Hatch, 1, 0.2, dt);
        }
        else if (Hatch > 0) Hatch = Go(Hatch, 0, 0.2, dt);
        else if (Run > 0) Run = Go(Run, 0, 1 / 11.0, dt);
        else Turn = Ease(Turn, 1, dt);
    }

    private static double Go(double a, double b, double v, double dt) => a < b ? Math.Min(b, a + v * dt) : Math.Max(b, a - v * dt);
    /// <summary>The chopsticks' carriage (0 at the top, 1 down) has to be up there before the arm may turn in: where a catch leaves them they stand right across its way,
    /// at the top it passes 5.3 m under them however wide they are (tools/crew/lifts.py; user 12-29).</summary>
    public static bool Under(double carriage) => double.IsNaN(carriage) || carriage < 0.004;
    /// <summary>It turns in only under the chopsticks. An arm already in their way (games saved before build 381) stays: somebody may be on it.</summary>
    public bool MayCome(double carriage) => Under(carriage) || Turn < InTheWay;
    public const double InTheWay = 0.45;
    /// <summary>The carriage on its way to the top, dt seconds further, no faster than a machine lifts it.</summary>
    public static double Up(double carriage, ref double v, double dt)
    {
        const double Top = 2.4, Acc = 0.5;
        double left = carriage * ArmsLogic.Travel;
        v = Math.Min(v + Acc * dt, Math.Min(Top, Math.Sqrt(2 * Acc * left) + 0.02));
        return left <= v * dt ? 0 : (left - v * dt) / ArmsLogic.Travel;
    }

    /// <summary>The turn: 40 t of arm, gently away and gently to a stop, some 40 s.</summary>
    private double Ease(double a, double b, double dt)
    {
        const double Top = 1 / 32.0, Acc = 1 / 260.0;
        double left = Math.Abs(b - a), dir = Math.Sign(b - a);
        if (left < 1e-5) { Speed = 0; return b; }
        double want = dir * Math.Min(Top, Math.Sqrt(2 * Acc * left) + 2e-4);
        Speed += Math.Clamp(want - Speed, -2 * Acc * dt, Acc * dt);
        double to = a + Speed * dt;
        if ((b - to) * dir <= 0) { Speed = 0; return b; }
        return Math.Clamp(to, 0, 1);
    }
}

/// <summary>ToHatch and Inside: of games saved before build 378, when they walked on from the airlock; now they are in their seats once the ship's lift is in and its door shut.</summary>
/// <summary>The Off ones: a crew that gets off (user 12-29), after Seated because their numbers are saved.</summary>
internal enum Leg { Car, ToLift, Lift, ToShip, Cage, ToHatch, Inside, Seated, OffCage, OffArm, OffLift, OffWalk, OffCar }

/// <summary>One kitten on the way to its seat.</summary>
internal sealed class Rider
{
    public string Name { get; set; } = "";
    public int Car { get; set; }
    public int Place { get; set; }
    /// <summary>Which corner of the tower's lift is his.</summary>
    public int Spot { get; set; }
    public Leg Leg { get; set; }
    /// <summary>Metres walked of this leg; aboard: seconds.</summary>
    public double S { get; set; }
    public double V { get; set; }
}

internal sealed class CrewCar
{
    /// <summary>Metres along its way, and how fast.</summary>
    public double S { get; set; }
    public double V { get; set; }
    public double Doors { get; set; }
    public bool Leaves { get; set; }
    public bool Gone { get; set; }
}

/// <summary>What the boarding asks of the ship on the mount.</summary>
internal interface IBoardShip
{
    /// <summary>The lift's clip time (0 stowed, 16 at the airlock's door, a second a metre from there), and whether anything of it or of the airlock moves.</summary>
    double Cage { get; }
    bool Moving { get; }
    /// <summary>The lift's floor now: out from the ship's axis, and over the tower's foot.</summary>
    (double Out, double Up) CageAt { get; }
    double GateOut { get; }
    void Deploy();
    void Lower(double clip);
    void Gate(bool open);
    void CycleIn();
    /// <summary>The kitten in a seat of this ship. False: there was none for it.</summary>
    bool Seat(string name);
    /// <summary>The kitten out of its seat. False: it is not in one of this ship.</summary>
    bool Unseat(string name);
}

/// <summary>
/// A crew on its way to its ship (user 12-28): the cars from the highway to the tower's back door, on foot to the lift in the tower, up, along the gallery and the
/// access arm, down into whose end room the ship's own lift comes; it takes them up into the ship, and once the ship's outer door is shut behind it they are in their seats (user 12-29). Then the arm away, before anything else may move.
/// Two Roadsters drive ahead of the crew's Cybertrucks; all of them leave the pad when the crew is inside the tower. Each has a driver of its own, never one of the crew.
/// No KSA in here (bench: tools/starfactory/GroundBench).
/// </summary>
internal sealed class BoardJob
{
    public int Pad { get; set; }
    public string Ship { get; set; } = "";
    /// <summary>"truck" or "roadster", one for each car.</summary>
    public List<string> Kinds { get; set; } = new();
    public List<CrewCar> Cars { get; set; } = new();
    /// <summary>How many of the cars drive ahead with nobody of the crew in them (0 in games saved before build 378).</summary>
    public int Escort { get; set; }
    public List<Rider> Riders { get; set; } = new();
    /// <summary>Which kittens drive: any number, a car's driver is picked with it (CrewSite).</summary>
    public int Drivers { get; set; }
    /// <summary>The lift in the tower: its floor over the tower's foot.</summary>
    public double Cabin { get; set; } = -1;
    public double CabinV { get; set; }
    /// <summary>The propellant comes once they are all in and the arm is away.</summary>
    public bool FillAfter { get; set; }
    public bool Skip { get; set; }
    /// <summary>Up there the last in goes out first: from then on he is the first of the file.</summary>
    public bool Turned { get; set; }
    /// <summary>The other way round: out of the ship, down the tower and away in the cars (user 12-29: a launch called off, or because they want them down).</summary>
    public bool Leaving { get; set; }
    private double _ask;

    public const double Walk = 1.25, Behind = 0.95, LiftV = 3.2, LiftA = 0.8;
    public const int PerCar = 2;

    public static BoardJob Start(int pad, string ship, IReadOnlyList<string> names, CrewPlan p)
    {
        string crewed = p.Parts.ContainsKey("truck") ? "truck" : p.Parts.Keys.First();
        var j = new BoardJob { Pad = pad, Ship = ship, Cabin = p.Lobby, Escort = p.Parts.ContainsKey("roadster") ? 2 : 0, Drivers = Random.Shared.Next(1000) };
        int cars = j.Escort + (names.Count + PerCar - 1) / PerCar;
        for (int i = 0; i < cars; i++) { j.Kinds.Add(i < j.Escort ? "roadster" : crewed); j.Cars.Add(new CrewCar { S = 24.0 * (cars - 1 - i), V = p.Roads[pad].V[0] }); }
        // out of the front car first; the one by the door ahead of the one behind it
        for (int i = 0; i < names.Count; i++) j.Riders.Add(new Rider { Name = names[i], Car = j.Escort + i / PerCar, Place = i % PerCar, Spot = i % 4 });
        return j;
    }

    /// <summary>The crew that sits in the ship is fetched. The first of the file sits at the front car's near door: he is the last out of the tower's lift, and the far seats are taken before the near ones.</summary>
    public static BoardJob StartOff(int pad, string ship, IReadOnlyList<string> names, CrewPlan p)
    {
        BoardJob j = Start(pad, ship, names, p);
        j.Leaving = true;
        foreach (Rider r in j.Riders) r.Leg = Leg.Seated;
        return j;
    }

    /// <summary>Where a car stands, in metres past the place by the tower's door: the first of the crew's there, the others of it behind, the Roadsters ahead.</summary>
    public double Ahead(int car, double gap) => car >= Escort ? -(car - Escort) * gap : 6.6 + (Escort - 1 - car) * 5.3;

    public bool AllSeated => !Leaving && Riders.TrueForAll(r => r.Leg == Leg.Seated);
    /// <summary>All of them where they go: in their seats, or in the cars.</summary>
    public bool Done => Leaving ? Riders.TrueForAll(r => r.Leg == Leg.OffCar) : AllSeated;
    public bool InCage => Riders.TrueForAll(r => r.Leg >= Leg.Cage);
    /// <summary>The arm is wanted at the ship: until the lift is back in the airlock with all of them. Never taken from under a lift that hangs in its room.</summary>
    public bool WantsArm(IBoardShip? ship, AccessArm a) => ship != null && (Skip ? a.There && (ship.Cage > 0.001 || ship.Moving)
        : Leaving ? ship.Cage > 0.001 ? !Riders.TrueForAll(r => r.Leg == Leg.Seated) : Riders.Exists(r => r.Leg < Leg.OffLift)
        : !(InCage && ship.Cage <= 0.001));
    public bool Over(AccessArm a) => Done && a.Away && Cars.TrueForAll(c => c.Gone);

    /// <summary>They get off, nobody is left on the way between the ship and the tower, and the arm is back: the chopsticks may work, and take the ship (user 12-29).</summary>
    public bool Clear(AccessArm a) => Leaving && a.Away && Riders.TrueForAll(r => r.Leg >= Leg.OffLift);

    public string Say(AccessArm a) => Skip && !a.Away ? "the access arm goes back"
        : Leaving ? Riders.Exists(r => r.Leg == Leg.Seated) ? "the access arm comes for the crew"
            : Riders.Exists(r => r.Leg == Leg.OffCage) ? "the ship's lift brings the crew out"
            : Riders.Exists(r => r.Leg == Leg.OffArm) ? "the crew crosses the access arm"
            : Riders.Exists(r => r.Leg == Leg.OffLift) ? "the crew rides down the tower"
            : Riders.Exists(r => r.Leg == Leg.OffWalk) ? "the crew walks to the cars"
            : Cars.TrueForAll(c => c.Gone) ? a.Away ? "the crew is gone" : "the crew is gone, the access arm goes back" : "the cars take the crew away"
        : Riders.Exists(r => r.Leg == Leg.Car) ? Cars.Exists(c => c.V > 0.1) ? "the crew is on the road" : "the crew gets out"
        : Riders.Exists(r => r.Leg == Leg.ToLift) ? "the crew walks to the tower's lift"
        : Riders.Exists(r => r.Leg == Leg.Lift) ? "the crew rides up the tower"
        : Riders.Exists(r => r.Leg == Leg.ToShip) ? a.There ? "the crew crosses the access arm" : "the crew waits for the access arm"
        : Riders.Exists(r => r.Leg == Leg.Cage) ? "the ship's lift takes the crew in"
        : !AllSeated ? $"{Riders.Count(r => r.Leg == Leg.Seated)} of {Riders.Count} in their seats"
        : !a.Away ? "all aboard, the access arm goes back" : "all aboard";

    // ------------------------------------------------------------------ the ways on foot
    /// <summary>The front car's middle and heading in the plan when it stands (tools/crew/roads.py STOP, HEAD).</summary>
    internal const double CarX = -2.4, CarY = 14.9, CarHead = 172 * Math.PI / 180;

    internal static P3 ByCar(int car, double gap, double ahead, double left, double z)
    {
        double c = Math.Cos(CarHead), s = Math.Sin(CarHead), x = ahead - car * gap;
        return new P3(CarX + x * c - left * s, CarY + x * s + left * c, z);
    }

    /// <summary>Where each stands in the tower's lift, and in the ship's (out, across, from its middle).</summary>
    internal static readonly (double x, double y)[] InLift = { (0.36, 0.34), (0.36, -0.34), (-0.34, 0.34), (-0.34, -0.34) }, InShipLift = { (-0.36, 0.55), (-0.36, -0.55), (0.34, 0.55), (0.34, -0.55) };

    /// <summary>From the far rear seat to the near one.</summary>
    internal const double Across = 0.82;

    public static List<P3> ToLift(CrewPlan p, Rider r, double gap, string kind = "truck", int escort = 0)
    {
        int car = r.Car - escort;
        const double G = CrewPlan.Paving;
        List<P3> l;
        if (kind != "roadster")
        {
            // the two seats behind the driver, both out by the rear door on the tower's side: the far one crosses before the seats
            l = new List<P3> { ByCar(car, gap, -0.35, 0.42, 0.50), ByCar(car, gap, -0.68, 0.95, 0.42), ByCar(car, gap, -0.85, 1.35, G), ByCar(car, gap, -0.85, 2.25, G) };          // clear of the open door
            if (r.Place > 0) l.Insert(0, ByCar(car, gap, -0.35, 0.42 - Across, 0.50));
        }
        else if (r.Place == 0) l = new List<P3> { ByCar(car, gap, 0.12, 0.40, 0.40), ByCar(car, gap, 0.12, 0.90, 0.36), ByCar(car, gap, 0.02, 1.35, G), ByCar(car, gap, -0.35, 2.25, G) };
        else l = new List<P3> { ByCar(car, gap, 0.12, -0.40, 0.40), ByCar(car, gap, 0.12, -0.90, 0.36), ByCar(car, gap, -0.10, -1.40, G), ByCar(car, gap, -2.85, -1.25, G), ByCar(car, gap, -3.0, 0.9, G), ByCar(car, gap, -2.7, 1.95, G) };      // the seat on the far side: out by its own door and round the back
        if (car > 0 || r.Place > 0 && kind == "roadster") l.Add(new P3(-1.7, 12.75, G));
        double f = p.Lobby, m = G + 0.017;
        l.Add(new P3(-3.15, 12.1, G + 0.015)); l.Add(new P3(-3.15, 6.34, m)); l.Add(new P3(-3.15, 3.96, f)); l.Add(new P3(-3.35, 1.3, f)); l.Add(new P3(-3.42, p.Cab.Y, f)); l.Add(new P3(p.Cab.X - 0.72, p.Cab.Y, f));
        l.Add(new P3(p.Cab.X + InLift[r.Spot].x, p.Cab.Y + InLift[r.Spot].y, f));
        return l;
    }

    /// <summary>Out of the lift, over the walkway and the gallery, along the arm and into the ship's lift. Beyond `Gate` metres the arm must be there, beyond `Room` the lift.</summary>
    public static List<P3> ToShip(CrewPlan p, Rider r, int i, out double gate, out double room)
    {
        double f = p.Floor;
        var l = new List<P3> { new(p.Cab.X + InLift[r.Spot].x, p.Cab.Y + InLift[r.Spot].y, f), new(p.Cab.X - 0.72, p.Cab.Y, f), new(-3.42, p.Cab.Y, f), new(-3.5, 1.25, f), new(-4.6, 2.68, f), new(-9.0, 2.68, f), new(-9.9, 1.9, f), new(-9.9, -8.2, f) };
        gate = Length(l);
        l.Add(new P3(p.H.X, p.H.Y, f)); l.Add(p.Along(1.4, 0, f)); l.Add(p.Along(24.6, 0.05, f)); l.Add(p.Out(7.62, -0.35, f));
        room = Length(l);
        l.Add(p.Out(7.38, -0.12, f)); l.Add(p.Out(6.42, 0, f + CrewPlan.Rest)); l.Add(p.Out(5.70 + InShipLift[i % 4].x, InShipLift[i % 4].y, f + CrewPlan.Rest));
        return l;
    }

    /// <summary>From its car to the tower's lift.</summary>
    private List<P3> WayIn(CrewPlan p, Rider r) => ToLift(p, r, p.Roads[Pad].Gap, Kinds[r.Car], Escort);

    // the same two ways walked back. From the ship the one nearest its ramp goes first: the places of its lift are taken from there
    private List<P3> WayOff(CrewPlan p, Rider r, int i) { List<P3> l = ToShip(p, r, Riders.Count - 1 - i, out _, out _); l.Reverse(); return l; }
    private List<P3> WayOut(CrewPlan p, Rider r) { List<P3> l = WayIn(p, r); l.Reverse(); return l; }

    internal static double Length(List<P3> l) { double s = 0; for (int i = 1; i < l.Count; i++) s += (l[i] - l[i - 1]).Len; return s; }

    /// <summary>The place s metres along a way, and the way it goes there (rad, in the plan), its corners a little rounded.</summary>
    public static (P3 at, double head) On(List<P3> l, double s)
    {
        P3 At(double q)
        {
            if (q <= 0) return l[0];
            for (int i = 1; i < l.Count; i++) { P3 d = l[i] - l[i - 1]; double n = d.Len; if (q <= n) return l[i - 1] + d * (q / Math.Max(n, 1e-9)); q -= n; }
            return l[^1];
        }
        double all = Length(l), w = Math.Min(0.35, Math.Min(Math.Max(s, 0), Math.Max(all - s, 0)));
        P3 a = At(s - w), b = At(s), c = At(s + w), a2 = At(Math.Max(s - 0.45, 0)), c2 = At(Math.Min(s + 0.45, all));
        return ((a + b * 2 + c) * 0.25, Math.Atan2(c2.Y - a2.Y, c2.X - a2.X));
    }

    /// <summary>Where a kitten is, null: in its car or inside the ship.</summary>
    public (P3 at, double head)? Where(CrewPlan p, IBoardShip? ship, Rider r)
    {
        int i = Riders.IndexOf(r);
        double fore = Math.Atan2(p.A.Y, p.A.X);
        switch (r.Leg)
        {
            case Leg.ToLift: return On(WayIn(p, r), r.S);
            case Leg.Lift: return (new P3(p.Cab.X + InLift[r.Spot].x, p.Cab.Y + InLift[r.Spot].y, Cabin), Math.PI);
            case Leg.ToShip: return On(ToShip(p, r, i, out _, out _), r.S);
            case Leg.Cage:
                var (o, up) = ship?.CageAt ?? (3.05, p.Cage0);
                return (p.Out(o + InShipLift[i % 4].x, InShipLift[i % 4].y, up), fore + Math.PI);
            case Leg.OffCage:
                var (o2, up2) = ship?.CageAt ?? (3.05, p.Cage0);
                var (dx, dy) = InShipLift[(Riders.Count - 1 - i) % 4];
                return (p.Out(o2 + dx, dy, up2), fore);
            case Leg.OffArm: return On(WayOff(p, r, i), r.S);
            case Leg.OffLift: return (new P3(p.Cab.X + InLift[r.Spot].x, p.Cab.Y + InLift[r.Spot].y, Cabin), Math.PI);
            case Leg.OffWalk: return On(WayOut(p, r), r.S);
            default: return null;
        }
    }

    // ------------------------------------------------------------------ time goes on
    /// <summary>blocked: something stands in a car's way here (a transporter).</summary>
    public void Step(CrewPlan p, AccessArm arm, IBoardShip? ship, double dt, Func<Pt, bool>? blocked = null)
    {
        if (!(dt > 0)) return;
        int n = Math.Clamp((int)Math.Ceiling(dt / 0.05), 1, 4000);
        for (int k = 0; k < n; k++) One(p, arm, ship, dt / n, blocked);
    }

    private void One(CrewPlan p, AccessArm arm, IBoardShip? ship, double dt, Func<Pt, bool>? blocked)
    {
        _ask -= dt;
        Drive(p, dt, blocked);
        if (Skip)
        {
            if (ship != null && Leaving) foreach (Rider r in Riders) { if (r.Leg == Leg.Seated) ship.Unseat(r.Name); r.Leg = Leg.OffCar; r.S = 0; }
            else if (ship != null) foreach (Rider r in Riders) if (r.Leg != Leg.Seated) { ship.Seat(r.Name); r.Leg = Leg.Seated; r.S = 0; }
            Cabin = p.Lobby; CabinV = 0;
            if (ship is { Cage: > 0.001, Moving: false } && _ask <= 0) { _ask = 2; if (ship.GateOut > 0.001) ship.Gate(false); else ship.CycleIn(); }
            return;
        }
        if (Leaving)
        {
            LiftOff(p, dt);
            if (!Turned && Math.Abs(Cabin - p.Lobby) < 0.005 && Riders.TrueForAll(r => r.Leg == Leg.OffLift)) { Turned = true; Riders.Reverse(); }
            for (int i = 0; i < Riders.Count; i++) MoveOff(p, arm, ship, i, dt);
            if (ship != null) TendOff(p, arm, ship);
            return;
        }
        Lift(p, dt);
        if (!Turned && Math.Abs(Cabin - p.Floor) < 0.005 && Riders.TrueForAll(r => r.Leg == Leg.Lift)) { Turned = true; Riders.Reverse(); }
        for (int i = 0; i < Riders.Count; i++) Move(p, arm, ship, i, dt);
        if (ship != null) Tend(p, arm, ship);
    }

    private void Drive(CrewPlan p, double dt, Func<Pt, bool>? blocked)
    {
        CrewPlan.Road w = p.Roads[Pad];
        double end = w.P.Length - 4;
        bool home = Leaving ? Done : Riders.TrueForAll(r => r.Leg > Leg.ToLift || r.Leg == Leg.ToLift && Length(WayIn(p, r)) - r.S < 9);          // all of them past the wall
        bool here = true;          // the way out runs beside the way in: nobody goes while one still comes
        for (int c = 0; c < Cars.Count; c++) here &= Cars[c].Gone || Cars[c].Leaves || Cars[c].S >= w.Stop + Ahead(c, w.Gap) - 0.02;
        for (int c = 0; c < Cars.Count; c++)
        {
            CrewCar a = Cars[c];
            if (a.Gone) continue;
            bool out_ = Leaving ? Riders.TrueForAll(r => r.Car != c || r.Leg == Leg.OffCar) : Riders.TrueForAll(r => r.Car != c || r.Leg > Leg.ToLift || r.Leg == Leg.ToLift && r.S > 2.4 + r.Place * Across || r.Leg == Leg.Seated);
            double place = w.Stop + Ahead(c, w.Gap), before = c > 0 ? w.Stop + Ahead(c - 1, w.Gap) : 0;
            bool stands = !a.Leaves && a.S >= place - 0.02;
            bool open = !out_ && (!Leaving || Riders.Exists(r => r.Car == c && r.Leg == Leg.OffWalk));          // to those who come: when they are down
            if (stands) { a.S = place; a.V = 0; a.Doors = Math.Clamp(a.Doors + (open ? dt : -dt) / 1.4, 0, 1); }
            if (stands && out_ && home && here && a.Doors <= 0 && (c == 0 || Cars[c - 1].Gone || Cars[c - 1].S > before + 6)) a.Leaves = true;
            if (stands && !a.Leaves) continue;
            double goal = a.Leaves ? end + 60 : place;
            if (c > 0 && !Cars[c - 1].Gone) goal = Math.Min(goal, Cars[c - 1].S - (a.Leaves || Cars[c - 1].S < before - 0.5 ? Math.Max(w.Gap, 6 + a.V) : before - place));
            if (blocked != null) for (double s = 3; s < 8 + a.V * a.V / 3.2 + 4; s += 2) { int i = (int)(a.S + s); if (i >= w.P.Length) break; if (blocked(w.P[i])) { goal = Math.Min(goal, a.S + s - 8); break; } }
            double left = goal - a.S, top = Math.Min(w.V[(int)Math.Clamp(a.S, 0, w.V.Length - 1)], left <= 0 ? 0 : Math.Sqrt(2 * 1.6 * left) + 0.02);
            a.V = Math.Max(0, a.V + Math.Clamp(top - a.V, -4 * dt, 1.8 * dt));
            a.S += left > 0 ? Math.Min(a.V * dt, left) : 0;
            if (left <= 0) a.V = 0;
            if (a.S >= end) { a.Gone = true; a.V = 0; }
        }
    }

    /// <summary>Is there anybody walking of this leg, or before it?</summary>
    private bool Before(Leg l) => Riders.Exists(r => r.Leg < l);

    private void Lift(CrewPlan p, double dt)
    {
        if (Cabin < 0) Cabin = p.Lobby;
        // up with all of them; down again when the last has left it
        bool inside = Riders.Exists(r => r.Leg == Leg.Lift), leaving = Riders.Exists(r => r.Leg == Leg.ToShip && r.S < 1.6), all = !Before(Leg.Lift);
        Ride(inside ? all ? p.Floor : p.Lobby : leaving ? Cabin : p.Lobby, dt);
    }

    /// <summary>Up for them at once, down when all of them are in it.</summary>
    private void LiftOff(CrewPlan p, double dt) { if (Cabin < 0) Cabin = p.Lobby; Ride(Before(Leg.OffLift) ? p.Floor : p.Lobby, dt); }

    private void Ride(double to, double dt)
    {
        double left = to - Cabin, dir = Math.Sign(left);
        if (Math.Abs(left) < 1e-3) { Cabin = to; CabinV = 0; return; }
        double want = dir * Math.Min(LiftV, Math.Sqrt(2 * LiftA * Math.Abs(left)) + 0.01);
        CabinV += Math.Clamp(want - CabinV, -2 * LiftA * dt, 2 * LiftA * dt);
        double z = Cabin + CabinV * dt;
        if ((to - z) * dir <= 0) { z = to; CabinV = 0; }
        Cabin = z;
    }

    private void Move(CrewPlan p, AccessArm arm, IBoardShip? ship, int i, double dt)
    {
        Rider r = Riders[i];
        double Rem(Rider q, int k) => q.Leg == Leg.ToLift ? Length(WayIn(p, q)) - q.S : Length(ToShip(p, q, k, out _, out _)) - q.S;
        void On(double all, double upTo)
        {
            double stop = Math.Min(all, upTo);
            // in single file, the one before him first
            if (i > 0 && Riders[i - 1].Leg == r.Leg) stop = Math.Min(stop, all - Rem(Riders[i - 1], i - 1) - Behind);
            else if (i > 0 && Riders[i - 1].Leg < r.Leg) stop = r.S;
            double want = r.S < stop - 0.01 ? Math.Min(Walk, 0.25 + 1.6 * (stop - r.S)) : 0;
            r.V += Math.Clamp(want - r.V, -4 * dt, 2.5 * dt);
            r.S = Math.Min(r.S + r.V * dt, Math.Max(stop, r.S));
            if (r.S >= stop - 1e-6) r.V = 0;
        }
        switch (r.Leg)
        {
            case Leg.Car:
                CrewCar c = Cars[r.Car];
                if (c.Doors >= 1 && !c.Leaves && (i == 0 || Riders[i - 1].Leg > Leg.ToLift || Riders[i - 1].Leg == Leg.ToLift && Riders[i - 1].S > 1.7)) { r.Leg = Leg.ToLift; r.S = 0; r.V = 0.4; }
                break;
            case Leg.ToLift:
                double a = Length(WayIn(p, r));
                On(a, Math.Abs(Cabin - p.Lobby) < 0.01 ? a : a - 2.2);
                if (r.S >= a - 0.01) { r.Leg = Leg.Lift; r.S = 0; r.V = 0; }
                break;
            case Leg.Lift:
                if (!Before(Leg.Lift) && Math.Abs(Cabin - p.Floor) < 0.005 && (i == 0 || LastOut(i))) { r.Leg = Leg.ToShip; r.S = 0; }
                break;
            case Leg.ToShip:
                double b = Length(ToShip(p, r, i, out double gate, out double room));
                bool lift = ship != null && arm.Open && !ship.Moving && Math.Abs(ship.Cage - p.DownAt) < 0.02 && ship.GateOut > 0.999;
                On(b, !arm.There ? gate : !lift ? room : b);
                if (r.S >= b - 0.01) { r.Leg = Leg.Cage; r.S = 0; r.V = 0; }
                break;
        }
    }

    // ------------------------------------------------------------------ the crew gets off
    private void MoveOff(CrewPlan p, AccessArm arm, IBoardShip? ship, int i, double dt)
    {
        Rider r = Riders[i];
        Rider? prev = i > 0 ? Riders[i - 1] : null;          // in single file
        void Go(double stop)
        {
            double want = r.S < stop - 0.01 ? Math.Min(Walk, 0.25 + 1.6 * (stop - r.S)) : 0;
            r.V += Math.Clamp(want - r.V, -4 * dt, 2.5 * dt);
            r.S = Math.Min(r.S + r.V * dt, Math.Max(stop, r.S));
            if (r.S >= stop - 1e-6) r.V = 0;
        }
        switch (r.Leg)
        {
            case Leg.OffCage:
                bool down = ship != null && arm.Open && !ship.Moving && Math.Abs(ship.Cage - p.DownAt) < 0.02 && ship.GateOut > 0.999;
                if (down && (prev == null || prev.Leg > Leg.OffArm || prev.Leg == Leg.OffArm && prev.S > 1.3)) { r.Leg = Leg.OffArm; r.S = 0; r.V = 0; }
                break;
            case Leg.OffArm:
                double a = Length(WayOff(p, r, i)), stop = Math.Abs(Cabin - p.Floor) < 0.01 ? a : a - 2.2;
                if (prev is { Leg: Leg.OffArm }) stop = Math.Min(stop, a - (Length(WayOff(p, prev, i - 1)) - prev.S) - Behind);
                Go(stop);
                if (r.S >= a - 0.01) { r.Leg = Leg.OffLift; r.S = 0; r.V = 0; }
                break;
            case Leg.OffLift:
                if (Turned && Math.Abs(Cabin - p.Lobby) < 0.005 && (prev == null || prev.Leg > Leg.OffWalk || prev.Leg == Leg.OffWalk && prev.S > 1.3)) { r.Leg = Leg.OffWalk; r.S = 0; r.V = 0; }
                break;
            case Leg.OffWalk:
                CrewCar c = Cars[r.Car];
                double b = Length(WayOut(p, r)), to = c.Doors >= 1 && !c.Leaves ? b : b - 2.6 - r.Place * Across;          // beside the car until its door is up
                if (prev is { Leg: Leg.OffWalk }) to = Math.Min(to, prev.S - Behind);
                Go(to);
                if (r.S >= b - 0.01) { r.Leg = Leg.OffCar; r.S = 0; r.V = 0; }
                break;
        }
    }

    /// <summary>The ship's lift down into the arm's room with them, and back into the ship when the last has left it.</summary>
    private void TendOff(CrewPlan p, AccessArm arm, IBoardShip ship)
    {
        if (_ask > 0 || ship.Moving) return;
        if (Riders.Exists(r => r.Leg == Leg.Seated))
        {
            // somebody left the lift hanging out: in first, then the arm may come
            if (ship.Cage > 0.001) { if (ship.GateOut > 0.001) ship.Gate(false); else ship.CycleIn(); _ask = 2; return; }
            if (!arm.Open) return;
            foreach (Rider r in Riders) if (r.Leg == Leg.Seated) { r.Leg = ship.Unseat(r.Name) ? Leg.OffCage : Leg.OffCar; r.S = 0; r.V = 0; }          // not there any more: nobody to fetch
            if (Riders.Exists(r => r.Leg == Leg.OffCage)) { Riders.RemoveAll(r => r.Leg == Leg.OffCar); ship.Deploy(); }
            _ask = 2;
            return;
        }
        if (Riders.Exists(r => r.Leg == Leg.OffCage))
        {
            if (!arm.Open) return;
            if (ship.Cage < CrewPlan.AtDoor - 0.05) { ship.Deploy(); _ask = 2; }
            else if (Math.Abs(ship.Cage - p.DownAt) > 0.01) { ship.Lower(p.DownAt); _ask = 2; }
            else if (ship.GateOut < 0.5) { ship.Gate(true); _ask = 2; }
            return;
        }
        if (ship.Cage <= 0.001 || Riders.Exists(r => r.Leg == Leg.OffArm && r.S < 3)) return;
        if (ship.GateOut > 0.001) ship.Gate(false); else ship.CycleIn();
        _ask = 2;
    }

    private bool LastOut(int i) => i > 0 && (Riders[i - 1].Leg > Leg.ToShip || Riders[i - 1].Leg == Leg.ToShip && Riders[i - 1].S > 1.1);

    private void Tend(CrewPlan p, AccessArm arm, IBoardShip ship)
    {
        // up in the ship and its outer door shut behind the lift: to their seats at once (user 12-29: not before, they want to see them ride in)
        if (InCage && ship.Cage <= 0.001)
        {
            foreach (Rider r in Riders) if (r.Leg != Leg.Seated) { ship.Seat(r.Name); r.Leg = Leg.Seated; r.S = 0; r.V = 0; }
            return;
        }
        if (_ask > 0 || ship.Moving) return;
        if (!InCage)
        {
            // down into the room, once its hatch is open, and the ramp to them
            if (!arm.Open) return;
            if (ship.Cage < CrewPlan.AtDoor - 0.05) { ship.Deploy(); _ask = 2; }
            else if (Math.Abs(ship.Cage - p.DownAt) > 0.01) { ship.Lower(p.DownAt); _ask = 2; }
            else if (ship.GateOut < 0.5) { ship.Gate(true); _ask = 2; }
            return;
        }
        if (ship.GateOut > 0.001) ship.Gate(false); else ship.CycleIn();
        _ask = 2;
    }
}
