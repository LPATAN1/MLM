using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using G = KittenJeb.Game.Base.BaseGeo;
using C = KittenJeb.Game.OptimusCrateGeo;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The Optimus crate on the colony's grid (user 12-23: "por qué no se cargan los optimus, podríamos conectar la caja de optimus con un cable a la red
/// eléctrica?"). It was fed by its own panels only: in the lunar night its 70 kWh went and the robots stood plugged in, flat, beside a 175 kW reactor.
/// A junction pedestal beside every crate that stands on the ground within reach of a power building, with its lead to the crate's wall: a site like
/// any other, staked out by itself, bolted down by the Optimus and cabled by the grid's own plan (BasePower). It fills the crate's bank.
/// </summary>
internal static class CrateLink
{
    public const string BpId = "crate_link";
    /// <summary>The most it draws: the 14 places charging at once would take 35 kW; the bank evens it out.</summary>
    public const double MaxW = 25000;
    private const double Off = 2.2, AtY = 2.3, ReachM = 390;        // the pedestal: off the flank (clear of the ports' walk), near the end of the crate

    private static readonly Dictionary<int, Vehicle> CrateOfSite = new();
    private static readonly Dictionary<int, double> Ask = new(), Lost = new();
    private static readonly Dictionary<string, (double3 at, double since)> Still = new();
    private static double _lookAt, _sayAt;
    private static readonly Dictionary<string, int> Restaked = new();

    /// <summary>The crates (vehicle ids) kept off the grid: to be moved (user 12-24: "si quiero mover la caja primero deberán quitar lo del cable"). Their
    /// link is taken apart by the robots and not staked out again till the crate has been set down in its new place, or the player plugs it in.</summary>
    public static readonly HashSet<string> Unplugged = new();

    public static void Reset() { Unplugged.Clear(); Restaked.Clear(); CrateOfSite.Clear(); Ask.Clear(); Lost.Clear(); Still.Clear(); Emergency = false; _lookAt = 0; }

    /// <summary>The link standing by a crate, if any.</summary>
    public static Site? LinkOf(Vehicle v) => v.Parent is Celestial c && StarAnt.CcfOf(v) is var at ? Sites.FirstOrDefault(s => Is(s) && s.Body == c.Id && (s.Origin - at).Length() < 6.5) : null;

    /// <summary>Off the grid: "" when nothing is joined to it (it can be moved), else what is being done about it.</summary>
    public static string Unplug(Vehicle v)
    {
        Unplugged.Add(v.Id);
        if (LinkOf(v) is not Site link) return "";
        if (!link.Demolish) Dismantle.Begin(link);
        if (LinkOf(v) == null) return "";
        return "its power cable comes off first: the Optimus are taking up the cable and the junction";
    }

    public static string PlugIn(Vehicle v)
    {
        Unplugged.Remove(v.Id);
        if (LinkOf(v) is Site { Demolish: true } link) Dismantle.Cancel(link);
        return "the Optimus join it to the grid";
    }

    /// <summary>A crate's bank is empty and it is not on the grid: BaseJobs lets two robots on their reserve build the link, and nothing else.</summary>
    public static bool Emergency { get; private set; }

    public static bool Is(Site s) => s.Bp.Id == BpId;
    public static bool Touches(BasePower.Cable c) => Sites.Any(s => Is(s) && (s.Id == c.A || s.Id == c.B));

    public static Blueprint Bp()
    {
        var b = new Blueprint
        {
            Id = BpId, Name = "Crate power link", Consumer = true, HasPad = false,
            Info = "Joins an Optimus crate to the colony's grid: its battery is kept full day and night, so the robots always find charge at their ports. Staked out by itself beside every crate; the Optimus bolt it down and lay its cable.",
            PadCentre = new double2(0, 0), PadHalf = new double2(0.5, 0.5),
        };
        var st = new StageDef { Name = "Link", Info = "the junction beside the crate and its lead to the crate's wall" };
        // no tool: the robots may be on their last few per cent
        st.Elements.Add(new ElementDef { Name = "junction", Model = G.Junction, At = double3.Zero, Work = Work.Place, Seconds = 8, Spot = new double3(0, -0.8, 0) });
        st.Elements.Add(new ElementDef { Name = "lead to the crate", Model = G.Cable, At = new double3(0, 0.12, 0.03), Scale = new double3(1, Off - 0.10, 1), Work = Work.Place, Seconds = 5, Spot = new double3(0.8, 0.6, 0), Order = 1 });
        b.Stages.Add(st);
        return b;
    }

    private static double3 Flat(double3 v, double3 up) => v - up * double3.Dot(v, up);

    /// <summary>Once a frame, before the grid's step.</summary>
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _lookAt < 1) return;
        _lookAt = wall;
        CrateOfSite.Clear();
        Emergency = false;
        var crates = new List<Vehicle>();
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (v is not KittenEva && !v.IsDisposed && v.Parent is Celestial && OptimusCrate.Is(v)) crates.Add(v);
        foreach (Vehicle v in crates)
        {
            var cel = (Celestial)v.Parent;
            double3 at = StarAnt.CcfOf(v), up = double3.Normalize(at);
            if (Unplugged.Contains(v.Id))
            {
                // on its way with a team: joined again wherever it is set down
                if (StarAntCarry.OfCrate(v) != null) { Unplugged.Remove(v.Id); continue; }
                Still.Remove(v.Id);
                if (LinkOf(v) is Site off) { if (!off.Demolish) Dismantle.Begin(off); Told.Remove(v.Id); }
                else if (Told.Add(v.Id)) BaseUi.Say($"{OptimusCrate.Name(v)}: its power cable is off, it can be moved");
                continue;
            }
            // standing on the ground, not on a deck or in a team's arms, for 5 s
            if (!v.Situation.HasAnyContact() || StarAntCarry.OfCrate(v) != null || StarAntCarry.Holds(v)) { Still.Remove(v.Id); continue; }
            if (!Still.TryGetValue(v.Id, out var st) || (st.at - at).Length() > 0.5) { Still[v.Id] = (at, wall); continue; }
            if (wall - st.since < 5) continue;
            Site? link = Sites.FirstOrDefault(s => Is(s) && s.Body == cel.Id && (s.Origin - at).Length() < 6.5);
            if (StarAntCarry.MovedSince(v) > 0.15) continue;                 // not where it was set down: it is put back first (StarAntCarry.KeepPlace)
            if (link != null && !link.Demolish && Restaked.GetValueOrDefault(v.Id) < 3 && Astray(v, link, up))
            {
                Restaked[v.Id] = Restaked.GetValueOrDefault(v.Id) + 1;
                // staked out beside a crate that stood crooked (12-24): the crate is back on its feet, the link goes to its new wall
                Log.Info($"Base: {link.Name} is not at its crate's wall any more: staked out again");
                Dismantle.Now(link);
                link = null;
            }
            if (link == null)
            {
                // only with something to join it to
                Site? near = Sites.Where(s => !Is(s) && s.Body == cel.Id && BasePower.IsPower(s) && BasePower.JunctionUp(s)).OrderBy(s => (BasePower.JunctionCcf(s) - at).Length()).FirstOrDefault();
                if (near == null || (BasePower.JunctionCcf(near) - at).Length() > ReachM) continue;
                double3 goal = BasePower.JunctionCcf(near), best = default;
                double bd = double.MaxValue;
                int bestSx = 1, bestSy = 1;
                foreach (int sx in new[] { -1, 1 })
                    foreach (int sy in new[] { -1, 1 })
                    {
                        double3 p = Optimus.CrateToCcf(v, new double3(sx * (C.W / 2 + Off), sy * AtY, 0));
                        double d = (p - goal).Length() + (Sites.Any(s => s.Kind != "zone" && s.Bp.HasPad && InPad(s, p)) ? 1000 : 0);
                        if (d < bd) { bd = d; best = p; bestSx = sx; bestSy = sy; }
                    }
                double3 wallAt = Optimus.CrateToCcf(v, new double3(bestSx * C.W / 2, bestSy * AtY, 0));
                link = NewSite(BaseCatalog.Blueprints[BpId], cel, best, double3.Normalize(Flat(wallAt - best, up)));
                link.Priority = 1;
                Log.Info($"Base: {link.Name} staked out beside '{v.Id}', {(goal - best).Length():0} m from {near.Name}");
                BaseUi.Say("the Optimus crate gets its own power link: the robots cable it to the grid");
            }
            CrateOfSite[link.Id] = v;
            bool live = link.Complete && MiningWorld.SupplyOf(link) > 0.05;
            if (!live && OptimusCrate.Of(v).BankJ < 0.03 * OptimusCrate.BankCapJ)
            {
                Emergency = true;
                if (wall - _sayAt > 60) { _sayAt = wall; BaseUi.Say("OPTIMUS CRATE: its battery is empty and it is not on the grid - two robots use their reserve to link it"); }
            }
        }
        // its crate taken away: the link goes (looked for 20 s: after a load the vehicles come a little later than the sites)
        foreach (Site s in Sites.Where(Is).ToList())
        {
            if (CrateOfSite.ContainsKey(s.Id) || crates.Any(v => (StarAnt.CcfOf(v) - s.Origin).Length() < 6.5)) { Lost.Remove(s.Id); continue; }
            if (!Lost.TryGetValue(s.Id, out double since)) { Lost[s.Id] = wall; continue; }
            if (wall - since < 20 || crates.Count == 0) continue;
            Lost.Remove(s.Id); Ask.Remove(s.Id);
            Log.Info($"Base: {s.Name}: its crate is gone, taken away");
            Remove(s);
        }
    }

    private static readonly HashSet<string> Told = new();

    /// <summary>The link is not at any of the four places it is staked out at beside the crate.</summary>
    private static bool Astray(Vehicle v, Site link, double3 up)
    {
        foreach (int sx in new[] { -1, 1 })
            foreach (int sy in new[] { -1, 1 })
                if (Flat(Optimus.CrateToCcf(v, new double3(sx * (C.W / 2 + Off), sy * AtY, 0)) - link.Origin, up).Length() < 0.5) return false;
        return true;
    }

    private static bool InPad(Site s, double3 p)
    {
        double3 l = s.ToLocal(p);
        return Math.Abs(l.X - s.Bp.PadCentre.X) < s.Bp.PadHalf.X + 0.4 && Math.Abs(l.Y - s.Bp.PadCentre.Y) < s.Bp.PadHalf.Y + 0.4;
    }

    /// <summary>What a link asks of the grid: the crate's own loads and its bank's charge.</summary>
    public static double DemandW(Site s)
    {
        double w = 0;
        if (s.Complete && CrateOfSite.TryGetValue(s.Id, out Vehicle? v) && !v.IsDisposed)
        {
            OptimusCrate.State st = OptimusCrate.Of(v);
            w = Math.Min(MaxW, OptimusCrate.LoadW(v, st) + Math.Max(0, OptimusCrate.BankCapJ - st.BankJ) / 60);
        }
        Ask[s.Id] = w;
        return w;
    }

    /// <summary>What the grid gives a crate now (W).</summary>
    public static double GridW(Vehicle v)
    {
        foreach (var (id, c) in CrateOfSite) if (c == v) return Ask.GetValueOrDefault(id) * (SiteById(id) is Site s ? MiningWorld.SupplyOf(s) : 0);
        return 0;
    }

    private static Site? SiteById(int id) => Sites.FirstOrDefault(s => s.Id == id);
}
