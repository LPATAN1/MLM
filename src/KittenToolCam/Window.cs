using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>The KittenToolCam window (an ordinary KSA ImGui window) and its entry in KSA's menu bar.</summary>
internal static class Window
{
    private static readonly string[] ModeNames = { "Stationary (fly-by)", "Chase", "Path" };
    private static readonly string[] PlacementNames = { "Auto fly-by", "Auto landing", "Manual offset", "Where the view is now" };
    private static readonly string[] FrameNames = { "Ground (turns with the planet)", "Space (orbital)", "Keeps the initial velocity" };
    private static readonly string[] PathFrameNames = { "Vehicle (turns with it)", "Around the vehicle (east/north/up)" };
    private static readonly ImInputString PathName = new(48, ""u8);
    private static int _renaming = -1;
    private static float _newKeyGap = 3;
    private static bool _slow;

    private static Settings S => Settings.Current;

    public static void DrawMenu()
    {
        if (Program.IsEditorOpen) return;
        if (!ImGui.BeginMenu("KittenToolCam")) return;
        try
        {
            bool v = S.WindowVisible;
            if (ImGui.MenuItem("Window", "", ref v)) { S.WindowVisible = v; Settings.Save(); }
            if (!Director.Active)
            {
                for (int i = 0; i < ModeNames.Length; i++)
                    if (ImGui.MenuItem($"Start: {ModeNames[i]}")) Director.Start((ToolMode)i);
            }
            else if (ImGui.MenuItem("Back to the normal view")) Director.Stop();
            bool noHud = S.KeepWindowsOnF2;
            if (ImGui.MenuItem("Keep KittenToolCam visible when the HUD is hidden (F2)", "", ref noHud)) { S.KeepWindowsOnF2 = noHud; Settings.Save(); }
        }
        finally
        {
            ImGui.EndMenu();
        }
    }

    public static void Draw()
    {
        if (!S.WindowVisible) return;
        ImGui.SetNextWindowSize(new float2(430, 640), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("KittenToolCam", ref open) & WinSize.Keep("ktc"))
        {
            try { Content(); }
            catch (Exception ex) { ImGui.Text("error: " + ex.Message); Log.Debug("UI: " + ex); }
        }
        ImGui.End();
        if (!open) { S.WindowVisible = false; Settings.Save(); }
    }

    private static void Content()
    {
        bool changed = false;
        // ---- start / stop
        int mode = (int)S.Mode;
        ImGui.SetNextItemWidth(200);
        if (Combo("Camera", ref mode, ModeNames)) { S.Mode = (ToolMode)mode; changed = true; }
        ImGui.SameLine();
        if (!Director.Active) { if (ImGui.Button("START")) Director.Start(S.Mode); }
        else
        {
            if (ImGui.Button("RESTART")) Director.Start(S.Mode);
            ImGui.SameLine();
            if (ImGui.Button("STOP")) Director.Stop();
        }
        ImGui.Text(Director.Active ? $"On: {Director.Mode} - {Director.Status}" : (Director.Status.Length > 0 ? Director.Status : "Off (normal view)"));
        ImGui.Text("Keypad 8/5 4/6 7/1 move, 9/3 zoom, Enter = fast; right drag looks, middle click re-centres, wheel zooms");
        ImGui.Separator();

        // ---- per mode
        if (ImGui.TreeNode("Stationary (fly-by)"))
        {
            int pl = (int)S.Placement;
            if (Combo("Placement", ref pl, PlacementNames)) { S.Placement = (StationaryPlacement)pl; changed = true; }
            int fr = (int)S.StationaryFrame;
            if (Combo("Fixed to", ref fr, FrameNames)) { S.StationaryFrame = (StationaryFrame)fr; changed = true; }
            switch (S.Placement)
            {
                case StationaryPlacement.AutoFlyby:
                    changed |= Slider("Lead time (s)", () => S.FlybyLeadSeconds, x => S.FlybyLeadSeconds = x, 0.5f, 30);
                    changed |= Slider("Min distance (m)", () => S.FlybyMinDistance, x => S.FlybyMinDistance = x, 5, 2000);
                    changed |= Slider("Max distance (m)", () => S.FlybyMaxDistance, x => S.FlybyMaxDistance = x, 50, 50000);
                    changed |= Slider("Side offset (share)", () => S.FlybySide, x => S.FlybySide = x, 0, 1);
                    changed |= Slider("Up offset (share)", () => S.FlybyUp, x => S.FlybyUp = x, -0.5f, 1);
                    break;
                case StationaryPlacement.Manual:
                    changed |= Slider("Forward (m)", () => S.ManualForward, x => S.ManualForward = x, -5000, 5000);
                    changed |= Slider("Right (m)", () => S.ManualRight, x => S.ManualRight = x, -5000, 5000);
                    changed |= Slider("Up (m)", () => S.ManualUp, x => S.ManualUp = x, -1000, 5000);
                    break;
                case StationaryPlacement.AutoLanding:
                    changed |= Slider("Distance from the landing point (m)", () => S.LandingSide, x => S.LandingSide = x, 10, 5000);
                    changed |= Slider("Height above the ground (m)", () => S.LandingHeight, x => S.LandingHeight = x, 1, 500);
                    break;
            }
            changed |= Check("Auto zoom", () => S.AutoZoomStationary, x => S.AutoZoomStationary = x);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Chase"))
        {
            changed |= Slider("Distance (m)", () => S.ChaseDistance, x => S.ChaseDistance = x, 2, 2000);
            changed |= Slider("Up (m)", () => S.ChaseUp, x => S.ChaseUp = x, -200, 200);
            changed |= Slider("Right (m)", () => S.ChaseRight, x => S.ChaseRight = x, -200, 200);
            changed |= Slider("Follow speed", () => S.ChaseLerp, x => S.ChaseLerp = x, 0.01f, 1);
            changed |= Slider("Roll with the vehicle", () => S.ChaseRoll, x => S.ChaseRoll = x, 0, 1);
            changed |= Check("Keep the target in the picture (dogfight)", () => S.ChaseLookAtTarget, x => S.ChaseLookAtTarget = x);
            changed |= Check("Behind the nose, not the motion (chase plane)", () => S.ChaseAlongNose, x => S.ChaseAlongNose = x);
            changed |= Check("Auto zoom##chase", () => S.AutoZoomChase, x => S.AutoZoomChase = x);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Paths")) { changed |= Paths(); ImGui.TreePop(); }
        if (ImGui.TreeNode("View"))
        {
            changed |= Slider("Field of view (deg)", () => S.Fov, x => S.Fov = x, S.MinFov, S.MaxFov);
            changed |= Slider("Auto zoom: vehicle fills (%)", () => S.AutoZoomFill, x => S.AutoZoomFill = x, 2, 100);
            changed |= Check("Look at the centre of mass (else the control point)", () => S.TargetCoM, x => S.TargetCoM = x);
            changed |= Slider("Camera shake", () => S.ShakeMultiplier, x => S.ShakeMultiplier = x, 0, 10);
            changed |= Slider("Free move speed (m/s)", () => S.FreeMoveSpeed, x => S.FreeMoveSpeed = x, 0.1f, 500);
            changed |= Slider("Zoom speed", () => S.KeyZoomSpeed, x => S.KeyZoomSpeed = x, 0.05f, 10);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Random mode"))
        {
            changed |= Check("Switch cameras by themselves", () => S.RandomMode, x => S.RandomMode = x);
            changed |= Slider("Stationary chance", () => S.RandomStationaryChance, x => S.RandomStationaryChance = x, 0, 100);
            changed |= Slider("Chase chance", () => S.RandomChaseChance, x => S.RandomChaseChance = x, 0, 100);
            changed |= Slider("Path chance (selected path)", () => S.RandomPathChance, x => S.RandomPathChance = x, 0, 100);
            changed |= Slider("Shortest shot (s)", () => S.RandomMinSeconds, x => S.RandomMinSeconds = x, 2, 120);
            changed |= Slider("Longest shot (s)", () => S.RandomMaxSeconds, x => S.RandomMaxSeconds = x, 2, 300);
            ImGui.TreePop();
        }
        if (ImGui.TreeNode("Sound and time"))
        {
            changed |= Check("Doppler (sounds change pitch as they pass the camera)", () => S.Doppler, x => S.Doppler = x);
            changed |= Slider("Doppler strength", () => S.DopplerScale, x => S.DopplerScale = x, 0, 3);
            changed |= Check("Sonic booms (when the Mach cone passes the camera)", () => S.SonicBoom, x => S.SonicBoom = x);
            changed |= Slider("Sonic boom volume", () => S.SonicBoomVolume, x => S.SonicBoomVolume = x, 0, 2);
            if (ImGui.Button("Test boom: small")) SonicBoom.Play(null, 800, 1.5, "small");
            ImGui.SameLine();
            if (ImGui.Button("medium")) SonicBoom.Play(null, 800, 1.5, "medium");
            ImGui.SameLine();
            if (ImGui.Button("large (Starship)")) SonicBoom.Play(null, 800, 1.5, "large");
            if (SonicBoom.LastInfo.Length > 0) ImGui.Text("Last: " + SonicBoom.LastInfo);
            changed |= Slider("Slow motion speed", () => S.SlowMotion, x => S.SlowMotion = x, 0.05f, 1);
            if (ImGui.Button(_slow ? "Normal speed" : "Slow motion"))
            {
                _slow = !_slow;
                try { Universe.SetSimulationSpeed(_slow ? S.SlowMotion : 1.0, false); }
                catch (Exception ex) { Log.Warn($"slow motion: {ex.Message}"); _slow = false; }
                Log.Info(_slow ? $"slow motion x{S.SlowMotion:0.00}" : "normal speed");
            }
            ImGui.SameLine();
            ImGui.Text($"game speed x{Universe.GetSimulationSpeed():0.###}");
            ImGui.TreePop();
        }
        if (changed) Settings.Save();
    }

    private static bool Paths()
    {
        bool changed = false;
        var paths = S.Paths;
        if (ImGui.Button("New path"))
        {
            paths.Add(new CameraPath { Name = $"Path {paths.Count + 1}" });
            S.SelectedPath = paths.Count - 1;
            changed = true;
        }
        for (int i = 0; i < paths.Count; i++)
        {
            ImGui.PushID(i);
            if (ImGui.Selectable($"{paths[i].Name} ({paths[i].Keys.Count} keys)", i == S.SelectedPath)) { S.SelectedPath = i; changed = true; }
            ImGui.PopID();
        }
        if (S.SelectedPath < 0 || S.SelectedPath >= paths.Count) return changed;
        CameraPath p = paths[S.SelectedPath];
        ImGui.Separator();
        if (_renaming == S.SelectedPath)
        {
            ImGui.InputText("Name##pathname"u8, PathName);
            ImGui.SameLine();
            if (ImGui.Button("OK")) { string n = PathName.ToString().Trim(); if (n.Length > 0) p.Name = n; _renaming = -1; changed = true; }
        }
        else
        {
            ImGui.Text($"Selected: {p.Name}");
            ImGui.SameLine();
            if (ImGui.Button("Rename")) { _renaming = S.SelectedPath; PathName.Clear(); }
            ImGui.SameLine();
            if (ImGui.Button("Delete path")) { paths.RemoveAt(S.SelectedPath); S.SelectedPath = Math.Min(S.SelectedPath, paths.Count - 1); return true; }
        }
        int pf = (int)p.Frame;
        if (Combo("Keyframes relative to", ref pf, PathFrameNames)) { p.Frame = (PathFrame)pf; changed = true; }
        changed |= Check("Smooth curve", () => p.Smooth, x => p.Smooth = x);
        ImGui.SameLine();
        changed |= Check("Real time", () => p.RealTime, x => p.RealTime = x);
        ImGui.SameLine();
        changed |= Check("Loop", () => p.Loop, x => p.Loop = x);
        ImGui.SetNextItemWidth(120);
        ImGui.SliderFloat("s after the last key##gap", ref _newKeyGap, 0.5f, 30, "%.1f");
        ImGui.SameLine();
        if (ImGui.Button("Add keyframe from the current view"))
        {
            double t = p.Keys.Count == 0 ? 0 : p.Keys[^1].Time + _newKeyGap;
            var k = Director.CaptureKeyframe(p, t);
            if (k != null) { p.Keys.Add(k); changed = true; }
        }
        if (ImGui.Button("PLAY path")) { S.SelectedPath = paths.IndexOf(p); Director.Start(ToolMode.Path); }
        ImGui.Text("Tip: frame each shot with KSA's normal camera (or a stationary camera + keypad), then add a keyframe.");
        for (int i = 0; i < p.Keys.Count; i++)
        {
            Keyframe k = p.Keys[i];
            ImGui.PushID(1000 + i);
            float t = (float)k.Time;
            ImGui.SetNextItemWidth(110);
            if (ImGui.SliderFloat($"#{i + 1} time (s)", ref t, 0, 600, "%.1f")) { k.Time = t; changed = true; }
            ImGui.SameLine();
            ImGui.Text($"fov {k.Fov:0}  ({k.X:0},{k.Y:0},{k.Z:0}) m");
            ImGui.SameLine();
            if (ImGui.Button("Set to view")) { var n = Director.CaptureKeyframe(p, k.Time); if (n != null) { p.Keys[i] = n; changed = true; } }
            ImGui.SameLine();
            if (ImGui.Button("X")) { p.Keys.RemoveAt(i); changed = true; ImGui.PopID(); break; }
            ImGui.PopID();
        }
        return changed;
    }

    private static bool Combo(string label, ref int value, string[] names)
    {
        bool changed = false;
        if (ImGui.BeginCombo(label, names[Math.Clamp(value, 0, names.Length - 1)]))
        {
            for (int i = 0; i < names.Length; i++)
                if (ImGui.Selectable(names[i], i == value)) { value = i; changed = true; }
            ImGui.EndCombo();
        }
        return changed;
    }

    private static bool Slider(string label, Func<float> get, Action<float> set, float min, float max)
    {
        float v = get();
        if (!ImGui.SliderFloat(label, ref v, min, max)) return false;
        set(v);
        return true;
    }

    private static bool Check(string label, Func<bool> get, Action<bool> set)
    {
        bool v = get();
        if (!ImGui.Checkbox(label, ref v)) return false;
        set(v);
        return true;
    }
}
