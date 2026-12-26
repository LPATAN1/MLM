using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KittenJeb.Core.Crafts;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Econ;

/// <summary>
/// What the re-entries leave on each ship (user 12-26: "que cuando se vuelva a volar la misma ship tenga los mismos arañazos"): counted while it falls,
/// kept with the craft in the saved game, drawn by KittenIce.
/// </summary>
internal static class WearBook
{
    private const string Hull = "KJV3_SHIP_CORE";
    private static readonly ConditionalWeakTable<Part, string> Whose = new();
    private static volatile Dictionary<Part, int> _codes = new();
    private static double _next, _last = double.NaN;
    private static int _tries;
    private static bool _linked;
    private static readonly List<Part> Hulls = new();

    public static void Forget() { _last = double.NaN; _codes = new(); }

    public static void Tick(double wall)
    {
        if (wall < _next && _next - wall < 1) return;
        _next = wall + 0.2;
        if (!_linked && _tries < 50) { _tries++; Link(); }
        double now = Universe.GetElapsedSeconds();
        double dt = now - _last;
        _last = now;
        if (!(dt >= 0 && dt < 600)) dt = 0;                       // a load, a jump
        var codes = new Dictionary<Part, int>();
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed || v.Parts == null) continue;
            Hulls.Clear();
            foreach (Part p in v.Parts.Parts) if (p.Template.Id == Hull) Hulls.Add(p);
            if (Hulls.Count == 0) continue;
            double rho = v.PhysicsEnvironment.AtmosphericDensity;
            double flux = rho > 0 && dt > 0 ? ReentryWear.Flux(rho, v.GetSurfaceSpeed()) : 0;
            foreach (Part p in Hulls)
            {
                if (Of(v.Id, p, Hulls) is not { } c) continue;
                double was = Now(c);
                double w = ReentryWear.After(was, flux, dt);
                c.Wear = w;
                if (was < 0.02 && w >= 0.02 || (int)(was * 4) != (int)(w * 4)) Log.Info($"wear: {c.Name} {w * 100:0} % ({flux / 1000:0} kW/m2)");
                codes[p] = ReentryWear.Code(w, ReentryWear.Marks(c.Name));
            }
        }
        _codes = codes;
    }

    /// <summary>A craft of a game from before 317 has none written: by how often it has been caught.</summary>
    internal static double Now(Craft c) => c.Wear is { } w && double.IsFinite(w) ? Math.Clamp(w, 0, 1) : ReentryWear.FromLandings(c.Caught);

    /// <summary>Which craft a hull is. Once known it stays with the hull: two ships docked do not swap their marks.</summary>
    private static Craft? Of(string vehicle, Part hull, List<Part> hulls)
    {
        List<Craft> l = Fleet.In(vehicle);
        l.RemoveAll(c => c.Kind != Fleet.Upper.Ship);
        if (l.Count == 0) return null;
        if (Whose.TryGetValue(hull, out string? name) && l.FirstOrDefault(c => c.Name == name) is { } known) return known;
        foreach (Part o in hulls) if (o != hull && Whose.TryGetValue(o, out string? n)) l.RemoveAll(c => c.Name == n);
        Craft? it = l.FirstOrDefault(c => c.Name == vehicle) ?? l.FirstOrDefault();
        if (it != null) Whose.AddOrUpdate(hull, it.Name);
        return it;
    }

    private static int Code(Part hull) => _codes.TryGetValue(hull, out int c) ? c : -1;

    private static void Link()
    {
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm.GetName().Name != "KittenIce") continue;
                _linked = true;
                var f = asm.GetType("KittenIce.Wear")?.GetField("Of");
                f?.SetValue(null, (Func<Part, int>)Code);
                Log.Info(f != null ? "wear: drawn by KittenIce" : "wear: this KittenIce does not draw it");
                return;
            }
        }
        catch (Exception ex) { _linked = true; Log.Warn($"wear: KittenIce not usable: {ex.Message}"); }
    }
}
