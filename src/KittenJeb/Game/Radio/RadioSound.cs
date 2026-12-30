using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Brutal;
using Brutal.FmodApi;

namespace KittenJeb.Game.Radio;

/// <summary>The files of the Radio folder (lines.tsv, the cuts, bed.ogg, chorus.ogg) and how they are played. Only in the player's own copy: nothing of it is in what we publish.</summary>
internal sealed class RadioSound
{
    private readonly FmodSystem _sys;
    private readonly Func<ChannelGroup> _group;
    private readonly string _dir;
    private readonly Dictionary<string, Sound> _loaded = new();
    private readonly object _gate = new();
    public readonly List<Announcer.Cut> Cuts;

    public RadioSound(FmodSystem sys, Func<ChannelGroup> group, string dir) { _sys = sys; _group = group; _dir = dir; Cuts = Read(dir); }

    internal static List<Announcer.Cut> Read(string dir)
    {
        var l = new List<Announcer.Cut>();
        string list = Path.Combine(dir, "lines.tsv");
        if (File.Exists(list))
            foreach (string line in File.ReadAllLines(list))
                if (line.Split('\t') is { Length: >= 3 } c && int.TryParse(c[0], out int n) && double.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && File.Exists(Path.Combine(dir, c[2])))
                    l.Add(new Announcer.Cut(n, s, c[2]));
        return l;
    }

    public bool HasSong => File.Exists(Path.Combine(_dir, "bed.ogg")) && File.Exists(Path.Combine(_dir, "chorus.ogg"));

    /// <summary>The speeds of the song that are there.</summary>
    public int[] SongSpeeds => SongPlan.Speeds.Where(s => File.Exists(Path.Combine(_dir, SongPlan.File(s)))).ToArray();

    /// <summary>All of them kept packed in memory (12 MB), away from the game's frame.</summary>
    public void LoadAll() { foreach (string f in Cuts.Select(c => c.File).Append("chorus.ogg").Concat(SongPlan.Speeds.Select(SongPlan.File))) if (File.Exists(Path.Combine(_dir, f))) Get(f); }

    private Sound? Get(string file)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(file, out Sound s)) return s;
            byte[] data = File.ReadAllBytes(Path.Combine(_dir, file));
            var info = new CreateSoundExInfo { Length = (uint)data.Length };
            Result r = _sys.TryCreateSound(new ReadOnlySpan<byte>(data), Mode._2d | Mode.LoopOff | Mode.OpenMemory | Mode.CreateCompressedSample, in info, out s);
            if (r != Result.Ok) throw new IOException($"{file}: {r}");
            return _loaded[file] = s;
        }
    }

    /// <summary>s between asking for a sound and hearing it: what the mixer keeps ready.</summary>
    public double Late()
    {
        try { _sys.GetDspBufferSize(out uint len, out int n); _sys.TryGetSoftwareFormat(out int rate, out _, out _); return rate > 0 ? Math.Clamp((double)len * n / rate, 0, .25) : .085; }
        catch { return .085; }
    }

    /// <summary>One sound that plays.</summary>
    public sealed class Voice
    {
        private Channel _c; private float _vol = 1, _fade = 1, _goes;
        /// <summary>s of the song in one of the file.</summary>
        public double Speed = 1; private bool _on = true;
        internal Voice(Channel c) => _c = c;
        public bool On => _on && _c.TryIsPlaying(out Bool32 p) == Result.Ok && (p || Paused);
        public bool Paused { get; private set; }
        public double Position => _c.TryGetPosition(out uint ms, TimeUnit.Ms) == Result.Ok ? ms / 1000.0 * Speed : double.NaN;
        public void Volume(double v) { if (Math.Abs(v - _vol) < .002) return; _vol = (float)v; _c.TrySetVolume(Loud); }
        /// <summary>As a sine: one song taking over from another keeps its loudness.</summary>
        private float Loud => _vol * (float)Math.Sin(_fade * Math.PI / 2);
        /// <summary>Comes in from nothing.</summary>
        public void Rise(double seconds) { _fade = 0; _goes = -(float)(1 / Math.Max(seconds, .01)); _c.TrySetVolume(0); }
        public void Pause(bool p) { if (p == Paused) return; Paused = p; _c.TrySetPaused(p); }
        public void Fade(double seconds) { if (_goes <= 0) _goes = (float)(1 / Math.Max(seconds, .01)); }
        public void Step(double dt)
        {
            if (_goes == 0 || !_on || Paused) return;
            _fade = Math.Clamp(_fade - (float)dt * _goes, 0, 1);
            _c.TrySetVolume(Loud);
            if (_goes > 0 && _fade <= 0) Stop(); else if (_goes < 0 && _fade >= 1) _goes = 0;
        }
        public void Stop() { if (_on) _c.TryStop(); _on = false; }
    }

    /// <summary>from: s of the song; speed: of this file, 1 the real one; rise: s to come in.</summary>
    public Voice? Play(string file, double volume, double from = 0, double speed = 1, double rise = 0)
    {
        if (Get(file) is not { } s || _sys.TryPlaySound(s, _group(), true, out Channel c) != Result.Ok) return null;
        if (from > .001) c.TrySetPosition((uint)(from / speed * 1000), TimeUnit.Ms);
        var v = new Voice(c) { Speed = speed };
        v.Volume(volume);
        if (rise > 0) v.Rise(rise);
        c.TrySetPaused(false);
        return v;
    }
}
