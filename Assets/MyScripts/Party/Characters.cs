using UnityEngine;

/// <summary>
/// The archers a player can be. The order matches <see cref="PartyAssets.characters"/> and the arena's
/// <c>GameManager</c> prefab list: 0 Elf, 1 Blacksmith, 2 Rider, 3 Soldier. The choice is only a look.
/// </summary>
public static class Characters
{
    public const int Count = 4;

    /// <summary>English names, shown through <see cref="Loc"/>.</summary>
    public static readonly string[] Names = { "Elf", "Blacksmith", "Rider", "Soldier" };

    public static int Clamp(int model) => Mathf.Clamp(model, 0, Count - 1);

    public static string Name(int model) => Loc.T(Names[Clamp(model)]);

    public static GameObject Prefab(int model)
    {
        var assets = PartyAssets.Instance;
        if (assets == null || assets.characters == null || assets.characters.Length == 0) return null;
        return assets.characters[Clamp(model) % assets.characters.Length];
    }
}
