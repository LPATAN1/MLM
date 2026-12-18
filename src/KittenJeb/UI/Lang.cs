using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using KittenJeb.Util;

namespace KittenJeb.UI;

/// <summary>
/// The KittenJeb window in English or Spanish (user 12-16: a button EN / ES in the window; the rest of the game stays in English). The code
/// always works with the English texts: they are turned into Spanish only as the window draws them, so the language can never change what an
/// autopilot compares or what is saved. The dictionary is tools/i18n/es.tsv (embedded): English TAB Spanish, "{0}" where a value goes.
/// A text with values is matched against those templates and its values are translated too (a status inside a message).
/// </summary>
internal static class Lang
{
    private sealed class Template { public string[] Lit = Array.Empty<string>(); public int[] Hole = Array.Empty<int>(); public string Es = ""; public int Weight; public string Longest = ""; }

    private static Dictionary<string, string>? _exact;
    private static readonly Dictionary<string, string> Upper = new();
    private static readonly List<Template> Templates = new();
    private static readonly Dictionary<string, string> Cache = new();
    private static int _window;

    public static bool Es => Config.Current.Language == "es";

    /// <summary>Between Begin and End the texts are the window's: translated. Outside (the HUDs that share Gui) they stay in English.</summary>
    public static void Begin() => _window++;
    public static void End() => _window = Math.Max(0, _window - 1);

    public static void Set(string language)
    {
        if (Config.Current.Language == language) return;
        Config.Current.Language = language;
        Config.Save();
        Log.Info($"window language: {language}");
    }

    /// <summary>A text as the window shows it.</summary>
    public static string S(string? s)
    {
        if (string.IsNullOrEmpty(s) || _window == 0 || !Es) return s ?? "";
        if (Cache.TryGetValue(s, out string? hit)) return hit;
        string t;
        try { Load(); t = Tr(s, 0); } catch (Exception ex) { Log.Debug($"language: {ex.Message}"); t = s; }
        if (Cache.Count > 4000) Cache.Clear();
        return Cache[s] = t;
    }

    /// <summary>A label whose state ImGui remembers (a tab, a header): the same id in both languages, so switching does not close it.</summary>
    public static string Id(string s)
    {
        int i = s.IndexOf("##", StringComparison.Ordinal);
        if (i >= 0 && s.IndexOf("###", StringComparison.Ordinal) == i) return S(s[..i]) + s[i..];
        return S(i >= 0 ? s[..i] : s) + "###" + s.Replace("#", "");
    }

    public static string[] All(string[] a) => _window == 0 || !Es ? a : Array.ConvertAll(a, x => S(x));

    private static void Load()
    {
        if (_exact != null) return;
        var d = new Dictionary<string, string>();
        using (Stream? st = typeof(Lang).Assembly.GetManifestResourceStream("KittenJeb.es.tsv"))
            if (st != null)
            {
                using var r = new StreamReader(st, Encoding.UTF8);
                while (r.ReadLine() is string l)
                {
                    int t = l.IndexOf('\t');
                    if (t <= 0) continue;
                    string en = l[..t].Replace("\\n", "\n"), es = l[(t + 1)..].Replace("\\n", "\n");
                    bool values = en.Contains("{0}");
                    if (values) AddTemplate(en, es);
                    else { d[en] = es; Upper[en.ToUpperInvariant()] = es.ToUpperInvariant(); }
                    // pieces of longer texts start or end with spaces: known without them too
                    string en1 = en.Trim(), es1 = es.Trim();
                    if (en1.Length == en.Length || en1.Length == 0) continue;
                    if (values) AddTemplate(en1, es1);
                    else { d.TryAdd(en1, es1); Upper.TryAdd(en1.ToUpperInvariant(), es1.ToUpperInvariant()); }
                }
            }
        Templates.Sort((a, b) => b.Weight.CompareTo(a.Weight));                // the most specific first
        _exact = d;
        Log.Info($"window language: {d.Count} texts and {Templates.Count} with values in Spanish");
    }

    private static void AddTemplate(string en, string es)
    {
        var lit = new List<string>();
        var hole = new List<int>();
        int at = 0;
        while (true)
        {
            int o = en.IndexOf('{', at), c = o < 0 ? -1 : en.IndexOf('}', o);
            if (o < 0 || c < 0 || !int.TryParse(en.AsSpan(o + 1, c - o - 1), out int n)) break;
            lit.Add(en[at..o]);
            hole.Add(n);
            at = c + 1;
        }
        lit.Add(en[at..]);
        int letters = 0;
        string longest = "";
        foreach (string s in lit)
        {
            foreach (char ch in s) if (char.IsLetter(ch)) letters++;
            if (s.Length > longest.Length) longest = s;
        }
        if (letters < 3) return;
        Templates.Add(new Template { Lit = lit.ToArray(), Hole = hole.ToArray(), Es = es, Weight = letters, Longest = longest });
    }

    private static bool HasWord(string s)
    {
        int run = 0;
        foreach (char c in s) { run = char.IsLetter(c) ? run + 1 : 0; if (run >= 3) return true; }
        return false;
    }

    private static string Tr(string s, int depth)
    {
        if (_exact!.TryGetValue(s, out string? e)) return e;
        int id = s.IndexOf("##", StringComparison.Ordinal);
        if (id > 0) return Tr(s[..id], depth) + s[id..];
        if (id == 0 || !HasWord(s) || depth > 4) return s;
        // spaces round it
        string core = s.Trim();
        if (core.Length < s.Length && core.Length > 0)
        {
            string tc = Tr(core, depth + 1);
            return ReferenceEquals(tc, core) ? s : s.Replace(core, tc);
        }
        if (Upper.TryGetValue(s, out string? u)) return u;                     // an English text in capitals
        if (s[0] == '[' && s[^1] == ']') return "[" + Tr(s[1..^1], depth + 1) + "]";
        foreach (Template t in Templates)
            if (Match(t, s, depth) is string m) return m;
        // "name: text", "a, b": each side on its own
        foreach (string sep in new[] { "\n", "  ", ": ", " + ", ", ", " - ", " (" })
        {
            int i = s.IndexOf(sep, StringComparison.Ordinal);
            if (i <= 0 || i + sep.Length >= s.Length) continue;
            string a = s[..i], b = s[(i + sep.Length)..], ta = Tr(a, depth + 1);
            bool par = sep == " (" && b.EndsWith(')');
            string bb = par ? b[..^1] : b, tb = Tr(bb, depth + 1);
            if (ta != a || tb != bb) return ta + sep + tb + (par ? ")" : "");
        }
        return s;
    }

    private static string? Match(Template t, string s, int depth)
    {
        string[] lit = t.Lit;
        int n = t.Hole.Length;
        if (!s.StartsWith(lit[0], StringComparison.Ordinal) || !s.EndsWith(lit[n], StringComparison.Ordinal)) return null;
        if (!s.Contains(t.Longest, StringComparison.Ordinal)) return null;
        var val = new Dictionary<int, string>(n);
        int at = lit[0].Length, end = s.Length - lit[n].Length;
        for (int i = 0; i < n; i++)
        {
            int next;
            if (i == n - 1) next = end;
            else if (lit[i + 1].Length == 0) next = at;                         // two values together: all of it in the second
            else next = s.IndexOf(lit[i + 1], at, StringComparison.Ordinal);
            if (next < at || next > end) return null;
            val[t.Hole[i]] = s[at..next];
            at = next + (i == n - 1 ? 0 : lit[i + 1].Length);
        }
        var sb = new StringBuilder(t.Es.Length + 32);
        for (int i = 0; i < t.Es.Length; i++)
        {
            int c;
            if (t.Es[i] == '{' && (c = t.Es.IndexOf('}', i)) > 0 && int.TryParse(t.Es.AsSpan(i + 1, c - i - 1), out int h) && val.TryGetValue(h, out string? v))
            {
                sb.Append(Tr(v, depth + 1));
                i = c;
            }
            else sb.Append(t.Es[i]);
        }
        return sb.ToString();
    }
}
