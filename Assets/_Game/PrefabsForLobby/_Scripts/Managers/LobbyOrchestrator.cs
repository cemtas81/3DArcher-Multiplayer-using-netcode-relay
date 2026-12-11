using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.SceneManagement;

#pragma warning disable CS4014

public enum LobbyView { List, Create, Room }

/// <summary>
///     Lobby orchestrator. I put as much UI logic within the three sub screens,
///     but the transport and RPC logic remains here. It's possible we could pull
/// </summary>
public class LobbyOrchestrator : NetworkBehaviour {
    [SerializeField] private MainLobbyScreen _mainLobbyScreen;
    [SerializeField] private CreateLobbyScreen _createScreen;
    [SerializeField] private RoomScreen _roomScreen;

    public static LobbyOrchestrator Instance { get; private set; }

    /// <summary>Raised when the lobby moves between the match list, the create form and the waiting room.</summary>
    public static event Action<LobbyView> ViewChanged;

    public LobbyView View { get; private set; } = LobbyView.List;

    /// <summary>Who is in the waiting room, and whether each is ready.</summary>
    public IReadOnlyDictionary<ulong, bool> Players => _playersInLobby;

    // The sample's own screens, used only when the scene has no LobbyMenu drawing the lobby instead.
    private bool _classicScreens = true;

    private void Awake() {
        Instance = this;
    }

    private void Start() {
        _classicScreens = FindFirstObjectByType<LobbyMenu>(FindObjectsInactive.Include) == null;
        Show(LobbyView.List);

        CreateLobbyScreen.LobbyCreated += CreateLobby;
        LobbyRoomPanel.LobbySelected += OnLobbySelected;
        RoomScreen.LobbyLeft += OnLobbyLeft;
        RoomScreen.StartPressed += OnGameStart;
        
        NetworkObject.DestroyWithScene = true;
    }

    private void Show(LobbyView view) {
        View = view;
        if (_mainLobbyScreen != null) _mainLobbyScreen.gameObject.SetActive(_classicScreens && view == LobbyView.List);
        if (_createScreen != null) _createScreen.gameObject.SetActive(_classicScreens && view == LobbyView.Create);
        if (_roomScreen != null) _roomScreen.gameObject.SetActive(_classicScreens && view == LobbyView.Room);
        ViewChanged?.Invoke(view);
    }

    // Entry points for the lobby menu.
    public void ShowList() => Show(LobbyView.List);
    public void ShowCreate() => Show(LobbyView.Create);
    public void JoinMatch(Lobby lobby) => OnLobbySelected(lobby);
    public void CreateMatch(LobbyData data) => CreateLobby(data);
    public void StartMatch() => OnGameStart();

    public void LeaveMatch() {
        Show(LobbyView.List);
        OnLobbyLeft();
    }

    #region Main Lobby

    private async void OnLobbySelected(Lobby lobby) {
        using (new Load("Joining Lobby...")) {
            try {
                await MatchmakingService.JoinLobbyWithAllocation(lobby.Id);

                Show(LobbyView.Room);

                NetworkManager.Singleton.StartClient();
            }
            catch (Exception e) {
                Debug.LogError(e);
                CanvasUtilities.Instance.ShowError("Failed joining lobby");
            }
        }
    }

 

    #endregion

    #region Create

    private async void CreateLobby(LobbyData data) {
        using (new Load("Creating Lobby...")) {
            try {
                await MatchmakingService.CreateLobbyWithAllocation(data);

                Show(LobbyView.Room);

                // Starting the host immediately will keep the relay server alive
                NetworkManager.Singleton.StartHost();
            }
            catch (Exception e) {
                Debug.LogError(e);
                CanvasUtilities.Instance.ShowError("Failed creating lobby");
            }
        }
    }

    #endregion

    #region Room

    private readonly Dictionary<ulong, bool> _playersInLobby = new();
    public static event Action<Dictionary<ulong, bool>> LobbyPlayersUpdated;
    private float _nextLobbyUpdate;

    public override void OnNetworkSpawn() {
        if (IsServer) {
            NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnectedCallback;
            _playersInLobby.Add(NetworkManager.Singleton.LocalClientId, false);
            UpdateInterface();
        }

        // Client uses this in case host destroys the lobby
        NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnectCallback;

 
    }

    private void OnClientConnectedCallback(ulong playerId) {
        if (!IsServer) return;

        // Add locally
        if (!_playersInLobby.ContainsKey(playerId)) _playersInLobby.Add(playerId, false);

        PropagateToClients();

        UpdateInterface();
    }

    private void PropagateToClients() {
        foreach (var player in _playersInLobby) UpdatePlayerClientRpc(player.Key, player.Value);
    }

    [ClientRpc]
    private void UpdatePlayerClientRpc(ulong clientId, bool isReady) {
        if (IsServer) return;

        if (!_playersInLobby.ContainsKey(clientId)) _playersInLobby.Add(clientId, isReady);
        else _playersInLobby[clientId] = isReady;
        UpdateInterface();
    }

    private void OnClientDisconnectCallback(ulong playerId) {
        if (IsServer) {
            // Handle locally
            if (_playersInLobby.ContainsKey(playerId)) _playersInLobby.Remove(playerId);

            // Propagate all clients; not while the host is closing its own room, when nobody is left to tell
            var network = NetworkManager.Singleton;
            if (network != null && network.IsListening && !network.ShutdownInProgress) RemovePlayerClientRpc(playerId);

            UpdateInterface();
        }
        else {
            // This happens when the host disconnects the lobby
            Show(LobbyView.List);
            OnLobbyLeft();
        }
    }

    [ClientRpc]
    private void RemovePlayerClientRpc(ulong clientId) {
        if (IsServer) return;

        if (_playersInLobby.ContainsKey(clientId)) _playersInLobby.Remove(clientId);
        UpdateInterface();
    }

    public void OnReadyClicked() {
        SetReadyServerRpc(NetworkManager.Singleton.LocalClientId);
    }

    [ServerRpc(RequireOwnership = false)]
    private void SetReadyServerRpc(ulong playerId) {
        _playersInLobby[playerId] = true;
        PropagateToClients();
        UpdateInterface();
    }

    private void UpdateInterface() {
        LobbyPlayersUpdated?.Invoke(_playersInLobby);
    }

    private async void OnLobbyLeft() {
        using (new Load("Leaving Lobby...")) {
            _playersInLobby.Clear();
            NetworkManager.Singleton.Shutdown();
            await MatchmakingService.LeaveLobby();
        }
    }
    
    public override void OnDestroy() {
        if (Instance == this) Instance = null;
        base.OnDestroy();
        CreateLobbyScreen.LobbyCreated -= CreateLobby;
        LobbyRoomPanel.LobbySelected -= OnLobbySelected;
        RoomScreen.LobbyLeft -= OnLobbyLeft;
        RoomScreen.StartPressed -= OnGameStart;
        
        // We only care about this during lobby
        if (NetworkManager.Singleton != null) {
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnectCallback;
        }
      
    }
    
    private async void OnGameStart() {
        using (new Load("Starting the game...")) {
            await MatchmakingService.LockLobby();
            //NetworkManager.Singleton.SceneManager.LoadScene("Game", LoadSceneMode.Single);
            NetworkManager.Singleton.SceneManager.LoadScene(PartyMaps.Scene(MatchSetup.Map), LoadSceneMode.Single); // chosen when the match was made
        }
    }

    #endregion
}