using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Brutal.Logging;

namespace KittenToolCam;

/// <summary>KSA log (short) plus KittenToolCam.log next to the DLL.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    public static string Folder => Path.GetDirectoryName(typeof(Log).Assembly.Location) ?? ".";

    // only our own file (KittenToolCam.log): KSA prints its log on the screen, and the camera cuts showed up in the video (user 12-18)
    public static void Info(string m) => Write("INFO", m);
    public static void Warn(string m) => Write("WARN", m);
    public static void Error(string m, Exception? ex = null)
    {
        string t = ex == null ? m : m + ": " + ex;
        try { DefaultCategory.Log.Error($"[KittenToolCam] {t}"); } catch { }
        Write("ERROR", t);
    }
    public static void Debug(string m) => Write("DEBUG", m);

    private static void Write(string level, string m)
    {
        lock (Gate)
        {
            try
            {
                _file ??= new StreamWriter(Path.Combine(Folder, "KittenToolCam.log"), append: false, Encoding.UTF8) { AutoFlush = true };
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

public enum ToolMode { Stationary, Chase, Path }

/// <summary>Where the stationary camera is put when it starts.</summary>
public enum StationaryPlacement
{
    /// <summary>Ahead of the vehicle along its motion, a little to the side: it flies past.</summary>
    AutoFlyby,
    /// <summary>On the ground near where the vehicle is heading down (ballistic estimate).</summary>
    AutoLanding,
    /// <summary>Forward / right / up metres from the vehicle (its direction of motion).</summary>
    Manual,
    /// <summary>Where the camera is now (whatever view the pilot had).</summary>
    CurrentView,
}

/// <summary>What the stationary camera's position is fixed to.</summary>
public enum StationaryFrame
{
    /// <summary>The ground: it turns with the planet (aircraft, launches, landings).</summary>
    Surface,
    /// <summary>Space (not turning with the planet): orbital fly-bys.</summary>
    Orbital,
    /// <summary>Keeps the vehicle's velocity at the moment it started: drifts along with it.</summary>
    InitialVelocity,
}

/// <summary>The frame path keyframes are stored in.</summary>
public enum PathFrame
{
    /// <summary>Fixed to the vehicle's body (turns with it).</summary>
    Vehicle,
    /// <summary>Centred on the vehicle, axes east / north / up (does not turn with it).</summary>
    Surface,
}

/// <summary>One path keyframe: camera position and look/up directions in the path frame, field of view, time.</summary>
public sealed class Keyframe
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    /// <summary>Camera look direction and up direction in the path frame.</summary>
    public double FX { get; set; } = 1;
    public double FY { get; set; }
    public double FZ { get; set; }
    public double UX { get; set; }
    public double UY { get; set; }
    public double UZ { get; set; } = 1;
    public float Fov { get; set; } = 50;
    /// <summary>Seconds from the start of the path.</summary>
    public double Time { get; set; }
}

public sealed class CameraPath
{
    public string Name { get; set; } = "Path";
    public PathFrame Frame { get; set; } = PathFrame.Vehicle;
    /// <summary>Smooth (Catmull-Rom) or straight lines between keyframes.</summary>
    public bool Smooth { get; set; } = true;
    /// <summary>Played in real time (unaffected by time warp / slow motion) or in game time.</summary>
    public bool RealTime { get; set; } = true;
    public bool Loop { get; set; }
    public List<Keyframe> Keys { get; set; } = new();
}

/// <summary>User settings, kittentoolcam.json next to the DLL.</summary>
public sealed class Settings
{
    public bool WindowVisible { get; set; } = true;
    /// <summary>Window kept on screen under F2 (off by default, user 12-22: F2 hides every menu).</summary>
    public bool KeepWindowsOnF2 { get; set; } = false;
    public ToolMode Mode { get; set; } = ToolMode.Stationary;

    // ---- stationary
    public StationaryPlacement Placement { get; set; } = StationaryPlacement.AutoFlyby;
    public StationaryFrame StationaryFrame { get; set; } = StationaryFrame.Surface;
    /// <summary>Auto fly-by: seconds ahead of the vehicle (distance = speed x this, limited below).</summary>
    public float FlybyLeadSeconds { get; set; } = 4;
    public float FlybyMinDistance { get; set; } = 60;
    public float FlybyMaxDistance { get; set; } = 3000;
    /// <summary>Auto fly-by: sideways and upward offset as a share of the lead distance.</summary>
    public float FlybySide { get; set; } = 0.12f;
    public float FlybyUp { get; set; } = 0.03f;
    public float ManualForward { get; set; } = 500;
    public float ManualRight { get; set; } = 50;
    public float ManualUp { get; set; } = 5;
    /// <summary>Auto landing: metres from the predicted landing point, and camera height above the ground.</summary>
    public float LandingSide { get; set; } = 150;
    public float LandingHeight { get; set; } = 3;

    // ---- chase
    public float ChaseDistance { get; set; } = 60;
    public float ChaseUp { get; set; } = 8;
    public float ChaseRight { get; set; }
    /// <summary>0..1: how quickly the camera follows (low = lazy, inertial).</summary>
    public float ChaseLerp { get; set; } = 0.15f;
    /// <summary>0..1: how much the camera rolls with the vehicle.</summary>
    public float ChaseRoll { get; set; } = 0.2f;
    /// <summary>Behind the vehicle on the line from its target (dogfight): the target stays in the picture.</summary>
    public bool ChaseLookAtTarget { get; set; } = true;
    /// <summary>Behind the vehicle along its nose instead of its velocity (chase plane).</summary>
    public bool ChaseAlongNose { get; set; }

    // ---- view
    public bool AutoZoomStationary { get; set; } = true;
    public bool AutoZoomChase { get; set; }
    /// <summary>Auto zoom: the vehicle fills about this share of the picture height (%).</summary>
    public float AutoZoomFill { get; set; } = 30;
    public float Fov { get; set; } = 50;
    public float MinFov { get; set; } = 0.5f;
    public float MaxFov { get; set; } = 90;
    /// <summary>Look at the vehicle's centre of mass (else its control point / root).</summary>
    public bool TargetCoM { get; set; } = true;
    public float ShakeMultiplier { get; set; }

    // ---- free move (keypad, while one of our cameras is on)
    public float FreeMoveSpeed { get; set; } = 10;
    public float KeyZoomSpeed { get; set; } = 1;

    // ---- random mode
    public bool RandomMode { get; set; }
    public float RandomStationaryChance { get; set; } = 40;
    public float RandomChaseChance { get; set; } = 50;
    public float RandomPathChance { get; set; }
    public float RandomMinSeconds { get; set; } = 8;
    public float RandomMaxSeconds { get; set; } = 20;

    // ---- slow motion / sound
    public float SlowMotion { get; set; } = 0.25f;
    public bool Doppler { get; set; } = true;
    /// <summary>Sonic booms when a supersonic vehicle's Mach cone sweeps over the camera (SonicBoom.cs).</summary>
    public bool SonicBoom { get; set; } = true;
    public float SonicBoomVolume { get; set; } = 1;
    public float DopplerScale { get; set; } = 1;

    // ---- paths
    public List<CameraPath> Paths { get; set; } = new();
    public int SelectedPath { get; set; } = -1;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static string PathName => System.IO.Path.Combine(Log.Folder, "kittentoolcam.json");

    public static Settings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (File.Exists(PathName)) Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(PathName), Options) ?? new Settings();
        }
        catch (Exception ex)
        {
            Log.Warn($"kittentoolcam.json unreadable, defaults used ({ex.Message})");
            Current = new Settings();
        }
    }

    public static void Save()
    {
        try { File.WriteAllText(PathName, JsonSerializer.Serialize(Current, Options)); }
        catch (Exception ex) { Log.Warn($"kittentoolcam.json not saved: {ex.Message}"); }
    }
}
