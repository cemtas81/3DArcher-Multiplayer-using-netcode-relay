using TMPro;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A balloon carrying a crate, drifting over the arena. Only an arrow pops it (a blast does not), and what the
/// crate holds is yours. The rarer that is, the smaller and faster the balloon (<see cref="PowerUpCatalog.BalloonSize"/>).
/// Every peer flies it on the same curve from the shared clock, so it is never sent.
/// </summary>
public class PowerUpBalloon : NetworkBehaviour, IArrowTarget, IPowerUpTarget, IPartyResettable
{
    [SerializeField] private float height = 7f;
    [SerializeField] private float wander = 7f;
    [SerializeField] private float period = 26f;
    [SerializeField] private float respawnSeconds = 14f;

    private readonly NetworkVariable<PowerUpType> content = new NetworkVariable<PowerUpType>(
        PowerUpType.None, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> readyAt = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<float> phase = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Vector3 anchor;
    private Transform visual;
    private Renderer balloonRenderer, crateRenderer;
    private TextMeshPro label;
    private SphereCollider hitCollider;
    private LineRenderer line;

    private const float k_HitRadius = 1.35f; // generous: it should be fun to hit

    public PowerUpType Content => content.Value;
    public bool AssistReady => content.Value != PowerUpType.None;
    public Vector3 AimPoint => transform.position;
    public Vector3 Velocity
    {
        get
        {
            if (!IsSpawned) return Vector3.zero;
            double now = ArrowClock.Now(NetworkManager);
            return (PathAt(now + 0.05) - PathAt(now - 0.05)) / 0.1f;
        }
    }
    public static readonly System.Collections.Generic.List<PowerUpBalloon> All = new System.Collections.Generic.List<PowerUpBalloon>();

    private void Awake()
    {
        anchor = transform.position; // where it was placed; the server's moved copy may overwrite the transform on join
    }

    public override void OnNetworkSpawn()
    {
        All.Add(this);
        PowerUpTargets.All.Add(this);
        AimAssistTargets.All.Add(this);
        BuildVisual();
        content.OnValueChanged += OnContentChanged;
        if (IsServer)
        {
            phase.Value = Random.Range(0f, Mathf.PI * 2f);
            content.Value = Pick();
        }
        Refresh();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        PowerUpTargets.All.Remove(this);
        AimAssistTargets.All.Remove(this);
        content.OnValueChanged -= OnContentChanged;
    }

    // Balloons favour the strong arrow power-ups, the volley most of all.
    private static PowerUpType Pick()
    {
        float roll = Random.value;
        if (roll < 0.3f) return PowerUpType.Volley;
        if (roll < 0.45f) return PowerUpType.Explosive;
        if (roll < 0.58f) return PowerUpType.Giant;
        if (roll < 0.70f) return PowerUpType.Bounce;
        if (roll < 0.80f) return PowerUpType.Teleport;
        if (roll < 0.90f) return PowerUpType.Fire;
        return PowerUpType.Shield;
    }

    public void ServerResetForMatch()
    {
        content.Value = Pick();
    }

    public ArrowTargetResponse ServerOnArrowHit(in ArrowTargetHit hit)
    {
        Pop(hit.Shooter);
        return ArrowTargetResponse.PassThrough;
    }

    private void Pop(ulong shooter)
    {
        if (!IsServer || content.Value == PowerUpType.None) return;
        if (PartyMatch.Instance != null && PartyMatch.Instance.Phase == MatchPhase.Ended) return;

        var type = content.Value;
        content.Value = PowerUpType.None;
        readyAt.Value = ArrowClock.Now(NetworkManager) + respawnSeconds;
        PartyEvents.RaiseBalloonPopped(shooter);

        if (PartyPlayer.TryGet(shooter, out var player) &&
            player.TryGetComponent(out PlayerPowerUps powerUps) &&
            player.TryGetComponent(out PlayerHealth health) && !health.IsDead)
        {
            powerUps.ServerGrant(type);
        }
    }

    private void Update()
    {
        if (!IsSpawned) return;
        if (IsServer && content.Value == PowerUpType.None && ArrowClock.Now(NetworkManager) >= readyAt.Value)
            content.Value = Pick();

        double now = ArrowClock.Now(NetworkManager);
        float time = (float)(now % 100000.0);
        transform.position = PathAt(now);
        if (visual != null)
        {
            visual.localRotation = Quaternion.Euler(Mathf.Sin(time * 1.3f) * 6f, time * 20f, Mathf.Cos(time * 1.1f) * 6f);
            line.SetPosition(0, visual.TransformPoint(new Vector3(0f, -0.95f, 0f)));
            line.SetPosition(1, visual.TransformPoint(new Vector3(0f, -2.0f, 0f)));
        }
    }

    // Where it is at a time on the shared clock. A rarer power-up flies the same curve faster; the jump when that
    // changes happens while the balloon is gone.
    private Vector3 PathAt(double now)
    {
        float time = (float)(now % 100000.0);
        float angle = time * PowerUpCatalog.BalloonPace(content.Value) / period * Mathf.PI * 2f + phase.Value;
        return anchor + new Vector3(Mathf.Cos(angle) * wander, height + Mathf.Sin(angle * 3f) * 0.5f, Mathf.Sin(angle * 2f) * wander * 0.55f);
    }

    private void OnContentChanged(PowerUpType previous, PowerUpType current)
    {
        if (previous != PowerUpType.None && current == PowerUpType.None)
        {
            PartyFx.Pop(transform.position, PowerUpCatalog.Get(previous).Color);
            PartyCameraShake.AddAt(transform.position, 0.15f);
        }
        else if (current != PowerUpType.None && previous == PowerUpType.None && IsSpawned)
        {
            PartyFx.Sparks(transform.position, PowerUpCatalog.Get(current).Color, 20);
        }
        Refresh();
    }

    private void BuildVisual()
    {
        if (visual != null) return;
        visual = new GameObject("BalloonVisual").transform;
        visual.SetParent(transform, false);

        balloonRenderer = PartyLook.Primitive(PrimitiveType.Sphere, visual, Vector3.zero, new Vector3(1.6f, 1.9f, 1.6f), PartyLook.Glow, Color.white).GetComponent<Renderer>();
        PartyLook.Primitive(PrimitiveType.Sphere, visual, new Vector3(0f, -0.98f, 0f), Vector3.one * 0.2f, PartyLook.Lit, new Color(0.9f, 0.9f, 0.9f));
        var crate = PartyLook.Primitive(PrimitiveType.Cube, visual, new Vector3(0f, -2.25f, 0f), Vector3.one * 0.6f, PartyLook.Lit, new Color(0.55f, 0.38f, 0.2f));
        crateRenderer = crate.GetComponent<Renderer>();
        PartyLook.Primitive(PrimitiveType.Cube, crate.transform, Vector3.zero, new Vector3(1.04f, 0.25f, 1.04f), PartyLook.Glow, Color.white);
        label = PartyLook.Label(visual, new Vector3(0f, 1.6f, 0f), "", Color.white, 5f);

        line = PartyLook.Rope(visual, 0.03f, new Color(0.9f, 0.9f, 0.9f));

        var colliderObject = new GameObject("BalloonHit");
        colliderObject.layer = PartyLayers.ArrowTarget;
        colliderObject.transform.SetParent(transform, false);
        colliderObject.transform.localPosition = new Vector3(0f, -0.5f, 0f);
        var sphere = colliderObject.AddComponent<SphereCollider>();
        sphere.radius = k_HitRadius;
        colliderObject.AddComponent<ArrowPassThrough>();
        hitCollider = sphere;
    }

    private void Refresh()
    {
        if (visual == null) return;
        var type = content.Value;
        bool has = type != PowerUpType.None;
        visual.gameObject.SetActive(has);
        hitCollider.enabled = has;
        if (!has) return;

        var info = PowerUpCatalog.Get(type);
        float size = PowerUpCatalog.BalloonSize(type);
        visual.localScale = Vector3.one * size;
        hitCollider.radius = k_HitRadius * size;
        hitCollider.transform.localPosition = new Vector3(0f, -0.5f * size, 0f);
        PartyLook.Paint(balloonRenderer, info.Color, info.Color * 0.6f);
        foreach (var renderer in crateRenderer.GetComponentsInChildren<Renderer>())
            if (renderer != crateRenderer) PartyLook.Paint(renderer, info.Color, info.Color * 2f);
        label.text = info.Name;
        label.color = info.Color;
    }
}
