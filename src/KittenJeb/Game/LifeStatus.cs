using System;
using System.Collections.Generic;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// What KSA's life support says about a vehicle, read once for every screen that shows it (user 12-13: the HLS cabin's
/// LIFE page and the flight computer's LIFE tab): kittens and seats, the stores (oxygen and water in the crew tanks, meals
/// and LiOH canisters in the habitats), how long each lasts (KSA's own forecast, with RegenScrubber's recycling in it) and
/// our ECLSS systems (PowerConsumers KJ_CO2Scrubber / KJ_WaterRecovery / KJ_O2Generator) with their switches.
/// </summary>
internal static class LifeStatus
{
    public sealed class Sys
    {
        public required string Name, What;
        public required PowerConsumer Module;
        public bool On, Running;
        public double W;
    }

    public static bool Has { get; private set; }
    public static bool LsEnabled { get; private set; } = true;
    public static int Kittens, Seats, Zones;
    public static double AirKg, WaterKg;
    public static int Meals, Canisters;
    public static double AirS, WaterS, FoodS, ScrubS, WorstS;
    public static string Limit = "";
    public static bool AirShort, WaterShort, FoodShort, ScrubShort;
    public static OutsideAir Outside;
    public static readonly List<Sys> Systems = new();
    public static double SystemsW;

    private static readonly List<LifeSupportForecast> Fc = new();
    private static Vehicle? _for;
    private static double _at = double.NegativeInfinity;

    /// <summary>Reads the vehicle (at most every 0.5 s of real time per vehicle).</summary>
    public static void Read(Vehicle? v)
    {
        double now = Environment.TickCount64 / 1000.0;
        if (ReferenceEquals(v, _for) && now - _at < 0.5) return;
        _for = v; _at = now;
        Has = false; Systems.Clear(); SystemsW = 0;
        Kittens = Seats = Zones = Meals = Canisters = 0; AirKg = WaterKg = 0;
        AirS = WaterS = FoodS = ScrubS = WorstS = double.PositiveInfinity; Limit = "";
        AirShort = WaterShort = FoodShort = ScrubShort = false;
        if (v == null || v.IsDisposed) return;
        try
        {
            LsEnabled = Universe.Rules.LifeSupport;
            PartTree tree = v.Parts;
            var zones = tree.EnsureHabitatZones();
            var moles = tree.Moles.States;
            Zones = zones.Length;
            ModuleStateful<Habitat, LifeSupportState, EmptyStruct, EmptyStruct>.TryGetFrom(tree.States, out var hs);
            foreach (var z in zones)
            {
                Kittens += z.CountKittens();
                Seats += z.Seats.Count + z.Wearers;
                foreach (var h in z.Habitats)
                {
                    Meals += h.CountMeals(moles);
                    Canisters += h.CountCanisters(moles);
                }
                if (hs != null)
                {
                    var st = hs.States[z.Lead.StatesIdx];
                    AirShort |= st.IsAirShort; WaterShort |= st.IsWaterShort; FoodShort |= st.IsFoodShort; ScrubShort |= st.IsScrubberShort;
                }
            }
            LifeSupport.SumCrewTanks(tree, moles, null, out float air, out float water);
            AirKg = air; WaterKg = water;
            Outside = v.LastOutsideAir;
            Fc.Clear();
            LifeSupport.ComputeFlightZoneForecasts(tree, Outside, Fc);
            var w = LifeSupport.FindWorst(Fc);
            if (w.Kittens > 0)
            {
                AirS = LifeSupportForecast.ToSeconds(w.AirRemaining);
                WaterS = LifeSupportForecast.ToSeconds(w.WaterRemaining);
                FoodS = LifeSupportForecast.ToSeconds(w.FoodRemaining);
                ScrubS = LifeSupportForecast.ToSeconds(w.ScrubberRemaining);
                WorstS = LifeSupportForecast.ToSeconds(w.Remaining);
                Limit = w.FindLimitSupply().ToString().ToUpperInvariant();
            }
            var pcs = tree.PowerConsumers;
            if (pcs != null)
                foreach (var m in pcs.Modules)
                {
                    string id = m.TemplateId ?? "";
                    string? name = id.StartsWith(RegenScrubber.KeyPrefix, StringComparison.Ordinal) ? "CO2 SCRUBBER"
                                 : id.StartsWith(RegenScrubber.WaterPrefix, StringComparison.Ordinal) ? "WATER RECOVERY"
                                 : id.StartsWith(RegenScrubber.O2Prefix, StringComparison.Ordinal) ? "OXYGEN GENERATOR" : null;
                    if (name == null) continue;
                    string what = name switch
                    {
                        "CO2 SCRUBBER" => "AMINE SWING BEDS, NO CANISTERS USED",
                        "WATER RECOVERY" => $"{RegenScrubber.WaterRecovered:P0} OF THE WATER BACK",
                        _ => $"O2 FROM WATER, {RegenScrubber.O2FromCo2:P0} BACK FROM THE CO2",
                    };
                    var s = new Sys { Name = name, What = what, Module = m, On = m.IsOn, Running = m.IsSwitchedOn(), W = m.Consumed.Value() };
                    Systems.Add(s);
                    if (s.Running) SystemsW += s.W;
                }
            Has = Zones > 0 || Systems.Count > 0;
        }
        catch (Exception ex) { Log.Debug($"life status: {ex.Message}"); }
    }

    /// <summary>Turns a system on (KSA's automatic power switch) or off.</summary>
    public static void Toggle(Sys s)
    {
        try { s.Module.SetMode(s.On ? PowerSwitchMode.Off : PowerSwitchMode.Auto); _at = double.NegativeInfinity; }
        catch (Exception ex) { Log.Debug($"life status: switch: {ex.Message}"); }
    }

    private static string NameOf(string kind) => kind switch { "co2" => "CO2 SCRUBBER", "water" => "WATER RECOVERY", "o2" => "OXYGEN GENERATOR", _ => "" };

    /// <summary>The station's physical buttons (HlsInteract): co2 / water / o2 switch one system, alloff all of them.</summary>
    public static void Press(Vehicle host, string kind)
    {
        _for = null;
        Read(host);
        if (kind == "alloff")
        {
            bool anyOn = Systems.Exists(s => s.On);
            foreach (var s in Systems) if (s.On == anyOn) Toggle(s);   // all off, or (all already off) all back on
            Msg = anyOn ? "ALL OFF: RUNNING ON THE RESERVES" : "ALL ON";
        }
        else
        {
            var s = Systems.Find(x => x.Name == NameOf(kind));
            if (s == null) { Msg = "THIS SHIP DOES NOT HAVE THAT SYSTEM"; }
            else { Toggle(s); Msg = s.Name + (s.On ? ": OFF" : ": ON"); }
        }
        MsgAt = KsaBridge.Now;
        _for = null;
    }

    /// <summary>What a physical button does, for the label under the mouse (as the other cabin buttons).</summary>
    public static string ButtonLabel(Vehicle host, string kind)
    {
        Read(host);
        if (kind == "alloff") return Systems.Exists(s => s.On) ? "Life support: all off (switch to the reserves)" : "Life support: all on";
        var s = Systems.Find(x => x.Name == NameOf(kind));
        string n = kind switch { "co2" => "CO2 scrubber", "water" => "Water recovery", _ => "Oxygen generator" };
        return s == null ? $"{n} (not installed)" : n + (s.On ? ": switch off" : ": switch on");
    }

    /// <summary>The last button's answer and when (the station's screen shows it a few seconds).</summary>
    public static string Msg = "";
    public static double MsgAt;

    /// <summary>"12.3 DAYS", "5.2 H", "UNLIMITED".</summary>
    public static string Span(double s)
    {
        if (!double.IsFinite(s) || s > 86400.0 * 365 * 50) return "UNLIMITED";
        if (s >= 86400 * 365) return FormattableString.Invariant($"{s / (86400 * 365.25):0.0} YEARS");
        return KittenJeb.Util.Dur.Of(s, caps: true);
    }

    /// <summary>0 good, 1 low (under a day, KSA's own warning), 2 critical (under an hour).</summary>
    public static int Level(double s) => s < 3600 ? 2 : s < 86400 ? 1 : 0;
}
