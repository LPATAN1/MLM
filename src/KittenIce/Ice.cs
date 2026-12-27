using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KSA;

namespace KittenIce;

/// <summary>Volume of a tank against height along the hull axis, for the liquid level of a fill fraction.</summary>
internal sealed class TankProfile
{
    private const int N = 160;
    public readonly TankDef Def;
    private readonly double _lo, _hi;
    private readonly double[] _cum = new double[N + 1];

    public TankProfile(TankDef d)
    {
        Def = d;
        _lo = d.WallBottom - Math.Max(d.DomeBelow, 0);
        _hi = d.WallTop + Math.Max(d.DomeAbove, 0);
        if (_hi <= _lo) _hi = _lo + 0.01;
        double dx = (_hi - _lo) / N;
        for (int i = 1; i <= N; i++)
        {
            double x = _lo + (i - 0.5) * dx;
            _cum[i] = _cum[i - 1] + Area(x) * dx;
        }
    }

    /// <summary>Cross-section as a share of the barrel's at height x.</summary>
    private double Area(double x)
    {
        var d = Def;
        if (x < d.WallBottom)
        {
            if (d.DomeBelow <= 0) return 0;
            double u = (d.WallBottom - x) / d.DomeBelow;
            return u >= 1 ? 0 : 1 - u * u;              // aft dome, or the pocket of the common dome below
        }
        if (x <= d.WallTop)
        {
            if (d.DomeAbove < 0 && x > d.WallTop + d.DomeAbove)
            {
                double u = (d.WallTop - x) / -d.DomeAbove;  // the dome of the tank above hangs into this one
                return u * u;
            }
            return 1;
        }
        if (d.DomeAbove <= 0) return 0;
        double w = (x - d.WallTop) / d.DomeAbove;
        return w >= 1 ? 0 : 1 - w * w;                  // forward dome
    }

    /// <summary>Liquid surface height for a fill fraction (settled towards the bottom of the tank).</summary>
    public double Level(double fill)
    {
        double target = Math.Clamp(fill, 0, 1) * _cum[N];
        int a = 0, b = N;
        while (b - a > 1)
        {
            int m = (a + b) / 2;
            if (_cum[m] < target) a = m; else b = m;
        }
        double seg = _cum[b] - _cum[a];
        double f = seg > 1e-12 ? (target - _cum[a]) / seg : 0;
        return _lo + (a + f) * (_hi - _lo) / N;
    }
}

/// <summary>What the vehicle goes through this frame.</summary>
internal struct IceEnv
{
    public double Pressure, Density, Airspeed, DynamicPressure, GLoad, Warp;
    public bool Contact;
    public double3 AccelBody;
}

/// <summary>The ice of one part: frost cover, one band per tank, and what came off this frame.</summary>
internal sealed class IcePart
{
    public readonly Part Part;
    public readonly PartDef Def;
    public readonly TankProfile[] Tanks;
    public Vehicle Vehicle;

    /// <summary>Share of the cold wall still frosted (0..1).</summary>
    public double Cover;
    public readonly double[] Fill, Level, ShownTop;
    public double Shake, LastG = double.NaN;
    public bool Initialised;

    /// <summary>Square metres of frost that came off this frame (falling chunks / drifting flakes).</summary>
    public double ChunkArea, FlakeArea;
    /// <summary>Where the ice came off: near the frost line (melting tops) vs anywhere on the bands.</summary>
    public double TopShare;

    /// <summary>Read by the render hook on any thread: plain float writes.</summary>
    public volatile float PackedT, PackedF, PackedW;
    public volatile int PackedFlags;
    /// <summary>Top of the leftover frost patches above each band (where the wall has been dry a while).</summary>
    public readonly double[] ResidueTop = new double[2];
    /// <summary>Share of the leftovers still on the wall at ResidueTop (by how long it has been dry there).</summary>
    public readonly double[] ResidueLeft = { 1, 1 };
    /// <summary>"Dryness clock": grows by dt / (leftover lifetime here and now), so a patch's age counts faster in a
    /// warm fast airflow and slower in vacuum.</summary>
    private double _dryClock;
    private readonly Queue<(double clock, double top)>[] _coldHistory = { new(), new() };
    private double _residueArea;

    /// <summary>When it appeared (ms, real time) and what its tanks held then; settled: long enough ago to believe them.</summary>
    private long _bornWall;
    private bool _settled;
    private readonly double[] _bornFill = new double[2];

    public string Status = "";
    public readonly IceEmitters Emitters = new();

    /// <summary>The (sub)part whose models get the ice; null = every model of the part.</summary>
    public readonly Part? Body;

    public IcePart(Part part, PartDef def, Vehicle v)
    {
        Part = part;
        Def = def;
        if (def.Auto) Body = def.BodySubPart < 0 ? part : def.BodySubPart < part.SubParts.Length ? part.SubParts[def.BodySubPart] : part;
        Vehicle = v;
        int n = Math.Min(def.Tanks.Count, 2);
        Tanks = new TankProfile[n];
        for (int i = 0; i < n; i++) Tanks[i] = new TankProfile(def.Tanks[i]);
        Fill = new double[n];
        Level = new double[n];
        ShownTop = new double[n];
    }

    /// <summary>The tank geometry was edited in the window.</summary>
    public void RefreshProfiles()
    {
        for (int i = 0; i < Tanks.Length && i < Def.Tanks.Count; i++) Tanks[i] = new TankProfile(Def.Tanks[i]);
    }

    /// <summary>Fill fraction of each tank's substance in this part (volume weighted over its moles).</summary>
    private void ReadFills()
    {
        for (int i = 0; i < Fill.Length; i++) Fill[i] = 0;
        PartTree? tree = Part.Tree;
        if (tree == null) return;
        if (!tree.States.TryGetTypeList(out ModuleStateful<Mole, MoleState, MoleGlobalState, EmptyStruct>.StateList moles)) return;
        Span<double> vol = stackalloc double[Fill.Length];
        Span<double> cap = stackalloc double[Fill.Length];
        foreach (Tank tank in tree.Modules.Get<Tank>())
        {
            if (tank.FullPart != Part) continue;
            foreach (Mole mole in tank.Moles)
            {
                string id = mole.SubstancePhase?.Substance?.Id ?? "";
                for (int i = 0; i < Tanks.Length; i++)
                {
                    if (!string.Equals(id, Tanks[i].Def.Substance, StringComparison.OrdinalIgnoreCase)) continue;
                    var ms = moles.GetModuleAndState(mole);
                    float f = mole.FilledFraction(in ms.State);
                    if (!float.IsFinite(f)) continue;
                    vol[i] += f * mole.ContainerVolume;
                    cap[i] += mole.ContainerVolume;
                }
            }
        }
        for (int i = 0; i < Fill.Length; i++) Fill[i] = cap[i] > 0 ? Math.Clamp(vol[i] / cap[i], 0, 1) : 0;
        if (!_molesLogged)
        {
            _molesLogged = true;
            var found = new List<string>();
            foreach (Tank tank in tree.Modules.Get<Tank>())
                if (tank.FullPart == Part)
                    foreach (Mole mole in tank.Moles)
                    {
                        var ms = moles.GetModuleAndState(mole);
                        found.Add($"{mole.SubstancePhase?.Substance?.Id}/{mole.SubstancePhase?.Id} {mole.FilledFraction(in ms.State) * 100:0}% of {mole.ContainerVolume:0} m3");
                    }
            Log.Info($"tanks of {Part.Template.Id}: {(found.Count > 0 ? string.Join(", ", found) : "no propellant")}");
        }
    }

    private bool _molesLogged;
    private static double LastTop(Queue<(double clock, double top)> q) { double v = 0; foreach (var e in q) v = e.top; return v; }
    private static double LastClock(Queue<(double clock, double top)> q) { double v = 0; foreach (var e in q) v = e.clock; return v; }
    private readonly Queue<(double t, double level)>[] _history = { new(), new() };
    private double _age;
    private readonly double[] _lastTarget = { double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN };

    private double WallTop(int i) => Tanks[i].Def.WallTop;
    private double WallBottom(int i) => Tanks[i].Def.WallBottom;

    /// <summary>Where the frost may reach on tank i: its wall up to the liquid level.</summary>
    private double TargetTop(int i) => Fill[i] > 0.002 ? Math.Clamp(Level[i], WallBottom(i), WallTop(i)) : WallBottom(i);

    public double FrostedArea()
    {
        double a = 0, c = 2 * Math.PI * Def.HullRadius;
        for (int i = 0; i < Tanks.Length; i++) a += Math.Max(ShownTop[i] - WallBottom(i), 0) * c;
        return a * Cover;
    }

    public void Update(double dt, in IceEnv env)
    {
        var s = Settings.Current;
        ReadFills();
        if (s.ForceFill >= 0) for (int i = 0; i < Fill.Length; i++) Fill[i] = Math.Clamp(s.ForceFill - s.TestDrain * _age, 0, 1);
        for (int i = 0; i < Tanks.Length; i++) Level[i] = Tanks[i].Level(Fill[i]);
        bool air = env.Pressure > 20000;
        if (!Initialised) _bornWall = Environment.TickCount64;
        else if (Initialised && !_settled)
        {
            // KSA makes a vehicle with full tanks; one that comes out of the factory dry is emptied in the next frames, which are many seconds under warp
            // (user 12-27: "cuando se construyen sale el frost"). What it held before nobody has seen: no frost of it, no patches, nothing that falls off.
            _settled = Environment.TickCount64 - _bornWall > 6000;
            bool less = false;
            for (int i = 0; i < Fill.Length; i++) less |= Fill[i] < _bornFill[i] - 0.05;
            if (less && (env.Contact || env.Airspeed < 5))
            {
                Initialised = false;
                for (int i = 0; i < Tanks.Length; i++) { _history[i].Clear(); _coldHistory[i].Clear(); ResidueLeft[i] = 1; }
                _residueArea = 0;
            }
        }
        if (!Initialised)
        {
            for (int i = 0; i < Fill.Length; i++) _bornFill[i] = Fill[i];
            // a vehicle that appears on the ground in air has stood there long enough to frost over
            for (int i = 0; i < Tanks.Length; i++) { ShownTop[i] = TargetTop(i); ResidueTop[i] = ShownTop[i]; }
            // in orbit: a tank with cryogenic liquid behind its wall keeps its frost layer (down to ColdFloor, see below)
            Cover = air && (env.Contact || env.Airspeed < 5) ? 1.0 : env.Pressure > 1000 ? 0.7 : Math.Clamp(s.ColdFloor, 0, 1);
            LastG = env.GLoad;
            Initialised = true;
        }
        _age += dt;
        ChunkArea = FlakeArea = 0;
        double circ = 2 * Math.PI * Def.HullRadius;
        double meltArea = 0;
        bool filling = false;
        for (int i = 0; i < Tanks.Length; i++)
        {
            double target = TargetTop(i);
            if (i < _lastTarget.Length)
            {
                if (double.IsFinite(_lastTarget[i]) && target > _lastTarget[i] + 1e-4) filling = true;
                _lastTarget[i] = target;
            }
            // wall the liquid left less than MeltDelay ago is still cold: it keeps its frost
            var hist = _history[i];
            hist.Enqueue((_age, target));
            while (hist.Count > 1 && hist.Peek().t < _age - Math.Max(s.MeltDelay, 0)) hist.Dequeue();
            double stillCold = target;
            foreach (var (_, lv) in hist) stillCold = Math.Max(stillCold, lv);
            if (target >= ShownTop[i])
            {
                // newly wetted cold wall frosts over where there is air (and, refilling in orbit, in vacuum: VacuumFillFrost)
                if (env.Pressure > 1000 || s.VacuumFillFrost) ShownTop[i] = Math.Min(target, ShownTop[i] + dt * 0.5);
            }
            else if (stillCold < ShownTop[i])
            {
                // dry for MeltDelay: the wall warms and its frost goes, gradually
                double k = 1 - Math.Exp(-dt / Math.Max(s.MeltLag, 0.1));
                double drop = (ShownTop[i] - stillCold) * k;
                ShownTop[i] -= drop;
                meltArea += drop * circ * Cover * 0.2;
            }
        }

        // frost cover
        double bandArea = 0;
        for (int i = 0; i < Tanks.Length; i++) bandArea += Math.Max(ShownTop[i] - WallBottom(i), 0) * circ;
        if (bandArea > 0 && air && env.Airspeed < 30)
            Cover += (1 - Cover) * (1 - Math.Exp(-dt / Math.Max(s.FormTime, 1)));
        // refilling in vacuum (ship-to-ship transfer): the cover grows towards VacuumFillCover while a tank fills
        if (bandArea > 0 && !air && filling && s.VacuumFillFrost && Cover < s.VacuumFillCover)
            Cover += (s.VacuumFillCover - Cover) * (1 - Math.Exp(-dt / Math.Max(s.FormTime, 1)));

        // shaking: the load jumps (engines starting, lift-off, staging) shake frost loose for a few seconds
        if (double.IsFinite(LastG) && dt > 0)
        {
            double jump = env.GLoad - LastG;
            // (not while a freshly loaded vehicle settles onto the ground)
            if (jump > 0.15 && _age > 3) Shake = Math.Min(1, Shake + jump);
        }
        LastG = env.GLoad;
        Shake *= Math.Exp(-dt / 6.0);
        Shake = Math.Max(Shake, s.TestShake);

        // vibration, g-load and airflow knock loose ice off the surface; the frost layer itself stays while the
        // wall behind it is cold (it only thins down to ColdFloor)
        double mech = (s.GShed * Math.Max(env.GLoad - 1.05, 0)
                     + s.ShakeShed * Shake
                     + s.AirShed * env.DynamicPressure / 30000.0) * s.ShedScale;
        // fast heating at speed in air (re-entry) and sublimation in vacuum take the layer itself
        double heat = env.Airspeed > 1500 && env.Density > 1e-5 ? 0.3 : 0;
        double sublimeRate = (env.Pressure < 100 ? 1.0 / Math.Max(s.SublimationTime, 1) : 0) * s.ShedScale;

        // leftovers: a dry wall keeps patches of frost that go one by one, the longest-dry first. Their lifetime: about
        // ResidueTime in air (shorter with g-load and airflow), very long in vacuum, seconds in re-entry heating.
        double life = env.Pressure > 1000
            ? s.ResidueTime / (1 + 0.25 * Math.Max(env.GLoad - 1, 0) + env.DynamicPressure / 40000.0)
            : s.SublimationTime * 0.5;
        if (heat > 0) life = 3;
        life = Math.Max(life / Math.Max(s.ShedScale, 0.01), 0.5);
        _dryClock += dt / life;
        double newResidue = 0;
        for (int i = 0; i < Tanks.Length; i++)
        {
            var q = _coldHistory[i];
            if (q.Count == 0 || Math.Abs(q.Count > 0 ? LastTop(q) - ShownTop[i] : 1) > 0.02 || _dryClock - LastClock(q) > 0.05)
                q.Enqueue((_dryClock, ShownTop[i]));
            // patches whose wall has been dry for more than 3 lifetimes are gone (5 % left)
            while (q.Count > 1 && q.Peek().clock < _dryClock - 3) q.Dequeue();
            double top = ShownTop[i];
            foreach (var (_, t) in q) top = Math.Max(top, t);
            double resTarget = Math.Min(top, WallTop(i));
            // the wall at the top of the leftovers went dry when the cold line last stood there
            double dryAt = _dryClock;
            foreach (var (c, t) in q) if (t >= top - 0.05) dryAt = c;
            double leftTarget = top > ShownTop[i] + 0.05 ? Math.Exp(-(_dryClock - dryAt)) : 1;
            // the leftovers' edge and share move in small steps (queue entries): ease them so the patches never jump
            double ease = 1 - Math.Exp(-dt / 0.6);
            ResidueTop[i] = dt <= 0 ? resTarget : ResidueTop[i] + (resTarget - ResidueTop[i]) * ease;
            ResidueLeft[i] = dt <= 0 ? leftTarget : ResidueLeft[i] + (leftTarget - ResidueLeft[i]) * ease;
            newResidue += Math.Max(ResidueTop[i] - ShownTop[i], 0) * circ * 0.3 * Cover;
        }
        // what the leftovers lose comes off as ice
        double residueLoss = newResidue * dt / life;
        _residueArea = newResidue;

        double floor = Math.Clamp(s.ColdFloor, 0, 1);
        double before = Cover;
        if (Cover > floor) Cover = floor + (Cover - floor) * Math.Exp(-mech * dt);
        // re-entry heating takes the whole layer; sublimation in vacuum only thins it to ColdFloor while there is cold
        // liquid behind the wall (user 10-15: "el tanque está lleno y el hielo desaparece") - a dry wall loses it all
        Cover *= Math.Exp(-heat * dt);
        double subFloor = bandArea > 0 ? floor : 0;
        if (Cover > subFloor) Cover = subFloor + (Cover - subFloor) * Math.Exp(-sublimeRate * dt);
        double layerLost = Math.Max(before - Cover, 0) * bandArea;
        double loose = mech * dt * bandArea * Cover * 0.25;
        double toFlakes = heat + sublimeRate > 0 ? layerLost * sublimeRate / (heat + sublimeRate + mech + 1e-12) : 0;
        double toChunks = layerLost - toFlakes + loose;
        if (env.GLoad > 0.15 || env.Pressure > 1000) toChunks += residueLoss; else toFlakes += residueLoss;
        double lost = toChunks + toFlakes;
        // under thrust or gravity what comes off falls; in free fall it drifts away as flakes
        if (env.GLoad > 0.15) { ChunkArea = toChunks + meltArea; FlakeArea = toFlakes; }
        else { ChunkArea = 0; FlakeArea = lost + meltArea; }
        TopShare = (ChunkArea + FlakeArea) > 0 ? meltArea / (ChunkArea + FlakeArea + 1e-9) : 0;

        // into the shader
        double loA = 0, hiA = -40, loB = 0, hiB = -40, resA = -40, resB = -40, leftA = 1, leftB = 1;
        if (Tanks.Length > 0) { loA = WallBottom(0); hiA = ShownTop[0]; resA = ResidueTop[0]; leftA = ResidueLeft[0]; }
        if (Tanks.Length > 1) { loB = WallBottom(1); hiB = ShownTop[1]; resB = ResidueTop[1]; leftB = ResidueLeft[1]; }
        double shown = s.Enabled ? Math.Clamp(Cover * s.Strength, 0, 1) : 0;
        if (!s.Enabled && !s.ShowBands) { PackedT = 0; PackedF = 0; PackedW = 0; PackedFlags = 0; }
        else
        {
            var (t, f, w, fl) = IceShader.Pack(loA, hiA, loB, hiB, resA, resB, leftA, leftB, shown, Def.Axis, s.ShowBands, Def.FrostMaxRadius, floorLo: Def.Auto);
            PackedT = t;
            PackedF = f;
            PackedW = w;
            PackedFlags = fl;
        }

        Status = $"{Part.Template.Id}: " + Describe() + $" | cover {Cover:0.00} g {env.GLoad:0.00} q {env.DynamicPressure / 1000:0.0} kPa"
                 + $" p {env.Pressure / 1000:0.0} kPa shake {Shake:0.00} | off {ChunkArea / Math.Max(dt, 1e-6):0.0} m2/s chunks, {FlakeArea / Math.Max(dt, 1e-6):0.00} m2/s flakes";
    }

    public string Describe()
    {
        var parts = new List<string>();
        for (int i = 0; i < Tanks.Length; i++)
            parts.Add($"{Tanks[i].Def.Substance} {Fill[i] * 100:0}% level {Level[i]:0.0} frost {WallBottom(i):0.0}..{ShownTop[i]:0.0} patches to {ResidueTop[i]:0.0} ({ResidueLeft[i] * 100:0}% left there)");
        return string.Join(", ", parts);
    }
}

/// <summary>Every part with ice in the loaded vehicles; the map the render hook reads.</summary>
internal static class IceSystem
{
    private static readonly Dictionary<Part, IcePart> Parts = new();
    /// <summary>Replaced (never changed) when parts come or go: the render hook reads it from any thread.</summary>
    public static volatile Dictionary<Part, IcePart> RenderMap = new();
    private static double _lastTime = double.NaN, _logAt;
    private static readonly HashSet<Part> Seen = new();

    public static IEnumerable<IcePart> All => Parts.Values;

    public static void Update()
    {
        double now;
        try { now = Universe.GetElapsedSeconds(); } catch { return; }
        double dt = double.IsFinite(_lastTime) ? now - _lastTime : 0;
        if (dt < 0 || dt > 3600) dt = 0;    // a load or a jump: no shedding for the gap
        _lastTime = now;
        double warp = 1;
        try { warp = Universe.GetSimulationSpeed(); } catch { }

        Wear.Update();
        Seen.Clear();
        bool changed = false;
        try
        {
            var system = Universe.CurrentSystem;
            if (system != null)
            {
                foreach (Vehicle v in system.All.OfType<Vehicle>())
                {
                    if (v is KittenEva) continue;
                    PartTree? tree = v.Parts;
                    if (tree == null) continue;
                    bool envReady = false;
                    IceEnv env = default;
                    foreach (Part p in tree.Parts)
                    {
                        if (p.IsSubPart) continue;
                        IcePart? known = Parts.GetValueOrDefault(p);
                        var def = known?.Def ?? PartDefs.Get(p.Template.Id) ?? AutoDefs.Get(p, now);
                        if (def == null) continue;
                        if (!envReady) { env = Environment(v, warp); envReady = true; }
                        if (!Parts.TryGetValue(p, out var ice))
                        {
                            ice = new IcePart(p, def, v);
                            Parts[p] = ice;
                            changed = true;
                            Log.Info($"ice on '{v.Id}' {p.Template.Id}{(def.Auto ? " (auto: " + ice.Describe() + ")" : "")}");
                        }
                        ice.Vehicle = v;
                        Seen.Add(p);
                        ice.Update(dt, env);
                        IceParticles.Update(ice, dt, env);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("update", ex);
        }

        // parts gone (destroyed, unloaded, another save)
        if (Parts.Count != Seen.Count)
        {
            var gone = new List<Part>();
            foreach (var p in Parts.Keys) if (!Seen.Contains(p)) gone.Add(p);
            foreach (var p in gone)
            {
                Parts[p].Emitters.Release();
                Parts.Remove(p);
                changed = true;
            }
        }
        if (changed) RenderMap = new Dictionary<Part, IcePart>(Parts);

        double wall = System.Environment.TickCount64 / 1000.0;          // real seconds: under warp 10 s of game time is every frame (12-25)
        if (wall - _logAt > 10)
        {
            _logAt = wall;
            foreach (var ice in Parts.Values) Log.Info($"ICE '{ice.Vehicle.Id}' {ice.Status}");
        }
    }

    private static IceEnv Environment(Vehicle v, double warp)
    {
        var e = new IceEnv { Warp = warp };
        try
        {
            e.Pressure = v.PhysicsEnvironment.AtmosphericPressure;
            e.Density = v.PhysicsEnvironment.AtmosphericDensity;
            e.Airspeed = v.GetSurfaceSpeed();
            e.DynamicPressure = 0.5 * e.Density * e.Airspeed * e.Airspeed;
            e.AccelBody = v.AccelerationBody;
            double a = e.AccelBody.Length();
            e.GLoad = double.IsFinite(a) ? a / 9.80665 : 0;
            e.Contact = v.Situation.HasAnyContact();
        }
        catch { }
        return e;
    }

    public static void RefreshProfiles()
    {
        foreach (var ice in Parts.Values) ice.RefreshProfiles();
    }

    public static void Clear()
    {
        AutoDefs.Clear();
        Wear.Clear();
        foreach (var ice in Parts.Values) ice.Emitters.Release();
        Parts.Clear();
        RenderMap = new Dictionary<Part, IcePart>();
    }
}
