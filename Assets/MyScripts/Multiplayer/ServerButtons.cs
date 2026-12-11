using TMPro;
using Unity.Netcode;
using UnityEngine;

public class ServerButtons : NetworkBehaviour
{
    [SerializeField] private TextMeshProUGUI networkText;
    [SerializeField] private NetworkVariable<int> playersIn=new NetworkVariable<int>(0,NetworkVariableReadPermission.Everyone);
    private void Update()
    {
        // "Players in" was a test overlay; the match scoreboard shows who is playing.
        if (networkText != null && networkText.gameObject.activeSelf) networkText.gameObject.SetActive(false);
        if (!IsServer || NetworkManager.Singleton == null) return;
        playersIn.Value = NetworkManager.Singleton.ConnectedClientsList.Count;
       
    }
    public void StartServer()
    {
        if (!NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.StartServer();
    }
    public void StartHost()
    {
        if (!NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.StartHost();
    }
    public void StartClient()
    {
        if (!NetworkManager.Singleton.IsListening)
            NetworkManager.Singleton.StartClient();
    }
}
