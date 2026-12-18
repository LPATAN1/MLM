using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// PartScale for KSA: resize any part in the VAB (and only there) from its right-click window, as old PartScale
/// does - stack parts by diameter along the scale list (0.625 m, 1.25 m, 2.5 m ...), surface parts by factor, free
/// parts by percent, with old "&lt;" / "&gt;" steps and the fine slider between them. Symmetry counterparts follow,
/// attached parts optionally too (chain scaling).
///
/// KSA already has a uniform part scale (Part.Scale, saved with the vehicle, the VAB "SCALE" gizmo) and rescales
/// geometry, colliders, attach nodes, tank volume (s^3), dry mass (s^3), nozzle areas (thrust s^2) and decoupler
/// force (s^2). This class drives that scale and adds what PartScale does on top:
///  * the old part format PartScale exponents per part: mass (3, engines 2.5, decouplers/"square" types 2), resources (3),
///    engine and RCS thrust (2.5, SRB 3), decoupler force (2.5), solar output (2), generators (3), batteries (3);
///  * the per-part scale type, default size and size list from the user's the old part format PartScale patches
///    (tools/ksp2ksa/tweakscale.py -> mods/KittenJebParts/tweakscale.json; any mod can ship a tweakscale.json);
///  * parts no patch covers (KSA stock, other mods) are detected from their attach nodes: stack parts by their
///    diameter, radial parts by factor - so every part can be scaled;
///  * KittenJeb's own systems (leg suspension, grid fins) read <see cref="Of"/>.
/// Everything is derived from Part.Scale, so it survives save/load and needs nothing extra in the craft file.
/// </summary>
internal static class PartScale
{
    // ------------------------------------------------------------------------------------------------ definitions

    internal sealed class Exponents
    {
        public double Mass = 3, Resources = 3, Thrust = 2.5, Rcs = 2.5, Decoupler = 2.5, Solar = 2, Generator = 3, Battery = 3, ControlSurface = 2;

        public Exponents Clone() => (Exponents)MemberwiseClone();

        public static Exponents From(JsonElement e, Exponents? baseline = null)
        {
            var x = baseline?.Clone() ?? new Exponents();
            if (e.ValueKind != JsonValueKind.Object) return x;
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Number) continue;
                double v = p.Value.GetDouble();
                switch (p.Name)
                {
                    case "mass": x.Mass = v; break;
                    case "resources": x.Resources = v; break;
                    case "thrust": x.Thrust = v; break;
                    case "rcs": x.Rcs = v; break;
                    case "decoupler": x.Decoupler = v; break;
                    case "solar": x.Solar = v; break;
                    case "generator": x.Generator = v; break;
                    case "battery": x.Battery = v; break;
                    case "controlSurface": x.ControlSurface = v; break;
                }
            }
            return x;
        }
    }

    internal sealed class ScaleType
    {
        public string Name = "stack";
        public bool Free = true;
        public string Suffix = "m";
        public double Default = 1.25;
        public double[] Factors = Array.Empty<double>();
        public double[] Increments = Array.Empty<double>();
        public double? Min, Max;
        public Exponents Exp = new();

        public ScaleType Clone()
        {
            var t = (ScaleType)MemberwiseClone();
            t.Exp = Exp.Clone();
            return t;
        }
    }

    /// <summary>How one part template scales.</summary>
    internal sealed class Def
    {
        public ScaleType Type = new();
        /// <summary>The part's own (unscaled) size in the type's units (the old part format metres for stack, 100 for %, 1 for surface).</summary>
        public double Default = 1.25;
        /// <summary>the old part format metres -> KSA metres for "m" types (converted packs are resized to real scale).</summary>
        public double Unit = 1;
        public string Source = "auto";

        public double MinValue => Type.Min ?? (Type.Factors.Length > 0 ? Math.Min(Type.Factors[0], Default) : Default * 0.1);
        public double MaxValue => Type.Max ?? (Type.Factors.Length > 0 ? Math.Max(Type.Factors[^1], Default) : Default * 10);

        public string Format(double value)
        {
            switch (Type.Suffix)
            {
                case "m": return (value * Unit).ToString(value * Unit < 10 ? "0.###" : "0.##", CultureInfo.InvariantCulture) + " m";
                case "%": return value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
                default: return "x" + value.ToString("0.###", CultureInfo.InvariantCulture);
            }
        }
    }

    // PartScale's stock scale types (PartScale/patches/010_ScaleTypes.cfg); replaced by what tweakscale.json
    // carries from the user's the old part format (PartScaleUnlimited, companions ...) when available.
    private static readonly Dictionary<string, ScaleType> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ["stack"] = new ScaleType
        {
            Name = "stack", Suffix = "m", Default = 1.25,
            Factors = new[] { 0.1, 0.3125, 0.625, 0.9375, 1.25, 1.875, 2.5, 3.75, 5.0, 7.5, 10, 20 },
            Increments = new[] { 0.01, 0.025, 0.025, 0.025, 0.05, 0.05, 0.05, 0.05, 0.1, 0.25, 0.5, 0.5 },
        },
        ["stack_square"] = new ScaleType
        {
            Name = "stack_square", Suffix = "m", Default = 1.25,
            Factors = new[] { 0.1, 0.3125, 0.625, 0.9375, 1.25, 1.875, 2.5, 3.75, 5.0, 7.5, 10, 20 },
            Increments = new[] { 0.01, 0.025, 0.025, 0.025, 0.05, 0.05, 0.05, 0.05, 0.1, 0.25, 0.5, 0.5 },
            Exp = new Exponents { Mass = 2 },
        },
        ["surface"] = new ScaleType
        {
            Name = "surface", Suffix = "", Default = 1,
            Factors = new[] { 0.1, 0.5, 1, 2, 4 }, Increments = new[] { 0.01, 0.01, 0.02, 0.05, 0.1 },
        },
        ["free"] = new ScaleType
        {
            Name = "free", Suffix = "%", Default = 100,
            Factors = new[] { 10.0, 50, 100, 200, 400 }, Increments = new[] { 1.0, 1, 2, 5, 10 },
        },
        ["free_square"] = new ScaleType
        {
            Name = "free_square", Suffix = "%", Default = 100,
            Factors = new[] { 10.0, 50, 100, 200, 400 }, Increments = new[] { 1.0, 1, 2, 5, 10 },
            Exp = new Exponents { Mass = 2 },
        },
    };

    private static Exponents _globalExp = new();
    private static Dictionary<string, (JsonElement json, string file)>? _entries;
    private static readonly Dictionary<string, Def> Cache = new();
    private static readonly List<string> _loadReport = new();

    /// <summary>The scale definition for a part (by its full part's template), built on first use.</summary>
    public static Def For(Part part)
    {
        Part full = part.FullPart;
        string id = full.Template.Id;
        if (Cache.TryGetValue(id, out var d)) return d;
        Load();
        d = Build(full);
        Cache[id] = d;
        return d;
    }

    /// <summary>Linear scale of a part (1 = as authored). Subparts inherit their part's.</summary>
    public static double Of(Part part)
    {
        try
        {
            double s = new ScaleFactors(part.ScaleTotal).Scale;
            return s > 1e-6 && double.IsFinite(s) ? s : 1;
        }
        catch
        {
            return 1;
        }
    }

    private static void Load()
    {
        if (_entries != null) return;
        _entries = new Dictionary<string, (JsonElement, string)>();
        string dllDir = Path.GetDirectoryName(typeof(PartScale).Assembly.Location) ?? ".";
        string modsDir = Path.GetDirectoryName(dllDir) ?? ".";
        var files = new List<string>();
        try
        {
            foreach (string mod in Directory.GetDirectories(modsDir))
            {
                foreach (string f in Directory.EnumerateFiles(mod, "partscale.json", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3 }))
                    files.Add(f);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"PartScale: cannot scan mods folder: {ex.Message}");
        }
        foreach (string f in files)
        {
            try
            {
                var doc = JsonDocument.Parse(File.ReadAllText(f));
                var root = doc.RootElement;
                if (root.TryGetProperty("exponents", out var ge)) _globalExp = Exponents.From(ge, _globalExp);
                if (root.TryGetProperty("scaleTypes", out var st) && st.ValueKind == JsonValueKind.Object)
                {
                    foreach (var t in st.EnumerateObject())
                    {
                        var type = ParseType(t.Name, t.Value, Types.TryGetValue(t.Name, out var old) ? old : null);
                        if (type != null) Types[t.Name] = type;
                    }
                }
                int n = 0;
                if (root.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in parts.EnumerateObject())
                    {
                        _entries[p.Name] = (p.Value, Path.GetFileName(Path.GetDirectoryName(f)) ?? f);
                        n++;
                    }
                }
                _loadReport.Add($"{Path.GetRelativePath(modsDir, f)} ({n} parts)");
            }
            catch (Exception ex)
            {
                Log.Warn($"PartScale: {f} unreadable: {ex.Message}");
            }
        }
        Log.Info($"PartScale: scale data from {(_loadReport.Count == 0 ? "no tweakscale.json (all parts auto-detected)" : string.Join(", ", _loadReport))}; types {string.Join("/", Types.Keys)}");
    }

    private static ScaleType? ParseType(string name, JsonElement e, ScaleType? baseline)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var t = baseline?.Clone() ?? new ScaleType();
        t.Name = name;
        if (e.TryGetProperty("free", out var fr) && (fr.ValueKind == JsonValueKind.True || fr.ValueKind == JsonValueKind.False)) t.Free = fr.GetBoolean();
        if (e.TryGetProperty("suffix", out var su) && su.ValueKind == JsonValueKind.String) t.Suffix = su.GetString() ?? "";
        if (e.TryGetProperty("default", out var de) && de.ValueKind == JsonValueKind.Number) t.Default = de.GetDouble();
        double[] fs = Doubles(e, "factors");
        if (fs.Length > 0) t.Factors = fs;
        double[] inc = Doubles(e, "increments");
        if (inc.Length > 0) t.Increments = inc;
        if (e.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Number) t.Min = mn.GetDouble();
        if (e.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Number) t.Max = mx.GetDouble();
        if (e.TryGetProperty("exp", out var ex)) t.Exp = Exponents.From(ex, t.Exp);
        return t;
    }

    private static double[] Doubles(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var a) || a.ValueKind != JsonValueKind.Array) return Array.Empty<double>();
        var l = new List<double>();
        foreach (var x in a.EnumerateArray()) if (x.ValueKind == JsonValueKind.Number) l.Add(x.GetDouble());
        return l.ToArray();
    }

    private static Def Build(Part full)
    {
        PartTemplate tpl = full.Template;
        double unit = 1;
        if (_entries!.TryGetValue(tpl.Id, out var entry))
        {
            var e = entry.json;
            if (e.TryGetProperty("unit", out var u) && u.ValueKind == JsonValueKind.Number && u.GetDouble() > 0) unit = u.GetDouble();
            string type = e.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String ? ty.GetString() ?? "auto" : "auto";
            if (type != "auto")
            {
                var baseType = Types.TryGetValue(type, out var bt) ? bt : Types["free"];
                var t = ParseType(type, e, baseType) ?? baseType.Clone();
                // an explicit exponent set in the entry is complete (global + type + part module already merged)
                if (!e.TryGetProperty("exp", out _)) t.Exp = Behaviour(full, t.Exp);
                if (t.Factors.Length > 0 && t.Increments.Length == 0) t.Increments = new double[t.Factors.Length];
                double def = e.TryGetProperty("default", out var dv) && dv.ValueKind == JsonValueKind.Number ? dv.GetDouble() : t.Default;
                string src = e.TryGetProperty("source", out var k) ? $"scale patch ({entry.file}: {k.GetString()})" : $"{entry.file}/tweakscale.json";
                return new Def { Type = t, Default = def > 0 ? def : t.Default, Unit = t.Suffix == "m" ? unit : 1, Source = src };
            }
        }
        return AutoDetect(full, unit);
    }

    /// <summary>
    /// Parts without a PartScale patch: PartScale's generic rules. A part with stack (non-surface) attach nodes and a
    /// known diameter scales as "stack" from that diameter; everything else scales freely by factor ("surface").
    /// </summary>
    private static Def AutoDetect(Part full, double unit)
    {
        bool stack = false;
        foreach (var c in full.Connectors)
        {
            if ((c.Flags & (Part.Connector.Flag.ToSurface | Part.Connector.Flag.FromSurface | Part.Connector.Flag.Internal)) == 0)
            {
                stack = true;
                break;
            }
        }
        double diameter = 0;
        try { diameter = full.Template.FindLargestDiameter(); } catch { }
        ScaleType t;
        double def;
        string why;
        if (stack && diameter > 0.01)
        {
            t = Types.TryGetValue("stack", out var st) ? st.Clone() : new ScaleType();
            def = diameter / unit;
            why = $"auto: stack part, {diameter:0.###} m";
        }
        else
        {
            t = Types.TryGetValue("surface", out var su) ? su.Clone() : new ScaleType { Name = "surface", Suffix = "", Default = 1 };
            def = t.Default > 0 ? t.Default : 1;
            unit = 1;
            why = stack ? "auto: stack part without a diameter" : "auto: surface-attached part";
        }
        t.Exp = Behaviour(full, MergeExp(_globalExp, t.Exp, t.Name));
        return new Def { Type = t, Default = def, Unit = unit, Source = why };
    }

    private static Exponents MergeExp(Exponents global, Exponents type, string typeName)
    {
        var x = global.Clone();
        if (typeName.EndsWith("square", StringComparison.OrdinalIgnoreCase)) x.Mass = type.Mass;
        return x;
    }

    /// <summary>PartScale's behaviours (TWEAKSCALEBEHAVIOR Engine / SRB / Decoupler) picked from the part's modules.</summary>
    private static bool HasSolid(Part full)
    {
        foreach (Rocket r in full.SubtreeModules.Get<Rocket>())
            foreach (RocketCore c in r.Cores) if (c is SolidMotor) return true;
        return false;
    }

    private static Exponents Behaviour(Part full, Exponents exp)
    {
        var x = exp.Clone();
        try
        {
            var mods = full.SubtreeModules;
            bool solid = HasSolid(full);
            bool engine = mods.Get<EngineController>().Length > 0 || solid;
            bool decoupler = mods.Get<Decoupler>().Length > 0;
            bool tanks = mods.Get<Tank>().Length > 0;
            if (solid) x.Thrust = 3;
            if (engine) x.Mass = 2.5;
            else if (decoupler && !tanks) x.Mass = 2;
        }
        catch
        {
        }
        return x;
    }

    // ------------------------------------------------------------------------------------------------ physics hooks

    public static bool Hooked { get; private set; }
    public static bool UiHooked { get; private set; }

    public static void Apply(Harmony harmony)
    {
        int ok = 0, want = 0;
        bool P(Type type, string method, string? prefix = null, string? postfix = null, string? finalizer = null)
        {
            want++;
            try
            {
                MethodInfo? m = AccessTools.Method(type, method);
                if (m == null)
                {
                    Log.Warn($"PartScale: {type.Name}.{method} not found - that part of PartScale is off");
                    return false;
                }
                harmony.Patch(m,
                    prefix: prefix != null ? new HarmonyMethod(typeof(PartScale), prefix) : null,
                    postfix: postfix != null ? new HarmonyMethod(typeof(PartScale), postfix) : null,
                    finalizer: finalizer != null ? new HarmonyMethod(typeof(PartScale), finalizer) : null);
                ok++;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error($"PartScale: hooking {type.Name}.{method} failed", ex);
                return false;
            }
        }

        bool mass = P(typeof(InertMass), "SetScale", postfix: nameof(InertMassPostfix));
        P(typeof(Tank), "SetScale", postfix: nameof(TankPostfix));
        P(typeof(DeLavalNozzle), "SetScale", postfix: nameof(NozzlePostfix));
        P(typeof(Decoupler), "SetScale", postfix: nameof(DecouplerPostfix));
        P(typeof(Part), "RefreshScale", postfix: nameof(RefreshScalePostfix));
        P(typeof(Part), "RefreshScaleAndReposition", postfix: nameof(RepositionPostfix));
        P(typeof(VehicleEditor), "ScaleBoundsFor", postfix: nameof(ScaleBoundsPostfix));
        bool a = P(typeof(VehicleEditor), "DrawPartUi", prefix: nameof(DrawPartUiPrefix), postfix: nameof(DrawPartUiPostfix));
        bool b = P(typeof(ConsoleStyle), "PushWidgetStyle", postfix: nameof(PushWidgetStylePostfix));
        Hooked = mass;
        UiHooked = a && b;
        Log.Info($"PartScale: {ok}/{want} hooks (physics {(Hooked ? "on" : "OFF")}, VAB menu {(UiHooked ? "on" : "OFF")})");
    }

    private static double Pow(double s, double e) => Math.Pow(s, e);

    private static void InertMassPostfix(InertMass __instance, ref ScaleFactors scale)
    {
        try
        {
            if (scale.IsIdentity || __instance.Parent == null) return;
            double f = Pow(scale.Scale, For(__instance.Parent).Type.Exp.Mass - 3);
            if (Math.Abs(f - 1) < 1e-9) return;
            var mp = __instance.MassPropertiesAsmb;
            __instance.MassPropertiesAsmb = new OffsetMassProperties
            {
                Offset = mp.Offset,
                Props = new MassProperties { Mass = mp.Props.Mass * (float)f, Inertia = mp.Props.Inertia.Scale((float)f) },
            };
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale mass: {ex.Message}");
        }
    }

    private static void TankPostfix(Tank __instance, ref ScaleFactors scale)
    {
        try
        {
            if (scale.IsIdentity || __instance.Parent == null) return;
            double f = Pow(scale.Scale, For(__instance.Parent).Type.Exp.Resources - 3);
            if (Math.Abs(f - 1) > 1e-9) __instance.StorageVolume *= (float)f;
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale tank: {ex.Message}");
        }
    }

    /// <summary>KSA thrust follows the throat area (s^2); PartScale's is s^2.5 (engines, RCS): widen both areas.</summary>
    private static void NozzlePostfix(DeLavalNozzle __instance, ref ScaleFactors scale)
    {
        try
        {
            if (scale.IsIdentity || __instance.Parent == null) return;
            var d = For(__instance.Parent);
            var mods = __instance.Parent.FullPart.SubtreeModules;
            bool rcs = mods.Get<EngineController>().Length == 0 && mods.Get<ThrusterController>().Length > 0;
            double f = Pow(scale.Scale, (rcs ? d.Type.Exp.Rcs : d.Type.Exp.Thrust) - 2);
            if (Math.Abs(f - 1) < 1e-9) return;
            __instance.Config.ExitArea *= (float)f;
            __instance.Config.ThroatArea *= (float)f;
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale nozzle: {ex.Message}");
        }
    }

    private static void DecouplerPostfix(Decoupler __instance, ref ScaleFactors scale)
    {
        try
        {
            if (scale.IsIdentity || __instance.Parent == null) return;
            double f = Pow(scale.Scale, For(__instance.Parent).Type.Exp.Decoupler - 2);
            if (Math.Abs(f - 1) > 1e-9) __instance.Force *= (float)f;
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale decoupler: {ex.Message}");
        }
    }

    // modules KSA does not rescale: authored values kept per instance
    private sealed class Base { public float Value; }
    private static readonly ConditionalWeakTable<object, Base> Authored = new();

    private static float AuthoredValue(object module, float current) => Authored.GetValue(module, _ => new Base { Value = current }).Value;

    /// <summary>Batteries (s^3), solar panels (s^2), generators (s^3) of this part (subparts get their own call).</summary>
    private static void RefreshScalePostfix(Part __instance)
    {
        try
        {
            double s = Of(__instance);
            var exp = For(__instance).Type.Exp;
            foreach (Battery b in __instance.Modules.Get<Battery>())
            {
                float a = AuthoredValue(b, b.MaximumCapacity.Value());
                b.MaximumCapacity = new Joules(a * (float)Pow(s, exp.Battery));
            }
            foreach (SolarPanel p in __instance.Modules.Get<SolarPanel>())
            {
                float a = AuthoredValue(p, p.Produced.Value());
                p.Produced = new Watts(a * (float)Pow(s, exp.Solar));
            }
            foreach (Generator g in __instance.Modules.Get<Generator>())
            {
                float a = AuthoredValue(g, g.Produced.Value());
                g.Produced = new Watts(a * (float)Pow(s, exp.Generator));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale modules: {ex.Message}");
        }
    }

    /// <summary>Editor rescale (gizmo or menu): engine flow limits follow the new nozzles.</summary>
    private static void RepositionPostfix(Part __instance)
    {
        try
        {
            foreach (Rocket r in __instance.FullPart.SubtreeModules.Get<Rocket>())
            {
                foreach (RocketCore c in r.Cores)   // KSA 6067: max flow lives on each core
                {
                    if (c is SolidMotor) continue;
                    c.RefreshMaxMassFlowRate(c.ComputeConditions(1f));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale flow: {ex.Message}");
        }
    }

    /// <summary>The native scale gizmo gets PartScale's range (0.5-2 in stock KSA).</summary>
    private static void ScaleBoundsPostfix(Part part, ref ValueTuple<double, double> __result)
    {
        try
        {
            if (part == null || part.IsSubPart) return;
            var d = For(part);
            __result = (d.MinValue / d.Default, d.MaxValue / d.Default);
        }
        catch
        {
        }
    }

    // ------------------------------------------------------------------------------------------------ VAB menu

    private static Part? _menuPart;
    private static VehicleEditor? _menuEditor;
    private static bool _menuDrawn;
    public static bool ChainScaling;

    private static void DrawPartUiPrefix(VehicleEditor __instance, int index)
    {
        _menuPart = null;
        _menuDrawn = false;
        try
        {
            if (index >= 0 && index < __instance.PartMenus.Count)
            {
                _menuPart = __instance.PartMenus[index].Part;
                _menuEditor = __instance;
            }
        }
        catch
        {
        }
    }

    private static void DrawPartUiPostfix()
    {
        _menuPart = null;
        _menuEditor = null;
    }

    /// <summary>First widget-style push inside the part window = top of its body, where the old part format shows PartScale.</summary>
    private static void PushWidgetStylePostfix()
    {
        if (_menuPart == null || _menuDrawn) return;
        _menuDrawn = true;
        try
        {
            DrawMenu(_menuEditor!, _menuPart);
        }
        catch (Exception ex)
        {
            Log.Debug($"PartScale menu: {ex.Message}");
        }
    }

    private static bool Editable(VehicleEditor editor)
    {
        // VAB only: a vehicle that already flew is not re-scaled
        var v = editor.ExistingVehicle;
        return v == null || !v.HasLaunched;
    }

    private static void DrawMenu(VehicleEditor editor, Part part)
    {
        if (part.IsSubPart) return;
        var d = For(part);
        double s = Of(part);
        double value = s * d.Default;
        ImGui.SeparatorText("PartScale");
        ImGui.PushID("kj_tweakscale");
        bool enabled = Editable(editor);
        if (!enabled) ImGui.BeginDisabled();

        double[] fs = d.Type.Factors;
        double want = value;
        // "<" and ">" jump along the scale list (the old part format PartScale's buttons)
        if (ImGui.ArrowButton("##prev", ImGuiDir.Left))
        {
            double prev = double.NaN;
            foreach (double f in fs) if (f < value - 1e-6 * Math.Max(1, value)) prev = f;
            if (!double.IsNaN(prev)) want = prev;
        }
        ImGui.SameLine();
        float w = 200f * ImGuiHelper.InterfaceScale;
        ImGui.SetNextItemWidth(w);
        if (d.Type.Free && fs.Length >= 2)
        {
            // fine slider inside the current interval of the list, snapped to its increment
            int i = Interval(fs, value);
            double lo = fs[i], hi = fs[i + 1];
            double inc = i < d.Type.Increments.Length ? d.Type.Increments[i] : (hi - lo) / 50;
            float v = (float)value;
            if (ImGui.SliderFloat("##scale", ref v, (float)lo, (float)hi, Gui.Esc(d.Format(value)), ImGuiSliderFlags.AlwaysClamp))
            {
                double nv = v;
                if (inc > 0) nv = lo + Math.Round((nv - lo) / inc) * inc;
                want = Math.Clamp(nv, lo, hi);
            }
        }
        else
        {
            if (ImGui.BeginCombo("##scale", Gui.Esc(d.Format(value))))
            {
                foreach (double f in fs)
                    if (ImGui.Selectable(Gui.Esc(d.Format(f)), Math.Abs(f - value) < 1e-6 * Math.Max(1, f))) want = f;
                ImGui.EndCombo();
            }
        }
        ImGui.SameLine();
        if (ImGui.ArrowButton("##next", ImGuiDir.Right))
        {
            foreach (double f in fs)
            {
                if (f > value + 1e-6 * Math.Max(1, value))
                {
                    want = f;
                    break;
                }
            }
        }
        if (d.Type.Free && fs.Length >= 2)
        {
            ImGui.SameLine();
            if (ImGui.BeginCombo("##presets", "", ImGuiComboFlags.NoPreview))
            {
                foreach (double f in fs)
                    if (ImGui.Selectable(Gui.Esc(d.Format(f)), Math.Abs(f - value) < 1e-6 * Math.Max(1, f))) want = f;
                ImGui.EndCombo();
            }
        }

        ImGui.Checkbox("Scale attached parts (chain)", ref ChainScaling);
        if (ImGui.IsItemHovered()) Gui.SetTooltip("PartScale chain scaling: parts attached below this one are resized by the same ratio.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reset")) want = d.Default;
        if (!enabled)
        {
            ImGui.EndDisabled();
            Gui.TextColored(Gui.Muted, "Scale can only be changed in the VAB before launch.");
        }

        // what the scale does to this part (PartScale shows the same in old part menu)
        var e = d.Type.Exp;
        Gui.TextColored(Gui.Muted, $"{d.Format(value)} of {d.Format(d.Default)}  ({d.Type.Name}, {d.Source})");
        if (Math.Abs(s - 1) > 1e-6)
        {
            string line = $"mass x{Pow(s, e.Mass):0.00}";
            var mods = part.SubtreeModules;
            if (mods.Get<Tank>().Length > 0) line += $"  fuel x{Pow(s, e.Resources):0.00}";
            if (mods.Get<EngineController>().Length > 0) line += $"  thrust x{Pow(s, HasSolid(part) ? 2 : e.Thrust):0.00}";
            else if (mods.Get<ThrusterController>().Length > 0) line += $"  RCS x{Pow(s, e.Rcs):0.00}";
            if (mods.Get<Battery>().Length > 0) line += $"  battery x{Pow(s, e.Battery):0.00}";
            if (mods.Get<SolarPanel>().Length > 0) line += $"  solar x{Pow(s, e.Solar):0.00}";
            Gui.TextColored(Gui.Cyan, line);
        }
        try { Gui.TextColored(Gui.Muted, $"dry mass {part.ComputeSubtreeInertMass() / 1000.0:0.###} t"); } catch { }
        ImGui.PopID();

        if (enabled && Math.Abs(want - value) > 1e-9 * Math.Max(1, value))
        {
            want = Math.Clamp(want, d.MinValue, d.MaxValue);
            SetScale(part, want / d.Default, ChainScaling);
        }
    }

    private static int Interval(double[] fs, double v)
    {
        int n = fs.Length;
        if (v <= fs[0]) return 0;
        for (int i = 0; i < n - 1; i++)
            if (v < fs[i + 1] - 1e-9 * Math.Max(1, v)) return i;
        return n - 2;
    }

    /// <summary>Rescales a part (and its symmetry counterparts, and attached parts when chaining) as the VAB gizmo does.</summary>
    public static void SetScale(Part part, double newScale, bool chain)
    {
        if (!(newScale > 1e-4) || !double.IsFinite(newScale)) return;
        double ratio = newScale / Of(part);
        var targets = new List<Part> { part };
        if (part.SymmetryLink is Part.SymmetryLinkData link && link.Symmetries != null)
        {
            foreach (var sym in link.Symmetries)
                foreach (Part p in sym.Parts)
                    if (p != null && !targets.Contains(p)) targets.Add(p);
        }
        var done = new HashSet<Part>();
        foreach (Part p in targets) Rescale(p, newScale, ratio, chain, done);

        PartTree? tree = part.Tree;
        if (tree == null) return;
        try
        {
            bool tanks = false;
            foreach (Part p in done) tanks |= p.RefreshTankContents();
            tree.RefreshStaticMass();
            if (tanks) AccessTools.Method(typeof(PartTree), "RecreateResourceManagers")?.Invoke(tree, null);
            tree.RecomputeAllDerivedData();
            tree.PerformanceSequences.SetDirty();
            FillBatteries(tree, done);
        }
        catch (Exception ex)
        {
            Log.Warn($"PartScale: refresh after rescale failed: {ex.Message}");
        }
    }

    private static void Rescale(Part p, double scale, double ratio, bool chain, HashSet<Part> done)
    {
        if (!done.Add(p)) return;
        p.Scale = new double3(scale, scale, scale);
        p.RefreshScaleAndReposition();
        if (!chain) return;
        foreach (Part child in p.TreeChildren.ToArray())
        {
            if (done.Contains(child)) continue;
            double cs = Of(child) * ratio;
            var cd = For(child);
            cs = Math.Clamp(cs, cd.MinValue / cd.Default, cd.MaxValue / cd.Default);
            Rescale(child, cs, ratio, chain, done);
        }
    }

    /// <summary>A VAB battery starts full: keep it full at its new capacity.</summary>
    private static void FillBatteries(PartTree tree, HashSet<Part> parts)
    {
        try
        {
            foreach (Part p in parts)
            {
                foreach (Battery b in p.SubtreeModules.Get<Battery>())
                {
                    var r = tree.Batteries.GetModuleAndAllMutableStatesForInitializationByIdx(b.StatesIdx);
                    r.State.Charge = b.MaximumCapacity;
                }
            }
        }
        catch
        {
        }
    }

    // ------------------------------------------------------------------------------------------------ self-test

    /// <summary>
    /// Development check (file "tweakscaletest" next to the DLL): builds every part at scale 1 and 2 and logs how
    /// mass, tank volume, nozzle throat (thrust), batteries and solar output changed against the expected exponents.
    /// </summary>
    public static void SelfTest()
    {
        int n = 0, bad = 0;
        var sb = new System.Text.StringBuilder();
        if (AccessTools.Field(typeof(ModLibrary), "AllParts")?.GetValue(null) is not SerializedCollection<PartTemplate> all) return;
        foreach (PartTemplate tpl in all.GetList())
        {
            if (tpl.IsSubPart || tpl.IsHidden) continue;
            PartTree? tree = null;
            try
            {
                var part = new Part(tpl.Id, tpl);
                tree = part.CreateOwnTree();
                var m1 = Measure(part);
                var d = For(part);
                part.Scale = new double3(2, 2, 2);
                part.RefreshScaleAndReposition();
                tree.RefreshStaticMass();
                var m2 = Measure(part);
                var e = d.Type.Exp;
                bool solid = HasSolid(part);
                string Chk(string what, double a, double b, double exp)
                {
                    if (!(a > 0)) return "";
                    double got = Math.Log(b / a, 2);
                    bool ok = Math.Abs(got - exp) < 0.02;
                    if (!ok) bad++;
                    return $" {what} 2^{got:0.00}{(ok ? "" : $" (want {exp:0.##})")}";
                }
                string line = $"{tpl.Id}: {d.Type.Name} {d.Format(d.Default)} [{d.Source}]"
                    + Chk("mass", m1.mass, m2.mass, e.Mass)
                    + Chk("tanks", m1.tank, m2.tank, e.Resources)
                    + Chk("throat", m1.throat, m2.throat, solid ? 2 : m1.rcs ? e.Rcs : e.Thrust)
                    + Chk("battery", m1.battery, m2.battery, e.Battery)
                    + Chk("solar", m1.solar, m2.solar, e.Solar);
                sb.AppendLine(line);
                n++;
            }
            catch (Exception ex)
            {
                sb.AppendLine($"{tpl.Id}: FAILED {ex.GetType().Name}: {ex.Message}");
                bad++;
            }
            finally
            {
                try { tree?.Dispose(); } catch { }
            }
        }
        try { File.WriteAllText(Path.Combine(Log.Folder, "tweakscale_selftest.txt"), sb.ToString()); } catch { }
        Log.Info($"TWEAKSCALE SELFTEST: {n} parts scaled x2, {bad} mismatches (logs/tweakscale_selftest.txt)");
    }

    private static (double mass, double tank, double throat, bool rcs, double battery, double solar) Measure(Part part)
    {
        var mods = part.SubtreeModules;
        double tank = 0, throat = 0, battery = 0, solar = 0;
        foreach (Tank t in mods.Get<Tank>()) tank += t.StorageVolume;
        foreach (RocketNozzle z in mods.Get<RocketNozzle>()) if (z is DeLavalNozzle dl) throat += dl.Config.ThroatArea;
        foreach (Battery b in mods.Get<Battery>()) battery += b.MaximumCapacity.Value();
        foreach (SolarPanel p in mods.Get<SolarPanel>()) solar += p.Produced.Value();
        bool rcs = mods.Get<EngineController>().Length == 0 && mods.Get<ThrusterController>().Length > 0;
        return (part.ComputeSubtreeInertMass(), tank, throat, rcs, battery, solar);
    }
}
