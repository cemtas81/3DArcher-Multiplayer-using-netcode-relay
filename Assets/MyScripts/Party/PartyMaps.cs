using System;

/// <summary>
/// The arenas a match can be played on: each is a scene in the build with the same network setup, its own
/// island and its own party props. Index 0 is the first map; practice is always played there.
/// </summary>
public static class PartyMaps
{
    private static readonly string[] s_Scenes = { "ArcherTagMultiplayer", "Party_Castle", "Party_Camp" };
    private static readonly string[] s_Names = { "Forest Island", "Castle Courtyard", "War Camp" };

    /// <summary>A value meaning "pick one at random when the match starts".</summary>
    public const int Random = -1;

    public static int Count => s_Scenes.Length;

    public static int Clamp(int map) => map < 0 || map >= s_Scenes.Length ? 0 : map;

    public static string Scene(int map) => s_Scenes[Clamp(map)];

    public static string Name(int map) => map == Random ? Loc.T("Random") : Loc.T(s_Names[Clamp(map)]);

    /// <summary>A map for a match: the one chosen, or any of them for <see cref="Random"/>.</summary>
    public static int Resolve(int map) => map == Random ? UnityEngine.Random.Range(0, s_Scenes.Length) : Clamp(map);

    /// <summary>True for the scene of any arena.</summary>
    public static bool IsArena(string scene) => Array.IndexOf(s_Scenes, scene) >= 0;

    public static string ModeName(PartyMode mode) => Loc.T(mode == PartyMode.KingOfTheHill ? "King of the Hill" : "Deathmatch");

    /// <summary>"Castle Courtyard • King of the Hill", for lists.</summary>
    public static string Describe(int map, PartyMode mode) => Name(map) + "  •  " + ModeName(mode);
}
