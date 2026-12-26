using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The robots' charging station (user 12-25: "una estacion pequeñita que se conecta a la red electrica que permite cargar hasta 4 robots"): four places on the
/// grid for Optimus and lunar robots alike. A robot that needs a charge takes the nearest free place, its own port or one of these (Optimus.GoCharge); who
/// stands where is the robots' own (Bot.ChargeSite / ChargeK), so any number of stations works. Model: factory_props.py, rob_station.
/// </summary>
internal static class RobotChargers
{
    public const string BpId = "robot_charger";
    public const int Places = 4;
    public const double IdleW = 60, PadX = 0.60, PadY = 0.64;
    public static readonly double3 Glass = new(1.232, 0, 1.02);

    public static bool Is(Site s) => s.Bp.Id == BpId;
    public static bool Ready(Site s) => Is(s) && s.Complete && !s.Demolish;

    /// <summary>Place k: where the robot stands, its back to the column; step: a stride out in front of it.</summary>
    public static double3 Place(int k, bool step)
    {
        int side = k < 2 ? -1 : 1;
        return new double3((k % 2 == 0 ? -1 : 1) * PadX, side * (PadY + (step ? 0.8 : 0)), 0);
    }

    public static bool Charging(Optimus.Bot b) => b.ChargeSite != 0 && b.Task == "CHARGING (PORT)";
    private static bool Holds(Optimus.Bot b) => b.ToPort || b.Backing || b.Task == "CHARGING (PORT)";

    /// <summary>Who has place k (on its way to it, or on it).</summary>
    public static Optimus.Bot? At(Site s, int k) => Optimus.AllBots().FirstOrDefault(b => b.ChargeSite == s.Id && b.ChargeK == k && Holds(b));
    public static int Busy(Site s) => Optimus.AllBots().Count(b => b.ChargeSite == s.Id && Charging(b));
    public static double DemandW(Site s) => s.Complete ? IdleW + Optimus.ChargeW * Busy(s) : 0;

    /// <summary>The site a robot is charging at, or null (none, or taken apart since).</summary>
    public static Site? SiteOf(Optimus.Bot b) => b.ChargeSite == 0 ? null : Sites.FirstOrDefault(s => s.Id == b.ChargeSite && Ready(s));

    /// <summary>The nearest free place with power nearer than 'within' metres; (null, -1): none.</summary>
    public static (Site? s, int k) Nearest(Optimus.Bot b, double3 from, string body, double within)
    {
        (Site?, int) best = (null, -1);
        foreach (Site s in Sites)
        {
            if (!Ready(s) || s.Body != body || MiningWorld.SupplyOf(s) < 0.2 || (s.Origin - from).Length() > within + 3) continue;
            for (int k = 0; k < Places; k++)
            {
                double d = (s.ToCcf(Place(k, true)) - from).Length();
                if (d >= within || At(s, k) is Optimus.Bot o && o != b) continue;
                within = d;
                best = (s, k);
            }
        }
        return best;
    }
}
