/// <summary>How well bots play, from a rookie who mostly misses to one who rarely does.</summary>
public enum BotSkill : byte { Rookie = 0, Easy = 1, Medium = 2, Hard = 3, Extreme = 4 }

/// <summary>How a match is won: the most kills, or the most time alone on the hill.</summary>
public enum PartyMode : byte { Deathmatch = 0, KingOfTheHill = 1 }

/// <summary>
/// What the person starting a match chose for it: map, mode, bots, their skill, and whether it is played on this
/// machine only.
/// The host reads it when the arena loads; other peers ignore it.
/// </summary>
public static class MatchSetup
{
    /// <summary>Most characters in one match, people and bots together.</summary>
    public const int MaxCharacters = 8;

    /// <summary>Target dummies in a practice.</summary>
    public const int PracticeDummies = 3;

    public static int Bots;
    public static BotSkill Skill = BotSkill.Medium;
    public static PartyMode Mode = PartyMode.Deathmatch;

    /// <summary>The arena, an index into <see cref="PartyMaps"/>.</summary>
    public static int Map;

    /// <summary>True for the practice: alone, shooting at dummies, with the tutorial.</summary>
    public static bool Practice;

    /// <summary>True when this machine hosts the match for itself only (a practice or a bot match): no sign-in, no internet.</summary>
    public static bool Local;

    // Play mode starts without a domain reload in this project, so a match stopped half-way must not carry over.
    [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
    public static void Clear()
    {
        Bots = 0;
        Skill = BotSkill.Medium;
        Mode = PartyMode.Deathmatch;
        Map = 0;
        Practice = false;
        Local = false;
    }
}
