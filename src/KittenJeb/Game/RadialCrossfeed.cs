using System;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static class RadialCrossfeed
{
    public static bool Hooked { get; private set; }

    private static Func<ResourceManager, ConnectorCapability>? _required;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var m = AccessTools.Method(typeof(ResourceManager), "CanFlowAcross", new[] { typeof(Part.Connection), typeof(Part), typeof(Part) });
            var req = AccessTools.PropertyGetter(typeof(ResourceManager), "RequiredCapability");
            if (m == null || req == null)
            {
                Log.Warn("radial crossfeed: ResourceManager.CanFlowAcross not found - surface-mounted engines need fuel lines");
                return;
            }
            _required = rm => (ConnectorCapability)req.Invoke(rm, null)!;
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(RadialCrossfeed), nameof(Postfix)));
            Hooked = true;
            Log.Info("radial crossfeed: active");
        }
        catch (Exception ex)
        {
            Log.Error("radial crossfeed: hook failed", ex);
        }
    }

    private static void Postfix(ResourceManager __instance, Part.Connection connection, Part from, Part to, ref bool __result)
    {
        if (__result || !Config.Current.RadialCrossfeed) return;
        try
        {
            if (_required == null || _required(__instance) != ConnectorCapability.BulkFluid) return;
            Part.Connection.IConnector a = connection.Connectors[0], b = connection.Connectors[1];
            // a surface attachment: one end is a connector, the other the host part's body
            Part.Connector? mount = a as Part.Connector ?? b as Part.Connector;
            bool bodyEnd = a is Part || b is Part;
            if (mount == null || !bodyEnd) return;
            if (connection.HasEitherCapability(ConnectorCapability.DecouplerJoint)) return;
            Part child = mount.Parent.FullPart;
            Part host = (a is Part pa ? pa : (Part)b).FullPart;
            if (child.SubtreeModules.Get<Decoupler>().Length > 0 || host.SubtreeModules.Get<Decoupler>().Length > 0) return;
            __result = true;
        }
        catch
        {
            // leave KSA's answer
        }
    }
}
