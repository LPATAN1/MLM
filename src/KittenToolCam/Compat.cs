using System;
using System.Linq;
using System.Reflection;
using Brutal.Numerics;
using KSA;

namespace KittenToolCam;

/// <summary>
/// Optional help from KittenJeb, found by reflection (no reference: KittenToolCam runs alone): when its LAND autopilot
/// flies the vehicle, the point it is landing on. Better than a drag-free ballistic guess (a belly-flopping ship put
/// the "landing" camera 49 km away).
/// </summary>
internal static class Compat
{
    private static bool _looked;
    private static MethodInfo? _tryGet;

    /// <summary>KittenJeb's landing site for this vehicle (Ecl), if its LAND autopilot is flying it.</summary>
    public static bool KittenJebLandingSite(Vehicle v, IParentBody body, out double3 siteEcl)
    {
        siteEcl = default;
        try
        {
            if (!_looked)
            {
                _looked = true;
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "KittenJeb");
                _tryGet = asm?.GetType("KittenJeb.Modules.Autopilots")?.GetMethod("TryGet", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (_tryGet != null) Log.Info("KittenJeb found: the landing camera uses its LAND site");
            }
            if (_tryGet == null) return false;
            object?[] args = { v, null };
            if (!(bool)_tryGet.Invoke(null, args)! || args[1] == null) return false;
            object ap = args[1]!;
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            string? driver = (ap.GetType().GetProperty("DriverKind", F)?.GetValue(ap) ?? ap.GetType().GetField("DriverKind", F)?.GetValue(ap))?.ToString();
            if (driver != "Landing") return false;
            object? land = ap.GetType().GetProperty("Landing", F)?.GetValue(ap) ?? ap.GetType().GetField("Landing", F)?.GetValue(ap);
            object? site = land?.GetType().GetField("LastSite", F)?.GetValue(land);
            if (site == null) return false;
            var t = site.GetType();
            double x = (double)t.GetField("X")!.GetValue(site)!, y = (double)t.GetField("Y")!.GetValue(site)!, z = (double)t.GetField("Z")!.GetValue(site)!;
            if (x == 0 && y == 0 && z == 0) return false;
            siteEcl = body.GetPositionEcl() + new double3(x, y, z).Transform(body.GetCci2Cce());
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"KittenJeb landing site: {ex.Message}");
            return false;
        }
    }
}
