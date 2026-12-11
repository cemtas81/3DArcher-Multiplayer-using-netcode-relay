using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;

public static class Authentication
{
    public static string PlayerId { get; private set; }

    /// <summary>False until signing in has worked; online matches need it, bot matches do not.</summary>
    public static bool SignedIn => !string.IsNullOrEmpty(PlayerId);

    private static int profileCounter = 0;
    private static readonly object counterLock = new object();
    public static async Task Login()
    {
        if (UnityServices.State == ServicesInitializationState.Uninitialized)
        {
            var options = new InitializationOptions();

            // Use a unique profile for each editor instance to differentiate the clients
            options.SetProfile(GetUniqueProfile());

            await UnityServices.InitializeAsync(options);
        }

        if (!AuthenticationService.Instance.IsSignedIn)
        {
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        // Also covers the case where something else already signed in; lobby calls need the id either way.
        PlayerId = AuthenticationService.Instance.PlayerId;
    }


    private static string GetUniqueProfile()
    {
        lock (counterLock)
        {
            profileCounter++;
            return "Player_" + profileCounter.ToString() + VirtualPlayerSuffix();
        }
    }

    // Multiplayer Play Mode virtual players are separate processes that share the main Editor's
    // saved sign-in token, so the same profile name signs all of them in as one player.
    // Each virtual player runs from Library/VP/<id>, which gives it a stable name of its own.
    private static string VirtualPlayerSuffix()
    {
#if UNITY_EDITOR
        const string marker = "/Library/VP/";
        string path = UnityEngine.Application.dataPath.Replace('\\', '/');
        int start = path.IndexOf(marker);
        if (start >= 0)
        {
            start += marker.Length;
            int end = path.IndexOf('/', start);
            string id = end > start ? path.Substring(start, end - start) : path.Substring(start);
            return "_" + id;
        }
#endif
        return string.Empty;
    }
}