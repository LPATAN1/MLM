using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// RCS that just works: converted RCS blocks carry their own service tank (RcsTank). KSA only fills a tank when a
/// consumer's mixture gets assigned to it, which does not always happen for these small service tanks - the pilot had
/// to set MMH/NTO by hand. In flight, an RCS service tank with no mixture gets the mixture its thrusters burn, full.
/// </summary>
internal static class RcsTanks
{
    private sealed class Seen
    {
        public double Next;
    }

    private static readonly ConditionalWeakTable<Vehicle, Seen> _seen = new();
    private static MethodInfo? _getCandidates, _recreate;
    private static FieldInfo? _template;

    public static void Update(Vehicle v)
    {
        if (!Config.Current.AutoFillRcsTanks) return;
        var seen = _seen.GetOrCreateValue(v);
        double now = KsaBridge.Now;
        if (now < seen.Next) return;
        seen.Next = now + 3.0;
        try
        {
            _getCandidates ??= AccessTools.Method(typeof(PartTree), "GetCandidateMixes");
            _recreate ??= AccessTools.Method(typeof(PartTree), "RecreateResourceManagers");
            if (_getCandidates == null) return;
            PartTree tree = v.Parts;
            var list = new List<TankMixCandidate>();
            int filled = 0, roles = 0;
            _template ??= AccessTools.Field(typeof(Tank), "_template");
            foreach (Tank tank in tree.Own<Tank>())
            {
                // a saved vehicle keeps each tank's roles from the SAVE (Tank.ApplySaveData), not from the part:
                // Starship main tanks saved before their RCS existed stay "Engine" only and the methalox RCS starves
                if (_template?.GetValue(tank) is AsmbTankTemplate tpl && (tpl.RoleAffinity & ~tank.RoleAffinity) != 0)
                {
                    tank.RoleAffinity |= tpl.RoleAffinity;
                    roles++;
                }
                string id = tank.TemplateId ?? "";
                bool service = id is "RcsTank" or "MonoTank";
                if (!service || tank.IsManuallyAssigned || tank.AssignedMix != null) continue;
                list.Clear();
                _getCandidates.Invoke(tree, new object[] { tank, list });
                ReactantMix? best = null;
                int dist = int.MaxValue;
                float flow = float.MinValue;
                foreach (var c in list)
                {
                    if (c.MinDistance < dist || (c.MinDistance == dist && c.TotalFlow > flow))
                    {
                        best = c.Mix;
                        dist = c.MinDistance;
                        flow = c.TotalFlow;
                    }
                }
                if (best != null && tank.Assign(best, isManual: false)) filled++;
            }
            if (filled > 0 || roles > 0)
            {
                _recreate?.Invoke(tree, null);
                tree.RecomputeAllDerivedData();
                if (roles > 0) Log.Info($"'{v.Id}': {roles} tank(s) feed the RCS again (roles from the part, not the old save)");
                if (filled > 0) Log.Info($"'{v.Id}': {filled} RCS tank(s) filled with their thrusters' propellant");
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"rcs tanks '{v.Id}': {ex.Message}");
            seen.Next = now + 30;
        }
    }
}
