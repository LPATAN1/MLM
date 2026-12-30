using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Serialization;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static class StarbasePad
{
    public const string LandmarkId = "Starbase OLM A";
    // where KSA has it (the real Pad 1), and the trench running north-south
    private const double StockLat = 25.996143841726674, StockLon = -97.15441574026951;

    /// <summary>The launch site where it really is (StarbaseRealPlace, 12-17): our pad on the real Pad 2, turned as the real one
    /// (Parts/Terrain/SiteReal.txt, tools/starbase/trench2.py: lat lon turn lat2 lon2). Read once: the terrain is cut at load.</summary>
    private static readonly Lazy<double[]?> Real = new(() =>
    {
        try
        {
            var sc = Config.Current.Starship;
            string file = Path.Combine(TerrainDir, "SiteReal.txt");
            if (!sc.StarbaseSite || !sc.StarbaseRealPlace || !sc.StarbasePadInTrench || !File.Exists(file)) return null;
            double[] v = Array.ConvertAll(File.ReadAllText(file).Split(' ', StringSplitOptions.RemoveEmptyEntries), t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            return v.Length == 6 ? v : null;
        }
        catch (Exception ex) { Log.Warn($"starbase pad: real place not read: {ex.Message}"); return null; }
    });
    private static string TerrainDir => Path.Combine(Path.GetDirectoryName(typeof(StarbasePad).Assembly.Location) ?? ".", "Parts", "Terrain");
    public static double SiteLat => Real.Value?[0] ?? StockLat;
    public static double SiteLon => Real.Value?[1] ?? StockLon;
    /// <summary>Turn of the pad and the site from the north-south trench, east towards north (rad).</summary>
    private static double SiteTurn => Real.Value?[2] ?? 0;

    // ---- the two pads: 0 = Pad 2 (the landmark, the first one), 1 = Pad 1 (real place only)
    public static int PadCount => Real.Value != null ? 2 : 1;
    public static (double lat, double lon) PadLatLon(int pad) => pad == 1 && Real.Value is { } v ? (v[3], v[4]) : (SiteLat, SiteLon);
    private static double PadTurn(int pad) => pad == 1 && Real.Value is { } v ? v[5] : SiteTurn;
    /// <summary>The pad the tree being launched goes to (-1: by its place).</summary>
    public static int PendingPad = -1;

    public static int PadAt(double lat, double lon)
    {
        for (int i = 0; i < PadCount; i++)
        {
            var (a, o) = PadLatLon(i);
            double n = (lat - a) * 111_195, e = (lon - o) * 111_195 * Math.Cos(a * Math.PI / 180);
            if (n * n + e * e < 100 * 100) return i;
        }
        return -1;
    }

    /// <summary>The pad this vehicle stands on or over (within 100 m, low), -1 none.</summary>
    public static int PadOf(Vehicle v)
    {
        if (v.Parent is not Celestial c || c.Id != "Earth") return -1;
        if (GroundCrew.GroundHold.Is(v)) return GroundCrew.GroundOps.PadOf(v);          // on a stand beside the pad: not on it
        double3 p = v.GetPositionCci();
        if (p.Length() - c.MeanRadius > 1000) return -1;
        double3 d = p.Transform(c.GetCci2Ccf()).Normalized();
        for (int i = 0; i < PadCount; i++)
        {
            var (a, o) = PadLatLon(i);
            if ((d - c.GetDirCcfFromLatLon(a, o)).Length() * c.MeanRadius < 100) return i;
        }
        return -1;
    }

    /// <summary>At the real place the pad touches no ground at all (the pit is wider and deeper than its collision boxes): it is anchored
    /// as placed. Resting on one buried corner of its berm it stood 0.1 deg askew and the ground kept pushing it (12-17).</summary>
    public static bool FreeStanding(Vehicle v)
    {
        return Real.Value != null && PadOf(v) >= 0;
    }

    /// <summary>Where the mount of a pad stands, in the site's frame (its height left out).</summary>
    public static GroundCrew.GPose Home(int pad)
    {
        var (la, lo) = PadLatLon(pad);
        Celestial c = GroundCrew.GroundSite.Earth!;
        GroundCrew.GPose p = GroundCrew.GroundSite.Read(c.GetDirCcfFromLatLon(la, lo) * GroundCrew.GroundSite.Radius, new double3(0, 0, 1));
        return new GroundCrew.GPose(p.E, p.N, 0, PadTurn(pad));
    }

    /// <summary>The pad a mount belongs to and has left: known by the way it faces (the two differ by 67 deg), for it may stand nearer to the other's pit. -1: it is in its place (to 0.25 m), or
    /// it is none of them, set down by hand somewhere else.</summary>
    internal static int Astray(GroundCrew.GPose here, GroundCrew.GPose a, GroundCrew.GPose b)
    {
        for (int i = 0; i < 2; i++)
        {
            GroundCrew.GPose h = i == 0 ? a : b;
            if (Math.Abs(Math.IEEERemainder(here.H - h.H, 2 * Math.PI)) > 3 * Math.PI / 180) continue;
            double off = Math.Sqrt((here.E - h.E) * (here.E - h.E) + (here.N - h.N) * (here.N - h.N));
            return off is > 0.25 and < 1500 ? i : -1;
        }
        return -1;
    }

    /// <summary>Distance from the planet's centre at which this vehicle's centre of mass puts the mount's ground plane on the ground (NaN
    /// unknown). With nothing under it the pad fell 0.4 m before it was anchored, and the grass covered its corners (12-17).</summary>
    public static double StandingRadius(Vehicle v, Part mount)
    {
        double ground = (mount.PositionVehicleAsmb + new double3(GroundX, 0, 0).Transform(mount.Asmb2VehicleAsmb)).X, r = GroundRadius(v) + v.CenterOfMassAsmb.X - ground;
        return double.IsFinite(r) ? r : double.NaN;
    }

    /// <summary>The ground's radius beside the pit of the pad a vehicle stands on.</summary>
    public static double GroundRadius(Vehicle v)
    {
        return v.Parent is Celestial c ? GroundRadius(c, Math.Max(PadOf(v), 0)) : double.NaN;
    }

    public static double GroundRadius(Celestial c, int pad)
    {
        var (pla, plo) = PadLatLon(pad);
        double3 up = c.GetDirCcfFromLatLon(pla, plo), east = double3.Cross(double3.UnitZ, up).Normalized(), north = double3.Cross(up, east);
        double h = double.NegativeInfinity;                               // beside the pit, as the scenery is drawn (DrawSite)
        double ct = Math.Cos(PadTurn(pad)), st = Math.Sin(PadTurn(pad));
        double3 e = east * ct + north * st, n = north * ct - east * st;
        foreach (double3 d in new[] { e, n, -e, -n })
            h = Math.Max(h, c.GetTerrainHeightFromDirCcf((up * c.MeanRadius + d * 75).Normalized()));
        return double.IsFinite(h) ? c.MeanRadius + h : double.NaN;
    }

    /// <summary>The landmark (launch menu, plants kept off, scenery) and KSA's flat ground go where the site is.</summary>
    private static void MoveTo(LocationReference loc)
    {
        loc.Latitude.Radians = SiteLat * Math.PI / 180; loc.Latitude.OnDataLoad(KSA.Mod.Empty);
        loc.Longitude.Radians = SiteLon * Math.PI / 180; loc.Longitude.OnDataLoad(KSA.Mod.Empty);
        double a = loc.Latitude.GetRadians(), o = loc.Longitude.GetRadians();
        AccessTools.PropertySetter(typeof(LocationReference), nameof(LocationReference.ForwardCcf))
            .Invoke(loc, new object[] { double3.Normalize(new double3(Math.Cos(a) * Math.Cos(o), Math.Cos(a) * Math.Sin(o), Math.Sin(a))) });
    }
    private const string StockDecal = "LaunchSite_Starbase-OLM-A";
    private const string MountPrefix = "KJGSE_PAD";

    /// <summary>OLM_B2 part frame (x up): ground level = the tower base (BaseNode -3.90; berm faces -4.2 sit 0.25 m under).</summary>
    public const double GroundX = -3.95;

    // keep in step with tools/f3gse/trench_decal.py
    private const double DecalRadius = 64, DecalAmplitude = 24;

    /// <summary>Part tree being launched (set by the launch menu / LegTest just before KSA places it).</summary>
    public static PartTree? Pending;

    public static void Apply(Harmony harmony)
    {
        // Earth's XML is read before mods are patched: the decal joins the loaded modifiers just before the terrain
        // renderer data is built from them (also what the CPU terrain height / collisions read)
        // KSA 6067: the terrain moved into CelestialTerrain (one per body, holding its template)
        Patch(harmony, "CelestialTerrain.SetupModifierRenderData", AccessTools.Method(typeof(CelestialTerrain), "SetupModifierRenderData"),
            prefix: nameof(SetupPrefix));
        Patch(harmony, "LocationReference.UpdateStaticObjectRenderData", AccessTools.Method(typeof(LocationReference), "UpdateStaticObjectRenderData"),
            prefix: nameof(StaticRenderPrefix));
        Patch(harmony, "ConstraintSim.ResolveLaunchPads", AccessTools.Method(typeof(ConstraintSim), "ResolveLaunchPads"),
            postfix: nameof(LaunchPadsPostfix));
        Patch(harmony, "Vehicle.GetLaunchPadHeightAtDirCcf", AccessTools.Method(typeof(Vehicle), "GetLaunchPadHeightAtDirCcf"),
            postfix: nameof(PadHeightPostfix));
        Patch(harmony, "VehicleLaunchMenu.LaunchVehicle", AccessTools.Method(typeof(VehicleLaunchMenu), "LaunchVehicle"),
            prefix: nameof(LaunchMenuPrefix));
        Patch(harmony, "Vehicle.GetInitialKinematicStateForLocation", AccessTools.Method(typeof(Vehicle), nameof(Vehicle.GetInitialKinematicStateForLocation)),
            prefix: nameof(PlacePrefix), postfix: nameof(PlacePostfix));
    }

    private static void Patch(Harmony harmony, string what, System.Reflection.MethodInfo? m, string? prefix = null, string? postfix = null)
    {
        try
        {
            if (m == null) { Log.Warn($"starbase pad: {what} not found"); return; }
            harmony.Patch(m, prefix: prefix == null ? null : new HarmonyMethod(typeof(StarbasePad), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(StarbasePad), postfix));
        }
        catch (Exception ex)
        {
            Log.Error($"starbase pad: hook {what} failed", ex);
        }
    }

    private static bool Enabled => Config.Current.Starship.StarbasePadInTrench;

    // ---- terrain cut -------------------------------------------------------------------------------------------------

    private static bool _decalAdded;

    private static void SetupPrefix(CelestialTerrain __instance, CelestialTemplate ____template)
    {
        try
        {
            if (_decalAdded || !Enabled || ____template?.Id != "Earth" || __instance.ModifiersRenderData != null) return;
            TerrainReference? terrain = ____template.TerrainReference;
            if (terrain == null) return;
            _decalAdded = true;
            foreach (LocationReference l in ____template.Locations) if (IsSite(l)) { if (Real.Value != null) { MoveTo(l); Log.Info(FormattableString.Invariant($"starbase pad: site at its real place {SiteLat:0.00000},{SiteLon:0.00000}, turned {SiteTurn * 180 / Math.PI:0.0} deg")); } UseSite(l); }      // before the clutter takes its empty circles from it
            DecalModifierReference? stock = null;
            if (Config.Current.Starship.StarbaseSite)
                foreach (var mod in terrain.ProceduralModifiers.Modifiers)
                    if (mod is DecalModifierReference flat && flat.Key == StockDecal)
                    {
                        // KSA flattens 93 m round its pad and eases out to 300: the site reaches 560 m to the west
                        flat.Radius.Value = 1250;
                        flat.SmoothFactor.Value = 0.4;
                        if (Real.Value != null)
                        {
                            MoveTo(flat.Location);
                            AccessTools.Method(typeof(DecalModifierReference), "BuildFrame").Invoke(flat, null);
                        }
                        Log.Info("starbase pad: ground flattened out to 750 m for the launch site");
                        if (Real.Value != null) stock = flat;
                    }
            // the road to the factory and the factory's yard, level with the site (Ground/)
            if (stock != null && StaticObject.Find("KJGO_ROAD") != null)
            {
                AddFlat(terrain, stock, "KJ_ROAD_Flat", -1700, -450, 1200);
                // with Massey's: one wide disc for the factory, the road to the test site and the site itself
                if (Masseys) AddFlat(terrain, stock, "KJ_MASSEYS_Flat", MasseysFlat.E, MasseysFlat.N, MasseysFlat.R, SiteLevel, MasseysFlat.Smooth);
                else AddFlat(terrain, stock, "KJ_FACTORY_Flat", -2900, -1200, 1300);
                terrain.ProcessModifiers();
            }
            // the Gulf: Earth's own height map has the sea from 2.5 km east of the towers, but KSA's hills for grass lie on it out to 5.5 km (bench COAST). There it is water again.
            if (stock != null && Config.Current.Starship.StarbaseSea)
            {
                for (int i = 0; i < Sea.Length; i++) AddFlat(terrain, stock, $"KJ_SEA_{i + 1}", Sea[i].E, Sea[i].N, Sea[i].R, SeaBed, SeaShore);
                terrain.ProcessModifiers();
            }
            string dir = TerrainDir;
            if (Real.Value is { } rp)
            {
                AddTrench(terrain, Path.Combine(dir, "PadTrenchReal1.png"), "KJ_PAD_Trench", "KJ_PadTrenchHeight", SiteLat, SiteLon);
                if (StaticObject.Find(SiteObject) != null)
                    AddTrench(terrain, Path.Combine(dir, "PadTrenchReal2.png"), "KJ_PAD_Trench2", "KJ_PadTrenchHeight2", rp[3], rp[4]);
                // Massey's: its trench, ponds and the river's arm round it, one height map (tools/masseys/ground.py)
                string mt = Path.Combine(dir, "Masseys.txt");
                if (Masseys && File.Exists(mt))
                {
                    double[] v = Array.ConvertAll(File.ReadAllText(mt).Split(' ', StringSplitOptions.RemoveEmptyEntries), t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
                    AddTrench(terrain, Path.Combine(dir, "MasseysHeight.png"), "KJ_MASSEYS_Ground", "KJ_MasseysHeight", v[0], v[1], v[2], v[3]);
                }
                return;
            }
            AddTrench(terrain, Path.Combine(dir, "PadTrenchHeight.png"), "KJ_PAD_Trench", "KJ_PadTrenchHeight", SiteLat, SiteLon);
            // the site's second pad (scenery) has its own trench: tools/starbase/trench2.py
            string at = Path.Combine(dir, "PadTrench2.txt");
            if (Config.Current.Starship.StarbaseSite && File.Exists(at) && StaticObject.Find(SiteObject) != null)
            {
                string[] p = File.ReadAllText(at).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                AddTrench(terrain, Path.Combine(dir, "PadTrenchHeight2.png"), "KJ_PAD_Trench2", "KJ_PadTrenchHeight2", double.Parse(p[0], ci), double.Parse(p[1], ci));
            }
        }
        catch (Exception ex)
        {
            Log.Error("starbase pad: trench decal failed", ex);
        }
    }

    /// <summary>The sea bed's discs (m from Pad 2), how high it lies (m), and which part of each radius the shore takes.</summary>
    internal static readonly (double E, double N, double R)[] Sea = { (4500, 0, 2200), (4500, 2100, 2200), (4500, -1900, 2200) };
    internal const double SeaBed = -8, SeaShore = 0.35;

    /// <summary>The wide flat ground from the factory to Massey's, and the site's level (KSA's own disc has it as 65 "km").</summary>
    internal static readonly (double E, double N, double R, double Smooth) MasseysFlat = (-6000, -2900, 6800, 0.35);
    internal const double SiteLevel = 65;
    internal static bool Masseys => StaticObject.Find("KJMA_SLAB") != null && StaticObject.Find("KJMA_ROAD2") != null;

    /// <summary>One more disc of flat ground at the site's level: KSA's own one again, elsewhere (east and north of Pad 2, m).</summary>
    private static void AddFlat(TerrainReference terrain, DecalModifierReference like, string key, double east, double north, double radius, double level = double.NaN, double smooth = double.NaN)
    {
        try
        {
            var d = (DecalModifierReference)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(like, null)!;
            double a = SiteLat * Math.PI / 180, o = SiteLon * Math.PI / 180, r = 6371000;
            var at = new PoiReference();
            double lat = a + north / r, lon = o + east / (r * Math.Cos(a));
            foreach (var (x, v) in new[] { (at.Latitude, lat), (at.Longitude, lon) }) { x.Radians = v; x.OnDataLoad(KSA.Mod.Empty); }
            AccessTools.PropertySetter(typeof(LocationReference), nameof(LocationReference.ForwardCcf))
                .Invoke(at, new object[] { double3.Normalize(new double3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat))) });
            d.Poi = at;
            d.Key = key;
            d.Radius = new DoubleReference(radius);
            d.BiomeMask = uint.MaxValue;
            if (double.IsFinite(level)) d.AltitudeOffset = new DistanceReference(level, DistanceUnit.Kilometers);          // "km" as the stock 65: they are metres
            if (double.IsFinite(smooth)) d.SmoothFactor = new DoubleReference(smooth);
            // KSA has 16 texture slots for all of a planet's ground layers and Earth's stand full with ours (one too many: the game does not start, 12-27). A flat disc's amplitude is 0, its picture
            // counts for nothing: it takes no slot and reads the next layer's (the pads' trenches come after it)
            d.TextureReferences = new List<TextureReference>();
            AccessTools.Method(typeof(DecalModifierReference), "BuildFrame").Invoke(d, null);
            if (!d.IsValid()) { Log.Warn($"starbase pad: {key} is not valid - the ground stays as it is there"); return; }
            terrain.ProceduralModifiers.Modifiers.Add(d);
            Log.Info(FormattableString.Invariant($"starbase pad: {key}, flat ground {radius:0} m round E {east:0} N {north:0}{(level < 0 ? $", sea bed at {level:0} m" : "")}"));
        }
        catch (Exception ex) { Log.Error($"starbase pad: {key}", ex); }
    }

    private static void AddTrench(TerrainReference terrain, string file, string key, string map, double lat, double lon, double radius = DecalRadius, double amplitude = DecalAmplitude)
    {
        try
        {
            string png = file.Replace('\\', '/');
            if (!File.Exists(png)) { Log.Warn($"starbase pad: {png} missing - no trench cut"); return; }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            // after the stock flattening (Order 9999); every biome; flat amplitude curve; trench dug relative to it
            string xml = string.Format(inv, @"<Modifier Type=""Decal"" Key=""{4}"">
  <Amplitude Value=""{0}"" />
  <AmplitudeHeightCurve><SplinePoints>
    <SplinePoint><Key Value=""0.0"" /><Value Value=""1.0"" /><InTangent Value=""0.0"" /><OutTangent Value=""0.0"" /></SplinePoint>
    <SplinePoint><Key Value=""1.0"" /><Value Value=""1.0"" /><InTangent Value=""0.0"" /><OutTangent Value=""0.0"" /></SplinePoint>
  </SplinePoints></AmplitudeHeightCurve>
  <Order Value=""10000"" />
  <Radius Value=""{1}"" />
  <Rotation Degrees=""0"" />
  <Location Key=""{4}-At""><Latitude Degrees=""{2}"" /><Longitude Degrees=""{3}"" /></Location>
  <AltitudeOffset Km=""0"" />
  <SmoothFactor Value=""0.12"" />
  <Additive Value=""true"" />
  <HeightMap Ref=""{5}"" />
</Modifier>", amplitude, radius, lat, lon, key, map);
            var ser = new XmlSerializer(typeof(DecalModifierReference), new XmlRootAttribute("Modifier"));
            DecalModifierReference decal;
            using (var reader = new StringReader(xml)) decal = (DecalModifierReference)ser.Deserialize(reader)!;
            // KSA 6067: the decal names its height map by Ref; the texture asset is made here and resolved by hand
            var tex = new TextureReference { Id = map, LocalPath = png, Category = TextureCategory.TerrainHeight };
            tex.OnDataLoad(KSA.Mod.Empty);         // an absolute path: Path.Combine keeps it
            tex.Load();                            // the game's loaders already ran (CPU data: collisions, placement)
            decal.HeightMap ??= new DataReference<TextureReference> { Ref = map };
            decal.HeightMap.Value = tex;
            decal.OnDataLoad(KSA.Mod.Empty);
            if (decal.HeightMapTexture != null)
            {
                // ...and so did its binders: without this the GPU sampled black and sank the whole feathered disc 12 m
                // (KSA's own binder pass, run over this texture alone)
                List<IBinder> all;
                lock (ModLibrary.Binders)
                {
                    all = new List<IBinder>(ModLibrary.Binders);
                    ModLibrary.Binders.Clear();
                    ModLibrary.Binders.Add(decal.HeightMapTexture);
                }
                try { ModLibrary.Bind(Program.GetRenderer()); }
                finally
                {
                    lock (ModLibrary.Binders)
                    {
                        ModLibrary.Binders.Clear();
                        ModLibrary.Binders.AddRange(all);
                    }
                }
            }
            decal.BiomeMask = uint.MaxValue;
            if (!decal.IsValid()) { Log.Warn($"starbase pad: trench decal invalid - not added (key '{decal.Key}', type {decal.Type}, lat {decal.Location?.Latitude.Radians}, map {decal.HeightMapTexture != null})"); return; }
            terrain.ProceduralModifiers.Modifiers.Add(decal);
            terrain.ProcessModifiers();            // KSA 6067: rebuilds TerrainModifiers (enabled, sorted, derivative flags)
            Log.Info($"starbase pad: trench cut {key} added to Earth's terrain at {LandmarkId} ({terrain.TerrainModifiers.Count} modifiers)");
        }
        catch (Exception ex)
        {
            Log.Error("starbase pad: trench decal failed", ex);
        }
    }

    // ---- KSA's own pad at the site -----------------------------------------------------------------------------------

    private static bool IsSite(LocationReference? loc) => loc != null && loc.Key == LandmarkId;

    private static bool StaticRenderPrefix(LocationReference __instance, IViewport viewport, Celestial celestial, int frameIndex)
    {
        if (!(Enabled && IsSite(__instance))) return true;
        if (Config.Current.Starship.StarbaseSite) DrawSite(__instance, viewport, celestial, frameIndex);
        return false;
    }

    // ---- our launch site round the mount (tools/starbase): one static object, +X up, +Y east, +Z north -----------------

    private const string SiteObject = "KJSITE_Starbase";
    private static StaticObject? _site, _pad1;
    private static long _pad1At;
    private static bool _pad1Real;
    private static bool _siteAsked, _siteFailed;
    private static double _siteRadius = double.NaN, _siteRadiusAt = double.NaN;

    private static readonly AccessTools.FieldRef<LocationReference, StaticObject?>? SiteObjectRef = MakeSiteRef();
    private static AccessTools.FieldRef<LocationReference, StaticObject?>? MakeSiteRef()
    {
        try { return AccessTools.FieldRefAccess<LocationReference, StaticObject?>("_staticObject"); }
        catch { return null; }
    }

    /// <summary>The landmark's object is our site instead of KSA's round pad: its wide footprint keeps grass and trees off it
    /// (it has no colliders and no height of its own).</summary>
    private static void UseSite(LocationReference loc)
    {
        try
        {
            if (!Config.Current.Starship.StarbaseSite || SiteObjectRef == null) return;
            StaticObject? o = StaticObject.Find(SiteObject);
            if (o == null || ReferenceEquals(SiteObjectRef(loc), o)) return;
            SiteObjectRef(loc) = o;
            Log.Info($"starbase pad: launch site set on '{loc.Key}' (clear of plants out to {o.FootprintRadius + 50:0} m)");
        }
        catch (Exception ex) { Log.Warn($"starbase pad: launch site not set: {ex.Message}"); }
    }

    /// <summary>Distance from the planet's centre of the ground beside the cut: what the site, the road and the transporters stand on.</summary>
    internal static double SiteRadius(Celestial celestial)
    {
        double now = Environment.TickCount64 * 1e-3;
        if (!double.IsNaN(_siteRadius) && now - _siteRadiusAt <= 5) return _siteRadius;
        double3 up = celestial.GetDirCcfFromLatLon(SiteLat, SiteLon), east = double3.Cross(double3.UnitZ, up).Normalized(), north = double3.Cross(up, east);
        double ct = Math.Cos(SiteTurn), st = Math.Sin(SiteTurn);
        (east, north) = (east * ct + north * st, north * ct - east * st);
        double h = double.NegativeInfinity;
        foreach (double3 d in new[] { east, north, -east, -north })
            h = Math.Max(h, celestial.GetTerrainHeightFromDirCcf((up * celestial.MeanRadius + d * 75).Normalized()));
        if (double.IsNaN(_siteRadius) && double.IsFinite(h)) Log.Info(FormattableString.Invariant($"starbase pad: launch site drawn at {h:0.00} m of terrain height"));
        _siteRadius = celestial.MeanRadius + h;
        _siteRadiusAt = now;
        return _siteRadius;
    }

    private static void DrawSite(LocationReference loc, IViewport viewport, Celestial celestial, int frameIndex)
    {
        if (_siteFailed) return;
        try
        {
            if (!_siteAsked) { _siteAsked = true; _site = StaticObject.Find(SiteObject); Log.Info($"starbase pad: launch site {(_site != null ? "found" : "not in the pack")}"); UseSite(loc); }
            if (_site == null) return;
            Camera camera = viewport.GetCamera();
            doubleQuat ccf2Cce = celestial.GetCcf2Cce();
            double3 dir = loc.ForwardCcf.Transform(ccf2Cce);
            if (!camera.IsVisibleTo(dir, celestial)) return;
            loc.GetAxesCcf(out var up, out var east, out var north);
            double ct = Math.Cos(SiteTurn), st = Math.Sin(SiteTurn);          // the site turns with the pad
            (east, north) = (east * ct + north * st, north * ct - east * st);
            // the ground beside the cut, not the trench floor under the centre: the same flat the mount is placed on
            if (!double.IsFinite(SiteRadius(celestial))) return;
            double3 o = camera.EclToEgo(celestial.GetPositionEclFromCce(dir * _siteRadius));
            double3 u = up.Transform(ccf2Cce), e = east.Transform(ccf2Cce), n = north.Transform(ccf2Cce);
            var m = new double4x4(u.X, u.Y, u.Z, 0.0, e.X, e.Y, e.Z, 0.0, n.X, n.Y, n.Z, 0.0, o.X, o.Y, o.Z, 1.0);
            _site.UpdateRenderData(viewport, frameIndex, in m);
            // Pad 1's tower as scenery, only while no real one stands there
            if (Environment.TickCount64 - _pad1At > 500) { _pad1At = Environment.TickCount64; _pad1 ??= StaticObject.Find("KJSITE_Pad1"); _pad1Real = StarbaseTowers.At(1) != null; }
            if (!_pad1Real) _pad1?.UpdateRenderData(viewport, frameIndex, in m);
            GroundCrew.GroundOps.Draw(viewport, celestial, frameIndex);
            Starfactory.PlantOps.Draw(viewport, celestial, frameIndex);
        }
        catch (Exception ex)
        {
            _siteFailed = true;
            Log.Error("starbase pad: drawing the launch site failed, left out", ex);
        }
    }

    private static void LaunchPadsPostfix(object __result)
    {
        try
        {
            if (!Enabled || __result is not IList list) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var loc = Traverse.Create(list[i]).Field("Location").GetValue() as LocationReference;
                if (IsSite(loc)) list.RemoveAt(i);
            }
        }
        catch
        {
        }
    }

    private static void PadHeightPostfix(Celestial celestial, double3 dirCcf, ref double __result)
    {
        if (!Enabled || __result == 0) return;
        double3 site = celestial.GetDirCcfFromLatLon(SiteLat, SiteLon);
        if ((site - dirCcf).Length() * celestial.MeanRadius < 500) __result = 0;
    }

    // ---- placing the mount in the cut --------------------------------------------------------------------------------

    private static bool LaunchMenuPrefix(VehicleLaunchMenu __instance, PartTree partTree)
    {
        Pending = partTree;
        PendingPad = -1;
        try
        {
            bool mount = false;
            foreach (Part p in partTree.Parts) if (p.Template.Id.StartsWith(MountPrefix, StringComparison.Ordinal)) { mount = true; break; }
            if (!mount || Real.Value == null || !Enabled) return true;
            object? at = AccessTools.Field(typeof(VehicleLaunchMenu), "_selectedLocation").GetValue(__instance);       // (a struct: not as a patch argument)
            string key = at == null ? "" : AccessTools.Method(at.GetType(), "GetKey")?.Invoke(at, null)?.ToString() ?? "";
            if (key != LandmarkId) { Log.Info($"starbase towers: launch at '{key}', not ours"); return true; }
            int pad = StarbaseTowers.ForLaunch(out string why);
            if (pad >= 0) { PendingPad = pad; return true; }
            Pending = null;
            Log.Warn($"starbase towers: launch refused, both pads taken. {why}");
            UI.MainWindow.Notify($"Both Starbase pads are taken. {why}");
            return false;
        }
        catch (Exception ex) { Log.Warn($"starbase towers: pad not chosen: {ex.Message}"); return true; }
    }

    private static double _yaw;

    private static void PlacePostfix(ref Vehicle.InitialKinematicState __result)
    {
        double yaw = _yaw;
        _yaw = 0;
        if (yaw == 0) return;
        try
        {
            doubleQuat r = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), yaw);
            __result.Body2Cce = __result.Body2Cce * r;
            __result.BodyRates = __result.BodyRates.Transform(r.Inverse());
        }
        catch (Exception ex)
        {
            Log.Error("starbase pad: turning the vehicle failed", ex);
        }
    }

    private static void PlacePrefix(Celestial celestial, ref double latitude, ref double longitude, ref double3 boundsMinAsmb, double3 centerMassAsmb)
    {
        PartTree? tree = Pending;
        int wanted = PendingPad;
        Pending = null;
        PendingPad = -1;
        _yaw = 0;
        try
        {
            if (!Enabled || tree == null || celestial.Id != "Earth") return;
            double r = celestial.MeanRadius;
            double3 site = celestial.GetDirCcfFromLatLon(SiteLat, SiteLon);
            if ((celestial.GetDirCcfFromLatLon(latitude, longitude) - site).Length() * r > 500) return;
            int pad = wanted >= 0 ? wanted : Math.Max(PadAt(latitude, longitude), 0);
            var (padLat, padLon) = PadLatLon(pad);
            Part? mount = null;
            foreach (Part p in tree.Parts)
                if (p.Template.Id.StartsWith(MountPrefix, StringComparison.Ordinal)) { mount = p; break; }
            if (mount == null) return;
            doubleQuat q = mount.Asmb2VehicleAsmb;
            double3 up = new double3(1, 0, 0).Transform(q);
            double3 east = new double3(0, 1, 0).Transform(q);
            if (up.X < 0.999)
                Log.Warn($"starbase pad: {mount.Template.Id} is tilted in the vehicle (up {up}) - the trench cut is for an upright mount");
            // the cut runs north-south: a mount turned about the vehicle's up axis (PADB: 35 deg) turns the whole
            // vehicle back by its yaw (assembly Y = east, Z = north) - postfix on the returned body orientation
            double yaw = System.Math.Atan2(east.Z, east.Y);
            _yaw = PadTurn(pad) - yaw;
            if (System.Math.Abs(_yaw) < 1e-4) _yaw = 0;
            double3 ground = mount.PositionVehicleAsmb + new double3(GroundX, 0, 0).Transform(q);
            // KSA rests boundsMin.X on the ground: the mount's ground plane instead of the trench floor
            // (relative: LegTest lowers boundsMin to release from a height)
            double buried = ground.X - tree.ComputeBoundingBoxAsmb().Min.X;
            boundsMinAsmb.X += buried;
            // KSA puts the centre of mass over the site (assembly Y = east, Z = north): move it so the mount is there
            double oy = centerMassAsmb.Y - ground.Y, oz = centerMassAsmb.Z - ground.Z;
            double cy = System.Math.Cos(_yaw), sy = System.Math.Sin(_yaw);
            double dEast = oy * cy - oz * sy, dNorth = oy * sy + oz * cy;
            latitude = padLat + dNorth / r * 180 / System.Math.PI;
            longitude = padLon + dEast / (r * System.Math.Cos(padLat * System.Math.PI / 180)) * 180 / System.Math.PI;
            Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"starbase pad: {mount.Template.Id} placed in the trench cut of {(pad == 0 ? "Pad 2" : "Pad 1")} ({buried:0.0} m below ground, mass centre {dEast:0.0} m E {dNorth:0.0} m N of the mount, vehicle turned {_yaw * 180 / System.Math.PI:0.0} deg)"));
        }
        catch (Exception ex)
        {
            Log.Error("starbase pad: placement failed", ex);
        }
    }
}
