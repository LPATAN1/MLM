using System;
using Brutal.ImGuiApi;
using KittenJeb.Game;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

/// <summary>
/// "Pick on screen": the next left click on the planet (outside any window) becomes the LAND target.
/// Runs every GUI frame so the click is caught whichever tab is open. Esc / right click cancels.
/// </summary>
internal static class SitePicker
{
    private static LandingModule? _target;
    private static Vehicle? _vehicle;

    public static bool Active => _target != null;

    public static void Begin(LandingModule landing, Vehicle vehicle)
    {
        _target = landing;
        _vehicle = vehicle;
    }

    public static void Cancel() => _target = null;

    public static void Update()
    {
        var landing = _target;
        Vehicle? v = _vehicle;
        if (landing == null || v == null) return;
        try
        {
            IParentBody body = v.Orbit.Parent;
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, repeat: false) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                Cancel();
                return;
            }
            bool overUi = ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) || ImGui.IsAnyItemHovered();
            if (overUi) return;
            if (KsaBridge.PickSurface(body, out double lat, out double lon))
            {
                Gui.SetTooltip($"Landing site: {lat:0.00000}°, {lon:0.00000}°  (click to set, Esc to cancel)");
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    landing.TargetMode = LandingTargetMode.Coordinates;
                    landing.TargetLat = lat;
                    landing.TargetLon = lon;
                    Log.Info($"'{v.Id}': landing site picked at {lat:0.00000}, {lon:0.00000}");
                    Cancel();
                }
            }
            else
            {
                Gui.SetTooltip("Point at the ground to choose the landing site (Esc to cancel)");
            }
        }
        catch (Exception ex)
        {
            Log.Error("site picker failed", ex);
            Cancel();
        }
    }
}
