using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Brutal.Logging;

namespace KittenIce;

/// <summary>KSA log (short) plus KittenIce.log next to the DLL.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    public static string Folder => Path.GetDirectoryName(typeof(Log).Assembly.Location) ?? ".";

    /// <summary>Only to KittenIce.log: the game shows its log lines on screen (even with F2).</summary>
    public static void Info(string m) => Write("INFO", m);
    public static void Warn(string m) { try { DefaultCategory.Log.Warning($"[KittenIce] {m}"); } catch { } Write("WARN", m); }
    public static void Error(string m, Exception? ex = null)
    {
        string t = ex == null ? m : m + ": " + ex;
        try { DefaultCategory.Log.Error($"[KittenIce] {t}"); } catch { }
        Write("ERROR", t);
    }
    public static void Debug(string m) => Write("DEBUG", m);

    private static void Write(string level, string m)
    {
        lock (Gate)
        {
            try
            {
                _file ??= new StreamWriter(Path.Combine(Folder, "KittenIce.log"), append: false, Encoding.UTF8) { AutoFlush = true };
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

/// <summary>User settings, kittenice.json next to the DLL.</summary>
public sealed class Settings
{
    public bool Enabled { get; set; } = true;
    public bool WindowVisible { get; set; }
    /// <summary>How white and thick the frost looks (0..1).</summary>
    public float Strength { get; set; } = 1f;
    /// <summary>Multiplies every shedding rate (g-load, vibration, airflow, sublimation).</summary>
    public float ShedScale { get; set; } = 1f;
    /// <summary>Multiplies how many ice particles come off for the same amount of ice.</summary>
    public float ParticleScale { get; set; } = 1f;
    /// <summary>Multiplies the size of the ice chunks and flakes.</summary>
    public float ParticleSize { get; set; } = 1f;
    /// <summary>Colours the tank bands instead of drawing frost (LOX blue, CH4 green): to check the tank geometry.</summary>
    public bool ShowBands { get; set; }
    /// <summary>Part lighting as in KSA 5707 (October): the ambient / reflection term of 5707 instead of 6067's, where
    /// metal went near black (reflections count the ground as black). Applies when the part shader is next compiled.</summary>
    public bool OctoberLighting { get; set; } = true;
    /// <summary>The clouds light the parts (the sun they hide comes back scattered); without it steel goes black under an overcast sky.</summary>
    public bool CloudLight { get; set; } = true;
    /// <summary>Light and reflection of the ground / the cloud deck below on the parts (x; 0 = off, as KSA: black).</summary>
    public float GroundLight { get; set; } = 1.35f;
    /// <summary>Bare metal in the air lit as satin steel (12-23, user: "que se note que es una starship brillante aunque haya nubes"): its brightness
    /// (0 = off: a plain mirror), and how much of its reflection is spread over the whole view.</summary>
    public float SteelGain { get; set; } = 1.3f;
    public float SteelWide { get; set; } = 0.45f;
    /// <summary>Polished steel (12-23, user: "casi espejo, casi cromado"): the share of bright bare metal's light that is a real reflection of the
    /// surroundings (KSA's vessel cubemap, its graphics setting must be on; 0 = off: the satin steel of 253), and its roughness (x the texture's).</summary>
    public float SteelMirror { get; set; } = 0.8f;
    public float SteelMirrorRough { get; set; } = 0.35f;
    /// <summary>Tests only: half the picture shows the terms of that light instead of the light.</summary>
    public bool SteelDebug { get; set; }
    /// <summary>Mesh normal instead of a NaN normal-map normal on zero-area UV triangles (converted meshes: black patches).</summary>
    public bool SafeNormals { get; set; } = true;
    /// <summary>Satin finish: no part is more metallic than this (1 = KSA's own materials).</summary>
    public float MaxMetallic { get; set; } = 1f;   // 12-13: 0.75 looked dull ("más opaco"); off - October lighting + safe normals instead
    /// <summary>Satin finish: no part is smoother than this (0 = KSA's own materials).</summary>
    public float MinRoughness { get; set; } = 0f;

    /// <summary>Seconds for frost to cover a wet cold wall in air (real Starships frost over within minutes of loading).</summary>
    public float FormTime { get; set; } = 90f;
    /// <summary>Seconds a wall stays frosted after the liquid level dropped below it (still cold).</summary>
    public float MeltDelay { get; set; } = 15f;
    /// <summary>Then seconds for that frost to go (gradual thaw).</summary>
    public float MeltLag { get; set; } = 3f;
    /// <summary>Lifetime (s) of the frost patches left on a dry wall, in still air at 1 g; g-load and airflow shorten
    /// it, vacuum makes it SublimationTime / 2.</summary>
    public float ResidueTime { get; set; } = 45f;
    /// <summary>Least frost cover left by vibration / g / airflow while the wall is cold (0..1).</summary>
    public float ColdFloor { get; set; } = 0.85f;
    /// <summary>Fraction of the frost lost per second per g above 1 g (thrust load).</summary>
    public float GShed { get; set; } = 0.004f;
    /// <summary>Fraction lost per second while the vehicle shakes (engine start, lift-off); decays in a few seconds.</summary>
    public float ShakeShed { get; set; } = 0.05f;
    /// <summary>Fraction lost per second at 30 kPa dynamic pressure (scales with q).</summary>
    public float AirShed { get; set; } = 0.004f;
    /// <summary>Seconds for frost to sublimate away in vacuum.</summary>
    public float SublimationTime { get; set; } = 1500f;
    /// <summary>Refilling in orbit (ship-to-ship transfer): the wall the rising liquid wets frosts over in vacuum too,
    /// and the cover grows towards VacuumFillCover while a tank fills (user 10-15: see the ice climb as it fills). Not
    /// what a real tank does in vacuum (no moisture there): off = only frost from air.</summary>
    public bool VacuumFillFrost { get; set; } = true;
    public float VacuumFillCover { get; set; } = 0.8f;
    /// <summary>Chunks per square metre of full frost that comes off.</summary>
    public float ChunksPerM2 { get; set; } = 2.5f;
    /// <summary>No particles above this time warp.</summary>
    public float MaxParticleWarp { get; set; } = 4f;
    /// <summary>Test only: every tank shown this full (0..1); below 0 = the real propellant.</summary>
    public float ForceFill { get; set; } = -1f;
    /// <summary>Test only: keep the vehicle shaking this much (0..1), as at lift-off.</summary>
    public float TestShake { get; set; }
    /// <summary>Test only, with ForceFill: the tanks empty at this fraction per second from it.</summary>
    public float TestDrain { get; set; }

    /// <summary>The marks of the re-entries on the Starships (WearShader).</summary>
    public bool Wear { get; set; } = true;
    /// <summary>Test only: every ship this worn (0..1); below 0 = its own.</summary>
    public float ForceWear { get; set; } = -1f;

    public static Settings Current { get; private set; } = new();

    private static string PathName => System.IO.Path.Combine(Log.Folder, "kittenice.json");
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static void Load()
    {
        try
        {
            if (File.Exists(PathName)) Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName), Options) ?? new Settings();
        }
        catch (Exception ex)
        {
            Log.Warn($"kittenice.json unreadable, defaults used ({ex.Message})");
            Current = new Settings();
        }
    }

    public static void Save()
    {
        try { File.WriteAllText(PathName, JsonSerializer.Serialize(Current, Options)); }
        catch (Exception ex) { Log.Warn($"kittenice.json not saved: {ex.Message}"); }
    }
}

/// <summary>
/// One cryogenic tank inside a part, in the hull mesh's own frame along its axis (metres). The wall the liquid touches
/// runs from <see cref="WallBottom"/> to <see cref="WallTop"/>; the domes add or remove volume beyond them.
/// </summary>
public sealed class TankDef
{
    /// <summary>KSA substance id: O2, CH4, H2.</summary>
    public string Substance { get; set; } = "O2";
    public double WallBottom { get; set; }
    public double WallTop { get; set; }
    /// <summary>Depth of the bottom dome below the wall (&gt; 0: the tank reaches below it, aft dome or the common
    /// dome's pocket).</summary>
    public double DomeBelow { get; set; }
    /// <summary>Height of the top dome: &gt; 0 bulges above the wall (forward dome), &lt; 0 a dome of the tank above
    /// pushes down into this one (common dome).</summary>
    public double DomeAbove { get; set; }
}

/// <summary>A part whose hull gets ice: its template id, the hull axis and its tanks (at most two drawn).</summary>
public sealed class PartDef
{
    public string PartId { get; set; } = "";
    /// <summary>Hull axis in the mesh frame: 0 X, 1 Y, 2 Z.</summary>
    public int Axis { get; set; }
    /// <summary>Outer radius of the hull (m): where the ice particles start.</summary>
    public double HullRadius { get; set; } = 4.45;
    /// <summary>Frost only within this radius (m): the tank wall with its stringers and pipes, not chines or
    /// fairings standing off the hull. 0 = no limit.</summary>
    public double FrostMaxRadius { get; set; }
    /// <summary>Arc around the axis with heat-shield tiles (deg, atan2 of the two other mesh axes): no ice comes off
    /// there. From == To: none.</summary>
    public double TilesFromDeg { get; set; }
    public double TilesToDeg { get; set; }
    public List<TankDef> Tanks { get; set; } = new();
    /// <summary>Built from the part's own mesh and tanks (<see cref="AutoDefs"/>), not from kittenice_parts.json.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Auto { get; set; }
    /// <summary>Auto only: the subpart whose meshes were measured (-1: the part itself); only those get the ice.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int BodySubPart { get; set; } = -1;
}

/// <summary>Part definitions, kittenice_parts.json next to the DLL (written with the defaults on first run).</summary>
public static class PartDefs
{
    public static List<PartDef> All { get; private set; } = Defaults();
    private static Dictionary<string, PartDef> _byId = Index(All);

    private static string PathName => System.IO.Path.Combine(Log.Folder, "kittenice_parts.json");

    public static PartDef? Get(string partId) => _byId.TryGetValue(partId, out var d) ? d : null;

    private static Dictionary<string, PartDef> Index(List<PartDef> list)
    {
        var d = new Dictionary<string, PartDef>(StringComparer.Ordinal);
        foreach (var p in list) if (!string.IsNullOrEmpty(p.PartId)) d[p.PartId] = p;
        return d;
    }

    public static List<PartDef> Defaults() => new()
    {
        new PartDef
        {
            PartId = "KJV3_SHIP_CORE", Axis = 0, HullRadius = 4.42, FrostMaxRadius = 4.7,
            TilesFromDeg = -15, TilesToDeg = 195,
            Tanks =
            {
                new TankDef { Substance = "O2", WallBottom = -14.38, WallTop = 1.8, DomeBelow = 2.05, DomeAbove = -2.0 },
                new TankDef { Substance = "CH4", WallBottom = 1.8, WallTop = 11.03, DomeBelow = 2.0, DomeAbove = 2.11 },
            },
        },
        new PartDef
        {
            PartId = "KJV3_BOOSTER_CORE", Axis = 0, HullRadius = 4.5, FrostMaxRadius = 4.7,
            Tanks =
            {
                new TankDef { Substance = "O2", WallBottom = -30.97, WallTop = 9.5, DomeBelow = 2.2, DomeAbove = -2.4 },
                new TankDef { Substance = "CH4", WallBottom = 9.5, WallTop = 30.69, DomeBelow = 2.4, DomeAbove = 2.3 },
            },
        },
    };

    public static void Load()
    {
        try
        {
            if (File.Exists(PathName))
            {
                var list = JsonSerializer.Deserialize<List<PartDef>>(File.ReadAllText(PathName), Settings.Options);
                if (list != null && list.Count > 0)
                {
                    // fields added later: take them from the built-in values when the file predates them
                    foreach (var d in list)
                        foreach (var b in Defaults())
                        {
                            if (b.PartId != d.PartId) continue;
                            if (d.TilesFromDeg == d.TilesToDeg) { d.TilesFromDeg = b.TilesFromDeg; d.TilesToDeg = b.TilesToDeg; }
                            if (d.FrostMaxRadius <= 0) d.FrostMaxRadius = b.FrostMaxRadius;
                        }
                    All = list;
                    _byId = Index(All);
                }
            }
            else Save();
        }
        catch (Exception ex)
        {
            Log.Warn($"kittenice_parts.json unreadable, built-in parts used ({ex.Message})");
            All = Defaults();
            _byId = Index(All);
        }
        Log.Info($"ice parts: {string.Join(", ", _byId.Keys)}");
    }

    public static void Save()
    {
        try { File.WriteAllText(PathName, JsonSerializer.Serialize(All, Settings.Options)); }
        catch (Exception ex) { Log.Warn($"kittenice_parts.json not saved: {ex.Message}"); }
    }

    public static void ResetToDefaults()
    {
        All = Defaults();
        _byId = Index(All);
        Save();
    }
}
