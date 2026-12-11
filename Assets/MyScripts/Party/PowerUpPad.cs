using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A balloon tied to a stake, swaying a few metres over its spot with an ordinary power-up (never the volley: that
/// one only flies on the drifting <see cref="PowerUpBalloon"/>s). Shoot it and the power-up is yours; walking under
/// it gives nothing and blasts do not pop it. A new one is blown up a few seconds later, smaller when it holds
/// something rarer (<see cref="PowerUpCatalog.BalloonSize"/>). Every peer sways it the same way from the shared
/// clock, so only what it holds is sent. (Still named after the ground pads it replaced; the maps place it.)
/// </summary>
public class PowerUpPad : NetworkBehaviour, IArrowTarget, IPowerUpTarget, IPartyResettable
{
    [SerializeField] private float respawnMin = 8f;
    [SerializeField] private float respawnMax = 14f;
    [SerializeField, Tooltip("How high the balloon floats over its stake (metres); lower when something is above.")]
    private float height = 4.5f;

    private const float k_MinHeight = 2.8f;
    private const float k_Sway = 0.6f;
    private const float k_HitRadius = 1.15f; // generous, like the drifting balloons
    private const float k_StakeTop = 0.9f;

    private readonly NetworkVariable<PowerUpType> content = new NetworkVariable<PowerUpType>(
        PowerUpType.None, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<double> readyAt = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    public static readonly List<PowerUpPad> All = new List<PowerUpPad>();

    private Transform balloon;   // moves with the sway; holds the look and the hit sphere
    private Transform visual;
    private Renderer balloonRenderer;
    private readonly List<Renderer> crateTrim = new List<Renderer>();
    private TextMeshPro label;
    private Light glow;
    private LineRenderer rope;
    private SphereCollider hitCollider;
    private float lift;
    private float seed;
    private float popScale = 1f;

    public PowerUpType Content => content.Value;
    public bool AssistReady => content.Value != PowerUpType.None;
    public Vector3 AimPoint => balloon != null ? balloon.position : transform.position + Vector3.up * height;
    public Vector3 Velocity
    {
        get
        {
            if (!IsSpawned) return Vector3.zero;
            double now = ArrowClock.Now(NetworkManager);
            return (Offset(now + 0.05) - Offset(now - 0.05)) / 0.1f;
        }
    }

    public override void OnNetworkSpawn()
    {
        All.Add(this);
        PowerUpTargets.All.Add(this);
        AimAssistTargets.All.Add(this);
        Place();
        BuildVisual();
        content.OnValueChanged += OnContentChanged;
        if (IsServer) content.Value = Pick();
        Refresh();
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        PowerUpTargets.All.Remove(this);
        AimAssistTargets.All.Remove(this);
        content.OnValueChanged -= OnContentChanged;
    }

    // The same on every peer: the spot decides the sway, and the scenery above it how high the balloon may go.
    private void Place()
    {
        Vector3 spot = transform.position;
        seed = Mathf.Repeat(spot.x * 12.9898f + spot.z * 78.233f, Mathf.PI * 2f);
        lift = height;
        if (Physics.Raycast(spot + Vector3.up * 0.5f, Vector3.up, out RaycastHit roof, height + 1.5f, PartyCombat.StaticMask & ~(1 << PartyLayers.Prop), QueryTriggerInteraction.Ignore))
            lift = Mathf.Clamp(roof.distance + 0.5f - 1.3f, k_MinHeight, height);
    }

    // A weighted pick that avoids a third balloon showing the same thing, so the arena stays varied.
    private PowerUpType Pick()
    {
        PowerUpType pick = PowerUpType.Triple;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            pick = PowerUpCatalog.Pick(Random.value, allowRare: false);
            int same = 0;
            foreach (var pad in All) if (pad != this && pad.content.Value == pick) same++;
            if (same < 2) break;
        }
        return pick;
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
        readyAt.Value = ArrowClock.Now(NetworkManager) + Random.Range(respawnMin, respawnMax);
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

        if (balloon == null) return;
        double now = ArrowClock.Now(NetworkManager);
        balloon.position = transform.position + Offset(now);
        if (!visual.gameObject.activeSelf) return;

        float time = (float)(now % 100000.0);
        popScale = Mathf.MoveTowards(popScale, 1f, Time.deltaTime * 3f);
        float pop = 1f + Mathf.Sin(popScale * Mathf.PI) * 0.35f;
        visual.localScale = Vector3.one * (PowerUpCatalog.BalloonSize(content.Value) * popScale * pop);
        visual.localRotation = Quaternion.Euler(Mathf.Sin(time * 1.3f + seed) * 5f, time * 25f, Mathf.Cos(time * 1.1f + seed) * 5f);
        rope.SetPosition(0, transform.position + Vector3.up * k_StakeTop);
        rope.SetPosition(1, visual.TransformPoint(new Vector3(0f, -1.9f, 0f)));
    }

    // The balloon's place over the stake at a time on the shared clock.
    private Vector3 Offset(double now)
    {
        float time = (float)(now % 100000.0);
        return new Vector3(
            Mathf.Sin(time * 0.7f + seed) * k_Sway,
            lift + Mathf.Sin(time * 1.3f + seed * 2f) * 0.25f,
            Mathf.Cos(time * 0.55f + seed * 3f) * k_Sway);
    }

    private void OnContentChanged(PowerUpType previous, PowerUpType current)
    {
        if (balloon != null && previous != PowerUpType.None && current == PowerUpType.None)
        {
            PartyFx.Pop(balloon.position, PowerUpCatalog.Get(previous).Color);
            PartyCameraShake.AddAt(balloon.position, 0.15f);
        }
        else if (balloon != null && current != PowerUpType.None && previous == PowerUpType.None && IsSpawned)
        {
            popScale = 0.01f; // blown up again
            PartyFx.Sparks(balloon.position, PowerUpCatalog.Get(current).Color, 14);
        }
        Refresh();
    }

    // ---------------------------------------------------------------- looks

    private void BuildVisual()
    {
        if (balloon != null) return;

        // The stake stays on the ground.
        var stake = new GameObject("Stake").transform;
        stake.SetParent(transform, false);
        PartyLook.Primitive(PrimitiveType.Cylinder, stake, new Vector3(0f, k_StakeTop * 0.5f, 0f), new Vector3(0.14f, k_StakeTop * 0.5f, 0.14f), PartyLook.Lit, new Color(0.42f, 0.3f, 0.18f));
        PartyLook.Primitive(PrimitiveType.Sphere, stake, new Vector3(0f, k_StakeTop, 0f), Vector3.one * 0.2f, PartyLook.Lit, new Color(0.62f, 0.48f, 0.3f));

        balloon = new GameObject("TiedBalloon").transform;
        balloon.SetParent(transform, false);
        balloon.localPosition = Vector3.up * lift;

        visual = new GameObject("BalloonVisual").transform;
        visual.SetParent(balloon, false);
        balloonRenderer = PartyLook.Primitive(PrimitiveType.Sphere, visual, Vector3.zero, new Vector3(1.4f, 1.65f, 1.4f), PartyLook.Glow, Color.white).GetComponent<Renderer>();
        PartyLook.Primitive(PrimitiveType.Sphere, visual, new Vector3(0f, -0.85f, 0f), Vector3.one * 0.18f, PartyLook.Lit, new Color(0.9f, 0.9f, 0.9f));
        var crate = PartyLook.Primitive(PrimitiveType.Cube, visual, new Vector3(0f, -1.6f, 0f), Vector3.one * 0.5f, PartyLook.Lit, new Color(0.55f, 0.38f, 0.2f));
        crateTrim.Add(PartyLook.Primitive(PrimitiveType.Cube, crate.transform, Vector3.zero, new Vector3(1.04f, 0.25f, 1.04f), PartyLook.Glow, Color.white).GetComponent<Renderer>());
        label = PartyLook.Label(visual, new Vector3(0f, 1.4f, 0f), "", Color.white, 5f);
        glow = PartyLook.PointLight(visual, new Vector3(0f, -0.6f, 0f), Color.white, 5f, 2f);

        rope = PartyLook.Rope(transform, 0.03f, new Color(0.9f, 0.9f, 0.9f));

        var colliderObject = new GameObject("BalloonHit");
        colliderObject.layer = PartyLayers.ArrowTarget;
        colliderObject.transform.SetParent(balloon, false);
        hitCollider = colliderObject.AddComponent<SphereCollider>();
        hitCollider.radius = k_HitRadius;
        colliderObject.AddComponent<ArrowPassThrough>();
    }

    private void Refresh()
    {
        if (visual == null) return;
        var type = content.Value;
        bool has = type != PowerUpType.None;
        visual.gameObject.SetActive(has);
        rope.enabled = has;
        hitCollider.enabled = has;
        if (!has) return;

        var info = PowerUpCatalog.Get(type);
        float size = PowerUpCatalog.BalloonSize(type);
        hitCollider.radius = k_HitRadius * size;
        hitCollider.transform.localPosition = new Vector3(0f, -0.4f * size, 0f);
        PartyLook.Paint(balloonRenderer, info.Color, info.Color * 0.6f);
        foreach (var trim in crateTrim) PartyLook.Paint(trim, info.Color, info.Color * 2f);
        label.text = info.Name;
        label.color = info.Color;
        glow.color = info.Color;
    }
}
