using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Who a character belongs to: a person, known by their client id, or a bot that the host runs. Every peer
/// can read it, so names, scores and kill credit work the same way for both.
/// </summary>
/// <remarks>
/// A bot's character is owned by the server, so on the host <c>IsOwner</c> is true for it. Code that reads the
/// mouse and keyboard or moves the camera must ask <see cref="IsLocalHuman"/> instead.
/// </remarks>
public class PartyPlayer : NetworkBehaviour
{
    /// <summary>Bot ids start here, far above any client id.</summary>
    public const ulong FirstBotId = 1UL << 40;

    public static bool IsBotId(ulong id) => id >= FirstBotId && id != ulong.MaxValue;

    private static readonly List<PartyPlayer> s_Spawned = new List<PartyPlayer>();

    /// <summary>Every spawned character on this peer, people and bots.</summary>
    public static IReadOnlyList<PartyPlayer> All => s_Spawned;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetRegistry() => s_Spawned.Clear(); // Play mode starts without a domain reload here

    // 0 for a person; a bot's id otherwise. It never changes once the character exists, so it travels with the
    // spawn itself (OnSynchronize) and every peer knows it before any part of the character runs OnNetworkSpawn.
    private ulong botId;

    /// <summary>The id the scores and kill feed use: the client id of a person, or the bot's id.</summary>
    public ulong Id => botId != 0 ? botId : OwnerClientId;

    public bool IsBot => botId != 0;

    /// <summary>True only on the peer of the person who plays this character.</summary>
    public bool IsLocalHuman => IsOwner && !IsBot;

    /// <summary>Server, before the character is spawned: makes it a bot with this id.</summary>
    public void ServerMakeBot(ulong id) => botId = id;

    protected override void OnSynchronize<T>(ref BufferSerializer<T> serializer)
    {
        serializer.SerializeValue(ref botId);
        base.OnSynchronize(ref serializer);
    }

    public override void OnNetworkSpawn()
    {
        if (!s_Spawned.Contains(this)) s_Spawned.Add(this);
    }

    public override void OnNetworkDespawn() => s_Spawned.Remove(this);

    public static bool TryGet(ulong id, out PartyPlayer player)
    {
        foreach (var candidate in s_Spawned)
        {
            if (candidate != null && candidate.Id == id)
            {
                player = candidate;
                return true;
            }
        }
        player = null;
        return false;
    }

    /// <summary>The player id of the character a component belongs to.</summary>
    public static ulong IdOf(Component part)
    {
        if (part == null) return 0;
        var player = part.GetComponentInParent<PartyPlayer>();
        if (player != null) return player.Id;
        return part is NetworkBehaviour behaviour ? behaviour.OwnerClientId : 0;
    }

    /// <summary>True when the character a component belongs to is played by the person on this peer.</summary>
    public static bool IsLocalHumanOf(NetworkBehaviour part)
    {
        if (part == null) return false;
        var player = part.GetComponent<PartyPlayer>();
        return player != null ? player.IsLocalHuman : part.IsOwner;
    }

    /// <summary>True when the character a component belongs to is a bot.</summary>
    public static bool IsBotOf(Component part)
    {
        if (part == null) return false;
        var player = part.GetComponentInParent<PartyPlayer>();
        return player != null && player.IsBot;
    }
}
