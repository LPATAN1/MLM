using System;
using System.Linq;
using KittenJeb.Game.Base;

namespace KittenJeb.Game.Econ;

/// <summary>What the colony's own menu brings from the Earth: it costs its price and its freight (a module already brought by a cargo ship: nothing).</summary>
internal static class Orders
{
    public static double Price(string id)
    {
        if (!Money.On || BaseWorld.DebugFree) return 0;
        switch (id)
        {
            case "deliver:reactor": return Money.S.Modules > 0 ? 0 : Cargo.Ordered(Cargo.Module);
            case "deliver:kit": var (_, kg, usd) = Cargo.Sum(Cargo.FirstBase()); return usd + kg * Cargo.FreightPerKg;
            case "deliver:rover": return Rover.RoverCargo.Usd + Rover.RoverGeo.Kg * Cargo.FreightPerKg;
            case "ship:hls": return Fleet.Hls + Fleet.Propellant + Fleet.Fill * (Fleet.Tankers);
            default: return 0;
        }
    }

    public static string Tag(string id)
    {
        if (id is not ("deliver:reactor" or "deliver:kit" or "deliver:rover" or "ship:hls")) return "";
        if (id == "deliver:reactor" && Money.S.Modules > 0) return $"{Money.S.Modules} in the base";
        double p = Price(id);
        return p > 0 ? Money.Str(p) : "from the cargo";
    }

    public static string Order(string id)
    {
        double p = Price(id);
        if (!Money.CanPay(p)) return $"not enough money: it costs {Money.Str(p)} and there is {Money.Str(Money.S.Usd)}";
        bool ok;
        string said;
        if (id == "deliver:kit") said = ColonyKit.Land(out ok);
        else if (id == "deliver:rover") said = Rover.RoverCargo.Order(out ok);
        else if (id == "ship:hls") { said = BasePads.DeployHls(); ok = said.Contains("going into", StringComparison.Ordinal); }
        else { said = Nuclear.Deliver(); ok = said.StartsWith("the reactor module is down", StringComparison.Ordinal); }
        if (!ok) return said;
        if (id == "deliver:reactor" && Money.S.Modules > 0) { Money.S.Modules--; return said; }
        Money.Pay(p, id switch { "deliver:kit" => "Starter cargo ordered", "ship:hls" => "HLS sent to lunar orbit", "deliver:rover" => "Nomad rover ordered", _ => "T4 reactor module ordered" });
        return p > 0 ? $"{said}   -{Money.Str(p)}" : said;
    }
}
