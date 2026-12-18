using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// KSA takes each engine's / jet's propellant out of the tanks one consumer at a time (ResourceManager.Consume ->
/// Mole.ConsumeStored: a float subtraction). A full Starship tank holds 1,227 t of LOX: a float there steps 0.125 kg,
/// 341 t of CH4 steps 0.031 kg. A jet's ~0.175 kg of LOX a physics step went off as 0.125 kg and its ~0.049 kg of CH4 as
/// 0.0625 kg: the full ship's RCS burnt O/F 2.0 (traced step by step, 10-20), its engines ~3.2, the tanks ended LOX-rich
/// with the methane gone first (the pilot: "se quedan los combustibles asimetricos"); half empty the steps are finer and
/// it burnt 3.60 (jetprobe 3.596).
/// Here every Consume is checked: the substance's mass in the consumer's tanks before and after against what was asked;
/// the difference is carried (double) per consumer and substance, and put right in whole float steps on the fullest tank
/// as soon as it reaches one - each substance then goes down by what the engines asked, to the gram, whatever the vehicle.
/// </summary>
internal static class MixtureFix
{
    private sealed class Carry
    {
        public readonly Dictionary<SubstancePhase, double> Kg = new();
    }

    private static readonly ConditionalWeakTable<ResourceManager, Carry> Carries = new();
    private static bool _failed;
    private static double _fixedKg, _logAt, _loggedKg;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(ResourceManager), "Consume",
                new[] { typeof(Span<MoleState>), typeof(SubstancePhase), typeof(float), typeof(float).MakeByRefType() });
            if (m == null) { Log.Warn("drain fix: ResourceManager.Consume not found"); return; }
            harmony.Patch(m, prefix: new HarmonyMethod(typeof(MixtureFix), nameof(Prefix)), postfix: new HarmonyMethod(typeof(MixtureFix), nameof(Postfix)));
            Log.Info("drain fix: propellant drains exact in full tanks (KSA's float rounding carried over)");
        }
        catch (Exception ex) { Log.Error("drain fix: hook failed", ex); }
    }

    /// <summary>The substance's mass in the consumer's tanks (double sum of the float states).</summary>
    private static double Sum(ResourceManager rm, Span<MoleState> states, SubstancePhase phase, out Mole? fullest, out double fullestKg)
    {
        fullest = null;
        fullestKg = -1;
        double sum = 0;
        var order = rm.ConsumptionOrder;
        for (int i = 0; i < order.LevelCount; i++)
        {
            foreach (Tank tank in order[i])
            {
                if (tank == null || !tank.TryGetMole(phase, out Mole mole)) continue;
                int idx = mole.StatesIdx;
                if (idx < 0 || idx >= states.Length) continue;
                double kg = states[idx].Mass;
                sum += kg;
                if (kg > fullestKg) { fullestKg = kg; fullest = mole; }
            }
        }
        return sum;
    }

    private static void Prefix(ResourceManager __instance, Span<MoleState> moleStates, SubstancePhase substancePhase, out double __state)
    {
        __state = double.NaN;
        if (_failed) return;
        try { __state = Sum(__instance, moleStates, substancePhase, out _, out _); }
        catch (Exception ex) { _failed = true; Log.Error("drain fix: failed (off from now on)", ex); }
    }

    private static void Postfix(ResourceManager __instance, Span<MoleState> moleStates, SubstancePhase substancePhase, float massChange, double __state)
    {
        if (_failed || double.IsNaN(__state)) return;
        try
        {
            double after = Sum(__instance, moleStates, substancePhase, out Mole? fullest, out double fullestKg);
            double asked = Math.Min(Math.Abs((double)massChange), __state);
            double off = asked - (__state - after);                                   // > 0: the rounding kept some
            if (Math.Abs(off) < 1e-9 || fullest == null) return;
            var c = Carries.GetOrCreateValue(__instance);
            double carry;
            lock (c) { c.Kg.TryGetValue(substancePhase, out carry); carry = Math.Clamp(carry + off, -100, 100); }
            float cur = (float)fullestKg;
            float ulp = MathF.BitIncrement(cur) - cur;
            if (ulp > 0 && Math.Abs(carry) >= ulp)
            {
                double steps = Math.Truncate(carry / ulp) * ulp;
                ref MoleState st = ref moleStates[fullest.StatesIdx];
                float before = st.Mass;
                if (steps > 0) fullest.ConsumeStored(ref st, (float)steps);
                else fullest.ProduceStored(ref st, (float)-steps);
                double done = before - st.Mass;                                        // taken (+) or put back (-)
                carry -= done;
                _fixedKg += done;
            }
            lock (c) c.Kg[substancePhase] = carry;
        }
        catch (Exception ex) { _failed = true; Log.Error("drain fix: failed (off from now on)", ex); }
    }

    /// <summary>Main thread: a line now and then with what was put right.</summary>
    public static void Report()
    {
        double now = Environment.TickCount64 / 1000.0;                         // wall clock: under time warp game s fly by
        if (now - _logAt < 60 || Math.Abs(_fixedKg - _loggedKg) < 1) return;
        _loggedKg = _fixedKg;
        _logAt = now;
        Log.Info(System.FormattableString.Invariant($"DRAINFIX: {_fixedKg / 1000:0.000} t net taken off that KSA's float rounding had left in (or + / - put back)"));
    }
}
