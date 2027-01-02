using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using KittenJeb.Core.Crafts;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>The mission menu's builds: how many satellites go aboard, the ship's number, and a build taken to the vehicle editor (user 12-17).</summary>
internal static partial class MissionMenu
{
    private static readonly int[] Aboard = { -1, -1 };      // satellites wanted on each pad's build, -1: all it carries
    private static bool _editorWas, _editorOurs;
    private static Vehicle? _flownBefore;

    private static Build? Find(string craft) => _builds.FirstOrDefault(b => b.Craft == craft);

    private static int SatsOn(int pad) => Find(Choice[pad]) is { Sats: > 0 } b ? Aboard[pad] < 0 ? b.Sats : Math.Min(Aboard[pad], b.Sats) : 0;

    private static void Choose(int pad, string craft)
    {
        if (Choice[pad] == craft) return;
        Choice[pad] = craft;
        Aboard[pad] = -1;
        PickFor(pad);
        _billAt = 0;
    }

    /// <summary>What a pad's build is called: its own name, or with the number aboard ("STARLINK 34": an ascent learnt with another load is not its own).</summary>
    private static string CraftName(string craft, int sats) =>
        Find(craft) is { Sats: > 0 } b && sats != b.Sats ? (craft.StartsWith("STARLINK", StringComparison.Ordinal) ? $"STARLINK {sats}" : $"{craft} {sats} SATS") : craft;

    private static string Title(string craft, int sats) =>
        Find(craft) is not { } b ? craft
        : b.Sats > 0 && (sats != b.Sats || craft == StarlinkCraft) && craft.StartsWith("STARLINK", StringComparison.Ordinal) ? sats == 0 ? "Starship, empty Starlink dispenser" : $"Starship + {sats} Starlink V3" : b.Label;

    /// <summary>The saved build's parts, with that many satellites aboard.</summary>
    private static PartTree? LoadBuild(string craft, int sats)
    {
        var saves = AccessTools.Property(typeof(VehicleSaves), "Saves")?.GetValue(null) as LookupCollection<VehicleSave>;
        if (saves == null || !saves.TryGet(craft, out VehicleSave save))
        {
            Log.Warn($"mission menu: craft '{craft}' not saved");
            return null;
        }
        if (Find(craft) is not { Sats: > 0 } b || sats == b.Sats) return save.Load(Program.MainViewport);
        // as KSA's own UncompressedVehicleSave.Load, from the file with satellites taken out (never written back)
        var xml = XDocument.Load(Path.Combine(VehiclesDir, craft, "vehicle.xml"));
        StarlinkLoad.Keep(xml, sats);
        using var reader = new StringReader(xml.ToString(SaveOptions.DisableFormatting));
        if (VehicleSaves.VehicleSerializer.Deserialize(reader) is not VehicleSaveData { RootPartInstance: { } root } data) return null;
        data.OnDataLoad(KSA.Mod.Empty);
        if (root.FindMissingParts() is { } missing) { Log.Warn($"mission menu: '{craft}' uses parts that are missing ({missing})"); return null; }
        root.DropStaleConnectors();
        PartTree tree = PartTree.Deserialize(new PartTreeData { Root = root, SequenceEnvironments = data.SequenceEnvironments, FuelLinks = data.FuelLinks, VehicleMission = data.VehicleMission });
        tree.ResourceGroupList.RepairCollapsedStages();
        Log.Info($"mission menu: '{craft}' with {sats} of its {b.Sats} satellites");
        return tree;
    }

    // ------------------------------------------------------------------ the ship's number
    /// <summary>The name the next ship gets: its number, or its build's name when they are not numbered.</summary>
    private static string NextName(string craftName)
    {
        var cfg = Config.Current.Starship;
        if (!cfg.NumberShips) return craftName;
        cfg.NextShipNumber = ShipNumber.NextFree(cfg.NextShipNumber, id => Universe.CurrentSystem!.All.TryGet(id, out Astronomical _));
        return ShipNumber.Name(cfg.NextShipNumber);
    }

    /// <summary>The number is used: which build it is stays noted (RendezvousLaunch.CraftKey), the next ship gets the next one.</summary>
    private static void NumberUsed(string name, string craftName)
    {
        var cfg = Config.Current.Starship;
        ShipNumber.Note(cfg.ShipCrafts, name, craftName);
        if (name == ShipNumber.Name(cfg.NextShipNumber)) cfg.NextShipNumber = cfg.NextShipNumber >= ShipNumber.Max ? 1 : cfg.NextShipNumber + 1;
        Config.Save();
        Log.Info($"mission menu: '{name}' is a {craftName}; next ship S{cfg.NextShipNumber}");
    }

    // ------------------------------------------------------------------ the editor
    /// <summary>EDIT IN VAB: KSA's own editor with the pad's build in it, as File - Build New Vehicle and a double click on the save.
    /// Saved there under a name of its own, it is in this menu's list when the editor closes.</summary>
    private static void OpenInEditor(int pad)
    {
        string craft = Choice[pad];
        if (Busy || craft.Length == 0 || Program.IsEditorOpen) return;
        try
        {
            int sats = SatsOn(pad);
            PartTree? tree = LoadBuild(craft, sats);
            if (tree == null) { _status = $"'{craft}' did not load (see the log)."; return; }
            _flownBefore = Program.ControlledVehicle;
            Program.Editor = new VehicleEditor(Program.ControlledVehicle, newVehicle: true);
            Program.ControlledVehicle = null;
            Program.EditorFlag = true;
            // never the name of a build this list leaves out: saved under it, the edited one would not be seen
            string name = CraftName(craft, sats);
            Program.Editor.EditingSpace.Id = SmallerLoads.Contains(name) ? name + " B" : name;
            Program.Editor.LoadVehicle(tree);
            _editorWas = _editorOurs = true;
            _status = "";
            Log.Info($"mission menu: '{craft}' ({tree.Count} parts) in the vehicle editor");
        }
        catch (Exception ex) { _status = $"The editor did not open ({ex.Message})."; Log.Error("mission menu: opening the editor", ex); }
    }

    /// <summary>In the editor the menu waits; when it closes the list is read again, and the menu is back unless something was launched.</summary>
    private static bool InEditor()
    {
        if (Program.IsEditorOpen) { _editorWas = true; return true; }
        if (!_editorWas) return false;
        _editorWas = false;
        Scan();
        for (int i = 0; i < 2; i++) if (Choice[i].Length > 0 && Find(Choice[i]) == null) Choose(i, "");
        bool launched = Program.ControlledVehicle != null && Program.ControlledVehicle != _flownBefore;
        if (_editorOurs) { Visible = !launched; }
        if (!double.IsNaN(_speedBefore)) { if (!launched && Universe.GetSimulationSpeed() == 0) Universe.SetSimulationSpeed(_speedBefore, false); _speedBefore = double.NaN; }
        _editorOurs = false;
        _flownBefore = null;
        return false;
    }
}
