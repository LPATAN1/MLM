using System;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>"suits=1" (12-26): photos of the kittens' suits in a loaded save - the first kitten outside in the lunar suit from four sides, without its
/// helmet (cabin suit), KSA's own suit for comparison, and the crew in its seats.</summary>
internal static partial class LegTest
{
    private static bool _suits;
    private static int _suitStep = -1;
    private static double _suitAt;

    private static void SuitsTick(double t)
    {
        KittenEva? k = null;
        if (Universe.CurrentSystem != null) foreach (var x in Universe.CurrentSystem.All.OfType<KittenEva>()) if (!x.IsDisposed && !Optimus.Is(x)) { k = x; break; }
        if (k == null) { if (t > 30) { Log.Info("SUITS no kitten outside in this save"); _suits = false; } return; }
        if (_suitLamps) { SuitLampsTick(k); return; }
        if (_suitStep < 0)
        {
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { k.Id });
            ViewportRegistry.MainViewport.SetCameraMode(CameraMode.Orbit);
            _suitStep = 0; _suitAt = Wall + 12;
            Log.Info($"SUITS '{k.Id}' at {KsaBridge.Planet(k.Orbit.Parent).Radius:0} m body, situation {k.Situation}");
            return;
        }
        (double az, double el, double d)[] view = { (0.4, 0.15, 5), (2.0, 0.15, 5), (3.6, 0.15, 5), (5.1, 0.15, 5) };
        int n = view.Length;
        if (_suitStep < 3 * n)
        {
            var (az, el, d) = view[_suitStep % n];
            Program.SetOrbitCamera(az, el, d);
        }
        if (Wall < _suitAt) return;
        Log.Info($"SUITS shot {_suitStep}: {Suits.Wearing(k.Renderable)}; {_rfFrames} frames");
        if (_suitStep < 3 * n) AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" });
        _suitStep++; _suitAt = Wall + 3;
        if (_suitStep == n) HlsHelmet.Toggle(k);
        if (_suitStep == 2 * n) { HlsHelmet.Toggle(k); Config.Current.KittenSuits = false; }
        if (_suitStep == 3 * n) { Config.Current.KittenSuits = true; }
        if (_suitStep > 3 * n) { _suits = false; Log.Info("SUITS done"); if (!_manual) Finish("suits done"); }
    }

    private static bool _suitLamps;

    /// <summary>"suits=2" (12-26): the lunar helmet's lamps in the dark: the kitten stood where the Sun is well under the horizon, off, on, on from in front, close, and the pack's name by day.</summary>
    private static void SuitLampsTick(KittenEva k)
    {
        (double az, double el, double d, bool on, bool night)[] view =
        {
            (0.4, 0.25, 5, false, true), (0.4, 0.25, 5, true, true), (2.0, 0.25, 5, true, true), (3.6, 0.25, 5, true, true), (5.1, 0.25, 5, true, true), (0.4, 0.1, 1.6, true, true), (2.0, 0.1, 1.6, true, true), (3.6, 0.1, 1.6, true, true), (5.1, 0.1, 1.6, true, true),
            (0.4, 0.1, 1.6, false, false), (2.0, 0.1, 1.6, false, false), (3.6, 0.1, 1.6, false, false), (5.1, 0.1, 1.6, false, false), (5.1, 0.1, 1.6, true, false),
        };
        void Stand(bool night)
        {
            if (k.Orbit.Parent is not Celestial c || !Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) || sol == null) return;
            double3 s = c.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(c.GetCcf2Cce().Inverse());
            double lat = Math.Asin(s.Z / s.Length()) * 180 / Math.PI, lon = Math.Atan2(s.Y, s.X) * 180 / Math.PI;
            if (night) k.TeleportToLocation(c, -lat, lon + 180 + 40); else k.TeleportToLocation(c, lat, lon + 50);
        }
        if (_suitStep < 0)
        {
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { k.Id });
            ViewportRegistry.MainViewport.SetCameraMode(CameraMode.Orbit);
            HlsHelmet.WearCabinSuit(k, false);
            if (!HlsHelmet.HasHelmet(k)) HlsHelmet.Toggle(k);
            Stand(true);
            _suitStep = 0; _suitAt = Wall + 15;
        }
        if (_suitStep >= view.Length) return;
        var (az, el, d, on, dark) = view[_suitStep];
        if (SuitLamps.On(k.Id) != on) SuitLamps.Switch(k);
        Program.SetOrbitCamera(az, el, d);
        if (Wall < _suitAt) return;
        Log.Info($"SUITS lamps shot {_suitStep}: on={on} night={dark}, {Suits.Wearing(k.Renderable)}, has={SuitLamps.Has(k)}, {k.Situation}; {_rfFrames} frames");
        AccessTools.Method(typeof(Program), "Screenshot")?.Invoke(null, new object[] { 1, "" });
        _suitStep++; _suitAt = Wall + 2.5;
        if (_suitStep == view.Length) { if (SuitLamps.On(k.Id)) SuitLamps.Switch(k); _suits = false; Finish("suit lamps done"); return; }
        if (view[_suitStep].night != dark) { Stand(view[_suitStep].night); _suitAt = Wall + 12; }
    }
}
