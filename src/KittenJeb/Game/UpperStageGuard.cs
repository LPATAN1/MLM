using System;
using System.Runtime.CompilerServices;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// On a Starship stack (Super Heavy + ship or HLS) the upper stage's engines stay off until hot staging, whatever sequence
/// they sit in. The VAB puts every engine of a new stack in the first sequence: an HLS stack lit its Raptors, vacuum
/// Raptors and landing ring on the pad with the booster's 33, then staged straight into the hot-staging decoupler and
/// separated there (user 10-24; the pilot's V3 stacks have the ship's engines in sequences 3 and 4). Hot staging
/// (StagingModule) releases the guard and lights the upper stage's sea-level engines itself; the vacuum ones follow as on
/// the V3.
/// </summary>
internal static class UpperStageGuard
{
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Released = new();
    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Logged = new();

    /// <summary>An engine of the upper stage: not a Super Heavy one.</summary>
    public static bool IsUpper(EngineController c) => !StarshipControl.IsBoosterPart(c.TemplateId ?? "");

    private static bool IsVacuum(EngineController c)
    {
        string id = (c.TemplateId ?? "").ToUpperInvariant();
        return id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
    }

    public static void Release(Vehicle v) => Released.GetOrCreateValue(v).Value = true;

    public static void Update(Vehicle v)
    {
        try
        {
            if (Released.TryGetValue(v, out var r) && r.Value) return;
            if (!StarshipControl.IsBooster(v) || !StarshipControl.IsShipStage(v)) return;
            var span = v.Parts.Own<EngineController>();
            int n = 0;
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (!c.IsActive || !IsUpper(c)) continue;
                c.SetIsActive(v, false);
                n++;
            }
            if (n > 0)
            {
                var logged = Logged.GetOrCreateValue(v);
                if (!logged.Value) Log.Info($"'{v.Id}': upper-stage engines kept off until hot staging ({n} controller(s) were lit with the booster)");
                logged.Value = true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"upper stage guard: {ex.Message}");
        }
    }

    /// <summary>Hot staging: the guard lets go and the upper stage's sea-level engines light (not the vacuum ones, not
    /// the HLS ring). Returns how many controllers were switched on.</summary>
    public static int LightSeaLevel(Vehicle v)
    {
        Release(v);
        int n = 0;
        try
        {
            var span = v.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (c.IsActive || !IsUpper(c) || IsVacuum(c) || HlsRing.IsRing(c)) continue;
                c.SetIsActive(v, true);
                n++;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"upper stage ignition: {ex.Message}");
        }
        return n;
    }
}
