using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA 2026.12.7.6067 moved content references to XML Ref/Key resolution: DataReference&lt;T&gt;.Get() became the
/// resolved field Value, and some template fields now hold the object itself. These keep the old call shape.
/// </summary>
internal static class Ksa6067Compat
{
    public static T? Get<T>(this DataReference<T> r) where T : SerializedId => r.Value;

    public static MeshReference Get(this MeshReference m) => m;

    private static SerializedCollection<VolumetricExhaustTemplate>? _exhausts;

    /// <summary>VolumetricExhaustTemplate.Get(id) is gone; the loaded templates sit in ModLibrary's internal collection.</summary>
    public static VolumetricExhaustTemplate? FindExhaust(string id)
    {
        _exhausts ??= HarmonyLib.AccessTools.Field(typeof(ModLibrary), "AllExhaustTemplates")?.GetValue(null)
            as SerializedCollection<VolumetricExhaustTemplate>;
        if (_exhausts == null) return null;
        foreach (VolumetricExhaustTemplate t in _exhausts.GetList()) if (t.Id == id) return t;
        return null;
    }
}
