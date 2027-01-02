using System;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Game.Control;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;

namespace KittenJeb.Game;

/// <summary>The bar under the view while the player is in mission control: where to sit or stand, and the way out.</summary>
internal static partial class MissionMenu
{
    private static readonly (string eye, string name)[] RoomPlaces = { ("flight", "Room"), ("desk", "My desk"), ("wall", "Screens"), ("window", "Window"), ("terrace", "Terrace") };

    private static int _flightRow;

    /// <summary>Which flight the room follows (user 12-28: "como se cambiara entre ships si hay 2 ships y 2 boosters en los pads, o volando"): one button for each, four at a time.</summary>
    internal static void RoomFlights(ImDrawListPtr dl, float2 a, float w)
    {
        var l = ControlRoom.Data.Flights;
        Txt(dl, a + V(0, 5), Dim, "FOLLOW", 12);
        if (l.Count == 0) { Txt(dl, a + V(66, 5), Grey, "nothing of ours stands or flies anywhere", 13); return; }
        const int per = 4;
        int sheets = (l.Count + per - 1) / per;
        _flightRow = Math.Clamp(_flightRow, 0, sheets - 1);
        float right = sheets > 1 ? 74 : 0, k = (w - 66 - right - (per - 1) * 6) / per;
        for (int i = _flightRow * per; i < Math.Min(l.Count, (_flightRow + 1) * per); i++)
        {
            var f = l[i];
            float x = a.X + 66 + (i - _flightRow * per) * (k + 6);
            Pick(dl, V(x, a.Y), V(x + k, a.Y + 24), Fit($"{f.name}, {f.where}", k - 12, 13), f.on, () => { string[] q = f.id.Split('|'); ControlRoom.Choose(q[0], q[1]); });
        }
        if (sheets > 1) Pick(dl, V(a.X + w - 68, a.Y), V(a.X + w, a.Y + 24), $"more {_flightRow + 1}/{sheets}", false, () => _flightRow = (_flightRow + 1) % sheets);
    }

    /// <summary>The ticks for the voices and for the song of the ship's catch, and how loud (user 12-30).</summary>
    internal static void RoomVoices(ImDrawListPtr dl, float2 p)
    {
        var c = Config.Current;
        float x = p.X;
        void Tick(string t, bool on, Action act)
        {
            float w = 24 + W(t, 13);
            float2 a = V(x, p.Y), b = V(x + w, p.Y + 24), q = V(x, p.Y + 4);
            Rect(dl, q, q + V(16, 16), on ? Blue : new Col(18, 24, 34, 255));
            Hair(dl, q, q + V(16, 16), on || In(a, b) ? White : LineHi);
            if (on) { dl.AddLine(q + V(3.5f, 8.5f), q + V(6.8f, 12), White, 2); dl.AddLine(q + V(6.8f, 12), q + V(12.8f, 4.5f), White, 2); }
            Txt(dl, V(x + 22, p.Y + 5), on || In(a, b) ? White : Grey, t, 13);
            if (Hit(a, b)) { act(); Config.Save(); }
            x += w + 14;
        }
        Tick("SpaceX voices", c.Voices, () => c.Voices = !c.Voices);
        if (Radio.RadioOps.SongInstalled) Tick("Baby Come Back", c.CatchSong, () => c.CatchSong = !c.CatchSong);
        Pick(dl, V(x, p.Y), V(x + 24, p.Y + 24), "-", false, () => { c.VoiceVolume = Math.Max(.1, Math.Round(c.VoiceVolume - .1, 1)); Config.Save(); });
        Txt(dl, V(x + 24 + (44 - W($"{c.VoiceVolume * 100:0}%", 13)) / 2, p.Y + 5), White, $"{c.VoiceVolume * 100:0}%", 13);
        Pick(dl, V(x + 68, p.Y), V(x + 92, p.Y + 24), "+", false, () => { c.VoiceVolume = Math.Min(1, Math.Round(c.VoiceVolume + .1, 1)); Config.Save(); });
    }

    private const string RoomHow = "drag to look, wheel zoom, R/F height";
    private static void RoomTop(ImDrawListPtr dl, float2 a, float w)
    {
        float x = a.X + 12;
        foreach (var (eye, name) in RoomPlaces) { string q = eye; Pick(dl, V(x, a.Y + 10), V(x + 92, a.Y + 34), name, ControlRoom.Where == eye, () => ControlRoom.Go(q)); x += 98; }
        BigButton(dl, V(a.X + w - 104, a.Y + 8), V(a.X + w - 12, a.Y + 36), "Leave", true, false, GroundCam.Close);
        if (Radio.RadioOps.Installed) RoomVoices(dl, V(x + 8, a.Y + 10)); else Txt(dl, V(x + 10, a.Y + 14), Grey, Fit(RoomHow, a.X + w - 116 - x - 14, 13), 13);
    }

    private static void RoomBar(IGameViewport vp)
    {
        const float w = 1010, h = 126;
        float2 a = vp.Position + V((float)Math.Round((vp.Size.X - w) / 2), vp.Size.Y - h - 14);
        bool over = false;
        if (Program.DrawUI)
        {
            ImGui.SetNextWindowPos(a);
            ImGui.SetNextWindowSize(V(w, h));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
            ImGui.Begin("##kj_room_bar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking);
            ImGui.PopStyleVar(2);
            try
            {
                var dl = ImGui.GetWindowDrawList();
                _m = ImGui.GetIO().MousePos;
                over = _hover = ImGui.IsWindowHovered();
                _clicked = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
                Rect(dl, a, a + V(w, h), Ink);
                Hair(dl, a, a + V(w, h), Line);
                RoomTop(dl, a, w);
                float x;
                RoomFlights(dl, a + V(12, 42), w - 24);
                a += V(0, 34);
                x = a.X + 12;
                Txt(dl, V(x, a.Y + 43), Dim, "CONSOLES", 12);
                if (Radio.RadioOps.Installed) Txt(dl, V(x + 92, a.Y + 43), Grey, RoomHow, 12);
                var seats = ControlRoom.Plan!.Seats.Where(s => s.Name != "FLIGHT").ToList();
                float sw = (w - 24 - 8 * 6) / 9;
                for (int i = 0; i < seats.Count; i++)
                {
                    string q = "C" + i;
                    float sx = a.X + 12 + i * (sw + 6);
                    Pick(dl, V(sx, a.Y + 60), V(sx + sw, a.Y + 82), seats[i].Name, ControlRoom.Where == q, () => ControlRoom.Go(q));
                    int word = ControlRoom.Asking ? ControlRoom.Word(seats[i].Name) : -1;
                    if (word >= 0) Rect(dl, V(sx, a.Y + 82), V(sx + sw, a.Y + 85), Poll.PollPanel.Of(word));
                }
            }
            catch (Exception ex) { Log.Debug($"room bar: {ex.Message}"); }
            finally { ImGui.End(); }
        }
        GroundCam.Hands(over || Visible && !_mini && _hoverPanel);
    }
}
