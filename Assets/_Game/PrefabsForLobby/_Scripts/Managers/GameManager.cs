using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class GameManager : NetworkBehaviour
{
    [Header("Player Prefabs & Spawn Points")]
    [SerializeField] private NetworkObject[] playerPrefabs; // Multiple player prefabs
    [SerializeField] private Transform[] spawnPoints;      // Assign spawn points in Inspector

    [Header("Bots")]
    [SerializeField, Tooltip("Most seconds the host waits for everyone to arrive before the bots join.")]
    private float botWaitSeconds = 5f;

    private int nextSpawnIndex = 0;

    // The character slot each player got (people by client id, bots by bot id), so they come back as the same
    // one after dying. Slots past the last prefab use the prefabs again, so more than four can play.
    private readonly Dictionary<ulong, int> characterOf = new Dictionary<ulong, int>();

    // The archer each one plays as (see Characters): people pick it, bots get the least used one.
    private readonly Dictionary<ulong, int> modelOf = new Dictionary<ulong, int>();

    // Server: the bots' characters, by bot id.
    private readonly Dictionary<ulong, NetworkObject> bots = new Dictionary<ulong, NetworkObject>();
    private ulong nextBotId = PartyPlayer.FirstBotId;
    private int botsToAdd;

    // Practice: where the player and each dummy stand, and come back to after a hit.
    private readonly Dictionary<ulong, (Vector3 position, Quaternion rotation)> homes = new Dictionary<ulong, (Vector3, Quaternion)>();
    private readonly List<(Vector3 position, Quaternion rotation)> dummySpots = new List<(Vector3, Quaternion)>();
    private int dummiesPlaced;
    private float addBotsBy;

    public static GameManager Instance { get; private set; }
    public Transform[] SpawnPoints => spawnPoints;

    private NetworkObject PrefabFor(int model) => playerPrefabs[Mathf.Abs(model) % playerPrefabs.Length];

    /// <summary>Server: the character slot a player or bot was given, if they have joined.</summary>
    public bool TryGetCharacter(ulong id, out int index) => characterOf.TryGetValue(id, out index);

    /// <summary>Server: the archer a player or bot plays as, if they have joined.</summary>
    public bool TryGetModel(ulong id, out int model) => modelOf.TryGetValue(id, out model);

    /// <summary>Server: every player in the game, people and bots.</summary>
    public List<ulong> ServerPlayerIds() => new List<ulong>(characterOf.Keys);

    private void Awake()
    {
        Instance = this;
        if (playerPrefabs == null || playerPrefabs.Length == 0)
            Debug.LogError("No player prefabs assigned.");
    }

    public override void OnNetworkSpawn()
    {
        if (spawnPoints.Length == 0)
        {
            Debug.LogError("No spawn points assigned.");
            return;
        }

        if (IsServer)
        {
            botsToAdd = MatchSetup.Practice ? MatchSetup.PracticeDummies : Mathf.Clamp(MatchSetup.Bots, 0, MatchSetup.MaxCharacters - 1);
            addBotsBy = Time.time + botWaitSeconds;
            if (MatchSetup.Practice)
            {
                PlanPractice();
                if (IsHost) gameObject.AddComponent<PracticeTutorial>();
            }
        }

        // Ask the server for a character: the archer picked in the menu.
        SpawnPlayerServerRpc(GameSettings.Character);
    }

    [ServerRpc(RequireOwnership = false)]
    private void SpawnPlayerServerRpc(int model, ServerRpcParams rpcParams = default)
    {
        ulong playerId = rpcParams.Receive.SenderClientId;
        if (characterOf.ContainsKey(playerId)) return; // already in the game
        if (characterOf.Count >= MatchSetup.MaxCharacters)
        {
            Debug.LogError("The match is full.");
            return;
        }

        int slot = nextSpawnIndex++;
        characterOf[playerId] = slot;
        modelOf[playerId] = Characters.Clamp(model);
        StartPoint(playerId, slot, out Vector3 position, out Quaternion rotation);
        Spawn(playerId, slot, position, rotation);
    }

    // The bots join once everyone in the match has a character, so people keep the first slots.
    private void Update()
    {
        if (!IsServer || !IsSpawned || botsToAdd <= 0) return;

        bool everyoneIn = true;
        foreach (var clientId in NetworkManager.ConnectedClientsIds)
            if (!characterOf.ContainsKey(clientId)) everyoneIn = false;
        if (!everyoneIn && Time.time < addBotsBy) return;

        while (botsToAdd > 0 && characterOf.Count < MatchSetup.MaxCharacters)
        {
            ServerAddBot();
            botsToAdd--;
        }
        botsToAdd = 0;
    }

    private void ServerAddBot()
    {
        ulong id = nextBotId++;
        int slot = nextSpawnIndex++;
        characterOf[id] = slot;
        modelOf[id] = LeastUsedModel();
        if (MatchSetup.Practice && dummiesPlaced < dummySpots.Count) homes[id] = dummySpots[dummiesPlaced++];
        StartPoint(id, slot, out Vector3 position, out Quaternion rotation);
        SpawnBot(id, slot, position, rotation);
    }

    // A bot looks like whoever is rarest in the match, so the archers stay easy to tell apart.
    private int LeastUsedModel()
    {
        int count = Mathf.Max(1, playerPrefabs.Length);
        var uses = new int[count];
        foreach (var model in modelOf.Values) uses[Mathf.Abs(model) % count]++;
        int fewest = int.MaxValue;
        foreach (var use in uses) fewest = Mathf.Min(fewest, use);
        var options = new List<int>();
        for (int i = 0; i < count; i++) if (uses[i] == fewest) options.Add(i);
        return options[Random.Range(0, options.Count)];
    }

    // The first characters start on the scene's spawn points; any more on the match's respawn points.
    private void StartPoint(ulong id, int slot, out Vector3 position, out Quaternion rotation)
    {
        if (TryGetHome(id, out position, out rotation)) return;
        if (slot < spawnPoints.Length || PartyMatch.Instance == null || !PartyMatch.Instance.ServerPickSpawn(id, out position, out rotation))
        {
            var point = spawnPoints[slot % spawnPoints.Length];
            position = point.position;
            rotation = point.rotation;
        }
    }

    /// <summary>Server: replaces a player's or a bot's character with a fresh one at a position.</summary>
    public void ServerRespawn(ulong id, Vector3 position, Quaternion rotation)
    {
        if (!IsServer || !characterOf.TryGetValue(id, out int index)) return;

        if (PartyPlayer.IsBotId(id))
        {
            if (bots.TryGetValue(id, out var oldBot) && oldBot != null && oldBot.IsSpawned) oldBot.Despawn(true);
            SpawnBot(id, index, position, rotation);
            return;
        }

        if (!NetworkManager.ConnectedClients.TryGetValue(id, out var client)) return;

        var old = client.PlayerObject;
        if (old != null && old.IsSpawned) old.Despawn(true);
        Spawn(id, index, position, rotation);
    }

    private void Spawn(ulong clientId, int index, Vector3 position, Quaternion rotation)
    {
        int model = modelOf.TryGetValue(clientId, out int chosen) ? chosen : index;
        var spawn = Instantiate(PrefabFor(model), position, rotation);
        spawn.SpawnAsPlayerObject(clientId);
        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerRegisterPlayer(clientId, (byte)index, (byte)model);
    }

    // A bot's character is owned by the server and steered by a BotBrain that only the server has.
    private void SpawnBot(ulong id, int index, Vector3 position, Quaternion rotation)
    {
        int model = modelOf.TryGetValue(id, out int chosen) ? chosen : index;
        var bot = Instantiate(PrefabFor(model), position, rotation);
        if (!bot.TryGetComponent(out PartyPlayer party))
        {
            Debug.LogError($"{bot.name} has no PartyPlayer, so it cannot be a bot.");
            Destroy(bot.gameObject);
            return;
        }
        party.ServerMakeBot(id);
        var brain = bot.gameObject.AddComponent<BotBrain>();
        brain.Skill = MatchSetup.Skill;
        if (MatchSetup.Practice && homes.TryGetValue(id, out var home))
        {
            brain.Dummy = true;
            brain.Home = home.position;
            brain.Strolls = id == PartyPlayer.FirstBotId + 1; // the middle one paces: a moving target
        }
        bot.Spawn(true);
        bots[id] = bot;
        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerRegisterPlayer(id, (byte)index, (byte)model);
    }

    /// <summary>Server: the fixed spot a practice player or dummy (re)appears at, if it has one.</summary>
    public bool TryGetHome(ulong id, out Vector3 position, out Quaternion rotation)
    {
        if (homes.TryGetValue(id, out var home))
        {
            position = home.position;
            rotation = home.rotation;
            return true;
        }
        position = default;
        rotation = Quaternion.identity;
        return false;
    }

    // ---------------------------------------------------------------- practice

    // Each dummy's distance in front of the player, and its angle off the camera's line of sight.
    private static readonly float[] s_DummyDistances = { 9f, 14f, 20f };
    private static readonly float[] s_DummyAngles = { -18f, 0f, 18f };
    private const int k_SightMask = ~((1 << 2) | (1 << 14) | (1 << 15) | (1 << 16) | (1 << PartyLayers.ArrowTarget));

    // Puts the player on the spawn spot with the clearest view the way the camera looks at the start,
    // and the three dummies in that view at 9, 14 and 20 m, so they are on screen from the first moment.
    private void PlanPractice()
    {
        var vCam = FindFirstObjectByType<Cinemachine.CinemachineVirtualCamera>();
        Vector3 ahead = vCam != null ? vCam.transform.forward : Camera.main != null ? Camera.main.transform.forward : Vector3.forward;
        ahead.y = 0f;
        ahead = ahead.sqrMagnitude > 0.001f ? ahead.normalized : Vector3.forward;

        var candidates = new List<Transform>(spawnPoints);
        if (PartyMatch.Instance != null && PartyMatch.Instance.RespawnPoints != null) candidates.AddRange(PartyMatch.Instance.RespawnPoints);

        Vector3 bestCenter = spawnPoints[0].position;
        List<Vector3>[] bestRings = null;
        int bestScore = -1;
        foreach (var candidate in candidates)
        {
            if (candidate == null || !UnityEngine.AI.NavMesh.SamplePosition(candidate.position, out var at, 3f, UnityEngine.AI.NavMesh.AllAreas)) continue;
            var rings = new List<Vector3>[s_DummyDistances.Length];
            int score = 0, ringsFilled = 0;
            for (int r = 0; r < s_DummyDistances.Length; r++)
            {
                rings[r] = new List<Vector3>();
                for (float angle = -40f; angle <= 40f; angle += 8f)
                {
                    Vector3 probe = at.position + Quaternion.Euler(0f, angle, 0f) * ahead * s_DummyDistances[r];
                    if (!UnityEngine.AI.NavMesh.SamplePosition(probe, out var spot, 1.5f, UnityEngine.AI.NavMesh.AllAreas)) continue;
                    if (spot.position.y < -3f || Mathf.Abs(spot.position.y - at.position.y) > 3f) continue;
                    if (Physics.Linecast(at.position + Vector3.up * 1.5f, spot.position + Vector3.up * 1.2f, k_SightMask, QueryTriggerInteraction.Ignore)) continue;
                    rings[r].Add(spot.position);
                }
                score += rings[r].Count;
                if (rings[r].Count > 0) ringsFilled++;
            }
            score += ringsFilled * 100; // every distance covered matters most
            if (score > bestScore)
            {
                bestScore = score;
                bestCenter = at.position;
                bestRings = rings;
            }
        }

        for (int r = 0; r < s_DummyDistances.Length; r++)
        {
            Vector3 wanted = Quaternion.Euler(0f, s_DummyAngles[r], 0f) * ahead;
            Vector3 spot = bestCenter + wanted * s_DummyDistances[r];
            if (bestRings != null && bestRings[r].Count > 0)
            {
                float bestDot = float.MinValue;
                foreach (var option in bestRings[r])
                {
                    float dot = Vector3.Dot((option - bestCenter).normalized, wanted);
                    if (dot > bestDot)
                    {
                        bestDot = dot;
                        spot = option;
                    }
                }
            }
            Vector3 back = bestCenter - spot;
            back.y = 0f;
            dummySpots.Add((spot, Quaternion.LookRotation(back.sqrMagnitude > 0.01f ? back : -ahead)));
        }
        homes[NetworkManager.LocalClientId] = (bestCenter, Quaternion.LookRotation(ahead));
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
        _ = MatchmakingService.LeaveLobby();
        if (NetworkManager.Singleton != null)
            NetworkManager.Singleton.Shutdown();
    }
}
