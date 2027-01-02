using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Econ;

/// <summary>What the rockets cost (user 12-25: "las v3 más baratas, las cargo algo más unos 150M, y la HLS unos 200M"; a booster 100 M; filling both 0.5 M) and the
/// hangar (Hangar.cs): what came back can fly again.</summary>
internal static partial class Fleet
{
    public const double Booster = 100e6, Ship = 100e6, Depot = 100e6, CargoShip = 150e6, BayShip = 120e6, Hls = 200e6, Sat = 1e6, Fill = 0.5e6;
    /// <summary>An engine bought by itself. A vehicle's price has its engines in it: those that are already paid for come off.</summary>
    public const double Raptor = 1e6, RaptorVac = 1.5e6;
    /// <summary>Propellant of a whole stack, ship and booster (user 12-27: "unos 20M ambos"). A tanker's flight costs Fill.</summary>
    public const double Propellant = 20e6;
    /// <summary>The flights that fill a ship in orbit for the Moon.</summary>
    public const int Tankers = 12;

    /// <summary>Bay: the ship V3 with the payload bay (user 12-31). Written in the saved games by its number: new ones at the end.</summary>
    public enum Upper { None, Ship, Hls, Depot, Cargo, Bay }

    /// <summary>What its hull is to the factory, the stands and the arms: the one with the bay is a ship V3 like any other.</summary>
    public static Upper HullOf(Upper u) => u == Upper.Bay ? Upper.Ship : u;

    /// <summary>What a vehicle is made of, for the books.</summary>
    public readonly record struct Made(bool Booster, Upper Upper, int Sats);

    /// <summary>How many of each stage a vehicle holds (two ships docked are one vehicle).</summary>
    public readonly record struct Census(int Boosters, int Ships, int Hls, int Cargo, int Depots, int Sats)
    {
        /// <summary>Ships V3 with the payload bay; not in Ships.</summary>
        public int Bays { get; init; }
        /// <summary>The refuelling port is on a ship V3 of it.</summary>
        public bool Port { get; init; }
        /// <summary>The Mars landing legs are on a ship V3 of it.</summary>
        public bool Legs { get; init; }
        public int Of(Upper u) => u switch { Upper.Ship => Ships, Upper.Hls => Hls, Upper.Cargo => Cargo, Upper.Depot => Depots, Upper.Bay => Bays, _ => Boosters };
        public int Uppers => Ships + Bays + Hls + Cargo + Depots;
        public bool Any => Boosters + Uppers > 0;
        public Upper Top => Depots > 0 ? Upper.Depot : Cargo > 0 ? Upper.Cargo : Hls > 0 ? Upper.Hls : Bays > 0 ? Upper.Bay : Ships > 0 ? Upper.Ship : Upper.None;
    }

    public static Census Count(IEnumerable<string> parts)
    {
        int b = 0, tanks = 0, depot = 0, ship = 0, cargo = 0, bay = 0, sats = 0; bool port = false, legs = false;
        foreach (string id in parts)
        {
            if (id == "KJV3_BOOSTER_CORE") b++;
            else if (id.StartsWith("KJ_DEPOT_TANK", StringComparison.Ordinal)) depot++;
            else if (id == CargoLiftGeo.Nose) cargo++;
            else if (id == "KJHLS_TANK") tanks++;
            else if (id is "KJ_STARLINK_V3" or "KJ_STARLINK_V3C") sats++;
            else if (id == "KJV3_SHIP_CORE") ship++;
            else if (id == V3CargoGeo.Part) bay++;
            else if (id == RefuelPort.Part) port = true;
            else if (id == MarsBase.LegGeo.Part) legs = true;
        }
        bay = Math.Min(bay, ship);
        return new Census(b, ship - bay, Math.Max(0, tanks - cargo), cargo, depot, sats) { Bays = bay, Port = port, Legs = legs };
    }

    public static Made Of(IEnumerable<string> parts) { Census c = Count(parts); return new Made(c.Boosters > 0, c.Top, c.Sats); }
    public static Census CountOf(Vehicle v) { var l = new List<string>(); foreach (Part p in v.Parts.Parts) l.Add(p.Template.Id); return Count(l); }

    public static double PriceOf(Upper u) => u switch { Upper.Ship => Ship, Upper.Hls => Hls, Upper.Depot => Depot, Upper.Cargo => CargoShip, Upper.Bay => BayShip, _ => 0 };
    public static string NameOf(Upper u) => u switch { Upper.Ship => "Ship V3", Upper.Hls => "HLS", Upper.Depot => "Depot", Upper.Cargo => "Cargo ship", Upper.Bay => "Ship V3 Cargo", _ => "" };
}
