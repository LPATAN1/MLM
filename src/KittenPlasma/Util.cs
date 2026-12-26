using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Brutal.Logging;

namespace KittenPlasma;

/// <summary>KittenPlasma.log next to the DLL; only warnings and errors go to the game log (it shows on screen).</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    public static string Folder => Path.GetDirectoryName(typeof(Log).Assembly.Location) ?? ".";

    public static void Info(string m) => Write("INFO", m);
    public static void Warn(string m) { try { DefaultCategory.Log.Warning($"[KittenPlasma] {m}"); } catch { } Write("WARN", m); }
    public static void Error(string m, Exception? ex = null)
    {
        string t = ex == null ? m : m + ": " + ex;
        try { DefaultCategory.Log.Error($"[KittenPlasma] {t}"); } catch { }
        Write("ERROR", t);
    }
    public static void Debug(string m) => Write("DEBUG", m);

    private static void Write(string level, string m)
    {
        lock (Gate)
        {
            try
            {
                _file ??= new StreamWriter(Path.Combine(Folder, "KittenPlasma.log"), append: false, Encoding.UTF8) { AutoFlush = true };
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

/// <summary>User settings, kittenplasma.json next to the DLL.</summary>
public sealed class Settings
{
    public bool Enabled { get; set; } = true;
    public bool WindowVisible { get; set; }
    /// <summary>Overall glow (x).</summary>
    public float Brightness { get; set; } = 1f;
    /// <summary>How thick / opaque the glowing gas is (x).</summary>
    public float Density { get; set; } = 1f;
    /// <summary>Wake length (x).</summary>
    public float WakeLength { get; set; } = 1f;
    /// <summary>Stagnation heating (W/m2, Sutton-Graves on a 9 m nose radius) where the glow starts.</summary>
    public float GlowStartFlux { get; set; } = 25000f;
    /// <summary>Heating where the glow is at its fullest.</summary>
    public float GlowFullFlux { get; set; } = 350000f;
    /// <summary>Below this airspeed (m/s) the air is not hot enough to ionise.</summary>
    public float IonisationSpeed { get; set; } = 2600f;
    /// <summary>The gas (12-23, from SpaceX's pictures): heating where the first faint glow shows (3.8 kW/m2 = some 120 km at orbital speed, lower when
    /// slower), where it is at its fullest, its brightness (x), thickness (x) and colours: on the wall, the layer, its outskirts.</summary>
    public float GasStartFlux { get; set; } = 3800f;
    public float GasFullFlux { get; set; } = 120000f;
    public float GasBrightness { get; set; } = 1f;
    public float GasThickness { get; set; } = 1f;
    public float[] GasHotColor { get; set; } = { 1.0f, 0.62f, 0.40f };
    public float[] GasColor { get; set; } = { 1.0f, 0.15f, 0.25f };
    public float[] GasOuterColor { get; set; } = { 0.50f, 0.07f, 0.42f };
    /// <summary>Most volume segments used per vehicle.</summary>
    public int MaxSegments { get; set; } = 220;

    /// <summary>Firefly-style effect (part meshes redrawn): wrap thickness off the wall (m) and streak density (x).</summary>
    public float WrapThickness { get; set; } = 0.35f;
    public float StreakScale { get; set; } = 1f;
    /// <summary>Colours of the mesh effect (Firefly's layers): glow, hot glow, bright trail, outer trail, wrap rim, tail.</summary>
    public float[] GlowColor { get; set; } = { 1.0f, 0.42f, 0.28f };
    public float[] HotGlowColor { get; set; } = { 1.0f, 0.62f, 0.72f };
    public float[] TrailColor { get; set; } = { 1.0f, 0.5f, 0.38f };
    public float[] TrailColor2 { get; set; } = { 0.95f, 0.36f, 0.3f };
    public float[] WrapColor { get; set; } = { 0.75f, 0.45f, 1.0f };
    public float[] TailColor { get; set; } = { 0.45f, 0.35f, 0.9f };
    /// <summary>Flow streaks: filaments leaving the hull where the flow separates. Count per vehicle, length (share of
    /// the trail), width (m), segments along each, brightness (x).</summary>
    public int StreakCount { get; set; } = 64;
    public float StreakLength { get; set; } = 0.6f;
    public float StreakWidth { get; set; } = 0.35f;
    public int StreakSegments { get; set; } = 16;
    public float StreakBrightness { get; set; } = 1f;
    /// <summary>Ground fire (GroundFire.cs, KittenJeb's launch pad): tongue length (m, the source's own wins), width (m),
    /// segments along each, brightness (x).</summary>
    public float FireLength { get; set; } = 120f;
    public float FireWidth { get; set; } = 16f;
    public int FireSegments { get; set; } = 24;
    public float FireBrightness { get; set; } = 0.28f;   // 1, then 0.45: too bright (user 10-09)
    /// <summary>The air decides the colour: these colours on Earth (and unknown worlds), built-in ones for CO2 (Mars,
    /// Venus), nitrogen-methane (Titan) and hydrogen (the giants).</summary>
    public bool PlanetColors { get; set; } = true;

    /// <summary>The sea-level Raptors' plumes as in the photos of the real V3 (PlumeShader.cs); off = as before, at once.</summary>
    public bool RaptorLook { get; set; }
    /// <summary>KSA's fold of a plume that points into the wind (landing burns), for the Raptors; off = it ends sooner and opens out (PlumeWind.cs).</summary>
    public bool RaptorFold { get; set; }
    /// <summary>The V3 Raptors' heat glow (EngineGlow): the hot band of each bell, rising with burn time, fading once off.</summary>
    public bool EngineGlow { get; set; } = true;
    public float EngineGlowBrightness { get; set; } = 1f;
    /// <summary>Frost on the cold upper engines on the pad before the first burn.</summary>
    public bool EngineFrost { get; set; } = true;
    public float EngineFrostOpacity { get; set; } = 1f;
    /// <summary>Test only (photos of a lone engine): every Raptor at this heat / frost when 0 or more; -1 = off.</summary>
    public float EngineTestHeat { get; set; } = -1f;
    public float EngineTestFrost { get; set; } = -1f;
    /// <summary>Hot staging marks on the booster's forward dome (HotStageScorch): the jets' glow live, heat tint, wear and soot after.</summary>
    public bool HotStageScorch { get; set; } = true;
    public float ScorchOpacity { get; set; } = 1f;
    /// <summary>The burning gas spreading over the dome while the ship's jets hit it (raymarched).</summary>
    public float SplashBrightness { get; set; } = 1f;
    /// <summary>Test only: every plume mark at this dose when 0 or more; -1 = off.</summary>
    public float ScorchTest { get; set; } = -1f;
    /// <summary>Test only: every plume mark's flames held at this strength when 0 or more (photos of the splash); -1 = off.</summary>
    public float SplashTest { get; set; } = -1f;

    // ---- the launch pad's steam and water (PadFx.cs, fed by KittenJeb)
    /// <summary>Raymarched steam clouds and ballistic water on the pad; off = the game's own particles.</summary>
    public bool PadVolumes { get; set; } = true;
    public float PadSteamBrightness { get; set; } = 1f;
    public float PadSteamDensity { get; set; } = 1f;
    /// <summary>How much steam (x): puffs per second.</summary>
    public float PadSteamAmount { get; set; } = 1f;
    public float PadWater { get; set; } = 1f;

    // ---- transonic vapour collars (Vapor.cs)
    public bool VaporEnabled { get; set; } = true;
    public float VaporBrightness { get; set; } = 1f;
    public float VaporOpacity { get; set; } = 1f;
    /// <summary>Collar length as a share of the hull diameter at the shoulder.</summary>
    public float VaporLength { get; set; } = 1f;
    public int VaporMaxCollars { get; set; } = 3;
    /// <summary>Thin vapour sheets hugging the pieces (flaps, fins): each layer redraws every part model in view - costly.</summary>
    public bool VaporShells { get; set; }
    /// <summary>Width of the vapour cloud, as a factor of the vehicle's size (it fans out downstream).</summary>
    public float VaporThickness { get; set; } = 1f;
    /// <summary>Scales the typical relative humidity of the air (Vapor.RelativeHumidity): drier or more humid days.</summary>
    public float VaporHumidity { get; set; } = 1f;
    /// <summary>Testing: pretend this Mach number (and humid air, high q) whatever the vehicle does; 0 = off.</summary>
    public float VaporForceMach { get; set; }
    /// <summary>Also the volumetric glow (KSA's explosion raymarcher): softer, costlier.</summary>
    public bool UseVolumes { get; set; }
    /// <summary>Test only: left half of the screen draws a flat tint (is the pass itself sound?).</summary>
    public bool FxDiagnose { get; set; }

    /// <summary>Plasma colours: next to the hull (hot core), the outer shock layer, the wake.</summary>
    public float[] CoreColor { get; set; } = { 1.0f, 0.62f, 0.86f };
    public float[] LayerColor { get; set; } = { 1.0f, 0.33f, 0.52f };
    public float[] WakeColor { get; set; } = { 1.0f, 0.42f, 0.16f };

    /// <summary>Test only: glow at this strength (0..1) whatever the speed, the air coming from ForceFlowAsmb.</summary>
    public float ForceIntensity { get; set; } = -1f;
    /// <summary>Test only: direction the vehicle moves through the air, in its assembly frame.</summary>
    public float[] ForceFlowAsmb { get; set; } = { 0f, 0f, 1f };

    public static Settings Current { get; private set; } = new();

    private static string PathName => System.IO.Path.Combine(Log.Folder, "kittenplasma.json");
    internal static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static void Load()
    {
        try
        {
            if (File.Exists(PathName)) Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName), Options) ?? new Settings();
        }
        catch (Exception ex)
        {
            Log.Warn($"kittenplasma.json unreadable, defaults used ({ex.Message})");
            Current = new Settings();
        }
    }

    public static void Save()
    {
        try { File.WriteAllText(PathName, JsonSerializer.Serialize(Current, Options)); }
        catch (Exception ex) { Log.Warn($"kittenplasma.json not saved: {ex.Message}"); }
    }

    /// <summary>Every value back to its default (keeps the on/off switch and the window).</summary>
    public static void ResetToDefaults()
    {
        var keep = Current;
        Current = new Settings { Enabled = keep.Enabled, WindowVisible = keep.WindowVisible };
        Save();
        Log.Info("settings reset to defaults");
    }
}
