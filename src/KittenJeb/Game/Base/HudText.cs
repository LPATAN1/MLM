using System.Collections.Generic;

namespace KittenJeb.Game.Base;

/// <summary>
/// The short lines the HUD shows (user 11-19: "menos texto ... que no parezca generado"): one line a building or a menu entry, what it is
/// for in the player's words. The long technical text (Blueprint.Info) stays for the tooltips that ask for detail.
/// </summary>
internal static class HudText
{
    private static readonly Dictionary<string, string> Blurbs = new()
    {
        ["habitat"] = "Home for 4 crew. Air, heat and light.",
        ["solar"] = "Four sun-tracking panels. Your first power.",
        ["solar_t2"] = "A tall mast of moon-made panels. Catches the low sun.",
        ["solar_t3"] = "Big solar tower. Serious power from lunar silicon.",
        ["lamp"] = "Lights up the work at night.",
        ["battery"] = "Keeps the base running through the dark.",
        ["battery_t2"] = "A container of batteries. Days of reserve.",
        ["battery_t3"] = "The reactor's reserve. It never lets the salt freeze.",
        ["nuke_mini"] = "A tiny reactor from the Earth. Power day and night for ten years.",
        ["pad"] = "Where the ships land and unload.",
        ["charger"] = "Rovers and excavators charge here.",
        ["plant"] = "Turns regolith into oxygen and metal. Needs 2 Optimus.",
        ["cells"] = "Extra cells for the refinery. More oxygen and metal.",
        ["printer"] = "Prints beams, plates and parts from your ingots.",
        ["refinery_t2"] = "Industrial oxygen. Tons a day, if you can power it.",
        ["tank_sphere"] = "Stores one fluid: LOX, methane, hydrogen or water.",
        ["nuke_t4"] = "Thorium reactor. Power day and night.",
        ["fuel_plant"] = "Makes reactor fuel from lunar thorium.",
        ["lab_process"] = "Optimus test your materials. Unlocks research.",
        ["farm"] = "Grows food in washed regolith. Two Optimus run it, or one kitten, faster. Needs water.",
        ["fridge"] = "Holds 12,000 meals. Every kitten within 5 km eats from it by itself.",
        ["robot_charger"] = "Four robots charge here by themselves. Room for eight more lunar robots.",
        ["robot_factory"] = "Order robots and they come off the line. Slower than an Optimus, all from lunar metal.",
        ["lab_science"] = "Kittens do science here. Unlocks research.",
        ["warehouse"] = "Unlimited storage underground. Click it in the colony panel to send the stockpiles down.",
        ["zone:Raw"] = "Pile for ore and regolith.",
        ["zone:Processed"] = "Pile for ingots, bottles and crates.",
        ["zone:Parts"] = "Pile for beams, plates and kits.",
        ["area:prospect"] = "A rover maps what the ground holds.",
        ["area:mine"] = "Excavators dig here and feed the refinery.",
        ["asm_prospector"] = "A rover that maps what the ground holds. The Optimus put it together where you place it.",
        ["asm_excavator"] = "Digs the mine zone, 90 kg a trip. The Optimus put it together where you place it.",
        ["asm_bwe"] = "The big digger. Fills the haul trucks. Needs a lot of beams and 31 m of flat ground.",
        ["asm_truck"] = "Carries 20 t from the big digger or a T2 drill. The Optimus put it together where you place it.",
        ["drill_t1"] = "Digs up every material, water too. Goes only on a hole where a kitten took a core. Mini haulers empty it.",
        ["drill_t2"] = "The big one: 24 t an hour. Goes only on a core hole. Haul trucks empty it.",
        [MarsBase.MarsWorks.FarmId] = "A fuel works with its own ice wells. Nearly a ship's propellant a day.",
        ["mars_plant"] = "Turns Mars' air and ice into methane and oxygen for the ships.",
        ["mars_sqd"] = "Drives to a ship, plugs in and fills it.",
        ["mars_pad"] = "Melted ground with a wall: where the ships land.",
        ["mars_rtg"] = "Small power, day and night, in any dust storm.",
        ["splitter"] = "Turns water into oxygen and hydrogen, by pipe or in bottles.",
        ["deploy:hauler"] = "Roll a printed mini hauler out of the stockpile. It works by itself.",
        ["deliver:reactor"] = "Bring the reactor module from Earth.",
        ["deliver:rover"] = "Bring the Nomad from Earth: a house on wheels.",
        [Crew.SpawnKitten.Id] = "Put a kitten where you click, or straight into a rover. Free.",
        ["pipe"] = "Connect buildings with a buried pipe.",
        ["ship:hls"] = "Send an HLS to lunar orbit.",
    };

    public static string Blurb(string id, string fallback) => Blurbs.TryGetValue(id, out string? s) ? s : fallback;
}
