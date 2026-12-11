using UnityEngine;
using UnityEngine.SceneManagement;

public class AuthenticationManager : MonoBehaviour {

    public async void LoginAnonymously() {
        using (new Load("Logging you in...")) {
            try {
                await Authentication.Login();
            }
            catch (System.Exception e) {
                // No connection: the lobby still offers the bot matches, and a way to try again.
                Debug.LogWarning("Could not sign in, playing offline: " + e.Message);
            }
            _ = SceneManager.LoadSceneAsync("Lobby");
        }
    }
}