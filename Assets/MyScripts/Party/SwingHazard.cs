using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A log hung from a high frame on two ropes, pulled back and tied to a post. Only an arrow in the tie rope
/// lets it go (a fire arrow burns through it first); hitting the log, blasts and spreading fire do nothing.
/// The log then swings through the path below like a battering ram, smashing
/// whoever is in the way. After a while it is pulled back and tied again.
/// Every peer swings it from the same release time, so the swing itself is never sent.
/// </summary>
public class SwingHazard : NetworkBehaviour, IArrowTarget, IAimAssistTarget, IPartyResettable
{
    [SerializeField] private float length = 5.5f;
    [SerializeField] private float logLength = 3.6f;
    [SerializeField] private float logRadius = 0.42f;
    [SerializeField] private float pulledBackDegrees = 75f;
    [SerializeField] private float damping = 0.11f;
    [SerializeField] private float speedUp = 1.15f;
    [SerializeField] private float swingSeconds = 13f;
    [SerializeField] private float rearmSeconds = 3f;
    [SerializeField] private float lethalSpeed = 3f;
    [SerializeField] private float burnSeconds = 1f;

    private readonly NetworkVariable<double> releasedAt = new NetworkVariable<double>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    private Transform arm;
    private Transform log;
    private LineRenderer tieLine;
    private LineRenderer leftRope, rightRope;
    private CapsuleCollider tieCollider;
    private Vector3 tiePointLocal;
    private GameObject tieFlames;

    private ulong releasedBy;
    private bool releasedByPlayer;
    private bool burning;
    private double burnEnd;
    private float lastAngle;
    private readonly System.Collections.Generic.Dictionary<ulong, float> lastHit = new System.Collections.Generic.Dictionary<ulong, float>();

    private double Now => ArrowClock.Now(NetworkManager);
    private float Omega => Mathf.Sqrt(9.81f / length) * speedUp;

    public override void OnNetworkSpawn()
    {
        AimAssistTargets.All.Add(this);
        Build();
        releasedAt.OnValueChanged += OnReleasedChanged;
    }

    public override void OnNetworkDespawn()
    {
        AimAssistTargets.All.Remove(this);
        releasedAt.OnValueChanged -= OnReleasedChanged;
    }

    public void ServerResetForMatch()
    {
        releasedAt.Value = 0;
        burning = false;
        TieFireRpc(false);
    }

    // ---------------------------------------------------------------- release

    /// <summary>True while it is tied back and its tie rope can be shot.</summary>
    public bool Armed => IsSpawned && releasedAt.Value == 0;
    /// <summary>The middle of the tie rope, where to aim.</summary>
    public Vector3 RopePoint => tieCollider != null ? tieCollider.transform.position : transform.position;
    bool IAimAssistTarget.AssistReady => Armed;
    Vector3 IAimAssistTarget.AimPoint => RopePoint;
    Vector3 IAimAssistTarget.Velocity => Vector3.zero;

    public ArrowTargetResponse ServerOnArrowHit(in ArrowTargetHit hit)
    {
        if (hit.Collider != tieCollider) return ArrowTargetResponse.Stick; // the log or the frame: only the tie counts
        if ((hit.Mods & ArrowMods.Fire) != 0) ServerIgnite(hit.Shooter);
        else Release(hit.Shooter, true);
        return ArrowTargetResponse.PassThrough;
    }

    private void ServerIgnite(ulong attacker)
    {
        if (releasedAt.Value != 0 || burning) return;
        burning = true;
        burnEnd = Now + burnSeconds;
        releasedBy = attacker;
        releasedByPlayer = true;
        TieFireRpc(true);
    }

    [Rpc(SendTo.Everyone)]
    private void TieFireRpc(bool on)
    {
        if (on && tieFlames == null)
        {
            tieFlames = PartyFx.CreateBurning(transform);
            tieFlames.transform.position = transform.TransformPoint(tiePointLocal);
        }
        if (tieFlames != null) tieFlames.SetActive(on);
    }

    private void Release(ulong by, bool byPlayer)
    {
        if (!IsServer || releasedAt.Value != 0) return;
        releasedBy = by;
        releasedByPlayer = byPlayer;
        burning = false;
        if (byPlayer) PartyEvents.RaiseTrapSprung(by);
        lastHit.Clear();
        releasedAt.Value = Now;
        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerFx(FxKind.RopeSnap, transform.TransformPoint(tiePointLocal), Vector3.up, 1f);
        TieFireRpc(false);
    }

    private void OnReleasedChanged(double previous, double current)
    {
        if (current != 0 && previous == 0) PartyAudio.Play(PartyAudio.Sound.Dash, log != null ? log.position : transform.position, 1f, 0.5f);
    }

    // ---------------------------------------------------------------- the swing, the same on every peer

    private float AngleAt(double now, out bool held)
    {
        held = releasedAt.Value == 0;
        if (held) return pulledBackDegrees;

        float t = (float)(now - releasedAt.Value);
        if (t < swingSeconds) return SwingAngle(t);

        float k = Mathf.Clamp01((t - swingSeconds) / rearmSeconds);
        k = k * k * (3f - 2f * k);
        return Mathf.Lerp(SwingAngle(swingSeconds), pulledBackDegrees, k);
    }

    private float SwingAngle(float t) => pulledBackDegrees * Mathf.Exp(-damping * t) * Mathf.Cos(Omega * t);

    private void Update()
    {
        if (!IsSpawned || arm == null) return;
        double now = Now;
        float angle = AngleAt(now, out bool held);
        arm.localRotation = Quaternion.Euler(angle, 0f, 0f);

        Vector3 logLeft = log.TransformPoint(new Vector3(0f, -0.5f, 0f));
        Vector3 logRight = log.TransformPoint(new Vector3(0f, 0.5f, 0f));
        leftRope.SetPosition(0, transform.TransformPoint(new Vector3(-logLength * 0.4f, 0f, 0f)));
        leftRope.SetPosition(1, Vector3.Lerp(logLeft, logRight, 0.1f));
        rightRope.SetPosition(0, transform.TransformPoint(new Vector3(logLength * 0.4f, 0f, 0f)));
        rightRope.SetPosition(1, Vector3.Lerp(logLeft, logRight, 0.9f));

        Vector3 tie = transform.TransformPoint(tiePointLocal);
        Vector3 logMiddle = log.position;
        tieLine.enabled = held;
        tieCollider.enabled = held;
        if (held)
        {
            tieLine.SetPosition(0, tie);
            tieLine.SetPosition(1, logMiddle);
            Vector3 along = logMiddle - tie;
            tieCollider.transform.SetPositionAndRotation((tie + logMiddle) * 0.5f, Quaternion.FromToRotation(Vector3.up, along));
            tieCollider.height = along.magnitude + tieCollider.radius * 2f;
        }

        if (!IsServer) return;

        if (burning && now >= burnEnd) Release(releasedBy, releasedByPlayer);
        if (!held && now - releasedAt.Value >= swingSeconds + rearmSeconds) releasedAt.Value = 0;

        float delta = angle - lastAngle;
        float angularSpeed = Mathf.Abs(delta) * Mathf.Deg2Rad / Mathf.Max(Time.deltaTime, 1e-4f);
        lastAngle = angle;
        if (!held && angularSpeed * length >= lethalSpeed) Smash(logLeft, logRight, delta >= 0f ? 1f : -1f);
    }

    private void Smash(Vector3 a, Vector3 b, float direction)
    {
        // A growing angle moves the log towards the arm's back.
        Vector3 tangent = arm.TransformDirection(Vector3.back) * direction;
        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead) continue;
            if (lastHit.TryGetValue(PartyPlayer.IdOf(player), out float when) && Time.time - when < 1f) continue;

            bool touching = false;
            for (int i = 0; i < 3 && !touching; i++)
            {
                Vector3 point = player.transform.position + Vector3.up * (0.3f + i * 0.7f);
                Vector3 closest = a + Vector3.Project(point - a, b - a);
                if (Vector3.Dot(closest - a, b - a) < 0f) closest = a;
                if ((closest - a).sqrMagnitude > (b - a).sqrMagnitude) closest = b;
                touching = (closest - point).sqrMagnitude < (logRadius + 0.35f) * (logRadius + 0.35f);
            }
            if (!touching) continue;

            lastHit[PartyPlayer.IdOf(player)] = Time.time;
            player.ServerApplyDamage(new DamageInfo
            {
                Amount = 10000f,
                Point = player.transform.position + Vector3.up,
                Push = tangent * 14f + Vector3.up * 6f,
                Attacker = releasedBy,
                HasAttacker = releasedByPlayer,
                Cause = DamageCause.Crush,
            });
            if (PartyMatch.Instance != null) PartyMatch.Instance.ServerFx(FxKind.Crush, player.transform.position, Vector3.up, 2f);
        }
    }

    // ---------------------------------------------------------------- looks

    private void Build()
    {
        if (arm != null) return;
        Color wood = new Color(0.45f, 0.3f, 0.18f);
        Color darkWood = new Color(0.3f, 0.2f, 0.12f);

        // The frame: two posts down to the ground and the beam on top.
        float groundY = transform.position.y - length - 2f;
        if (Physics.Raycast(transform.position + Vector3.up, Vector3.down, out RaycastHit ground, length + 12f, PartyCombat.StaticMask, QueryTriggerInteraction.Ignore))
            groundY = ground.point.y;
        float postHeight = transform.position.y - groundY + 1.3f; // sunk a metre into the ground
        float halfWidth = logLength * 0.5f + 0.6f;
        foreach (float side in new[] { -1f, 1f })
        {
            var post = PartyLook.Primitive(PrimitiveType.Cube, transform, new Vector3(side * halfWidth, -postHeight * 0.5f + 0.15f, 0f),
                new Vector3(0.35f, postHeight, 0.35f), PartyLook.Lit, darkWood, default, true);
            post.name = "Post";
        }
        PartyLook.Primitive(PrimitiveType.Cube, transform, new Vector3(0f, 0.2f, 0f), new Vector3(halfWidth * 2f + 0.5f, 0.35f, 0.35f), PartyLook.Lit, darkWood);

        // The arm swings about the beam; the log hangs at its end.
        arm = new GameObject("Arm").transform;
        arm.SetParent(transform, false);
        log = PartyLook.Primitive(PrimitiveType.Capsule, arm, new Vector3(0f, -length, 0f), new Vector3(logRadius * 2f, logLength * 0.5f, logRadius * 2f),
            PartyLook.Lit, wood, default, true).transform;
        log.name = "Log";
        log.localRotation = Quaternion.Euler(0f, 0f, 90f);
        // Spikes along the log so it looks like it means it.
        for (int i = -2; i <= 2; i++)
            PartyLook.Primitive(PrimitiveType.Cube, log, new Vector3(0.62f, i * 0.32f, 0f), new Vector3(0.5f, 0.07f, 0.07f), PartyLook.Lit, new Color(0.6f, 0.6f, 0.65f));

        leftRope = PartyLook.Rope(transform, 0.07f, new Color(0.62f, 0.48f, 0.3f));
        rightRope = PartyLook.Rope(transform, 0.07f, new Color(0.62f, 0.48f, 0.3f));

        // The tie post behind the pulled-back log.
        Quaternion back = Quaternion.Euler(pulledBackDegrees + 10f, 0f, 0f);
        tiePointLocal = back * (Vector3.down * (length + 1.4f));
        Vector3 tieWorld = transform.TransformPoint(tiePointLocal);
        float tieGround = tieWorld.y - 6f;
        if (Physics.Raycast(tieWorld + Vector3.up, Vector3.down, out RaycastHit tieHit, 20f, PartyCombat.StaticMask, QueryTriggerInteraction.Ignore))
            tieGround = tieHit.point.y;
        float tieHeight = Mathf.Max(0.5f, tieWorld.y - tieGround + 0.2f);
        var tiePost = PartyLook.Primitive(PrimitiveType.Cube, transform, Vector3.zero, new Vector3(0.3f, tieHeight, 0.3f), PartyLook.Lit, darkWood, default, true);
        tiePost.transform.position = new Vector3(tieWorld.x, tieGround + tieHeight * 0.5f - 0.1f, tieWorld.z);

        tieLine = PartyLook.Rope(transform, 0.07f, new Color(0.75f, 0.6f, 0.35f));
        var tieObject = new GameObject("TieRopeHit");
        tieObject.layer = PartyLayers.ArrowTarget;
        tieObject.transform.SetParent(transform, false);
        tieCollider = tieObject.AddComponent<CapsuleCollider>();
        tieCollider.direction = 1;
        tieCollider.radius = 0.45f; // thicker than it looks: only the tie sets it off
        tieObject.AddComponent<ArrowPassThrough>().SetOwner(this);
    }
}
