using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.GroundCrew;

/// <summary>
/// The loose tower, booster and ship of a pad for the stack they make, in one frame (user 12-27: "cuando se monta un stack por unos segundos desaparece la torre"):
/// round KSA's own InputEvents.ApplyInputEvents, where vehicles come and go, before anything of the frame is drawn or stepped. The arms stay as they stand, and
/// so do the cameras and the controls.
/// </summary>
internal static class StackSwap
{
    private static Func<IReadOnlyCollection<Vehicle>>? _off;
    private static Func<Vehicle?>? _on;
    private static bool _under;
    private static bool _pilot;
    private static readonly List<(Camera cam, double3 at, bool tidal)> Views = new();
    private static readonly List<(string part, string clip, int nth, float goal, float now)> Clips = new();

    /// <summary>`off` sends the old ones away (into KSA's buffer) and says which; `on` sets the new one there.</summary>
    public static void Ask(Func<IReadOnlyCollection<Vehicle>> off, Func<Vehicle?> on) { _off = off; _on = on; }

    public static void Apply(Harmony h)
    {
        try
        {
            h.Patch(AccessTools.Method(typeof(InputEvents), "ApplyInputEvents"), new HarmonyMethod(typeof(StackSwap), nameof(Before)), new HarmonyMethod(typeof(StackSwap), nameof(After)));
        }
        catch (Exception ex) { Log.Error("stack swap: hook failed", ex); }
    }

    private static void Before()
    {
        if (_off is not { } off) return;
        _off = null;
        _under = true;
        Views.Clear(); Clips.Clear(); _pilot = false;
        try
        {
            IReadOnlyCollection<Vehicle> old = off();
            bool Old(object? o) { foreach (Vehicle v in old) if (ReferenceEquals(v, o)) return true; return false; }
            _pilot = Old(Program.ControlledVehicle);
            foreach (IGameViewport w in ViewportRegistry.GameViews)
                foreach (Camera c in new[] { w.BaseCamera, w.MapCamera })
                    if (Old(c.Following)) Views.Add((c, c.PositionEcl, c.TidalLocking));
            foreach (Vehicle v in old) Read(v);
        }
        catch (Exception ex) { Log.Error("stack swap: before", ex); }
    }

    private static void After()
    {
        if (!_under) return;
        _under = false;
        Func<Vehicle?>? on = _on;
        _on = null;
        try
        {
            if (on?.Invoke() is not { } v) return;
            int n = Write(v);
            foreach (var (c, at, tidal) in Views) { c.SetFollow(v, tidal, changeControl: false, alert: false); c.PositionEcl = at; }
            if (_pilot) Program.ControlledVehicle = v;
            Log.Info($"stack swap: '{v.Id}' in the same frame, {n} of {Clips.Count} clips of the tower as they stood, {Views.Count} camera(s) kept{(_pilot ? ", the pilot too" : "")}");
        }
        catch (Exception ex) { Log.Error("stack swap: after", ex); }
        finally { Views.Clear(); Clips.Clear(); }
    }

    private static void Each(Vehicle v, Action<string, KeyframeAnimationModule, int> f)
    {
        foreach (Part p in v.Parts.Parts)
        {
            if (!p.Template.Id.StartsWith("KJGSE_", StringComparison.Ordinal)) continue;
            var nth = new Dictionary<string, int>();
            void Walk(Part q, int deep)
            {
                foreach (KeyframeAnimationModule a in q.Modules.Get<KeyframeAnimationModule>()) { int k = nth.GetValueOrDefault(a.TemplateId); nth[a.TemplateId] = k + 1; f(p.Template.Id, a, k); }
                if (deep < 16) foreach (Part s in q.SubParts) Walk(s, deep + 1);
            }
            Walk(p, 0);
        }
    }

    private static void Read(Vehicle v)
    {
        if (!v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList l)) return;
        Each(v, (part, a, k) => Clips.Add((part, a.TemplateId, k, a.TimeGoal, l.GetModuleAndState(a).State.TimeCurrent)));
    }

    private static int Write(Vehicle v)
    {
        int n = 0;
        Each(v, (part, a, k) =>
        {
            foreach (var c in Clips)
            {
                if (c.part != part || c.clip != a.TemplateId || c.nth != k) continue;
                a.ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = c.goal, TimeCurrent = c.now }, v.Parts.States);
                n++;
                break;
            }
        });
        return n;
    }
}
