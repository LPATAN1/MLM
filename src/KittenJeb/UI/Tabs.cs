using System;
using Brutal.ImGuiApi;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    private static double _apAltKm = 150;
    private static double _peAltKm = 100;
    private static double _hohmannKm = 300;
    private static double _incDeg;

    // ------------------------------------------------------------------------------------------------
    // ATTITUDE
    // ------------------------------------------------------------------------------------------------

    private static readonly (AttitudeMode mode, string label)[] AttitudeButtons =
    {
        (AttitudeMode.Prograde, "PROGRADE"), (AttitudeMode.Retrograde, "RETROGRADE"),
        (AttitudeMode.Normal, "NORMAL"), (AttitudeMode.AntiNormal, "ANTI-NORMAL"),
        (AttitudeMode.RadialOut, "RADIAL OUT"), (AttitudeMode.RadialIn, "RADIAL IN"),
        (AttitudeMode.SurfacePrograde, "SURF PROGRADE"), (AttitudeMode.SurfaceRetrograde, "SURF RETROGRADE"),
        (AttitudeMode.Up, "UP (VERTICAL)"), (AttitudeMode.Hold, "HOLD"),
        (AttitudeMode.Target, "TARGET"), (AttitudeMode.AntiTarget, "ANTI-TARGET"),
        (AttitudeMode.ManeuverNode, "MANEUVER NODE"), (AttitudeMode.HeadingPitch, "HEADING/PITCH"),
    };

    private static void DrawAttitude(Vehicle v, VehicleAutopilot ap)
    {
        var att = ap.Attitude;
        bool engaged = ap.DriverKind == DriverKind.Attitude;
        Gui.TextWrapped("Points the vehicle using KSA's attitude controller. Click a mode to engage it.");
        for (int i = 0; i < AttitudeButtons.Length; i++)
        {
            var (mode, label) = AttitudeButtons[i];
            bool active = engaged && att.Mode == mode;
            if (active) ImGui.PushStyleColor(ImGuiCol.Button, new Brutal.Numerics.float4(0.2f, 0.55f, 0.25f, 1f));
            if (ImGui.Button(Lang.S(label), new Brutal.Numerics.float2(140, 0)))
            {
                att.SetMode(mode);
                if (!engaged) ap.Engage(DriverKind.Attitude);
            }
            if (active) ImGui.PopStyleColor();
            if (i % 3 != 2) ImGui.SameLine();
        }
        ImGui.NewLine();
        ImGui.SeparatorText(Lang.S("Heading / pitch / roll"));
        Gui.InputD("Heading (deg)", ref att.Heading, "%.1f", 1);
        Gui.InputD("Pitch (deg)", ref att.Pitch, "%.1f", 1);
        Gui.InputD("Roll (deg)", ref att.Roll, "%.1f", 5);

        ImGui.SeparatorText(Lang.S("Throttle"));
        bool ct = att.ControlThrottle;
        if (ImGui.Checkbox(Lang.S("Control throttle"), ref ct)) att.ControlThrottle = ct;
        if (att.ControlThrottle)
        {
            float t = (float)att.Throttle;
            if (ImGui.SliderFloat(Lang.S("Throttle"), ref t, 0f, 1f)) att.Throttle = t;
        }

        ImGui.Spacing();
        if (engaged)
        {
            if (ImGui.Button(Lang.S("OFF"))) ap.Disengage("pilot");
            ImGui.SameLine();
            Gui.TextColored(in Gui.Green, att.Status);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // ASCENT
    // ------------------------------------------------------------------------------------------------

    private static void DrawAscent(Vehicle v, VehicleAutopilot ap)
    {
        var s = Config.Current.Ascent;
        var g = ap.Ascent.Guidance;
        bool engaged = ap.DriverKind == DriverKind.Ascent;

        ImGui.SeparatorText(Lang.S("Target orbit"));
        Gui.Setting("Target altitude (km)", () => s.TargetAltitude / 1000, x => s.TargetAltitude = x * 1000, "%.1f", 1);
        Gui.Setting("Inclination (deg)", () => s.TargetInclination, x => s.TargetInclination = x, "%.2f", 1);
        Gui.Toggle("Northbound launch", () => s.Northbound, x => s.Northbound = x);

        ImGui.SeparatorText(Lang.S("Ascent guidance"));
        {
            string[] modes = { "Classic path (+ insertion on real-scale planets)", "KittenJeb closed-loop", "Classic path, pure" };
            int mi = (int)s.Mode;
            ImGui.SetNextItemWidth(300);
            if (ImGui.BeginCombo(Lang.S("Mode"), Lang.S(modes[Math.Clamp(mi, 0, 2)])))
            {
                for (int i = 0; i < modes.Length; i++)
                    if (ImGui.Selectable(Lang.S(modes[i]), i == mi)) { s.Mode = (AscentMode)i; Gui.MarkDirty(); }
                ImGui.EndCombo();
            }
            Gui.Tip("Classic path: a classic gravity-turn ascent path, scaled to this planet's atmosphere. On real-scale planets, once in thin air with the apoapsis still short, a closed-loop insertion takes over (PVG). 'Pure' never hands over.");
        }
        if (s.Mode != AscentMode.KittenJeb)
        {
            var g0 = ap.Ascent.Guidance;
            var planet0 = KsaBridge.Planet(v.Orbit.Parent);
            Gui.Toggle("Automatic altitude turn (auto path)", () => s.MjAutoPath, x => s.MjAutoPath = x);
            if (s.MjAutoPath)
            {
                Gui.TextColored(Gui.Muted, $"  turn from {g0.MjTurnStartAltitude(planet0) / 1000:0.0} km / {g0.MjTurnStartVelocity(planet0):0} m/s to {g0.MjTurnEndAltitude(planet0) / 1000:0.0} km (5 % / 85 % of the atmosphere)");
            }
            else
            {
                Gui.Setting("Turn start altitude (km)", () => s.MjTurnStartAltitude / 1000, x => s.MjTurnStartAltitude = Math.Max(0, x * 1000), "%.2f", 0.5);
                Gui.Setting("Turn start velocity (m/s)", () => s.MjTurnStartVelocity, x => s.MjTurnStartVelocity = Math.Max(0, x), "%.0f", 5);
                Gui.Setting("Turn end altitude (km)", () => s.MjTurnEndAltitude / 1000, x => s.MjTurnEndAltitude = Math.Max(1000, x * 1000), "%.1f", 5);
            }
            Gui.Setting("Turn shape (0.4)", () => s.MjTurnShapeExponent, x => s.MjTurnShapeExponent = Math.Clamp(x, 0.1, 1.5), "%.2f", 0.05);
            Gui.Setting("Final flight path angle (deg)", () => s.MjTurnEndAngle, x => s.MjTurnEndAngle = Math.Clamp(x, 0, 60), "%.1f", 1);
        }

        ImGui.SeparatorText(Lang.S("Gravity turn"));
        {
            string[] names = { "Balanced", "Lofted (leave the air sooner)", "Shallow", "Auto (by drag per mass)" };
            int pi = (int)s.Profile;
            ImGui.SetNextItemWidth(220);
            if (ImGui.BeginCombo(Lang.S("Ascent profile"), Lang.S(names[Math.Clamp(pi, 0, 3)])))
            {
                for (int i = 0; i < names.Length; i++)
                    if (ImGui.Selectable(Lang.S(names[i]), i == pi)) { s.Profile = (AscentProfile)i; Gui.MarkDirty(); }
                ImGui.EndCombo();
            }
            if (s.Profile == AscentProfile.Auto && ap.Ascent.Guidance.IsActive) { ImGui.SameLine(); Gui.TextColored(Gui.Muted, "-> " + ap.Ascent.Guidance.EffectiveProfile); }
            Gui.Tip("Auto: Lofted for vehicles with a lot of drag per mass in KSA's drag model (wide boosters with SRBs, radial tanks...), Balanced otherwise. Balanced: real-launcher trade between drag and gravity losses. Lofted: climbs steeper and leaves the dense air sooner (less drag and heating, more gravity loss). Shallow: turns early (powerful rockets, low orbits).");
        }
        Gui.Setting("Turn start speed (m/s)", () => s.TurnStartSpeed, x => s.TurnStartSpeed = x, "%.0f", 5);
        Gui.Setting("Turn end altitude (km)", () => s.TurnEndAltitude / 1000, x => s.TurnEndAltitude = x * 1000, "%.1f", 1);
        Gui.Tip("0 = 55 % of the atmosphere height");
        Gui.Setting("Turn shape", () => s.TurnShape, x => s.TurnShape = Math.Clamp(x, 0.2, 1.5), "%.2f", 0.05);
        Gui.Tip("Exponent of the flight-path profile: lower = earlier, flatter turn; higher = lofted");
        Gui.Setting("Path angle at turn end (deg)", () => s.TurnEndAngle, x => s.TurnEndAngle = Math.Clamp(x, 0, 60), "%.1f", 1);
        Gui.Tip("Flight-path angle above the horizon at the turn-end altitude. After the turn a closed-loop insertion flies the vehicle into the target orbit (direct injection, or coast + circularisation when the stage can do it at apoapsis).");

        ImGui.SeparatorText(Lang.S("Limits"));
        Gui.Setting("Max Q (kPa, 0=off)", () => s.MaxQ / 1000, x => s.MaxQ = Math.Max(0, x * 1000), "%.1f", 1);
        Gui.Setting("Max AoA at max-Q (deg)", () => s.MaxAoA, x => s.MaxAoA = Math.Max(0, x), "%.1f", 0.5);
        Gui.Setting("q*alpha limit (kPa*deg)", () => s.QAlpha, x => s.QAlpha = Math.Clamp(x, 5, 500), "%.0f", 5);
        Gui.Tip("Aerodynamic load limit: allowed angle of attack = limit / dynamic pressure (never below the max-Q value). Keeps the rocket stable and in one piece in thick air.");
        Gui.Setting("Max acceleration (g, 0=off)", () => s.MaxAccelG, x => s.MaxAccelG = Math.Max(0, x), "%.2f", 0.1);
        Gui.Setting("Max throttle", () => s.MaxThrottle, x => s.MaxThrottle = Math.Clamp(x, 0.05, 1), "%.2f", 0.05);
        Gui.Toggle("Automatic staging", () => s.AutoStage, x => s.AutoStage = x);
        Gui.Toggle("Circularise at apoapsis", () => s.AutoCircularize, x => s.AutoCircularize = x);

        ImGui.SeparatorText(Lang.S("Booster recovery"));
        bool rec = ap.Landing.RecoverArmed(v);
        if (ImGui.Checkbox(Lang.S("Auto-land the first stage after separation"), ref rec))
        {
            ap.Landing.SetRecover(rec);
            if (rec && !LaunchSites.TryGet(v, out _) && KsaBridge.OnGround(v)) LaunchSites.Record(v);
        }
        Gui.TextColored(in Gui.Muted, "Otherwise at separation the upper stage keeps ASCENT and you fly it; the booster is released (engines off) - take it from 'Separated stages' in FLIGHT.");
        Gui.Tip("When a stage with engines separates, it flies LAND on its own (boostback, entry, landing burn) to the landing target set in the LANDING tab (launch site by default). The booster needs a command module / probe core.");
        if (rec)
        {
            Gui.TextColored(in Gui.Muted, $"Booster target: {ap.Landing.TargetMode}");
        }

        DrawAscentPlanner(v, s, engaged);

        ImGui.Spacing();
        bool padb = !engaged && PadLaunch.Detect(v);
        if (padb)
        {
            bool on = PadLaunch.Enabled(v);
            if (ImGui.Checkbox(Lang.S("PADB launch sequence (T-10: deluge, ignition + ship QD away, release)"), ref on)) PadLaunch.SetEnabled(v, on);
        }
        if (padb && Game.Poll.LaunchPoll.Running(v))
        {
            Gui.TextColored(in Gui.Muted, Game.Poll.LaunchPoll.Status(v));
            if (ImGui.Button(Lang.S("ABORT COUNTDOWN"), new Brutal.Numerics.float2(220, 30))) Game.Poll.LaunchPoll.CallOff(v, false);
        }
        else if (padb && PadLaunch.Running(v))
        {
            Gui.Row("Countdown", $"T-{System.Math.Max(PadLaunch.TMinus(v), 0):0} s", Gui.Green);
            Gui.TextColored(in Gui.Muted, PadLaunch.Status(v));
            if (ImGui.Button(Lang.S("ABORT COUNTDOWN"), new Brutal.Numerics.float2(220, 30))) PadLaunch.Abort(v);
        }
        else if (!engaged)
        {
            if (ImGui.Button(Lang.S("LAUNCH / ENGAGE ASCENT"), new Brutal.Numerics.float2(220, 30)))
            {
                if (padb && PadLaunch.Enabled(v) && KsaBridge.OnGround(v)) Game.Poll.LaunchPoll.Start(v);
                else if (!ap.Engage(DriverKind.Ascent)) Say("Ascent: " + ap.Ascent.Status);
            }
        }
        else
        {
            if (ImGui.Button(Lang.S("ABORT ASCENT"), new Brutal.Numerics.float2(220, 30))) ap.Disengage("pilot");
        }

        ImGui.SeparatorText(Lang.S("Status"));
        Gui.Row("Phase", g.Phase.ToString(), engaged ? Gui.Green : Gui.Muted);
        Gui.Row("Launch azimuth", Gui.F(g.LaunchAzimuth, "0.0") + "°");
        var d = g.Diag;
        Gui.Row(g.Phase == AscentPhase.GravityTurn ? "Path reference / pitch cmd" : "Pitch program / cmd", $"{Gui.F(d.PitchProgram)}° / {Gui.F(d.PitchCommand)}°");
        Gui.Row("Angle of attack", Gui.F(d.AoA) + "°");
        Gui.Row("Dynamic pressure", $"{Gui.F(d.DynamicPressure / 1000, "0.00")} kPa (max {Gui.F(d.MaxQSeen / 1000, "0.0")})");
        Gui.Row("Apoapsis / periapsis", $"{Gui.Dist(d.Apoapsis)} / {Gui.Dist(d.Periapsis)}");
        if (g.Phase == AscentPhase.Circularize) Gui.Row("Circularisation dv", Gui.F(d.CircularizeDv) + " m/s");
        if (!string.IsNullOrEmpty(d.Status)) Gui.TextWrapped(d.Status);
    }

    // ------------------------------------------------------------------------------------------------
    // ASCENT PLANNER
    // ------------------------------------------------------------------------------------------------

    private static Vehicle? _planAutoFor;

    private static void DrawAscentPlanner(Vehicle v, AscentSettings s, bool engaged)
    {
        ImGui.SeparatorText(Lang.S("Ascent planner (propellant to orbit)"));
        Gui.Setting("Keep in 1st stage for landing (%)", () => s.BoosterReserve * 100, x => s.BoosterReserve = Math.Clamp(x, 0, 80) / 100, "%.1f", 1);
        Gui.Tip("ASCENT cuts the first stage (MECO) and separates when only this share of its propellant is left, so the booster keeps it for boostback / entry / landing. 0 = burn it all.");
        Gui.Setting("Margin left in orbit (%)", () => s.PlanMargin * 100, x => s.PlanMargin = Math.Clamp(x, 0, 50) / 100, "%.1f", 1);

        var job = AscentPlan.Current;
        bool running = job != null && !job.Done;
        bool onGround = KsaBridge.OnGround(v);
        // estimate once automatically on the pad
        if (onGround && _planAutoFor != v && !running)
        {
            _planAutoFor = v;
            AscentPlan.Start(v, false);
            job = AscentPlan.Current;
            running = job != null && !job.Done;
        }
        if (running) ImGui.BeginDisabled();
        if (ImGui.Button(Lang.S("ESTIMATE"))) AscentPlan.Start(v, false);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("FIND MAX LANDING RESERVE"))) AscentPlan.Start(v, true);
        if (running) ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) Gui.SetTooltip("Largest share of the first stage's propellant it can keep while the vehicle still reaches the target orbit with the margin.");

        if (job == null || job.Vehicle != v) return;
        if (running)
        {
            Gui.TextColored(Gui.Muted, "Simulating the ascent...");
            return;
        }
        if (!string.IsNullOrEmpty(job.Error))
        {
            Gui.TextColored(Gui.Red, "Planner: " + job.Error);
            return;
        }

        // stages as KSA reports them
        if (ImGui.BeginTable("plan_stages", 6, ImGuiTableFlags.Borders | ImGuiTableFlags.SizingFixedFit, (Brutal.Numerics.float2?)null))
        {
            ImGui.TableSetupColumn(Lang.S("Stage"));
            ImGui.TableSetupColumn(Lang.S("Mass t"));
            ImGui.TableSetupColumn(Lang.S("Prop t"));
            ImGui.TableSetupColumn(Lang.S("Thrust SL/vac kN"));
            ImGui.TableSetupColumn(Lang.S("TWR"));
            ImGui.TableSetupColumn(Lang.S("dv vac"));
            ImGui.TableHeadersRow();
            double g = KsaBridge.Planet(v.Orbit.Parent).Gravity(KsaBridge.V(v.Orbit.StateVectors.PositionCci)).Length;
            int i = 0;
            foreach (var st in job.Stages)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{++i}"));
                ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{st.WetMass / 1000:0.0}"));
                ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{st.BurnMass / 1000:0.0}"));
                ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{st.ThrustSeaLevel / 1000:0} / {st.ThrustVacuum / 1000:0}"));
                ImGui.TableNextColumn();
                double twr = st.WetMass > 0 ? (i == 1 ? st.ThrustSeaLevel : st.ThrustVacuum) / (st.WetMass * g) : 0;
                Gui.TextColored(twr < 1.15 ? Gui.Red : twr < 1.3 ? Gui.Yellow : Gui.Green, $"{twr:0.00}");
                ImGui.TableNextColumn(); ImGui.Text(Lang.S($"{st.DeltaVVacuum:0}"));
            }
            ImGui.EndTable();
        }

        var r = job.Result;
        if (r == null) return;
        string target = $"{s.TargetAltitude / 1000:0} km";
        if (r.Orbit && r.MarginOk)
            Gui.TextColored(Gui.Green, $"CAN REACH ORBIT ({target}): {r.Periapsis / 1000:0} x {r.Apoapsis / 1000:0} km, {r.FinalPropellantLeft / 1000:0.0} t / {r.FinalDeltaVLeft:0} m/s left ({r.FinalMarginFraction * 100:0}%)");
        else if (r.Orbit)
            Gui.TextColored(Gui.Yellow, $"ORBIT BUT BELOW THE MARGIN ({target}): only {r.FinalPropellantLeft / 1000:0.0} t / {r.FinalDeltaVLeft:0} m/s left ({r.FinalMarginFraction * 100:0}%)");
        else
            Gui.TextColored(Gui.Red, $"CANNOT REACH {target}: {r.Failure}, about {r.DeltaVShort:0} m/s short (ends Ap {r.Apoapsis / 1000:0} km)");

        if (job.Profiles.Count > 0)
        {
            ImGui.Text(Lang.S("Profiles:"));
            foreach (var (prof, pr) in job.Profiles)
            {
                ImGui.SameLine();
                var col = pr.Orbit && pr.MarginOk ? Gui.Green : pr.Orbit ? Gui.Yellow : Gui.Red;
                Gui.TextColored(col, pr.Orbit ? $"{prof} {pr.FinalPropellantLeft / 1000:0.0} t" : $"{prof} no orbit");
            }
        }
        if (job.FindReserve)
        {
            if (job.Reserve > 0)
            {
                Gui.TextColored(Gui.Cyan, $"Max landing reserve: {job.Reserve * 100:0.0}% of the first stage");
                if (ImGui.SmallButton(Lang.S("Use it"))) { s.BoosterReserve = System.Math.Floor(job.Reserve * 1000) / 1000; Gui.MarkDirty(); }
            }
            else
            {
                Gui.TextColored(Gui.Yellow, "No landing reserve possible: every bit of the first stage is needed to reach orbit.");
            }
        }
        if (r.HasBooster && r.MecoTime > 0)
        {
            Gui.Row("MECO", $"T+{r.MecoTime:0} s, {r.MecoAltitude / 1000:0} km, {r.MecoHorizontalSpeed:0} m/s horizontal, {r.MecoDownrange / 1000:0} km downrange");
            string verdict = r.BoosterDeltaV >= r.RtlsDeltaVNeeded ? "enough to return to the launch site"
                : r.BoosterDeltaV >= r.DownrangeDeltaVNeeded ? "enough for a downrange (drone ship) landing, not to come back"
                : "not enough to land";
            var col = r.BoosterDeltaV >= r.RtlsDeltaVNeeded ? Gui.Green : r.BoosterDeltaV >= r.DownrangeDeltaVNeeded ? Gui.Yellow : Gui.Red;
            Gui.Row("Booster keeps", $"{r.BoosterPropellant / 1000:0.0} t = {r.BoosterDeltaV:0} m/s", col);
            Gui.TextColored(col, $"  {verdict} (RTLS ~{r.RtlsDeltaVNeeded:0} m/s, downrange ~{r.DownrangeDeltaVNeeded:0} m/s, rough)");
        }
        Gui.TextColored(Gui.Muted, "Simulated with this tab's settings, KSA's stage masses/thrust and a simple drag model: expect a few % difference.");
    }

    // ------------------------------------------------------------------------------------------------
    // MANEUVER
    // ------------------------------------------------------------------------------------------------

    private static void DrawManeuver(Vehicle v, VehicleAutopilot ap)
    {
        var ms = Config.Current.Maneuver;
        bool engaged = ap.DriverKind == DriverKind.Maneuver;
        BurnTarget? burn = v.FlightComputer.Burn;

        ImGui.SeparatorText(Lang.S("Next maneuver node"));
        if (burn == null)
        {
            Gui.TextColored(in Gui.Muted, "No maneuver node.");
        }
        else
        {
            double dv = KsaBridge.V(burn.DeltaVToGoCci).Length;
            double tNode = (burn.ImpulsiveInstant - Universe.GetElapsedTime()).Seconds();
            double burnTime = ap.HasState ? ManeuverLogic.BurnTime(dv, ap.LastState) : double.NaN;
            if (!ap.HasState) burnTime = ManeuverLogic.BurnTime(dv, KsaBridge.Capture(v));
            Gui.Row("Delta-v to go", Gui.F(dv, "0.0") + " m/s");
            Gui.Row("Time to node", Gui.Time(tNode));
            Gui.Row("Burn time (estimate)", Gui.Time(burnTime));
            Gui.Row("Ignition in", Gui.Time(tNode - burnTime / 2));
        }

        if (!engaged)
        {
            ImGui.BeginDisabled(burn == null);
            if (ImGui.Button(Lang.S("EXECUTE NODE"), new Brutal.Numerics.float2(150, 28)))
            {
                ap.Maneuver.ExecuteAll = false;
                if (!ap.Engage(DriverKind.Maneuver)) Say(ap.Maneuver.Status);
            }
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("EXECUTE ALL"), new Brutal.Numerics.float2(120, 28)))
            {
                ap.Maneuver.ExecuteAll = true;
                if (!ap.Engage(DriverKind.Maneuver)) Say(ap.Maneuver.Status);
            }
            ImGui.EndDisabled();
        }
        else
        {
            if (ImGui.Button(Lang.S("ABORT BURN"), new Brutal.Numerics.float2(150, 28))) ap.Disengage("pilot");
            ImGui.SameLine();
            Gui.TextColored(in Gui.Green, ap.Maneuver.Logic.State.ToString());
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(burn == null);
        if (ImGui.Button(Lang.S("WARP TO NODE"))) ap.Maneuver.WarpToNode();
        ImGui.EndDisabled();

        Gui.Setting("Cut-off tolerance (m/s)", () => ms.Tolerance, x => ms.Tolerance = Math.Max(0.01, x), "%.2f", 0.05);
        Gui.Setting("Align tolerance (deg)", () => ms.AlignTolerance, x => ms.AlignTolerance = Math.Max(0.5, x), "%.1f", 0.5);
        Gui.Toggle("Remove node when done", () => ms.RemoveNodeWhenDone, x => ms.RemoveNodeWhenDone = x);

        ImGui.SeparatorText(Lang.S("Orbital tools (create nodes)"));
        if (ImGui.Button(Lang.S("Circularise at Ap"))) Say(OrbitalTools.Circularize(v, true));
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("at Pe"))) Say(OrbitalTools.Circularize(v, false));
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("now"))) Say(OrbitalTools.CircularizeNow(v));

        Gui.InputD("New apoapsis (km)", ref _apAltKm, "%.1f", 10);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Set Ap"))) Say(OrbitalTools.SetApsis(v, _apAltKm * 1000, true));
        Gui.InputD("New periapsis (km)", ref _peAltKm, "%.1f", 10);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Set Pe"))) Say(OrbitalTools.SetApsis(v, _peAltKm * 1000, false));
        Gui.InputD("Hohmann to (km)", ref _hohmannKm, "%.1f", 10);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Transfer"))) Say(OrbitalTools.Hohmann(v, _hohmannKm * 1000));
        Gui.InputD("Inclination (deg)", ref _incDeg, "%.2f", 1);
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Change inc."))) Say(OrbitalTools.ChangeInclination(v, _incDeg));
        if (ImGui.Button(Lang.S("Delete all nodes"))) ManeuverModule.ClearNodes(v);
    }

    // ------------------------------------------------------------------------------------------------
    // RENDEZVOUS
    // ------------------------------------------------------------------------------------------------

    private static void DrawRendezvous(Vehicle v, VehicleAutopilot ap)
    {
        var rs = Config.Current.Rendezvous;
        IOrbiter? target = v.Target;
        ImGui.SeparatorText(Lang.S("Target"));
        if (target == null)
        {
            Gui.TextWrapped("No target. Select one in the map / target menu.");
            return;
        }
        Gui.Row("Target", ((IObjectId)target).Id);
        if (OrbitalTools.TryTarget(v, out var tr, out var tv, out var err))
        {
            Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
            Vec3 vel = KsaBridge.V(v.Orbit.StateVectors.VelocityCci);
            Gui.Row("Distance", Gui.Dist((tr - r).Length));
            Gui.Row("Relative speed", Gui.F((vel - tv).Length, "0.00") + " m/s");
            var ca = OrbitalTools.ClosestApproachInfo(v);
            if (ca.HasValue)
            {
                Gui.Row("Closest approach", $"{Gui.Dist(ca.Value.distance)} in {Gui.Time(ca.Value.time)}");
                Gui.Row("Rel. speed at CA", Gui.F(ca.Value.relSpeed, "0.0") + " m/s");
            }
        }
        else
        {
            Gui.TextColored(in Gui.Yellow, err);
        }

        ImGui.SeparatorText(Lang.S("Planning (creates nodes)"));
        if (ImGui.Button(Lang.S("Match planes"))) Say(OrbitalTools.MatchPlanes(v));
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("Intercept (Lambert)"))) Say(OrbitalTools.InterceptTarget(v, includeArrivalBurn: true));
        Gui.Tip("Scans departure/flight times, solves Lambert's problem and creates the cheapest transfer + arrival burn.");
        if (ImGui.Button(Lang.S("Match velocity at closest approach"))) Say(OrbitalTools.MatchVelocityAtClosestApproach(v));

        ImGui.SeparatorText(Lang.S("Close-range autopilot"));
        Gui.Setting("Max approach speed (m/s)", () => rs.MaxApproachSpeed, x => rs.MaxApproachSpeed = Math.Max(0.5, x), "%.1f", 1);
        Gui.Setting("Hold distance (m)", () => rs.HoldDistance, x => rs.HoldDistance = Math.Max(5, x), "%.0f", 5);
        bool engaged = ap.DriverKind == DriverKind.Rendezvous;
        if (ImGui.Button(Lang.S("APPROACH")))
        {
            ap.Rendezvous.RequestedMode = RendezvousMode.Approach;
            if (engaged) ap.Rendezvous.Logic.Mode = RendezvousMode.Approach;
            else if (!ap.Engage(DriverKind.Rendezvous)) Say(ap.Rendezvous.Status);
        }
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("KILL REL. VELOCITY")))
        {
            ap.Rendezvous.RequestedMode = RendezvousMode.KillRelativeVelocity;
            if (engaged) ap.Rendezvous.Logic.Mode = RendezvousMode.KillRelativeVelocity;
            else if (!ap.Engage(DriverKind.Rendezvous)) Say(ap.Rendezvous.Status);
        }
        if (engaged)
        {
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("OFF"))) ap.Disengage("pilot");
            Gui.TextColored(in Gui.Green, ap.Rendezvous.Status);
        }
    }

    // ------------------------------------------------------------------------------------------------
    // DOCKING
    // ------------------------------------------------------------------------------------------------

    private static void DrawDocking(Vehicle v, VehicleAutopilot ap)
    {
        var ds = Config.Current.Docking;
        bool engaged = ap.DriverKind == DriverKind.Docking;
        Gui.TextWrapped("1) Target the other vessel's docking port.  2) 'Control from here' on your own docking port.  3) Get within ~200 m with low relative speed (RENDEZVOUS tab).  4) DOCK.");
        Gui.Row("Target part", v.TargetPart != null ? v.TargetPart.ToString() ?? "port" : "(none: vessel centre)");
        Gui.Row("Control part", v.ControlPart != null ? v.ControlPart.ToString() ?? "part" : "(root)");

        Gui.Setting("Approach speed (m/s)", () => ds.ApproachSpeed, x => ds.ApproachSpeed = Math.Clamp(x, 0.05, 3), "%.2f", 0.05);
        Gui.Setting("Standoff distance (m)", () => ds.StandoffDistance, x => ds.StandoffDistance = Math.Max(2, x), "%.1f", 1);
        Gui.Setting("Lateral tolerance (m)", () => ds.LateralTolerance, x => ds.LateralTolerance = Math.Max(0.02, x), "%.2f", 0.05);
        Gui.Setting("Max lateral speed (m/s)", () => ds.MaxLateralSpeed, x => ds.MaxLateralSpeed = Math.Max(0.05, x), "%.2f", 0.05);
        Gui.Setting("RCS deadband (m/s)", () => ds.Deadband, x => ds.Deadband = Math.Max(0.005, x), "%.3f", 0.005);

        if (!engaged)
        {
            if (ImGui.Button(Lang.S("DOCK"), new Brutal.Numerics.float2(120, 28)))
            {
                ap.Docking.AlignOnly = false;
                if (!ap.Engage(DriverKind.Docking)) Say(ap.Docking.Status);
            }
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("ALIGN ONLY"), new Brutal.Numerics.float2(120, 28)))
            {
                ap.Docking.AlignOnly = true;
                if (!ap.Engage(DriverKind.Docking)) Say(ap.Docking.Status);
            }
        }
        else
        {
            if (ImGui.Button(Lang.S("STOP"), new Brutal.Numerics.float2(120, 28))) ap.Disengage("pilot");
            Gui.Row("Distance", Gui.F(ap.Docking.Distance, "0.00") + " m");
            Gui.Row("Lateral offset", Gui.F(ap.Docking.Lateral, "0.00") + " m");
            Gui.Row("Closing speed", Gui.F(ap.Docking.ClosingSpeed, "0.00") + " m/s");
            Gui.TextColored(in Gui.Green, ap.Docking.Status);
        }
    }
}
