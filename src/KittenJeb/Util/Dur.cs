using System;
using System.Globalization;

namespace KittenJeb.Util;

/// <summary>A time left the way a person reads it (user 12-13: "0.1 h", "0.5 min" are hard to read): days and hours, hours and
/// minutes, minutes and seconds, seconds.</summary>
internal static class Dur
{
    /// <summary>"2 d 5 h", "3 h 25 min", "12 min 30 s", "45 s"; caps for the cabin screens ("3 H 25 MIN").</summary>
    public static string Of(double seconds, bool caps = false)
    {
        string r;
        if (double.IsNaN(seconds)) r = "-";
        else if (double.IsInfinity(seconds) || seconds > 86400.0 * 365 * 100) r = "never";
        else
        {
            string sign = seconds < 0 ? "-" : "";
            long s = (long)Math.Round(Math.Abs(seconds));
            long d = s / 86400, h = s % 86400 / 3600, m = s % 3600 / 60, sec = s % 60;
            r = sign + (d >= 1 ? (h > 0 ? $"{d} d {h} h" : $"{d} d")
                     : h >= 1 ? (m > 0 ? $"{h} h {m} min" : $"{h} h")
                     : m >= 1 ? (sec > 0 && m < 10 ? $"{m} min {sec} s" : $"{m} min")
                     : $"{sec} s");
        }
        return caps ? r.ToUpper(CultureInfo.InvariantCulture) : r;
    }
}
