using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// the old part format ModuleLight groups of converted parts (the launch tower set tower strip / core lights, launch-mount spotlights, chopstick and
/// QD arm lights): each group switched on/off on its own, blinking, and scaled by its "Intensity Multiplier" (the old tower set
/// ModuleLightIntensityTweaker, 0.1..30) - KSA has one light switch per part. mods/KittenJebParts/lights.json (written by
/// tools/ksp2ksa) lists the KSA &lt;Light&gt; ids of every group. Like the old part format, every group starts switched off.
/// </summary>
internal static class LightGroups
{
    internal sealed class Group
    {
        public string Name = "";
        public string[] Lights = Array.Empty<string>();
        public double DefaultMultiplier = 1;
        public bool CanBlink;
    }

    internal sealed class State
    {
        public bool On;
        public double Multiplier = 1;
        public bool Blink;
        public double BlinkRate = 1;       // Hz, old blink range 0.2..2
    }

    private static Dictionary<string, List<Group>>? _parts;            // part template id -> groups
    private static readonly Dictionary<string, (string part, Group group)> ByLight = new();
    private static readonly Dictionary<string, State> States = new();   // "partId/group"
    private static readonly Dictionary<string, float> BaseIntensity = new();

    private static void Load()
    {
        if (_parts != null) return;
        _parts = new Dictionary<string, List<Group>>();
        try
        {
            string dllDir = Path.GetDirectoryName(typeof(LightGroups).Assembly.Location) ?? ".";
            string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "lights.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var part in doc.RootElement.EnumerateObject())
            {
                var list = new List<Group>();
                foreach (var g in part.Value.EnumerateObject())
                {
                    var ids = new List<string>();
                    foreach (var x in g.Value.GetProperty("lights").EnumerateArray()) ids.Add(x.GetString() ?? "");
                    var grp = new Group
                    {
                        Name = g.Name,
                        Lights = ids.ToArray(),
                        DefaultMultiplier = g.Value.TryGetProperty("multiplier", out var m) ? m.GetDouble() : 1,
                        CanBlink = g.Value.TryGetProperty("blink", out var b) && b.ValueKind == JsonValueKind.True,
                    };
                    list.Add(grp);
                    foreach (string id in ids) ByLight[id] = (part.Name, grp);
                }
                _parts[part.Name] = list;
            }
            Log.Info($"lights: {ByLight.Count} lights in {_parts.Count} part(s) with light groups");
        }
        catch (Exception ex)
        {
            Log.Warn($"lights: could not read lights.json: {ex.Message}");
        }
    }

    public static void Apply(Harmony harmony)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(LightModule), nameof(LightModule.UpdateRenderData));
            if (m == null) { Log.Warn("lights: LightModule.UpdateRenderData not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(LightGroups), nameof(Prefix)));
            Log.Info("lights: per-group light switches hooked");
        }
        catch (Exception ex)
        {
            Log.Error("lights: hook failed", ex);
        }
    }

    public static State Get(string partId, string group)
    {
        string key = partId + "/" + group;
        if (!States.TryGetValue(key, out var st))
        {
            Load();
            double mult = 1;
            if (_parts != null && _parts.TryGetValue(partId, out var gs))
                foreach (var g in gs) if (g.Name == group) mult = g.DefaultMultiplier;
            st = new State { Multiplier = mult };
            States[key] = st;
        }
        return st;
    }

    /// <summary>the old part format light groups of a part template (empty if none).</summary>
    public static IReadOnlyList<Group> GroupsOf(string partId)
    {
        Load();
        return _parts != null && _parts.TryGetValue(partId, out var gs) ? gs : Array.Empty<Group>();
    }

    private static bool Prefix(LightModule __instance)
    {
        try
        {
            Load();
            if (!ByLight.TryGetValue(__instance.TemplateId, out var pg)) return true;
            var st = Get(pg.part, pg.group.Name);
            if (!st.On) return false;
            if (st.Blink && st.BlinkRate > 0)
            {
                double t = KsaBridge.Now * st.BlinkRate;
                if (t - System.Math.Floor(t) >= 0.5) return false;
            }
            // intensity: the converted value is for the the old part format default multiplier; scale to the chosen one
            if (!BaseIntensity.TryGetValue(__instance.TemplateId, out float baseI))
            {
                baseI = __instance.Template.Intensity.Value;
                BaseIntensity[__instance.TemplateId] = baseI;
            }
            float want = (float)(baseI * st.Multiplier / System.Math.Max(pg.group.DefaultMultiplier, 1e-3));
            if (__instance.Template.Intensity.Value != want) __instance.Template.Intensity.Value = want;
            return true;
        }
        catch
        {
            return true;
        }
    }
}
