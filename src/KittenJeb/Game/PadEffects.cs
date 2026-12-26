using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Particles;

namespace KittenJeb.Game;

internal static class PadEffects
{
    internal sealed class Anchor
    {
        public double3 Pos;
        public double3 X, Y, Z;
    }

    internal sealed class Effect
    {
        public string Name = "";
        public string Emitter = "";
        public string? Group;
        public string? EngineId;
        public double Accel, Decel;
        public double[][] Emission = Array.Empty<double[]>();
        public double[][] Speed = Array.Empty<double[]>();
        public double3 LocalVelocity;
        public double EmitMin, EmitMax;
        public List<Anchor> Anchors = new();
    }

    private sealed class PartFx
    {
        public List<Effect> Effects = new();
        public List<string[]> Dual = new();
        public List<Anchor> SteamAnchors = new();
    }

    internal sealed class Run
    {
        public bool Requested;
        public double Power;                    // the fake engine's throttle 0..1
        public List<ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle> Handles = new();
        public List<float> BaseRates = new();          // per handle: each layer (jet, spray, mist) keeps its own
        public List<float3> BaseVelocities = new();
        public List<float2> BaseSizes = new();
        public List<Anchor> At = new();                 // per handle: its anchor
        public double4x4 PlacedWith;                    // the part's place in its vehicle when they were placed
        public Effect? Fx;
        public bool Upward;
        public double OnAt = double.NaN, OffAt = double.NaN, Share;     // KittenPlasma's water: when the valve opened / closed, how far it opened
    }

    private static readonly Dictionary<string, string> EmitterOf = new()
    {
        ["pad_deluge"] = "KJ_PAD_Deluge",
        ["pad_trench"] = "KJ_PAD_Trench",
        ["pad_ring"] = "KJ_PAD_Dss",
        ["pad_ring2"] = "KJ_PAD_Dss2",
        ["tower_vent"] = "KJ_PAD_TowerVent",
        ["site_boil"] = "KJ_SITE_Boil",
        ["site_vent"] = "KJ_SITE_Vent",
        ["site_stack"] = "KJ_SITE_Stack",
        ["site_big"] = "KJ_SITE_Big",
        ["site_gas"] = "KJ_SITE_Gas",
        ["site_jet"] = "KJ_SITE_Jet",
    };

    private static Dictionary<string, PartFx>? _parts;
    private static readonly Dictionary<(ulong part, string fx), Run> Runs = new();
    private static readonly Dictionary<ulong, (double start, bool on)> Steam = new();

    private static void Load()
    {
        if (_parts != null) return;
        _parts = new Dictionary<string, PartFx>();
        try
        {
            string dllDir = Path.GetDirectoryName(typeof(PadEffects).Assembly.Location) ?? ".";
            string path = Path.Combine(Path.GetDirectoryName(dllDir) ?? ".", "KittenJebParts", "effects.json");
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var part in doc.RootElement.EnumerateObject())
            {
                var pf = new PartFx();
                foreach (var e in part.Value.GetProperty("effects").EnumerateArray())
                {
                    string name = e.GetProperty("effect").GetString() ?? "";
                    if (!EmitterOf.TryGetValue(name, out var emitter)) continue;
                    var fx = new Effect
                    {
                        Name = name,
                        Emitter = emitter,
                        Group = e.TryGetProperty("group", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() : null,
                        EngineId = e.TryGetProperty("engineID", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null,
                        Accel = e.TryGetProperty("accel", out var a) ? a.GetDouble() : 0,
                        Decel = e.TryGetProperty("decel", out var d) ? d.GetDouble() : 0,
                        Emission = Curve(e, "emission"),
                        Speed = Curve(e, "speed"),
                    };
                    if (e.TryGetProperty("particle", out var p) && p.ValueKind == JsonValueKind.Object)
                    {
                        var lv = p.GetProperty("localVelocity");
                        fx.LocalVelocity = new double3(lv[0].GetDouble(), lv[1].GetDouble(), lv[2].GetDouble());
                        var em = p.GetProperty("emission");
                        fx.EmitMin = em[0].GetDouble();
                        fx.EmitMax = em[1].GetDouble();
                    }
                    foreach (var an in e.GetProperty("anchors").EnumerateArray()) fx.Anchors.Add(ReadAnchor(an));
                    pf.Effects.Add(fx);
                }
                if (part.Value.TryGetProperty("dual", out var dual))
                    foreach (var pair in dual.EnumerateArray())
                        pf.Dual.Add(new[] { pair[0].GetString() ?? "", pair[1].GetString() ?? "" });
                if (part.Value.TryGetProperty("waterfall", out var wf))
                    foreach (var w in wf.EnumerateArray())
                        foreach (var an in w.GetProperty("anchors").EnumerateArray())
                            pf.SteamAnchors.Add(ReadAnchor(an));
                if (pf.Effects.Count > 0 || pf.SteamAnchors.Count > 0) _parts[part.Name] = pf;
            }
            Log.Info($"pad effects: {_parts.Count} part(s) with water / steam effects");
        }
        catch (Exception ex)
        {
            Log.Warn($"pad effects: could not read effects.json: {ex.Message}");
        }
    }

    private static double[][] Curve(JsonElement e, string key)
    {
        var list = new List<double[]>();
        if (e.TryGetProperty(key, out var c) && c.ValueKind == JsonValueKind.Array)
            foreach (var k in c.EnumerateArray()) list.Add(new[] { k[0].GetDouble(), k[1].GetDouble() });
        return list.ToArray();
    }

    private static Anchor ReadAnchor(JsonElement an)
    {
        static double3 V(JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());
        var r = new Anchor { Pos = V(an.GetProperty("pos")) };
        r.X = an.TryGetProperty("x", out var x) ? V(x) : new double3(1, 0, 0);
        r.Y = an.TryGetProperty("y", out var y) ? V(y) : new double3(0, 1, 0);
        r.Z = an.TryGetProperty("z", out var z) ? V(z) : new double3(0, 0, 1);
        return r;
    }

    private static double Eval(double[][] curve, double t)
    {
        if (curve.Length == 0) return 1;
        if (t <= curve[0][0]) return curve[0][1];
        for (int i = 1; i < curve.Length; i++)
            if (t <= curve[i][0])
            {
                double f = (t - curve[i - 1][0]) / System.Math.Max(curve[i][0] - curve[i - 1][0], 1e-9);
                return curve[i - 1][1] + (curve[i][1] - curve[i - 1][1]) * f;
            }
        return curve[^1][1];
    }

    /// <summary>Effect switches of a part (UI): (effect name, UI group, on).</summary>
    public static List<(string name, string label, bool on, double power)> EffectsOf(Part p)
    {
        Load();
        var list = new List<(string, string, bool, double)>();
        if (_parts == null || !_parts.TryGetValue(p.Template.Id, out var pf)) return list;
        var shown = new HashSet<string>();
        foreach (var fx in pf.Effects)
        {
            string label = fx.Group ?? fx.Name;
            if (IsDualSecond(pf, fx)) continue;                  // DSS stage 2 follows stage 1's switch
            if (!shown.Add(label)) continue;
            Runs.TryGetValue((p.InstanceId, fx.Name), out var r);
            list.Add((fx.Name, label, r?.Requested ?? false, r?.Power ?? 0));
        }
        return list;
    }

    private static bool IsDualSecond(PartFx pf, Effect fx)
    {
        foreach (var d in pf.Dual) if (fx.EngineId == d[1]) return true;
        return false;
    }

    public static void Set(Part p, string effect, bool on)
    {
        Load();
        if (_parts == null || !_parts.TryGetValue(p.Template.Id, out var pf)) return;
        foreach (var fx in pf.Effects)
        {
            bool same = fx.Name == effect;
            if (!same)
            {
                var first = pf.Effects.Find(x => x.Name == effect);
                foreach (var d in pf.Dual)
                    if (first != null && first.EngineId == d[0] && fx.EngineId == d[1]) same = true;
            }
            if (!same) continue;
            var key = (p.InstanceId, fx.Name);
            if (!Runs.TryGetValue(key, out var r)) Runs[key] = r = new Run();
            r.Requested = on;
        }
    }

    public static void OnLiftoff(Part mount)
    {
        Load();
        if (_parts == null || !_parts.TryGetValue(mount.Template.Id, out var pf)) return;
        foreach (string name in new[] { "pad_deluge", "pad_trench" })
            if (pf.Effects.Exists(x => x.Name == name)) Set(mount, name, true);
        DelugeOff[mount] = KsaBridge.Now + DelugeSeconds;
        if (Sites.TryGetValue(mount.InstanceId, out var site)) site.LiftoffAt = KsaBridge.Now;
    }

    private const double DelugeSeconds = 25;
    private static readonly Dictionary<Part, double> DelugeOff = new();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<double>> LastT = new();

    /// <summary>Main thread, every vehicle: ramps every running effect and keeps its emitters.</summary>
    public static void Update(Vehicle v)
    {
        Load();
        if (_parts == null || _parts.Count == 0) return;
        double now = KsaBridge.Now;
        var box = LastT.GetValue(v, _ => new System.Runtime.CompilerServices.StrongBox<double>(now));
        double dt = System.Math.Clamp(now - box.Value, 0, 1);
        box.Value = now;
        foreach (var kv in new List<KeyValuePair<Part, double>>(DelugeOff))
        {
            if (now < kv.Value) continue;
            DelugeOff.Remove(kv.Key);
            Set(kv.Key, "pad_deluge", false);
            Set(kv.Key, "pad_trench", false);
        }
        try
        {
            foreach (Part p in v.Parts.Parts)
            {
                if (!_parts.TryGetValue(p.Template.Id, out var pf)) continue;
                if (pf.Effects.Exists(x => x.Name == "site_vent")) SiteCycle(v, p, now);
                foreach (var fx in pf.Effects)
                {
                    var key = (p.InstanceId, fx.Name);
                    if (!Runs.TryGetValue(key, out var r)) continue;
                    double target = r.Requested ? 1 : 0;
                    double rate = target > r.Power ? fx.Accel : fx.Decel;
                    if (rate <= 0) r.Power = target;
                    else r.Power = target > r.Power ? System.Math.Min(target, r.Power + rate * dt) : System.Math.Max(target, r.Power - rate * dt);
                    double emit = Eval(fx.Emission, r.Power) * (r.Power > 0 ? 1 : 0);
                    double spd = Eval(fx.Speed, r.Power);
                    if (PadFxLink.Ready && Volume(v, p, fx, r, emit, spd, now))
                    {
                        if (r.Handles.Count > 0) Release(v, r);
                        continue;
                    }
                    if (emit > 0.001 && r.Handles.Count == 0) Spawn(v, p, fx, r);
                    float share = 1, big = 1;
                    if (r.Handles.Count > 0) { Follow(p, r); share = PadQuality.Share(v); big = PadQuality.SizeFor(share); }
                    for (int i = 0; i < r.Handles.Count; i++)
                    {
                        var e = r.Handles[i].TryGet();
                        if (e == null) continue;
                        e.SpawnRate = (float)(r.BaseRates[i] * emit) * share;
                        e.ParticleInfo.Size = r.BaseSizes[i] * big;
                        e.ParticleInfo.Velocity = r.BaseVelocities[i] * (float)System.Math.Max(spd, 0.05);
                    }
                    if (Diag && r.Handles.Count > 0 && now - _diagAt > 2)
                    {
                        _diagAt = now;
                        var sb = new System.Text.StringBuilder();
                        for (int i = 0; i < System.Math.Min(r.Handles.Count, 6); i++)
                        {
                            var e = r.Handles[i].TryGet();
                            if (e != null) sb.Append($" [{i}] live {e.ActiveParticles} rate {e.SpawnRate:0} v {e.ParticleInfo.Velocity.X:0.0} grav {e.Gravity.X:0.0},{e.Gravity.Y:0.0},{e.Gravity.Z:0.0} drag {e.RuntimeDrag:0.00}");
                        }
                        Log.Info($"PADFX {fx.Name} power {r.Power:0.00} emit {emit:0.00} spd {spd:0.00} handles {r.Handles.Count}:{sb}");
                    }
                    if (emit <= 0.001 && r.Power <= 0 && r.Handles.Count > 0) Release(v, r);
                }
                if (pf.SteamAnchors.Count > 0) UpdateSteam(v, p, pf);
            }
        }
        catch (Exception ex)
        {
            if (!_traced) { _traced = true; Log.Error("pad effects", ex); }
            else Log.Warn($"pad effects: {ex.Message}");
        }
    }

    // ground plane and trench floor in the mount's own frame (x up), as PlumeGround
    private const double GroundX = -3.95, TrenchFloorX = -13.6;

    /// <summary>The effect as KittenPlasma's steam and ballistic water. False: not one of those (the game's particles).</summary>
    private static bool Volume(Vehicle v, Part p, Effect fx, Run r, double emit, double speed, double now)
    {
        int kind = fx.Name switch { "pad_deluge" => 0, "pad_trench" => 1, "site_jet" => 2, _ => -1 };
        bool vapour = fx.Name is "site_boil" or "site_vent" or "site_stack" or "site_big" or "site_gas" or "tower_vent";
        if (kind < 0 && !vapour) return false;
        if (v.Orbit.Parent is not Celestial planet) return false;
        string key = $"KJ:{p.InstanceId}:{fx.Name}";
        bool open = emit > 0.001 && r.Requested;
        if (open && (double.IsNaN(r.OnAt) || !double.IsNaN(r.OffAt))) { r.OnAt = now; r.OffAt = double.NaN; r.Share = 0; }
        if (!open && !double.IsNaN(r.OnAt) && double.IsNaN(r.OffAt)) r.OffAt = now;
        // closed: what is in the air still comes down (5 s)
        if (double.IsNaN(r.OnAt) || !double.IsNaN(r.OffAt) && (kind < 0 || now - r.OffAt > 5) || now < r.OnAt - 1)
        {
            if (!double.IsNaN(r.OnAt)) { PadFxLink.Jets(key, planet, null); PadFxLink.Steam(key, planet, null); r.OnAt = r.OffAt = double.NaN; }
            return true;
        }
        double4x4 m;
        try { m = p.ComputeMatrixAsmb2VehicleAsmb(); LastMatrix[p.InstanceId] = m; }
        catch { if (!LastMatrix.TryGetValue(p.InstanceId, out m)) return true; }
        var f = new PadFxLink.Frame(v, planet, m);
        double3 up = f.Dir(new double3(1, 0, 0));
        double share = PadQuality.Share(v);
        var steam = new List<double>();
        if (kind >= 0)
        {
            r.Share = System.Math.Max(r.Share, System.Math.Clamp(emit, 0, 1));
            var data = new List<double>();
            foreach (var an in fx.Anchors)
            {
                double3 lv = kind == 2 ? an.X * 27.0 : an.X * fx.LocalVelocity.X + an.Y * fx.LocalVelocity.Y + an.Z * fx.LocalVelocity.Z;
                double sp = lv.Length();
                if (sp < 0.5) continue;
                double3 pos = f.Pos(an.Pos), dir = f.Dir(lv / sp);
                double3 row = kind == 1 ? f.Dir(new double3(0, 1, 0)) : double3.Normalize(double3.Cross(dir, System.Math.Abs(double3.Dot(dir, up)) < 0.9 ? up : f.Dir(new double3(0, 0, 1))));
                data.AddRange(new[] { pos.X, pos.Y, pos.Z, dir.X, dir.Y, dir.Z, sp * System.Math.Max(speed, 0.3), r.Share, System.Math.Max(0.2, an.Pos.X - (kind == 1 ? TrenchFloorX : GroundX)),
                    kind == 1 ? TrenchHalf : 0.05, now - r.OnAt, double.IsNaN(r.OffAt) ? -1 : now - r.OffAt, row.X, row.Y, row.Z, kind });
            }
            PadFxLink.Jets(key, planet, data);
            // the fine spray that hangs where it falls
            double mist = open ? r.Share * share : 0;
            if (kind == 0) PadFxLink.AddSteam(steam, f.Pos(new double3(GroundX + 1, 0, 0)), up, 3, 2.4, 5 * mist, 0, 6, 17, 1, 0.20, 0.3, 2.0);
            else if (kind == 1)
                foreach (double z in new[] { -24.0, 24.0 }) PadFxLink.AddSteam(steam, f.Pos(new double3(GroundX, 0, z)), up, 3.5, 2.4, 3 * mist, 0, 6, 8, 1, 0.24, 0.5, 0.6);
        }
        else
            foreach (var an in fx.Anchors)
            {
                double3 pos = f.Pos(an.Pos), dir = fx.Name == "tower_vent" && fx.LocalVelocity.Length() > 0.1
                    ? f.Dir(double3.Normalize(an.X * fx.LocalVelocity.X + an.Y * fx.LocalVelocity.Y + an.Z * fx.LocalVelocity.Z)) : up;
                double k = System.Math.Clamp(emit, 0, 1) * share, h = System.Math.Max(0.5, an.Pos.X - GroundX);
                switch (fx.Name)
                {
                    case "site_boil": PadFxLink.AddSteam(steam, pos, dir, 3, 0.45, 1.4 * k, 0, 4, 0.1, h, 0.40, 1.0, 0.15); break;
                    case "site_vent": PadFxLink.AddSteam(steam, pos, dir, 9, 0.55, 3.0 * k, 0, 5, 0.1, h, 0.80, 0.8, 0.10); break;
                    case "site_stack": PadFxLink.AddSteam(steam, pos, dir, 24, 0.70, 5.0 * k, 0, 7, 0.1, h, 0.95, 1.5, 0.07); break;
                    case "site_big": PadFxLink.AddSteam(steam, pos, dir, 28, 1.00, 6.0 * k, 0, 9, 0.1, h, 1.00, 2.0, 0.07); break;
                    case "site_gas": PadFxLink.AddSteam(steam, pos, dir, 22, 1.00, 4.0 * k, 0, 5, 0.1, h, 0.75, 2.5, 0.10); break;
                    default: PadFxLink.AddSteam(steam, pos, dir, 18, 0.60, 5.0 * k, 0, 4, 0.1, h, 0.80, -0.6, 0.10); break;
                }
            }
        PadFxLink.Steam(key, planet, steam);
        return true;
    }

    private const double TrenchHalf = 9.0;

    // ---- the launch site breathing (user 12-17: "chimeneas funcionales"), in the order it does it at Starbase:
    //   nothing on the pad        a few tanks boil off
    //   a fuelled stack stands    the subcoolers throw their nitrogen up all the time; the chilldown vents (oxygen) come and go
    //   now and then              a tank is depressurised: a tall white column from a vent stack, some seconds
    //   the deluge runs           the gas generators blow first, the water jets shoot out of the discharge pipes
    //   after the liftoff         the lines are emptied: the vent stacks and the chilldown vents together, 20 s
    // Only a CHANGE is commanded: what the pilot switches by hand in the panel stays until the next one.
    private sealed class Site
    {
        public double LiftoffAt = double.NaN, WaterAt = double.NaN; public double DryAt = double.NaN;
        public readonly Dictionary<string, bool> Last = new();
    }

    private static readonly Dictionary<ulong, Site> Sites = new();
    private const double FuelledKg = 300_000;

    private static void SiteCycle(Vehicle v, Part mount, double now)
    {
        if (!Config.Current.Starship.SiteEffects || StarbasePad.PadCount == 2 && StarbasePad.PadOf(v) != 0) return;      // the farm's vents belong to Pad 2's mount
        if (!Sites.TryGetValue(mount.InstanceId, out var s)) Sites[mount.InstanceId] = s = new Site();
        bool fuelled = v.PropellantMass > FuelledKg;                       // the stack and its tower are one vehicle until the release
        bool water = Runs.TryGetValue((mount.InstanceId, "pad_deluge"), out var d) && d.Requested || Runs.TryGetValue((mount.InstanceId, "pad_trench"), out var tr) && tr.Requested;
        if (water && double.IsNaN(s.WaterAt)) s.WaterAt = now;
        if (!water) s.WaterAt = double.NaN;
        double after = now - s.LiftoffAt;
        // KSA has 128 emitters for the whole game and the pad's own water takes 102: the site breathes before and after the launch,
        // never during it (12-17: its vents left the flame trench without smoke)
        double tm = PadLaunch.TMinus(v);
        bool count = tm > -30;                                            // from T-10 on (NaN: no countdown)
        if (water) s.DryAt = double.NaN; else if (double.IsNaN(s.DryAt)) s.DryAt = now;
        bool quiet = !BindlessPool.EmittersRaised && !PadFxLink.Ready && (water || count);
        bool purge = !water && !count && after > 4 && after < 120 && now - s.DryAt < 20;
        void On(string name, bool on)
        {
            if (s.Last.TryGetValue(name, out bool was) && was == on) return;
            s.Last[name] = on;
            Set(mount, name, on);
        }
        On("site_boil", !quiet);
        On("site_vent", fuelled && !quiet);
        On("site_stack", fuelled && !quiet && now % 37 < 14 || purge);
        On("site_big", fuelled && !quiet && now % 83 < 7 || purge);
        On("site_gas", count && tm > 0 && !water);
        On("site_jet", water && now - s.WaterAt > 0.8);
    }

    private static readonly Dictionary<ulong, Run> SteamRuns = new();
    public static bool Diag;
    private static readonly Dictionary<ulong, double4x4> LastMatrix = new();
    private static bool _traced;
    private static double _diagAt;

    private static void UpdateSteam(Vehicle v, Part p, PartFx pf)
    {
        if (!Steam.TryGetValue(p.InstanceId, out var s)) return;
        double age = KsaBridge.Now - s.start;
        double level = age < 40 ? 1 : age < 60 ? 1 - (age - 40) / 20 : 0;
        if (!SteamRuns.TryGetValue(p.InstanceId, out var r)) SteamRuns[p.InstanceId] = r = new Run();
        if (level > 0 && r.Handles.Count == 0)
        {
            var fx = new Effect { Name = "trench_steam", Emitter = "KJ_PAD_TrenchSteam", LocalVelocity = new double3(0, 1, 0), Anchors = pf.SteamAnchors };
            try { Spawn(v, p, fx, r, upward: true); }
            catch (Exception ex)
            {
                // cosmetic: give up on this steam instead of failing every frame
                Steam.Remove(p.InstanceId);
                Log.Error("pad effects: trench steam", ex);
                return;
            }
        }
        if (r.Handles.Count > 0) Follow(p, r);
        for (int i = 0; i < r.Handles.Count; i++)
        {
            var e = r.Handles[i].TryGet();
            if (e != null) e.SpawnRate = (float)(r.BaseRates[i] * level);
        }
        if (level <= 0)
        {
            if (r.Handles.Count > 0) Release(v, r);
            Steam.Remove(p.InstanceId);
        }
    }

    private static void Spawn(Vehicle v, Part p, Effect fx, Run r, bool upward = false)
    {
        var ps = Program.Instance.ParticleSystem;
        // right after a staging KSA's cached part matrix threw DivideByZero (every frame, 10-09): recompute it, and fall
        // back to the last good one
        double4x4 partM;
        try { partM = p.ComputeMatrixAsmb2VehicleAsmb(); LastMatrix[p.InstanceId] = partM; }
        catch
        {
            if (!LastMatrix.TryGetValue(p.InstanceId, out partM)) return;
        }
        r.PlacedWith = partM; r.Fx = fx; r.Upward = upward;
        foreach (var an in fx.Anchors)
        {
            if (!ps.GetAndInitializeEmitters(fx.Emitter, out var handles)) { Log.Warn($"pad effects: emitter '{fx.Emitter}' not found"); return; }
            double4x4 m = PlaceOf(p, fx, an, partM, upward);
            foreach (var h in handles)
            {
                var e = h.TryGet();
                if (e == null) continue;
                e.LocalOffset = float4x4.Pack(m);
                e.Context.Vehicle = v;
                e.Origin = v.BubbleOrigin;
                e.Context.Part = p;
                v.AddEmitter(h);
                r.Handles.Add(h);
                r.At.Add(an);
                r.BaseRates.Add(e.SpawnRate);
                r.BaseSizes.Add(e.ParticleInfo.Size);
                r.BaseVelocities.Add(e.ParticleInfo.Velocity);
            }
        }
    }

    private static double4x4 PlaceOf(Part p, Effect fx, Anchor an, double4x4 partM, bool upward)
    {
        double3 dir = upward ? new double3(0, 0, 0) : an.X * fx.LocalVelocity.X + an.Y * fx.LocalVelocity.Y + an.Z * fx.LocalVelocity.Z;
        double3 dirAsmb = double3.Normalize(dir.Transform(p.Asmb2VehicleAsmb));
        if (upward || !double.IsFinite(dirAsmb.X))
        {
            // up = the launch mount's own up axis (it stands upright); the vehicle's orbit-based up threw
            // DivideByZero during the ignition staging (10-09)
            dirAsmb = double3.Normalize(new double3(1, 0, 0).Transform(p.Asmb2VehicleAsmb));
        }
        double3 posAsmb = an.Pos.Transform(partM);
        doubleQuat q = RotationFromX(dirAsmb);
        double4x4 m = double4x4.CreateFromQuaternion(q) * double4x4.CreateTranslation(posAsmb);
        return m;
    }

    /// <summary>The rocket has gone: KSA hands the running emitters to the tower, whose own axes and origin are others, but leaves them
    /// where they were in the old ones - the farm's vapour then floated over the flats (user 12-17). Placed again when that changes.</summary>
    private static void Follow(Part p, Run r)
    {
        if (r.Fx == null || r.At.Count != r.Handles.Count) return;
        double4x4 partM;
        try { partM = p.ComputeMatrixAsmb2VehicleAsmb(); }
        catch { return; }
        if (partM.Equals(r.PlacedWith)) return;
        r.PlacedWith = partM;
        LastMatrix[p.InstanceId] = partM;
        for (int i = 0; i < r.Handles.Count; i++)
            if (r.Handles[i].TryGet() is { } e) e.LocalOffset = float4x4.Pack(PlaceOf(p, r.Fx, r.At[i], partM, r.Upward));
    }

    private static doubleQuat RotationFromX(double3 d)
    {
        double3 x = new(1, 0, 0);
        double c = double3.Dot(x, d);
        if (c > 0.999999) return doubleQuat.Identity;
        if (c < -0.999999) return doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), System.Math.PI);
        double3 axis = double3.Normalize(double3.Cross(x, d));
        return doubleQuat.CreateFromAxisAngle(axis, System.Math.Acos(System.Math.Clamp(c, -1, 1)));
    }

    private static void Release(Vehicle v, Run r)
    {
        foreach (var h in r.Handles)
        {
            try
            {
                v.RemoveEmitter(h);
                h.TryGet()?.Kill();
            }
            catch
            {
            }
        }
        r.Handles.Clear();
        r.At.Clear();
        r.BaseRates.Clear();
        r.BaseVelocities.Clear();
        r.BaseSizes.Clear();
    }
}
