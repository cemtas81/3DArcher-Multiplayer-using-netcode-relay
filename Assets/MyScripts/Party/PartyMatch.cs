using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public enum MatchPhase : byte { Countdown = 0, Playing = 1, Ended = 2 }

public enum FxKind : byte { Explosion, ShieldHit, Crush, Dust, Pop, RopeSnap, Sparks, Jump }

public struct MatchState : INetworkSerializable, IEquatable<MatchState>
{
    public MatchPhase Phase;
    public double PhaseEnd; // ArrowClock time
    public byte Round;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Phase);
        serializer.SerializeValue(ref PhaseEnd);
        serializer.SerializeValue(ref Round);
    }

    public bool Equals(MatchState other) => Phase == other.Phase && PhaseEnd == other.PhaseEnd && Round == other.Round;
}

/// <summary>King of the Hill: where the hill is, who holds it and when it moves.</summary>
public struct HillState : INetworkSerializable, IEquatable<HillState>
{
    public Vector3 Center;
    public Vector3 Next;    // where it goes when it moves
    public double MovesAt;  // ArrowClock time
    public ulong Holder;    // the one alone on it, or PartyEvents.NoOne
    public bool Contested;  // more than one on it: nobody scores
    public byte Moves;      // goes up each time it moves

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Center);
        serializer.SerializeValue(ref Next);
        serializer.SerializeValue(ref MovesAt);
        serializer.SerializeValue(ref Holder);
        serializer.SerializeValue(ref Contested);
        serializer.SerializeValue(ref Moves);
    }

    public bool Equals(HillState other) =>
        Center == other.Center && Next == other.Next && MovesAt == other.MovesAt && Holder == other.Holder &&
        Contested == other.Contested && Moves == other.Moves;
}

public struct PlayerScore : INetworkSerializable, IEquatable<PlayerScore>
{
    public ulong ClientId;
    public short Kills;
    public short Deaths;
    public short Points;   // seconds alone on the hill
    public byte Character; // the slot: sets the colour
    public byte Model;     // the archer it looks like (see Characters)
    public byte Streak;
    public byte BestStreak;
    public ushort Shots;   // shots let go this match
    public ushort Hits;    // of those, the ones that struck an opponent

    /// <summary>Hits as a share of shots, from 0 to 100; -1 before the first shot.</summary>
    public int Accuracy => Shots > 0 ? Mathf.RoundToInt(100f * Hits / Shots) : -1;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref ClientId);
        serializer.SerializeValue(ref Kills);
        serializer.SerializeValue(ref Deaths);
        serializer.SerializeValue(ref Points);
        serializer.SerializeValue(ref Character);
        serializer.SerializeValue(ref Model);
        serializer.SerializeValue(ref Streak);
        serializer.SerializeValue(ref BestStreak);
        serializer.SerializeValue(ref Shots);
        serializer.SerializeValue(ref Hits);
    }

    public bool Equals(PlayerScore other) =>
        ClientId == other.ClientId && Kills == other.Kills && Deaths == other.Deaths && Points == other.Points &&
        Character == other.Character && Model == other.Model && Streak == other.Streak && BestStreak == other.BestStreak &&
        Shots == other.Shots && Hits == other.Hits;
}

public struct KillEvent : INetworkSerializable
{
    public ulong Killer;
    public bool HasKiller;
    public ulong Victim;
    public DamageCause Cause;
    public byte Streak;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Killer);
        serializer.SerializeValue(ref HasKiller);
        serializer.SerializeValue(ref Victim);
        serializer.SerializeValue(ref Cause);
        serializer.SerializeValue(ref Streak);
    }
}

public struct HitEvent : INetworkSerializable
{
    public Vector3 Point;
    public float Amount;
    public bool Headshot;
    public bool Killed;
    public ShotFlags Flags; // a perfect release, a long shot, a piercing arrow

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Point);
        serializer.SerializeValue(ref Amount);
        serializer.SerializeValue(ref Headshot);
        serializer.SerializeValue(ref Killed);
        byte flags = (byte)Flags;
        serializer.SerializeValue(ref flags);
        Flags = (ShotFlags)flags;
    }
}

/// <summary>Something in the arena the server puts back when a new match starts.</summary>
public interface IPartyResettable
{
    void ServerResetForMatch();
}

/// <summary>
/// The party match: countdown, a timed round with respawns, the scoreboard and the end screen,
/// then the next round. The server runs it; every peer reads it for the HUD. In King of the Hill the
/// server also moves the hill and gives a point for each second someone stands on it alone.
/// </summary>
public class PartyMatch : NetworkBehaviour
{
    public static PartyMatch Instance { get; private set; }

    [Header("Round")]
    [SerializeField] private float countdownSeconds = 4f;
    [SerializeField] private float matchSeconds = 180f;
    [SerializeField] private float endSeconds = 12f;
    [SerializeField] private int killLimit = 15;

    [Header("King of the Hill")]
    [SerializeField] private int pointLimit = 60;
    [SerializeField] private float hillRadius = 4f;
    [SerializeField, Tooltip("Seconds the hill stays in one place.")]
    private float hillSeconds = 45f;

    /// <summary>Seconds before a move when the next place is shown.</summary>
    public const float HillWarning = 5f;

    [Header("Players")]
    [SerializeField] private float respawnSeconds = 3.5f;
    [SerializeField, Tooltip("Below this height a player has fallen into the water.")]
    private float waterKillY = -4f;
    [SerializeField] private Transform[] respawnPoints;

    public Transform[] RespawnPoints => respawnPoints;

    private readonly NetworkVariable<MatchState> state = new NetworkVariable<MatchState>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private NetworkList<PlayerScore> scores;
    private readonly NetworkVariable<PartyMode> mode = new NetworkVariable<PartyMode>(
        PartyMode.Deathmatch, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<HillState> hill = new NetworkVariable<HillState>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    // Sealed arrows on or off for the whole match: the host's setting, followed live so it can be tried both ways.
    private readonly NetworkVariable<bool> sealedArrows = new NetworkVariable<bool>(
        true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>Whether arrows seal to the player under the line when let go: the match's rule, or this peer's setting outside a match.</summary>
    public static bool SealsOn => Instance != null && Instance.IsSpawned ? Instance.sealedArrows.Value : GameSettings.SealedArrows;

    /// <summary>On every peer, for the kill feed.</summary>
    public event Action<KillEvent> Killed;
    /// <summary>On the attacker's peer, for hit markers.</summary>
    public event Action<HitEvent> HitConfirmed;

    public MatchPhase Phase => state.Value.Phase;
    public int Round => state.Value.Round;
    public float TimeLeft => IsSpawned ? Mathf.Max(0f, (float)(state.Value.PhaseEnd - ArrowClock.Now(NetworkManager))) : 0f;
    public bool ShootingAllowed => !IsSpawned || Phase == MatchPhase.Playing;
    public bool DamageAllowed => !IsSpawned || Phase == MatchPhase.Playing;
    public int KillLimit => killLimit;
    public PartyMode Mode => mode.Value;
    public bool IsHill => IsSpawned && mode.Value == PartyMode.KingOfTheHill;
    public HillState Hill => hill.Value;
    public float HillRadius => hillRadius;
    public int PointLimit => pointLimit;
    public float HillMovesIn => IsSpawned ? Mathf.Max(0f, (float)(hill.Value.MovesAt - ArrowClock.Now(NetworkManager))) : 0f;

    /// <summary>True when a position is on the hill: within its circle and not far above or below it.</summary>
    public bool OnHill(Vector3 position)
    {
        Vector3 offset = position - hill.Value.Center;
        return Mathf.Abs(offset.y) < 2.5f && offset.x * offset.x + offset.z * offset.z <= hillRadius * hillRadius;
    }
    public float RespawnSeconds => respawnSeconds;
    public NetworkList<PlayerScore> Scores => scores;

    private struct PendingRespawn
    {
        public ulong ClientId;
        public float At;
    }

    private struct FireZone
    {
        public Vector3 Point;
        public float Radius;
        public double Until;
        public ulong Attacker;
    }

    private readonly List<PendingRespawn> respawns = new List<PendingRespawn>();
    private readonly List<FireZone> fireZones = new List<FireZone>();
    private float nextFireTick;

    private readonly List<Vector3> hillSpots = new List<Vector3>();
    private int hillSpot, lastHillSpot;
    private ulong holdBy = PartyEvents.NoOne;
    private float holdTime, nextHillTick;

    private double Now => ArrowClock.Now(NetworkManager);

    private void Awake()
    {
        Instance = this;
        scores = new NetworkList<PlayerScore>(null, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    }

    public override void OnNetworkSpawn()
    {
        Instance = this;
        if (IsServer)
        {
            state.Value = new MatchState { Phase = MatchPhase.Countdown, PhaseEnd = Now + countdownSeconds, Round = 1 };
            mode.Value = MatchSetup.Practice ? PartyMode.Deathmatch : MatchSetup.Mode;
            if (mode.Value == PartyMode.KingOfTheHill) ServerPlaceHill(first: true);
            NetworkManager.OnClientDisconnectCallback += OnClientDisconnected;
        }
        PartyHud.Ensure(this);
    }

    public override void OnNetworkDespawn()
    {
        if (NetworkManager != null) NetworkManager.OnClientDisconnectCallback -= OnClientDisconnected;
        PartyHud.Remove();
    }

    public override void OnDestroy()
    {
        if (Instance == this) Instance = null;
        base.OnDestroy();
    }

    // ---------------------------------------------------------------- server loop

    private void Update()
    {
        if (!IsSpawned || !IsServer) return;
        if (sealedArrows.Value != GameSettings.SealedArrows) sealedArrows.Value = GameSettings.SealedArrows;

        var current = state.Value;
        switch (current.Phase)
        {
            case MatchPhase.Countdown:
                if (Now >= current.PhaseEnd)
                    state.Value = new MatchState { Phase = MatchPhase.Playing, PhaseEnd = Now + (MatchSetup.Practice ? 1e7 : matchSeconds), Round = current.Round };
                break;

            case MatchPhase.Playing:
                // A practice never ends; the player leaves when they like.
                if (IsHill) TickHill();
                bool goalReached = IsHill ? LeaderPoints() >= pointLimit : LeaderKills() >= killLimit;
                if (!MatchSetup.Practice && (Now >= current.PhaseEnd || goalReached))
                {
                    state.Value = new MatchState { Phase = MatchPhase.Ended, PhaseEnd = Now + endSeconds, Round = current.Round };
                    respawns.Clear();
                }
                break;

            case MatchPhase.Ended:
                if (Now >= current.PhaseEnd) ServerRestart();
                break;
        }

        for (int i = respawns.Count - 1; i >= 0; i--)
        {
            if (Time.time < respawns[i].At) continue;
            ulong clientId = respawns[i].ClientId;
            respawns.RemoveAt(i);
            ServerRespawn(clientId);
        }

        TickFireZones();
        CheckWater();
        RegisterLatecomers();
    }

    // Players spawned before this object was ready still need a line on the scoreboard.
    private void RegisterLatecomers()
    {
        if (GameManager.Instance == null) return;
        foreach (var clientId in NetworkManager.ConnectedClientsIds)
        {
            if (TryGetScore(clientId, out _)) continue;
            if (GameManager.Instance.TryGetCharacter(clientId, out int character) && GameManager.Instance.TryGetModel(clientId, out int model))
                ServerRegisterPlayer(clientId, (byte)character, (byte)model);
        }
    }

    private int LeaderKills()
    {
        int best = 0;
        foreach (var score in scores) best = Mathf.Max(best, score.Kills);
        return best;
    }

    private int LeaderPoints()
    {
        int best = 0;
        foreach (var score in scores) best = Mathf.Max(best, score.Points);
        return best;
    }

    private void ServerRestart()
    {
        for (int i = 0; i < scores.Count; i++)
        {
            var score = scores[i];
            score.Kills = 0;
            score.Deaths = 0;
            score.Points = 0;
            score.Streak = 0;
            score.BestStreak = 0;
            score.Shots = 0;
            score.Hits = 0;
            scores[i] = score;
        }

        respawns.Clear();
        fireZones.Clear();

        foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
            if (behaviour is IPartyResettable resettable) resettable.ServerResetForMatch();

        if (GameManager.Instance != null)
            foreach (var id in GameManager.Instance.ServerPlayerIds()) ServerRespawn(id);

        var current = state.Value;
        state.Value = new MatchState { Phase = MatchPhase.Countdown, PhaseEnd = Now + countdownSeconds, Round = (byte)(current.Round + 1) };
        if (IsHill) ServerPlaceHill(first: true);
    }

    // ---------------------------------------------------------------- the hill

    // Puts the hill on its first spot (the middle of the map) or moves it on, and picks where it goes after that.
    private void ServerPlaceHill(bool first)
    {
        if (hillSpots.Count == 0) FindHillSpots();
        if (hillSpots.Count == 0) return;

        if (first)
        {
            hillSpot = 0;
            lastHillSpot = -1;
        }
        else
        {
            lastHillSpot = hillSpot;
            hillSpot = NextHillSpot(hillSpot, -1);
        }
        int next = NextHillSpot(hillSpot, lastHillSpot);

        // The first hill stays from the end of the countdown; each later one from now.
        double from = first ? state.Value.PhaseEnd : Now;
        var current = hill.Value;
        hill.Value = new HillState
        {
            Center = hillSpots[hillSpot],
            Next = hillSpots[next],
            MovesAt = from + hillSeconds,
            Holder = PartyEvents.NoOne,
            Contested = false,
            Moves = (byte)(current.Moves + 1),
        };
        holdBy = PartyEvents.NoOne;
        holdTime = 0f;
    }

    // A different spot from where it is and where it just was, when the map has enough of them.
    private int NextHillSpot(int now, int before)
    {
        if (hillSpots.Count == 1) return 0;
        var options = new List<int>();
        for (int i = 0; i < hillSpots.Count; i++)
            if (i != now && (i != before || hillSpots.Count == 2)) options.Add(i);
        return options[UnityEngine.Random.Range(0, options.Count)];
    }

    private void FindHillSpots()
    {
        Transform[] points = respawnPoints != null && respawnPoints.Length > 0
            ? respawnPoints
            : GameManager.Instance != null ? GameManager.Instance.SpawnPoints : null;
        Vector3 from = Vector3.zero;
        if (points != null)
            foreach (var point in points)
                if (point != null)
                {
                    from = point.position;
                    break;
                }
        hillSpots.AddRange(HillSpots.Find(from, 6, hillRadius, waterKillY + 1.5f));
        if (hillSpots.Count == 0) hillSpots.Add(from);
    }

    // Five times a second: who is on the hill. Alone there, a point each full second; with company, nobody scores.
    private void TickHill()
    {
        if (Time.time < nextHillTick) return;
        const float step = 0.2f;
        nextHillTick = Time.time + step;

        if (Now >= hill.Value.MovesAt)
        {
            ServerPlaceHill(first: false);
            return;
        }

        int inside = 0;
        ulong alone = PartyEvents.NoOne;
        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead || !OnHill(player.transform.position)) continue;
            inside++;
            alone = PartyPlayer.IdOf(player);
        }
        ulong holder = inside == 1 ? alone : PartyEvents.NoOne;
        bool contested = inside > 1;

        if (holder != holdBy)
        {
            holdBy = holder;
            holdTime = 0f;
        }
        if (holder != PartyEvents.NoOne)
        {
            holdTime += step;
            while (holdTime >= 1f - 0.001f)
            {
                holdTime -= 1f;
                AddPoint(holder);
            }
        }

        var current = hill.Value;
        if (current.Holder == holder && current.Contested == contested) return;
        current.Holder = holder;
        current.Contested = contested;
        hill.Value = current;
    }

    private void AddPoint(ulong clientId)
    {
        for (int i = 0; i < scores.Count; i++)
        {
            if (scores[i].ClientId != clientId) continue;
            var score = scores[i];
            score.Points = (short)Mathf.Min(short.MaxValue, score.Points + 1);
            scores[i] = score;
            return;
        }
    }

    private void ServerRespawn(ulong id)
    {
        if (GameManager.Instance == null || !ServerPickSpawn(id, out Vector3 position, out Quaternion rotation)) return;
        GameManager.Instance.ServerRespawn(id, position, rotation);
    }

    /// <summary>Server: where a player or bot should come into the arena, facing its middle.</summary>
    public bool ServerPickSpawn(ulong id, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.identity;
        if (GameManager.Instance != null && GameManager.Instance.TryGetHome(id, out position, out rotation)) return true; // practice spots
        Transform point = PickRespawnPoint(id);
        if (point == null) return false;

        position = point.position;
        Vector3 toCenter = -position;
        toCenter.y = 0f;
        rotation = toCenter.sqrMagnitude > 0.01f ? Quaternion.LookRotation(toCenter) : point.rotation;
        return true;
    }

    // The spawn point farthest from the living enemies, with some chance so it is not predictable.
    private Transform PickRespawnPoint(ulong clientId)
    {
        Transform[] points = respawnPoints != null && respawnPoints.Length > 0
            ? respawnPoints
            : GameManager.Instance != null ? GameManager.Instance.SpawnPoints : null;
        if (points == null || points.Length == 0) return null;

        Transform best = null;
        float bestScore = float.MinValue;
        foreach (var point in points)
        {
            if (point == null) continue;
            float nearest = 60f;
            foreach (var player in PlayerHealth.All)
            {
                if (player == null || player.IsDead || PartyPlayer.IdOf(player) == clientId) continue;
                nearest = Mathf.Min(nearest, Vector3.Distance(player.transform.position, point.position));
            }
            float score = Mathf.Min(nearest, 30f) + UnityEngine.Random.Range(0f, 12f);
            if (score > bestScore)
            {
                bestScore = score;
                best = point;
            }
        }
        return best;
    }

    private void CheckWater()
    {
        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead || player.transform.position.y > waterKillY) continue;
            player.ServerApplyDamage(new DamageInfo
            {
                Amount = 10000f,
                Point = player.transform.position,
                Cause = DamageCause.Fall,
                Attacker = PartyPlayer.IdOf(player),
                HasAttacker = false,
            });
        }
    }

    private void OnClientDisconnected(ulong clientId)
    {
        if (!IsServer) return;
        for (int i = scores.Count - 1; i >= 0; i--)
            if (scores[i].ClientId == clientId) scores.RemoveAt(i);
        respawns.RemoveAll(r => r.ClientId == clientId);
    }

    // ---------------------------------------------------------------- scores and events

    public void ServerRegisterPlayer(ulong clientId, byte character, byte model)
    {
        if (!IsServer) return;
        for (int i = 0; i < scores.Count; i++)
        {
            if (scores[i].ClientId != clientId) continue;
            var score = scores[i];
            score.Character = character;
            score.Model = model;
            scores[i] = score;
            return;
        }
        scores.Add(new PlayerScore { ClientId = clientId, Character = character, Model = model });
    }

    public bool TryGetScore(ulong clientId, out PlayerScore score)
    {
        foreach (var entry in scores)
        {
            if (entry.ClientId != clientId) continue;
            score = entry;
            return true;
        }
        score = default;
        return false;
    }

    /// <summary>Called by <see cref="PlayerHealth"/> on the server after it took damage.</summary>
    public void ServerOnDamage(PlayerHealth victim, DamageInfo info, float dealt, bool killed)
    {
        ulong victimId = PartyPlayer.IdOf(victim);
        bool byOther = info.HasAttacker && info.Attacker != victimId;
        PartyEvents.RaiseDamaged(victimId, info.HasAttacker ? info.Attacker : PartyEvents.NoOne, dealt, killed, info.Cause);

        // Hit markers go to the person who shot; bots have no screen.
        if (byOther && dealt > 0f && !PartyPlayer.IsBotId(info.Attacker) && NetworkManager.ConnectedClients.ContainsKey(info.Attacker))
        {
            HitConfirmRpc(new HitEvent { Point = info.Point, Amount = dealt, Headshot = info.Cause == DamageCause.Headshot, Killed = killed, Flags = info.Flags },
                RpcTarget.Single(info.Attacker, RpcTargetUse.Temp));
        }

        if (!killed) return;

        // Water, fire and one's own blast are credited to whoever hurt the player last.
        ulong killer = info.Attacker;
        bool hasKiller = byOther;
        if (!hasKiller && victim.TryGetRecentAttacker(out ulong recent))
        {
            killer = recent;
            hasKiller = true;
        }

        byte streak = 0;
        if (Phase == MatchPhase.Playing)
        {
            if (hasKiller) streak = AddKill(killer);
            AddDeath(victimId);
        }

        KillFeedRpc(new KillEvent { Killer = killer, HasKiller = hasKiller, Victim = victimId, Cause = info.Cause, Streak = streak });

        if (Phase != MatchPhase.Ended)
            respawns.Add(new PendingRespawn { ClientId = victimId, At = Time.time + respawnSeconds });
    }

    private byte AddKill(ulong clientId)
    {
        for (int i = 0; i < scores.Count; i++)
        {
            if (scores[i].ClientId != clientId) continue;
            var score = scores[i];
            score.Kills++;
            score.Streak = (byte)Mathf.Min(255, score.Streak + 1);
            score.BestStreak = (byte)Mathf.Max(score.BestStreak, score.Streak);
            scores[i] = score;
            return score.Streak;
        }
        return 0;
    }

    /// <summary>Counts a shot let go during the round, and whether its arrow struck an opponent, for the accuracy.</summary>
    public void ServerCountShot(ulong clientId) => CountShot(clientId, false);

    public void ServerCountHit(ulong clientId) => CountShot(clientId, true);

    private void CountShot(ulong clientId, bool hit)
    {
        if (!IsServer || Phase != MatchPhase.Playing) return;
        for (int i = 0; i < scores.Count; i++)
        {
            if (scores[i].ClientId != clientId) continue;
            var score = scores[i];
            if (hit) score.Hits = (ushort)Mathf.Min(score.Shots, score.Hits + 1);
            else score.Shots = (ushort)Mathf.Min(ushort.MaxValue, score.Shots + 1);
            scores[i] = score;
            return;
        }
    }

    private void AddDeath(ulong clientId)
    {
        for (int i = 0; i < scores.Count; i++)
        {
            if (scores[i].ClientId != clientId) continue;
            var score = scores[i];
            score.Deaths++;
            score.Streak = 0;
            scores[i] = score;
            return;
        }
    }

    [Rpc(SendTo.Everyone)]
    private void KillFeedRpc(KillEvent kill)
    {
        Killed?.Invoke(kill);
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void HitConfirmRpc(HitEvent hit, RpcParams rpcParams = default)
    {
        HitConfirmed?.Invoke(hit);
    }

    // ---------------------------------------------------------------- shared effects

    /// <summary>Plays an effect on every peer.</summary>
    public void ServerFx(FxKind kind, Vector3 position, Vector3 direction, float size)
    {
        if (IsServer && IsSpawned) FxRpc(kind, position, direction, size);
    }

    [Rpc(SendTo.Everyone)]
    private void FxRpc(FxKind kind, Vector3 position, Vector3 direction, float size)
    {
        switch (kind)
        {
            case FxKind.Explosion: PartyFx.Explosion(position, size); break;
            case FxKind.ShieldHit: PartyFx.ShieldHit(position, size); break;
            case FxKind.Crush:
                PartyFx.Dust(position, size);
                PartyAudio.Play(PartyAudio.Sound.Crush, position, 1f);
                PartyCameraShake.AddAt(position, 0.6f);
                break;
            case FxKind.Dust: PartyFx.Dust(position, size); break;
            case FxKind.Pop: PartyFx.Pop(position, new Color(direction.x, direction.y, direction.z)); break;
            case FxKind.RopeSnap:
                PartyAudio.Play(PartyAudio.Sound.RopeSnap, position, 1f);
                PartyFx.Sparks(position, new Color(0.75f, 0.6f, 0.4f), 14);
                break;
            case FxKind.Sparks: PartyFx.Sparks(position, new Color(direction.x, direction.y, direction.z), Mathf.RoundToInt(size)); break;
            case FxKind.Jump: PartyFx.Jump(position); break;
        }
    }

    // ---------------------------------------------------------------- fire on the ground

    public void ServerAddFireZone(Vector3 point, float radius, float seconds, ulong attacker)
    {
        if (!IsServer) return;
        double until = Now + seconds;
        for (int i = 0; i < fireZones.Count; i++)
        {
            if ((fireZones[i].Point - point).sqrMagnitude > radius * radius * 0.5f) continue;
            var zone = fireZones[i];
            zone.Until = Math.Max(zone.Until, until);
            zone.Attacker = attacker;
            fireZones[i] = zone;
            return;
        }
        if (fireZones.Count >= 48) fireZones.RemoveAt(0);
        fireZones.Add(new FireZone { Point = point, Radius = radius, Until = until, Attacker = attacker });
    }

    private void TickFireZones()
    {
        if (fireZones.Count == 0 || Time.time < nextFireTick) return;
        nextFireTick = Time.time + 0.25f;
        double now = Now;
        for (int i = fireZones.Count - 1; i >= 0; i--)
        {
            var zone = fireZones[i];
            if (now >= zone.Until)
            {
                fireZones.RemoveAt(i);
                continue;
            }
            foreach (var player in PlayerHealth.All)
            {
                if (player == null || player.IsDead) continue;
                if (PartyCombat.DistanceToBody(player, zone.Point) > zone.Radius) continue;
                if (player.TryGetComponent(out PlayerPowerUps powerUps)) powerUps.ServerIgnite(zone.Attacker, 2f);
            }
            PartyCombat.ServerIgniteAround(zone.Point, zone.Radius, zone.Attacker);
        }
    }
}
