using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace KittenJeb.Game.Control;

/// <summary>A place or a direction in the room's own frame: x to the right, y ahead (towards the pads), z up from the front row's floor.</summary>
internal readonly record struct C3(double X, double Y, double Z)
{
    public static C3 operator +(C3 a, C3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static C3 operator -(C3 a, C3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static C3 operator *(C3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static double Dot(C3 a, C3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static C3 Cross(C3 a, C3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public double Len => Math.Sqrt(Dot(this, this));
}

/// <summary>A pane of glass that is drawn on: its middle, the way to its right and up, its size (m) and that of what is drawn (units).</summary>
internal sealed record Pane(string Id, C3 C, C3 R, C3 U, double W, double H, float VW, float VH)
{
    public C3 N => C3.Cross(R, U);          // towards who looks at it
    public C3 At(double u, double v) => C + R * ((u - 0.5) * W) + U * ((0.5 - v) * H);
}

internal sealed record Seat(string Name, double X, double Y, double Z, C3? Lamp);
internal sealed record Eye(string Id, C3 At, double Yaw, double Pitch, double Fov);

/// <summary>Where everything of the control room is (tools/control/room.py writes it: the model and the code cannot disagree).</summary>
internal sealed class ControlPlan
{
    public double Floor;
    public readonly Dictionary<string, Pane> Panes = new();
    public readonly List<Seat> Seats = new();
    public readonly Dictionary<string, Eye> Eyes = new();
    public readonly List<C3> Lights = new();
    public double X0, X1, Y1, H, Terrace;

    // its place on the roof of the offices, in the Starfactory's frame (Plant/PlantSite.cs); it looks at the pads past the right of its screens
    public const double F = 444.5, L = -132, Roof = 25.6, Head = 10 * Math.PI / 180;

    public static ControlPlan Load(string file)
    {
        using JsonDocument d = JsonDocument.Parse(File.ReadAllText(file));
        static C3 P(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());
        var r = d.RootElement;
        var p = new ControlPlan { Floor = r.GetProperty("floor").GetDouble() };
        foreach (JsonElement s in r.GetProperty("screens").EnumerateArray())
        {
            string id = s.GetProperty("id").GetString()!;
            p.Panes[id] = new Pane(id, P(s.GetProperty("c")), P(s.GetProperty("r")), P(s.GetProperty("u")), s.GetProperty("w").GetDouble(), s.GetProperty("h").GetDouble(), s.GetProperty("vw").GetSingle(), s.GetProperty("vh").GetSingle());
        }
        foreach (JsonElement s in r.GetProperty("seats").EnumerateArray())
            p.Seats.Add(new Seat(s.GetProperty("name").GetString()!, s.GetProperty("x").GetDouble(), s.GetProperty("y").GetDouble(), s.GetProperty("z").GetDouble(), s.TryGetProperty("lamp", out var l) ? P(l) : null));
        foreach (JsonProperty e in r.GetProperty("eyes").EnumerateObject())
            p.Eyes[e.Name] = new Eye(e.Name, P(e.Value.GetProperty("at")), e.Value.GetProperty("yaw").GetDouble(), e.Value.GetProperty("pitch").GetDouble(), e.Value.GetProperty("fov").GetDouble());
        foreach (JsonElement l in r.GetProperty("lights").EnumerateArray()) p.Lights.Add(P(l));
        double[] z = r.GetProperty("size").EnumerateArray().Select(q => q.GetDouble()).ToArray();
        (p.X0, p.X1, p.Y1, p.H, p.Terrace) = (z[0], z[1], z[2], z[3], z[4]);
        return p;
    }

    /// <summary>The room's frame in the Starfactory's: ahead f, to the left l, up z.</summary>
    public (double f, double l, double z) ToPlant(C3 p) => (F + p.Y * Math.Cos(Head) + p.X * Math.Sin(Head), L + p.Y * Math.Sin(Head) - p.X * Math.Cos(Head), Roof + Floor + p.Z);

    /// <summary>The way someone looks: yaw to the right and pitch up, in degrees.</summary>
    public static C3 Look(double yaw, double pitch)
    {
        double y = yaw * Math.PI / 180, p = pitch * Math.PI / 180;
        return new C3(Math.Sin(y) * Math.Cos(p), Math.Cos(y) * Math.Cos(p), Math.Sin(p));
    }

    /// <summary>The panes that are drawn live from an eye. Everything drawn goes over the picture, so only what nothing stands before: the wall, and the three of one's own desk.</summary>
    public IEnumerable<Pane> Live(string eye)
    {
        if (eye is "window" or "terrace") yield break;
        foreach (string w in Wall) yield return Panes[w];
        string own = eye is "flight" or "desk" ? "F" : eye.StartsWith('C') ? eye + "_" : "";
        if (own.Length > 0) for (int i = 0; i < 3; i++) yield return Panes[own + i];
    }
    public static readonly string[] Wall = { "main", "L1", "L2", "R1", "R2", "strip" };

    /// <summary>Which of the checks each console looks after (LaunchPoll's lines).</summary>
    public static readonly (string seat, string line)[] Duty =
    {
        ("BOOSTER", "Booster engines"), ("B GIMBAL", "Booster engines swing"), ("GRID FINS", "Grid fins"), ("SHIP", "Ship engines"), ("S GIMBAL", "Ship engines swing"), ("FLAPS", "Flaps"),
        ("PROP", "Propellant"), ("TOWER", "Tower and mount"), ("RANGE", "Sky over the pad"),
    };
}
