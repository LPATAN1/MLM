using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    private static readonly string[] RecoveryNames = { "Pad (legs / engines)", "Tower catch (Mechazilla)", "Ocean splashdown" };
    private static float _trolleyUi = -1, _armsUi = -1;
    private static string _ventMsg = "";
    private static string _starlinkMsg = "";
    private static string _tripMsg = "";
    private static string _solarMsg = "";
    private static string _liftMsg = "";
    private static string _evaMsg = "";
    private static string _elvMsg = "";

    /// <summary>The HLS elevator's panel for 'v' (shown also while driving a kitten or the rope cage: 'remote').</summary>
    internal static void DrawElevator(Vehicle v, bool remote)
    {
        var cfg = Config.Current.Starship;
            // the crew elevator (tools/hls/elevator.py, Game/HlsElevator.cs; user 10-26: fully controllable from here)
            ImGui.SeparatorText(Lang.S(remote ? $"Elevator of '{v.Id}'" : "Elevator (HLS)"));
            // the airlock (Game/HlsAirlock.cs): inner hatch, pressure, the cycles (the same as its panels' buttons)
            if (HlsAirlock.Has(v))
            {
                double p = HlsAirlock.Pressure(v);
                Gui.Row("Airlock", HlsAirlock.Status(v), p >= HlsAirlock.Cabin - 0.5 ? Gui.Green : p < 1 ? Gui.Muted : Gui.Yellow);
                if (ImGui.Button(Lang.S(HlsAirlock.HatchOpeningCached(v) > 0.5 ? "CLOSE HATCH" : "OPEN HATCH"), new float2(105, 22))) _elvMsg = HlsAirlock.ToggleHatch(v);
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("CYCLE OUT"), new float2(105, 22))) _elvMsg = HlsAirlock.CycleOut(v, deployAfter: true);
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("CYCLE IN"), new float2(105, 22))) _elvMsg = HlsAirlock.CycleIn(v);
                string am = HlsAirlock.LastMessage(v);
                if (am != "") ImGui.TextDisabled(Lang.S(am));
            }
            Gui.Row("Elevator", HlsElevator.Status(v), HlsElevator.Stowed(v) ? Gui.Muted : HlsElevator.Moving(v) ? Gui.Yellow : Gui.Green);
            Gui.Row("Kittens on the cage", HlsElevator.KittensOnCage(v).ToString(), Gui.Muted);
            double t = HlsElevator.Time(v);
            bool moving = HlsElevator.Moving(v);
            if (HlsElevator.Stowed(v))
            {
                if (ImGui.Button(Lang.S("DEPLOY ELEVATOR"), new float2(220, 28))) _elvMsg = HlsElevator.Deploy(v);
            }
            else
            {
                if (moving && ImGui.Button(Lang.S("STOP"), new float2(105, 28))) { HlsElevator.Stop(v); _elvMsg = ""; }
                if (moving) ImGui.SameLine();
                if (t >= HlsElevator.DeployTime - 0.05)
                {
                    if (ImGui.Button(Lang.S("LOWER TO THE GROUND"), new float2(220, 28))) _elvMsg = HlsElevator.Lower(v);
                    if (HlsElevator.Down(v) > 0.05 && ImGui.Button(Lang.S("RAISE TO THE AIRLOCK"), new float2(220, 28))) _elvMsg = HlsElevator.Raise(v);
                }
                else if (!moving && ImGui.Button(Lang.S("DEPLOY ELEVATOR"), new float2(220, 28))) _elvMsg = HlsElevator.Deploy(v);
                if (ImGui.Button(Lang.S("STOW ELEVATOR"), new float2(220, 28))) _elvMsg = HlsElevator.Stow(v);
            }
            if (_elvMsg.Length > 0) ImGui.TextDisabled(Lang.S(_elvMsg));
            // the cage's two pairs of little gates (user 10-26: a button for each; the airlock door goes out with the booms)
            foreach (var (id, label) in new[] { (HlsElevator.GateIn, "Cage gate, hull side"),
                                                (HlsElevator.GateOut, "Cage gate, outer side") })
            {
                double o = HlsElevator.Opening(v, id);
                bool cmdOpen = HlsElevator.Commanded(v, id);
                Gui.Row(label, o > 0.999 ? "open" : o < 0.001 ? "shut" : $"{(cmdOpen ? "opening" : "closing")} {o * 100:0} %", o > 0.999 ? Gui.Green : Gui.Muted);
                if (ImGui.Button(Lang.S($"{(cmdOpen ? "CLOSE" : "OPEN")}##{id}"), new float2(105, 22)))
                    _elvMsg = HlsElevator.SetGate(v, id, !cmdOpen);
            }
            Gui.Toggle("Gates open by themselves at the airlock and on the ground", () => cfg.HlsElevatorAutoGates, x => cfg.HlsElevatorAutoGates = x);
            Gui.Toggle("Real ropes (experimental): the cage hangs and swings on 4 cables", () => cfg.HlsElevatorRopes, x => cfg.HlsElevatorRopes = x);
            Gui.Setting("Cage speed (m/s)", () => cfg.HlsElevatorSpeed, x => cfg.HlsElevatorSpeed = Math.Clamp(x, 0.05, 1.0), "%.2f", 0.05f);
            Gui.Setting("Starts and stops (m/s2)", () => cfg.HlsElevatorAccel, x => cfg.HlsElevatorAccel = Math.Clamp(x, 0.02, 1.0), "%.2f", 0.01f);
            Gui.Tip("Deploy: two telescopic booms run straight out carrying the airlock door on their ends and the cage out of the airlock behind it. Lower: down on its four cables to the ground measured under it. Engines stay off and ASCENT is refused until it is stowed. The kittens walk on and off it: it is solid, its ramps bridge to the airlock sill and down to the ground.");
    }

    /// <summary>STARSHIP: a complete Starship flight - recovery of both stages, flaps, the launch tower.</summary>
    private static void DrawStarship(Vehicle v, VehicleAutopilot ap)
    {
        var cfg = Config.Current.Starship;
        bool ship = StarshipControl.IsShip(v);
        bool booster = StarshipControl.IsBooster(v);
        var flaps = Flaps.Get(v);
        Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
        var tower = Tower.Nearest(r, 20_000);

        ImGui.SeparatorText(Lang.S("Vehicle"));
        Gui.Row("Ship (flaps + heat shield)", ship ? $"yes, {flaps?.Units.Length ?? 0} flaps" : "no", ship ? Gui.Green : Gui.Muted);
        Gui.Row("Super Heavy aboard", booster ? "yes" : "no", booster ? Gui.Green : Gui.Muted);
        Gui.Row("Launch tower (Mechazilla)", tower != null ? $"'{tower.Value.tower.Id}' {Gui.Dist((KsaBridge.V(tower.Value.tower.Orbit.StateVectors.PositionCci) - r).Length)}" : "none within 20 km",
            tower != null ? Gui.Green : Gui.Muted);

        if (ship)
        {
            ImGui.SeparatorText(Lang.S("Propellant vent"));
            bool venting = Vent.Active(v);
            double surplus = Vent.Surplus(v);
            Gui.Row("Propellant aboard", $"{v.PropellantMass / 1000:0.0} t (keep {cfg.ShipVentTargetT:0} t for the return)", surplus > 0 ? Gui.Yellow : Gui.Green);
            if (venting)
            {
                Gui.Row("Vent", Vent.Status(v), Gui.Green);
                if (ImGui.Button(Lang.S("STOP VENT"), new float2(220, 28))) Vent.Stop(v, "vent stopped by the pilot", true);
            }
            else
            {
                if (ImGui.Button(Lang.S($"VENT {surplus / 1000:0.0} t"), new float2(220, 28)) && surplus > 0) Vent.Begin(v, out _ventMsg);
                string last = Vent.Status(v);
                if (_ventMsg.Length > 0) ImGui.TextDisabled(Lang.S(_ventMsg));
                else if (last.Length > 0) ImGui.TextDisabled(Lang.S(last));
            }
            Gui.Tip("Vents the propellant above the return reserve through two opposite RCS nozzles (no thrust), as the real ship does. Done by itself when LAND is engaged in orbit, before the deorbit.");
            Gui.Toggle("Vent by itself before the deorbit", () => cfg.ShipVentOnDeorbit, x => cfg.ShipVentOnDeorbit = x);
            Gui.Setting("Return reserve (t)", () => cfg.ShipVentTargetT, x => cfg.ShipVentTargetT = Math.Max(x, 20), "%.0f", 1);
            Gui.Setting("Vent flow (kg/s)", () => cfg.ShipVentRateKgS, x => cfg.ShipVentRateKgS = Math.Clamp(x, 50, 5000), "%.0f", 50);
        }

        if (ship) DrawMars(v);

        if (HlsSolar.Has(v))
        {
            // the interior (tools/hls/iva.py): seen from outside only in the interior view - a cutaway (user 10-30)
            ImGui.SeparatorText(Lang.S("Interior (HLS)"));
            if (ImGui.Button(Lang.S(HlsInterior.View ? "HIDE INTERIOR (hull back)" : "SHOW INTERIOR (hull off)"), new float2(220, 28)))
                HlsInterior.SetView(!HlsInterior.View);
            Gui.Tip("Draws the decks inside the nose and leaves the nose's skin out, to look in and move the kittens about. Off, the interior is only drawn from a seat (KSA's IVA view) and costs nothing outside.");
        }

        if (HlsSolar.Has(v))
        {
            // the HLS's solar arrays (tools/hls/solar.py): fold / unfold by hand (user 10-26), never with an engine lit
            ImGui.SeparatorText(Lang.S("Solar arrays"));
            var (f, moving) = HlsSolar.State(v);
            bool stowed = HlsSolar.Stowed(v);
            Gui.Row("Arrays", HlsSolar.Text(v),
                stowed ? Gui.Muted : moving ? Gui.Yellow : Gui.Green);
            bool outGoal = HlsSolar.GoalOut(v), horizontal = HlsSolar.Horizontal(v);
            if (!outGoal)
            {
                if (ImGui.Button(Lang.S("DEPLOY VERTICAL"), new float2(150, 28))) _solarMsg = HlsSolar.Deploy(v, false, "by the pilot");
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("DEPLOY HORIZONTAL"), new float2(150, 28))) _solarMsg = HlsSolar.Deploy(v, true, "by the pilot");
            }
            else
            {
                if (ImGui.Button(Lang.S(horizontal ? "SWAP TO VERTICAL" : "SWAP TO HORIZONTAL"), new float2(150, 28))) _solarMsg = HlsSolar.Deploy(v, !horizontal, "by the pilot");
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("RETRACT"), new float2(150, 28))) { HlsSolar.Retract(v, "by the pilot"); _solarMsg = ""; }
            }
            if (_solarMsg.Length > 0) ImGui.TextDisabled(Lang.S("Not moved: " + _solarMsg));
            Gui.Tip("Accordion blankets out of the nose hatches: vertical = down along the hull, horizontal = straight out from it. Deploying is only ever by hand, landed or in a stable orbit with no autopilot flying. Any burn needs them in: the engines stay off while they are out, and a trip brings them in by itself before its burns.");
        }

        OptimusCrate.DrawControls(v);

        if (CargoLift.Has(v))
        {
            // the lunar cargo ship: doors, arms, lift, ramps, one step at a time (user 11-05)
            ImGui.SeparatorText(Lang.S("Cargo lift"));
            double lt = CargoLift.Time(v), lg = CargoLift.Goal(v);
            bool landed = KsaBridge.OnGround(v);
            Gui.Row("Lift", CargoLift.Text(v), CargoLift.Moving(v) ? Gui.Yellow : Gui.Green);
            Gui.Row("Next", CargoLift.NextStep(v), Gui.Cyan);
            bool doorsOut = lg >= CargoLiftGeo.DoorsOpen - 0.01, armsOut = lg >= CargoLiftGeo.ArmsOut - 0.01;
            bool down = lg > CargoLiftGeo.ArmsOut + 0.01, rampsOut = lg >= CargoLiftGeo.End - 0.01;
            if (CargoLift.Fetching(v)) { doorsOut = false; armsOut = false; down = false; rampsOut = false; lt = -1; lg = -1; }
            if (!CargoLift.Fetching(v) && !armsOut && ImGui.Button(Lang.S(doorsOut ? "CLOSE DOORS" : "OPEN DOORS"), new float2(150, 28))) CargoLift.GoTo(v, doorsOut ? 0 : CargoLiftGeo.DoorsOpen);
            if (doorsOut && !down)
            {
                if (!armsOut) ImGui.SameLine();
                if (ImGui.Button(Lang.S(armsOut ? "ARMS IN" : "ARMS OUT"), new float2(150, 28))) CargoLift.GoTo(v, armsOut ? CargoLiftGeo.DoorsOpen : CargoLiftGeo.ArmsOut);
            }
            if (armsOut && !rampsOut)
            {
                if (landed && lg < CargoLiftGeo.Lowered - 0.01)
                {
                    if (!down) ImGui.SameLine();
                    if (ImGui.Button(Lang.S("LOWER"), new float2(150, 28))) CargoLift.GoTo(v, CargoLiftGeo.Lowered);
                }
                if (down)
                {
                    ImGui.SameLine();
                    if (ImGui.Button(Lang.S("RAISE"), new float2(150, 28))) CargoLift.GoTo(v, CargoLiftGeo.ArmsOut);
                }
            }
            if (lt >= CargoLiftGeo.Lowered - 0.01 && lg >= CargoLiftGeo.Lowered - 0.01)
            {
                if (ImGui.Button(Lang.S(rampsOut ? "RAMPS UP" : "RAMPS DOWN"), new float2(150, 28))) CargoLift.GoTo(v, rampsOut ? CargoLiftGeo.Lowered : CargoLiftGeo.End);
            }
            if (CargoLift.Moving(v) && !CargoLift.Fetching(v))
            {
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("STOP##lift"), new float2(150, 28))) CargoLift.Stop(v);
            }
            if (armsOut && !landed) ImGui.TextDisabled(Lang.S("The platform goes down only once landed."));
            if (lt >= CargoLiftGeo.Lowered - 0.01 && lt <= CargoLiftGeo.End + 0.01 && CargoLift.OnPlatform(v))
            {
                if (ImGui.Button(Lang.S("RELEASE CRATE"), new float2(150, 28))) _liftMsg = CargoLift.Release(v);
            }
            if (CargoLift.CanFetch(v) && ImGui.Button(Lang.S("LOAD NEXT CRATE"), new float2(150, 28))) _liftMsg = CargoLift.Fetch(v);
            Gui.Row("Crates", $"{CargoLift.CratesOut(v)} on the ground, {(CargoLift.OnPlatform(v) ? "one on the platform" : "platform empty")}{(CargoLift.Hanging(v) ? ", one hanging" : "")}");
            if (Game.Econ.Cargo.LoadOf(v.Id) is { } hers) Gui.Row("Left with", Game.MissionMenu.LoadText(hers));
            if (_liftMsg.Length > 0) ImGui.TextDisabled(Lang.S(_liftMsg));
        }

        if (StarshipControl.IsHls(v))
        {
            // by hand; LAND still puts the legs out by itself, and DOCK the arms (user 11-04)
            ImGui.SeparatorText(Lang.S("Legs and refuelling arms"));
            string legs = LandingLegs.State(v);
            if (legs != "")
            {
                Gui.Row("Landing legs", legs.ToLowerInvariant(), Gui.Muted);
                bool legsOut = legs is "EXTENDED" or "EXTENDING";
                if (ImGui.Button(Lang.S(legsOut ? "RETRACT LEGS" : "EXTEND LEGS"), new float2(150, 28)))
                {
                    if (legsOut) _gearMsg = LandingLegs.Retract(v);
                    else { LandingLegs.Deploy(v); _gearMsg = ""; }
                }
                ImGui.SameLine();
            }
            bool armsOut = HlsDockFlow.ArmsOut(v) == true;
            if (ImGui.Button(Lang.S(armsOut ? "RETRACT ARMS" : "EXTEND ARMS"), new float2(150, 28))) _gearMsg = HlsDockFlow.SetArms(v, !armsOut);
            if (_gearMsg.Length > 0) ImGui.TextDisabled(Lang.S("Not moved: " + _gearMsg));
        }

        if (StarshipControl.IsHls(v) && SatelliteControl.Lights(v) is bool hlsLights)
        {
            if (ImGui.Button(Lang.S(hlsLights ? "OUTSIDE LIGHTS OFF" : "OUTSIDE LIGHTS ON"), new float2(220, 28))) SatelliteControl.Lights(v, !hlsLights);
            Gui.Tip("The LEDs of the thruster panels, the floods over the airlock, on the tank and over the legs. They come on by themselves for the landing and the liftoff. The elevator's own 4 lamps are always on.");
        }

        if (StarshipControl.IsHls(v) && !KsaBridge.OnGround(v))
        {
            ImGui.Separator();
            ImGui.TextDisabled(Lang.S("TRIP TO THE MOON"));
            if (HlsTrip.Active)
            {
                Gui.TextWrapped($"{HlsTrip.Current}: {HlsTrip.Status}");
                if (ImGui.Button(Lang.S("STOP THE TRIP"), new float2(220, 28))) HlsTrip.Stop("by the pilot");
            }
            else
            {
                bool atMoon = v.Orbit.Parent is Celestial pm && pm.Id == "Luna";
                if (ImGui.Button(Lang.S(atMoon ? "LAND AT THE SITE" : "FLY TO LOW LUNAR ORBIT"), new float2(220, 28))) _tripMsg = atMoon ? HlsTrip.StartLanding(v) : HlsTrip.Start(v);
                if (_tripMsg.Length > 0) ImGui.TextDisabled(Lang.S("Not started: " + _tripMsg));
                else if (HlsTrip.Status.Length > 0) Gui.TextWrapped(HlsTrip.Status);
                Gui.Tip("From an orbit round the Earth: plans the burn, waits for it and asks GO / NO-GO before every ignition, on the 3 vacuum Raptors.");
            }
            // the base's landing pads (user 11-10): pick one, never one in use
            var (pads, labels, idx) = Game.Base.BasePads.Choices(v);
            if (pads.Count > 0)
            {
                ImGui.TextDisabled(Lang.S("LANDING SITE"));
                var items = new[] { "Coordinates (below)" }.Concat(labels).ToArray();
                int sel = idx + 1;
                ImGui.SetNextItemWidth(300);
                if (ImGui.Combo(Lang.S("##landsite"), ref sel, Lang.All(items), items.Length))
                {
                    if (sel == 0) Game.Base.BasePads.SelectedId = 0;
                    else _tripMsg = Game.Base.BasePads.Select(pads[sel - 1]);
                }
                if (Game.Base.BasePads.Selected is Game.Base.BaseWorld.Site pick)
                {
                    bool inOrbit = v.Orbit.Parent is KSA.Celestial cel && cel.Id == pick.Body;
                    if (Game.Base.BasePads.LandingOn(pick, v)) Gui.TextColored(in Gui.Green, $"LANDING ON {pick.PadName}: {Game.Base.BasePads.LandingStatus(v)}");
                    else if (inOrbit)
                    {
                        string pst = Game.Base.BasePads.State(pick, v);
                        bool free = (pst is "FREE" or "RESERVED FOR YOU") && Autopilots.For(v).DriverKind != DriverKind.Landing;
                        if (!free) ImGui.BeginDisabled();
                        if (ImGui.Button(Lang.S($"LAND ON {pick.PadName}"), new float2(220, 28))) _tripMsg = Game.Base.BasePads.LandOn(v, pick);
                        if (!free) ImGui.EndDisabled();
                        ImGui.SameLine();
                        if (free) Gui.TextColored(in Gui.Green, pst); else Gui.TextColored(in Gui.Red, pst);
                    }
                    else ImGui.TextDisabled(Lang.S($"the trip to the Moon will land on {pick.PadName}"));
                }
                if (_tripMsg.Length > 0) Gui.TextWrapped(_tripMsg);
            }
            Gui.Setting("Site latitude", () => cfg.HlsSiteLat, x => cfg.HlsSiteLat = Math.Clamp(x, -90, 90), "%.3f");
            Gui.Setting("Site longitude", () => cfg.HlsSiteLon, x => cfg.HlsSiteLon = Math.Clamp(x, -180, 180), "%.3f");
            Gui.Setting("Capture perilune (km)", () => cfg.HlsTripPeriKm, x => cfg.HlsTripPeriKm = Math.Clamp(x, 30, 500), "%.0f");
            Gui.Setting("Low orbit (km)", () => cfg.HlsTripLloKm, x => cfg.HlsTripLloKm = Math.Clamp(x, 15, 200), "%.0f");
        }

        if (StarshipControl.IsHls(v) && KsaBridge.OnGround(v) && v.Orbit.Parent is Celestial onBody && onBody.Id == "Luna")
        {
            ImGui.Separator();
            ImGui.TextDisabled(Lang.S("BACK TO EARTH ORBIT"));
            if (HlsTrip.Active && HlsTrip.Current != HlsTrip.Phase.Surface)
            {
                Gui.TextWrapped($"{HlsTrip.Current}: {HlsTrip.Status}");
                if (ImGui.Button(Lang.S("STOP THE TRIP##home"), new float2(220, 28))) HlsTrip.Stop("by the pilot");
            }
            else
            {
                if (ImGui.Button(Lang.S("LIFT OFF AND GO HOME"), new float2(220, 28))) _tripMsg = HlsTrip.StartLiftoff(v);
                if (_tripMsg.Length > 0) ImGui.TextDisabled(Lang.S("Not started: " + _tripMsg));
                Gui.Tip("Stows the solar arrays, asks GO / NO-GO, lifts off on the ring (50 m), then 3 SL and 3 VAC to the low orbit; asks again for the burn to the Earth and ends in a 250-300 km orbit.");
            }
            Gui.Setting("Earth orbit (km)", () => cfg.HlsHomeKm, x => cfg.HlsHomeKm = Math.Clamp(x, 200, 2000), "%.0f");
        }

        if (StarshipControl.IsHls(v) && KsaBridge.OnGround(v))
        {
            bool engLocked = HlsRing.EnginesLocked(v);
            if (ImGui.Button(Lang.S(engLocked ? "UNLOCK ENGINES (MANUAL)" : "LOCK ENGINES"), new float2(220, 28))) HlsRing.SetEnginesUnlocked(v, engLocked);
            Gui.Tip("Landed, the Raptor and ring keys on the screens are locked so that arming one cannot lift the HLS off. Unlocking lets you fly by hand; it locks again at the next landing. ALL ENGINES OFF and the autopilots always work.");
        }

        if (StarshipControl.IsHls(v) && v.Parts.EVADoors.Modules.Length > 0)
        {
            // EVA through the HLS's airlock (tools/hls/build_hls.py: EVADoor on the door, a grab rail by it; user 10-26:
            // the kittens go out there, onto the folded elevator)
            ImGui.SeparatorText(Lang.S("Airlock (HLS)"));
            int aboard = 0;
            foreach (IVASeat seat in v.Parts.Modules.Get<IVASeat>())
                if (seat.AssignedKittenHash != KeyHash.Zero) aboard++;
            IVASeat? first = v.GetFirstOccupiedSeat();
            string who = first != null ? Universe.KittenRoster.Find(first.AssignedKittenHash)?.Name ?? "?" : "";
            Gui.Row("Kittens aboard", aboard.ToString(), aboard > 0 ? Gui.Green : Gui.Muted);
            if (first != null && ImGui.Button(Lang.S($"EVA: {who}"), new float2(220, 28)))
                _evaMsg = (EVADoor.PerformEvaForSeat(v, first) == EvaRequest.Queued) ? $"{who} out inside the airlock" : "EVA refused by KSA";
            if (_evaMsg.Length > 0) ImGui.TextDisabled(Lang.S(_evaMsg));
            Gui.Tip("The kitten comes out standing INSIDE the airlock, by the inner hatch on its back wall (behind the elevator cage when that is stowed). Back in: [Board] next to that hatch.");
        }

        // the elevator: this HLS's, or (driving its rope cage) its HLS's, or the nearest HLS's (user 10-28: from the cage
        // or a kitten too)
        if (HlsElevator.NearbyHls(v) is Vehicle elvHls) DrawElevator(elvHls, elvHls != v);

        DrawShipDocking(v, ap);

        ImGui.SeparatorText(Lang.S("Performance"));
        if (KsaProfiler.Active && Environment.TickCount64 < KsaProfiler.Until)
            ImGui.TextDisabled(Lang.S($"Measuring... {(KsaProfiler.Until - Environment.TickCount64) / 1000} s left (KPROF lines in the log)"));
        else if (ImGui.Button(Lang.S("MEASURE PERFORMANCE (60 s)"), new float2(220, 28)) && Patches.Instance != null)
        {
            KsaProfiler.Start(Patches.Instance);
            KsaProfiler.Until = Environment.TickCount64 + 60_000;
            Log.Info("KPROF: pilot asked for a 60 s measurement");
        }
        Gui.Tip("Times where each frame goes (KSA and KittenJeb) for 60 s and writes it to the log every 5 s. The game runs a little slower while measuring.");

        if (Game.Payload.PayloadBay.Is(v)) DrawPayload(v);

        int sats = Starlink.Count(v);
        if (sats > 0 || Starlink.IsRunning(v))
        {
            ImGui.SeparatorText(Lang.S("Payload (PEZ)"));
            Gui.Row("Starlink aboard", sats.ToString(), Gui.Green);
            if (Starlink.IsRunning(v))
            {
                Gui.Row("Sequence", Starlink.Status(v), Gui.Green);
                if (ImGui.Button(Lang.S("ABORT STARLINK SEQUENCE"), new float2(220, 28))) Starlink.Abort(v);
            }
            else if (ImGui.Button(Lang.S("STARLINK SEQUENCE"), new float2(220, 28))) _starlinkMsg = Starlink.Start(v);
            Gui.Tip("Opens the PEZ door and lets the satellites out one at a time, in pairs (one from each stack, one right after the other), then closes the door. Only in space.");
            string why = Starlink.IsRunning(v) ? "" : Starlink.NotHere(v);
            if (why.Length > 0) ImGui.TextDisabled(Lang.S(why));
            if (_starlinkMsg.Length > 0) ImGui.TextDisabled(Lang.S(_starlinkMsg));
            if (SatelliteControl.IsSatellite(v))
            {
                int cam = SatelliteControl.CameraTowardShip(v, out double camDist);
                if (cam > 0) Gui.Row("Camera on the ship", $"KittenCam 'Starlink cam {cam}' ({camDist:0} m)", Gui.Green);
                float ar = SatelliteControl.ArgonLeft(v);
                if (ar >= 0) Gui.Row("Argon (Hall thrusters)", $"{ar:0.000} kg of {SatelliteControl.ArgonCapacityKg:0} kg", ar > 0 ? Gui.Green : Gui.Red);
                bool? lights = SatelliteControl.Lights(v);
                if (lights.HasValue)
                {
                    if (ImGui.Button(Lang.S(lights.Value ? "LIGHTS: ON" : "LIGHTS: OFF"), new float2(220, 28))) SatelliteControl.Lights(v, !lights.Value);
                    Gui.Tip("This satellite's camera lights (off by default; they draw 80 W from the battery while on).");
                }
                // Hall thrusters: switch, throttle, where the attitude hold points them
                bool hall = SatelliteControl.HallOn(v);
                if (ImGui.Button(Lang.S(hall ? "HALL THRUSTERS: ON" : "HALL THRUSTERS: OFF"), new float2(220, 28))) SatelliteControl.SetHall(v, !hall);
                Gui.Tip("The two argon Hall thrusters (0.5 N in all, Isp 2,500 s, 9 kW). They push along the satellite's +Y; with the attitude hold the satellite keeps its antennas on the Earth and turns that push along (prograde) or against (retrograde) its orbit. Thrust also runs in time warp, added to the orbit as persistent thrust. KSA's own engine keys work too while this is off.");
                float thr = SatelliteControl.HallThrottle(v) * 100f;
                ImGui.SetNextItemWidth(220);
                if (ImGui.SliderFloat(Lang.S("Hall throttle %"), ref thr, 0f, 100f, "%.0f")) SatelliteControl.SetHallThrottle(v, thr / 100f);
                var bdir = SatelliteControl.Direction(v);
                if (ImGui.RadioButton(Lang.S("Prograde (raise)"), bdir == SatelliteControl.BurnDir.Prograde)) SatelliteControl.SetDirection(v, SatelliteControl.BurnDir.Prograde);
                ImGui.SameLine();
                if (ImGui.RadioButton(Lang.S("Retrograde (lower)"), bdir == SatelliteControl.BurnDir.Retrograde)) SatelliteControl.SetDirection(v, SatelliteControl.BurnDir.Retrograde);
                ImGui.SameLine();
                if (ImGui.RadioButton(Lang.S("Free"), bdir == SatelliteControl.BurnDir.Free)) SatelliteControl.SetDirection(v, SatelliteControl.BurnDir.Free);
                Gui.Tip("Free: no hold while the thrusters run - point the satellite yourself with the rotation keys; it pushes along its +Y.");
                float lvl = SatelliteControl.FireLevel(v);
                double dvl = SatelliteControl.DvLeft(v);
                Gui.Row("Hall thrust", lvl > 0 ? $"{SatelliteControl.ThrustN * SatelliteControl.Thrusters * lvl * 1000:0} mN, {dvl:0} m/s of delta-v left" : $"off ({dvl:0} m/s of delta-v left)", lvl > 0 ? Gui.Green : Gui.Yellow);
                bool dep = SatelliteControl.IsDeployed(v), turning = SatelliteControl.IsOrienting(v);
                if (ImGui.Button(Lang.S(dep ? "DEPLOYED" : turning ? "TURNING TO ATTITUDE..." : "DEPLOY"), new float2(220, 28)) && !dep && !turning) SatelliteControl.DeployNow(v);
                Gui.Tip("Turns the satellite to its working attitude (antennas to the Earth), then unfolds its dishes and solar wings (60 s). Do it once it is clear of the ship and of the other satellites.");
            }
            bool ad = cfg.StarlinkAutoDeploy;
            if (ImGui.Checkbox(Lang.S("Satellites deploy by themselves after release"), ref ad)) { cfg.StarlinkAutoDeploy = ad; Gui.MarkDirty(); }
            Gui.Tip("Off: each satellite waits for its DEPLOY button. On: it unfolds by itself once the timer has run AND it is far enough from the ship.");
            if (cfg.StarlinkAutoDeploy)
            {
                Gui.Setting("  Deploy after (s)", () => cfg.StarlinkDeployDelay, x => cfg.StarlinkDeployDelay = Math.Clamp(x, 0, 3600), "%.0f", 10);
                Gui.Setting("  ...and at least (m) from the ship", () => cfg.StarlinkDeployDistance, x => cfg.StarlinkDeployDistance = Math.Clamp(x, 0, 5000), "%.0f", 10);
            }
            bool nh = cfg.StarlinkNadirHold;
            if (ImGui.Checkbox(Lang.S("Satellites hold Earth-pointing"), ref nh)) { cfg.StarlinkNadirHold = nh; Gui.MarkDirty(); }
            Gui.Tip("A free Starlink keeps its antenna face down and its length along the track on its reaction wheels whenever the rotation keys are released.");
            Gui.Setting("Exit speed (m/s)", () => cfg.StarlinkExitSpeed, x => cfg.StarlinkExitSpeed = Math.Clamp(x, 0.05, 5), "%.2f", 0.1);
            Gui.Setting("Between the two of a pair (s)", () => cfg.StarlinkPairGap, x => cfg.StarlinkPairGap = Math.Clamp(x, 0.5, 60), "%.1f", 0.5);
            Gui.Setting("Exit height in the slot (m, + up)", () => cfg.StarlinkSlotOffset, x => cfg.StarlinkSlotOffset = Math.Clamp(x, -3, 3), "%.2f", 0.05);
            Gui.Tip("Where the dispenser's piston stops each satellite before pushing it out. Applies from the next satellite.");
            Gui.Setting("Between pairs (s)", () => cfg.StarlinkPairInterval, x => cfg.StarlinkPairInterval = Math.Clamp(x, 1, 600), "%.0f", 5);
        }

        if (ImGui.Button(Lang.S("MISSIONS: set up a launch"), new float2(240, 26))) Game.MissionMenu.Open();
        Gui.Tip("Ready builds on the two Starbase pads and a full depot in orbit, without restarting. It also opens with the map.");
        if (Game.Radio.RadioOps.Installed)
        {
            ImGui.SeparatorText(Lang.S("Voices and music"));
            bool vo = Config.Current.Voices, so = Config.Current.CatchSong;
            float loud = (float)(Config.Current.VoiceVolume * 100);
            if (ImGui.Checkbox(Lang.S("SpaceX voices during the flight"), ref vo)) { Config.Current.Voices = vo; Gui.MarkDirty(); }
            Gui.Tip("The real voices of SpaceX's control room, each one when it happens. Silent above x4.");
            if (Game.Radio.RadioOps.SongInstalled && ImGui.Checkbox(Lang.S("Baby Come Back at the ship's catch"), ref so)) { Config.Current.CatchSong = so; Gui.MarkDirty(); }
            Gui.Tip("It comes in with the landing burn and the chorus begins as the ship touches the chopsticks.");
            if (ImGui.SliderFloat(Lang.S("Volume %"), ref loud, 10f, 100f, "%.0f")) { Config.Current.VoiceVolume = loud / 100; Gui.MarkDirty(); }
        }
        ImGui.SeparatorText(Lang.S("Recovery"));
        int b = (int)cfg.BoosterRecovery, s = (int)cfg.ShipRecovery;
        if (ImGui.Combo(Lang.S("Super Heavy"), ref b, Lang.All(RecoveryNames), RecoveryNames.Length)) { cfg.BoosterRecovery = (StarshipRecovery)b; Gui.MarkDirty(); }
        Gui.Tip("Tower: LAND flies the booster to the nearest Mechazilla at the landing target and the chopsticks catch it.\nPad: lands on the target.\nOcean: no boostback, splashes down where it falls.");
        if (ImGui.Combo(Lang.S("Ship"), ref s, Lang.All(RecoveryNames), RecoveryNames.Length)) { cfg.ShipRecovery = (StarshipRecovery)s; Gui.MarkDirty(); }
        Gui.Tip("The ship always comes back belly-first on its flaps, flips and lands on its sea-level Raptors.\nTower: caught by the chopsticks. Pad / Ocean: lands on the LANDING target (pick an ocean point for a splashdown).");
        DrawCatchTower(v, ap);
        bool arm = ap.Landing.RecoverArmed(v);
        if (ImGui.Checkbox(Lang.S("Recover the booster after stage separation"), ref arm)) ap.Landing.SetRecover(arm);
        Gui.Tip("At separation the booster gets LAND towards the LANDING target (launch site by default), the ship keeps ASCENT.");

        ImGui.SeparatorText(Lang.S("Engine sequence (V3)"));
        var sets = new[] { "3 centre", "13 (centre + inner ring)", "all 33", "5 (the healthiest)" };
        bool hs = cfg.HotStaging;
        if (ImGui.Checkbox(Lang.S("Hot staging"), ref hs)) { cfg.HotStaging = hs; Gui.MarkDirty(); }
        Gui.Tip("ASCENT on a full stack: at the reserve below, the booster drops to its centre 3 and the ship lights all its engines while still attached; the booster keeps the reserve for its boostback and landing.");
        Gui.Setting("Booster reserve at staging (%)", () => cfg.BoosterStagingReserve * 100, x => cfg.BoosterStagingReserve = Math.Clamp(x, 2, 40) / 100, "%.0f", 1);
        bool st = cfg.StaggeredStart;
        if (ImGui.Checkbox(Lang.S("Staggered engine start-up + release"), ref st)) { cfg.StaggeredStart = st; Gui.MarkDirty(); }
        Gui.Tip("Launch: centre 3, inner ring, outer ring one after the other, released from the pad / launch mount once all 33 burn.");
        bool rq = cfg.RealEngineSequence;
        if (ImGui.Checkbox(Lang.S("Real engine sequence on the way home"), ref rq)) { cfg.RealEngineSequence = rq; Gui.MarkDirty(); }
        Gui.Tip("Booster: turns on 5 at low power, boostback on 33 and 3 for the end of it, landing burn on 13, then the 5 healthiest, then 3 for the catch. Ship: shuts one of its 3 for the last metres. Off: the old one (13, then 3).");
        Gui.Setting("Starbase lights at night (x)", () => cfg.SiteLight, x => cfg.SiteLight = Math.Clamp(x, 0, 4), "%.1f", 0.1);
        Gui.Tip("Lamp posts, yard masts and floodlights of the factory, the road and the pads. They go on when the sun goes down. 0 = off.");
        if (ImGui.Button(Lang.S("Put one Raptor out (test)")))
        {
            int was = EngineModes.Fail(v, new Random());
            Game.Econ.Money.Say(was > 0 ? $"Test, {v.Id}: Raptor {was} is out." : $"Test, {v.Id}: no Raptor burns now.", false);
            Log.Info(was > 0 ? $"'{v.Id}': Raptor {was} put out by the pilot" : $"'{v.Id}': no Raptor is on");
        }
        if (ImGui.Button(Lang.S("Put something in the checks (test)")))
        {
            string found = Game.Poll.LaunchPoll.PutFlaw(v);
            Game.Econ.Money.Say(found.Length > 0 ? $"Test, {found}." : $"Test, {v.Id}: nothing put in.", false);
            Log.Info(found.Length > 0 ? $"'{v.Id}': put in by the pilot: {found}" : $"'{v.Id}': nothing put in the checks: it is not in the books of the fleet");
        }
        Gui.Tip("A Raptor, a gimbal, a fin or a flap answers badly at the next GO / NO GO before the launch. It may be the sensor only.");
        if (ImGui.Button(Lang.S("The tower's arms answer badly (test)"))) Autopilots.For(v).Landing.ArmsTest();
        Gui.Tip("NO GO for the next catch of this vehicle: press it during the landing, before or while the GO / NO GO is open.");
        if (ImGui.Button(Lang.S("A tower arm sticks (test)"))) Autopilots.For(v).Landing.ArmsStick();
        Gui.Tip("At the next catch of this vehicle one arm closes only part of the way: it flies out from the tower and comes down on the ground. The vehicle is lost.");
        bool ef = cfg.EngineFlip;
        if (ImGui.Checkbox(Lang.S("Boostback flip on the engines"), ref ef)) { cfg.EngineFlip = ef; Gui.MarkDirty(); }
        Gui.Tip("The booster turns for the boostback on its centre 3 (gimbals), as the real one, instead of waiting for its RCS.");
        Gui.Setting("Hot staging: booster throttle (%)", () => cfg.HotStagingThrottle * 100, x => cfg.HotStagingThrottle = Math.Clamp(x, 5, 100) / 100, "%.0f", 5);
        Gui.Setting("Ship vacuum Raptors after separation (s)", () => cfg.VacuumLightDelay, x => cfg.VacuumLightDelay = Math.Clamp(x, 0, 10), "%.1f", 0.5);
        int fe = (int)cfg.FlipEngines;
        if (ImGui.Combo(Lang.S("Boostback flip on"), ref fe, Lang.All(sets), sets.Length)) { cfg.FlipEngines = (ClusterSet)fe; Gui.MarkDirty(); }
        Gui.Setting("Flip throttle (%)", () => cfg.FlipThrottle * 100, x => cfg.FlipThrottle = Math.Clamp(x, 5, 100) / 100, "%.0f", 5);
        bool eb = cfg.BoosterEntryBurn;
        if (ImGui.Checkbox(Lang.S("Booster entry burn"), ref eb)) { cfg.BoosterEntryBurn = eb; Gui.MarkDirty(); }
        Gui.Tip("The real Super Heavy has none: grid fins through the entry, then the landing burn on 13 -> 3.");
        Gui.Setting("Booster grid fins: max AoA (deg)", () => cfg.BoosterFinMaxAoA, x => cfg.BoosterFinMaxAoA = Math.Clamp(x, 5, 40), "%.0f", 1);
        Gui.Setting("Booster grid fins: gain", () => cfg.BoosterFinGain, x => cfg.BoosterFinGain = Math.Clamp(x, 0.5, 8), "%.1f", 0.5);
        Gui.Setting("Booster glide: slope margin", () => cfg.BoosterGlideSlopeGain, x => cfg.BoosterGlideSlopeGain = Math.Clamp(x, 0, 5), "%.1f", 0.25);
        Gui.Tip("How hard the booster leans towards the tower from high up: x the glide slope needed to remove the miss in the height left (0 = old law).");
        bool rt = cfg.RcsTrims;
        if (ImGui.Checkbox(Lang.S("Small corrections on RCS"), ref rt)) { cfg.RcsTrims = rt; Gui.MarkDirty(); }
        Gui.Tip("Coast corrections below ~15 m/s are flown on RCS translation (no Raptor relight, no cut-off tail).");
        bool cb = cfg.BoosterCorrectionBurns;
        if (ImGui.Checkbox(Lang.S("Booster correction burns"), ref cb)) { cfg.BoosterCorrectionBurns = cb; Gui.MarkDirty(); }
        Gui.Tip("Off (real V3): after the boostback the engines only light for the landing burn; grid fins and RCS steer.");
        if (cfg.BoosterCorrectionBurns)
            Gui.Setting("Booster: no correction burns below (km)", () => cfg.BoosterNoBurnBelow / 1000, x => cfg.BoosterNoBurnBelow = Math.Clamp(x, 0, 80) * 1000, "%.0f", 1);
        Gui.Setting("Booster landing burn (g)", () => cfg.BoosterLandingBurnG, x => cfg.BoosterLandingBurnG = Math.Clamp(x, 1.1, 4), "%.2f", 0.1);
        Gui.Tip("Thrust the landing burn is planned with: lower lights it higher and brakes more gently (the real one lights around 1 km).");
        int bb = (int)cfg.BoostbackEngines, lb = (int)cfg.LandingBurnEngines;
        if (ImGui.Combo(Lang.S("Boostback burn"), ref bb, Lang.All(sets), sets.Length)) { cfg.BoostbackEngines = (ClusterSet)bb; Gui.MarkDirty(); }
        if (ImGui.Combo(Lang.S("Landing burn start"), ref lb, Lang.All(sets), sets.Length)) { cfg.LandingBurnEngines = (ClusterSet)lb; Gui.MarkDirty(); }
        Gui.Tip("The landing burn lights on this set and finishes on the centre 3 once they can hold the booster (V3: 13 -> 5 -> 3).");
        Gui.Setting("13 -> 3 below speed (m/s)", () => cfg.CenterSwitchSpeed, x => cfg.CenterSwitchSpeed = Math.Clamp(x, 10, 200), "%.0f", 5);
        Gui.Setting("13 -> 3 below height (m)", () => cfg.CenterSwitchHeight, x => cfg.CenterSwitchHeight = Math.Clamp(x, 10, 1000), "%.0f", 10);
        Gui.Setting("Chopsticks: close in at (m)", () => cfg.CatchPreCloseHeight, x => cfg.CatchPreCloseHeight = Math.Clamp(x, 5, 150), "%.0f", 5);
        Gui.Setting("Chopsticks: shut at (m)", () => cfg.CatchCloseHeight, x => cfg.CatchCloseHeight = Math.Clamp(x, 1, 60), "%.0f", 1);
        bool rpl = cfg.StarbaseRealPlace;
        if (ImGui.Checkbox(Lang.S("Starbase at its real place (restart the game)"), ref rpl)) { cfg.StarbaseRealPlace = rpl; Gui.MarkDirty(); }
        bool ao = cfg.BoosterAimOutside;
        if (ImGui.Checkbox(Lang.S("Booster comes in from outside the chopsticks"), ref ao)) { cfg.BoosterAimOutside = ao; Gui.MarkDirty(); }
        Gui.Tip("The boostback aims out at sea, short of the tower, so the booster always comes in from the open end of the arms and never over the tower.");
        Gui.Setting("Boostback: margin outside the tower (m)", () => cfg.BoosterOutsideMargin, x => cfg.BoosterOutsideMargin = Math.Clamp(x, 0, 1000), "%.0f", 50);
        Gui.Setting("Approach from in front of the chopsticks (m)", () => cfg.CatchApproachOffset, x => cfg.CatchApproachOffset = Math.Clamp(x, 0, 100), "%.0f", 5);
        Gui.Tip("Until the landing burn the booster aims this far out on the arms' axis (open end); the burn brings it in along the chopsticks. 0 = straight down.");
        Gui.Setting("Catch height above the mount (m)", () => cfg.CatchHeightAboveMount, x => cfg.CatchHeightAboveMount = Math.Clamp(x, 0, 80), "%.0f", 1);
        Gui.Setting("Ship catch height above the mount (m)", () => cfg.ShipCatchHeightAboveMount, x => cfg.ShipCatchHeightAboveMount = Math.Clamp(x, 0, 100), "%.0f", 1);
        bool la = cfg.LowerAfterCatch;
        if (ImGui.Checkbox(Lang.S("Lower the booster onto the mount after the catch"), ref la)) { cfg.LowerAfterCatch = la; Gui.MarkDirty(); }
        bool af = cfg.AlignFinsWithArms;
        if (ImGui.Checkbox(Lang.S("Line the grid fins up with the chopsticks"), ref af)) { cfg.AlignFinsWithArms = af; Gui.MarkDirty(); }
        Gui.Setting("Chopsticks: clearance to the hull (m)", () => cfg.CatchArmClearance, x => cfg.CatchArmClearance = Math.Clamp(x, -0.5, 3), "%.2f", 0.05);
        Gui.Setting("Caught: throttle down over (s)", () => cfg.CatchThrottleDownSeconds, x => cfg.CatchThrottleDownSeconds = Math.Clamp(x, 0.5, 15), "%.1f", 0.5);
        var eg = EngineModes.Read(v);
        if (eg.Middle > 0)
            Gui.Row("Cluster now", $"{eg.Lit} of {eg.Center + eg.Middle + eg.Outer} on" + (eg.Good < eg.Center + eg.Middle ? $", {eg.Center + eg.Middle - eg.Good} out" : ""));
        Gui.TextWrapped("Ship: all engines on the ascent, only the Raptor Vacuums in space (deorbit), the sea-level Raptors for the flip and the landing burn.");

        ImGui.SeparatorText(Lang.S("Tower"));
        Gui.TextWrapped("Build: OLIT Base (or Base_Section) + ONE full OLIT Core (rails, crew arm, cables for the whole tower) + 7 OLIT Core_Section + OLIT Top. " +
            "Mechazilla on the full core's upper connector, ship QD arm on the lower one. OLM (launch mount) under the catch point, rocket on the OLM.");

        ImGui.SeparatorText(Lang.S("Flight"));
        Gui.TextWrapped("1. ASCENT tab: target orbit, press ASCENT (hot staging: stage when the booster is spent).\n" +
            "2. The booster flies back (boostback, grid fins, landing burn) to the tower / pad / ocean.\n" +
            "3. Ship: on orbit (or suborbital), LANDING tab: pick the target and press LAND. It enters belly-first, " +
            "belly-flops on its flaps, flips on the Raptors and lands / is caught.");

        ImGui.SeparatorText(Lang.S("Belly flop"));
        Gui.Setting("Entry angle of attack (deg)", () => cfg.EntryAoADeg, x => cfg.EntryAoADeg = Math.Clamp(x, 40, 90), "%.0f", 5);
        Gui.Setting("Belly-flop angle of attack (deg)", () => cfg.BellyFlopAoADeg, x => cfg.BellyFlopAoADeg = Math.Clamp(x, 60, 95), "%.0f", 1);
        Gui.Setting("Flip allowance (s)", () => cfg.FlipLeadTime, x => cfg.FlipLeadTime = Math.Clamp(x, 2, 20), "%.1f", 0.5);
        Gui.Setting("Ship catch pins below the nose (m)", () => cfg.ShipCatchPinsFromTop, x => cfg.ShipCatchPinsFromTop = Math.Clamp(x, 0, 40), "%.1f", 0.1);
        Gui.Setting("Ship minimum throttle (%)", () => cfg.ShipMinThrottle * 100, x => cfg.ShipMinThrottle = Math.Clamp(x, 0, 60) / 100, "%.0f", 1);

        if (flaps != null)
        {
            ImGui.SeparatorText(Lang.S("Flaps"));
            bool dep = flaps.ManualDeploy;
            if (ImGui.Checkbox(Lang.S("Deploy (manual flight)"), ref dep)) flaps.ManualDeploy = dep;
            Gui.Tip("Without an autopilot the flaps follow the deploy angle and the pitch / yaw / roll keys. LAND drives them itself.");
            var sb = new System.Text.StringBuilder();
            foreach (var u in flaps.Units) sb.Append($"{u.Command:0}° ");
            Gui.Row("Angles", sb.ToString());
            Gui.Row("Physics", Flaps.Hooked ? "active" : "INACTIVE", Flaps.Hooked ? Gui.Green : Gui.Red);
        }

        if (tower != null)
        {
            var (tv, mz) = tower.Value;
            ImGui.SeparatorText(Lang.S("Mechazilla"));
            double tr = Tower.Current(mz, "Lift"), arms = Tower.Current(mz, "ArmLeft");
            if (_trolleyUi < 0 && !double.IsNaN(tr)) _trolleyUi = (float)tr;
            if (_armsUi < 0 && !double.IsNaN(arms)) _armsUi = (float)arms;
            if (ImGui.SliderFloat(Lang.S("Trolley (0 top .. 1 bottom)"), ref _trolleyUi, 0f, 1f)) Tower.Drive(mz, "Lift", _trolleyUi);
            if (ImGui.SliderFloat(Lang.S("Arms (0 open .. 0.5 closed)"), ref _armsUi, 0.05f, 0.6f))
            {
                Tower.Drive(mz, "ArmLeft", _armsUi);
                Tower.Drive(mz, "ArmRight", _armsUi);
            }
            if (ImGui.SmallButton(Lang.S("Open for catch")))
            {
                _armsUi = (float)Tower.ArmsForGap(mz, 23);
                Tower.Drive(mz, "ArmLeft", _armsUi);
                Tower.Drive(mz, "ArmRight", _armsUi);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("Close (9 m)")))
            {
                _armsUi = (float)Tower.ArmsForGap(mz, 10.2);
                Tower.Drive(mz, "ArmLeft", _armsUi);
                Tower.Drive(mz, "ArmRight", _armsUi);
            }
            Gui.Row("Trolley / arms", $"{tr * 100:0}% / {arms:0.00}");
            string seq = Tower.SequenceStatus(tv);
            Gui.Row("Catch sequence", seq.Length > 0 ? seq : "ready", seq.Length > 0 ? Gui.Yellow : Gui.Green);
            Gui.Tip("After a catch the tower holds the vehicle, lowers it onto its launch mount (OLM), opens the arms and raises them back to the catch height for the next one (booster first, then the ship).");
            Gui.Tip("Set the trolley to the catch height before the flight; LAND opens the arms on the approach and closes them in the last metres.");
            Gui.Tip("A caught vehicle rides the trolley up and down. Open the arms and it falls.");
        }
        DrawTowerControls(v, r);
        Gui.SaveIfDirty();
    }

    private static readonly System.Collections.Generic.Dictionary<string, string> ClipNames = new()
    {
        ["Lift"] = "Trolley (0 top .. 1 bottom)",
        ["ArmLeft"] = "Left chopstick",
        ["ArmRight"] = "Right chopstick",
        ["Pushers"] = "Pushers 1",
        ["MechazillaPushers2"] = "Pushers 2",
        ["Stays"] = "Stays",
        ["Rails"] = "Landing rails",
        ["ShipLiftingPins"] = "Ship lifting pins",
        ["elevator"] = "Elevator",
        ["arm"] = "Crew access arm",
        ["ArmRot"] = "QD arm swing",
        ["PlatformRot"] = "QD platform",
        // the launch mount and the quick disconnect arm
        ["Clamps"] = "Hold-down clamps + clamp arms (launch mount)",
        ["ClampHeads"] = "Hold-down clamps (launch mount)",
        ["ClampArms"] = "Clamp arms (launch mount)",
        ["Umbilical"] = "Booster quick disconnects",
        ["Plate"] = "Ship QD (0 extended .. 1 retracted)",
        ["Slew"] = "QD arm rotation",
        ["Deck"] = "QD platform rotation",
    };

    private static List<RendezvousLaunch.Option>? _rdvOptions;
    private static string _rdvMsg = "";
    private static string _gearMsg = "";

    /// <summary>The ship in orbit with a free PASSIVE docking port that is not this vehicle (the one to meet).</summary>
    private static Vehicle? PassiveInOrbit(Vehicle v)
    {
        Vehicle? best = null;
        double bd = double.PositiveInfinity;
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (o == v || o.IsDisposed || o.Parts == null || o is KittenEva) continue;
            if (o.Orbit.Periapsis - o.Orbit.Parent.MeanRadius < 120_000) continue;
            bool f = false;
            foreach (DockingPort d in o.Parts.DockingPorts.Modules) if (!d.Docked && (d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) f = true;
            double dd = (o.GetPositionCci() - v.GetPositionCci()).Length();
            if (f && dd < bd) { bd = dd; best = o; }
        }
        return best;
    }

    /// <summary>On the mount with the PASSIVE hardware (the tanker / receiver): the repeat-orbit height, where the
    /// tanker comes back over the same point of its orbit at the same time each day - the active ship launched on any
    /// later day's window then meets it straight after its ascent.</summary>
    private static void DrawTankerOrbit(Vehicle v)
    {
        bool passive = false;
        foreach (DockingPort d in v.Parts.DockingPorts.Modules)
            if (!d.Docked && (d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) passive = true;
        if (!passive || RendezvousLaunch.HasActivePort(v) || !PadLaunch.Detect(v)) return;
        var body = v.Orbit.Parent;
        double w = Math.Abs(body.GetAngularVelocity());
        if (w <= 0) return;
        double day = 2 * Math.PI / w, bestKm = double.NaN;
        int bestK = 0;
        double want = Config.Current.Ascent.TargetAltitude / 1000;
        // a tanker low enough to carry its ~100 t (the pilot: 300 km at most) - not the repeat orbit nearest to whatever
        // the ascent was last set to (a 1068 km plan left there gave 561 km, 10-20)
        for (int k = 10; k <= 17; k++)
        {
            double p = day / k, a = Math.Pow(body.Mu * p * p / (4 * Math.PI * Math.PI), 1.0 / 3), km = (a - body.MeanRadius) / 1000;
            if (km < 200 || km > 320) continue;
            if (double.IsNaN(bestKm) || Math.Abs(km - 270) < Math.Abs(bestKm - 270)) { bestKm = km; bestK = k; }
        }
        if (double.IsNaN(bestKm)) return;
        // the plane: a degree above the pad's latitude (a plane at the latitude only grazes the pad: one window a day and
        // the ascent's slack misses it; one degree above gives two a day, each a few m/s of plane change at most)
        var (lat, _) = KsaBridge.LatLonOf(body, KsaBridge.V(v.Orbit.StateVectors.PositionCci));
        double inclWant = Math.Round((Math.Abs(lat) + 1.0) * 10) / 10;
        var asc = Config.Current.Ascent;
        bool altOk = Math.Abs(want - bestKm) < 1, inclOk = Math.Abs(asc.TargetInclination - inclWant) < 0.05;
        Gui.Row("Tanker orbit (quick meeting)", System.FormattableString.Invariant($"{bestKm:0.0} km, {inclWant:0.0} deg: {bestK} orbits a day"), altOk && inclOk ? Gui.Green : Gui.Yellow);
        Gui.Row("Ascent set to", System.FormattableString.Invariant($"{want:0.0} km, {asc.TargetInclination:0.0} deg"), altOk && inclOk ? Gui.Green : Gui.Yellow);
        if (ImGui.Button(Lang.S(System.FormattableString.Invariant($"SET TANKER ASCENT ({bestKm:0.0} km, {inclWant:0.0} deg)")), new float2(300, 28)))
        {
            asc.TargetAltitude = Math.Round(bestKm * 10) * 100;
            asc.TargetInclination = inclWant;
            Gui.MarkDirty();
        }
        Gui.Tip("At this height the passive ship goes round exactly that many times a day: at each day's launch window it is back at the same point of its orbit. Its plane a degree above the pad's latitude: two launch windows a day for the active ship. In orbit, PREPARE MEETING then puts it where the active ship's ascent will end.");
    }

    /// <summary>Launch to a rendezvous (on the mount) or the rendezvous from orbit, up to the docking.</summary>
    private static string _prepMsg = "";

    /// <summary>In orbit with the PASSIVE hardware (the tanker): PREPARE MEETING - phases its orbit so that the active
    /// ship launched on a coming window reaches orbit next to it.</summary>
    private static void DrawTankerPrepare(Vehicle v)
    {
        bool passive = false;
        foreach (DockingPort d in v.Parts.DockingPorts.Modules)
            if (!d.Docked && (d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) passive = true;
        if (!passive || RendezvousLaunch.HasActivePort(v) || v.Orbit.Periapsis - v.Orbit.Parent.MeanRadius < 120_000) return;
        ImGui.TextDisabled(Lang.S("Tanker: meeting the next launch"));
        if (RendezvousLaunch.Preparing)
        {
            if (ImGui.Button(Lang.S("CANCEL PREPARATION"), new float2(220, 28))) { RendezvousLaunch.CancelPrepare("by the pilot"); _prepMsg = ""; }
        }
        else if (ImGui.Button(Lang.S("PREPARE MEETING"), new float2(220, 28))) _prepMsg = RendezvousLaunch.PrepareTanker(v);
        double t0 = Config.Current.Starship.RdvPreparedT0;
        if (t0 > KsaBridge.Now)
            Gui.Row("Prepared launch window", System.FormattableString.Invariant($"T-0 in {KittenJeb.Util.Dur.Of((t0 - KsaBridge.Now))}"), Gui.Green);
        if (_prepMsg.Length > 0) ImGui.TextWrapped(Lang.S(_prepMsg));
        if (RendezvousLaunch.PrepStatus.Length > 0) Gui.Row("Tanker", RendezvousLaunch.PrepStatus, Gui.Green);
        Gui.Tip("For the launch windows of the next days (the pad under this ship's plane), the phasing that puts this ship exactly where the active ship's ascent ends, when it ends: two small burns of this ship on its RCS (stay on this ship for each burn: it stops the time warp for them; warp freely in between). Then put the active ship on the pad: PLAN shows a DIRECT launch on that window; AUTO LAUNCH. The ascent is measured on every launch (this ship's too), so it gets closer each time.");
    }

    private static void DrawRendezvous(Vehicle v)
    {
        DrawTankerOrbit(v);
        DrawTankerPrepare(v);
        if (!RendezvousLaunch.HasActivePort(v))
        {
            // a second tanker put on the pad after PREPARE MEETING (10-20): PLAN / AUTO LAUNCH belong to the active ship
            if (PadLaunch.Detect(v) && Config.Current.Starship.RdvPreparedT0 > KsaBridge.Now)
                ImGui.TextWrapped(Lang.S("This ship has the PASSIVE docking hardware (F): PLAN and AUTO LAUNCH show on the pad with the ACTIVE ship (docking hardware M)."));
            return;
        }
        var target = HlsDockFlow.Selected(v) ?? PassiveInOrbit(v);
        // which ship: the depot to refuel at (the same choice as the screens' MEET page)
        if (ImGui.BeginCombo(Lang.S("Ship to refuel at"), Lang.S(target != null ? HlsDockFlow.ShortName(target) : "none in orbit")))
        {
            foreach (Vehicle s in HlsDockFlow.Ships(v))
                if (ImGui.Selectable(Lang.S(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{HlsDockFlow.ShortName(s)}  ({(s.Orbit.SemiMajorAxis - s.Orbit.Parent.MeanRadius) / 1000:0} km, {s.PropellantMass / 1000:0} t)")), s == target))
                    HlsDockFlow.Select(v, s);
            ImGui.EndCombo();
        }
        if (target != null && !KsaBridge.OnGround(target))
        {
            if (RendezvousLaunch.Preparing)
            {
                if (ImGui.Button(Lang.S("CANCEL ALIGNMENT"), new float2(220, 28))) RendezvousLaunch.CancelPrepare("by the pilot");
                Gui.Row("Alignment", RendezvousLaunch.PrepStatus, Gui.Green);
            }
            else if (ImGui.Button(Lang.S("ALIGN IT WITH THE NEXT LAUNCH"), new float2(220, 28))) _rdvMsg = RendezvousLaunch.PrepareTanker(target);
            Gui.Tip("That ship phases its orbit on its RCS so that it is where this ship's ascent ends, on a launch window. Costs it some propellant and takes hours of game time.");
        }
        bool onPad = PadLaunch.Detect(v);
        bool inOrbit = v.Orbit.Periapsis - v.Orbit.Parent.MeanRadius > 120_000;
        if (!onPad && !inOrbit) return;
        Gui.Row("Ship to meet", target != null ? $"'{target.Id}', {Gui.Dist((target.GetPositionCci() - v.GetPositionCci()).Length())}" : "none in orbit with a passive port", target != null ? Gui.Green : Gui.Muted);
        if (onPad)
        {
            ImGui.TextDisabled(Lang.S("Rendezvous launch"));
            if (RendezvousLaunch.State != RendezvousLaunch.Stage.Off && RendezvousLaunch.State != RendezvousLaunch.Stage.Done)
            {
                Gui.Row("Auto launch", RendezvousLaunch.Status, Gui.Green);
                if (ImGui.Button(Lang.S("CANCEL AUTO LAUNCH"), new float2(220, 28))) RendezvousLaunch.Cancel("by the pilot");
                return;
            }
            if (target == null) return;
            if (ImGui.Button(Lang.S("PLAN"), new float2(105, 28))) { _rdvOptions = RendezvousLaunch.Options(v, target); _rdvMsg = ""; }
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("AUTO LAUNCH (T-10)"), new float2(110, 28))) _rdvMsg = RendezvousLaunch.Start(v, target);
            // any ship with the port (404)
            {
                ImGui.SameLine();
                if (ImGui.Button(Lang.S("ALIGN AND LAUNCH"), new float2(130, 28))) _rdvMsg = HlsDockFlow.AlignAndLaunch(v, target);
            }
            if (_rdvOptions != null) foreach (var o in _rdvOptions.Take(3)) ImGui.TextDisabled(Lang.S(o.Text));
            if (_rdvOptions != null && _rdvOptions.Count == 0) ImGui.TextDisabled(Lang.S("no launch window: " + RendezvousLaunch.LastWhy));
            if (_rdvMsg.Length > 0) ImGui.TextDisabled(Lang.S(_rdvMsg));
            Gui.Setting("Insertion below the target (km)", () => Config.Current.Starship.RdvInsertBelowKm, x => Config.Current.Starship.RdvInsertBelowKm = Math.Clamp(x, 10, 150), "%.0f", 5);
            Gui.Tip("Picks the launch window (the pad under the target's orbital plane) after which the ship waits least in its lower orbit before the transfer: the cheapest, most direct rendezvous. AUTO LAUNCH sets the ascent, time-warps to the window, starts the countdown at T-10 and, once the ship is in orbit, flies the rendezvous and the docking by itself.");
            return;
        }
        var m = RendezvousMission.Get(v);
        if (m != null)
        {
            Gui.Row("Rendezvous", $"{m.Ph}: {m.Status}", Gui.Green);
            if (ImGui.Button(Lang.S("STOP RENDEZVOUS"), new float2(220, 28))) RendezvousMission.Stop(v, "stopped by the pilot");
            Gui.Setting("Time warp in the RCS trims (x)", () => Config.Current.Starship.RdvRcsWarp, x => Config.Current.Starship.RdvRcsWarp = Math.Clamp(Math.Round(x), 1, 10), "%.0f", 1);
            Gui.Tip("The RCS trims far from the target (the end of the engine burns, plane trims) run at this time warp; the rest of the rendezvous warps by itself. Close to the target (the last legs and the brake) the RCS always runs at x1: at x10 it pushed the wrong way while the ship turned.");
        }
        else if (target != null && (target.GetPositionCci() - v.GetPositionCci()).Length() > 1000 && ImGui.Button(Lang.S("RENDEZVOUS + DOCK"), new float2(220, 28)))
            _rdvMsg = RendezvousMission.Start(v, target);
        Gui.Tip("From a lower orbit in about the target's plane: plane match, the Hohmann transfer with the engines, the close range to 100 m behind it, then the docking. The RCS only trims.");
    }

    private static string _dockMsg = "";
    private static List<(Vehicle tower, Part mz)> _towers = new();
    private static double _towersAt = double.NegativeInfinity;

    /// <summary>Which tower catches this vehicle: automatic (the one at its launch site, else the nearest) or one picked
    /// from every Mechazilla on this body - a ship of another build, or from a loaded save, comes home to any of them.</summary>
    private static void DrawCatchTower(Vehicle v, VehicleAutopilot ap)
    {
        double now = KsaBridge.Now;
        if (now - _towersAt > 2 || now < _towersAt) { _towersAt = now; _towers = Tower.CatchTowers(v.Orbit.Parent); }
        var L = ap.Landing;
        Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
        string Label((Vehicle tower, Part mz) t)
        {
            var (lat, lon) = KsaBridge.LatLonOf(v.Orbit.Parent, KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci));
            return System.FormattableString.Invariant($"'{t.tower.Id}' ({lat:0.0000}, {lon:0.0000}), {Gui.Dist((KsaBridge.V(t.tower.Orbit.StateVectors.PositionCci) - r).Length)}");
        }
        string auto = L.PickCatchTower(out var ap1, out string why, log: false) && L.CatchTowerId.Length == 0
            ? $"Automatic: '{ap1.tower.Id}' ({why})" : "Automatic (launch site / nearest)";
        string current = L.CatchTowerId.Length == 0 ? auto : $"'{L.CatchTowerId}'";
        ImGui.SetNextItemWidth(320);
        if (ImGui.BeginCombo(Lang.S("Catch tower"), Lang.S(current)))
        {
            if (ImGui.Selectable(Lang.S(auto), L.CatchTowerId.Length == 0)) L.CatchTowerId = "";
            foreach (var t in _towers)
                if (ImGui.Selectable(Lang.S(Label(t)), L.CatchTowerId == t.tower.Id)) L.CatchTowerId = t.tower.Id;
            ImGui.EndCombo();
        }
        if (_towers.Count == 0) ImGui.TextDisabled(Lang.S("no tower with a Mechazilla on this body"));
        Gui.Tip("The tower whose chopsticks catch THIS vehicle when LAND is engaged (Tower recovery). Automatic: the tower at the launch site it lifted off from, else the nearest one. Pick another one for a ship of an older build, a vehicle from a loaded save, or to come home to a different pad.");
    }

    private static void DrawShipDocking(Vehicle v, VehicleAutopilot ap)
    {
        int free = 0, docked = 0;
        foreach (DockingPort d in v.Parts.DockingPorts.Modules) { if (d.Docked) docked++; else free++; }
        if (free == 0 && docked == 0) return;
        var cfg = Config.Current.Starship;
        ImGui.SeparatorText(Lang.S("Docking and refuelling"));

        // not docked: target and DOCK
        if (docked == 0)
        {
            DrawRendezvous(v);
            var tv = v.Target as Vehicle;
            double dist = tv != null ? (tv.GetPositionCci() - v.GetPositionCci()).Length() : double.NaN;
            Gui.Row("Target", tv != null ? $"'{tv.Id}', {Gui.Dist(dist)}" : "none", tv != null ? Gui.Green : Gui.Muted);
            if (ImGui.Button(Lang.S("TARGET NEAREST PORT"), new float2(220, 28)))
            {
                Vehicle? best = null;
                double bd = 5000;
                foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
                {
                    if (o == v || o.IsDisposed || o.Parts == null) continue;
                    bool port = false;
                    foreach (DockingPort d in o.Parts.DockingPorts.Modules) if (!d.Docked) port = true;
                    double dd = (o.GetPositionCci() - v.GetPositionCci()).Length();
                    if (port && dd < bd) { bd = dd; best = o; }
                }
                if (best != null) InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = v, Target = best, TargetPart = null });
                _dockMsg = best != null ? $"target: '{best.Id}' ({Gui.Dist(bd)})" : "no vehicle with a free docking port within 5 km";
            }
            if (ap.DriverKind == DriverKind.Docking)
            {
                Gui.Row("Docking", ap.Docking.Status, Gui.Green);
                if (ImGui.Button(Lang.S("STOP DOCKING"), new float2(220, 28))) ap.Disengage("stopped by the pilot");
            }
            else if (ImGui.Button(Lang.S("DOCK"), new float2(220, 28)))
            {
                bool ok = tv != null && ap.Engage(DriverKind.Docking);
                _dockMsg = tv == null ? "set a target first" : ok ? "docking" : ap.Docking.Status;
            }
            if (_dockMsg.Length > 0) ImGui.TextDisabled(Lang.S(_dockMsg));
            Gui.Tip("This ship flies onto the target's docking port by itself (pulse-timed RCS: 10 cm/s, 3 cm/s inside 5 m, 2 cm/s at the end). The target does not move: it only fires its RCS in an emergency. Fly from the ship with the ACTIVE hardware (drogues).");
            return;
        }

        // docked: transfer and undock
        if (PropTransfer.Sides(v, out Tank[] act, out Tank[] pas, out _))
        {
            Gui.Row("Active ship tanks", PropTransfer.Fills(v, act), Gui.Muted);
            Gui.Row("Passive ship tanks", PropTransfer.Fills(v, pas), Gui.Muted);
            var job = PropTransfer.Get(v);
            if (job != null)
            {
                Gui.Row("Transfer", job.Status, Gui.Green);
                if (ImGui.Button(Lang.S("STOP TRANSFER"), new float2(220, 28))) PropTransfer.Stop(job, "stopped by the pilot");
            }
            else
            {
                bool a2p = cfg.ShipTransferActiveToPassive;
                if (StarshipControl.IsDepot(v))
                {
                    bool h = PropTransfer.Hungry(v);
                    if (ImGui.Button(Lang.S(h ? "FILL THE SHIP FROM THE DEPOT" : "FILL THE DEPOT FROM THE SHIP"), new float2(260, 28))) PropTransfer.Pump(v, h, cfg.ShipTransferRateKgS);
                    if (ImGui.Button(Lang.S(h ? "FILL THE DEPOT FROM THE SHIP" : "FILL THE SHIP FROM THE DEPOT"), new float2(260, 28))) PropTransfer.Pump(v, !h, cfg.ShipTransferRateKgS);
                }
                else
                {
                if (ImGui.Button(Lang.S(a2p ? "TRANSFER: ACTIVE -> PASSIVE" : "TRANSFER: PASSIVE -> ACTIVE"), new float2(220, 28)))
                    PropTransfer.Start(v, a2p ? act : pas, a2p ? pas : act, cfg.ShipTransferRateKgS);
                Gui.Toggle("From the active ship to the passive one", () => cfg.ShipTransferActiveToPassive, x => cfg.ShipTransferActiveToPassive = x);
                }
            }
            Gui.Setting("Transfer rate (kg/s)", () => cfg.ShipTransferRateKgS, x => cfg.ShipTransferRateKgS = Math.Clamp(x, 10, 50000), "%.0f", 100);
            Gui.Setting("Donor keeps for its return (t)", () => cfg.ShipVentTargetT, x => cfg.ShipVentTargetT = Math.Max(x, 20), "%.0f", 1);
            Gui.Tip("LOX into LOX and CH4 into CH4, each in proportion to the room left so both finish together. The donor always keeps its return reserve (its deorbit and tower catch: the same reserve as the propellant vent). It stops by itself when the receiver is full or the donor is down to its reserve. Works in time warp.");
        }
        else Gui.Row("Docked", $"{docked} port(s)", Gui.Green);
        if (ImGui.Button(Lang.S("UNDOCK"), new float2(220, 28)))
        {
            if (PropTransfer.Get(v) is { } j) PropTransfer.Stop(j, "undocked");
            foreach (DockingPort d in v.Parts.DockingPorts.Modules)
                if (d.Docked)
                {
                    InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData { Vehicle = v, DockingPort = d, Undock = true });
                    break;
                }
        }
    }


    private static void DrawTowerControls(Vehicle v, Vec3 r)
    {
        Vehicle? tv = Tower.AnimatedParts(v).Count > 0 ? v : Tower.NearestGround(r, 20_000);
        if (tv == null) return;
        var parts = Tower.AnimatedParts(tv);
        if (parts.Count == 0) return;
        ImGui.SeparatorText(Lang.S("Tower controls"));
        Gui.Tip("Moves every piece of a movement together (KSA's own \"Actuate\" slider in the part menu now does too).");
        foreach (var (part, clips) in parts)
        {
            string pid = part.Template.Id.Replace("KJGSE_", "");
            ImGui.TextDisabled(Lang.S(pid));
            foreach (string clip in clips)
            {
                double g = Tower.Goal(part, clip);
                if (double.IsNaN(g)) continue;
                float f = (float)g;
                string label = (ClipNames.TryGetValue(clip, out var nm) ? nm : clip) + "##" + part.InstanceId + clip;
                if (ImGui.SliderFloat(Lang.S(label), ref f, 0f, 1f)) Tower.Drive(part, clip, f);
            }
        }
        DrawLightGroups(tv);
        DrawPadEffects(tv);
        if (PadFueling.HasMount(tv))
        {
            ImGui.SeparatorText(Lang.S("Launch mount fueling"));
            Gui.Tip("Launch mount fueling: fills every tank of the vehicle standing on the mount, about 5.5 t/s.");
            bool f = PadFueling.IsOn(tv);
            if (ImGui.Checkbox(Lang.S("Fueling##padfuel"), ref f)) PadFueling.Set(tv, f);
            string st = PadFueling.Status(tv);
            if (st.Length > 0) { ImGui.SameLine(); ImGui.TextDisabled(Lang.S(st)); }
        }
    }

    private static void DrawPadEffects(Vehicle tv)
    {
        bool header = false;
        foreach (Part p in tv.Parts.Parts)
        {
            var fx = PadEffects.EffectsOf(p);
            if (fx.Count == 0) continue;
            if (!header)
            {
                ImGui.SeparatorText(Lang.S("Pad water and steam"));
                Gui.Tip("Deluge, trench, ring water and tower vent: each ramps up / down at its own rate. The flame-bucket steam starts by itself at liftoff.");
                header = true;
            }
            foreach (var (name, label, on, power) in fx)
            {
                bool b = on;
                if (ImGui.Checkbox(Lang.S(label + "##" + p.InstanceId + name), ref b)) PadEffects.Set(p, name, b);
                if (power > 0) { ImGui.SameLine(); ImGui.TextDisabled(Lang.S($"{power * 100:0}%")); }
            }
        }
    }

    private static void DrawLightGroups(Vehicle tv)
    {
        bool header = false;
        foreach (Part p in tv.Parts.Parts)
        {
            var groups = LightGroups.GroupsOf(p.Template.Id);
            if (groups.Count == 0) continue;
            if (!header)
            {
                ImGui.SeparatorText(Lang.S("Tower lights"));
                Gui.Tip("The tower's light groups, each with its own switch and brightness. Off at start.");
                header = true;
            }
            ImGui.TextDisabled(Lang.S(p.Template.Id.Replace("KJGSE_", "")));
            foreach (var g in groups)
            {
                var st = LightGroups.Get(p.Template.Id, g.Name);
                string id = "##" + p.InstanceId + g.Name;
                bool on = st.On;
                if (ImGui.Checkbox(Lang.S(g.Name + id), ref on)) st.On = on;
                if (g.CanBlink)
                {
                    ImGui.SameLine();
                    bool bl = st.Blink;
                    if (ImGui.Checkbox(Lang.S("Blink" + id + "b"), ref bl)) st.Blink = bl;
                    if (st.Blink)
                    {
                        float r = (float)st.BlinkRate;
                        if (ImGui.SliderFloat(Lang.S("Blink rate (Hz)" + id + "r"), ref r, 0.2f, 2f, "%.1f")) st.BlinkRate = r;
                    }
                }
                float m = (float)st.Multiplier;
                if (ImGui.SliderFloat(Lang.S("Intensity multiplier" + id + "m"), ref m, 0.1f, 30f, "%.1f")) st.Multiplier = m;
            }
        }
    }
}
