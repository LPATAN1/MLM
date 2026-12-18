using System;
using System.Globalization;
using System.IO;
using System.Text;
using Brutal.Logging;

namespace KittenJeb.Util;

/// <summary>
/// Logging to the KSA log (short lines) and to KittenJeb's own log file next to the DLL (detailed).
/// Telemetry CSVs for guidance debugging are written to the logs folder as well.
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;
    private static string? _folder;

    public static bool Verbose { get; set; } = true;

    /// <summary>Also write to the game's log (shown on screen); the file always gets everything.</summary>
    public static bool InGame { get; set; } = true;

    /// <summary>F2 hides KSA's interface, but not the game log lines: ours stay off the screen then (still in the file).</summary>
    private static bool HudShown
    {
        get { try { return KSA.Program.DrawUI; } catch { return true; } }
    }

    public static string Folder
    {
        get
        {
            if (_folder != null) return _folder;
            string baseDir = Path.GetDirectoryName(typeof(Log).Assembly.Location) ?? ".";
            _folder = Path.Combine(baseDir, "logs");
            try { Directory.CreateDirectory(_folder); } catch { /* read-only install: file logging stays off */ }
            return _folder;
        }
    }

    public static void Info(string message)
    {
        WriteFile("INFO", message);
    }

    public static void Warn(string message)
    {
        WriteFile("WARN", message);
    }

    public static void Error(string message, Exception? ex = null)
    {
        string text = ex == null ? message : message + ": " + ex;
        try { DefaultCategory.Log.Error($"[KittenJeb] {text}"); } catch { }
        WriteFile("ERROR", text);
    }

    /// <summary>Detailed line only written to KittenJeb's own log file.</summary>
    public static void Debug(string message)
    {
        if (Verbose) WriteFile("DEBUG", message);
    }

    private static void WriteFile(string level, string message)
    {
        lock (Gate)
        {
            try
            {
                if (_file == null)
                {
                    string path = Path.Combine(Folder, "KittenJeb.log");
                    // Keep one previous session.
                    if (File.Exists(path))
                    {
                        string prev = Path.Combine(Folder, "KittenJeb.prev.log");
                        File.Copy(path, prev, overwrite: true);
                    }
                    _file = new StreamWriter(path, append: false, Encoding.UTF8) { AutoFlush = true };
                }
                _file.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level,-5} {message}");
            }
            catch
            {
                // Logging must never break the game.
            }
        }
    }

    public static void Shutdown()
    {
        lock (Gate)
        {
            try { _file?.Dispose(); } catch { }
            _file = null;
        }
    }

    public static string F(double v, string format = "0.###") => v.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>CSV telemetry recorder, one file per guidance session.</summary>
internal sealed class Telemetry : IDisposable
{
    private readonly StreamWriter? _writer;
    private double _next = double.NegativeInfinity;
    public double Interval { get; set; } = 0.25;
    public string? Path { get; }

    public Telemetry(string name, string header)
    {
        try
        {
            string safe = string.Concat(name.Split(System.IO.Path.GetInvalidFileNameChars()));
            Path = System.IO.Path.Combine(Log.Folder, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            _writer = new StreamWriter(Path, false, Encoding.UTF8) { AutoFlush = false };
            _writer.WriteLine(header);
        }
        catch (Exception ex)
        {
            Log.Warn($"telemetry disabled: {ex.Message}");
        }
    }

    public bool Due(double time) => _writer != null && time >= _next;

    public void Write(double time, string line)
    {
        if (_writer == null) return;
        _next = time + Interval;
        try
        {
            _writer.WriteLine(line);
            _writer.Flush();
        }
        catch { }
    }

    public void Dispose()
    {
        try { _writer?.Dispose(); } catch { }
    }
}
