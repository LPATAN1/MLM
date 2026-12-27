namespace KittenJeb.Game;

/// <summary>Which of the towers a vehicle comes to. A ship never comes to one with a booster on its mount or somebody in its arms (user 12-27).</summary>
internal static class CatchChoice
{
    /// <summary>`first`: the one it would go to. `apart`: how far each stands from that one (m). -1: a ship with no free one: it stays up there.</summary>
    public static int Pick(int first, double[] apart, bool[] taken, bool ship)
    {
        if (first < 0 || !taken[first]) return first;
        int best = -1;
        for (int i = 0; i < apart.Length; i++) if (i != first && !taken[i] && apart[i] < 5_000 && (best < 0 || apart[i] < apart[best])) best = i;
        return best >= 0 || ship ? best : first;
    }
}
