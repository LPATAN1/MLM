using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// old stack-node rule in KSA's editor. KSA snaps a grabbed part's connector onto any free connector under the cursor
/// that does not point the same way (VehicleEditor.HandleConnectorConnections: dot of the two directions &lt;= 0), so a
/// sideways connector also grabs perpendicular ones: the the old tower parts Mechazilla (horizontal rail mount) jumped onto the tower
/// core's top/bottom nodes instead of its rail anchor. the old part format only mates nodes facing each other within ~45 deg
/// (EditorLogic: dot &lt; -0.7), which is what the converted parts were built for.
/// </summary>
internal static class EditorSnap
{
    private static int _replaced;

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(VehicleEditor), "HandleConnectorConnections");
            if (m == null)
            {
                Log.Warn("editor snap: VehicleEditor.HandleConnectorConnections not found - KSA's loose connector snapping stays");
                return;
            }
            harmony.Patch(m, transpiler: new HarmonyMethod(typeof(EditorSnap), nameof(Transpiler)));
            Log.Info(_replaced == 1
                ? "editor snap: connectors mate only when facing each other (stock rule)"
                : $"editor snap: pattern not found ({_replaced}) - KSA's loose connector snapping stays");
        }
        catch (Exception ex)
        {
            Log.Error("editor snap: hooking failed", ex);
        }
    }

    /// <summary>Largest dot product of the two connector directions that still mates (KSA 0, the old part format -0.7).</summary>
    public static double MaxDot() => Config.Current.Editor.StrictConnectorSnap ? -0.7 : 0.0;

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        MethodInfo maxDot = AccessTools.Method(typeof(EditorSnap), nameof(MaxDot));
        var list = new List<CodeInstruction>(instructions);
        _replaced = 0;
        for (int i = 0; i < list.Count && _replaced == 0; i++)
        {
            if (list[i].operand is not MethodInfo mi || mi.Name != "Dot" || mi.DeclaringType?.Name != "double3") continue;
            // the connector-facing test right after it: double num2 = Dot(a, b); if (num2 > 0.0) continue;
            for (int j = i + 1; j < Math.Min(i + 6, list.Count); j++)
            {
                if (list[j].opcode == OpCodes.Ldc_R8 && list[j].operand is double d && d == 0.0)
                {
                    list[j] = new CodeInstruction(OpCodes.Call, maxDot) { labels = list[j].labels, blocks = list[j].blocks };
                    _replaced++;
                    break;
                }
            }
        }
        return list;
    }
}
