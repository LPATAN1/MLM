using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

internal static partial class MainWindow
{
    private static bool _showAdvanced;

    private static void DrawLanding(Vehicle v, VehicleAutopilot ap)
    {
        var L = ap.Landing;
        var set = Config.Current.Landing;
        var g = L.Guidance;
        bool engaged = ap.DriverKind == DriverKind.Landing;
        IParentBody body = v.Orbit.Parent;
        Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);

        // ---- Big controls -------------------------------------------------------------------------
        var big = new float2(105, 34);
        if (!engaged)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.15f, 0.5f, 0.2f, 1f));
            if (ImGui.Button(Lang.S("LAND"), big))
            {
                if (!ap.Engage(DriverKind.Landing)) Say("LAND: " + L.Status);
            }
            ImGui.PopStyleColor();
        }
        else
        {
            ImGui.PushStyleColor(ImGuiCol.Button, new float4(0.6f, 0.15f, 0.12f, 1f));
            if (ImGui.Button(Lang.S("ABORT"), big))
            {
                L.Abort();
                ap.Disengage("pilot abort");
            }
            ImGui.PopStyleColor();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!engaged);
        if (ImGui.Button(Lang.S(g.HoverHold ? "HOVERING" : "HOVER"), big)) g.RequestHover(KsaBridge.Now);
        Gui.Tip("Stop at the hover height and hold until TOUCHDOWN (needs throttleable engines that can hover).");
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("TOUCHDOWN"), big)) g.RequestTouchdown(KsaBridge.Now);
        Gui.Tip("Leave hover / skip translation holds and descend now.");
        ImGui.SameLine();
        if (ImGui.Button(Lang.S("BURN NOW"), big)) g.RequestLandingBurnNow(KsaBridge.Now);
        Gui.Tip("Start the landing burn immediately.");
        if (ImGui.SmallButton(Lang.S("Skip boostback"))) g.SkipBoostback(KsaBridge.Now);
        ImGui.EndDisabled();

        // ---- Automation toggles -------------------------------------------------------------------
        ImGui.SeparatorText(Lang.S("Automation"));
        Gui.Toggle("AUTO BOOSTBACK", () => set.AutoBoostback, x => set.AutoBoostback = x);
        ImGui.SameLine(230);
        Gui.Toggle("AUTO ENTRY BURN", () => set.AutoEntryBurn, x => set.AutoEntryBurn = x);
        Gui.Toggle("AUTO LANDING BURN", () => set.AutoLandingBurn, x => set.AutoLandingBurn = x);
        ImGui.SameLine(230);
        Gui.Toggle("Coast corrections", () => set.CoastCorrections, x => set.CoastCorrections = x);
        Gui.Toggle("Hover before touchdown", () => set.HoverEnabled, x => set.HoverEnabled = x);
        ImGui.SameLine(230);
        Gui.Toggle("Divert if unreachable", () => set.AllowRetarget, x => set.AllowRetarget = x);
        Gui.Tip("If the landing burn cannot reach the target, land where the vehicle can stop instead of crashing.");

        // ---- Landing legs ---------------------------------------------------------------------------
        ImGui.SeparatorText(Lang.S("Landing legs"));
        Gui.Toggle("Auto-deploy legs", () => Config.Current.AutoDeployLegs, x => Config.Current.AutoDeployLegs = x);
        ImGui.SameLine(230);
        if (ImGui.SmallButton(Lang.S("Deploy now"))) Say($"Legs deployed: {LandingLegs.Deploy(v)}");
        Gui.Setting("Deploy below (m)", () => Config.Current.LegDeployHeight, x => Config.Current.LegDeployHeight = Math.Max(50, x), "%.0f", 100);
        bool reinf = Config.Current.ReinforceLegs;
        if (ImGui.Checkbox(Lang.S("Reinforced legs"), ref reinf))
        {
            Config.Current.ReinforceLegs = reinf;
            Mod.ApplyLegStrength();
            Gui.MarkDirty();
        }
        Gui.Tip("Stock legs get a crash tolerance derived from their (low) density and break on gentle touchdowns of heavy vehicles. This gives them a realistic strength.");
        if (Config.Current.ReinforceLegs)
        {
            ImGui.SameLine(230);
            double mpa = Config.Current.LegStrengthMPa;
            if (Gui.InputD("Strength (MPa)", ref mpa, "%.0f", 5))
            {
                Config.Current.LegStrengthMPa = Math.Clamp(mpa, 1, 500);
                Mod.ApplyLegStrength();
            }
        }
        Gui.Row("Legs on vehicle", LandingLegs.Count(v).ToString());
        DrawSuspension(v);

        // ---- Aerodynamics ---------------------------------------------------------------------------
        ImGui.SeparatorText(Lang.S("Aerodynamic steering"));
        bool bl = Config.Current.BodyLift;
        if (ImGui.Checkbox(Lang.S("Body lift (LAND glide)"), ref bl)) { Config.Current.BodyLift = bl; Gui.MarkDirty(); }
        Gui.Tip("KSA only models drag. During LAND (and on boosters with deployed grid fins) this adds slender-body lift, applied at the centre of mass, so tilting the vehicle steers its fall. It never acts on a normal ascent.");
        ImGui.SameLine(230);
        bool nf = Config.Current.AeroSteeringWithoutFins;
        if (ImGui.Checkbox(Lang.S("Glide without fins"), ref nf)) { Config.Current.AeroSteeringWithoutFins = nf; Gui.MarkDirty(); }
        Gui.Tip("During the unpowered descent, tilt the vehicle (using RCS / the flight computer) so its body lift walks the impact point onto the target.");

        // ---- Grid fin strength ----------------------------------------------------------------------------
        {
            bool kl = Config.Current.GridFinPanelLift;
            if (ImGui.Checkbox(Lang.S("Grid fins with control-surface lift"), ref kl)) { Config.Current.GridFinPanelLift = kl; Gui.MarkDirty(); }
            Gui.Tip("Control-surface formula (lift = Q x 0.036 x deflection coefficient x Cl): a large grid fin acts like ~13 m2 of wing. Off = physical lattice model (much weaker).");
            Gui.Setting("Grid fin authority x", () => Config.Current.GridFinAuthority, x => Config.Current.GridFinAuthority = Math.Clamp(x, 0.1, 10), "%.1f", 0.1);
        }

        // ---- Experimental the old part format aerodynamics ------------------------------------------------------------
        {
            var ac = Config.Current.Aero;
            bool en = ac.Enabled;
            if (ImGui.Checkbox(Lang.S("Drag-cube aerodynamics (EXPERIMENTAL)"), ref en)) { ac.Enabled = en; Gui.MarkDirty(); }
            Gui.Tip("Per-part drag cubes with occlusion, lift of fins/wings/inclined bodies, transonic drag rise, forces at each part (centre of pressure, fins stabilise). Replaces KSA's single drag force. Test feature.");
            if (ac.Enabled)
            {
                Gui.Setting("Aero drag x", () => ac.DragScale, x => ac.DragScale = Math.Clamp(x, 0.1, 5), "%.2f", 0.05);
                Gui.Setting("Aero lift x", () => ac.LiftScale, x => ac.LiftScale = Math.Clamp(x, 0, 5), "%.2f", 0.05);
                var ast = AeroCubes.Get(v);
                if (ast != null)
                    Gui.Row("Aero parts / occluded faces / drag / lift", $"{ast.Parts} / {ast.Occluded} / {ast.LastDrag / 1000:0.0} kN / {ast.LastLift / 1000:0.0} kN");
                if (!AeroCubes.Hooked) Gui.TextColored(in Gui.Red, "Physics hook not active in this KSA version.");
            }
        }

        var (cc, co, coOn) = KsaBridge.ClusterCores(v);
        if (cc > 0 && co > 0)
        {
            ImGui.SeparatorText(Lang.S("Engine cluster"));
            bool lc = Config.Current.LandOnCenterEngines;
            if (ImGui.Checkbox(Lang.S("Land on centre engine(s)"), ref lc)) { Config.Current.LandOnCenterEngines = lc; Gui.MarkDirty(); }
            Gui.Tip("Whole cluster for boostback and entry burn, centre engine(s) only for the landing burn (a full cluster cannot throttle down enough to hover an empty booster).");
            ImGui.SameLine(230);
            ImGui.Text(Lang.S($"{cc} centre / {co} outer, outer ring {(coOn ? "lit" : "off")}"));
            if (!engaged)
            {
                if (ImGui.Button(Lang.S(coOn ? "Shut down outer ring" : "Light outer ring"))) KsaBridge.SetOuterEngines(v, !coOn);
            }
        }

        // ---- Grid fins ------------------------------------------------------------------------------
        var gf = GridFins.Get(v);
        if (gf != null && gf.HasFins)
        {
            ImGui.SeparatorText(Lang.S("Grid fins"));
            bool dep = gf.Deployed;
            if (ImGui.Checkbox(Lang.S("Fins deployed"), ref dep)) { gf.Deployed = dep; gf.DeployOverride = dep; }
            ImGui.SameLine();
            if (gf.DeployOverride != null && ImGui.SmallButton(Lang.S("Auto"))) gf.DeployOverride = null;
            Gui.Tip("Deployed fins stabilise the booster engines-first and, during LAND, steer it with body lift. LAND deploys them automatically.");
            ImGui.SameLine(230);
            ImGui.Text(Lang.S($"{gf.Fins.Length} fins, physics {(GridFins.PhysicsHooked ? "on" : "OFF")}, animation {(GridFins.FinGimbalsHooked ? "on" : "OFF")}"));
            Gui.Setting("Max steering AoA (deg)", () => set.FinMaxTiltDeg, x => set.FinMaxTiltDeg = Math.Clamp(x, 0, 40), "%.1f", 1);
            Gui.Setting("Steering gain", () => set.FinSteeringGain, x => set.FinSteeringGain = Math.Clamp(x, 0.5, 6), "%.2f", 0.25);
            if (engaged)
            {
                Gui.Row("Fin steering authority", Gui.F(g.Diag.FinAuthority, "0.00") + " m/s²");
                Gui.Row("Commanded angle of attack", Gui.F(g.Diag.FinTiltDeg, "0.0") + "°" + (g.AeroSteeringActive ? " (steering)" : ""));
            }
            var defl = gf.Deflections;
            string ds = "";
            for (int i = 0; i < defl.Length; i++) ds += (i > 0 ? "  " : "") + Gui.F(defl[i] * MathUtil.Rad2Deg, "0");
            Gui.Row("Deflections (deg)", ds);
        }

        // ---- Target -------------------------------------------------------------------------------
        ImGui.SeparatorText(Lang.S("Landing target"));
        DrawTargetMode(L, LandingTargetMode.LaunchSite, "Launch site");
        ImGui.SameLine();
        DrawTargetMode(L, LandingTargetMode.PredictedImpact, "Predicted impact");
        ImGui.SameLine();
        DrawTargetMode(L, LandingTargetMode.BelowVehicle, "Below me");
        DrawTargetMode(L, LandingTargetMode.TargetVessel, "Target vessel");
        ImGui.SameLine();
        DrawTargetMode(L, LandingTargetMode.Coordinates, "Coordinates");
        ImGui.SameLine();
        if (SitePicker.Active)
        {
            if (ImGui.Button(Lang.S("Picking... (Esc)"))) SitePicker.Cancel();
        }
        else if (ImGui.Button(Lang.S("Pick on screen")))
        {
            SitePicker.Begin(L, v);
        }
        Gui.Tip("Then click the ground in the flight or map view: that point becomes the landing site (boostback, corrections and landing aim at it).");

        if (L.TargetMode == LandingTargetMode.Coordinates)
        {
            Gui.InputD("Latitude (deg)", ref L.TargetLat, "%.5f", 0.001);
            Gui.InputD("Longitude (deg)", ref L.TargetLon, "%.5f", 0.001);
            if (ImGui.SmallButton(Lang.S("Here")))
            {
                (L.TargetLat, L.TargetLon) = KsaBridge.LatLonOf(body, r);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("Launch site")) && LaunchSites.TryGet(v, out var ls) && ls != null)
            {
                L.TargetLat = ls.Lat;
                L.TargetLon = ls.Lon;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("Predicted impact")) && L.PreviewValid && L.Preview.Hit)
            {
                (L.TargetLat, L.TargetLon) = KsaBridge.LatLonOf(body, L.Preview.PositionEpoch);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton(Lang.S("Target")) && v.Target != null && v.Target.Parent == body)
            {
                (L.TargetLat, L.TargetLon) = KsaBridge.LatLonOf(body, KsaBridge.V(v.Target.GetPositionCci()));
            }
        }

        if (L.TargetMode == LandingTargetMode.LaunchSite)
        {
            if (LaunchSites.TryGet(v, out var site) && site != null)
                Gui.Row("Launch site", $"{Gui.F(site.Lat, "0.0000")}°, {Gui.F(site.Lon, "0.0000")}°");
            else
                Gui.TextColored(in Gui.Yellow, "No launch site recorded yet (it is recorded while the vehicle sits on the ground).");
        }

        if (engaged || L.TargetMode == LandingTargetMode.Coordinates)
        {
            Vec3 site = KsaBridge.SiteFromLatLon(body, L.TargetLat, L.TargetLon);
            var f = LocalFrame.At(r);
            Vec3 toSite = (site - r).RejectFrom(f.Up);
            Gui.Row("Target", $"{Gui.F(L.TargetLat, "0.00000")}°, {Gui.F(L.TargetLon, "0.00000")}°");
            Gui.Row("Distance / bearing", $"{Gui.Dist(Geo.SurfaceDistance(r, site, body.MeanRadius))} / {Gui.F(f.HeadingDeg(toSite), "0")}°");
            Gui.Row("Target elevation", Gui.Dist(site.Length - body.MeanRadius));
        }

        // ---- Live guidance -------------------------------------------------------------------------
        if (engaged)
        {
            DrawLandingStatus(g);
        }
        else
        {
            L.UpdatePreview();
            ImGui.SeparatorText(Lang.S("Ballistic impact prediction"));
            if (L.PreviewValid && L.Preview.Hit)
            {
                var (ilat, ilon) = KsaBridge.LatLonOf(body, L.Preview.PositionEpoch);
                Gui.Row("Impact point", $"{Gui.F(ilat, "0.0000")}°, {Gui.F(ilon, "0.0000")}°");
                Gui.Row("Time to impact", Gui.Time(L.Preview.Time));
                Gui.Row("Impact speed", Gui.F(L.Preview.SurfaceVelocity.Length, "0") + " m/s");
                Gui.Row("Max dynamic pressure", Gui.F(L.Preview.MaxDynamicPressure / 1000, "0.0") + " kPa");
                if (L.TargetMode == LandingTargetMode.Coordinates || L.TargetMode == LandingTargetMode.LaunchSite)
                {
                    double tl = L.TargetLat, tn = L.TargetLon;
                    if (L.TargetMode == LandingTargetMode.LaunchSite && LaunchSites.TryGet(v, out var s2) && s2 != null) { tl = s2.Lat; tn = s2.Lon; }
                    Vec3 site = KsaBridge.SiteFromLatLon(body, tl, tn);
                    Gui.Row("Miss vs target", Gui.Dist(ImpactTargeting.HorizontalMiss(L.Preview.PositionEpoch, site).Length));
                }
            }
            else
            {
                Gui.TextColored(in Gui.Muted, "No ground impact on the current trajectory.");
            }
        }

        // ---- Booster recovery -----------------------------------------------------------------------
        ImGui.SeparatorText(Lang.S("Falcon-style booster recovery"));
        bool rec = L.RecoverBoosterOnSeparation || (Program.ControlledVehicle is Vehicle cvr && L.RecoverArmed(cvr));
        if (ImGui.Checkbox(Lang.S("Arm: auto-land the stage that separates next"), ref rec))
        {
            L.SetRecover(rec);
            if (rec && !LaunchSites.TryGet(v, out _) && KsaBridge.OnGround(v)) LaunchSites.Record(v);
        }
        Gui.Tip("Stage (or let ASCENT stage): the separated booster gets its own LAND autopilot with this target. You keep flying the upper stage; switch to the booster with 'Control' below to watch it.");
        if (L.RecoverBoosterOnSeparation)
        {
            double d = L.SeparationDelay;
            if (Gui.InputD("Delay after separation (s)", ref d, "%.1f", 0.5)) L.SeparationDelay = Math.Clamp(d, 0, 30);
        }
        DrawOtherAutopilots(v);

        // ---- Parameters ----------------------------------------------------------------------------
        if (ImGui.CollapsingHeader(Lang.Id("Touchdown & terminal parameters"), ImGuiTreeNodeFlags.DefaultOpen))
        {
            Gui.Setting("Touchdown speed (m/s)", () => set.TouchdownSpeed, x => set.TouchdownSpeed = Math.Clamp(x, 0.2, 10), "%.2f", 0.1);
            Gui.Setting("Cushion TWR after contact", () => set.TouchdownCushionTwr, x => set.TouchdownCushionTwr = Math.Clamp(x, 0, 0.9), "%.2f", 0.05);
            Gui.Tip("At contact the engines keep this thrust/weight and release it gradually, so the legs take the load progressively. 0 = cut at contact.");
            Gui.Setting("Cushion time (s)", () => set.TouchdownCushionTime, x => set.TouchdownCushionTime = Math.Clamp(x, 0, 5), "%.1f", 0.1);
            Gui.Setting("Touchdown lateral speed (m/s)", () => set.MaxLateralSpeed, x => set.MaxLateralSpeed = Math.Clamp(x, 0.5, 50), "%.1f", 0.5);
            Gui.Setting("Approach lateral speed (m/s)", () => set.ApproachLateralSpeed, x => set.ApproachLateralSpeed = Math.Clamp(x, 1, 60), "%.1f", 0.5);
            Gui.Setting("Hover height (m)", () => set.HoverHeight, x => set.HoverHeight = Math.Clamp(x, 2, 500), "%.1f", 1);
            Gui.Setting("Burn margin (0-0.6)", () => set.BurnMargin, x => set.BurnMargin = Math.Clamp(x, 0, 0.6), "%.2f", 0.05);
            Gui.Tip("Thrust kept in reserve when timing the landing burn. 0.2 = ignite when 80 % would be needed.");
            Gui.Setting("Max braking (g)", () => set.MaxBrakingG, x => set.MaxBrakingG = Math.Clamp(x, 1.2, 15), "%.1f", 0.5);
            Gui.Tip("Planned landing-burn thrust acceleration. Lower = earlier, longer, gentler burn (more fuel).");
            Gui.Setting("Max tilt (deg)", () => set.MaxTiltDeg, x => set.MaxTiltDeg = Math.Clamp(x, 1, 60), "%.1f", 1);
            Gui.Setting("Min throttle", () => set.MinThrottle, x => set.MinThrottle = Math.Clamp(x, 0, 1), "%.2f", 0.05);
            Gui.Setting("Max throttle", () => set.MaxThrottle, x => set.MaxThrottle = Math.Clamp(x, 0.1, 1), "%.2f", 0.05);
            Gui.Setting("Terminal gate height (m)", () => set.GateHeight, x => set.GateHeight = Math.Clamp(x, 5, 1000), "%.0f", 5);
            Gui.Setting("Gate speed (m/s)", () => set.GateSpeed, x => set.GateSpeed = Math.Clamp(x, 1, 50), "%.1f", 0.5);
            Gui.Setting("Extra leg offset (m)", () => set.ExtraBottomOffset, x => set.ExtraBottomOffset = Math.Clamp(x, -50, 50), "%.2f", 0.1);
            Gui.Tip("Added to the measured distance from the centre of mass to the bottom of the vehicle.");
        }
        if (ImGui.CollapsingHeader(Lang.Id("Boostback / entry parameters")))
        {
            Gui.Setting("Boostback if miss > (m)", () => set.BoostbackThreshold, x => set.BoostbackThreshold = Math.Max(50, x), "%.0f", 100);
            Gui.Setting("Boostback tolerance (m)", () => set.BoostbackTolerance, x => set.BoostbackTolerance = Math.Max(5, x), "%.0f", 10);
            Gui.Setting("Aim bias along track (m)", () => set.BoostbackAimBias, x => set.BoostbackAimBias = x, "%.0f", 50);
            Gui.Tip("Negative aims short of the pad; the landing burn then walks the vehicle onto it.");
            Gui.Setting("Min landing reserve (m/s)", () => set.MinLandingReserveDv, x => set.MinLandingReserveDv = Math.Max(0, x), "%.0f", 10);
            Gui.Setting("Correction if miss > (m)", () => set.CorrectionThreshold, x => set.CorrectionThreshold = Math.Max(20, x), "%.0f", 10);
            Gui.Setting("Entry burn below (km)", () => set.EntryBurnAltitude / 1000, x => set.EntryBurnAltitude = x * 1000, "%.1f", 1);
            Gui.Setting("Entry burn if faster than (m/s)", () => set.EntryBurnSpeedLimit, x => set.EntryBurnSpeedLimit = x, "%.0f", 10);
            Gui.Setting("Entry burn target speed (m/s)", () => set.EntryBurnTargetSpeed, x => set.EntryBurnTargetSpeed = x, "%.0f", 10);
        }
        if (ImGui.CollapsingHeader(Lang.Id("Advanced")))
        {
            Gui.Setting("Ignition lead time (s)", () => set.IgnitionLeadTime, x => set.IgnitionLeadTime = Math.Clamp(x, 0, 5), "%.2f", 0.1);
            Gui.Setting("Burn max tilt (deg)", () => set.BurnMaxTiltDeg, x => set.BurnMaxTiltDeg = Math.Clamp(x, 5, 90), "%.0f", 5);
            Gui.Setting("Position tolerance (m)", () => set.PositionTolerance, x => set.PositionTolerance = Math.Max(0.2, x), "%.1f", 0.5);
            Gui.Setting("Hover max time (s)", () => set.HoverMaxTime, x => set.HoverMaxTime = Math.Max(1, x), "%.0f", 1);
            Gui.Setting("Default CdA/m (m2/kg)", () => set.DefaultBallisticCoefficient * 1e4, x => set.DefaultBallisticCoefficient = Math.Max(1e-6, x * 1e-4), "%.3f", 0.1);
            Gui.Tip("x 1e-4. Replaced in flight by the value measured from the deceleration.");
            Gui.Setting("Deorbit periapsis, airless (km)", () => set.DeorbitPeriapsisAirless / 1000, x => set.DeorbitPeriapsisAirless = Math.Max(1000, x * 1000), "%.1f", 1);
            if (ImGui.Button(Lang.S("Reset landing settings")))
            {
                var fresh = new LandingSettings();
                Config.Current.Landing = fresh;
                g.Settings = fresh;
                Gui.MarkDirty();
            }
        }

        // ---- Event log -------------------------------------------------------------------------------
        if (ImGui.CollapsingHeader(Lang.Id("Guidance log")))
        {
            var recent = g.Events.Recent;
            for (int i = recent.Count - 1; i >= 0 && i >= recent.Count - 25; i--) Gui.TextWrapped(recent[i]);
            Gui.TextColored(in Gui.Muted, "Full log + CSV telemetry: " + Log.Folder);
        }
    }

    /// <summary>the old part format-style suspension of converted legs: tuning + live compression of every foot.</summary>
    private static void DrawSuspension(Vehicle v)
    {
        var cfg = Config.Current.Suspension;
        var st = LegSuspension.Get(v);
        int feet = st?.Feet.Length ?? 0;
        if (!ImGui.CollapsingHeader(Lang.Id("Leg suspension (sprung legs)"), feet > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None)) return;
        Gui.Toggle("Suspension enabled", () => cfg.Enabled, x => cfg.Enabled = x);
        Gui.Tip("Sprung legs stand on a spring + damper (like a wheel suspension) instead of rigid colliders. Off = the rigid bump stops carry the vehicle.");
        Gui.Setting("Spring strength", () => cfg.SpringScale, x => cfg.SpringScale = Math.Clamp(x, 0.05, 5), "%.2f", 0.05);
        Gui.Tip("Spring strength (1 = default). Spring = strength x spring ratio x vessel mass x compression.");
        Gui.Setting("Damper strength", () => cfg.DamperScale, x => cfg.DamperScale = Math.Clamp(x, 0.05, 5), "%.2f", 0.05);
        Gui.Tip("Damper strength (1 = default).");
        Gui.Setting("Stroke x", () => cfg.TravelScale, x => cfg.TravelScale = Math.Clamp(x, 0.2, 3), "%.2f", 0.05);
        Gui.Tip("Multiplies each leg's suspension travel.");
        Gui.Setting("Foot friction", () => cfg.Friction, x => cfg.Friction = Math.Clamp(x, 0, 3), "%.2f", 0.05);
        if (!LegSuspension.Hooked) Gui.TextColored(in Gui.Red, "Physics hook not active in this KSA version: legs are rigid.");
        if (st == null || feet == 0)
        {
            Gui.TextColored(in Gui.Muted, "No suspension legs on this vehicle (only sprung legs have one).");
            return;
        }
        int i = 0;
        foreach (var f in st.Feet)
        {
            i++;
            string name = f.Leg.DisplayName ?? f.Leg.Template.Id;
            string state = !f.Active ? "retracted" : f.Compression > 0 ? $"{f.Compression:0.00} / {f.Def.Travel * cfg.TravelScale * f.Scale:0.00} m, {f.Load / 1000:0} kN" : "extended";
            Gui.Row($"{i}. {name}", state, f.Active && f.Compression > 0 ? Gui.Green : Gui.Muted);
        }
    }

    private static void DrawTargetMode(LandingModule L, LandingTargetMode mode, string label)
    {
        if (ImGui.RadioButton(Lang.S(label), L.TargetMode == mode)) L.TargetMode = mode;
    }

    private static void DrawLandingStatus(LandingGuidance g)
    {
        var d = g.Diag;
        ImGui.SeparatorText(Lang.S("Guidance"));
        var color = g.Phase switch
        {
            LandingPhase.Landed => Gui.Green,
            LandingPhase.Aborted => Gui.Red,
            LandingPhase.LandingBurn or LandingPhase.Terminal or LandingPhase.Hover => Gui.Yellow,
            _ => Gui.Cyan,
        };
        Gui.Row("PHASE", g.Phase.ToString().ToUpperInvariant() + (g.Diverted ? "  (DIVERTED)" : ""), color);
        Gui.TextWrapped(d.Status ?? "");
        Gui.Row("Predicted miss", d.HasImpact ? $"{Gui.Dist(d.Miss)} (along {Gui.Dist(d.MissAlongTrack)}, cross {Gui.Dist(d.MissCrossTrack)})" : "-");
        Gui.Row("Time to impact (ballistic)", d.HasImpact ? Gui.Time(d.ImpactTime) : "-");
        Gui.Row("Height above pad / ground", $"{Gui.Dist(d.HeightBottom)} / {Gui.Dist(d.HeightAboveGround)}");
        Gui.Row("Vertical / lateral speed", $"{Gui.F(d.VerticalSpeed)} / {Gui.F(d.LateralSpeed)} m/s");
        Gui.Row("Distance to target", Gui.Dist(d.LateralDistance));
        Gui.Row("Airspeed / q", $"{Gui.F(d.AirSpeed, "0")} m/s / {Gui.F(d.DynamicPressure / 1000, "0.0")} kPa");
        Gui.Row("Braking burn stops at", Gui.Dist(d.PredictedStopHeight));
        Gui.Row("Accel required / available", $"{Gui.F(d.RequiredAccel)} / {Gui.F(d.AvailableAccel)} m/s²");
        Gui.Row("Time to go", Gui.Time(d.TimeToGo));
        Gui.Row("Throttle / tilt", $"{Gui.F(d.CommandThrottle * 100, "0")} % / {Gui.F(d.CommandTiltDeg)}°");
        Gui.Row("Delta-v left / reserve", $"{Gui.F(d.DeltaVLeft, "0")} / {Gui.F(d.DeltaVReserve, "0")} m/s",
            d.DeltaVLeft < d.DeltaVReserve ? Gui.Red : Gui.Green);
        Gui.Row("Boostback dv to go", Gui.F(d.BoostbackDv, "0") + " m/s");
        Gui.Row("CdA/m", Gui.F(d.Ballistic * 1e4, "0.000") + " e-4 m²/kg " + (d.DragMeasured ? "(measured)" : "(estimated from shape)"));
        Gui.Row("Engine cut-off tail", Gui.F(d.TailTau, "0.00") + " s");
        Gui.Row("Can hover", d.HoverCapable ? "yes" : "no (hoverslam)");
    }
}
