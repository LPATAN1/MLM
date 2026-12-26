using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Buttons in the HLS pressed with the mouse (user 10-30: "un botón físico con un click del ratón"): the airlock's two
/// cycle panels (tools/hls/airlock.py, positions in HlsAirlockGeo: hatch / cycle out / cycle in, one panel in the cabin,
/// one in the chamber) and the four suit stations (helmet on / off). A kitten within reach of one (REACH m) sees a ring
/// on it; under the mouse it lights and says what it does; a left click presses it. (The airlock's state is on the
/// panels' own status screens: HlsScreens.DrawAirlockPanel.)
/// </summary>
internal static class HlsInteract
{
    private const double Reach = 1.6;                    // m from the kitten's body centre to a button it can press
    private const double NoseX0 = -37.9233;
    private const double D0 = 34.98;                     // the airlock deck (tools/hls/iva_decks.py)


    private static readonly ImColor8 Ring = new(140, 220, 255, 200);
    private static readonly ImColor8 Lit = new(255, 230, 120, 255);
    private static readonly ImColor8 Text = new(255, 255, 255, 240);
    private static readonly ImColor8 Back = new(10, 14, 20, 190);
    private static readonly ImColor8 Warn = new(255, 160, 90, 255);

    private record struct Target(string Id, double H, double Y, double Z);

    private static readonly List<Target> Targets = new();

    private static IEnumerable<Target> All()
    {
        Targets.Clear();
        foreach (var b in HlsAirlockGeo.Buttons) Targets.Add(new Target(b.Id, b.H, b.Y, b.Z));
        // the elevator's control panels (11-01): the airlock wall's, and the cage's wherever the cage is now
        for (int i = 0; i < HlsElevatorPanelGeo.Ids.Length; i++)
        {
            var b = HlsElevatorPanelGeo.WallButtons[i];
            Targets.Add(new Target("elvw_" + HlsElevatorPanelGeo.Ids[i], b.H, b.Y, b.Z));
        }
        if (_host != null)
            for (int i = 0; i < HlsElevatorPanelGeo.Ids.Length; i++)
            {
                var b = HlsElevatorPanelGeo.CageButtons[i];
                if (HlsElevator.CageToNose(_host, new double3(b.X, b.Y, b.Z)) is double3 n)
                    Targets.Add(new Target("elvc_" + HlsElevatorPanelGeo.Ids[i], n.X, n.Y, n.Z));
            }
        // the life-support station on the CO2 scrubber cabinet (12-13): its four buttons under the lamps
        for (int i = 0; i < HlsLifePanelGeo.Ids.Length; i++)
        {
            var b = HlsLifePanelGeo.Buttons[i];
            Targets.Add(new Target("life_" + HlsLifePanelGeo.Ids[i], b.H, b.Y, b.Z));
        }
        for (int i = 0; i < HlsAirlockGeo.Suits.Length; i++)            // the suit stations, in the chamber since 10-31
        {
            var su = HlsAirlockGeo.Suits[i];
            Targets.Add(new Target($"suit{i}", su.H, su.Y, su.Z));
        }
        return Targets;
    }

    private static Vehicle? _host;

    /// <summary>The last elevator panel press's answer and when (HlsScreens shows it on the panels).</summary>
    public static string ElvMsg = "";
    public static double ElvMsgAt;

    private static string ElvLabel(string b) => b switch
    {
        "deploy" => "Elevator: deploy (cycle out and outside)",
        "lower" => "Elevator: down to the ground",
        "raise" => "Elevator: up to the airlock",
        "stop" => "Elevator: stop",
        "stow" => "Elevator: stow in the airlock",
        _ => b,
    };

    private static string Label(Vehicle host, KittenEva k, string id)
    {
        if (id.StartsWith("elv", StringComparison.Ordinal))
        {
            string b = id.Substring(5);
            return ElvLabel(b) + (HlsElevator.PanelEnabled(host, b) ? "" : "  (ahora no)");
        }
        if (id.StartsWith("life_", StringComparison.Ordinal)) return LifeStatus.ButtonLabel(host, id.Substring(5));
        if (id.StartsWith("suit", StringComparison.Ordinal)) return HlsHelmet.HasHelmet(k) ? "Suit: take the helmet off" : "Suit: put the helmet on";
        if (id.EndsWith("_hatch", StringComparison.Ordinal)) return HlsAirlock.HatchOpeningCached(host) > 0.5 ? "Close the hatch" : "Open the hatch";
        if (id.EndsWith("_out", StringComparison.Ordinal)) return "Cycle out: depressurise and open the outer door";
        if (id.EndsWith("_in", StringComparison.Ordinal)) return "Cycle in: close the outer door and pressurise";
        return id;
    }

    private static void Press(Vehicle host, KittenEva k, string id)
    {
        Log.Info($"HLS button '{id}' pressed by '{k.Id}'");
        if (id.StartsWith("elv", StringComparison.Ordinal))
        {
            string why = HlsElevator.PanelPress(host, id.Substring(5));
            ElvMsg = why;
            ElvMsgAt = KsaBridge.Now;
            if (why != "") Log.Info($"HLS elevator panel '{id}': {why}");
            return;
        }
        if (id.StartsWith("life_", StringComparison.Ordinal)) { LifeStatus.Press(host, id.Substring(5)); return; }
        if (id.StartsWith("suit", StringComparison.Ordinal)) { HlsHelmet.Toggle(k); return; }
        if (id.EndsWith("_hatch", StringComparison.Ordinal)) HlsAirlock.ToggleHatch(host);
        else if (id.EndsWith("_out", StringComparison.Ordinal)) HlsAirlock.CycleOut(host, deployAfter: true);
        else if (id.EndsWith("_in", StringComparison.Ordinal)) HlsAirlock.CycleIn(host);
    }

    /// <summary>Once a frame (Mod.Frame).</summary>
    public static void Update()
    {
        try
        {
            if (Program.ControlledVehicle is not KittenEva k || UI.Gui.Hidden) return;   // F2: no rings or prompts
            if (HlsElevator.NearbyHls(k, 60) is not Vehicle host || !HlsAirlock.Has(host)) return;
            if (HlsDecks.NoseLocal(host, k) is not var (kh, ky, kz)) return;
            _host = host;
            if (HlsElevator.NosePart(host) is not Part np) return;
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            float2 origin = vp.Position;
            float2 mouse = HlsCrew.Pointer();
            bool mouseFree = !ImGui.GetIO().WantCaptureMouse;
            IParentBody body = host.Orbit.Parent;
            if (body is not IPosition bodyPos) return;
            double3 centerEgo = cam.EclToEgo(bodyPos.GetPositionEcl());
            doubleQuat cci2cce = body.GetCci2Cce();
            double3 hostCci = host.Orbit.StateVectors.PositionCci;
            doubleQuat asmb2cci = host.GetAsmb2Cci();
            Target? hot = null;
            float2 hotAt = default;
            float best = 26 * 26;
            foreach (var t in All())
            {
                double dh = t.H - kh, dy = t.Y - ky, dz = t.Z - kz;
                if (dh * dh + dy * dy + dz * dz > Reach * Reach) continue;
                double3 asmb = np.PositionVehicleAsmb + new double3(t.H + NoseX0, t.Y, t.Z).Transform(np.Asmb2VehicleAsmb);
                double3 cci = hostCci + (asmb - host.CenterOfMassAsmb).Transform(asmb2cci);
                double3 ego = centerEgo + cci.Transform(cci2cce);
                if (!cam.IsPointWithinFov(ego)) continue;
                float2 s = origin + cam.EgoToScreen(ego);
                if (float.IsNaN(s.X) || float.IsNaN(s.Y)) continue;
                dl.AddCircle(s, 9, Ring, 20, 2);
                float2 dm = s - mouse;
                float d2 = dm.X * dm.X + dm.Y * dm.Y;
                if (d2 < best) { best = d2; hot = t; hotAt = s; }
            }
            if (hot is Target h)
            {
                dl.AddCircle(hotAt, 13, Lit, 24, 3);
                string label = Label(host, k, h.Id) + "  [click]";
                float2 at = hotAt + new float2(18, -9);
                dl.AddRectFilled(at - new float2(5, 3), at + new float2(7.2f * label.Length + 5, 19), Back);
                dl.AddText(at, Lit, label);
                if (mouseFree && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Press(host, k, h.Id);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS interact: {ex.Message}");
        }
    }
}
