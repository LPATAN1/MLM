using System;
using System.Linq;
using Brutal.ImGuiApi;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

internal static partial class HlsScreens
{
    // ------------------------------------------------------------------ CIENCIA (user 12-14: the surface science on the cabin's screens)

    /// <summary>The surface science of this HLS: its kit (locker, cart, set out), the samples aboard for the Earth, the stations' networks and the points.</summary>
    private static void Science()
    {
        string id = _host.Id;
        Card(16, 58, 310, 204, "SCIENCE");
        Text(30, 96, 44, F($"{SciLedger.Points:0}"), GreenC);
        Text(30, 150, 15, "SCIENCE POINTS", GreyC);
        Text(30, 184, 16, F($"{SciLedger.ReturnedKg:0.00} KG ON EARTH"), WhiteC);

        if (Econ.Money.On)
        {
            Text(30, 210, 13, F($"RESULTS TO SEND: {Econ.Money.Str(Econ.Findings.Waiting).ToUpperInvariant()}"), Econ.Findings.Waiting >= 1 ? AmberC : GreyC);
            if (Button(30, 228, 282, 28, "SEND TO NASA", Econ.Findings.Waiting >= 1)) Econ.Findings.Send("HLS");
        }

        Card(336, 58, 648, 204, "SURFACE KIT");
        int locker = SciWorld.Things.Count(t => t.W == Where.Locker && t.Host == id);
        int cage = SciWorld.Things.Count(t => t.W == Where.Cage && t.Host == id);
        int ground = SciWorld.Things.Count(t => t.W == Where.Ground && SciCatalog.Of(t.K).Instrument);
        int set = SciWorld.Things.Count(t => t.W == Where.Ground && t.Deployed && SciCatalog.Of(t.K).Instrument);
        Text(352, 96, 17, F($"IN THE CABINETS: {locker}"), WhiteC);
        Text(352, 126, 17, F($"IN THE ELEVATOR CAGE: {cage}"), WhiteC);
        Text(352, 156, 17, F($"ON THE GROUND: {ground} ({set} SET UP)"), set > 0 ? GreenC : WhiteC);
        var boxes = SciWorld.Things.Where(t => (t.K == Kind.SampleBox || t.K == Kind.ColdBox) && t.W == Where.Locker && t.Host == id).ToList();
        double kg = boxes.SelectMany(b => b.Samples).Sum(n => SciWorld.Samples.FirstOrDefault(s => s.No == n && !s.Returned)?.Kg ?? 0);
        Text(352, 186, 17, F($"SAMPLES ABOARD: {kg:0.00} KG IN {boxes.Count(b => b.Samples.Count > 0)} BOXES"), kg > 0 ? AmberC : GreyC);
        Text(352, 216, 13, "BOXES IN THE CABINETS GO HOME WITH THE SHIP", GreyC);

        Card(16, 272, 968, 206, "STATIONS");
        int row = 0;
        foreach (SciWorld.Net n in SciWorld.Nets.Take(5))
        {
            float y = 312 + row * 30;
            Text(34, y, 17, F($"STATION {row + 1}"), WhiteC);
            Text(220, y, 17, n.Live ? F($"{n.GenW:0} W / {n.LoadW:0} W") : "NO POWER", n.Live ? GreenC : RedC);
            Text(470, y, 17, F($"{n.Members.Count - 1} CONNECTED"), WhiteC);
            Text(700, y, 17, double.IsNaN(n.EarthEl) ? "-" : F($"EARTH {n.EarthEl * 180 / Math.PI:0.0}°"), n.EarthEl > 0 ? GreenC : AmberC);
            row++;
        }
        if (row == 0) Text(34, 330, 17, "NO CENTRAL STATION DEPLOYED", GreyC);
    }
}
