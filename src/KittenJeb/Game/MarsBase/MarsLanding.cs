using System;
using System.Linq;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// A Starship on Mars (user 01-01-2027): the same belly flop, flip and burn as at home, with everything the Earth's numbers tie to a height or a speed
/// worked out from the air over the landing place (ThinAir). Works round any world with air too thin to slow the ship to a fall.
/// The places are those SpaceX and JPL chose (Golombek et al., LPSC 2021, abstract 2420, table 1). docs/MARTE.md
/// </summary>
internal static class MarsLanding
{
    public readonly record struct Place(string Name, double Lat, double Lon, string Why);

    public static readonly Place[] Places =
    {
        new("AP-1 Arcadia Planitia", 39.80, 202.10, "the safest of them all, ice under the plain"),
        new("AP-9 Arcadia Planitia", 40.02, 203.35, "the thickest ice, a little rough"),
        new("EM-16 Erebus Montes", 39.89, 192.03, "beside a glacier under rubble"),
        new("PM-1 Phlegra Montes", 35.23, 163.95, "the nearest to the equator: more Sun"),
        new("AP-8 Arcadia Planitia", 40.75, 201.30, "smooth, ice close to the surface"),
        new("EM-15 Erebus Montes", 39.75, 195.62, "smooth, beside a small glacier"),
        new("PM-7 Phlegra Montes", 36.43, 162.16, "the safest of Phlegra"),
    };

    /// <summary>A big piece of ground to come down somewhere in: the ship looks for the best place of it by itself (ZoneSearch). Radius in m.</summary>
    public readonly record struct Zone(string Name, double Lat, double Lon, double Radius, string Why);
    public static readonly Zone[] Zones =
    {
        new("Arcadia Planitia", 39.90, 202.30, 60_000, "flat, with ice under the plain"),
        new("Erebus Montes", 39.80, 194.00, 60_000, "hills with glaciers between them"),
        new("Phlegra Montes", 35.80, 163.00, 50_000, "the nearest to the equator: more Sun"),
    };

    /// <summary>A ship that flies on its belly, round a world whose air cannot slow it to a fall.</summary>
    public static bool Can(Vehicle v)
    {
        try
        {
            if (v.Orbit?.Parent is not Celestial c || !StarshipControl.IsShip(v) || StarshipControl.IsHls(v)) return false;
            return ThinAir.Is(KsaBridge.Planet(c), v.TotalMass, Cda(v), 0);
        }
        catch { return false; }
    }

    /// <summary>Straight in, a miss along the way below this (m) is left to the lift in the air: the jets, three minutes at x1, moved it by nothing worth it (tools/MarsSim, 427).</summary>
    internal const double StraightTrim = 250e3;

    internal static double Cda(Vehicle v) => StarshipControl.TryBelly(v, out Vec3 b) ? KsaBridge.KsaDragArea(v, KsaBridge.D(b)) : 1200;

    /// <summary>The landing's settings for thin air; nothing changes at the Earth.</summary>
    public static void Tune(Vehicle v, LandingSettings s, double mass, double siteRadius)
    {
        var p = KsaBridge.Planet(v.Orbit.Parent); double cda = Cda(v), ground = siteRadius - p.Radius;
        if (Falls(v)) mass = Math.Min(mass, Dry(v) + Keep(v, siteRadius));          // what it lets out before the air does not count
        ThinAir.Tune(s, p, mass, cda, ground);
        if (Falls(v)) { s.AutoBoostback = s.CoastCorrections = false; s.EntryTrimMinMiss = StraightTrim; s.BankCosPlan = new Core.Orbital.StraightEntry().Up; Log.Info($"'{v.Id}': straight into the air from between the planets: its lift and its jets bring it to the place, no engine until the landing burn"); }
        if (s.BurnAhead) Log.Info(FormattableString.Invariant($"'{v.Id}': thin air: {p.DensityAt(ground):0.0000} kg/m3 on the ground, it would still fall at {ThinAir.FallSpeed(p, mass, cda, ground):0} m/s: the engines stop it, the glide aims beyond the place"));
    }

    /// <summary>Propellant (kg) to keep for the landing with the load on board, a fifth over what it needs on paper.</summary>
    public static double Keep(Vehicle v, double siteRadius)
    {
        var p = KsaBridge.Planet(v.Orbit.Parent); double cda = Cda(v), ground = siteRadius - p.Radius, dry = Dry(v), keep = 50_000;
        if (Falls(v) && KeepStraight(p, dry, cda, ground) is var k && double.IsFinite(k)) return k;
        for (int i = 0; i < 12; i++) { double n = Need(p, dry + keep, cda, ground); if (!double.IsFinite(n)) break; keep = (keep + 1.2 * n) / 2; }
        return keep;
    }

    /// <summary>Home from far away: it falls into the Earth's air out of a long way, much faster than from a low orbit.</summary>
    public static bool FastIn(Vehicle v) { try { return v.Orbit is { Eccentricity: > 0.12 } o && o.Parent is Celestial { Id: "Earth" } c && o.Periapsis - c.MeanRadius < 110e3; } catch { return false; } }
    /// <summary>That entry's settings (435): its lift alone brings it to the tower, planned as the trip home planned it. No engine until the landing burn, no jets for a miss its lift takes.</summary>
    public static void TuneFast(Vehicle v, LandingSettings s)
    {
        if (!FastIn(v)) return; s.AutoBoostback = s.CoastCorrections = false; s.EntryTrimMinMiss = StraightTrim; s.BankCosPlan = MarsTrip.HomeUp; Log.Info(FormattableString.Invariant($"'{v.Id}': into the air from far away: its lift brings it to the place, no engine until the landing burn"));
    }

    /// <summary>It comes from between the planets and no orbit holds it.</summary>
    public static bool Falls(Vehicle v) => v.Orbit is { Eccentricity: >= 1 };

    /// <summary>Propellant (kg) to come down with after a straight entry, for a ship of this weight without any: flown landings took up to 1.5 of the sum on paper with the air 15 % thinner than thought. Infinite: too heavy.</summary>
    public static double KeepStraight(Core.Physics.PlanetModel p, double dry, double cda, double ground)
    {
        double keep = 50_000; for (int i = 0; i < 40; i++) { double n = 1.6 * Need(p, dry + keep, cda, ground); if (!double.IsFinite(n) || n > 260_000) return double.PositiveInfinity; if (Math.Abs(n - keep) < 200) break; keep = Math.Max((keep + n) / 2, 30_000); } return keep;
    }
    public static double Dry(Vehicle v) => v.TotalMass - Vent.TankPropellant(v);

    // three sea-level Raptors, as the landing burn flies them
    private const double Thrust = 3 * 2.60e6, Flow = 3 * 2.45e6 / (327 * 9.80665);
    private static double Need(PlanetModelRef p, double mass, double cda, double ground) => ThinAir.Propellant(p.P, mass, cda, Thrust, Flow, ground, new LandingSettings { BellyFlop = true, FlipLeadTime = 7 });
    private readonly record struct PlanetModelRef(Core.Physics.PlanetModel P) { public static implicit operator PlanetModelRef(Core.Physics.PlanetModel p) => new(p); }

    /// <summary>The landing's propellant (kg) at this weight, asked from anywhere.</summary>
    public static double NeedAt(Vehicle v, Celestial body, double mass, double ground) => Need(KsaBridge.Planet(body), mass, Cda(v), ground);

    private static (string id, double at, double need, double has) _told;
    /// <summary>What it needs and what it has (kg), looked at once a second.</summary>
    public static (double need, double has) Propellant(Vehicle v, double ground)
    {
        double now = Environment.TickCount64 / 1000.0;
        if (_told.id != v.Id || now - _told.at > 1) _told = (v.Id, now, Need(KsaBridge.Planet(v.Orbit.Parent), v.TotalMass, Cda(v), ground), Vent.TankPropellant(v));
        return (_told.need, _told.has);
    }

    /// <summary>LAND at a place: the flight computer waits for the pass, brakes out of the orbit and flies it down.</summary>
    public static string Land(Vehicle v, double lat, double lon, string name)
    {
        if (v.Orbit?.Parent is not Celestial c) return "not in orbit";
        if (KsaBridge.OnGround(v)) return "it stands on the ground";
        if (lon > 180) lon -= 360;
        var l = Autopilots.For(v).Landing; string tower = l.CatchTowerId; l.CatchTowerId = "";
        l.TargetMode = LandingTargetMode.Coordinates; l.TargetLat = lat; l.TargetLon = lon;
        if (!Autopilots.For(v).Engage(DriverKind.Landing)) { l.CatchTowerId = tower; return "LAND refused: " + l.Status; }
        Log.Info(FormattableString.Invariant($"'{v.Id}': landing on {c.Id} at {name} ({lat:0.000}, {lon:0.000})"));
        return $"Landing at {name}";
    }

    public static string LandOn(Vehicle v, Base.BaseWorld.Site pad)
    {
        if (!Base.BasePads.Free(pad, v)) return $"{pad.PadName}: {Base.BasePads.State(pad, v)}";
        return Base.BasePads.LandOn(v, pad);
    }
}
