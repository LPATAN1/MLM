using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;
using static KittenJeb.Game.Base.HudKit;

namespace KittenJeb.Game.Base;

/// <summary>
/// What every robot and machine is doing, over its head in the RTS view (user 11-19: "no sé qué están haciendo"): a coloured dot and two or
/// three words - green at work, blue on the way, yellow waiting or idle, red stuck, teal charging. Close up the words, far off the dot only;
/// the mouse over one: the whole story. Also the lines the CREW panel lists (GameHud).
/// </summary>
internal static class WorkTags
{
    public static bool Show = true;

    public readonly record struct Tag(string Label, Col Col, string Detail);

    private static readonly Col Working = new(96, 222, 128, 255), Moving = new(90, 170, 255, 255), Waiting = new(250, 192, 64, 255),
        Problem = new(244, 86, 72, 255), Charge = new(70, 200, 230, 255);

    public static string ItemShort(Item it) => it switch
    {
        Item.IngotFe => "Fe", Item.IngotAl => "Al", Item.IngotSi => "Si", Item.IngotTi => "Ti", Item.IngotAlSi => "AlSi", Item.IngotCu => "Cu",
        Item.O2Bottle => "O2", Item.H2Bottle => "H2", Item.WaterBottle => "water",
        _ => Short(BaseCatalog.Of(it).Name).Split(' ')[0].ToLowerInvariant(),
    };

    private static string Verb(Work w) => w switch
    {
        Work.Weld => "Welding", Work.Bolt => "Bolting", Work.Place => "Placing", Work.Compact => "Compacting", Work.Survey => "Surveying",
        Work.Stake => "Staking out", Work.Test => "Testing", Work.Cable => "Cabling", Work.Rack => "Racking", _ => "Working",
    };

    private static string Time(double s) => KittenJeb.Util.Dur.Of(s);

    public static Tag Of(Optimus.Bot b)
    {
        string bat = $"battery {b.Battery * 100:0} %";
        if (b.At == Optimus.Where.Seat) return new Tag(b.Battery < 0.999 ? $"Charging {b.Battery * 100:0}%" : "In crate", b.Battery < 0.999 ? Charge : Waiting, $"In its crate - {bat}");
        if (b.At == Optimus.Where.Inside) return new Tag("At the crate", Moving, $"In or out of its crate - {bat}");
        if (b.Fall != Optimus.FallState.None) return new Tag("Getting up", Problem, "It fell over and is getting up");
        if (b.Hold) return new Tag("On hold", Waiting, "Stopped by you (AUTO WORK gives it back)");
        BaseJobs.Job? j = BaseJobs.Of(b);
        if (j != null)
        {
            double still = Optimus.Clock - j.LastProgress;
            string what = j.What;
            if (still > 30 && j.Step != 3) return new Tag($"Stuck {Time(still)}", Problem, $"{what}\nNot getting anywhere for {Time(still)} (let go at 90 s) - {bat}");
            string lbl;
            Col c = Moving;
            if (j.Act != null) { lbl = "At the controls"; c = Working; }
            else if (j.Round) lbl = "Control round";
            else if (j.Cab != null) { lbl = j.TakeUp ? "Taking up cable" : j.Step == 3 ? "Laying cable" : "Getting a reel"; c = j.Step == 3 ? Working : Moving; }
            else if (j.Store)
            {
                string n = j.N > 1 ? $"{j.N} " : "";
                lbl = b.Carry != Item.None ? $"Carrying {n}{ItemShort(j.StoreItem)}" : $"Fetching {n}{ItemShort(j.StoreItem)}";
            }
            else if (j.E != null)
            {
                if (j.Step == 3 || b.WorkKind != Work.None) { lbl = Verb(j.E.Work); c = Working; }
                else if (j.Step == 0 || j.Step == 8) lbl = "Getting a tool";
                else if (j.Step == 5) lbl = "Getting a jack";
                else if (j.Haul) lbl = b.Carry != Item.None ? $"Bringing {ItemShort(j.E.Needs)}" : $"Fetching {ItemShort(j.E.Needs)}";
                else lbl = b.Carry != Item.None ? $"Bringing {ItemShort(j.E.Needs)}" : j.E.Needs != Item.None && j.Step == 1 ? $"Fetching {ItemShort(j.E.Needs)}" : "To the site";
            }
            else lbl = j.Step == 10 ? "Returning jack" : j.Step == 9 ? "Returning tool" : "Getting ready";
            return new Tag(lbl, c, $"{what}\n{bat}{(b.Tool != Tool.None ? $" - {BaseCatalog.Of(b.Tool).Name} in hand" : "")}");
        }
        if (b.Battery < 0.30) return new Tag($"Low battery {b.Battery * 100:0}%", Problem, "Going back to charge");
        if (b.Task.StartsWith("CHARGING")) return new Tag($"Charging {b.Battery * 100:0}%", Charge, b.Task);
        if (b.Task.Contains("BLOCKED") || b.Task.Contains("LOST")) return new Tag("Stuck", Problem, b.Task);
        if (Crews.Of(b) is var (cs, _, role)) return new Tag(b.Goal != null ? "To its post" : "At its post", b.Goal != null ? Moving : Working, $"{Crews.Role(role)} of {cs.Name}\n{b.Task}");
        if (b.Goal != null) return new Tag("Walking", Moving, b.Task);
        return new Tag("Idle", Waiting, $"Nothing to do right now - {bat}");
    }

    public static Tag Of(MiningMachines.Machine m)
    {
        if (m.WaitFor > 15 || m.StillT > 30)
        {
            double t = Math.Max(m.WaitFor, m.StillT);
            string why = m.BlockedBy < 0 ? "a robot in the way" : m.BlockedBy > 0 ? "another machine in the way" : "not moving";
            return new Tag($"Stuck {Time(t)}", Problem, $"{m.Task}\n{why} for {Time(t)}");
        }
        string bat = $"battery {m.BatteryJ / Math.Max(1, m.CapJ) * 100:0} %";
        (string l, Col c) = m.State switch
        {
            "dig" => ("Digging", Working),
            "loading" => (m.Kind == "hauler" ? $"Loading {m.LoadKg:0}/{MiningMachines.HaulerCapKg:0} kg" : m.Kind == "truck" ? $"Loading {m.LoadKg / 1000:0}/{MiningMachines.TruckCapKg / 1000:0} t" : "Loading", Working),
            "dump" => ("Unloading", Working),
            "scan" => ("Scanning", Working),
            "drill" => ("Drilling", Working),
            "charge" => ($"Charging {m.BatteryJ / Math.Max(1, m.CapJ) * 100:0}%", Charge),
            "tocharge" => ("To charge", Moving),
            "todump" => ("To the refinery", Moving),
            "toloader" => (m.LoadingId < 0 ? "To the drill" : "To the excavator", Moving),
            "toexit" => ("Loaded", Moving),
            "full" => ("Hopper full", Waiting),
            "wait" => ("Waiting", Waiting),
            "park" or "idle" => ("Idle", Waiting),
            _ => ("Driving", Moving),
        };
        return new Tag(l, c, $"{m.Task}\n{bat}");
    }

    /// <summary>A crate on the ground, in words (428; bench MARSLIFT=1): who has it, how far it is, what the player may do. stage null: nobody at it.</summary>
    internal static Tag Crate(StarAntCarry.Stage? stage, int at, int of, bool goes, bool placed, bool onLift, bool robots, bool open) => stage switch
    {
        StarAntCarry.Stage.Approach => new($"StarAnts coming {at}/{of}", Moving, "They get under it one by one, from its open side"),
        StarAntCarry.Stage.Enter => new("StarAnts getting under it", Moving, "Then they lift it"),
        StarAntCarry.Stage.Lift => new("Being lifted", Working, "Off the ground in a moment"),
        StarAntCarry.Stage.Carry => goes ? new(placed ? "To its place" : onLift ? "Off the lift" : "On its way", Moving, "Right click on the ground: another place for it") : new("Where does it go?", Waiting, "Click it, then right click the ground where you want it. Q/E turn it"),
        StarAntCarry.Stage.Lower or StarAntCarry.Stage.Exit => new("Being set down", Working, "The StarAnts come out from under it"),
        _ => onLift ? new("On the lift", Waiting, "It has to leave before the lift can go up: click it, then right click the ground where it goes") : robots && !open ? new("Robots inside", Good, "Click it: OPTIMUS OUT, ALL OUT") : new("In its place", Good, "Click it, then right click the ground to move it"),
    };

    /// <summary>A StarAnt, in words.</summary>
    internal static Tag Ant(double battery, bool carrying, bool team, bool going)
    {
        string bat = $"battery {battery * 100:0} %";
        return battery < 0.10 ? new($"Low battery {battery * 100:0}%", Problem, $"{bat}: the lift's platform charges it") : carrying ? new("Carrying", Working, $"Under its load - {bat}") : team ? new("To its crate", Moving, $"Getting under it - {bat}")
            : going ? new("Driving", Moving, $"Where you sent it - {bat}") : new("Free", Waiting, $"Select four and right click a crate - {bat}");
    }

    /// <summary>The crates, the StarAnts, the rovers and Mars' own machines (428): until then only the robots and the miners had one of these.</summary>
    private static IEnumerable<(double3 at, double far, Tag t, string name)> Others(Celestial body)
    {
        foreach (Vehicle v in Rover.RoverOps.Vehicles())
        {
            if (v is KittenEva || v.Parent != body) continue;
            double3 at = StarAnt.CcfOf(v), up = double3.Normalize(at);
            if (CargoLift.IsCrate(v))
            {
                StarAntCarry.Job? j = StarAntCarry.OfCrate(v); bool robots = OptimusCrate.Is(v);
                yield return (at + up * 2.9, 400, Crate(j?.Stage, j?.Next ?? 0, j?.Ants.Length ?? 0, j is { HasGoal: true } or { Aligning: true }, j is { HasPlace: true }, CargoLift.OutwardZ(at) != null, robots, robots && !OptimusCrate.Stowed(v)),
                    robots ? OptimusCrate.Name(v) + " crate" : CargoLift.IsSupply(v) ? "Supplies" : "Crate");
            }
            else if (StarAnt.Is(v))
            {
                StarAntCarry.Job? j = StarAntCarry.OfAnt(v);
                yield return (at + up * 0.9, j is { Holding: true } ? 0 : 90, Ant(StarAnt.BatteryFraction(v), j is { Holding: true }, j != null, StarAnt.IsMoving(v)), v.Id);          // (under a crate: the crate says it)
            }
            else if (Rover.RoverOps.Is(v) && Rover.RoverOps.Grounded(v))
            {
                double b = Rover.RoverOps.BatteryFraction(v); bool go = Rover.RoverOps.Moving(v);
                yield return (at + up * 3.4, 600, new Tag(b < 0.1 ? $"Low battery {b * 100:0}%" : go ? "Driving" : $"Parked {b * 100:0}%", b < 0.1 ? Problem : go ? Moving : Good, $"Pressurised rover - battery {b * 100:0} %"), v.Id);
            }
        }
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if (!s.Complete && !MarsBase.MarsWorks.Ready(s) || s.Body != body.Id) continue;
            if (MarsBase.MarsWorks.Of(s) is { } p)
            {
                bool stop = p.Status.StartsWith("NO ", StringComparison.Ordinal);
                yield return (s.Origin + s.Up * 7, 700, new Tag(p.RateKgH > 1 ? $"Propellant {p.RateKgH:#,0} kg/h" : p.Full ? "Tanks full" : stop ? "No power" : "Stopped", p.RateKgH > 1 ? Working : p.Full ? Good : stop ? Problem : Waiting,
                    $"{p.Status}\noxygen {p.LoxKg / 1000:0.0} t, methane {p.Ch4Kg / 1000:0.0} t in its tanks"), s.Name);
            }
            else if (MarsBase.MarsSqd.Of(s) is { } r)
            {
                var (l, c) = r.Phase switch
                {
                    MarsBase.MarsSqd.Phase.Rest => ("Ready to refuel", Waiting), MarsBase.MarsSqd.Phase.Joined => r.RateKgH > 1 ? ($"Filling {r.RateKgH / 1000:0.0} t/h", Working) : ("Joined to the ship", Good),
                    MarsBase.MarsSqd.Phase.Out => ("To the ship", Moving), MarsBase.MarsSqd.Phase.Back => ("Going back", Moving), _ => ("Setting up", Working),
                };
                yield return (s.Origin + s.Up * 5, 700, new Tag(l, c, r.Status.Length > 0 ? r.Status : "Click it to connect it to a ship"), s.Name);
            }
        }
    }

    private static (float2 p, double dist)? Project(Camera cam, Celestial body, double3 ccf)
    {
        Vehicle? rv = Program.ControlledVehicle;
        if (rv == null || rv.Parent != body) return null;
        double3 ego = cam.GetPositionEgo(rv) + (ccf - Optimus.CcfOf(rv)).Transform(body.GetCcf2Cce());
        float2 s = cam.EgoToScreen(ego);
        if (float.IsNaN(s.X)) return null;
        return (Program.MainViewport.Position + s, ego.Length());
    }

    /// <summary>The tags over the robots and machines (RTS view): the hovered one's story in a tooltip.</summary>
    public static void Draw(Camera cam, ImDrawListPtr dl, float2 mouse, Celestial body)
    {
        if (!Show) return;
        var items = new List<(float2 p, double d, Tag t, string name)>();
        foreach (Optimus.Bot b in Optimus.AllBots())
        {
            if (b.At != Optimus.Where.Out || b.Body is not KittenEva k || k.IsDisposed || k.Parent != body) continue;
            double3 c = Optimus.CcfOf(k);
            if (Project(cam, body, c + double3.Normalize(c) * 2.25) is (float2 p, double d) && d < 400) items.Add((p, d, Of(b), $"Optimus {b.Name}"));
        }
        foreach (MiningMachines.Machine m in MiningMachines.All)
        {
            if (m.Body != body.Id) continue;
            double h = m.Kind == "bwe" ? 13 : m.Kind == "truck" ? 5 : m.Kind == "hauler" ? 1.9 : 3.2;
            if (Project(cam, body, m.Pos + double3.Normalize(m.Pos) * h) is (float2 p, double d) && d < 900) items.Add((p, d, Of(m), m.Name));
        }
        foreach (var (at, far, t, name) in Others(body))
            if (far > 0 && Project(cam, body, at) is (float2 p, double d) && d < far) items.Add((p, d, t, name));
        (Tag t, string name)? hover = null;
        foreach (var (p, d, t, name) in items.OrderByDescending(x => x.d))
        {
            bool near = d < 140;
            if (!near)
            {
                if (t.Col == Problem) Beacon(dl, p, t.Col, 4); else Dot(dl, p, t.Col, 4);
                if ((mouse - p).Length() < 8) hover = (t, name);
                continue;
            }
            float w = W(t.Label, 12) + 28, x0 = p.X - w / 2, y0 = p.Y - 11;
            bool bad = t.Col == Problem;
            float pu = bad ? Pulse(1.4) : 0;
            if (bad) CutFill(dl, V(x0 - 3, y0 - 3), V(x0 + w + 3, y0 + 25), 8, A(Problem, (byte)(30 + 60 * pu)));
            CutFill(dl, V(x0, y0), V(x0 + w, y0 + 22), 6, new Col(10, 16, 26, 222));
            CutEdge(dl, V(x0, y0), V(x0 + w, y0 + 22), 6, A(t.Col, (byte)(170 + 85 * pu)), 1.3f);
            Box(dl, V(x0 + 7, y0 + 7), V(x0 + 15, y0 + 15), t.Col, 0);
            Box(dl, V(x0 + 7, y0 + 7), V(x0 + 15, y0 + 10), new Col(255, 255, 255, 70), 0);
            // a little stem down to the robot
            dl.AddLine(V(p.X, y0 + 22), V(p.X, y0 + 30), A(t.Col, 150), 1.5f);
            Txt(dl, V(x0 + 21, y0 + 4), Text, t.Label, 12);
            if (mouse.X >= x0 && mouse.X <= x0 + w && mouse.Y >= y0 && mouse.Y <= y0 + 22) hover = (t, name);
        }
        if (hover is (Tag ht, string hn))
        {
            string[] lines = ht.Detail.Split('\n');
            float w = Math.Max(CapsW(hn.ToUpperInvariant(), 13) + 10, lines.Max(l => W(l, 12))) + 24, h = 30 + lines.Length * 17;
            float2 a = mouse + V(16, 10);
            GamePanel(dl, a, a + V(w, h), ht.Col, 7);
            Header(dl, a, a + V(w, h), hn.ToUpperInvariant(), ht.Col, "", "", 7, 22);
            for (int i = 0; i < lines.Length; i++) Txt(dl, a + V(12, 27 + i * 17), i == 0 ? Text : Muted, lines[i], 12);
        }
    }
}
