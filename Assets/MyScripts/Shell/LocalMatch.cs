using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine.SceneManagement;

/// <summary>
/// A match this machine hosts for itself alone, on its own loopback address: the practice and the bot matches.
/// No sign-in, lobby or internet is involved; the arena and rules are the same as online.
/// </summary>
public static class LocalMatch
{
    /// <summary>The practice: alone with three target dummies and the tutorial.</summary>
    public static bool StartPractice()
    {
        MatchSetup.Clear();
        MatchSetup.Practice = true;
        MatchSetup.Skill = BotSkill.Rookie;
        return Host();
    }

    /// <summary>A match against the bots of one of the bot lobbies.</summary>
    public static bool StartBotMatch(BotLobby lobby)
    {
        MatchSetup.Clear();
        MatchSetup.Bots = lobby.Bots;
        MatchSetup.Skill = lobby.Skill;
        MatchSetup.Map = lobby.Map;
        MatchSetup.Mode = lobby.Mode;
        return Host();
    }

    // Starts hosting and loads the arena. False if it could not start.
    private static bool Host()
    {
        var network = NetworkManager.Singleton;
        var transport = network != null ? network.GetComponent<UnityTransport>() : null;
        if (transport == null || network.IsListening || network.ShutdownInProgress)
        {
            MatchSetup.Clear();
            return false;
        }

        MatchSetup.Local = true;

        // Only this machine plays: listen on the loopback, on the first port that is free.
        // Joining an online lobby later sets the transport back to Relay.
        for (ushort port = 7777; port < 7790; port++)
        {
            transport.SetConnectionData("127.0.0.1", port, "127.0.0.1");
            if (!network.StartHost()) continue;
            network.SceneManager.LoadScene(PartyMaps.Scene(MatchSetup.Practice ? 0 : MatchSetup.Map), LoadSceneMode.Single);
            return true;
        }

        MatchSetup.Clear();
        return false;
    }
}
