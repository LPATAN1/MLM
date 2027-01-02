using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game;
using KittenJeb.Game.MarsBase;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

/// <summary>STARSHIP tab: a ship round Mars (any world with thin air) picks where to come down. docs/MARTE.md</summary>
internal static partial class MainWindow
{
    private static int _marsPlace; private static string _marsMsg = "";

    /// <summary>Standing on Mars: the way back up.</summary>
    private static void DrawMarsUp(Vehicle v)
    {
        ImGui.SeparatorText(Lang.S("Liftoff from Mars"));
        var ap = Autopilots.For(v);
        if (ap.DriverKind == DriverKind.MarsAscent)
        {
            Gui.Row("Liftoff", ap.MarsAscent.Status, Gui.Green);
            if (ImGui.Button(Lang.S("STOP THE ASCENT"), new float2(220, 28))) ap.Disengage("by the pilot");
            return;
        }
        double has = Vent.TankPropellant(v) / 1000, need = MarsAscent.Needs(v) / 1000;
        Gui.Row("Propellant", $"{has:0} t aboard, a low orbit takes about {need:0} t", has >= need ? Gui.Green : Gui.Red);
        string no = MarsAscent.WhyNot(v);
        if (no.Length > 0) { Gui.TextWrapped(no); ImGui.BeginDisabled(); }
        if (ImGui.Button(Lang.S("LIFT OFF TO ORBIT"), new float2(220, 28))) _marsMsg = MarsAscent.LiftOff(v);
        if (no.Length > 0) ImGui.EndDisabled();
        Gui.Tip("The ship alone, without a booster: up from the pad, engines off, and a last burn that makes the orbit round. Fill it first with a propellant plant and a refuelling robot (the base's MARS menu).");
        if (_marsMsg.Length > 0) Gui.TextWrapped(_marsMsg);
    }

    /// <summary>From Mars to one of our towers, by itself.</summary>
    private static void DrawMarsHome(Vehicle v)
    {
        if (!MarsTrip.CanHome(v)) return;
        ImGui.SeparatorText(Lang.S("Trip home to the Earth")); string no = MarsTrip.WhyNotHome(v); var l = MarsTrip.NextHome(v);
        if (l.Ready && l.Plan.Ok)
        {
            Gui.Row("Best window", MarsTrip.OfferHome(v));
            if (double.IsFinite(l.Need)) Gui.Row("Propellant", l.Has >= l.Need ? $"{l.Has / 1000:0} t aboard, enough for the way and the catch" : $"{l.Has / 1000:0} t aboard, the way home takes about {l.Need / 1000:0} t", l.Has >= l.Need ? Gui.Green : Gui.Red);
        }
        if (no.Length > 0) { Gui.TextWrapped(no); ImGui.BeginDisabled(); }
        if (ImGui.Button(Lang.S("GO HOME TO THE EARTH"), new float2(220, 28))) _marsMsg = MarsTrip.GoHome(v);
        if (no.Length > 0) ImGui.EndDisabled();
        Gui.Tip("All by itself: it waits for the window, lifts off at the right hour, leaves, corrects its way, brakes some minutes before the air with what it has over and is caught by the tower chosen in LANDING, or by a free one. It takes a full ship. Meanwhile fly something else; before each burn it takes the controls. Keep a tower free for that day, or it comes down in the sea.");
    }

    /// <summary>The whole way there, by itself.</summary>
    private static void DrawMarsTrip(Vehicle v)
    {
        if (MarsTrip.Get(v) is { } t)
        {
            ImGui.SeparatorText(Lang.S(t.Home ? "Trip home to the Earth" : "Trip to Mars")); Gui.TextWrapped(t.Status); double now = KsaBridge.Now;
            if (t.Way.Departure > now) Gui.Row("Departure", "in " + Dur.Of(t.Way.Departure - now));
            if (t.Way.Arrival > now) Gui.Row("Arrival", "in " + Dur.Of(t.Way.Arrival - now));
            if (t.Home && t.S == MarsTrip.Step.Ground) Gui.Row("Liftoff", "in " + Dur.Of(t.LiftAt - now), Gui.Green);
            if (t.Home) Gui.Row("Into the air at", $"{t.Edge / 1000:0.0} km/s");
            Gui.Row(t.Home ? "Caught by" : "Landing place", t.Place, Gui.Green); Gui.Row("Propellant", $"{Vent.TankPropellant(v) / 1000:0} t aboard");
            if (ImGui.Button(Lang.S("STOP THE TRIP"), new float2(220, 28))) MarsTrip.Stop(v, "by the pilot");
            return;
        }
        if (!MarsTrip.Can(v) || MarsLanding.Can(v) && !MarsLanding.Falls(v)) return;
        ImGui.SeparatorText(Lang.S("Trip to Mars"));
        // how it arrives, both with their price, and the zone it looks for its place in
        ImGui.TextDisabled(Lang.S("Arrival"));
        foreach (var (straight, fast, way) in new[] { (true, false, "Straight into the air"), (true, true, "Straight in, six months"), (false, false, "Into an orbit first") })
        {
            var x = MarsTrip.Next(v, straight, fast); string cost = x.Ready && x.Plan.Ok && double.IsFinite(x.Need) ? $"{x.Need / 1000:0} t, {x.Plan.Days:0} days" : x.Ready ? "not possible" : "...";
            if (ImGui.RadioButton(Lang.S(way) + $":  {cost}##mars{straight}{fast}", MarsTrip.StraightIn == straight && (MarsTrip.Fast && straight) == fast)) (MarsTrip.StraightIn, MarsTrip.Fast) = (straight, fast);
        }
        Gui.Tip("Straight in: it meets the air at 5 to 7 km/s and that stops it, with half the propellant. About 4 g, 10 is what the ship holds; one try only. Six months: it leaves faster and brakes with its engines an hour before the air; it takes more propellant, and with less aboard the flight grows longer. Into an orbit first: it brakes with its engines, waits for the place to pass below and comes down slower.");
        DrawMarsZone();
        string no = MarsTrip.WhyNot(v); var l = MarsTrip.Next(v);
        if (l.Ready && l.Plan.Ok)
        {
            Gui.Row("Best window", MarsTrip.Offer(v));
            if (double.IsFinite(l.Need)) Gui.Row("Propellant", $"{l.Has / 1000:0} t aboard, the trip and the landing take about {l.Need / 1000:0} t", l.Has >= l.Need ? Gui.Green : Gui.Red);
            Gui.Row("Landing place", "a free pad of ours, or the best place of " + MarsLanding.Zones[MarsTrip.ZoneAt].Name);
        }
        if (no.Length > 0) { Gui.TextWrapped(no); ImGui.BeginDisabled(); }
        if (ImGui.Button(Lang.S("GO TO MARS"), new float2(220, 28))) _marsMsg = MarsTrip.Go(v);
        if (no.Length > 0) ImGui.EndDisabled();
        Gui.Tip("From a refuelled ship in orbit to the landing, by itself: it waits for the cheapest window, leaves, corrects its way, brakes into a low orbit and comes down. The time goes fast while this ship has the controls; fly something else meanwhile and it takes them back some minutes before each burn. The warp keys always win.");
        if (_marsMsg.Length > 0) Gui.TextWrapped(_marsMsg);
    }

    private static readonly string[] ZoneNames = MarsLanding.Zones.Select(z => $"{z.Name}, {2 * z.Radius / 1000:0} km across").ToArray();
    private static void DrawMarsZone()
    {
        MarsTrip.ZoneAt = Math.Clamp(MarsTrip.ZoneAt, 0, ZoneNames.Length - 1); ImGui.SetNextItemWidth(320); ImGui.Combo(Lang.S("Landing zone") + "##marszone", ref MarsTrip.ZoneAt, Lang.All(ZoneNames), ZoneNames.Length);
        Gui.Tip("The ship looks at the whole zone and comes down by itself at the flattest place of it, away from anything that stands there.");
    }

    private static void DrawMarsLegs(Vehicle v)
    {
        if (!MarsLegs.Has(v) || LandingLegs.State(v) is not { Length: > 0 } state) return;
        bool isOut = state is "EXTENDED" or "EXTENDING", stands = isOut && KsaBridge.OnGround(v); Gui.Row("Landing legs", state.ToLowerInvariant(), Gui.Muted);
        if (stands) ImGui.BeginDisabled();
        if (ImGui.Button(Lang.S(isOut ? "RETRACT LEGS" : "EXTEND LEGS") + "##marslegs", new float2(150, 28))) { if (isOut) _marsMsg = LandingLegs.Retract(v); else LandingLegs.Deploy(v); }
        if (stands) ImGui.EndDisabled();
        Gui.Tip("They come out by themselves some 30 seconds before the landing, and go in after the liftoff. Never for a tower catch.");
    }

    private static void DrawMars(Vehicle v)
    {
        if (MarsLegs.Has(v) || MarsTrip.Get(v) != null || MarsTrip.Can(v) || MarsTrip.CanHome(v)) Gui.TextColored(in Gui.Orange, Lang.S("Mars is EXPERIMENTAL and still in development: save before each trip."));
        DrawMarsLegs(v);
        if (MarsTrip.Get(v) is { Home: true }) { DrawMarsTrip(v); return; }
        DrawMarsHome(v);
        if (MarsAscent.Can(v) || Autopilots.For(v).DriverKind == DriverKind.MarsAscent) { DrawMarsUp(v); return; }
        DrawMarsTrip(v);
        if (MarsTrip.Get(v) != null) return;
        if (!MarsLanding.Can(v) || KsaBridge.OnGround(v) || v.Orbit?.Parent is not Celestial body) return;
        ImGui.SeparatorText(Lang.S("Landing on " + body.Id));
        var land = Autopilots.For(v); bool on = land.DriverKind == DriverKind.Landing;
        if (on) { Gui.Row("Landing at", $"{land.Landing.TargetLat:0.00}, {land.Landing.TargetLon:0.00}", Gui.Green); Gui.TextWrapped(land.Landing.Status ?? ""); if (ImGui.Button(Lang.S("STOP THE LANDING"), new float2(220, 28))) { land.Disengage("by the pilot"); _marsMsg = ""; } return; }
        if (!on && body.Id == "Mars" && !MarsLanding.Falls(v))
        {
            DrawMarsZone(); string not = MarsTrip.WhyNot(v, false); if (not.Length > 0) { Gui.TextWrapped(not); ImGui.BeginDisabled(); }
            if (ImGui.Button(Lang.S("LAND AT THE BEST PLACE"), new float2(220, 28))) _marsMsg = MarsTrip.Go(v, false);
            if (not.Length > 0) ImGui.EndDisabled(); ImGui.TextDisabled(Lang.S("or choose the place yourself"));
        }
        var pads = Game.Base.BasePads.Pads.Where(p => p.Body == body.Id).ToList(); var places = body.Id == "Mars" ? MarsLanding.Places : Array.Empty<MarsLanding.Place>();
        var names = pads.Select(p => $"{p.PadName}  -  {Game.Base.BasePads.State(p, v)}").Concat(places.Select(p => p.Name)).Append("Coordinates (LANDING tab)").ToArray();
        _marsPlace = Math.Clamp(_marsPlace, 0, names.Length - 1);
        ImGui.SetNextItemWidth(320); ImGui.Combo(Lang.S("##marsplace"), ref _marsPlace, Lang.All(names), names.Length);
        double lat = land.Landing.TargetLat, lon = land.Landing.TargetLon; string name = "the coordinates"; Game.Base.BaseWorld.Site? pad = null;
        if (_marsPlace < pads.Count) { pad = pads[_marsPlace]; (lat, lon) = Game.Base.BasePads.LatLon(pad); name = pad.PadName; }
        else if (_marsPlace - pads.Count < places.Length) { var p = places[_marsPlace - pads.Count]; (lat, lon, name) = (p.Lat, p.Lon, p.Name); ImGui.TextDisabled(Lang.S(p.Why)); }
        var planet = KsaBridge.Planet(body); double ground = KsaBridge.SiteFromLatLon(body, lat, lon).Length - planet.Radius;
        Gui.Row("Place", $"{lat:0.00}, {(lon > 180 ? lon - 360 : lon):0.00}, ground at {ground / 1000:0.0} km");
        var (need, has) = MarsLanding.Propellant(v, ground); bool can = double.IsFinite(need), enough = can && has > need;
        Gui.Row("Propellant", can ? $"{has / 1000:0} t aboard, the landing takes about {need / 1000:0} t" : "too heavy for its engines to stop here", enough ? has > 1.15 * need ? Gui.Green : Gui.Yellow : Gui.Red);
        bool free = pad == null || Game.Base.BasePads.Free(pad, v);
        if (!enough || !free) ImGui.BeginDisabled();
        if (ImGui.Button(Lang.S("LAND THERE"), new float2(220, 28))) _marsMsg = pad != null ? MarsLanding.LandOn(v, pad) : MarsLanding.Land(v, lat, lon, name);
        if (!enough || !free) ImGui.EndDisabled();
        Gui.Tip("From a low orbit. The air of Mars cannot slow a Starship to a fall: it comes down on its belly, turns at several hundred m/s and the three Raptors stop it, sideways first, then straight down. Keep the warp low from the moment it touches the air.");
        if (_marsMsg.Length > 0) Gui.TextWrapped(_marsMsg);
    }
}
