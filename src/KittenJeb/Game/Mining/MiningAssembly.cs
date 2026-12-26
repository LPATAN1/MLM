using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>A mining machine put together by the Optimus (BaseCatalogMachines): its building site drawn on the ground's own slope as the machine will stand,
/// and once finished turned into the machine in the same place, so nothing moves on the screen.</summary>
internal static partial class MiningMachines
{
    private static readonly Dictionary<int, (double3 at, double3 fwd, doubleQuat rot)> _asmRot = new();

    /// <summary>How the machine would stand there: its frame on the ground under its wheels.</summary>
    public static doubleQuat AsmRot(BaseWorld.Site s, Celestial body)
    {
        if (_asmRot.TryGetValue(s.Id, out var c) && (c.at - s.Origin).LengthSquared() < 1e-6 && (c.fwd - s.Fwd).LengthSquared() < 1e-10) return c.rot;
        var m = new Machine { Kind = BaseCatalog.AsmKind(s.Bp.Id), Body = s.Body, Pos = MiningWorld.Ground(body, s.Origin), Fwd = s.Fwd };
        UpdateRot(m, body);
        if (_asmRot.Count > 64) _asmRot.Clear();
        _asmRot[s.Id] = (s.Origin, s.Fwd, m.Rot);
        return m.Rot;
    }

    public static void UpdateAssembly()
    {
        List<BaseWorld.Site>? done = null;
        foreach (BaseWorld.Site s in BaseWorld.Sites) if (BaseCatalog.IsAsm(s.Bp.Id) && s.Complete) (done ??= new()).Add(s);
        if (done == null) return;
        foreach (BaseWorld.Site s in done)
        {
            if (BaseWorld.BodyOf(s) is not Celestial body) continue;
            Machine m = New(BaseCatalog.AsmKind(s.Bp.Id), body, MiningWorld.Ground(body, s.Origin), s.Fwd);
            BaseWorld.Remove(s);
            _asmRot.Remove(s.Id);
            Log.Info($"Mining: {m.Name} put together by the Optimus, on its own wheels now");
            BaseUi.Say($"{m.Name} is ready");
        }
    }
}
