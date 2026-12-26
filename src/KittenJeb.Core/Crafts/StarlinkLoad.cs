using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace KittenJeb.Core.Crafts;

/// <summary>
/// A saved Starlink build with fewer satellites aboard (mission menu, 0 to what it carries). The satellites hang in two columns from the
/// dispenser, one under the other; each column loses its top ones and the next is hung from the dispenser in their place, so those left
/// keep their positions by the door - as the 26 build stands against the 58 one.
/// </summary>
public static class StarlinkLoad
{
    private const string Sat = "KJ_STARLINK_V3";

    public static bool IsSat(XElement part) => ((string?)part.Attribute("InstanceOf"))?.StartsWith(Sat, StringComparison.Ordinal) == true;

    /// <summary>The satellites aboard.</summary>
    public static int Count(XDocument craft) => craft.Descendants("PartRef").Count(IsSat);

    /// <summary>Leaves n satellites, the odd one in the first column. Throws when the build is not two plain columns.</summary>
    public static void Keep(XDocument craft, int n)
    {
        var tops = craft.Descendants("PartRef").Where(p => IsSat(p) && !IsSat(p.Parent!)).ToList();
        var columns = tops.Select(Column).ToList();
        int total = columns.Sum(c => c.Count);
        if (total != Count(craft)) throw new InvalidOperationException("a satellite holds more than one other");
        if (n < 0 || n > total) throw new ArgumentOutOfRangeException(nameof(n), $"{n} of {total}");
        var keep = new int[columns.Count];
        // the full load stays as it is; fewer go round the columns, never more in one than it has
        for (int left = n; left > 0;)
            for (int i = 0; i < columns.Count && left > 0; i++)
                if (keep[i] < columns[i].Count) { keep[i]++; left--; }
        var gone = new HashSet<string>();
        for (int i = 0; i < columns.Count; i++)
        {
            var col = columns[i];
            int drop = col.Count - keep[i];
            if (drop == 0) continue;
            XElement top = col[0], holder = top.Parent!;
            string topId = Id(top), holderId = Id(holder);
            XElement link = holder.Elements("PartConnectorRef").Single(c => (string?)c.Attribute("ConnectedLocalInstanceId") == topId);
            for (int k = 0; k < drop; k++)
                foreach (string id in OwnIds(col[k])) gone.Add(id);
            if (drop == col.Count) { link.Remove(); top.Remove(); continue; }
            XElement next = col[drop];
            string aboveId = Id(col[drop - 1]);
            next.Elements("PartConnectorRef").Single(c => (string?)c.Attribute("ConnectedLocalInstanceId") == aboveId).SetAttributeValue("ConnectedLocalInstanceId", holderId);
            link.SetAttributeValue("ConnectedLocalInstanceId", Id(next));
            next.Remove();
            top.ReplaceWith(next);
        }
        // a fuel line to a satellite that is not there any more
        craft.Root!.Elements("FuelLink").Where(f => f.DescendantsAndSelf().Attributes().Any(a => a.Name.LocalName.EndsWith("InstanceId", StringComparison.Ordinal) && gone.Contains(a.Value))).ToList().ForEach(f => f.Remove());
    }

    private static List<XElement> Column(XElement top)
    {
        var list = new List<XElement>();
        for (XElement? p = top; p != null; p = p.Elements("PartRef").Where(IsSat).Take(2).ToArray() is { Length: 1 } one ? one[0] : null) list.Add(p);
        return list;
    }

    private static string Id(XElement part) => (string?)part.Attribute("LocalInstanceId") ?? throw new InvalidOperationException("a part without its id");

    /// <summary>The ids of the satellite itself, not of the ones under it.</summary>
    private static IEnumerable<string> OwnIds(XElement sat) =>
        new[] { sat }.Concat(sat.Elements().Where(e => !(e.Name.LocalName == "PartRef" && IsSat(e))).DescendantsAndSelf()).Select(e => (string?)e.Attribute("LocalInstanceId")).OfType<string>();
}

/// <summary>Ship numbers (S42, S43...): the next free one, and which build each one is (what was learnt of a build is kept under its name).</summary>
public static class ShipNumber
{
    public const int Max = 9999, Remembered = 200;

    public static string Name(int n) => "S" + n.ToString(CultureInfo.InvariantCulture);

    /// <summary>The first number from n on that nothing in the world bears.</summary>
    public static int NextFree(int n, Func<string, bool> taken)
    {
        n = System.Math.Clamp(n, 1, Max);
        for (int i = 0; i < Max; i++, n = n >= Max ? 1 : n + 1) if (!taken(Name(n))) return n;
        return n;
    }

    /// <summary>Notes that ship is craft; past the limit the oldest are forgotten.</summary>
    public static void Note(List<string> log, string ship, string craft)
    {
        log.RemoveAll(e => e.StartsWith(ship + "=", StringComparison.Ordinal));
        log.Add(ship + "=" + craft);
        if (log.Count > Remembered) log.RemoveRange(0, log.Count - Remembered);
    }

    /// <summary>The build a numbered ship is, or the name itself.</summary>
    public static string CraftOf(List<string> log, string name)
    {
        string key = name + "=";
        string? e = log.FindLast(x => x.StartsWith(key, StringComparison.Ordinal));
        return e == null ? name : e.Substring(key.Length);
    }
}
