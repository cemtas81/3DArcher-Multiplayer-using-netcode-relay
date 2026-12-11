using System.Collections.Generic;
using UnityEngine;

/// <summary>A ready match against bots, listed with the online matches.</summary>
public readonly struct BotLobby
{
    public readonly string Id;
    public readonly string Name; // English; shown through Loc
    public readonly BotSkill Skill;
    public readonly int Bots;
    public readonly int Map;          // see PartyMaps
    public readonly PartyMode Mode;

    public BotLobby(string id, string name, BotSkill skill, int bots, int map = 0, PartyMode mode = PartyMode.Deathmatch)
    {
        Id = id;
        Name = name;
        Skill = skill;
        Bots = bots;
        Map = map;
        Mode = mode;
    }
}

/// <summary>
/// The bot matches on offer: between one and six each time the game starts, from easy at the top to extreme
/// at the bottom, each with one to six bots, on the maps in turn and with the modes taking turns. They are
/// played on this machine, so they work without internet.
/// </summary>
public static class BotLobbies
{
    public const int MinLobbies = 1;
    public const int MaxLobbies = 6;
    public const int MinBots = 1;
    public const int MaxBots = 6;

    private static readonly string[][] s_Names =
    {
        new[] { "Training Grounds", "Rookie Cove" },   // Rookie
        new[] { "Sunny Shore", "Calm Bay" },           // Easy
        new[] { "Windy Ridge", "Archer's Rest" },      // Medium
        new[] { "Hawk's Nest", "Sharp Eyes" },         // Hard
        new[] { "No Mercy", "Dead Eye Arena" },        // Extreme
    };

    private static List<BotLobby> s_Lobbies;

    public static IReadOnlyList<BotLobby> All
    {
        get
        {
            if (s_Lobbies == null) Generate();
            return s_Lobbies;
        }
    }

    /// <summary>The colour that marks a skill level, green for easy through red for extreme.</summary>
    public static Color SkillColor(BotSkill skill) => skill switch
    {
        BotSkill.Rookie => new Color(0.45f, 0.85f, 1f),
        BotSkill.Easy => new Color(0.45f, 1f, 0.5f),
        BotSkill.Medium => new Color(1f, 0.85f, 0.3f),
        BotSkill.Hard => new Color(1f, 0.55f, 0.22f),
        _ => new Color(1f, 0.28f, 0.28f),
    };

    /// <summary>The English name of a skill level, for Loc.</summary>
    public static string SkillName(BotSkill skill) => skill switch
    {
        BotSkill.Rookie => "Rookie",
        BotSkill.Easy => "Easy",
        BotSkill.Medium => "Medium",
        BotSkill.Hard => "Hard",
        _ => "Extreme",
    };

    // Levels spread evenly from the easy end to Extreme; with five or six lobbies the list starts at Rookie,
    // and a single lobby is an easy one.
    private static void Generate()
    {
        int count = Random.Range(MinLobbies, MaxLobbies + 1);
        int first = count >= 5 ? (int)BotSkill.Rookie : (int)BotSkill.Easy;
        int last = (int)BotSkill.Extreme;
        var used = new HashSet<string>();
        int firstMap = Random.Range(0, PartyMaps.Count), firstMode = Random.Range(0, 2);
        s_Lobbies = new List<BotLobby>(count);
        for (int i = 0; i < count; i++)
        {
            int level = count == 1 ? first : Mathf.RoundToInt(Mathf.Lerp(first, last, i / (float)(count - 1)));
            var names = s_Names[level];
            string name = names[Random.Range(0, names.Length)];
            if (!used.Add(name)) name = names[0] == name ? names[1] : names[0];
            used.Add(name);
            s_Lobbies.Add(new BotLobby("bots" + i, name, (BotSkill)level, Random.Range(MinBots, MaxBots + 1),
                (firstMap + i) % PartyMaps.Count, (PartyMode)((firstMode + i) % 2)));
        }
    }

    // A new set each time Play mode starts, as each launch of the game gets one.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => s_Lobbies = null;
}
