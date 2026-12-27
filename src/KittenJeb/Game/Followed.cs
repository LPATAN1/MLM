using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A vehicle that comes apart leaves its object to the piece with its root part: whoever remembered "the depot" or "the tower" may be left with the piece that flew
/// away (12-27: a ship coming to the tower flew after the stack that had stood on it). What is meant is a part: this finds the vehicle it is in now.
/// </summary>
internal static class Followed
{
    /// <summary>The part a rendezvous is about: the target's free docking port, the passive one first; null when it has none.</summary>
    public static Part? Port(Vehicle v)
    {
        Part? any = null;
        try
        {
            foreach (DockingPort d in v.Parts.DockingPorts.Modules)
            {
                if (d.Docked) continue;
                Part p = d.Parent.FullPart;
                if ((p.Template?.Id ?? "").EndsWith("_F", System.StringComparison.Ordinal)) return p;
                any ??= p;
            }
        }
        catch { }
        return any;
    }

    /// <summary>The vehicle this part is in now; the same one when nothing changed, or when it is gone or joined to 'self'.</summary>
    public static Vehicle Now(Vehicle was, Part? part, Vehicle? self = null)
        => !was.IsDisposed && part?.Tree?.OwningVehicle is { IsDisposed: false } o && !ReferenceEquals(o, was) && !ReferenceEquals(o, self) ? o : was;
}
