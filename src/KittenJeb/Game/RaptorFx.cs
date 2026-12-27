using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Particles;

namespace KittenJeb.Game;

using Handle = ParticleEmitter<ParticleUpdateData, ParticleRenderData>.Handle;

/// <summary>
/// A Raptor breaking in flight, to be seen (user 12-27: "inventar animaciones para cuando se rompen los raptor en vuelo"): a flash at the bell, sparks and bits of it thrown down,
/// then smoke for some seconds that thins out as the propellant left in its pipes burns away. The plume itself goes with its thrust (EngineModes.Out).
/// </summary>
internal static class RaptorFx
{
    private const double SmokeSeconds = 7;
    private static readonly string[] Bursts = { "KJ_RaptorOut_Flash", "KJ_RaptorOut_Sparks", "KJ_RaptorOut_Bits" };
    private const string Smoke = "KJ_RaptorOut_Smoke";

    private static readonly ConcurrentQueue<Rocket> Waiting = new();          // told from the flight computer's thread, drawn from the main one
    private sealed class Trail { public Vehicle V = null!; public Rocket R = null!; public Handle H; public double At; public float Rate; }
    private static readonly List<Trail> Trails = new();
    private static bool _failed;

    public static void Burst(Rocket r) => Waiting.Enqueue(r);

    /// <summary>How much of the smoke is left so many seconds after it broke.</summary>
    internal static double Left(double t) => t < 0 || t >= SmokeSeconds ? 0 : t < 1.5 ? 1 : Math.Pow(1 - (t - 1.5) / (SmokeSeconds - 1.5), 1.6);

    public static void Update(Vehicle v)
    {
        if (_failed || Waiting.IsEmpty && Trails.Count == 0) return;
        try
        {
            double now = Universe.GetElapsedSeconds();
            for (int n = Waiting.Count; n > 0 && Waiting.TryDequeue(out Rocket? r); n--)
            {
                Vehicle? own = r.Parent?.Tree?.OwningVehicle;
                if (own == null || own.IsDisposed) continue;
                if (!ReferenceEquals(own, v)) { Waiting.Enqueue(r); continue; }
                foreach (string id in Bursts) Start(v, r, id);
                if (Start(v, r, Smoke) is { } h && h.TryGet() is { } e) Trails.Add(new Trail { V = v, R = r, H = h, At = now, Rate = e.SpawnRate });
                try { GameAudio.PlaySound(ModLibrary.Get<SoundBehavior>("Explosion"), new SpatialAudio(v), out _, 0.5f, startPaused: false, alwaysPlay: true); }
                catch (Exception ex) { Log.Debug($"raptor out sound: {ex.Message}"); }
            }
            for (int i = Trails.Count - 1; i >= 0; i--)
            {
                Trail t = Trails[i];
                if (!ReferenceEquals(t.V, v) && !t.V.IsDisposed && now - t.At < SmokeSeconds + 5 && now >= t.At) continue;
                double left = t.V.IsDisposed ? 0 : Left(now - t.At);
                var e = t.H.TryGet();
                if (e == null) { Trails.RemoveAt(i); continue; }
                if (left <= 0) { e.ForceSpawningComplete(); Trails.RemoveAt(i); continue; }
                e.SpawnRate = Math.Max(0.5f, t.Rate * (float)left);
            }
        }
        catch (Exception ex) { _failed = true; Trails.Clear(); Log.Error("raptor out effects off", ex); }
    }

    private static Handle? Start(Vehicle v, Rocket r, string id)
    {
        if (r.AllNozzles.Length == 0) return null;
        if (Program.Instance?.ParticleSystem is not { } ps || !ps.GetAndInitializeEmitters(id, out var handles) || handles == null) { Log.Debug($"raptor out: no free '{id}'"); return null; }
        RocketNozzle n = r.AllNozzles[0];
        var st = v.Parts.RocketNozzles.States[n.StatesIdx];
        float3 dir = st.FxExhaustDirectionVehicleAsmb.NormalizeOrZero();
        dir.GetOrthonormalBasis(out var b, out var c);
        float4x4 at = new float3x3(dir, b, c).ToFloat4x4() * float4x4.CreateTranslation(st.FxExhaustLocationVehicleAsmb);
        float k = Math.Clamp(n.FxExitRadius / 0.65f, 0.7f, 2f);             // the vacuum one's bell is twice as wide
        Handle? first = null;
        foreach (Handle h in handles)
        {
            if (h.TryGet() is not { } e) continue;
            e.LocalOffset = at;
            e.EmitterSpawnInfo.Radius *= k;
            e.ParticleInfo.Size *= k;
            e.Context.Vehicle = v;
            e.Context.Part = r.Parent;
            e.Origin = v.BubbleOrigin;
            v.AddEmitter(h);
            first ??= h;
        }
        return first;
    }
}
