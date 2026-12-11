using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A red barrel. An arrow or a blast sets it off; a fire arrow lights a short fuse. Barrels next to
/// each other go off in a chain. It comes back a while later.
/// </summary>
public class ExplosiveBarrel : NetworkBehaviour, IArrowTarget, IExplosionReactive, IFlammable, IPartyResettable
{
    private enum BarrelState : byte { Ready, Burning, Gone }

    [SerializeField] private float radius = 4.5f;
    [SerializeField] private float damage = 95f;
    [SerializeField] private float fuseSeconds = 1.6f;
    [SerializeField] private float chainDelay = 0.18f;
    [SerializeField] private float respawnSeconds = 25f;

    private readonly NetworkVariable<BarrelState> barrelState = new NetworkVariable<BarrelState>(
        BarrelState.Ready, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private double fuseEnd;
    private double readyAt;
    private ulong attacker;
    private bool hasAttacker;
    private Renderer[] renderers;
    private Collider[] colliders;
    private GameObject flames;
    private Renderer band;
    private float popIn = 1f;
    private Vector3 baseScale;

    private double Now => ArrowClock.Now(NetworkManager);

    /// <summary>Standing and whole, so an arrow would set it alight.</summary>
    public bool IsReady => barrelState.Value == BarrelState.Ready;

    /// <summary>The barrels in the match, for aiming at.</summary>
    public static readonly List<ExplosiveBarrel> All = new List<ExplosiveBarrel>();

    private void Awake()
    {
        baseScale = transform.localScale;
    }

    public override void OnNetworkSpawn()
    {
        if (!All.Contains(this)) All.Add(this);
        BuildVisual();
        barrelState.OnValueChanged += OnStateChanged;
        Apply(barrelState.Value, barrelState.Value);
    }

    public override void OnNetworkDespawn()
    {
        All.Remove(this);
        barrelState.OnValueChanged -= OnStateChanged;
    }

    public void ServerResetForMatch()
    {
        barrelState.Value = BarrelState.Ready;
    }

    public ArrowTargetResponse ServerOnArrowHit(in ArrowTargetHit hit)
    {
        if (barrelState.Value == BarrelState.Gone) return ArrowTargetResponse.Stick;
        if ((hit.Mods & ArrowMods.Fire) != 0 && barrelState.Value == BarrelState.Ready)
        {
            Light(hit.Shooter, true, fuseSeconds);
            return ArrowTargetResponse.Stick;
        }
        attacker = hit.Shooter;
        hasAttacker = true;
        Explode();
        return ArrowTargetResponse.Vanish;
    }

    public void ServerOnExplosion(Vector3 center, float blastRadius, ulong by, bool byPlayer)
    {
        if (barrelState.Value == BarrelState.Gone) return;
        // A chain: go off a moment later so the blasts ripple outwards.
        Light(by, byPlayer, chainDelay, force: true);
    }

    public void ServerIgnite(ulong by)
    {
        if (barrelState.Value == BarrelState.Ready) Light(by, true, fuseSeconds);
    }

    private void Light(ulong by, bool byPlayer, float seconds, bool force = false)
    {
        if (!IsServer) return;
        double end = Now + seconds;
        if (barrelState.Value == BarrelState.Burning && !force) return;
        if (barrelState.Value == BarrelState.Burning && end >= fuseEnd) return;

        attacker = by;
        hasAttacker = byPlayer;
        fuseEnd = end;
        barrelState.Value = BarrelState.Burning;
    }

    private void Explode()
    {
        if (!IsServer || barrelState.Value == BarrelState.Gone) return;
        barrelState.Value = BarrelState.Gone;
        PartyEvents.RaiseBarrelExploded(hasAttacker ? attacker : PartyEvents.NoOne);
        readyAt = Now + respawnSeconds;

        Vector3 center = transform.position + Vector3.up * 0.6f;
        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerFx(FxKind.Explosion, center, Vector3.up, radius);
        PartyCombat.ServerExplosion(center, radius, damage, attacker, hasAttacker, DamageCause.Barrel);
    }

    private void Update()
    {
        if (!IsSpawned) return;

        if (IsServer)
        {
            if (barrelState.Value == BarrelState.Burning && Now >= fuseEnd) Explode();
            else if (barrelState.Value == BarrelState.Gone && Now >= readyAt) barrelState.Value = BarrelState.Ready;
        }

        if (popIn < 1f)
        {
            popIn = Mathf.MoveTowards(popIn, 1f, Time.deltaTime * 2.5f);
            float overshoot = 1f + Mathf.Sin(popIn * Mathf.PI) * 0.2f;
            transform.localScale = baseScale * popIn * overshoot;
        }

        if (band != null)
        {
            bool burning = barrelState.Value == BarrelState.Burning;
            float blink = burning ? (Mathf.Sin(Time.time * 30f) > 0f ? 4f : 0.5f) : 1.2f + Mathf.Sin(Time.time * 3f) * 0.4f;
            PartyLook.Paint(band, new Color(1f, 0.2f, 0.1f), new Color(1f, 0.15f, 0.05f) * blink);
        }
    }

    private void OnStateChanged(BarrelState previous, BarrelState current)
    {
        Apply(previous, current);
    }

    private void Apply(BarrelState previous, BarrelState current)
    {
        bool changed = previous != current;
        if (renderers == null) return;
        bool visible = current != BarrelState.Gone;
        foreach (var renderer in renderers) if (renderer != null) renderer.enabled = visible;
        foreach (var collider in colliders) if (collider != null) collider.enabled = visible;

        if (flames != null) flames.SetActive(current == BarrelState.Burning);
        else if (current == BarrelState.Burning) flames = PartyFx.CreateBurning(transform);

        if (changed && current == BarrelState.Burning) PartyAudio.Play(PartyAudio.Sound.FireStart, transform.position, 0.6f);
        if (changed && current == BarrelState.Ready && previous == BarrelState.Gone)
        {
            popIn = 0.01f;
            PartyFx.Sparks(transform.position + Vector3.up * 0.6f, new Color(1f, 0.3f, 0.2f), 12);
        }
    }

    private void BuildVisual()
    {
        if (renderers != null) return;
        band = PartyLook.Primitive(PrimitiveType.Cylinder, transform, new Vector3(0f, 0.55f, 0f), new Vector3(0.95f, 0.06f, 0.95f), PartyLook.Glow, Color.red).GetComponent<Renderer>();
        PartyLook.Primitive(PrimitiveType.Cylinder, transform, new Vector3(0f, 0.25f, 0f), new Vector3(0.95f, 0.04f, 0.95f), PartyLook.Glow, Color.red)
            .GetComponent<Renderer>();
        renderers = GetComponentsInChildren<Renderer>(true);
        colliders = GetComponentsInChildren<Collider>(true);
        foreach (var renderer in renderers)
            if (renderer != band && renderer.sharedMaterial != PartyLook.Glow) PartyLook.Paint(renderer, new Color(1f, 0.45f, 0.4f));
    }
}
