using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Base;
using KittenJeb.Game.Econ;
using KittenJeb.Util;
using KSA;
using KittenJeb.Game.Crew;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Cargo = KittenJeb.Game.Econ.Cargo;
using Craft = KittenJeb.Game.Econ.Craft;

namespace KittenJeb.Game;

/// <summary>The LAUNCH page (user 12-25: "elegir los vehículos que se quiere lanzar ... un menú más interactivo"): each pad with its rocket drawn, a click on it
/// chooses the mission, the ship by its number and the booster by its number; and what a setup takes from the hangar, pays and gives back.</summary>
internal static partial class MissionMenu
{
    private static readonly string[] PickS = { "", "" }, PickB = { "", "" };      // the craft chosen, "" a new one
    private static readonly int[] View = { 0, 0 };                                // what each pad's list shows: 0 mission, 1 ship, 2 booster
    private static readonly string[] NewS = { "", "" }, NewB = { "", "" };        // the names new ones would get

    // ------------------------------------------------------------------ prices
    /// <summary>A depot already up and filled, a cargo ship already round the Moon: somebody else's flights, paid as such.</summary>
    private const double Delivery = 500e6;
    private static double DepotPrice => DepotUsd(_depotFill);
    /// <summary>A quarter dearer than sending it up oneself (437, user 02-01-2027: "que cueste mas de lo que costaria lanzarla normalmente"): the ship, its launch, and a launch for each of the 13 tankers that fill it.</summary>
    internal static double DepotUsd(double fill) => 1.25 * DepotOwn(fill);
    internal static double DepotOwn(double fill) => Fleet.Depot + Fleet.Propellant * (1 + DepotTankers * fill);
    private const int DepotTankers = 13;
    private static double CargoPrice => Fleet.CargoShip + Fleet.Propellant + Fleet.Fill * (Fleet.Tankers) + Cargo.Price(Cargo.Plan) + Delivery;

    private static bool Afford(double usd)
    {
        if (Money.CanPay(usd)) return true;
        _status = $"Not enough money: it costs {Money.Str(usd)}.";
        return false;
    }

    /// <summary>A saved build's hardware, from its file's text.</summary>
    private static Fleet.Made MadeOf(string xml)
    {
        var ids = new List<string>();
        foreach (string id in new[] { "KJV3_BOOSTER_CORE", "KJ_DEPOT_TANK", CargoLiftGeo.Nose, "KJHLS_TANK", "KJV3_SHIP_CORE", V3CargoGeo.Part })
            if (xml.Contains($"InstanceOf=\"{id}\"", StringComparison.Ordinal) || id == "KJ_DEPOT_TANK" && xml.Contains("InstanceOf=\"KJ_DEPOT_TANK", StringComparison.Ordinal)) ids.Add(id);
        return Fleet.Of(ids);
    }

    // ------------------------------------------------------------------ the refuelling port
    /// <summary>Asked for on pad A, pad B and for the factory's order.</summary>
    private static readonly bool[] Ports = new bool[3];
    private static bool Built(string craft) => Find(craft) is { Docks: true } b && RefuelPort.Takes(b.Made.Upper);          // the tanker: it is in her saved build
    private static bool TakesPort(int pad) => Find(Choice[pad]) is { } b && RefuelPort.Takes(b.Made.Upper) && !Built(b.Craft) && b.Craft != "FULLSTACKPASIVE";
    /// <summary>The ship of that pad will have it: asked for, or she has it already.</summary>
    /// <summary>The Mars landing legs, by pad as the port; 2: for a new one.</summary>
    private static readonly bool[] LegsOn = new bool[3];
    private static bool TakesLegs(int pad) => Find(Choice[pad]) is { } b && MarsBase.MarsLegs.Takes(b.Made.Upper);
    private static bool LegsFor(int pad) => TakesLegs(pad) && (LegsOn[pad] || Fleet.Named(PickS[pad]) is { Legs: true });
    private static bool PortOn(int pad) => TakesPort(pad) && (Ports[pad] || Fleet.Named(PickS[pad]) is { Port: true });

    private static Fleet.Bill[] _bills = { new(), new() };
    private static double _backUsd, _billAt;
    private static double SetUpUsd => _bills[0].Usd + _bills[1].Usd - _backUsd;
    private static bool CanSetUp => Money.CanPay(SetUpUsd);
    private static Fleet.Made? Chosen(int pad) => Find(Choice[pad]) is { } b ? b.Made with { Sats = SatsOn(pad) } : null;

    // ------------------------------------------------------------------ who flies
    private static List<Craft> Ready(int pad, bool booster) => Chosen(pad) is not { } m ? new()
        : Fleet.Ready(booster ? Fleet.Upper.None : m.Upper, _clear).Where(c => c.Name != (booster ? PickB : PickS)[1 - pad]).ToList();

    /// <summary>A mission just chosen: craft that have flown are offered first, they cost nothing.</summary>
    private static void PickFor(int pad)
    {
        PickS[pad] = PickB[pad] = "";
        if (Chosen(pad) is not { } m) return;
        if (m.Upper != Fleet.Upper.None) PickS[pad] = Ready(pad, false).FirstOrDefault()?.Name ?? "";
        if (m.Booster) PickB[pad] = Ready(pad, true).FirstOrDefault()?.Name ?? "";
    }

    /// <summary>What was chosen may have flown, been lost or been taken by the other pad since: then it is a new one again.</summary>
    private static void Quote()
    {
        for (int i = 0; i < 2; i++)
        {
            Fleet.Made? m = Chosen(i);
            if (PickS[i].Length > 0 && !Ready(i, false).Any(c => c.Name == PickS[i])) PickS[i] = "";
            if (PickB[i].Length > 0 && !Ready(i, true).Any(c => c.Name == PickB[i])) PickB[i] = "";
            NewS[i] = Fleet.NextShip(i == 1 && Chosen(0) is { Upper: not Fleet.Upper.None } && PickS[0].Length == 0 ? 1 : 0);
            NewB[i] = Fleet.NextBooster(i == 1 && Chosen(0) is { Booster: true } && PickB[0].Length == 0 ? 1 : 0);
            _bills[i] = m is { } x ? Fleet.Quote(x, Fleet.Named(PickB[i]), Fleet.Named(PickS[i]), NewB[i], NewS[i], x.Upper == Fleet.Upper.Cargo ? Cargo.Price(Cargo.Plan) : x.Upper == Fleet.Upper.Bay ? LoadUsd(LoadOn(i)) : 0, x.Upper == Fleet.Upper.Bay ? LoadOn(i) : "Load") : new Fleet.Bill();
            if (PortOn(i) && Fleet.Named(PickS[i]) is not { Port: true }) _bills[i].Add("Refuelling port", RefuelPort.Usd);
            if (LegsFor(i) && Fleet.Named(PickS[i]) is not { Legs: true }) _bills[i].Add("Mars legs", MarsBase.MarsLegs.Usd);
        }
        _backUsd = OnPads().Sum(x => Fleet.Refund(x.v.Id, x.c));
    }

    /// <summary>What stands on the pads and goes when they are set up (not the towers).</summary>
    private static List<(Vehicle v, Fleet.Census c)> OnPads(bool all = false)
    {
        var l = new List<(Vehicle, Fleet.Census)>();
        if (!_clear && !all) return l;
        foreach (Vehicle v in AllVehicles())
        {
            if (v.Id.StartsWith(Constellation.Prefix, StringComparison.Ordinal) || StarbasePad.PadOf(v) < 0) continue;
            Fleet.Census c = Fleet.CountCached(v);
            if (c.Any) l.Add((v, c));
        }
        return l;
    }

    // ------------------------------------------------------------------ paying: all at the start, what was not placed given back
    private sealed class Deal
    {
        public readonly double[] Usd = new double[2];
        public readonly bool[] Placed = new bool[2];
        public readonly List<Craft>[] Fly = { new(), new() };
        public readonly HashSet<Craft> New = new();
        /// <summary>Ships that get the refuelling port with this set-up.</summary>
        public readonly HashSet<Craft> Fitted = new(), Legged = new();
        public readonly List<(string v, Vehicle? body, double usd, Cargo.Load? load, List<(Craft c, string state)> was)> Back = new();
        /// <summary>What is chosen in CARGO when it is paid: what flies, whatever is clicked while the pads are set up.</summary>
        public readonly Cargo.Load Load = Cargo.Plan.Copy();
    }

    private static Deal? _deal;

    private static bool OpenDeal()
    {
        _deal = null;
        Quote();
        if (!CanSetUp) { _status = $"Not enough money: it costs {Money.Str(SetUpUsd)}."; return false; }
        for (int i = 0; i < 2; i++) if (WhyNotLoad(LoadOn(i)) is { Length: > 0 } bad) { _status = bad; return false; }
        var d = new Deal();
        foreach (var (v, c) in OnPads()) TakeBack(d, v.Id, v, c);
        for (int i = 0; i < 2; i++)
        {
            if (Chosen(i) is not { } m) continue;
            Craft Take(string pick, Fleet.Upper kind, string name)
            {
                Craft c = Fleet.Named(pick) ?? Fleet.Build(kind, name);
                if (pick.Length == 0) d.New.Add(c);
                c.State = "pad"; c.Vehicle = "";
                d.Fly[i].Add(c);
                return c;
            }
            bool port = PortOn(i), legs = LegsFor(i);
            if (m.Upper != Fleet.Upper.None && Take(PickS[i], m.Upper, NewS[i]) is var ship) { if (port && !ship.Port) { ship.Port = true; d.Fitted.Add(ship); } if (legs && !ship.Legs) { ship.Legs = true; d.Legged.Add(ship); } }
            if (m.Booster) Take(PickB[i], Fleet.Upper.None, NewB[i]);
            d.Usd[i] = _bills[i].Usd;
            if (m.Upper == Fleet.Upper.Bay) MarsBase.MarsBook.Bought(d.Fly[i].FirstOrDefault(c => c.Kind == Fleet.Upper.Bay)?.Name ?? "", LoadOn(i));
            Money.Pay(d.Usd[i], $"{(i == 0 ? "Pad A" : "Pad B")}: {string.Join(" + ", d.Fly[i].Select(c => c.Name))}, {Title(Choice[i], SatsOn(i))}");
        }
        _deal = d;
        return true;
    }

    private static void TakeBack(Deal d, string id, Vehicle? body, Fleet.Census c)
    {
        double usd = Fleet.Refund(id, c);
        string key = Fleet.LoadKey(id);
        Cargo.Load? load = c.Boosters > 0 && c.Cargo + c.Bays > 0 && Money.S.Loads.Remove(key, out Cargo.Load? l) ? l : null;
        d.Back.Add((id, body, usd, load, Fleet.In(id).Select(x => (x, x.State)).ToList()));
        Fleet.TakeIn(id);
        if (usd > 0) Money.Gain(usd, $"'{id}' taken in", false);
    }

    private static string ShipFor(int pad) => _deal?.Fly[pad].FirstOrDefault(c => !c.Booster)?.Name ?? _deal?.Fly[pad].FirstOrDefault()?.Name ?? "";

    private static void DealDone(int pad, string vehicle, string? payload = null)
    {
        if (_deal == null) return;
        _deal.Placed[pad] = true;
        foreach (Craft c in _deal.Fly[pad])
        {
            c.Vehicle = vehicle;
            if (!c.Booster && Choice[pad].Length > 0 && Find(Choice[pad]) is { } made && made.Made.Upper == c.Kind) c.Build = made.Craft;
            if (c.Kind == Fleet.Upper.Cargo) Fleet.SetLoad(c.Name, vehicle, _deal.Load.Copy());
            if (c.Kind == Fleet.Upper.Bay && payload != null) c.Payload = payload;
        }
    }

    /// <summary>The setup ended or stopped: what never got to its pad is given back, and what was never cleared is still out.</summary>
    private static void CloseDeal()
    {
        if (_deal is not { } d) return;
        _deal = null;
        for (int i = 0; i < 2; i++)
        {
            if (d.Placed[i] || d.Fly[i].Count == 0) continue;
            foreach (Craft c in d.Fly[i]) if (d.New.Contains(c)) Fleet.Crafts.Remove(c); else { c.State = "hangar"; c.Vehicle = ""; if (d.Fitted.Contains(c)) c.Port = false; if (d.Legged.Contains(c)) c.Legs = false; }
            Money.Gain(d.Usd[i], $"{(i == 0 ? "Pad A" : "Pad B")}: not set up", false);
        }
        foreach (var (id, body, usd, load, was) in d.Back)
        {
            if (body != null && Gone.Contains(body)) continue;
            foreach (var (c, state) in was) if (c.State == "hangar") { c.State = state; c.Vehicle = id; }
            if (load != null) Fleet.SetLoad(was.Select(x => x.c).FirstOrDefault(x => x.Kind is Fleet.Upper.Cargo or Fleet.Upper.Bay)?.Name ?? id, id, load);
            if (usd > 0) Money.Fine(usd, $"'{id}' still on its pad");
        }
    }

    // ------------------------------------------------------------------ out of the arms, into the hangar (user 12-25: until the transporters exist)
    /// <summary>Why this one cannot be taken in now, "" when it can.</summary>
    public static string WhyNotIn(Vehicle v)
    {
        if (Busy) return "a setup is running";
        if (v.Orbit?.Parent is not Celestial { Id: "Earth" }) return "it is not on the Earth";
        if (KsaBridge.EngineThrusting(v) && KsaBridge.EngineStatus(v).active > 0) return "its engines are running";
        bool pad = StarbasePad.PadOf(v) >= 0;
        return Moving(v.GetSurfaceSpeed(), pad && (Tower.IsHeld(v) || Fleet.In(v.Id).Any(c => c.State == "arms")), KsaBridge.OnGround(v), pad) ? "it is still moving" : "";
    }

    /// <summary>On the arms it trembles against them at 0.8-0.9 m/s for ever (S43, 12-25: caught, and the button said "still moving"): there up to 3 m/s is rest.</summary>
    internal static bool Moving(double speed, bool arms, bool ground, bool pad) => arms ? speed > 3 : speed > 0.5 || !ground && !pad;

    public static void Recover(Vehicle v)
    {
        string why = WhyNotIn(v);
        if (why.Length > 0) { Money.Say($"'{v.Id}' not recovered: {why}.", false); return; }
        _status = "";
        Gone.Clear();
        _flyFirst = null;
        string id = v.Id;
        _readyText = $"{string.Join(" and ", Fleet.In(id).Select(c => c.Name).DefaultIfEmpty(id))} in the hangar, ready to fly again.";
        Todo.Enqueue(($"{id} into the hangar", () =>
        {
            if (v.IsDisposed) return true;
            if (Program.ControlledVehicle == v)
            {
                Vehicle? other = AllVehicles().Where(o => o != v).OrderBy(o => StarbasePad.PadOf(o) >= 0 ? 0 : 1).FirstOrDefault();
                if (other == null) { _status = $"Nothing else to control while '{id}' is taken in."; Todo.Clear(); return false; }
                Program.GetMainCamera().SetFollow(other, tidalLocking: true, changeControl: true);
                return false;
            }
            Tower.LetGo(v);
            Fleet.Recovered(v);
            InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = true });
            Log.Info($"mission menu: '{id}' recovered from its place");
            return true;
        }));
        _stepAt = 0;
    }

    // ------------------------------------------------------------------ the page
    private const float CardH = 440;

    private static void LaunchPage(ImDrawListPtr dl, float2 a, float2 b)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (!Busy && wall > _billAt) { _billAt = wall + 0.3; Quote(); }
        Txt(dl, V(a.X, a.Y + 13), Grey, "Click the rocket: its mission, its ship and its booster. One that has flown costs only its propellant.", 13);
        float top = a.Y + 40, colW = (b.X - a.X - 20) / 2;
        for (int pad = 0; pad < 2; pad++) PadCard(dl, pad, V(a.X + pad * (colW + 20), top), V(a.X + pad * (colW + 20) + colW, top + CardH));
        float y = top + CardH + 10;
        DepotBand(dl, V(a.X, y), V(b.X, y + 56));
        MoonBand(dl, V(a.X, y + 64), V(b.X, y + 120));
        float by = b.Y - 60;
        dl.AddLine(V(a.X, by - 6), V(b.X, by - 6), Line, 1);
        Toggle(dl, V(a.X, by + 14), "Clear the pads first", ref _clear);
        float2 sa = V(b.X - 190, by + 6), sb = V(b.X, by + 44);
        bool any = Choice[0].Length > 0 || Choice[1].Length > 0;
        string? msg = !Busy && any && !CanSetUp ? $"{Money.Str(SetUpUsd - Money.S.Usd)} short. See COMPANY." : Busy ? "Setting up: " + Todo.Peek().what : _status.Length > 0 ? _status : null;
        float right = sa.X - 20;
        if (Money.On && any)
        {
            string t = Money.Str(SetUpUsd);
            Txt(dl, V(right - W(t, 22), by + 11), CanSetUp ? White : Bad, t, 22);
            right -= W(t, 22) + 16;
            if (_backUsd > 0) { string r = $"{Money.Str(_backUsd)} back from the pads"; Txt(dl, V(right - W(r, 12), by + 18), Dim, r, 12); right -= W(r, 12) + 16; }
        }
        if (msg != null) Txt(dl, V(a.X + 200, by + 16), Busy ? White : _status.StartsWith("Ready", StringComparison.Ordinal) || _status.EndsWith("again.", StringComparison.Ordinal) ? Good : Grey, Fit(msg, right - a.X - 210, 13), 13);
        // two presses, not a double click: it takes the money and clears the pads (user 12-27: a stack appeared "por la cara", without touching anything)
        if (_sureUntil > 0 && wall > _sureUntil) _sureUntil = 0;
        bool sure = _sureUntil > 0;
        BigButton(dl, sa, sb, sure ? "Press again to build" : "Set up", any && !Busy && CanSetUp, true, () =>
        {
            if (!SecondPress(ref _sureUntil, wall)) return;
            Log.Info(FormattableString.Invariant($"mission menu: 'Set up' pressed twice, mouse at {_m.X:0},{_m.Y:0}"));
            Start();
        });
    }

    private static double _sureUntil;
    /// <summary>True for the second press: at least 0.4 s after the first (a double click is one press) and within 4 s of it.</summary>
    internal static bool SecondPress(ref double until, double now)
    {
        if (until <= 0 || now > until) { until = now + 4; return false; }
        if (now < until - 3.6) return false;
        until = 0;
        return true;
    }

    private static void PadCard(ImDrawListPtr dl, int pad, float2 a, float2 b)
    {
        Hair(dl, a, b, Line);
        string name = pad == 0 ? "Pad A" : "Pad B";
        Txt(dl, V(a.X + 14, a.Y + 11), White, name, 17);
        string now = Standing(pad);
        Txt(dl, V(a.X + 14 + W(name, 17) + 12, a.Y + 15), Dim, Fit(now, b.X - a.X - 220, 12), 12);
        string craft = Choice[pad];
        SmallButton(dl, V(b.X - 112, a.Y + 8), V(b.X - 10, a.Y + 32), "Edit in VAB", craft.Length > 0 && !Busy, () => OpenInEditor(pad));
        dl.AddLine(V(a.X, a.Y + 40), V(b.X, a.Y + 40), Line, 1);
        Fleet.Made? m = Chosen(pad);

        // the rocket: what the mouse is over is marked, a click opens its list and goes near it; again, back to all of it
        float2 ra = V(a.X + 6, a.Y + 44), rb = V(a.X + 180, b.Y - 6);
        int look = m == null ? 0 : View[pad];
        float2 aim = Aim(look == 3 ? 1 : look, m?.Upper ?? Fleet.Upper.None, rb.Y - ra.Y);
        float step = 1 - MathF.Exp(-9 * Math.Clamp(ImGui.GetIO().DeltaTime, 0, 1));
        Eye[pad] = Eye[pad].Y <= 0 ? aim : Eye[pad] + (aim - Eye[pad]) * step;
        int over = -1;
        if (m != null && In(ra, rb) && Math.Abs(_m.X - (ra.X + rb.X) / 2) < 14 * Eye[pad].Y)
            over = Eye[pad].X - (_m.Y - (ra.Y + rb.Y) / 2) / Eye[pad].Y > Joint ? 1 : 2;
        if (over == 2 && m is { Booster: false } || over == 1 && m is { Upper: Fleet.Upper.None }) over = -1;
        float s0 = Aim(0, 0, rb.Y - ra.Y).Y, s2 = Aim(2, 0, rb.Y - ra.Y).Y;
        float near = Eye[pad].X < 24 ? Math.Clamp((Eye[pad].Y - s0) / (s2 - s0), 0, 1) : 0;
        Rocket(dl, ra, rb, Eye[pad], m?.Upper ?? Fleet.Upper.None, m?.Booster ?? false, true, near, over > 0 ? over : 0);
        if (over > 0 && _clicked) View[pad] = View[pad] == over ? 0 : over;

        // the three choices, and the list of the open one
        float x0 = a.X + 186, x1 = b.X - 12, y = a.Y + 48;
        bool crew = TakesCrew(pad);
        if (!crew && View[pad] == 3) View[pad] = 0;
        for (int k = 0; k < (crew ? 4 : 3); k++)
        {
            float2 p = V(x0, y), q = V(x1, y + 44);
            bool on = View[pad] == k, live = k == 0 || m != null, hov = live && In(p, q);
            if (on) { Rect(dl, p, q, new Col(78, 160, 255, 30)); Rect(dl, p, V(p.X + 2, q.Y), Blue); } else if (hov) Rect(dl, p, q, Card);
            Craft? c = k == 1 ? Fleet.Named(PickS[pad]) : k == 2 ? Fleet.Named(PickB[pad]) : null;
            string head = k == 0 ? "MISSION" : k == 1 ? "SHIP" : k == 2 ? "BOOSTER" : "CREW";
            string val = k == 3 ? CrewSays(pad) : k == 0 ? (craft.Length == 0 ? "Tower only" : craft == BayStack ? Loads[pad].Length == 0 ? "Starship V3 Cargo, empty bay" : "Starship V3 Cargo: " + Loads[pad] : Title(craft, SatsOn(pad))) : m == null ? "-" : c != null ? c.Name : "New " + (k == 1 ? NewS[pad] : NewB[pad]);
            string side = k == 3 ? $"{CrewOf(pad).Count} of {BoardOps.Most}" : k == 0 || m == null ? "" : c != null ? (c.Flights == 0 ? "never flown" : Flights(c.Flights)) : Money.On ? Money.Str(k == 1 ? Fleet.PriceOf(m.Value.Upper) : Fleet.Booster) : "";
            Txt(dl, V(p.X + 14, p.Y + 5), Dim, head, 12);
            Txt(dl, V(p.X + 14, p.Y + 20), live ? White : Dim, Fit(val, q.X - p.X - 40 - W(side, 13), 16), 16);
            Txt(dl, V(q.X - 12 - W(side, 13), p.Y + 22), c != null ? Good : Grey, side, 13);
            if (hov && _clicked) View[pad] = k;
            y += 46;
        }
        dl.AddLine(V(x0, y + 2), V(x1, y + 2), Line, 1);
        bool portRow = m != null && TakesPort(pad), legRow = m != null && TakesLegs(pad); float rows = (portRow ? 30 : 0) + (legRow ? 30 : 0);
        float2 la = V(x0, y + 4), lb = V(x1, b.Y - 34 - rows);
        if (m == null && View[pad] != 0) View[pad] = 0;
        if (View[pad] == 0) Missions(dl, pad, la, lb); else if (View[pad] == 3) CrewList(dl, pad, la, lb, BoardOps.Most, true); else CraftList(dl, pad, View[pad] == 2, la, lb);
        if (portRow) PortRow(dl, V(x0, b.Y - 62), V(x1, b.Y - 34), pad);
        if (legRow) PortRow(dl, V(x0, b.Y - 32 - rows), V(x1, b.Y - 4 - rows), pad, true);
        dl.AddLine(V(x0, b.Y - 32), V(x1, b.Y - 32), Line, 1);
        if (Money.On && m != null)
        {
            string t = Money.Str(_bills[pad].Usd);
            Txt(dl, V(x0, b.Y - 25), Grey, Fit(string.Join(",  ", _bills[pad].Lines.Where(l => l.usd > 0).Select(l => $"{l.what.Split(',')[0]} {Money.Str(l.usd)}")), x1 - x0 - W(t, 15) - 16, 12), 12);
            Txt(dl, V(x1 - W(t, 15), b.Y - 27), White, t, 15);
        }
    }

    /// <summary>The refuelling port of the ship on this pad: a tick to put it on, or that she has it.</summary>
    private static void PortRow(ImDrawListPtr dl, float2 a, float2 b, int pad, bool legs = false)
    {
        bool[] tick = legs ? LegsOn : Ports; bool has = Fleet.Named(PickS[pad]) is { } her && (legs ? her.Legs : her.Port), on = has || tick[pad], live = !has && !Busy, over = live && In(a, b);
        dl.AddLine(V(a.X, a.Y), V(b.X, a.Y), Line, 1);
        if (over) Rect(dl, a + V(0, 1), b, Card);
        PortTick(dl, V(a.X + 14, a.Y + 7), on, has);
        string side = has ? "fitted" : Money.On ? Money.Str(legs ? MarsBase.MarsLegs.Usd : RefuelPort.Usd) : "";
        Txt(dl, V(b.X - 12 - W(side, 13), a.Y + 7), has ? Good : Grey, side, 13);
        Txt(dl, V(a.X + 36, a.Y + 6), on ? White : Grey, Fit(legs ? "Mars legs (EXPERIMENTAL): she stands without a tower" : "Refuelling port: a depot can fill her", b.X - a.X - 60 - W(side, 13), 13), 13);
        if (over && _clicked) { tick[pad] = !tick[pad]; _billAt = 0; }
    }
    private static void PortTick(ImDrawListPtr dl, float2 p, bool on, bool faint)
    {
        Hair(dl, p, p + V(15, 15), on && !faint ? Blue : LineHi);
        if (!on) return;
        Col c = faint ? Good : Blue;
        dl.AddLine(p + V(3, 7), p + V(6, 11), c, 2); dl.AddLine(p + V(6, 11), p + V(12, 4), c, 2);
    }

    private static string Flights(int n) => n == 1 ? "1 flight" : $"{n} flights";

    private static double _standAt;
    private static readonly string[] _stand = { "", "" };
    private static string Standing(int pad)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall > _standAt)
        {
            _standAt = wall + 1;
            _stand[0] = _stand[1] = "";
            foreach (var (v, _) in OnPads(true))
            {
                int p = StarbasePad.PadOf(v);
                if (p is 0 or 1 && Fleet.In(v.Id) is { Count: > 0 } l)
                    _stand[p] += (_stand[p].Length > 0 ? ", " : "") + string.Join(" + ", l.OrderBy(c => c.Booster).Select(c => c.Name)) + (l[0].State == "arms" ? " on the arms" : "");
            }
        }
        return _stand[pad].Length > 0 ? "now: " + _stand[pad] : pad == 0 ? "OLM 2, empty" : "OLM 1, empty";
    }

    private static void Missions(ImDrawListPtr dl, int pad, float2 a, float2 b)
    {
        var rows = new List<(string craft, string title, string sub)> { ("", "Tower only", "Nothing on the launch mount") };
        foreach (var bld in _builds) rows.Add((bld.Craft, bld.Label, Sub(bld)));
        float total = rows.Count * RowH, view = b.Y - a.Y;
        Wheel(ref Scroll[pad], a, b, total);
        dl.PushClipRect(a, b, true);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            float2 ra = V(a.X, a.Y + i * RowH - Scroll[pad]), rb = V(b.X, ra.Y + RowH);
            if (rb.Y < a.Y || ra.Y > b.Y) continue;
            bool sel = Choice[pad] == r.craft, over = In(ra, rb) && In(a, b);
            if (sel) Rect(dl, ra, rb, new Col(78, 160, 255, 22)); else if (over) Rect(dl, ra, rb, Card);
            if (i > 0) dl.AddLine(V(ra.X + 14, ra.Y), V(rb.X - 14, ra.Y), new Col(255, 255, 255, 16), 1);
            bool bay = sel && Find(r.craft) is { Made.Upper: Fleet.Upper.Bay }, load = bay || sel && Find(r.craft) is { Made.Upper: Fleet.Upper.Cargo };
            Txt(dl, V(ra.X + 14, ra.Y + 7), sel ? White : new Col(214, 218, 223, 255), Fit(sel && r.craft.Length > 0 ? Title(r.craft, SatsOn(pad)) : r.title, rb.X - ra.X - (load ? 140 : 50), 14), 14);
            if (sel && Find(r.craft) is { Sats: > 0 } sb) SatsBar(dl, pad, V(ra.X + 14, ra.Y + 25), sb.Sats, !Busy && In(a, b));
            else Txt(dl, V(ra.X + 14, ra.Y + 25), sel ? new Col(170, 196, 228, 255) : Dim, Fit(bay ? LoadSays(pad) : load ? "Load: " + LoadText(Cargo.Plan) : r.sub, rb.X - ra.X - (load ? 140 : 50), 12), 12);
            if (load) SmallButton(dl, V(rb.X - 122, ra.Y + 11), V(rb.X - 30, ra.Y + 35), bay ? "Payload" : "Choose load", !Busy, () => { if (bay) OpenPayloads(pad); else { _tab = 1; _cargoPay = false; } });
            if (sel) Tick(dl, V(rb.X - 18, ra.Y + RowH / 2));
            if (over && _clicked && !sel && !Busy) Choose(pad, r.craft);
        }
        dl.PopClipRect();
        Bar(dl, a, b, total, Scroll[pad]);
    }

    internal static string LoadText(Cargo.Load l)
    {
        string One(Cargo.Box x) => x.Kind == Cargo.Bay.Optimus ? "14 Optimus" : x.Kind == Cargo.Bay.Rover ? "Nomad rover" : x.Kind == Cargo.Bay.Empty ? "" : $"supplies {Cargo.Sum(x).kg / 1000:0} t";
        return string.Join(" + ", new[] { One(l.A), One(l.B) }.Where(s => s.Length > 0));
    }

    private static readonly float[] CraftScroll = { 0, 0 };

    /// <summary>The boosters, or the ships of this mission's kind: a new one, and each one there is.</summary>
    private static void CraftList(ImDrawListPtr dl, int pad, bool booster, float2 a, float2 b)
    {
        Fleet.Upper kind = booster ? Fleet.Upper.None : Chosen(pad)!.Value.Upper;
        string[] pick = booster ? PickB : PickS;
        var ready = Ready(pad, booster);
        var rest = Fleet.Crafts.Where(c => c.Kind == kind && c.State != "lost" && !ready.Contains(c)).ToList();
        float total = (1 + ready.Count + rest.Count) * RowH;
        Wheel(ref CraftScroll[pad], a, b, total);
        dl.PushClipRect(a, b, true);
        float y = a.Y - CraftScroll[pad];
        void Row(Craft? c, bool live)
        {
            float2 ra = V(a.X, y), rb = V(b.X, y + RowH);
            y += RowH;
            if (rb.Y < a.Y || ra.Y > b.Y) return;
            string name = c?.Name ?? "";
            bool sel = live && pick[pad] == name, over = live && In(ra, rb) && In(a, b);
            if (sel) Rect(dl, ra, rb, new Col(78, 160, 255, 22)); else if (over) Rect(dl, ra, rb, Card);
            if (c != null) dl.AddLine(V(ra.X + 14, ra.Y), V(rb.X - 14, ra.Y), new Col(255, 255, 255, 16), 1);
            string price = !Money.On || !live ? "" : c != null ? "no cost" : Money.Str(booster ? Fleet.Booster : Fleet.PriceOf(kind));
            Txt(dl, V(rb.X - 40 - W(price, 13), ra.Y + 15), c != null ? Good : Grey, price, 13);
            if (c == null)
            {
                Txt(dl, V(ra.X + 14, ra.Y + 7), White, $"New {(booster ? "booster" : Fleet.NameOf(kind))}", 14);
                Txt(dl, V(ra.X + 14, ra.Y + 25), Dim, "straight from the factory", 12);
                Number(dl, pad, booster, V(ra.X + 148, ra.Y + 6));
            }
            else
            {
                Txt(dl, V(ra.X + 14, ra.Y + 7), live ? White : Grey, c.Name, 15);
                string sub = (c.Flights == 0 ? "never flown" : Flights(c.Flights)) + (c.Caught > 0 ? $", caught {c.Caught}" : "") + ",  " + (!live && c.Name == pick[1 - pad] ? $"chosen for {(pad == 0 ? "Pad B" : "Pad A")}" : Where(c));
                Txt(dl, V(ra.X + 14, ra.Y + 26), Dim, Fit(sub, rb.X - ra.X - 150, 12), 12);
                if (!live && c.State == "arms" && World(c) is { } v) SmallButton(dl, V(rb.X - 90, ra.Y + 11), V(rb.X - 10, ra.Y + 35), "Recover", !Busy, () => Recover(v));
            }
            if (sel) Tick(dl, V(rb.X - 18, ra.Y + RowH / 2));
            if (over && _clicked && _held == 0 && !Busy) { pick[pad] = name; _billAt = 0; }
        }
        Row(null, true);
        foreach (Craft c in ready) Row(c, true);
        foreach (Craft c in rest) Row(c, false);
        dl.PopClipRect();
        Bar(dl, a, b, total, CraftScroll[pad]);
    }

    /// <summary>The number the next new one gets, with its minus and plus.</summary>
    private static void Number(ImDrawListPtr dl, int pad, bool booster, float2 p)
    {
        string name = booster ? NewB[pad] : NewS[pad];
        int d = 0;
        if (Step(dl, p, false, 40 + pad * 4 + (booster ? 2 : 0), !Busy)) d = -1;
        if (Step(dl, V(p.X + 72, p.Y), true, 41 + pad * 4 + (booster ? 2 : 0), !Busy)) d = 1;
        Txt(dl, V(p.X + 44 - W(name, 14) / 2, p.Y), White, name, 14);
        if (d == 0) return;
        _billAt = 0;
        if (booster) Money.S.NextBooster = NextFree(int.Parse(name.AsSpan(1)), d, "B");
        else { Config.Current.Starship.NextShipNumber = NextFree(int.Parse(name.AsSpan(1)), d, "S"); UI.Gui.MarkDirty(); }
    }

    private static int NextFree(int n, int d, string letter)
    {
        for (int k = n + d; k is > 0 and < 9999; k += d) if (Fleet.Named(letter + k) == null && Universe.CurrentSystem?.All.TryGet(letter + k, out Astronomical _) != true) return k;
        return n;
    }

    private static void Tick(ImDrawListPtr dl, float2 c) { dl.AddLine(c + V(-5, 0), c + V(-1, 4), Blue, 2); dl.AddLine(c + V(-1, 4), c + V(7, -4), Blue, 2); }

    private static void Wheel(ref float scroll, float2 a, float2 b, float total)
    {
        if (In(a, b) && ImGui.GetIO().MouseWheel != 0) scroll -= ImGui.GetIO().MouseWheel * RowH;
        scroll = Math.Clamp(scroll, 0, Math.Max(0, total - (b.Y - a.Y)));
    }

    private static void Bar(ImDrawListPtr dl, float2 a, float2 b, float total, float scroll)
    {
        float view = b.Y - a.Y;
        if (total <= view) return;
        float h = view * view / total, y0 = a.Y + (view - h) * scroll / Math.Max(1, total - view);
        Rect(dl, V(b.X - 3, y0), V(b.X - 1, y0 + h), LineHi);
    }

    // ------------------------------------------------------------------ where a craft is
    internal static Vehicle? World(Craft c) => c.Vehicle.Length > 0 && Universe.CurrentSystem?.All.TryGet(c.Vehicle, out Astronomical? a) == true && a is Vehicle { IsDisposed: false } v ? v : null;

    internal static string Where(Craft c)
    {
        if (c.State == "hangar") return "in the hangar";
        if (c.State == "lost") return "lost";
        if (c.State == "ground") return GroundCrew.GroundOps.Where(c.Vehicle);
        Vehicle? v = World(c);
        int pad = v != null ? StarbasePad.PadOf(v) : -1;
        string at = pad < 0 ? "" : pad == 0 ? "Pad A" : "Pad B";
        if (c.State == "pad") return at.Length > 0 ? "on " + at : "being set up";
        if (c.State == "arms") return at.Length > 0 ? $"on the arms, {at}" : "caught";
        if (v == null) return "flying";
        string body = v.Orbit?.Parent is Celestial b ? b.Id == "Luna" ? "the Moon" : "the " + b.Id : "space";
        if (KsaBridge.OnGround(v)) return "on " + body;
        double km = v.GetRadarAltitude() / 1000, ap = v.Orbit!.ApoapsisAltitude / 1000, pe = v.Orbit.PeriapsisAltitude / 1000;
        return pe > 80 || pe > 5 && body == "the Moon" ? $"orbit {pe:#,0} x {(ap > 0 && ap < 1e7 ? ap.ToString("#,0") : "-")} km round {body}" : $"flying, {km:#,0.#} km up";
    }

    // ------------------------------------------------------------------ the rocket's picture: photographs of the real models (user 12-25), a layer for each
    // stage and one for the tower, all one frame (tools/hls/blender/rocket_shots.py): X -31..31 m, Z -46..95 m, the ship standing on the booster at 33.6
    private const float PicX = 31, PicZ0 = -46, PicZ1 = 95, Joint = 33.6f;

    /// <summary>What a list looks at (the middle's height, px per m): 0 all of it, 1 the ship, 2 the booster.</summary>
    private static float2 Aim(int look, Fleet.Upper u, float h) => look switch
    {
        1 => u == Fleet.Upper.Depot ? V(63, h / 66) : V(60, h / 60),
        2 => V(-2.5f, h / 82),
        _ => V((PicZ0 + PicZ1) / 2, h / (PicZ1 - PicZ0)),
    };

    private static readonly float2[] Eye = { default, default };

    /// <summary>In the box a-b, seen from eye (Aim). pad: with the tower and the mount; near: 0..1, how near to the booster (its engines come out of the mount);
    /// lit: the stage marked.</summary>
    internal static void Rocket(ImDrawListPtr dl, float2 a, float2 b, float2 eye, Fleet.Upper u, bool booster, bool pad, float near, int lit)
    {
        float s = eye.Y, cx = (a.X + b.X) / 2, cy = (a.Y + b.Y) / 2;
        float X(float m) => cx + m * s;
        float Y(float z) => cy - (z - eye.X) * s;
        string size = s < 3.6f ? "_s" : "";
        void Layer(string name, float alpha)
        {
            if (alpha < 0.01f) return;
            float2 p = V(X(-PicX), Y(PicZ1)), q = V(X(PicX), Y(PicZ0)), c0 = V(Math.Max(p.X, a.X), Math.Max(p.Y, a.Y)), c1 = V(Math.Min(q.X, b.X), Math.Min(q.Y, b.Y));
            if (c1.X <= c0.X || c1.Y <= c0.Y) return;
            GameHud.Picture(dl, "rk_" + name + size, c0, c1, V((c0.X - p.X) / (q.X - p.X), (c0.Y - p.Y) / (q.Y - p.Y)), V((c1.X - p.X) / (q.X - p.X), (c1.Y - p.Y) / (q.Y - p.Y)), (byte)(255 * alpha));
        }
        bool empty = u == Fleet.Upper.None && !booster;
        if (pad) Layer("tower", empty ? 0.85f : 0.62f - 0.3f * near);
        if (booster) { if (pad) Layer("booster_on", 1); Layer("booster", pad ? near : 1); }
        if (u != Fleet.Upper.None) Layer(u switch { Fleet.Upper.Hls => "hls", Fleet.Upper.Cargo => "cargo", Fleet.Upper.Depot => "depot", _ => "ship" }, 1);
        if (pad)
        {
            // it goes out into the card at its edges
            Col full = new(9, 11, 14, 255), none = new(9, 11, 14, 0);
            Grad(dl, V(a.X, b.Y - 34), b, none, none, full, full);
            Grad(dl, a, V(a.X + 26, b.Y), full, none, none, full);
            Grad(dl, V(b.X - 26, a.Y), b, none, full, full, none);
        }
        if (lit == 0) return;
        float z1 = lit == 2 ? 35 : u == Fleet.Upper.Depot ? 92.5f : 87.5f, z0 = lit == 2 ? -39.5f : 33;
        float2 m0 = V(Math.Max(X(-8.5f), a.X + 1), Math.Max(Y(z1), a.Y + 1)), m1 = V(Math.Min(X(8.5f), b.X - 2), Math.Min(Y(z0), b.Y - 2));
        const float k = 12;
        foreach (int sx in new[] { 0, 1 })
            foreach (int sy in new[] { 0, 1 })
            {
                float2 c = V(sx == 0 ? m0.X : m1.X, sy == 0 ? m0.Y : m1.Y);
                dl.AddLine(c, c + V(sx == 0 ? k : -k, 0), Blue, 2);
                dl.AddLine(c, c + V(0, sy == 0 ? k : -k), Blue, 2);
            }
    }
}
