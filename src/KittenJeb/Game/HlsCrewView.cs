using System;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// First person on foot as in any game (user 12-25: "cuesta muchisimo moverse y hacer cosas"): the mouse looks without holding a button, WASD goes that way
/// (A and D sidestep, S backs), a dot in the middle of the view points and the left button uses what is under it. Alt frees the cursor, as in KSA's seat
/// view; a menu, a mini game or a window frees it by itself. The seat view is KSA's own IVA and is not touched.
/// </summary>
internal static partial class HlsCrew
{
    private static readonly Gaze Look = new();
    private static double _lookAt;
    private static double3 _bodyWas;
    private static double2 _cursorWas = new(double.NaN, 0);
    private static bool _wasCaptured;
    private static AccessTools.FieldRef<KittenEva, CharacterControlInputs>? _chars;
    private static System.Reflection.MethodInfo? _prepChar;

    /// <summary>The picture is through a kitten's eyes now (not the map, the orbit view or the RTS meanwhile).</summary>
    public static bool Looking => FirstPerson && _fpKitten is { IsDisposed: false } && !StarAntRts.On && !Program.IsEditorOpen && ViewportRegistry.MainViewport.Mode == CameraMode.Fixed;

    /// <summary>The mouse turns the head: no cursor on the screen, the dot in the middle points.</summary>
    public static bool Captured => Looking && Program.GetCursorMode() == GlfwCursorMode.Disabled;

    /// <summary>What points at screens, handles and things: the dot in first person, the cursor otherwise.</summary>
    public static float2 Pointer() => Captured ? Middle : ImGui.GetMousePos();

    /// <summary>The cursor for the panels over the picture: nowhere while the mouse turns the head.</summary>
    public static float2 FreeMouse() => Captured ? new float2(-1e5f, -1e5f) : ImGui.GetMousePos();

    private static float2 Middle { get { IGameViewport vp = Program.MainViewport; return vp.Position + new float2(vp.Size.X * 0.5f, vp.Size.Y * 0.5f); } }

    private static bool WantsCursor()
    {
        var io = ImGui.GetIO();
        return io.KeyAlt || io.WantTextInput || Program.IsWindowOpen || Program.IsModalOpen() || !WindowFocus.MouseLooks
            || Sci.SciInteract.MenuOpen || Sci.SciGames.Active != null || Base.HabScreens.Seated || HlsPoll.Open || MissionMenu.NeedsMouse || UI.SitePicker.Active
            || Base.BaseUi.PlacingWhat.Length > 0 || Base.GameHud.WaitsForMouse;
    }

    private static void ApplyView(Harmony h)
    {
        h.Patch(AccessTools.DeclaredMethod(typeof(Controller), nameof(Controller.GetCursorMode)), postfix: new HarmonyMethod(typeof(HlsCrew), nameof(CursorModePostfix)));
        _chars = AccessTools.FieldRefAccess<KittenEva, CharacterControlInputs>("_characterControlInputs");
        _prepChar = AccessTools.Method(typeof(Vehicle), "PrepareCharacterWorkerState");
        // before the robots' own (Optimus.PrepareWorkerPostfix), which hands these inputs on with its tuning
        h.Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.PrepareWorker)), postfix: new HarmonyMethod(typeof(HlsCrew), nameof(PrepareWorkerPostfix)) { priority = Priority.First });
    }

    private static void CursorModePostfix(Controller __instance, ref GlfwCursorMode __result)
    {
        if (__instance is FixedController && Looking && ReferenceEquals(__instance, ViewportRegistry.MainViewport.FixedController) && !WantsCursor()) __result = GlfwCursorMode.Disabled;
    }

    /// <summary>Its body faces where it looks: CameraUpCce three times as long says so to Optimus.StepGroundedPostfix (only a flying suit reads it otherwise,
    /// so only on its feet).</summary>
    private static void PrepareWorkerPostfix(KittenEva __instance)
    {
        try
        {
            if (!ReferenceEquals(__instance, _fpKitten) || !Looking || _chars == null || _prepChar == null) return;
            if (__instance.LocomotionState.Mode != LocomotionMode.Grounded || Sent(__instance)) return;
            ref CharacterControlInputs ci = ref _chars(__instance);
            ci.CameraUpCce *= 3f;
            if (Optimus.Of(__instance) == null) _prepChar.Invoke(__instance, new object[] { ci, KittenLocomotionTuning.Current });
        }
        catch (Exception ex) { Log.Debug($"first person walk: {ex.Message}"); }
    }

    private static bool Sent(KittenEva k) => Optimus.Of(k) is { Goal: not null };

    /// <summary>What it stands in: the frame its look is kept in, and which way is up there (null: loose in space).</summary>
    private static (object frame, doubleQuat toWorld, double3? up) Stands(KittenEva k)
    {
        bool flies = k.LocomotionState.Mode == LocomotionMode.Mmu;
        if ((flies || HlsDecks.Indoors(k)) && HlsElevator.NearbyHls(k, 60) is Vehicle host)
            return (host.Id, host.Body2Cce, double3.Normalize(new double3(1, 0, 0).Transform(host.Body2Cce)));
        if (k.Parent is Celestial c)
        {
            double3 r = k.GetPositionEcl() - c.GetPositionEcl();
            if (!flies || r.Length() - c.MeanRadius < 10000) return (c.Id, c.GetCcf2Cce(), double3.Normalize(r));
        }
        return ("space", doubleQuat.Identity, null);
    }

    /// <summary>How far the mouse turns the head this frame (rad): KSA's own sensitivity, the seat's, less the more it is zoomed in.</summary>
    private static (double dx, double dy) MouseTurn()
    {
        double2 at = double2.Unpack(Cursor.DesktopPosition), was = _cursorWas;
        bool captured = Captured;
        // the cursor jumps as it is taken and given back: that is no turn
        bool turns = captured == _wasCaptured && !double.IsNaN(was.X) && WindowFocus.MouseLooks
                     && (captured || ImGui.IsMouseDown(ImGuiMouseButton.Right) && !ImGui.GetIO().WantCaptureMouse);
        _cursorWas = at; _wasCaptured = captured;
        if (!turns) return (0, 0);
        double k = GameSettings.Current.Input.LookSensitivity / 100.0 / 250 / Math.Max(1, _zoom);
        return ((at.X - was.X) * k, (at.Y - was.Y) * k);
    }

    private static bool _dotWas;

    /// <summary>The dot, the line of keys, and the cursor put in the middle when it is given back (over the menu just opened).</summary>
    private static void ViewUpdate()
    {
        bool dot = Captured;
        if (_dotWas && !dot && Looking && WindowFocus.MouseLooks)
        {
            var io = ImGui.GetIO();
            io.MousePos = Middle;
            io.WantSetMousePos = true;
            _cursorWas = new(double.NaN, 0);
        }
        _dotWas = dot;
        if (!Looking || UI.Gui.Hidden || Program.IsWindowOpen) return;
        IGameViewport vp = Program.MainViewport;
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        if (dot)
        {
            dl.AddCircleFilled(Middle, 3.5f, new ImColor8(0, 0, 0, 150), 12);
            dl.AddCircleFilled(Middle, 2.2f, new ImColor8(255, 255, 255, 230), 12);
        }
        string keys = !dot && !ImGui.GetIO().KeyAlt ? "Cursor free (a menu is open): hold the right button to look   V: leave" : (_fpKitten!.HasGrabCandidate ? $"{Input.GetAssignmentString(InputAction.Grab)}: grab the ladder   " : "") + "Left click: use what the dot is on   Hold ALT: cursor   V: leave";
        float2 at = vp.Position + new float2(vp.Size.X / 2f - 3.6f * keys.Length, vp.Size.Y - 34);
        dl.AddRectFilled(at - new float2(8, 4), at + new float2(7.2f * keys.Length + 8, 19), new ImColor8(5, 10, 18, 140));
        dl.AddText(at, new ImColor8(215, 225, 235, 220), keys);
    }
}
