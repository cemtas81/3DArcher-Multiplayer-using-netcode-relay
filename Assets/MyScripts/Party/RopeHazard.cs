using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

/// <summary>
/// A heavy thing (a boulder, a log, a spiked weight) hanging from a rope on a frame. Only an arrow in the rope
/// drops it (a fire arrow burns through it first); hitting the weight, blasts and spreading fire do nothing,
/// so a trap rewards a good shot. A rolling one then rolls off along its path. Anyone it lands on
/// or rolls over is crushed, and the kill goes to whoever cut the rope. It comes back later.
/// The server simulates the fall; the others see it through the NetworkTransform.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class RopeHazard : NetworkBehaviour, IArrowTarget, IAimAssistTarget, IPartyResettable
{
    private enum Phase : byte { Hanging, Falling, Gone }

    [Header("Rope")]
    [SerializeField] private Transform anchor;
    [SerializeField, Tooltip("Where the rope is tied on this object, in its own space.")]
    private Vector3 hookLocal = new Vector3(0f, 1f, 0f);
    [SerializeField] private float ropeWidth = 0.08f;
    [SerializeField] private float swingDegrees = 6f;
    [SerializeField] private float swingPeriod = 3.4f;
    [SerializeField] private float burnSeconds = 1.2f;

    [Header("Fall")]
    [SerializeField] private bool roll = true;
    [SerializeField] private Vector3 rollDirection = Vector3.forward;
    [SerializeField] private float rollSpeed = 8f;
    [SerializeField] private float rollSeconds = 6f;
    [SerializeField] private float lethalSpeed = 2.2f;
    [SerializeField] private float lifeSeconds = 11f;
    [SerializeField] private float respawnSeconds = 16f;

    private readonly NetworkVariable<Phase> phase = new NetworkVariable<Phase>(
        Phase.Hanging, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Rigidbody body;
    private NetworkTransform networkTransform;
    private Collider mainCollider;
    private Renderer[] renderers;
    private Collider[] colliders;
    private Vector3 homePosition;
    private Quaternion homeRotation;
    private float ropeLength;
    private Vector3 swingAxis;
    private LineRenderer ropeLine;
    private CapsuleCollider ropeCollider;
    private GameObject ropeFlames;

    private double phaseSince;
    private double burnEnd;
    private bool ropeBurning;
    private ulong cutter;
    private bool hasCutter;
    private float stillTime;

    private double Now => ArrowClock.Now(NetworkManager);

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        networkTransform = GetComponent<NetworkTransform>();
        PartyLayers.SetLayerRecursively(gameObject, PartyLayers.Prop);
        homePosition = transform.position;
        homeRotation = transform.rotation;
        if (anchor != null) ropeLength = Vector3.Distance(anchor.position, transform.TransformPoint(hookLocal));
        Vector3 along = rollDirection.sqrMagnitude > 0.01f ? rollDirection : transform.forward;
        along.y = 0f;
        rollDirection = along.normalized;
        swingAxis = Vector3.Cross(Vector3.up, rollDirection).normalized;
        if (swingAxis.sqrMagnitude < 0.5f) swingAxis = Vector3.right;

        mainCollider = GetComponent<Collider>();
        renderers = GetComponentsInChildren<Renderer>(true);
        colliders = GetComponentsInChildren<Collider>(true);
    }

    public override void OnNetworkSpawn()
    {
        AimAssistTargets.All.Add(this);
        if (!IsServer) body.isKinematic = true; // only the server moves it
        BuildRope();
        phase.OnValueChanged += OnPhaseChanged;
        if (IsServer) Hang();
        Apply(phase.Value, phase.Value);
    }

    public override void OnNetworkDespawn()
    {
        AimAssistTargets.All.Remove(this);
        phase.OnValueChanged -= OnPhaseChanged;
        if (ropeLine != null) Destroy(ropeLine.transform.parent.gameObject);
    }

    public void ServerResetForMatch()
    {
        Hang();
    }

    // ---------------------------------------------------------------- what cuts the rope

    /// <summary>True while it hangs and its rope can be shot.</summary>
    public bool Armed => IsSpawned && phase.Value == Phase.Hanging;
    /// <summary>The middle of the rope, where to aim.</summary>
    public Vector3 RopePoint => ropeCollider != null ? ropeCollider.transform.position : transform.position;
    bool IAimAssistTarget.AssistReady => Armed;
    Vector3 IAimAssistTarget.AimPoint => RopePoint;
    Vector3 IAimAssistTarget.Velocity => Vector3.zero;

    public ArrowTargetResponse ServerOnArrowHit(in ArrowTargetHit hit)
    {
        if (hit.Collider != ropeCollider) return ArrowTargetResponse.Stick; // the weight itself: only the rope counts
        if ((hit.Mods & ArrowMods.Fire) != 0) ServerIgnite(hit.Shooter);
        else Cut(hit.Shooter, true);
        return ArrowTargetResponse.PassThrough;
    }

    private void ServerIgnite(ulong attacker)
    {
        if (phase.Value != Phase.Hanging || ropeBurning) return;
        ropeBurning = true;
        burnEnd = Now + burnSeconds;
        cutter = attacker;
        hasCutter = true;
        RopeFireRpc(true);
    }

    [Rpc(SendTo.Everyone)]
    private void RopeFireRpc(bool on)
    {
        if (on && ropeFlames == null && anchor != null) ropeFlames = PartyFx.CreateBurning(ropeLine.transform);
        if (ropeFlames != null) ropeFlames.SetActive(on);
    }

    private void Cut(ulong by, bool byPlayer)
    {
        if (!IsServer || phase.Value != Phase.Hanging) return;
        cutter = by;
        hasCutter = byPlayer;
        ropeBurning = false;
        if (byPlayer) PartyEvents.RaiseTrapSprung(by);

        Vector3 swingVelocity = SwingVelocity(Now);
        body.isKinematic = false;
        body.linearVelocity = swingVelocity;
        body.angularVelocity = Vector3.zero;
        phaseSince = Now;
        stillTime = 0f;
        phase.Value = Phase.Falling;

        if (PartyMatch.Instance != null)
            PartyMatch.Instance.ServerFx(FxKind.RopeSnap, transform.TransformPoint(hookLocal), Vector3.up, 1f);
        RopeFireRpc(false);
    }

    // ---------------------------------------------------------------- server simulation

    private void Hang()
    {
        if (!IsServer) return;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.isKinematic = true;
        transform.SetPositionAndRotation(homePosition, homeRotation);
        if (networkTransform != null && IsSpawned) networkTransform.Teleport(homePosition, homeRotation, transform.localScale);
        ropeBurning = false;
        phaseSince = Now;
        phase.Value = Phase.Hanging;
        RopeFireRpc(false);
    }

    private float SwingAngle(double time) => swingDegrees * Mathf.Sin((float)(time % 10000.0) / swingPeriod * Mathf.PI * 2f);

    private Vector3 SwingVelocity(double time)
    {
        float omega = Mathf.PI * 2f / swingPeriod;
        float angularSpeed = swingDegrees * Mathf.Deg2Rad * omega * Mathf.Cos((float)(time % 10000.0) / swingPeriod * Mathf.PI * 2f);
        Vector3 arm = transform.TransformPoint(hookLocal) - (anchor != null ? anchor.position : transform.position);
        return Vector3.Cross(swingAxis * angularSpeed, -arm) * -1f;
    }

    private void Update()
    {
        if (!IsSpawned || !IsServer) return;

        switch (phase.Value)
        {
            case Phase.Hanging:
                if (anchor != null)
                {
                    Quaternion swing = Quaternion.AngleAxis(SwingAngle(Now), swingAxis);
                    Vector3 hook = anchor.position + swing * (Vector3.down * ropeLength);
                    Quaternion rotation = swing * homeRotation;
                    transform.SetPositionAndRotation(hook - rotation * Vector3.Scale(hookLocal, transform.lossyScale), rotation);
                }
                if (ropeBurning && Now >= burnEnd) Cut(cutter, hasCutter);
                break;

            case Phase.Gone:
                if (Now - phaseSince >= respawnSeconds) Hang();
                break;
        }
    }

    private void FixedUpdate()
    {
        if (!IsSpawned || !IsServer || phase.Value != Phase.Falling) return;

        float age = (float)(Now - phaseSince);
        Vector3 velocity = body.linearVelocity;

        if (roll && age > 0.35f && age < rollSeconds)
        {
            // Keep it rolling down its path even on flat ground.
            Vector3 horizontal = new Vector3(velocity.x, 0f, velocity.z);
            Vector3 wanted = rollDirection * rollSpeed;
            Vector3 push = wanted - horizontal;
            push.y = 0f;
            body.AddForce(Vector3.ClampMagnitude(push, rollSpeed) * 2.2f, ForceMode.Acceleration);
        }

        if (velocity.magnitude >= lethalSpeed) Crush(velocity);

        stillTime = velocity.magnitude < 0.4f ? stillTime + Time.fixedDeltaTime : 0f;
        bool done = age > lifeSeconds || transform.position.y < -8f || (age > rollSeconds && stillTime > 1.5f) || (!roll && age > 4f && stillTime > 2.5f);
        if (done)
        {
            if (PartyMatch.Instance != null) PartyMatch.Instance.ServerFx(FxKind.Dust, transform.position, Vector3.up, 4f);
            body.isKinematic = true;
            phaseSince = Now;
            phase.Value = Phase.Gone;
        }
    }

    private void Crush(Vector3 velocity)
    {
        if (mainCollider == null) return;
        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead) continue;
            Vector3 feet = player.transform.position;
            bool touching = false;
            for (int i = 0; i < 3 && !touching; i++)
            {
                Vector3 point = feet + Vector3.up * (0.3f + i * 0.7f);
                touching = (mainCollider.ClosestPoint(point) - point).sqrMagnitude < 0.45f * 0.45f;
            }
            if (!touching) continue;

            player.ServerApplyDamage(new DamageInfo
            {
                Amount = 10000f,
                Point = mainCollider.ClosestPoint(feet + Vector3.up),
                Push = velocity * 1.2f + Vector3.up * 3f,
                Attacker = cutter,
                HasAttacker = hasCutter,
                Cause = DamageCause.Crush,
            });
            if (PartyMatch.Instance != null) PartyMatch.Instance.ServerFx(FxKind.Crush, feet, Vector3.up, 2f);
        }
    }

    // ---------------------------------------------------------------- every peer

    private void OnPhaseChanged(Phase previous, Phase current) => Apply(previous, current);

    private void Apply(Phase previous, Phase current)
    {
        bool visible = current != Phase.Gone;
        foreach (var renderer in renderers) if (renderer != null) renderer.enabled = visible;
        foreach (var collider in colliders) if (collider != null) collider.enabled = visible;
        if (current == Phase.Hanging && previous == Phase.Gone)
            PartyFx.Sparks(transform.position, new Color(0.9f, 0.8f, 0.5f), 16);
    }

    private void BuildRope()
    {
        if (anchor == null || ropeLine != null) return;

        var holder = new GameObject(name + "_Rope");
        holder.transform.SetParent(anchor, false);
        ropeLine = PartyLook.Rope(holder.transform, ropeWidth, new Color(0.62f, 0.48f, 0.3f));

        var colliderObject = new GameObject("RopeHit");
        colliderObject.layer = PartyLayers.ArrowTarget;
        colliderObject.transform.SetParent(holder.transform, false);
        ropeCollider = colliderObject.AddComponent<CapsuleCollider>();
        ropeCollider.direction = 1;
        ropeCollider.radius = 0.45f; // much thicker than it looks: only the rope sets it off, so it must be fair to hit
        colliderObject.AddComponent<ArrowPassThrough>().SetOwner(this);
    }

    private void LateUpdate()
    {
        if (ropeLine == null) return;

        Vector3 top = anchor.position;
        bool hanging = phase.Value == Phase.Hanging;
        Vector3 bottom = hanging ? transform.TransformPoint(hookLocal) : top + Vector3.down * 0.7f;
        ropeLine.SetPosition(0, top);
        ropeLine.SetPosition(1, bottom);

        ropeCollider.enabled = hanging;
        if (!hanging) return;
        Vector3 middle = (top + bottom) * 0.5f;
        Vector3 along = bottom - top;
        ropeCollider.transform.SetPositionAndRotation(middle, Quaternion.FromToRotation(Vector3.up, along));
        ropeCollider.height = along.magnitude + ropeCollider.radius * 2f;
    }
}
