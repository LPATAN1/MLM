using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

/// <summary>The Trajectories window (KittenJeb menu -> Trajectories): display options, descent profile, impact and target info.</summary>
internal static class TrajectoriesWindow
{
    private static readonly string[] ProfileNames =
        { "Auto (LAND drag / engines first)", "Retrograde (engines first)", "Prograde (nose first)", "Current attitude", "No drag (vacuum)" };

    public static void Draw()
    {
        var cfg = Config.Current.Trajectories;
        if (!cfg.WindowVisible) return;
        ImGui.SetNextWindowSize(new float2(380, 470), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("Trajectories", ref open) & WinSize.Keep("traj"))
        {
            Lang.Begin();
            try
            {
                Body(cfg);
            }
            catch (Exception ex)
            {
                Gui.TextColored(in Gui.Red, "UI error: " + ex.Message);
            }
            finally { Lang.End(); }
        }
        ImGui.End();
        if (!open)
        {
            cfg.WindowVisible = false;
            Config.Save();
        }
    }

    private static void Body(TrajectoriesSettings cfg)
    {
        Gui.Toggle("Trajectories on", () => cfg.Enabled, x => cfg.Enabled = x);
        Gui.Toggle("Show trajectory", () => cfg.ShowPath, x => cfg.ShowPath = x);
        ImGui.SameLine(200);
        Gui.Toggle("Impact marker", () => cfg.ShowImpact, x => cfg.ShowImpact = x);
        Gui.Toggle("Target marker", () => cfg.ShowTarget, x => cfg.ShowTarget = x);
        ImGui.SameLine(200);
        Gui.Toggle("Fixed to the ground", () => cfg.BodyFixed, x => cfg.BodyFixed = x);
        Gui.Tip("On: the path over the rotating ground (where you will land). Off: the path in space (inertial), as the orbit line.");

        int prof = (int)cfg.Profile;
        ImGui.SetNextItemWidth(250);
        if (ImGui.BeginCombo(Lang.S("Descent profile"), Lang.S(ProfileNames[Math.Clamp(prof, 0, ProfileNames.Length - 1)])))
        {
            for (int i = 0; i < ProfileNames.Length; i++)
            {
                if (ImGui.Selectable(Lang.S(ProfileNames[i]), i == prof))
                {
                    cfg.Profile = (Trajectories.Profile)i;
                    Gui.MarkDirty();
                }
            }
            ImGui.EndCombo();
        }
        Gui.Tip("Attitude you will fall in: it sets the drag. Auto uses the drag LAND measures in flight while it flies, otherwise engines first.");
        Gui.Setting("Updates per second", () => cfg.UpdateHz, x => cfg.UpdateHz = Math.Clamp(x, 0.2, 20), "%.1f", 0.5);
        Gui.Setting("Line width", () => cfg.LineWidth, x => cfg.LineWidth = Math.Clamp(x, 1, 6), "%.1f", 0.5);

        ImGui.SeparatorText(Lang.S("Impact"));
        var r = Trajectories.Last;
        Vehicle? v = Program.ControlledVehicle;
        if (!cfg.Enabled)
        {
            Gui.TextColored(Gui.Muted, "Trajectories are off.");
        }
        else if (v == null || r == null || r.Vehicle != v)
        {
            Gui.TextColored(Gui.Muted, "No vehicle.");
        }
        else if (!r.Valid)
        {
            Gui.TextColored(Gui.Muted, "On the ground.");
        }
        else if (!r.Impact.Hit)
        {
            Gui.TextColored(Gui.Muted, r.Impact.Incomplete ? "Impact beyond the prediction horizon." : "No impact: stable orbit or escape.");
        }
        else
        {
            double tLeft = r.Impact.Time - (KsaBridge.Now - r.ComputedAt);
            Gui.Row("Position", $"{r.ImpactLat:0.0000}°, {r.ImpactLon:0.0000}°");
            Gui.Row("Time to impact", Gui.Time(Math.Max(tLeft, 0)));
            Gui.Row("Impact speed", $"{r.Impact.SurfaceVelocity.Length:0.0} m/s");
            Gui.Row("Max dynamic pressure", $"{r.Impact.MaxDynamicPressure / 1000:0.0} kPa");
            Gui.Row("Max drag deceleration", $"{r.Impact.MaxDragAcceleration / 9.80665:0.00} g");
        }
        if (r != null && r.Vehicle == v && r.Valid)
            Gui.TextColored(Gui.Muted, $"drag: {r.ProfileUsed}, CdA/m {r.Ballistic * 1000:0.000} m²/t");

        ImGui.SeparatorText(Lang.S("Target"));
        double lat = cfg.TargetLat, lon = cfg.TargetLon;
        if (Gui.InputD("Latitude##tjlat", ref lat, "%.5f")) { cfg.TargetLat = Math.Clamp(lat, -90, 90); cfg.HasTarget = true; }
        if (Gui.InputD("Longitude##tjlon", ref lon, "%.5f")) { cfg.TargetLon = lon; cfg.HasTarget = true; }
        if (r != null && r.Valid && r.Impact.Hit && ImGui.Button(Lang.S("Target = impact")))
        {
            cfg.TargetLat = r.ImpactLat;
            cfg.TargetLon = r.ImpactLon;
            cfg.HasTarget = true;
            Gui.MarkDirty();
        }
        if (v != null && !v.IsDisposed)
        {
            var ap = Autopilots.For(v);
            ImGui.SameLine();
            if (ImGui.Button(Lang.S("From LAND")))
            {
                var s = ap.Landing.SiteNow();
                var (la, lo) = KsaBridge.LatLonOf(v.Orbit.Parent, s);
                cfg.TargetLat = la;
                cfg.TargetLon = lo;
                cfg.HasTarget = true;
                Gui.MarkDirty();
            }
            if (ImGui.IsItemHovered()) Gui.SetTooltip("Copy the LANDING tab's current target (launch site, coordinates ...).");
            ImGui.SameLine();
            if (cfg.HasTarget && ImGui.Button(Lang.S("Send to LAND")))
            {
                ap.Landing.TargetMode = LandingTargetMode.Coordinates;
                ap.Landing.TargetLat = cfg.TargetLat;
                ap.Landing.TargetLon = cfg.TargetLon;
            }
        }
        ImGui.SameLine();
        if (cfg.HasTarget && ImGui.Button(Lang.S("Clear"))) { cfg.HasTarget = false; Gui.MarkDirty(); }
        if (cfg.HasTarget && r != null && r.Valid && r.Impact.Hit && r.Vehicle == v)
        {
            Vec3 t = Trajectories.TargetCcf(r.Body);
            var (brg, dist) = Trajectories.BearingDistance(t, r.ImpactCcf, r.Radius);
            Gui.Row("Impact vs target", $"{Gui.Dist(dist)} towards {brg:0}° ({Compass(brg)})");
        }
        else if (!cfg.HasTarget)
        {
            Gui.TextColored(Gui.Muted, "No target set.");
        }
    }

    private static string Compass(double deg)
    {
        string[] n = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        return n[(int)Math.Round(((deg % 360) + 360) % 360 / 45) % 8];
    }
}
