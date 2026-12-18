using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Brutal.Logging;

namespace KittenCam;

/// <summary>KSA log (short) plus KittenCam.log next to the DLL.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    public static string Folder => Path.GetDirectoryName(typeof(Log).Assembly.Location) ?? ".";

    public static void Info(string m) { if (HudShown && !m.StartsWith("PERF", StringComparison.Ordinal)) try { DefaultCategory.Log.Info($"[KittenCam] {m}"); } catch { } Write("INFO", m); }

    /// <summary>F2 hides KSA's interface but not the game log lines: ours stay off the screen then (still in the file).</summary>
    private static bool HudShown
    {
        get { try { return KSA.Program.DrawUI; } catch { return true; } }
    }
    public static void Warn(string m) { try { DefaultCategory.Log.Warning($"[KittenCam] {m}"); } catch { } Write("WARN", m); }
    public static void Error(string m, Exception? ex = null)
    {
        string t = ex == null ? m : m + ": " + ex;
        try { DefaultCategory.Log.Error($"[KittenCam] {t}"); } catch { }
        Write("ERROR", t);
    }
    public static void Debug(string m) => Write("DEBUG", m);

    private static void Write(string level, string m)
    {
        lock (Gate)
        {
            try
            {
                _file ??= new StreamWriter(Path.Combine(Folder, "KittenCam.log"), append: false, Encoding.UTF8) { AutoFlush = true };
                _file.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level,-5} {m}");
            }
            catch { }
        }
    }

    public static void Shutdown()
    {
        lock (Gate) { try { _file?.Dispose(); } catch { } _file = null; }
    }
}

/// <summary>Where a camera sits on its part and where it looks (the part's own frame).</summary>
public sealed class CameraDef
{
    public string Name { get; set; } = "Camera";
    /// <summary>Part template id and its index among the vehicle's parts with that id (survives reloads).</summary>
    public string PartId { get; set; } = "";
    public int PartOrdinal { get; set; }
    /// <summary>Look direction along the part's axes: 0 +X, 1 -X, 2 +Y, 3 -Y, 4 +Z, 5 -Z.</summary>
    public int Direction { get; set; }
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double OffsetZ { get; set; }
    public float YawDeg { get; set; }
    public float PitchDeg { get; set; }
    public float RollDeg { get; set; }
    public float FovDeg { get; set; } = 60;
    /// <summary>Size of this camera's feed in the mission-control grid, as a share of one column (1 = one column).</summary>
    public float FeedScale { get; set; } = 1;
    /// <summary>Built-in camera of a converted part (cameras.json, the old part format HullCamera modules): its index, -1 = none.</summary>
    public int CamIndex { get; set; } = -1;
}

/// <summary>User settings, kittencam.json next to the DLL.</summary>
public sealed class Settings
{
    public bool WindowVisible { get; set; } = true;
    /// <summary>Feed resolution (16:9): 0 = 320x180, 1 = 426x240, 2 = 640x360, 3 = 854x480.</summary>
    public int Resolution { get; set; } = 1;
    /// <summary>One feed is drawn every this many frames, in turns (1 = one extra view per frame, whatever the count).</summary>
    public int FramesPerFeed { get; set; } = 1;
    /// <summary>Draw every open feed every frame (costly; for comparison).</summary>
    public bool AllFeedsEveryFrame { get; set; }
    public int Columns { get; set; } = 2;
    /// <summary>Feeds drawn with the real terrain mesh (Quality.cs) instead of KSA's far-away planet sphere.</summary>
    public bool RealTerrain { get; set; } = true;
    /// <summary>Engine plumes in the feeds (Plumes.cs: a copy of KSA's plume renderer per feed).</summary>
    public bool FeedPlumes { get; set; } = true;
    /// <summary>Sky, clouds and ocean in the feeds (Scene.cs: copies of KSA's renderers per feed).</summary>
    public bool FeedSky { get; set; } = true;
    /// <summary>KittenCam's windows stay on screen (and the feeds keep updating) when the HUD is hidden with F2.</summary>
    public bool ShowWithoutHud { get; set; } = true;
    /// <summary>Cameras per vehicle name.</summary>
    public Dictionary<string, List<CameraDef>> Vehicles { get; set; } = new();

    public static readonly (int w, int h)[] Resolutions = { (320, 180), (426, 240), (640, 360), (854, 480) };

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string PathName => System.IO.Path.Combine(Log.Folder, "kittencam.json");

    public static Settings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(PathName)) Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName), Options) ?? new Settings();
        }
        catch (Exception ex)
        {
            Log.Warn($"kittencam.json unreadable, defaults used ({ex.Message})");
            Current = new Settings();
        }
    }

    public static void Save()
    {
        try { File.WriteAllText(PathName, JsonSerializer.Serialize(Current, Options)); }
        catch (Exception ex) { Log.Warn($"kittencam.json not saved: {ex.Message}"); }
    }
}
