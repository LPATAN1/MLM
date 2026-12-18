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
        ["lab_science"] = "Kittens do science here. Unlocks research.",
        ["warehouse"] = "Unlimited storage underground. Robots load the lift.",
        ["zone:Raw"] = "Pile for ore and regolith.",
        ["zone:Processed"] = "Pile for ingots, bottles and crates.",
        ["zone:Parts"] = "Pile for beams, plates and kits.",
        ["area:prospect"] = "A rover maps what the ground holds.",
        ["area:mine"] = "Excavators dig here and feed the refinery.",
        ["deliver:prospector"] = "Unload a prospecting rover.",
        ["deliver:excavator"] = "Unload a drum excavator.",
        ["deliver:bwe"] = "Unload a bucket-wheel excavator. Fills the trucks.",
        ["deliver:truck"] = "Unload a 20 t haul truck.",
        ["deliver:reactor"] = "Bring the reactor module from Earth.",
        ["pipe"] = "Connect buildings with a buried pipe.",
        ["ship:hls"] = "Send an HLS to lunar orbit.",
    };

    public static string Blurb(string id, string fallback) => Blurbs.TryGetValue(id, out string? s) ? s : fallback;
}
