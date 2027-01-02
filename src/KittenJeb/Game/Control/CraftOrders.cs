using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Poll;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Control;

/// <summary>
/// One thing that can be asked of a craft from its screen. Style: 0 plain, 1 the one to press, 2 a risk, 3 it is on, -1 not now (Note says why). Value: between - and +, no button. Sure: asked twice.
/// </summary>
internal sealed record Order(string Tab, string Label, string Key, int Style = 0, string Note = "", bool Sure = false, string? Value = null);

/// <summary>
/// What mission control can order of a ship or a booster (user 12-29: "quiero poder controlar todo desde la sala de control ... darle ordenes a la ship desde la pantalla de Ship"). Everything here calls what the flight
/// computer's window calls; that window goes on as it was.
/// </summary>
internal static class CraftOrders
{
    private static double _heightKm = 300, _incl = 53;
    private static int _group = -1;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<int>> Loaded = new();
    private static Vehicle? _target;

    private static string Km(double m) => Pages.Dist(m);
    private static bool Earth(Vehicle v) => v.Orbit?.Parent is Celestial { Id: "Earth" };
    private static double Height(Vehicle v) => v.GetPositionCci().Length() - v.Orbit.Parent.MeanRadius;

    private const string Mars = "MARS";

    /// <summary>What it is doing by itself, in a line.</summary>
    public static string Doing(Vehicle v)
    {
        Autopilots.TryGet(v, out var ap);
        if (Starlink.IsRunning(v)) return Starlink.Status(v);
        if (Payload.PayloadDeploy.IsRunning(v)) return (Rideshare.RideOps.Column(v) != null ? "rideshare: " : "payload: ") + Payload.PayloadDeploy.Status(v);
        if (RendezvousMission.Get(v) is { } m) return $"meeting: {m.Status}";
        if (MarsBase.MarsTrip.Get(v) is { } mt) return $"to {mt.To}: {mt.Status}";
        if (HlsTrip.Active && StarshipControl.IsHls(v)) return $"trip: {HlsTrip.Status}";
        if (PropTransfer.Get(v) is { } job) return job.Status;
        if (ap != null && ap.DriverKind != DriverKind.None) return ap.DriverKind switch { DriverKind.Landing => $"landing, {ap.Landing.Guidance.Phase.ToString().ToLowerInvariant()}: {ap.Landing.Status}", DriverKind.Ascent => $"ascent: {ap.Ascent.Status}", var k => $"{k.ToString().ToLowerInvariant()}: {ap.Driver!.Status}" };
        if (ap != null && !double.IsNaN(ap.Landing.PendingEngageAt)) return "about to come back and land";
        if (Vent.Active(v)) return Vent.Status(v);
        return "";
    }

    /// <summary>All that can be asked of it now. alone: the ship and the booster are apart (or there is only one).</summary>
    public static List<Order> For(Vehicle v, bool booster, bool ground, bool alone)
    {
        var l = new List<Order>();
        void Add(string tab, string label, string key, int style = 0, string note = "", bool sure = false, string? value = null) => l.Add(new Order(tab, label, key, style, note, sure, value));
        void If(string why, string tab, string label, string key, int style = 0, string note = "", bool sure = false) => l.Add(new Order(tab, label, key, why.Length > 0 ? -1 : style, why.Length > 0 ? why : note, sure));
        VehicleAutopilot ap = Autopilots.For(v);
        LandingModule land = ap.Landing;
        DriverKind now = ap.DriverKind;
        bool hls = !booster && StarshipControl.IsHls(v), landing = now == DriverKind.Landing;

        // ---- flying
        if (!alone) { if (!ground) { if (now == DriverKind.Ascent) Add("FLY", "STOP THE ASCENT", "ascent off", 2, "the engines go out", true); else Add("FLY", "GO ON UP", "ascent on", 1, "the ascent flies it"); } }
        else if (!ground)
        {
            var cfg = Config.Current.Starship;
            StarshipRecovery to = booster ? cfg.BoosterRecovery : cfg.ShipRecovery;
            bool moonship = hls || StarshipControl.IsDepot(v);
            if (now == DriverKind.Ascent) Add("FLY", "STOP THE ASCENT", "ascent off", 2, "the engines go out", true);
            if (landing)
            {
                Add("FLY", "STOP THE LANDING", "land off", 2, "it falls, by itself", true);
                Add("FLY", land.Guidance.HoverHold ? "HOVERING" : "HOVER", "hover", land.Guidance.HoverHold ? 3 : 0, "stops and waits in the air");
                Add("FLY", "COME DOWN NOW", "touch", 0, "out of the hover");
                Add("FLY", "BRAKE NOW", "brake", 2, "lights the landing burn", true);
                if (booster) Add("FLY", "NO BOOSTBACK", "noboost", 2, "it falls where it goes", true);
            }
            else if (!moonship || !Earth(v))
            {
                string where = !Earth(v) ? "at the site" : to == StarshipRecovery.Ocean ? "on the sea" : to == StarshipRecovery.Pad ? "on the ground" : land.CatchTowerId.Length > 0 ? "caught by " + Tower1(land.CatchTowerId) : "caught by the tower";
                if (!double.IsNaN(land.PendingEngageAt)) Add("FLY", "LAND", "land on", 1, "by itself in a moment"); else Add("FLY", "LAND", "land on", 1, where, true);
            }
            if (!moonship && !landing)
            {
                Add("FLY", "IT COMES DOWN", "where", 0, "", false, to switch { StarshipRecovery.Tower => "to the tower", StarshipRecovery.Ocean => "on the sea", _ => "on the ground" });
                if (to == StarshipRecovery.Tower && Earth(v)) Add("FLY", "CAUGHT BY", "tower", 0, "", false, land.CatchTowerId.Length == 0 ? "the best one" : Tower1(land.CatchTowerId));
            }
        }
        if (!booster && alone && !hls)
        {
            double more = Vent.Surplus(v);
            if (Vent.Active(v)) Add("FLY", "STOP THE VENT", "vent off", 2, "keeps what is left");
            else if (!ground && more > 500) Add("FLY", $"VENT {more / 1000:0} t", "vent on", 0, "keeps what it lands with", true);
        }

        // ---- where it points
        if (!ground)
        {
            string busy = now is DriverKind.Landing or DriverKind.Ascent ? "it is being flown" : "";
            int hold = -1;
            for (int k = 0; k < Hud.FlightHud.Holds.Length; k++) if (v.FlightComputer.AttitudeTrackTarget == Hud.FlightHud.Holds[k].to) hold = k;
            bool man = v.FlightComputer.AttitudeMode == FlightComputerAttitudeMode.Manual;
            string[] name = { "FORWARD", "BACKWARD", "NORTH OF ORBIT", "SOUTH OF ORBIT", "UP, OUTWARD", "DOWN, INWARD" };
            for (int k = 0; k < name.Length; k++) If(busy, "POINT", name[k], "hold " + k, !man && hold == k ? 3 : 0, !man && hold == k ? "it holds it" : "");
            If(busy, "POINT", "STOP TURNING", "still", !man && hold < 0 ? 3 : 0, !man && hold < 0 ? "it holds still" : "");
            If(busy, "POINT", "BY HAND", "hand", man ? 3 : 0, man ? "your keys turn it" : "");
        }

        // ---- its orbit
        if (!ground && alone && !booster)
        {
            BurnTarget? burn = v.FlightComputer.Burn;
            string busy = now is DriverKind.Landing or DriverKind.Ascent ? "it is being flown" : "", none = burn == null ? "no burn is set" : "";
            if (now == DriverKind.Maneuver) Add("ORBIT", "STOP THE BURN", "burn off", 2, "", true);
            else if (burn != null)
            {
                double dv = KsaBridge.V(burn.DeltaVToGoCci).Length, t = (burn.ImpulsiveInstant - Universe.GetElapsedTime()).Seconds();
                If(busy, "ORBIT", "DO THE BURN", "burn on", 1, $"{dv:0.0} m/s, {(t > 0 ? "in " + Dur.Of(t) : "now")}");
            }
            else If(none, "ORBIT", "DO THE BURN", "burn on");
            If(none, "ORBIT", "WARP TO IT", "burn warp"); If(none, "ORBIT", "FORGET ITS BURNS", "burn none", 0, "", true);
            Add("ORBIT", "HEIGHT", "height", 0, "", false, $"{_heightKm:#,0} km");
            If(busy, "ORBIT", "HIGHEST POINT THERE", "ap"); If(busy, "ORBIT", "LOWEST POINT THERE", "pe");
            If(busy, "ORBIT", "WHOLE ORBIT THERE", "transfer"); If(busy, "ORBIT", "ROUND, FROM THE TOP", "round top"); If(busy, "ORBIT", "ROUND, FROM THE FOOT", "round low");
            Add("ORBIT", "TILT", "incl", 0, "", false, $"{_incl:0.0} deg"); If(busy, "ORBIT", "TILT IT SO", "tilt"); If(busy, "ORBIT", "ROUND, NOW", "round now");
        }

        // ---- on the mount: where this flight goes, chosen before the GO / NO GO (user 01-01-2027)
        if (!booster && ground && (RendezvousLaunch.LaunchOf(v) || PadLaunch.Detect(v) && RendezvousLaunch.HasActivePort(v)))
        {
            Vehicle? t = HlsDockFlow.Selected(v);
            double km = BigSats.BigOps.Aboard(v)?.ShipKm ?? Rideshare.RideOps.Aboard(v)?.ShipKm ?? Config.Current.Ascent.TargetAltitude / 1000;
            Goes(Add, RendezvousLaunch.LaunchOf(v) ? RendezvousLaunch.Status : null, PadLaunch.Running(v) || Poll.LaunchPoll.Running(v), RendezvousLaunch.ToDepot(v), $"its orbit, {km:0} km", t == null ? "" : $"{Name(t)}, {t.PropellantMass / 1000:0} t", HlsDockFlow.Ships(v).Count);
        }

        // ---- its satellites, and those that are up
        if (!booster)
        {
            int sats = Starlink.Count(v);
            if (sats > 0 || Starlink.IsRunning(v))
            {
                if (Starlink.IsRunning(v)) Add("STARLINK", "STOP THE DEPLOY", "sats off", 2, "the door shuts", true);
                else If(!alone && ground ? "on the ground" : Starlink.NotHere(v) is { Length: > 0 } no ? no.Split(" - ")[0] : "", "STARLINK", $"DEPLOY {sats} SATELLITES", "sats on", 1, "door, two by two, door");
            }
            if (sats > 0 || Groups.Count > 0) Satellites(Add);
            if (Payload.PayloadBay.Is(v))
            {
                bool kit = MarsBase.MarsLift.Has(v), full = Payload.PayloadBay.Payload(v) != null && !kit, open = Payload.PayloadBay.DoorsOpen(v);
                string not = !alone && ground ? "on the ground" : Payload.PayloadDeploy.NotHere(v) is { Length: > 0 } n2 ? n2.Split(" - ")[0] : "";
                if (Rideshare.RideOps.Column(v) != null)
                {
                    // a rideshare mission: the room is in its mode
                    int left = Rideshare.RideOps.Left(v); bool on = Payload.PayloadDeploy.IsRunning(v), held = Payload.PayloadDeploy.Held(v);
                    if (on)
                    {
                        if (Payload.PayloadDeploy.Releasing(v)) Add("RIDESHARE", held ? "GO ON" : "HOLD THE COLUMN", held ? "ride go" : "ride hold", held ? 1 : 0, held ? $"{left} still aboard" : "it stays as it is");
                        else Add("RIDESHARE", "HOLD THE COLUMN", "none", -1, "it does not turn now");
                        Add("RIDESHARE", "STOP, KEEP THE REST", "bay off", 2, "the doors shut", true);
                    }
                    else
                    {
                        If(left == 0 ? "the column is empty" : not, "RIDESHARE", $"RELEASE {left} SATELLITES", "bay on", 1, "doors, row by row, doors", true);
                        If(open ? "" : not, "RIDESHARE", open ? "SHUT THE DOORS" : "OPEN THE DOORS", "bay doors", 0, open ? "they are open" : "15 s");
                    }
                }
                else
                {
                    if (Payload.PayloadDeploy.IsRunning(v)) Add("PAYLOAD", "STOP, KEEP IT ABOARD", "bay off", 2, Payload.PayloadDeploy.Status(v), true);
                    else if (!kit) If(full ? not : "its bay is empty", "PAYLOAD", "DEPLOY PAYLOAD", "bay on", 1, full ? "turn, doors, out, back off" : "", true);
                    Add("PAYLOAD", "ABOARD", "bay what", -1, "", false, Payload.PayloadDeploy.Line(v));
                    If(Payload.PayloadDeploy.IsRunning(v) ? "the payload goes out" : open ? "" : not, "PAYLOAD", open ? "SHUT THE DOORS" : "OPEN THE DOORS", "bay doors", 0, open ? "they are open" : "15 s");
                }
            }
        }

        // ---- meeting another ship
        if (!booster && !ground && alone)
        {
            int docked = 0, free = 0;
            foreach (DockingPort d in v.Parts.DockingPorts.Modules) if (d.Docked) docked++; else free++;
            if (docked > 0)
            {
                if (PropTransfer.Get(v) != null) Add("DOCK", "STOP THE TRANSFER", "pump off", 2);
                else if (StarshipControl.IsDepot(v) && PropTransfer.Sides(v, out _, out _, out _)) { bool h = PropTransfer.Hungry(v); Add("DOCK", "FILL THE SHIP", "pump in", h ? 1 : 0, "from the depot", true); Add("DOCK", "FILL THE DEPOT", "pump out", h ? 0 : 1, "she keeps her way home", true); }
                else if (PropTransfer.Sides(v, out _, out _, out _)) { bool a = Config.Current.Starship.ShipTransferActiveToPassive; Add("DOCK", "PUMP PROPELLANT", "pump on", 1, a ? "from the newcomer" : "to the newcomer", true); Add("DOCK", "WHICH WAY", "pump way", 0, "", false, a ? "from the newcomer" : "to the newcomer"); }
                Add("DOCK", "UNDOCK", "undock", 2, "", true);
            }
            else if (free > 0)
            {
                var all = Ports(v);
                Vehicle? t = v.Target as Vehicle ?? (_target is { IsDisposed: false } o && all.Contains(o) ? o : all.FirstOrDefault());
                double far = t != null ? (t.GetPositionCci() - v.GetPositionCci()).Length() : double.NaN;
                string no = t == null ? "nobody to meet" : now is DriverKind.Landing or DriverKind.Ascent ? "it is being flown" : "";
                Add("DOCK", "WITH", "with", all.Count > 1 ? 0 : -1, "", false, t == null ? "nobody" : $"{Name(t)}, {Km(far)}");
                if (RendezvousMission.Get(v) != null) Add("DOCK", "STOP THE MEETING", "meet off", 2, "", true); else If(no.Length > 0 ? no : far < 1000 ? "it is there" : "", "DOCK", "MEET AND DOCK", "meet on", 1, "the whole way", true);
                if (now == DriverKind.Docking) Add("DOCK", "STOP DOCKING", "dock off", 2); else If(no.Length > 0 ? no : far > 5000 ? "too far, meet first" : "", "DOCK", "DOCK", "dock on", 0, "the last metres");
            }
        }

        if (hls) Moon(v, ground, landing, Add, If);
        else if (MarsBase.MarsTrip.Get(v) is { } under) Add(Mars, "STOP THE TRIP", "trip marsoff", 2, under.S == MarsBase.MarsTrip.Step.Ground ? "it stays on Mars" : "it coasts on by itself", true);
        else if (MarsBase.MarsAscent.Can(v))
        {
            If(MarsBase.MarsTrip.WhyNotHome(v), Mars, "GO HOME TO THE EARTH", "trip earth", 1, MarsBase.MarsTrip.OfferHome(v), true);
            If(MarsBase.MarsAscent.WhyNot(v), Mars, "LIFT OFF TO ORBIT", "trip mars", 1, "the ship alone", true);
        }
        else if (!booster && !ground && MarsBase.MarsTrip.Can(v))
        {
            string zone = MarsBase.MarsLanding.Zones[Math.Clamp(MarsBase.MarsTrip.ZoneAt, 0, MarsBase.MarsLanding.Zones.Length - 1)].Name;
            if (v.Orbit?.Parent is Celestial { Id: "Mars" } && !MarsBase.MarsLanding.Falls(v)) If(MarsBase.MarsTrip.WhyNot(v, false), Mars, "LAND ON MARS", "trip marsorbit", 1, "the best place of " + zone, true);
            else
            {
                If(MarsBase.MarsTrip.WhyNot(v, true), Mars, "GO TO MARS, STRAIGHT IN", "trip marsgo", 1, MarsBase.MarsTrip.Offer(v, true), true);
                If(MarsBase.MarsTrip.WhyNot(v, true, true), Mars, "GO TO MARS, SIX MONTHS", "trip marsfast", 1, MarsBase.MarsTrip.Offer(v, true, true), true);
                If(MarsBase.MarsTrip.WhyNot(v, false), Mars, "GO TO MARS, ORBIT FIRST", "trip marsorbit", 1, MarsBase.MarsTrip.Offer(v, false), true);
            }
            if (MarsBase.MarsTrip.CanHome(v)) If(MarsBase.MarsTrip.WhyNotHome(v), Mars, "GO HOME TO THE EARTH", "trip earth", 1, MarsBase.MarsTrip.OfferHome(v), true);
            Add(Mars, "LANDING ZONE", "trip marszone", 0, zone);
        }
        if (booster && ground) Fires(v, Add, If);
        return l;
    }

    /// <summary>The one thing that stops what this flight is doing now: a launch that waits for its moment, a meeting, the climb. It asks twice.</summary>
    internal static Order? StopOf(string? launch, string? meeting, bool climbs) =>
        launch != null ? new("", "CANCEL THE LAUNCH TO THE DEPOT", "depot off", 2, launch, true) : meeting != null ? new("", "STOP THE MEETING", "meet off", 2, meeting, true) : climbs ? new("", "STOP THE ASCENT", "ascent off", 2, "the engines go out", true) : null;

    /// <summary>The flight's goal on the mount: its own orbit, or the depot and which; the LAUNCH button and its GO / NO GO come after. launch: how a launch to the depot stands while it is under way.</summary>
    internal static void Goes(Action<string, string, string, int, string, bool, string?> add, string? launch, bool counting, bool toDepot, string orbit, string depot, int depots)
    {
        if (launch != null) { add("MISSION", "CANCEL THIS LAUNCH", "depot off", 2, launch, true, null); return; }
        bool free = !counting;
        add("MISSION", "IT GOES TO", "depot mode", free && (depot.Length > 0 || toDepot) ? 0 : -1, "", false, toDepot ? "the depot, to refuel" : orbit);
        add("MISSION", "DEPOT", "depot next", free && depots > 1 ? 0 : -1, "", false, depot.Length > 0 ? depot : "none in orbit");
    }

    private static List<Vehicle> All() { var l = new List<Vehicle>(); if (Universe.CurrentSystem is { } sys) foreach (Vehicle v in sys.All.OfType<Vehicle>()) if (!v.IsDisposed) l.Add(v); return l; }
    private static string Tower1(string id) => All().FirstOrDefault(x => x.Id == id) is { } t && StarbasePad.PadOf(t) is >= 0 and var p ? GroundOps.PadName(p) : id;
    private static string Name(Vehicle v) => Fleet.In(v.Id).FirstOrDefault()?.Name ?? v.Id;
    private static double _portsAt = double.NegativeInfinity;
    private static List<Vehicle> _ports = new();
    /// <summary>The others with a free docking port round the same body, the nearest first.</summary>
    private static List<Vehicle> Ports(Vehicle v)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _portsAt < 3 && _ports.TrueForAll(o => !o.IsDisposed && o != v)) return _ports;
        _portsAt = wall;
        double3 at = v.GetPositionCci();
        return _ports = All().Where(o => o != v && !o.IsDisposed && o.Parts != null && o.Orbit?.Parent == v.Orbit.Parent && !KsaBridge.OnGround(o) && o.Parts.DockingPorts.Modules.ToArray().Any(d => !d.Docked))
            .OrderBy(o => (o.GetPositionCci() - at).Length()).Take(20).ToList();
    }

    private delegate void Adds(string tab, string label, string key, int style = 0, string note = "", bool sure = false, string? value = null);
    private delegate void Ifs(string why, string tab, string label, string key, int style = 0, string note = "", bool sure = false);

    // ------------------------------------------------------------------ the constellation
    private static SortedDictionary<int, List<Constellation.Sat>> Groups = new();
    private static Constellation.GroupScan? _scan;
    private static double _scanAt = double.NegativeInfinity;
    /// <summary>A slice of the satellites at a time, only while somebody looks at them.</summary>
    public static void Look()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (!(wall < Pages.SatsWanted + 3)) return;
        if (_scan == null) { if (wall - _scanAt < 5) return; _scan = new(); }
        try { if (!Constellation.Step(_scan, 2)) return; Groups = _scan.G; } catch (Exception ex) { Log.Debug($"control room, satellites: {ex.Message}"); }
        _scan = null; _scanAt = wall;
    }

    private static Constellation.Shell Shell(List<Constellation.Sat> s) => Constellation.Shells.OrderBy(q => Math.Abs(q.InclDeg - s[0].InclDeg)).First();
    private static List<Constellation.Sat>? Picked()
    {
        if (Groups.Count == 0) return null;
        if (!Groups.ContainsKey(_group)) _group = Groups.Keys.Last();
        return Groups[_group].Count > 0 ? Groups[_group] : null;
    }

    private static void Satellites(Adds add)
    {
        if (Picked() is not { } s) return;
        int ok = s.Count(q => q.State == Constellation.State.InService);
        var mode = ConstellationControl.ModeOf(_group);
        add("STARLINK", "LAUNCH", "group", Groups.Count > 1 ? 0 : -1, "", false, $"no. {_group}: {ok} of {s.Count} work");
        add("STARLINK", "TO THEIR SHELL", "serve", mode == ConstellationControl.Mode.Service ? 3 : 0, mode == ConstellationControl.Mode.Service ? "they are on their way" : Shell(s).Name);
        add("STARLINK", "BRING THEM DOWN", "burnup", mode == ConstellationControl.Mode.Deorbit ? 3 : 2, "they burn up", true);
        if (mode != ConstellationControl.Mode.None) add("STARLINK", "LET THEM BE", "leave");
    }

    // ------------------------------------------------------------------ the Moon ship
    private static void Moon(Vehicle v, bool ground, bool landing, Adds add, Ifs when)
    {
        bool moon = v.Orbit.Parent is Celestial { Id: "Luna" };
        if (HlsTrip.Active && !(ground && HlsTrip.Current == HlsTrip.Phase.Surface)) add("MOON", "STOP THE TRIP", "trip off", 2, "", true);
        else if (ground && moon) add("MOON", "LIFT OFF, GO HOME", "trip home", 1, "asks GO / NO GO", true);
        else if (!ground) add("MOON", moon ? "LAND AT THE SITE" : "FLY TO THE MOON", "trip on", 1, moon ? "" : "asks before each burn", true);
        if (HlsSolar.Has(v))
        {
            if (HlsSolar.GoalOut(v)) { add("MOON", "PANELS IN", "sun in"); add("MOON", HlsSolar.Horizontal(v) ? "PANELS UPRIGHT" : "PANELS FLAT", HlsSolar.Horizontal(v) ? "sun up" : "sun flat"); }
            else { add("MOON", "PANELS OUT, UPRIGHT", "sun up"); add("MOON", "PANELS OUT, FLAT", "sun flat"); }
        }
        if (LandingLegs.State(v) is { Length: > 0 } legs) { bool o = legs is "EXTENDED" or "EXTENDING"; when(o && ground ? "it stands on them" : "", MarsBase.MarsLegs.Has(v) ? Mars : "MOON", o ? "LEGS IN" : "LEGS OUT", o ? "legs in" : "legs out", 0, legs.ToLowerInvariant()); }
        if (!ground) { bool o = HlsDockFlow.ArmsOut(v) == true; add("MOON", o ? "DOCKING ARMS IN" : "DOCKING ARMS OUT", o ? "arms in" : "arms out"); }
        if (SatelliteControl.Lights(v) is bool lit) add("MOON", lit ? "LIGHTS OFF" : "LIGHTS ON", lit ? "lights off" : "lights on", lit ? 3 : 0);
        if (ground && moon)
        {
            add("MOON", "LIFT OUT", "lift out"); add("MOON", "LIFT DOWN", "lift down"); add("MOON", "LIFT UP", "lift up"); add("MOON", "LIFT AWAY", "lift in"); add("MOON", "STOP THE LIFT", "lift stop", 2);
        }
    }

    // ------------------------------------------------------------------ on the pad
    private static void Fires(Vehicle v, Adds add, Ifs when)
    {
        int pad = StarbasePad.PadOf(v);
        if (pad < 0) return;
        if (TestOps.OnPad(pad) is { } j) { add("TEST", "UNDER WAY", "none", 3, TestOps.Says(j)); return; }
        when(TestOps.WhyNotPad(pad), "TEST", "STATIC FIRE, ALL 33", "fire", 1, "held down, 15 s", true);
    }

    /// <summary>What the tower can be asked when nothing is under way there.</summary>
    public static List<Order> OfTower(int pad, TowerLook t)
    {
        var l = new List<Order>();
        if (pad < 0 || !t.There) return l;
        string no = t.Hangs.Length > 0 ? "the arms hold " + t.Hangs : GroundOps.WhyNoArms(pad);
        l.Add(new Order("", "OPEN THE ARMS", "arms open", no.Length > 0 || t.Gap > 24 ? -1 : 1, no.Length > 0 ? no : t.Gap > 24 ? "they are" : "as for a catch"));
        string between = t.Ship.Length > 0 || t.Booster.Length > 0 ? "a craft stands there" : "";          // nothing closes on a craft on the mount: the arms would push it
        l.Add(new Order("", "SHUT THE ARMS", "arms shut", no.Length + between.Length > 0 || t.Gap < 11.5 ? -1 : 0, no.Length > 0 ? no : t.Gap < 11.5 ? "they are" : between.Length > 0 ? between : "to 10 m", true));
        string fire = TestOps.WhyNotPad(pad);
        // an HLS's crew (user 12-29)
        if (GroundOps.Look(pad) is { Stack: true, Tower: { } hls } && Crew.BoardOps.On && Crew.BoardOps.Fits(hls))
        {
            if (Crew.BoardOps.Job(pad) is { } j && Crew.BoardOps.Holds(pad).Length > 0) l.Add(new Order("", j.Leaving ? "SKIP THE WALK" : "SEAT THE CREW", "crew seat", j.Skip || j.Done ? -1 : 0, j.Say(Crew.BoardOps.Arm(pad)!), true));
            else
            {
                string stay = Crew.BoardOps.WhyNot(pad); int in_ = Crew.BoardOps.Aboard(hls);
                if (in_ == 0 || stay.Length == 0) l.Add(new Order("", in_ > 0 ? "SEND MORE CREW" : "SEND THE CREW", "crew send", stay.Length > 0 ? -1 : in_ > 0 ? 0 : 1, stay.Length > 0 ? stay : "by road"));
                if (in_ > 0) { string keep = Crew.BoardOps.WhyNotOff(pad); l.Add(new Order("", "GET THE CREW OFF", "crew off", keep.Length > 0 ? -1 : 0, keep.Length > 0 ? keep : $"{in_} aboard", true)); }
            }
        }
        // the farm fills the stack, as REFUEL of the GROUND page does (user 12-29); the crew first, when one can still go
        if (GroundOps.Look(pad) is { Stack: true, Tower: not null })
        {
            string dry = GroundOps.WhyNoFuel(pad);
            l.Add(new Order("", "REFUEL", "refuel", dry.Length > 0 ? -1 : l.Exists(o => o is { Key: "crew send", Style: 1 }) ? 0 : 1, dry.Length > 0 ? dry : Money.Str(Fleet.Propellant), true));
        }
        l.Add(new Order("", "STATIC FIRE", "fire", fire.Length > 0 ? -1 : 0, fire.Length > 0 ? fire : "all 33, held down", true));
        return l;
    }

    public static string PressTower(int pad, string key)
    {
        Log.Info($"control room: {GroundOps.PadName(pad)}: '{key}'");
        if (key == "fire") { TestOps.StartPad(pad); return "The static fire begins."; }
        if (key == "refuel")
        {
            if (GroundOps.WhyNoFuel(pad) is { Length: > 0 } full) return "Not done: " + full + ".";
            GroundOps.Refuel(pad);
            return "Propellant loading begins.";
        }
        if (key == "crew send") return Crew.BoardOps.SendAny(pad) ? "The crew is on its way." : "The crew cannot go now.";
        if (key == "crew off") return Crew.BoardOps.WhyNotOff(pad) is { Length: > 0 } keep ? "Not done: " + keep + "." : Crew.BoardOps.GetOff(pad) ? "The arm and the cars come for the crew." : "The crew cannot get off now.";
        if (key == "crew seat") { bool off = Crew.BoardOps.Job(pad) is { Leaving: true }; Crew.BoardOps.Skip(pad); return off ? "The crew is home." : "The crew is in its seats."; }
        if (GroundOps.WhyNoArms(pad) is { Length: > 0 } no) return no;
        if (GroundOps.TowerAt(pad) is not { } t || Tower.MechazillaOf(t) is not { } mz) return "no tower stands there";
        double f = Tower.ArmsForGap(mz, key == "arms open" ? 23 : 10.2);
        if (double.IsNaN(f)) return "the arms do not answer";
        if (key == "arms open") PadLaunch.OpenArms(t); else { Tower.Drive(mz, "ArmLeft", (float)f); Tower.Drive(mz, "ArmRight", (float)f); }
        return key == "arms open" ? "The arms open." : "The arms shut.";
    }

    /// <summary>Done as the flight computer's window does it. Gives what to say on the screen.</summary>
    public static string Press(Vehicle v, bool booster, string key)
    {
        string[] a = key.Split(' ');
        string way = a.Length > 1 ? a[1] : "";
        VehicleAutopilot ap = Autopilots.For(v);
        LandingModule land = ap.Landing;
        double now = KsaBridge.Now;
        DriverKind now0 = ap.DriverKind;
        var cfg = Config.Current.Starship;
        string Engage(DriverKind k, string ok) { if (ap.Engage(k)) { Autopilots.MarkActive(ap); return ok; } return "Not done: " + ap.ModuleFor(k).Status; }
        string Said(string no, string ok) => no.Length > 0 ? "Not done: " + no : ok;
        double Step(double x, double by, double lo, double hi) => Math.Clamp(x + (way == "+" ? by : -by), lo, hi);
        Log.Info($"control room: '{v.Id}': '{key}'");
        switch (a[0])
        {
            case "ascent":
                if (way == "off") { ap.Disengage("mission control"); return "The ascent is stopped."; }
                return Engage(DriverKind.Ascent, "The ascent flies it.");
            case "land":
                if (way == "off") { land.PendingEngageAt = double.NaN; land.Abort(); ap.Disengage("mission control"); return "The landing is stopped."; }
                if (now0 == DriverKind.None && Program.ControlledVehicle is { } fl && fl != v && fl.Orbit?.Parent == v.Orbit.Parent && Autopilots.TryGet(fl, out var cap) && cap != null) land.CopyTargetFrom(cap.Landing);          // as the window does for a stage that flies on its own
                return Engage(DriverKind.Landing, land.TargetDescription.Length > 0 ? $"It comes down: {land.TargetDescription}." : "It comes down.");
            case "hover": land.Guidance.RequestHover(now); return "It stops in the air and waits.";
            case "touch": land.Guidance.RequestTouchdown(now); return "It comes down.";
            case "brake": land.Guidance.RequestLandingBurnNow(now); return "The landing burn is lit.";
            case "noboost": land.Guidance.SkipBoostback(now); return "No boostback.";
            case "where":
            {
                var all = new[] { StarshipRecovery.Tower, StarshipRecovery.Pad, StarshipRecovery.Ocean };
                int i = Array.IndexOf(all, booster ? cfg.BoosterRecovery : cfg.ShipRecovery);
                StarshipRecovery to = all[((i + (way == "-" ? -1 : 1)) % 3 + 3) % 3];
                if (booster) cfg.BoosterRecovery = to; else cfg.ShipRecovery = to;
                Config.Save();
                return $"From now on every {(booster ? "booster" : "ship")} comes down {(to == StarshipRecovery.Tower ? "to the tower" : to == StarshipRecovery.Ocean ? "on the sea" : "on the ground")}.";
            }
            case "tower":
            {
                var ids = new List<string> { "" };
                ids.AddRange(Tower.CatchTowers(v.Orbit.Parent).Select(t => t.tower.Id));
                int i = Math.Max(0, ids.IndexOf(land.CatchTowerId));
                land.CatchTowerId = ids[((i + (way == "-" ? -1 : 1)) % ids.Count + ids.Count) % ids.Count];
                return land.CatchTowerId.Length == 0 ? "The tower is chosen for it." : $"{Tower1(land.CatchTowerId)} catches it.";
            }
            case "vent":
                if (way == "off") { Vent.Stop(v, "stopped from mission control", true); return "The vent is shut."; }
                return Vent.Begin(v, out string why) ? "It vents what it does not need." : "Not done: " + why;
            case "hold": Take(v); v.SetEnum(Hud.FlightHud.Holds[int.Parse(way)].to); return "It turns.";
            case "still": Take(v); v.SetEnum(VehicleReferenceFrame.EnuBody); return "It stops turning.";
            case "hand": Take(v); v.SetEnum(FlightComputerAttitudeMode.Manual); return "Your keys turn it.";
            case "burn":
                switch (way)
                {
                    case "off": ap.Disengage("mission control"); return "The burn is stopped.";
                    case "warp": if (!ap.HasState) return "Do the burn first, then warp."; ap.Maneuver.WarpToNode(); return "On to the burn.";
                    case "none": ManeuverModule.ClearNodes(v); return "Its burns are forgotten.";
                    default: Take(v); ap.Maneuver.ExecuteAll = true; return Engage(DriverKind.Maneuver, "It waits for the burn and flies it.");
                }
            case "height": _heightKm = Step(_heightKm, _heightKm >= 2000 ? 500 : _heightKm >= 1000 ? 100 : 10, 80, 60000); return "";
            case "incl": _incl = Step(_incl, 1, 0, 180); return "";
            case "ap": return OrbitalTools.SetApsis(v, _heightKm * 1000, true);
            case "pe": return OrbitalTools.SetApsis(v, _heightKm * 1000, false);
            case "transfer": return OrbitalTools.Hohmann(v, _heightKm * 1000);
            case "tilt": return OrbitalTools.ChangeInclination(v, _incl);
            case "round": return way == "now" ? OrbitalTools.CircularizeNow(v) : OrbitalTools.Circularize(v, way == "top");
            case "sats":
                if (way == "off") { Starlink.Abort(v); return "The deploy is stopped."; }
                return Starlink.Start(v) is var s && s.StartsWith("deploying", StringComparison.Ordinal) ? "The satellites go out." : "Not done: " + s;
            case "ride": return Payload.PayloadDeploy.Pause(v, way == "hold") is { Length: > 0 } np ? "Not done: " + np + "." : way == "hold" ? "The column stands still." : "The column goes on.";
            case "bay":
                if (way == "off") return Payload.PayloadDeploy.Abort(v) is { Length: > 0 } ab ? char.ToUpperInvariant(ab[0]) + ab[1..] + "." : "";
                if (way == "what") return "";
                if (way == "doors") return Payload.PayloadDeploy.Doors(v, !Payload.PayloadBay.DoorsOpen(v)) is { Length: > 0 } nd ? "Not done: " + nd : Payload.PayloadBay.DoorsOpen(v) ? "The doors open." : "The doors shut.";
                return Payload.PayloadDeploy.Start(v) is var pd && pd.StartsWith("deploying", StringComparison.Ordinal) ? Rideshare.RideOps.Column(v) != null ? "The satellites go out, row by row." : "The payload goes out." : "Not done: " + pd;
            case "group":
            {
                var k = Groups.Keys.ToList();
                if (k.Count > 0) _group = k[((Math.Max(0, k.IndexOf(_group)) + (way == "-" ? -1 : 1)) % k.Count + k.Count) % k.Count];
                return "";
            }
            case "serve": if (Picked() is { } g) { ConstellationControl.ToService(_group, g.Select(x => x.Id), Shell(g)); return $"Launch {_group} climbs to {Shell(g).Name}."; } return "";
            case "burnup": if (Picked() is { } b) { ConstellationControl.DeorbitGroup(_group, b.Select(x => x.Id)); return $"Launch {_group} comes down."; } return "";
            case "leave": if (Picked() is { } q) ConstellationControl.Stop(_group, q.Select(x => x.Id)); return "They are left where they are.";
            case "with":
            {
                var all = Ports(v);
                if (all.Count == 0) return "Nobody has a free docking port.";
                int i = v.Target is Vehicle old ? all.IndexOf(old) : _target != null ? all.IndexOf(_target) : 0;
                _target = all[((i + (way == "-" ? -1 : 1)) % all.Count + all.Count) % all.Count];
                Aim(v, _target);
                return "";
            }
            case "depot":
            {
                if (way == "off") { RendezvousLaunch.Cancel("mission control"); return "The launch to the depot is cancelled."; }
                var ships = HlsDockFlow.Ships(v);
                if (HlsDockFlow.Selected(v) is not { } at || ships.Count == 0) { RendezvousLaunch.SetToDepot(v, false); return "Not done: no depot is in orbit."; }
                if (way == "next") HlsDockFlow.Select(v, ships[(ships.IndexOf(at) + 1) % ships.Count]);
                else RendezvousLaunch.SetToDepot(v, !RendezvousLaunch.ToDepot(v));
                return RendezvousLaunch.ToDepot(v) ? "It goes to the depot. Now LAUNCH: the checks, then it waits for its moment." : "It goes to its own orbit. Now LAUNCH: the checks, then the count.";
            }
            case "meet": case "dock":
            {
                if (way == "off") { if (a[0] == "meet") RendezvousMission.Stop(v, "stopped from mission control"); else ap.Disengage("mission control"); return "Stopped."; }
                Vehicle? t = v.Target as Vehicle ?? _target ?? Ports(v).FirstOrDefault();
                if (t == null) return "Nobody to meet.";
                Take(v);
                if (v.Target != t) Aim(v, t);
                if (a[0] == "meet") return RendezvousMission.Start(v, t) is var said && RendezvousMission.Get(v) == null ? "Not done: " + said : $"On its way to {Name(t)}.";
                return v.Target != t ? "Its target is set: press it once more." : Engage(DriverKind.Docking, $"It docks with {Name(t)}.");
            }
            case "pump":
                if (way == "way") { cfg.ShipTransferActiveToPassive = !cfg.ShipTransferActiveToPassive; Config.Save(); return ""; }
                if (way == "off") { if (PropTransfer.Get(v) is { } job) PropTransfer.Stop(job, "stopped from mission control"); return "The pumps stop."; }
                bool fills = way == "in" || way != "out" && !cfg.ShipTransferActiveToPassive;
                return PropTransfer.Pump(v, fills, cfg.ShipTransferRateKgS) == null ? "Its tanks are not joined." : way == "in" ? "The ship is being filled." : way == "out" ? "The depot is being filled." : "It is being pumped.";
            case "undock":
                if (PropTransfer.Get(v) is { } pj) PropTransfer.Stop(pj, "undocked");
                foreach (DockingPort d in v.Parts.DockingPorts.Modules)
                    if (d.Docked) { InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData { Vehicle = v, DockingPort = d, Undock = true }); break; }
                return "They part.";
            case "trip":
                if (way == "off") { HlsTrip.Stop("mission control"); return "The trip is stopped."; }
                if (way == "marsoff") { MarsBase.MarsTrip.Stop(v, "mission control"); return "The trip is stopped."; }
                if (way is "marsgo" or "marsorbit" or "marsfast") { bool straight = way != "marsorbit", fast = way == "marsfast"; if (MarsBase.MarsTrip.WhyNot(v, straight, fast) is { Length: > 0 } wn) return "Not done: " + wn; Take(v); return MarsBase.MarsTrip.Go(v, straight, fast); }
                if (way == "marszone") { MarsBase.MarsTrip.ZoneAt = (MarsBase.MarsTrip.ZoneAt + 1) % MarsBase.MarsLanding.Zones.Length; return "Landing zone: " + MarsBase.MarsLanding.Zones[MarsBase.MarsTrip.ZoneAt].Name; }
                if (way == "earth") { if (MarsBase.MarsTrip.WhyNotHome(v) is { Length: > 0 } wh) return "Not done: " + wh; if (!KsaBridge.OnGround(v)) Take(v); return MarsBase.MarsTrip.GoHome(v); }
                if (way == "mars") { Take(v); return MarsBase.MarsAscent.LiftOff(v); }
                if (way != "home") Take(v);
                return Said(way == "home" ? HlsTrip.StartLiftoff(v) : v.Orbit.Parent is Celestial { Id: "Luna" } ? HlsTrip.StartLanding(v) : HlsTrip.Start(v), "It is being got ready, and asks before each burn.");
            case "sun":
                if (way == "in") { HlsSolar.Retract(v, "mission control"); return "The panels fold in."; }
                return Said(HlsSolar.Deploy(v, way == "flat", "mission control"), "The panels move.");
            case "legs":
                if (way == "in") return Said(LandingLegs.Retract(v), "The legs fold in.");
                return LandingLegs.Deploy(v) is var n && n > 0 ? "The legs come out." : "They are out.";
            case "arms": return Said(HlsDockFlow.SetArms(v, way == "out"), "The arms move.");
            case "lights": SatelliteControl.Lights(v, way == "on"); return "";
            case "lift":
                switch (way) { case "out": return Told(HlsElevator.Deploy(v)); case "down": return Told(HlsElevator.Lower(v)); case "up": return Told(HlsElevator.Raise(v)); case "in": return Told(HlsElevator.Stow(v)); default: HlsElevator.Stop(v); return "The lift stops."; }
            case "fire": if (StarbasePad.PadOf(v) is >= 0 and var p) { if (TestOps.WhyNotPad(p) is { Length: > 0 } no) return "Not done: " + no; TestOps.StartPad(p); return "The static fire begins."; } return "";
        }
        return "";
        static string Told(string s) => s.Length > 0 ? s : "The lift moves.";
    }

    private static void Aim(Vehicle v, Vehicle t) => InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = v, Target = t, TargetPart = null });

    /// <summary>KSA turns and burns only the craft that is flown: from the room the picture stays where it is and that one takes the controls.</summary>
    private static void Take(Vehicle v)
    {
        if (ReferenceEquals(Program.ControlledVehicle, v)) return;
        Log.Info($"control room: '{v.Id}' takes the controls from '{Program.ControlledVehicle?.Id}'");
        Program.ControlledVehicle = v;
    }

    /// <summary>The most satellites that were seen in it: its rack.</summary>
    public static int Rack(Vehicle v, int now) { var b = Loaded.GetValue(v, _ => new(0)); return b.Value = Math.Max(b.Value, now); }
}
