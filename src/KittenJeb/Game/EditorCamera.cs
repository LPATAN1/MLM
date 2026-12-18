using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A bigger VAB: KSA's editor camera stops at 100 m (Shift + wheel / zoom drag) and the wheel moves the view at
/// most 50 m up or down, 1 m per notch. A Starship stack (124 m) next to the the old tower parts tower (~146 m) does not fit.
/// Limits come from Config.Editor, and the wheel step grows with the camera distance.
/// </summary>
internal static class EditorCamera
{
    public static bool Hooked { get; private set; }

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? scroll = AccessTools.Method(typeof(OrbitController), "EditorOnScroll");
            MethodInfo? cursor = AccessTools.Method(typeof(OrbitController), nameof(OrbitController.OnCursorPos));
            if (scroll == null || cursor == null)
            {
                Log.Warn("editor camera: targets not found - VAB camera limits unchanged");
                return;
            }
            harmony.Patch(scroll, prefix: new HarmonyMethod(typeof(EditorCamera), nameof(ScrollPrefix)));
            harmony.Patch(cursor, transpiler: new HarmonyMethod(typeof(EditorCamera), nameof(CursorTranspiler)));
            Hooked = true;
            Log.Info($"editor camera: zoom up to {MaxDistance():0} m, view moves +-{Config.Current.Editor.MaxCameraOffset:0} m");
        }
        catch (Exception ex)
        {
            Log.Error("editor camera: hooking failed - VAB camera limits unchanged", ex);
        }
    }

    public static double MaxDistance() => Math.Max(Config.Current.Editor.MaxCameraDistance, 100.0);

    /// <summary>Same as KSA's EditorOnScroll with the configured limits and a distance-scaled step.</summary>
    private static bool ScrollPrefix(OrbitController __instance, double2 offset, ref bool __result)
    {
        try
        {
            VehicleEditor? editor = Program.Editor;
            if (editor == null) return true;
            __result = true;
            if (editor.IsEmpty) return false;
            OrbitView? view = __instance.View;
            if (view == null || __instance.IsZoomDragging) return false;
            var cfg = Config.Current.Editor;
            if (__instance.SprintFlag)
            {
                if (offset.Y > 0.0 && view.DistancePower > 5.0) view.DistancePower /= 1.1;
                else if (offset.Y <= 0.0 && view.DistancePower < MaxDistance()) view.DistancePower *= 1.1;
                return false;
            }
            double step = Math.Max(1.0, view.DistancePower * cfg.ScrollStepFraction);
            double3 up = double3.UnitX.Transform(editor.EditingSpace.Asmb2Ecl);
            double along = double3.Dot(editor.CameraOffset, up);
            double max = Math.Max(cfg.MaxCameraOffset, 50.0);
            double next = Math.Clamp(along + (offset.Y > 0.0 ? step : -step), -max, max);
            editor.CameraOffset += up * (next - along);
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("editor camera: scroll", ex);
            return true;
        }
    }

    /// <summary>Zoom drag: Math.Clamp(DistancePower, 5, 100) -> (5, MaxDistance()).</summary>
    private static IEnumerable<CodeInstruction> CursorTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo max = AccessTools.Method(typeof(EditorCamera), nameof(MaxDistance));
        foreach (var ins in instructions)
        {
            if (ins.opcode == OpCodes.Ldc_R8 && ins.operand is double d && d == 100.0)
                yield return new CodeInstruction(OpCodes.Call, max) { labels = ins.labels, blocks = ins.blocks };
            else
                yield return ins;
        }
    }
}
