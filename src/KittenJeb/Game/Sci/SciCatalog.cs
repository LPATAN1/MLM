using System.Collections.Generic;

namespace KittenJeb.Game.Sci;

/// <summary>What a thing of the kit is.</summary>
internal enum Kind
{
    Cart, Station, Rtg, RtgCask, Battery, Solar, Seismo, Retro, HeatFlow, Drill, Magneto, SolarWind, Dust, Leaf, Lda, LdaBox, Reel,
    Tongs, Scoop, Rake, Hammer, CoreTube, SampleBox, ColdBox, Gnomon, Flag,
    CaseS, CaseM, CaseL, CaseTall, CaseLong,
    Lamp, Flood, Air,                   // (saved by number: new ones at the end)
    DeepCore, WaterBottle, O2Bottle, H2Bottle,       // the drill sites (12-23)
}

/// <summary>How a kitten holds it.</summary>
internal enum Hold { Arms, Hand, Reel, Drill }

/// <summary>The set-up mini game an instrument needs once it is on the ground (Game/Sci/SciGames.cs).</summary>
internal enum Setup { None, Level, AimEarth, SunDial, Booms, Water, Station }

internal sealed record KindDef(
    Kind K, string Name, string What, int Model, int CarryModel, double Kg, Hold Hold, bool Instrument, Setup Setup, double PowerW,
    double PtsPerHour, bool Cable, int Stock, double Radius, double CarryUp = 0.0);

/// <summary>
/// The surface science kit of the HLS (user 12-14): the real things an Artemis crew sets out and the tools of field geology, at kitten scale.
/// Masses are Earth masses (on the Moon a sixth of the weight). Power in W from the central station's bus. Science points per hour of good
/// data (with the set-up's quality 0-1); phase 5 (money, missions, the RTS) reads them from SciLedger.
/// </summary>
internal static class SciCatalog
{
    private static readonly Dictionary<Kind, KindDef> Defs = new();

    static SciCatalog()
    {
        void D(KindDef d) => Defs[d.K] = d;
        D(new(Kind.Cart, "Tool cart", "Like Apollo 14's MET: two mesh wheels, a tray with tie-downs and a tool rack. Carried folded, unfolded on the ground.",
            SciGeo.Cart, SciGeo.Cart, 12, Hold.Arms, false, Setup.None, 0, 0, false, 1, 0.55));
        D(new(Kind.Station, "Central station", "The heart of the ALSEP: it shares out the power, collects each experiment's data over its cable and sends it to Earth with its S-band antenna.",
            SciGeo.Station, SciGeo.StationPacked, 25, Hold.Arms, true, Setup.Station, 12, 0, false, 1, 0.35));
        D(new(Kind.Rtg, "Radioisotope generator (RTG)", "Like the SNAP-27: a beryllium cylinder with 8 fins; the plutonium-238 is loaded into it from the cask. 73 W day and night for years.",
            SciGeo.Rtg, SciGeo.Rtg, 20, Hold.Arms, true, Setup.None, 0, 0, true, 1, 0.3));
        D(new(Kind.RtgCask, "RTG fuel cask", "Graphite cask with the plutonium-238 capsule (about 700 °C). It comes out with the transfer tool: take it easy, on Apollo 12 it got stuck.",
            SciGeo.RtgCask, SciGeo.RtgCask, 11, Hold.Arms, false, Setup.None, 0, 0, false, 1, 0.15));
        D(new(Kind.Battery, "Battery (2 kWh)", "Sodium-ion. Keeps what the RTG and the panels have to spare for the lunar night and the peaks.",
            SciGeo.Battery, SciGeo.Battery, 14, Hold.Arms, true, Setup.None, 0, 0, true, 2, 0.2));
        D(new(Kind.Solar, "Deployable solar panel (240 W)", "Unfolded and turned to the Sun by hand. At the south pole the Sun nearly skims the horizon.",
            SciGeo.Solar, SciGeo.SolarPacked, 9, Hold.Arms, true, Setup.SunDial, 0, 0, true, 1, 0.5));
        D(new(Kind.Seismo, "Seismometer (LEMS)", "Listens to moonquakes and meteorite impacts. It has to be levelled and turned north with its gnomon; the silver skirt keeps the ground at a constant temperature.",
            SciGeo.Seismo, SciGeo.SeismoPacked, 9, Hold.Arms, true, Setup.Level, 7, 30, true, 1, 0.45));
        D(new(Kind.Retro, "Laser retroreflector", "100 silica cubes: lasers from Earth bounce off it and measure the Earth-Moon distance to the centimetre. No power, no cable: just point it well at the Earth.",
            SciGeo.Retro, SciGeo.RetroPacked, 15, Hold.Arms, true, Setup.AimEarth, 0, 18, false, 1, 0.35));
        D(new(Kind.HeatFlow, "Heat flow", "Two probes in 2.5 m holes made with the drill: they measure how much heat comes out of the Moon's interior.",
            SciGeo.Heatflow, SciGeo.Heatflow, 8, Hold.Arms, true, Setup.None, 9, 26, true, 1, 0.25));
        D(new(Kind.Drill, "Lunar drill", "Battery rotary-percussive drill with fibreglass rods. It makes the heat flow holes and takes deep cores.",
            SciGeo.Drill, SciGeo.Drill, 13, Hold.Drill, false, Setup.None, 0, 0, false, 1, 0.2));
        D(new(Kind.Magneto, "Magnetometer", "Three arms with fluxgate sensors: it measures the Moon's fossil magnetic field. While it calibrates, move more than 15 m away (the suit is metal).",
            SciGeo.Magneto, SciGeo.MagnetoPacked, 9, Hold.Arms, true, Setup.Booms, 10, 22, true, 1, 0.6));
        D(new(Kind.SolarWind, "Solar wind spectrometer", "Seven Faraday cups looking at the sky: they count the Sun's particles. Take the cover off and turn it to the Sun.",
            SciGeo.Swind, SciGeo.Swind, 6, Hold.Arms, true, Setup.SunDial, 6, 20, true, 1, 0.2));
        D(new(Kind.Dust, "Dust detector", "Three solar cells that get dirty with the dust everything kicks up: it measures how much dust falls.",
            SciGeo.Dust, SciGeo.Dust, 1.5, Hold.Hand, true, Setup.Level, 1, 6, true, 1, 0.1));
        D(new(Kind.Leaf, "Plant chamber (LEAF)", "Artemis III: plants in a sealed dome with LED light and water. Fill the tank and watch the plants grow for days and days.",
            SciGeo.Leaf, SciGeo.Leaf, 7, Hold.Arms, true, Setup.Water, 25, 24, true, 1, 0.25));
        D(new(Kind.Lda, "Dielectric probe (LDA)", "Artemis III: two prongs pushed into the regolith measure how it conducts electricity (water, ice, metals). One measurement at each different spot.",
            SciGeo.Lda, SciGeo.Lda, 1.2, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.LdaBox, "Dielectric probe unit", "Logs the probe's measurements and passes them to the central station.",
            SciGeo.LdaBox, SciGeo.LdaBox, 3, Hold.Arms, true, Setup.None, 5, 0, true, 1, 0.15));
        D(new(Kind.Reel, "Cable reel (40 m)", "Flat orange cable. Plug one end into a device, walk paying it out and plug the other end into the station.",
            SciGeo.Reel, SciGeo.Reel, 4, Hold.Reel, false, Setup.None, 0, 0, false, 4, 0.15));
        D(new(Kind.Tongs, "Sample tongs", "For picking up stones without bending down (the suit will not let you).", SciGeo.Tongs, SciGeo.Tongs, 0.6, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.Scoop, "Sample scoop", "A scoop with a sieve for the regolith.", SciGeo.Scoop, SciGeo.Scoop, 0.6, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.Rake, "Rake", "Takes walnut-sized pebbles out of the regolith.", SciGeo.Rake, SciGeo.Rake, 0.7, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.Hammer, "Geology hammer", "Breaks rocks and drives the core tubes.", SciGeo.Hammer, SciGeo.Hammer, 0.8, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.CoreTube, "Core tube", "Driven with the hammer, it brings up a column of regolith with its layers unmixed.", SciGeo.CoreTube, SciGeo.CoreTube, 0.5, Hold.Hand, false, Setup.None, 0, 0, false, 4, 0.05));
        D(new(Kind.SampleBox, "Sample box (ALSRC)", "Aluminium box with a knife-edge seal: the samples reach Earth in lunar vacuum.", SciGeo.SampleBox, SciGeo.SampleBox, 6.5, Hold.Arms, false, Setup.None, 0, 0, false, 2, 0.22));
        D(new(Kind.ColdBox, "Cold container", "Double-walled flask for the ice of the shadowed craters: below -100 °C all the way to Earth.", SciGeo.ColdBox, SciGeo.ColdBox, 5, Hold.Arms, false, Setup.None, 0, 0, false, 1, 0.13));
        D(new(Kind.Gnomon, "Gnomon", "Set beside each sample before the photo: its shadow gives the Sun's direction, and it carries the colour scale.", SciGeo.Gnomon, SciGeo.Gnomon, 0.4, Hold.Hand, false, Setup.None, 0, 0, false, 1, 0.1));
        D(new(Kind.CaseS, "Small transport case", "Aluminium case with fitted foam, latches and a handle: this is how each device travels.", SciGeo.CaseS, SciGeo.CaseS, 4, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.2));
        D(new(Kind.CaseM, "Medium transport case", "Aluminium case with fitted foam, latches and a handle: this is how each device travels.", SciGeo.CaseM, SciGeo.CaseM, 6, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.29));
        D(new(Kind.CaseL, "Large transport case", "Aluminium case with fitted foam, latches and a handle: this is how each device travels.", SciGeo.CaseL, SciGeo.CaseL, 9, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.39));
        D(new(Kind.CaseTall, "Tall transport case", "Tall aluminium case, with fitted foam, latches and a handle.", SciGeo.CaseTall, SciGeo.CaseTall, 6, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.23));
        D(new(Kind.CaseLong, "Long transport case", "Long aluminium case (the drill and its rods).", SciGeo.CaseLong, SciGeo.CaseLong, 5, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.52));
        D(new(Kind.Lamp, "Work light", "Folding LED tower: tripod, its own battery and a mast that slides 2.6 m up. Set it down, unfold it and aim it with the mouse. 15 h at normal, or for ever with a cable to a powered network.",
            SciGeo.LightBody, SciGeo.LightPacked, 9, Hold.Arms, false, Setup.None, 0, 0, true, 0, 0.22));
        D(new(Kind.Flood, "Flood light", "Small LED lamp on a tubular frame. Set it on the ground and tilt it with the mouse: for the ship, a work place or a crater. 12 h at normal, or a cable.",
            SciGeo.FloodFrame, SciGeo.FloodPacked, 3, Hold.Arms, false, Setup.None, 0, 0, true, 0, 0.16));
        D(new(Kind.Air, "Air and water station", "Four cylinders with 96 kitten-hours of oxygen and water, and the CO2 cartridges. Two 15 m hoses: connect one to refill the suit, or leave it on and work around. Filled again aboard the ship.",
            SciGeo.LsStation, SciGeo.LsStation, 46, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.29));
        // the drill sites (12-23, docs/DRILLS.md): drawn with the base's models (SciDraw.BasePack)
        D(new(Kind.DeepCore, "Deep core", "Three metres of the ground in its case, in sections. Studied on the bench of a habitat or the science module, it tells what a drill will bring up there.",
            SciDraw.BasePack + Base.BaseGeo.CoreTube, SciDraw.BasePack + Base.BaseGeo.CoreTube, 9, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.21));
        D(new(Kind.WaterBottle, "Bottle of water", "40 kg of clean water. For a splitter, an air and water station, or the stockpile.",
            SciDraw.BasePack + Base.BaseGeo.ItemBottleWater, SciDraw.BasePack + Base.BaseGeo.ItemBottleWater, 46, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.3));
        D(new(Kind.O2Bottle, "Bottle of oxygen", "10 kg of oxygen. For a habitat, an air and water station, or the stockpile.",
            SciDraw.BasePack + Base.BaseGeo.ItemBottleO2, SciDraw.BasePack + Base.BaseGeo.ItemBottleO2, 18, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.3));
        D(new(Kind.H2Bottle, "Bottle of hydrogen", "1 kg of hydrogen, for the stockpile.",
            SciDraw.BasePack + Base.BaseGeo.ItemBottleH2, SciDraw.BasePack + Base.BaseGeo.ItemBottleH2, 9, Hold.Arms, false, Setup.None, 0, 0, false, 0, 0.3));
        D(new(Kind.Flag, "Marker flag", "Marks a work site with its number.", SciGeo.Flag, SciGeo.Flag, 0.2, Hold.Hand, false, Setup.None, 0, 0, false, 6, 0.05));
    }

    public static KindDef Of(Kind k) => Defs[k];

    /// <summary>The kit's scale: 1 = the real hardware's size (user 12-14: "tienen que tener su tamaño real"; 0.55 made them dwarfs). The
    /// cart alone is sized for the kittens (shoulders 0.42 m up, measured) and the HLS (the inner hatch, the cage). Model units times KS = m.</summary>
    public const double KS = 1.0;

    /// <summary>Its size as carried / packed (m): across (x), along (y), height - the cart's tray packs by it (SciCart).</summary>
    public static (double x, double y, double h) Size(Kind k) => k switch
    {
        Kind.Station => (0.47, 0.37, 0.30),
        Kind.Rtg => (0.42, 0.42, 0.66),
        Kind.RtgCask => (0.27, 0.19, 0.49),
        Kind.Battery => (0.31, 0.21, 0.25),
        Kind.Solar => (0.51, 0.40, 0.12),
        Kind.Seismo => (0.37, 0.37, 0.22),
        Kind.Retro => (0.51, 0.51, 0.16),
        Kind.HeatFlow => (0.46, 0.22, 0.17),
        Kind.Drill => (0.42, 0.97, 0.16),             // lying along the tray
        Kind.Magneto => (0.34, 0.34, 0.48),
        Kind.SolarWind => (0.31, 0.31, 0.30),
        Kind.Dust => (0.13, 0.13, 0.43),
        Kind.Leaf => (0.41, 0.41, 0.38),
        Kind.LdaBox => (0.26, 0.15, 0.12),
        Kind.Reel => (0.30, 0.24, 0.29),
        Kind.SampleBox => (0.42, 0.27, 0.27),
        Kind.ColdBox => (0.31, 0.24, 0.36),
        Kind.Cart => (0.70, 1.30, 0.62),
        Kind.Lamp => (0.37, 0.37, 0.66),
        Kind.Flood => (0.32, 0.21, 0.32),
        Kind.Air => (0.52, 0.42, 0.70),
        Kind.CaseS => (0.38, 0.32, 0.30),
        Kind.CaseM => (0.58, 0.44, 0.38),
        Kind.CaseL => (0.78, 0.58, 0.44),
        Kind.CaseTall => (0.46, 0.46, 0.76),
        Kind.CaseLong => (0.30, 1.04, 0.26),
        Kind.DeepCore => (0.42, 0.10, 0.16),
        Kind.WaterBottle or Kind.O2Bottle or Kind.H2Bottle => (0.94, 0.28, 0.30),
        _ => (0.10, 0.10, 0.10),
    };

    // ------------------------------------------------------------------ transport cases (user 12-14: "en cajas")
    public static bool IsCase(Kind k) => k is Kind.CaseS or Kind.CaseM or Kind.CaseL or Kind.CaseTall or Kind.CaseLong;

    /// <summary>The case an instrument travels in (None: it has none - boxes, the cask, tools).</summary>
    public static Kind? CaseOf(Kind k) => k switch
    {
        Kind.Station or Kind.Solar or Kind.Seismo or Kind.HeatFlow or Kind.SolarWind => Kind.CaseM,
        Kind.Retro or Kind.Leaf => Kind.CaseL,
        Kind.Battery or Kind.LdaBox => Kind.CaseS,
        Kind.Rtg or Kind.Magneto => Kind.CaseTall,
        Kind.Drill => Kind.CaseLong,
        _ => null,
    };

    public static int LidModel(Kind k) => k switch
    {
        Kind.CaseS => SciGeo.CaseSLid, Kind.CaseM => SciGeo.CaseMLid, Kind.CaseL => SciGeo.CaseLLid, Kind.CaseTall => SciGeo.CaseTallLid, _ => SciGeo.CaseLongLid,
    };

    public const double CaseLidH = 0.06;
    public const double CaseFloor = 0.03;      // the hollow case's foam floor top (sci_props.case)

    /// <summary>The parts of a kind that sit in the cart's tool holsters instead of the tray.</summary>
    public static bool InHolster(Kind k) => k is Kind.Tongs or Kind.Scoop or Kind.Rake or Kind.Hammer or Kind.Lda or Kind.Gnomon or Kind.Flag or Kind.CoreTube;
    public static IEnumerable<KindDef> All => Defs.Values;

    /// <summary>The hand tools that ride in the cart's holsters.</summary>
    public static bool IsHandTool(Kind k) => Of(k).Hold == Hold.Hand;

    // ------------------------------------------------------------------ samples
    public enum Rock { Basalt, Anorthosite, Breccia, Glass, Ice, Regolith, Core, Fines }

    public static string RockName(Rock r) => r switch
    {
        Rock.Basalt => "basalt",
        Rock.Anorthosite => "anorthosite",
        Rock.Breccia => "breccia",
        Rock.Glass => "orange glass",
        Rock.Ice => "icy regolith",
        Rock.Regolith => "regolith",
        Rock.Core => "core",
        _ => "pebbles",
    };

    public static int RockModel(Rock r) => r switch
    {
        Rock.Basalt => SciGeo.RockBasalt,
        Rock.Anorthosite => SciGeo.RockAnorthosite,
        Rock.Breccia => SciGeo.RockBreccia,
        Rock.Glass => SciGeo.RockGlass,
        _ => SciGeo.RockIce,
    };

    /// <summary>Science points a returned sample is worth per kg (rarer = more), before the documentation bonus.</summary>
    public static double PtsPerKg(Rock r) => r switch
    {
        Rock.Basalt => 40, Rock.Anorthosite => 70, Rock.Breccia => 60, Rock.Glass => 140, Rock.Ice => 260, Rock.Regolith => 30, Rock.Core => 120, _ => 50,
    };
}
