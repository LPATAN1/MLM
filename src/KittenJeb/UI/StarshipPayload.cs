using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.UI;

/// <summary>The STARSHIP tab's block for a Starship V3 Cargo: what is in its bay, DEPLOY PAYLOAD, the doors by hand.</summary>
internal static partial class MainWindow
{
    private static string _payloadMsg = "";

    private static void DrawPayload(Vehicle v)
    {
        ImGui.SeparatorText(Lang.S("Payload bay"));
        Part? root = PayloadBay.Payload(v);
        bool ride = Game.Rideshare.RideOps.KindOf(root) >= 0;
        if (root != null)
        {
            Gui.Row("Aboard", PayloadBook.NameOf(v), Gui.Green);
            double t = PayloadBay.MassOf(root).Kg / 1000;
            Gui.Row("Payload mass", $"{t:0.0} t / {PayloadRoom.MaxKg / 1000:0} t", t > PayloadRoom.MaxKg / 1000 ? Gui.Red : Gui.Green);
        }
        else Gui.Row("Aboard", Lang.S("the bay is empty"));
        bool open = PayloadBay.DoorsOpen(v), kit = Game.MarsBase.MarsLift.IsKit(root);
        Gui.Row("Doors", Lang.S(open ? "all open" : "all shut"), open ? Gui.Orange : Gui.Green);
        if (PayloadDeploy.IsRunning(v))
        {
            Gui.Row("Sequence", Lang.S(PayloadDeploy.Status(v)), Gui.Green);
            ImGui.ProgressBar((float)PayloadDeploy.Done(v), new float2(220, 6), "");
            if (ImGui.Button(Lang.S(ride ? "KEEP THE REST ABOARD" : "KEEP THE PAYLOAD ABOARD"), new float2(220, 28))) _payloadMsg = PayloadDeploy.Abort(v);
            Gui.Tip("Before the adapter lets go: the doors shut and nothing leaves. After that there is nothing to call off.");
        }
        else
        {
            if (root != null && !kit && ImGui.Button(Lang.S(ride ? "RELEASE THE SATELLITES" : "DEPLOY PAYLOAD"), new float2(220, 28))) _payloadMsg = PayloadDeploy.Start(v);
            if (root != null && !kit) Gui.Tip("Turns the bay to the way the ship flies, opens the doors, lets the payload go, backs off with two taps of the thrusters and shuts the doors. Only in space.");
            if (ImGui.Button(Lang.S(open ? "SHUT THE BAY DOORS" : "OPEN THE BAY DOORS"), new float2(220, 28))) _payloadMsg = PayloadDeploy.Doors(v, !open);
            Gui.Tip("They shut by themselves before an ascent, a landing or in the air.");
            string why = PayloadDeploy.NotHere(v);
            if (why.Length > 0) ImGui.TextDisabled(Lang.S(why));
        }
        if (_payloadMsg.Length > 0) ImGui.TextDisabled(Lang.S(_payloadMsg));
    }
}
