using System;
using System.Collections.Generic;
using System.Reflection;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The kittens' helmets in the HLS (user 10-30: "que los kitten no tengan que llevar casco, darle un botón físico con un
/// click del ratón a un traje para ponérselo"): a kitten that gets up inside the cabin takes its helmet off; at a suit
/// station (HlsInteract) it puts it on or takes it off. KSA draws the helmet and visor as an attachment of the kitten's
/// avatar (CharacterAvatar.Attachments.Helmet.Enabled - off for seated kittens) and folds the ears under it with an
/// expression (KittenRenderable._catEarAnim, weight 1 with the helmet on): both set here, every frame, for the kittens
/// whose helmet is off (KSA builds a new renderable now and then).
/// </summary>
internal static class HlsHelmet
{
    private static readonly HashSet<string> Off = new(StringComparer.Ordinal);

    private static readonly FieldInfo? RenderableF = typeof(KittenEva).GetField("_renderable", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? AvatarF = typeof(KittenRenderable).GetField("_characterAvatar", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? EarF = typeof(KittenRenderable).GetField("_catEarAnim", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? AttachF = typeof(CharacterAvatar).GetField("Attachments", BindingFlags.Instance | BindingFlags.Public);
    private static readonly FieldInfo? HelmetF = AttachF?.FieldType.GetField("Helmet", BindingFlags.Instance | BindingFlags.Public);
    private static readonly FieldInfo? EnabledF = HelmetF?.FieldType.GetField("Enabled", BindingFlags.Instance | BindingFlags.Public);
    private static bool _warned;

    public static bool HasHelmet(KittenEva k) => !Off.Contains(k.Id);

    /// <summary>A kitten standing up inside the cabin: helmet off (once; the suit stations put it back).</summary>
    public static void TakeOffIndoors(KittenEva k)
    {
        if (Off.Add(k.Id)) Log.Info($"HLS helmet: '{k.Id}' takes its helmet off inside");
    }

    /// <summary>On or off as said, quietly when it already is (the rover's lock).</summary>
    public static void Wear(KittenEva k, bool helmet)
    {
        if (helmet == HasHelmet(k)) return;
        if (helmet) { Off.Remove(k.Id); if (!Set(k, true)) _restore.Add(k.Id); } else { Off.Add(k.Id); _restore.Remove(k.Id); Set(k, false); }
    }

    public static void Toggle(KittenEva k)
    {
        if (!Off.Remove(k.Id)) Off.Add(k.Id);
        if (!Set(k, HasHelmet(k)) && HasHelmet(k)) _restore.Add(k.Id);
        Log.Info($"HLS helmet: '{k.Id}' {(HasHelmet(k) ? "puts its helmet on" : "takes its helmet off")}");
    }

    /// <summary>The suit this kitten has on: its own until the player changes it; the helmet goes on and off apart (user 12-26: "si tengo un traje me quito el
    /// casco de ese traje"). First seen: outside with a helmet = the lunar one, anywhere else the cabin one.</summary>
    public static bool InCabinSuit(string name, bool firstSeenOutside)
    {
        if (Config.Current.KittenSuitOf.TryGetValue(name, out string? s)) return s != "lunar";
        Config.Current.KittenSuitOf[name] = firstSeenOutside ? "lunar" : "cabin";
        Config.Save();
        Log.Info($"suits: '{name}' first seen: {Config.Current.KittenSuitOf[name]} suit");
        return !firstSeenOutside;
    }

    public static bool InCabinSuit(KittenEva k) => InCabinSuit(k.Id, HasHelmet(k));

    public static void WearCabinSuit(KittenEva k, bool cabin)
    {
        if (InCabinSuit(k) == cabin) return;
        Config.Current.KittenSuitOf[k.Id] = cabin ? "cabin" : "lunar";
        Config.Save();
        Log.Info($"suits: '{k.Id}' changes into the {(cabin ? "cabin" : "lunar")} suit");
    }

    /// <summary>The two suit stations of an airlock: the first is the lunar suit's, the second the cabin suit's. At its own suit's the kitten's helmet goes on or
    /// off; at the other one it changes suit, helmet as it was.</summary>
    public static void Station(KittenEva k, int station)
    {
        bool cabin = station == 1;
        if (InCabinSuit(k) == cabin) Toggle(k); else WearCabinSuit(k, cabin);
    }

    public static string StationLabel(KittenEva k, int station) =>
        InCabinSuit(k) != (station == 1) ? (station == 1 ? "Change into the cabin suit" : "Change into the lunar suit") : HasHelmet(k) ? "Take the helmet off" : "Put the helmet on";

    /// <summary>Once a frame: the kittens without a helmet drawn without one. The ones put back on are set once.</summary>
    public static void Update()
    {
        if (Off.Count == 0 && _restore.Count == 0) return;
        try
        {
            foreach (Vehicle v in Program.VehiclesInFrame)
            {
                if (v is not KittenEva k) continue;
                if (Off.Contains(k.Id)) Set(k, false);
                else if (_restore.Contains(k.Id) && Set(k, true)) _restore.Remove(k.Id);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS helmet: {ex.Message}");
        }
    }

    private static readonly HashSet<string> _restore = new(StringComparer.Ordinal);

    private static bool Set(KittenEva k, bool on)
    {
        if (RenderableF?.GetValue(k) is not KittenRenderable r || AvatarF?.GetValue(r) is not CharacterAvatar a
            || AttachF == null || HelmetF == null || EnabledF == null)
        {
            if (!_warned) { _warned = true; Log.Info("HLS helmet: KSA's kitten avatar not found (helmet stays drawn)"); }
            return false;
        }
        // value types all the way down: boxed copies set and written back
        object att = AttachF.GetValue(a)!;
        object hel = HelmetF.GetValue(att)!;
        if ((bool)EnabledF.GetValue(hel)! != on)
        {
            EnabledF.SetValue(hel, on);
            HelmetF.SetValue(att, hel);
            AttachF.SetValue(a, att);
        }
        if (EarF?.GetValue(r) is CatEarAnim ear) ear.ExpressionWeight = on ? 1f : 0f;
        return true;
    }

    /// <summary>A kitten in the airlock chamber of this HLS without its helmet (its name), or null.</summary>
    public static string? BareHeadInChamber(Vehicle host)
    {
        try
        {
            foreach (Vehicle v in Program.VehiclesInFrame)
                if (v is KittenEva k && !HasHelmet(k) && HlsDecks.InChamberOf(host, k)) return k.Id;
        }
        catch { }
        return null;
    }
}
