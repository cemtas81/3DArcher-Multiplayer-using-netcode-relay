using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A local arrow. It is not a network object: each peer flies its own copy from the same
/// <see cref="ArrowShot"/>, every frame, on the exact curve. The server's copy also decides
/// what was hit and tells the others through <see cref="ArrowLauncher"/>.
/// Power-ups change how it looks, bounces, pierces and what happens where it lands.
/// </summary>
public class ArrowProjectile : MonoBehaviour
{
    [Header("Flight")]
    [SerializeField] private float speed = 20f;
    [SerializeField, Tooltip("How fast an arrow that started late (network delay) catches up, as a fraction of its speed.")]
    private float catchUpRate = 0.5f;
    [SerializeField, Tooltip("Seconds a missed arrow stays before it is recycled.")]
    private float missLifetime = 2f;

    [Header("Hit")]
    [SerializeField] private float damage = 20f;
    [SerializeField] private float stickDuration = 3f;
    [SerializeField] private float surfaceBackOffset = 0.02f;
    [SerializeField] private LayerMask hitMask = ~0;
    [SerializeField] private QueryTriggerInteraction triggerInteraction = QueryTriggerInteraction.Ignore;
    [SerializeField, Tooltip("0 uses a ray; above 0 sweeps a sphere of this radius.")]
    private float sphereRadius = 0f;

    [Header("Skill")]
    [SerializeField, Tooltip("Damage on people at the lightest and at a full draw, as a multiple of the arrow's own.")]
    private Vector2 drawDamage = new Vector2(0.5f, 1f);
    [SerializeField, Tooltip("A perfect release (let go just as the draw is full) hits people this many times harder.")]
    private float perfectDamage = 1.5f;
    [SerializeField, Tooltip("A person struck from at least this far from the bow is a long shot (metres).")]
    private float longShotDistance = 30f;
    [SerializeField, Tooltip("A long shot hits this many times harder.")]
    private float longShotDamage = 1.25f;

    [Header("Seal")]
    [SerializeField, Tooltip("How far a sealed straight arrow bends after the body part it was let go on, metres. If that part gets further away than this (a dash), the seal breaks and the arrow flies on as it is.")]
    private float sealBend = 2.5f;
    [SerializeField, Tooltip("The same for an arrow shot in an arc, at the start of its flight.")]
    private float arcSealBend = 1f;
    [SerializeField, Tooltip("An arc flies long: its bend grows by this much for each second it takes to get there, so running (even sprinting) does not shake it off; a dash does.")]
    private float arcSealPerSecond = 11f;

    [Header("Visual")]
    [SerializeField] private TrailRenderer trail;

    [Header("Power-ups")]
    [SerializeField, Tooltip("How many times thicker than a normal arrow a giant one grows.")]
    private float giantScale = 20f;
    [SerializeField, Tooltip("How many times longer than a normal arrow a giant one grows.")]
    private float giantLength = 6f;
    [SerializeField] private float giantDamage = 1.6f;
    [SerializeField] private float giantPush = 11f;
    [SerializeField, Tooltip("Hit radius of a giant arrow at full size, metres. It widens as the arrow grows.")]
    private float giantRadius = 0.8f;
    [SerializeField, Tooltip("Most a giant arrow reaches back past the bow while it grows, metres, so it never fills the camera.")]
    private float giantReachBack = 4f;
    [SerializeField] private int maxBounces = 3;
    [SerializeField] private float bounceKeep = 0.75f;
    [SerializeField] private float minBounceSpeed = 5f;
    [SerializeField] private float bounceHorizon = 2.5f;

    private enum State { Idle, Flying, Stopped, Stuck, Missed }
    private enum SweepMode { Authority, Predict, Follow }

    private const float k_SweepStep = 0.5f;
    private const float k_ResumeTolerance = 0.25f;
    private const float k_MaxResumeCatchUp = 0.5f;
    private const float k_BodyDepth = 1.2f; // how far past a character's capsule the body is looked for
    private const float k_GiantGrowDistance = 3f; // metres a giant arrow flies before it is full size

    private static readonly Dictionary<GameObject, Stack<ArrowProjectile>> s_Pool = new Dictionary<GameObject, Stack<ArrowProjectile>>();
    private static readonly RaycastHit[] s_Hits = new RaycastHit[24];
    private static readonly List<Collider> s_Parts = new List<Collider>();
    private static Transform s_Root;

    private readonly ArrowPath m_Path = new ArrowPath();
    private GameObject m_Prefab;
    private Vector3 m_BaseScale;
    private float m_TipZ, m_TailZ;   // the mesh's front and back along its length, in its own units
    private float m_BaseTrailWidth = -1f;
    private Gradient m_BaseTrailColors;
    private ArrowLauncher m_Launcher;
    private Transform m_IgnoreRoot;
    private Transform m_DodgedRoot;  // the one it was sealed to dashed out of its way in time: it passes them by
    private ushort m_ShotId;
    private byte m_Sub;
    private ulong m_Shooter;
    private State m_State;
    private bool m_Authoritative;
    private float m_FlightSpeed;
    private float m_StateTimer;

    // Power-ups.
    private ArrowMods m_Mods;
    private ShotFlags m_Flags;       // a perfect release, a piercing arrow
    private bool m_Arc;              // an arcing shot: it splashes a little where it lands
    private float m_DamageScale = 1f; // what the draw and the release do to its damage on people
    private Vector3 m_Origin;        // where it left the bow, for long shots
    private bool m_StruckPlayer;     // server: it has hurt an opponent
    private bool m_StruckTarget;     // server: it has hit a balloon, a rope or a barrel
    private static readonly Color k_PierceColor = new Color(1f, 0.9f, 0.5f);
    private LagCompensation.Shot m_Rewind; // the others as this arrow's shooter saw them (server, remote shooters only)
    private const float k_RewindReach = 5f;  // beyond a sweep, how far to look for players to put back where they were seen

    // The seal (see ArrowShot): the body part this arrow was let go on. It bends after that part as it moves, and
    // meets it at the end of its flight, unless the part gets further away than the arrow can bend.
    private bool m_Sealed;
    private bool m_SealBroken;        // it got away, or the arrow struck something first: it flies on as it is
    private NetworkObject m_SealTarget;
    private PlayerHealth m_SealHealth;
    private Collider m_SealCollider;
    private Transform m_SealPart;
    private Vector3 m_SealLocal;      // the spot, in the part's own space
    private bool m_SealDirect;
    private float m_SealDistance;     // along the path, where it meets the part
    private Vector3 m_SealStart;      // where the path meets it: where the part was when the bow was let go
    private float m_SealBudget;
    private Vector3 m_SealOffset;     // how far the part has moved since: how much the arrow bends by the end
    private float m_BendCutoff = float.MaxValue; // a bounce: from there on the path is the world's again
    private const float k_BendProbe = 0.05f;
    private static readonly Color k_SealColor = new Color(1f, 0.5f, 0.45f);
    private static readonly ArrowPath s_ScratchPath = new ArrowPath();
    private static readonly RaycastHit[] s_SealHits = new RaycastHit[24];
    private int m_BouncesLeft;
    private readonly List<int> m_Touched = new List<int>(4);
    private readonly List<(float distance, Vector3 point)> m_BounceMarks = new List<(float, Vector3)>(4);
    private int m_BounceMarksShown;
    private GameObject m_Glow;
    private ParticleSystem m_GlowSystem;
    private bool m_Ended;

    // What this peer shows.
    private float m_VisualElapsed;
    private float m_VisualDistance;
    private float m_PendingCatchUp;

    // What the server has decided so far.
    private float m_SimElapsed;
    private float m_SimDistance;
    private bool m_Resolved;
    private ArrowHit m_ResolvedHit;

    public float Speed => speed;
    /// <summary>What an arrow of this kind stops on, for working out ahead of a shot where it will touch.</summary>
    public LayerMask HitMask => hitMask;
    public QueryTriggerInteraction TriggerInteraction => triggerInteraction;
    public ArrowMods Mods => m_Mods;

    private bool IsGiant => (m_Mods & ArrowMods.Giant) != 0;
    private bool IsPiercing => (m_Flags & ShotFlags.Pierce) != 0;
    private bool PassesPeople => IsGiant || IsPiercing;
    private bool SealHolds => m_Sealed && !m_SealBroken && m_SealPart != null;
    private Vector3 SealPoint => m_SealPart.TransformPoint(m_SealLocal);

    /// <summary>
    /// On the server: a sealed arrow was let go at this player, from this point, and gets there in about this many seconds.
    /// </summary>
    public static event System.Action<PlayerHealth, Vector3, float> SealedLaunch;

    /// <summary>On any peer that flies the arrow: the player it was sealed to got further away than it can bend (a dash).</summary>
    public static event System.Action<PlayerHealth> SealSlipped;

    /// <summary>
    /// A dash makes a sealed arrow let go only if it starts at least this long (seconds) before the arrow gets there:
    /// about the time a dash takes to carry someone out of an arrow's reach.
    /// </summary>
    public const float DodgeLead = 0.12f;

    // The sealed arrows flying on this peer, for a dash to find.
    private static readonly List<ArrowProjectile> s_SealedFlying = new List<ArrowProjectile>();

    /// <summary>
    /// The sealed arrows on this peer still on their way to this player, and the seconds until the soonest gets there.
    /// </summary>
    public static int Incoming(PlayerHealth who, double now, out float soonest)
    {
        soonest = float.MaxValue;
        int count = 0;
        if (who == null) return 0;
        foreach (var arrow in s_SealedFlying)
        {
            if (arrow == null || arrow.m_Resolved || arrow.m_State != State.Flying || !arrow.SealHolds || arrow.m_SealHealth != who) continue;
            float left = (float)(arrow.m_SealArrives - now);
            if (left < -0.2f) continue;
            count++;
            soonest = Mathf.Min(soonest, left);
        }
        return count;
    }
    private double m_SealArrives; // ArrowClock time it reaches the part it is sealed to

    // Play mode starts without a domain reload in this project: listeners from the last session must go.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetEvents()
    {
        SealedLaunch = null;
        SealSlipped = null;
        s_SealedFlying.Clear();
    }

    /// <summary>
    /// This player dashed at this ArrowClock time. Each sealed arrow on this peer still flying at them, that was not
    /// already upon them, lets go and passes them by. The server judges its own arrows this way when it hears of the
    /// dash, however late, so a dash counts the same with or without lag; the dasher's own peer does it at once.
    /// </summary>
    public static void Dodge(PlayerHealth who, double dashedAt)
    {
        if (who == null) return;
        for (int i = s_SealedFlying.Count - 1; i >= 0; i--)
        {
            var arrow = s_SealedFlying[i];
            if (arrow == null)
            {
                s_SealedFlying.RemoveAt(i);
                continue;
            }
            if (arrow.m_Resolved || arrow.m_State != State.Flying || !arrow.SealHolds || arrow.m_SealHealth != who) continue;
            if (dashedAt > arrow.m_SealArrives - DodgeLead) continue; // too late: it was upon them
            arrow.BreakSeal();
            arrow.m_DodgedRoot = who.transform;
            SealSlipped?.Invoke(who);
        }
    }

    public static ArrowProjectile Get(GameObject prefab)
    {
        if (prefab == null) return null;

        if (s_Root == null) s_Root = new GameObject("ArrowPool").transform;

        ArrowProjectile arrow = null;
        if (s_Pool.TryGetValue(prefab, out var stack))
        {
            while (stack.Count > 0 && arrow == null) arrow = stack.Pop();
        }

        if (arrow == null)
        {
            var instance = Instantiate(prefab, s_Root);
            if (!instance.TryGetComponent(out arrow))
            {
                Debug.LogError($"{prefab.name} has no {nameof(ArrowProjectile)} component.", prefab);
                Destroy(instance);
                return null;
            }
            arrow.m_Prefab = prefab;
            arrow.m_BaseScale = arrow.transform.localScale;
            arrow.MeasureMesh();
        }

        arrow.gameObject.SetActive(true);
        return arrow;
    }

    /// <param name="velocity">This arrow's own launch velocity (a volley spreads the shot's).</param>
    /// <param name="sub">Which arrow of the shot this is; 0 is the one aimed.</param>
    /// <param name="lag">Seconds since the shot was released, on the shared clock.</param>
    public void Launch(ArrowLauncher launcher, in ArrowShot shot, Vector3 velocity, byte sub, float horizon, float speedScale, bool authoritative, float lag)
    {
        m_Launcher = launcher;
        m_IgnoreRoot = launcher != null ? launcher.transform : null;
        m_DodgedRoot = null;
        m_Shooter = launcher != null ? PartyPlayer.IdOf(launcher) : 0;
        m_ShotId = shot.Id;
        m_Sub = sub;
        m_Mods = shot.Mods;
        m_Flags = shot.Flags & (ShotFlags.Perfect | ShotFlags.Pierce);
        m_Arc = (shot.Flags & ShotFlags.Arc) != 0;
        m_DamageScale = Mathf.Lerp(drawDamage.x, drawDamage.y, shot.DrawAmount) * ((m_Flags & ShotFlags.Perfect) != 0 ? perfectDamage : 1f);
        m_Origin = shot.Origin;
        m_StruckPlayer = false;
        m_StruckTarget = false;
        m_Authoritative = authoritative;
        m_Rewind = null;
        m_FlightSpeed = Mathf.Max(0.01f, speed * speedScale);
        m_Path.Build(shot.Origin, velocity, shot.GravityMul, horizon);
        SetUpSeal(shot, sub);

        m_BouncesLeft = (m_Mods & ArrowMods.Bounce) != 0 ? maxBounces : 0;
        m_Touched.Clear();
        m_BounceMarks.Clear();
        m_BounceMarksShown = 0;
        m_Ended = false;

        m_Resolved = false;
        m_VisualElapsed = 0f;
        m_VisualDistance = 0f;
        m_PendingCatchUp = Mathf.Max(0f, lag);
        m_SimElapsed = Mathf.Max(0f, lag);
        m_SimDistance = 0f;
        m_StateTimer = 0f;

        ApplyLook();
        MoveTo(0f);
        if (trail != null)
        {
            trail.Clear();
            trail.emitting = true;
        }
        m_State = State.Flying;
        if (SealHolds)
        {
            m_SealArrives = shot.FireTime + m_SealDistance / m_FlightSpeed;
            if (!s_SealedFlying.Contains(this)) s_SealedFlying.Add(this);
            if (m_Authoritative) SealedLaunch?.Invoke(m_SealHealth, shot.Origin, Mathf.Max(0f, m_SealDistance / m_FlightSpeed - m_SimElapsed));
        }
    }

    // Only the aimed arrow of a shot carries its seal.
    private void SetUpSeal(in ArrowShot shot, byte sub)
    {
        m_Sealed = false;
        m_SealBroken = false;
        m_SealTarget = null;
        m_SealHealth = null;
        m_SealCollider = null;
        m_SealPart = null;
        m_SealOffset = Vector3.zero;
        m_BendCutoff = float.MaxValue;
        if (sub != 0 || !shot.Sealed || !shot.SealTarget.TryGet(out NetworkObject target)) return;
        if (!target.TryGetComponent(out PlayerHealth health)) return;
        Collider part = PartCollider(target, shot.SealPart);
        if (part == null) return;

        m_Sealed = true;
        m_SealTarget = target;
        m_SealHealth = health;
        m_SealCollider = part;
        m_SealPart = part.transform;
        m_SealLocal = shot.SealLocal;
        m_SealDirect = shot.SealDirect;
        m_SealDistance = Mathf.Clamp(shot.SealDistance, 0.1f, m_Path.TotalLength);
        m_SealStart = m_Path.PositionAt(m_SealDistance);
        m_SealBudget = (shot.Flags & ShotFlags.Arc) != 0 ? arcSealBend + arcSealPerSecond * m_SealDistance / m_FlightSpeed : sealBend;
        m_SealOffset = SealPoint - m_SealStart;
    }

    /// <summary>On the server: judge this arrow against the others where its shooter saw them (lag compensation).</summary>
    public void CompensateFor(LagCompensation.Shot shot) => m_Rewind = shot;

    /// <summary>The server's verdict, received on a peer that is not the server.</summary>
    public void ApplyServerHit(in ArrowHit hit)
    {
        m_Resolved = true;
        m_ResolvedHit = hit;
        if (hit.Mods != m_Mods)
        {
            m_Mods = hit.Mods;
            ApplyLook();
        }

        switch (m_State)
        {
            case State.Flying:
                if (m_VisualDistance >= hit.Distance) FinishResolved();
                break;

            case State.Stopped:
                if (hit.Distance > m_VisualDistance + k_ResumeTolerance)
                {
                    // The server's arrow went further than this peer guessed: carry on, no longer after anyone.
                    BreakSeal();
                    transform.SetParent(s_Root, true);
                    m_PendingCatchUp += Mathf.Min(m_StateTimer, k_MaxResumeCatchUp);
                    if (trail != null) trail.emitting = true;
                    if (m_Glow != null) m_Glow.SetActive(NeedsGlow());
                    m_State = State.Flying;
                }
                else
                {
                    FinishResolved();
                }
                break;

            case State.Missed:
                if (!hit.Missed)
                {
                    if (hit.Vanish) { PlayImpact(hit); Recycle(); }
                    else Stick(hit);
                }
                break;
        }
    }

    private void Update()
    {
        switch (m_State)
        {
            case State.Flying:
                Fly(Time.deltaTime);
                break;
            case State.Stopped:
            case State.Stuck:
                m_StateTimer += Time.deltaTime;
                if (m_StateTimer >= stickDuration) Recycle();
                break;
            case State.Missed:
                m_StateTimer += Time.deltaTime;
                if (m_StateTimer >= missLifetime) Recycle();
                break;
        }
    }

    private void Fly(float deltaTime)
    {
        if (m_Authoritative && !m_Resolved) SimulateAuthority(deltaTime);

        float extra = Mathf.Min(m_PendingCatchUp, deltaTime * catchUpRate);
        m_PendingCatchUp -= extra;
        m_VisualElapsed += deltaTime + extra;
        float target = Mathf.Min(m_VisualElapsed * m_FlightSpeed, m_Path.TotalLength);

        if (m_Resolved)
        {
            // Bounces and flames on the way still shape this peer's path.
            if (!m_Authoritative && m_VisualDistance < m_ResolvedHit.Distance)
            {
                Sweep(SweepMode.Follow, m_VisualDistance, Mathf.Min(target, m_ResolvedHit.Distance), out _, out _, out _);
                target = Mathf.Min(m_VisualElapsed * m_FlightSpeed, m_Path.TotalLength);
            }
            ShowBounces(target);
            if (target >= m_ResolvedHit.Distance)
            {
                FinishResolved();
                return;
            }
        }
        else if (!m_Authoritative)
        {
            // Guess the impact locally so the arrow never flies through what it visibly hit. A sealed arrow that still
            // holds meets its part where the seal says.
            CheckSeal();
            bool sealEnd = SealHolds && target >= m_SealDistance;
            bool stopped = Sweep(SweepMode.Predict, m_VisualDistance, sealEnd ? Mathf.Max(m_VisualDistance, m_SealDistance) : target,
                out RaycastHit hit, out float distance, out Vector3 direction);
            if (!stopped && sealEnd && SealHolds)
            {
                if (!PassesPeople)
                {
                    PredictSealStop();
                    return;
                }
                ReachSealed(SweepMode.Predict, direction); // a piercing or giant arrow goes through, and on
            }
            target = Mathf.Min(m_VisualElapsed * m_FlightSpeed, m_Path.TotalLength);
            ShowBounces(stopped ? distance : target);
            if (stopped)
            {
                PredictStop(hit, distance, direction);
                return;
            }
            if (target >= m_Path.TotalLength)
            {
                MoveTo(target);
                EnterMissed();
                return;
            }
        }
        else
        {
            ShowBounces(target);
        }

        MoveTo(target);
    }

    private void SimulateAuthority(float deltaTime)
    {
        m_SimElapsed += deltaTime;
        float target = Mathf.Min(m_SimElapsed * m_FlightSpeed, m_Path.TotalLength);

        // The players near this stretch of the flight stand, for the sweep, where the shooter saw them; so does the one
        // a sealed arrow is bound to, wherever it is, for the arrow bends after that player as the shooter saw it.
        bool rewound = m_Rewind != null && LagCompensation.Rewind(m_Rewind, ArrowClock.Now(NetworkManager.Singleton),
            Point((m_SimDistance + target) * 0.5f), (target - m_SimDistance) * 0.5f + k_RewindReach,
            SealHolds ? m_SealTarget.transform : null);
        bool struck = false;
        Collider struckCollider = null;
        Vector3 normal = Vector3.up;
        Vector3 direction = Vector3.forward;
        var verdict = new ArrowHit();
        Collider part = null;
        bool direct = true;
        try
        {
            CheckSeal();
            // A sealed arrow that still holds meets its part where the seal says, however that part has moved.
            bool sealEnd = SealHolds && target >= m_SealDistance;
            if (sealEnd) target = Mathf.Max(m_SimDistance, m_SealDistance);

            if (Sweep(SweepMode.Authority, m_SimDistance, target, out RaycastHit hit, out float distance, out direction))
            {
                struck = true;
                struckCollider = hit.collider;
                normal = hit.normal;
                verdict = new ArrowHit { Distance = distance, Point = hit.point, Forward = direction };
                part = hit.collider;

                var targetObject = hit.collider.GetComponentInParent<NetworkObject>();
                if (targetObject != null && targetObject.IsSpawned)
                {
                    if (SealHolds && targetObject == m_SealTarget)
                    {
                        // The one it was sealed to: struck on the part the bow was let go on.
                        part = m_SealCollider;
                        direct = m_SealDirect;
                        verdict.Point = SealPoint;
                    }
                    else
                    {
                        part = FindBodyPart(targetObject, hit, direction, out Vector3 point, out float depth, out direct);
                        verdict.Point = point;
                        verdict.Distance = distance + depth;
                    }
                    SetTarget(ref verdict, targetObject, part, direction);
                }
            }
            else if (sealEnd && SealHolds)
            {
                // Nothing in the way: it reaches the part it was sealed to.
                BentEvaluate(m_SealDistance, out _, out direction);
                if (PassesPeople)
                {
                    ReachSealed(SweepMode.Authority, direction); // a piercing or giant arrow goes through, and on
                }
                else
                {
                    struck = true;
                    struckCollider = m_SealCollider;
                    part = m_SealCollider;
                    direct = m_SealDirect;
                    normal = -direction;
                    verdict = new ArrowHit { Distance = m_SealDistance, Point = SealPoint, Forward = direction };
                    SetTarget(ref verdict, m_SealTarget, part, direction);
                }
            }
        }
        finally
        {
            if (rewound) LagCompensation.Restore();
        }

        if (struck)
        {
            PlayerHealth victim = struckCollider.GetComponentInParent<PlayerHealth>();
            if (victim != null)
            {
                bool headshot = victim.IsHeadshot(part.transform, direct);
                float amount = HitDamage(damage * victim.DamageMultiplier(part.transform, direct), verdict.Point, out ShotFlags flags);
                if (!victim.IsDead) m_StruckPlayer = true;
                victim.ServerApplyDamage(new DamageInfo
                {
                    Amount = amount,
                    Point = verdict.Point,
                    Push = direction * 4f,
                    Attacker = m_Shooter,
                    HasAttacker = true,
                    Cause = headshot ? DamageCause.Headshot : DamageCause.Arrow,
                    Flags = flags,
                });
            }
            else
            {
                var damagable = struckCollider.GetComponentInParent<IDamagable>();
                if (damagable != null) damagable.Damage(damage, verdict.Point);

                var reacting = struckCollider.GetComponentInParent<IArrowTarget>();
                if (reacting != null)
                {
                    m_StruckTarget = true;
                    var response = reacting.ServerOnArrowHit(new ArrowTargetHit { Collider = struckCollider, Shooter = m_Shooter, Point = verdict.Point, Direction = direction, Mods = m_Mods });
                    if (response == ArrowTargetResponse.Vanish) verdict.Vanish = true;
                }
            }

            verdict.Mods = m_Mods;
            PartyCombat.ServerArrowImpact(m_Mods, m_Sub, verdict.Point, normal, direction, m_Shooter, victim, true, m_Touched);
            if (m_Arc && m_Sub == 0) PartyCombat.ServerArcSplash(verdict.Point, normal, direction, m_Shooter, victim, m_Touched);
            if (m_Sub == 0 && (m_Mods & ArrowMods.Teleport) != 0 && m_Launcher != null)
                m_Launcher.ServerTeleportShooter(verdict.Point, normal, victim);
            Resolve(verdict);
            return;
        }

        m_SimDistance = target;
        if (target >= m_Path.TotalLength)
        {
            BentEvaluate(target, out Vector3 end, out Vector3 forward);
            Resolve(new ArrowHit { Distance = target, Point = end, Forward = forward, Missed = true, Mods = m_Mods });
        }
    }

    private static void SetTarget(ref ArrowHit verdict, NetworkObject target, Collider part, Vector3 direction)
    {
        verdict.HasTarget = true;
        verdict.Target = target;
        verdict.Part = PartIndex(target, part);
        // In the part's own space, so the arrow stays in the limb it hit wherever that limb is now.
        Transform space = verdict.Part == ArrowHit.WholeTarget ? target.transform : part.transform;
        verdict.LocalPoint = space.InverseTransformPoint(verdict.Point);
        verdict.LocalForward = space.InverseTransformDirection(direction);
    }

    // The seal breaks when the part it is bound to has got further away than the arrow can bend, or is gone.
    private void CheckSeal()
    {
        if (!m_Sealed || m_SealBroken) return;
        if (m_SealPart == null || m_SealTarget == null || !m_SealTarget.IsSpawned)
        {
            BreakSeal();
            return;
        }
        m_SealOffset = SealPoint - m_SealStart;
        if (m_SealOffset.sqrMagnitude > m_SealBudget * m_SealBudget)
        {
            BreakSeal();
            SealSlipped?.Invoke(m_SealHealth);
        }
    }

    // From here on the arrow keeps the bend it has and flies on as an ordinary arrow.
    private void BreakSeal()
    {
        if (!m_Sealed || m_SealBroken) return;
        if (m_SealPart != null) m_SealOffset = SealPoint - m_SealStart;
        m_SealBroken = true;
    }

    // How far the arrow is bent by the end of its flight: after its part while the seal holds, as it was once broken.
    private Vector3 SealOffset() => SealHolds ? SealPoint - m_SealStart : m_SealOffset;

    // Where the arrow is after flying this far: on its path, bent after the part it is sealed to. The bend grows along
    // the flight, so the arrow leaves the bow along the line that was shown and ends in the part.
    private Vector3 Point(float distance)
    {
        Vector3 point = m_Path.PositionAt(distance);
        if (!m_Sealed || distance >= m_BendCutoff) return point;
        return point + SealOffset() * Mathf.Clamp01(distance / m_SealDistance);
    }

    private void BentEvaluate(float distance, out Vector3 position, out Vector3 forward)
    {
        if (!m_Sealed || distance >= m_BendCutoff)
        {
            m_Path.Evaluate(distance, out position, out forward);
            return;
        }
        position = Point(distance);
        Vector3 ahead = Point(Mathf.Min(distance + k_BendProbe, m_Path.TotalLength)) - position;
        if (ahead.sqrMagnitude < 1e-8f) ahead = position - Point(Mathf.Max(0f, distance - k_BendProbe));
        forward = ahead.sqrMagnitude > 1e-8f ? ahead.normalized : m_Path.VelocityAt(distance).normalized;
    }

    // A piercing or giant arrow at the part it was sealed to: it goes through that player (once) and on.
    private void ReachSealed(SweepMode mode, Vector3 direction)
    {
        if (!SealHolds) return;
        int victimId = m_SealHealth.GetInstanceID();
        if (!m_Touched.Contains(victimId))
        {
            m_Touched.Add(victimId);
            if (mode == SweepMode.Authority) TouchPlayer(m_SealHealth, m_SealCollider, SealPoint, m_SealDirect, direction);
            else PartyFx.Sparks(SealPoint, new Color(0.85f, 0.1f, 0.1f), 16);
        }
        BreakSeal();
    }

    /// <summary>
    /// The seal of a shot about to be let go (see <see cref="ArrowShot"/>): the first thing its path meets, if that is
    /// a live player, and the part and spot it meets. False if the path meets anything else first, or nothing.
    /// It looks the way a flying arrow does: through balloons, ropes and flames, never at its own archer.
    /// </summary>
    public static bool FindSeal(Transform shooter, Vector3 origin, Vector3 velocity, float gravityMul, float horizon, int mask,
        QueryTriggerInteraction triggers, out NetworkObject target, out ushort part, out Vector3 local, out float distance, out bool direct)
    {
        target = null;
        part = ArrowHit.WholeTarget;
        local = default;
        distance = 0f;
        direct = false;
        s_ScratchPath.Build(origin, velocity, gravityMul, horizon);
        float total = s_ScratchPath.TotalLength;
        Vector3 from = origin;
        for (float start = 0f; start < total; start += k_SweepStep)
        {
            Vector3 to = s_ScratchPath.PositionAt(Mathf.Min(start + k_SweepStep, total));
            Vector3 step = to - from;
            float length = step.magnitude;
            if (length > 1e-6f)
            {
                Vector3 direction = step / length;
                int count = Physics.RaycastNonAlloc(from, direction, s_SealHits, length, mask, triggers);
                SortByDistance(s_SealHits, count);
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = s_SealHits[i];
                    if (shooter != null && hit.transform.IsChildOf(shooter)) continue;
                    if (hit.collider.TryGetComponent(out ArrowPassThrough _)) continue;
                    var player = hit.collider.GetComponentInParent<PlayerHealth>();
                    if (player == null || player.IsDead) return false; // the world, a prop or a body stops it first
                    var body = player.GetComponent<NetworkObject>();
                    if (body == null || !body.IsSpawned) return false;
                    Collider struck = FindBodyPart(body, hit, direction, out Vector3 point, out float depth, out direct);
                    part = PartIndex(body, struck);
                    if (part == ArrowHit.WholeTarget) return false;
                    target = body;
                    local = struck.transform.InverseTransformPoint(point);
                    distance = start + hit.distance + depth;
                    return true;
                }
            }
            from = to;
        }
        return false;
    }

    // A sealed spot must lie on the part it names; a direct seal needs the path to pass this close to that part.
    private const float k_SealOnPart = 0.12f;
    private const float k_SealDirectSlack = 0.3f;

    /// <summary>
    /// The server's check of a seal a shooter sent: the spot it names lies on the part it names, and the shot's path
    /// runs through that spot within 'tolerance' metres, with the players where they stand now (the caller puts them
    /// where the shooter saw them). Whether the seal is direct (a headshot can count) is the server's call: only when
    /// the path passes the part itself, never on the shooter's word alone.
    /// </summary>
    public static bool SealPlausible(ref ArrowShot shot, float horizon, float tolerance)
    {
        if (!shot.SealTarget.TryGet(out NetworkObject target)) return false;
        Collider part = PartCollider(target, shot.SealPart);
        if (part == null) return false;
        s_ScratchPath.Build(shot.Origin, shot.Velocity, shot.GravityMul, horizon);
        if (shot.SealDistance < 0f || shot.SealDistance > s_ScratchPath.TotalLength + 0.5f) return false;
        Vector3 onPath = s_ScratchPath.PositionAt(shot.SealDistance);
        Vector3 spot = part.transform.TransformPoint(shot.SealLocal);
        if ((spot - onPath).sqrMagnitude > tolerance * tolerance) return false;

        bool simple = part is CapsuleCollider || part is SphereCollider || part is BoxCollider;
        if (simple && (part.ClosestPoint(spot) - spot).sqrMagnitude > k_SealOnPart * k_SealOnPart) return false; // a spot off the part
        shot.SealDirect &= simple && (part.ClosestPoint(onPath) - onPath).sqrMagnitude <= k_SealDirectSlack * k_SealDirectSlack;
        return true;
    }

    private static void SortByDistance(RaycastHit[] hits, int count)
    {
        for (int i = 1; i < count; i++)
        {
            RaycastHit key = hits[i];
            int j = i - 1;
            while (j >= 0 && hits[j].distance > key.distance)
            {
                hits[j + 1] = hits[j];
                j--;
            }
            hits[j + 1] = key;
        }
    }

    private void Resolve(in ArrowHit verdict)
    {
        m_Resolved = true;
        m_ResolvedHit = verdict;
        ShotOutcome outcome = m_StruckPlayer ? ShotOutcome.Hit : m_StruckTarget ? ShotOutcome.Neutral : ShotOutcome.Missed;
        if (m_Launcher != null) m_Launcher.ServerReportHit(m_ShotId, m_Sub, verdict, outcome);
    }

    // What a hit on a person does: the arrow's damage for the part struck, scaled by the draw and a perfect release,
    // and more from far away. 'flags' tells the shooter's screen what made it special.
    private float HitDamage(float amount, Vector3 point, out ShotFlags flags)
    {
        flags = m_Flags;
        amount *= m_DamageScale;
        if (m_Arc) amount = Mathf.Max(amount, PartyCombat.ArcSplashDamage); // a lob that lands on someone hits no softer than one at their feet
        if (longShotDistance > 0f && Vector3.Distance(m_Origin, point) >= longShotDistance)
        {
            amount *= longShotDamage;
            flags |= ShotFlags.Long;
        }
        return amount;
    }

    private void FinishResolved()
    {
        if (m_ResolvedHit.Missed)
        {
            MoveTo(m_ResolvedHit.Distance);
            EnterMissed();
        }
        else if (m_ResolvedHit.Vanish)
        {
            PlayImpact(m_ResolvedHit);
            Recycle();
        }
        else
        {
            Stick(m_ResolvedHit);
        }
    }

    private void Stick(in ArrowHit hit)
    {
        Vector3 point = hit.Point;
        Vector3 forward = hit.Forward;
        Transform parent = null;

        if (hit.HasTarget && hit.Target.TryGet(out NetworkObject target))
        {
            parent = PartTransform(target, hit.Part);
            point = parent.TransformPoint(hit.LocalPoint);
            forward = parent.TransformDirection(hit.LocalForward);
        }

        if (forward.sqrMagnitude < 1e-8f) forward = transform.forward;
        transform.SetParent(s_Root, true);
        Place(point - forward.normalized * surfaceBackOffset, forward, hit.Distance);
        if (parent != null) transform.SetParent(parent, true);
        m_VisualDistance = hit.Distance;

        if (trail != null) trail.emitting = false;
        if (m_Glow != null) m_Glow.SetActive(false);
        m_StateTimer = 0f;
        m_State = State.Stuck;
        PlayImpact(hit);
    }

    // Everything a peer shows where an arrow lands. The server already applied what it does.
    private void PlayImpact(in ArrowHit hit)
    {
        if (m_Ended) return;
        m_Ended = true;

        ArrowMods mods = hit.Mods;
        bool mini = (mods & ArrowMods.Volley) != 0 && m_Sub > 0;
        if ((mods & ArrowMods.Explosive) != 0) PartyFx.Explosion(hit.Point, PartyCombat.ExplosionRadius * (mini ? PartyCombat.MiniScale : 1f));
        bool loud = m_Sub == 0 || m_Sub % 12 == 0;
        float reach = mini ? PartyCombat.MiniScale : 1f;
        if ((mods & ArrowMods.Fire) != 0)
        {
            PartyFx.FireZone(hit.Point, PartyCombat.FireZoneRadius * (mini ? 0.7f : 1f), PartyCombat.FireZoneSeconds);
            if (loud) PartyFx.Ring(hit.Point, new Color(1f, 0.5f, 0.1f), PartyCombat.FireBurstRadius * reach);
        }
        if ((mods & ArrowMods.Ice) != 0)
        {
            PartyFx.IceBurst(hit.Point, PartyCombat.IceRadius * reach);
            if (loud) PartyFx.Ring(hit.Point, new Color(0.6f, 0.9f, 1f), PartyCombat.IceRadius * reach);
        }
        if ((mods & ArrowMods.Giant) != 0 && loud) PartyFx.Slam(hit.Point, PartyCombat.SlamRadius * reach);
        if (m_Arc && m_Sub == 0) PartyFx.Ring(hit.Point, new Color(1f, 0.85f, 0.3f), PartyCombat.ArcSplashRadius);

        if (hit.HasTarget && hit.Target.TryGet(out NetworkObject target) && target.GetComponent<PlayerHealth>() != null)
        {
            PartyFx.Sparks(hit.Point, new Color(0.85f, 0.1f, 0.1f), 12);
            if (loud) PartyAudio.Play(PartyAudio.Sound.Hit, hit.Point, 0.5f);
        }
        else if (loud && (mods & (ArrowMods.Explosive | ArrowMods.Fire | ArrowMods.Ice | ArrowMods.Giant)) == 0)
        {
            PartyAudio.Play(PartyAudio.Sound.Hit, hit.Point, 0.25f, 0.6f);
        }
    }

    private void PredictStop(RaycastHit hit, float distance, Vector3 direction)
    {
        Vector3 point = hit.point;
        Transform parent = null;

        // Ride along with whatever was hit until the server confirms; the one it is sealed to, on the sealed part.
        var targetObject = hit.collider.GetComponentInParent<NetworkObject>();
        if (targetObject != null && SealHolds && targetObject == m_SealTarget)
        {
            parent = m_SealPart;
            point = SealPoint;
        }
        else if (targetObject != null)
        {
            parent = FindBodyPart(targetObject, hit, direction, out point, out float depth, out _).transform;
            distance += depth;
        }

        Place(point - direction * surfaceBackOffset, direction, distance);
        m_VisualDistance = distance;
        if (parent != null) transform.SetParent(parent, true);

        if (trail != null) trail.emitting = false;
        if (m_Glow != null) m_Glow.SetActive(false);
        m_StateTimer = 0f;
        m_State = State.Stopped;
    }

    // Nothing stood in the way of a sealed arrow: it is in its part until the server confirms.
    private void PredictSealStop()
    {
        BentEvaluate(m_SealDistance, out _, out Vector3 direction);
        Place(SealPoint - direction * surfaceBackOffset, direction, m_SealDistance);
        m_VisualDistance = m_SealDistance;
        transform.SetParent(m_SealPart, true);

        if (trail != null) trail.emitting = false;
        if (m_Glow != null) m_Glow.SetActive(false);
        m_StateTimer = 0f;
        m_State = State.Stopped;
    }

    // A character's capsule is hit before its body. The arrow is carried on to the body part it
    // would strike next (direct), which is where it sticks and what decides the damage. If it only
    // clips the capsule and misses the body, it counts for the nearest part instead (not direct).
    // Sticking to a body part makes the arrow move with that limb, and fall with it in a ragdoll.
    public static Collider FindBodyPart(NetworkObject target, RaycastHit hit, Vector3 direction, out Vector3 point, out float depth, out bool direct)
    {
        point = hit.point;
        depth = 0f;
        direct = true;
        if (!(hit.collider is CharacterController)) return hit.collider;

        var ray = new Ray(hit.point, direction);
        Collider struck = null, nearest = null;
        float struckDistance = float.MaxValue, nearestSqr = float.MaxValue;

        target.GetComponentsInChildren(false, s_Parts);
        foreach (Collider part in s_Parts)
        {
            if (part == hit.collider || part.isTrigger || !part.enabled || part.attachedRigidbody == null) continue;

            if (part.Raycast(ray, out RaycastHit inside, k_BodyDepth) && inside.distance < struckDistance)
            {
                struckDistance = inside.distance;
                struck = part;
                point = inside.point;
            }

            float sqr = (part.ClosestPoint(hit.point) - hit.point).sqrMagnitude;
            if (sqr < nearestSqr)
            {
                nearestSqr = sqr;
                nearest = part;
            }
        }

        if (struck != null)
        {
            depth = struckDistance;
            return struck;
        }

        point = hit.point;
        direct = false;
        return nearest != null ? nearest : hit.collider;
    }

    private static ushort PartIndex(NetworkObject target, Collider part)
    {
        target.GetComponentsInChildren(true, s_Parts);
        int index = s_Parts.IndexOf(part);
        return index >= 0 && index < ArrowHit.WholeTarget ? (ushort)index : ArrowHit.WholeTarget;
    }

    private static Collider PartCollider(NetworkObject target, ushort part)
    {
        if (target == null || part == ArrowHit.WholeTarget) return null;
        target.GetComponentsInChildren(true, s_Parts);
        return part < s_Parts.Count ? s_Parts[part] : null;
    }

    private static Transform PartTransform(NetworkObject target, ushort part)
    {
        if (part == ArrowHit.WholeTarget) return target.transform;
        target.GetComponentsInChildren(true, s_Parts);
        return part < s_Parts.Count ? s_Parts[part].transform : target.transform;
    }

    private void EnterMissed()
    {
        if (trail != null) trail.emitting = false;
        if (m_Glow != null) m_Glow.SetActive(false);
        m_StateTimer = 0f;
        m_State = State.Missed;
    }

    private void MoveTo(float distance)
    {
        BentEvaluate(distance, out Vector3 position, out Vector3 forward);
        Place(position, forward, distance);
        m_VisualDistance = distance;
    }

    // Puts the arrow where its path is after flying this far. A giant arrow grows with the
    // distance and keeps its tip where a normal arrow's tip would be, so it lands where it hits.
    // Only while it hangs from the pool root: under a body its scale is the body's business.
    private void Place(Vector3 point, Vector3 forward, float distance)
    {
        Quaternion rotation = Quaternion.LookRotation(forward);
        if (!IsGiant)
        {
            transform.SetPositionAndRotation(point, rotation);
            return;
        }

        Vector2 size = GiantSize(distance);
        transform.localScale = Scaled(size);
        float back = m_TipZ * m_BaseScale.z * (size.y - 1f);
        transform.SetPositionAndRotation(point - forward.normalized * back, rotation);
        if (trail != null && m_BaseTrailWidth > 0f) trail.widthMultiplier = m_BaseTrailWidth * TrailScale(size);
        if (m_Glow != null) m_Glow.transform.localScale = Vector3.one * Mathf.Max(1f, size.x * 0.25f);
    }

    // How far a giant arrow has grown after flying this far, from 0 (a normal arrow) to 1.
    private static float GiantProgress(float distance) => Mathf.Clamp01(distance / k_GiantGrowDistance);

    // A giant arrow's size after flying this far, in normal arrows: x thickness, y length. It comes
    // out of the bow growing, and never reaches back through the archer and the camera behind.
    private Vector2 GiantSize(float distance)
    {
        float progress = GiantProgress(distance);
        float length = Mathf.Lerp(1f, giantLength, progress);
        float normalLength = (m_TipZ - m_TailZ) * m_BaseScale.z;   // metres
        if (normalLength > 1e-3f)
        {
            float tip = m_TipZ * m_BaseScale.z;                     // metres ahead of the path point
            length = Mathf.Min(length, (distance + tip + giantReachBack) / normalLength);
        }
        return new Vector2(Mathf.Lerp(1f, giantScale, progress), Mathf.Max(1f, length));
    }

    private Vector3 Scaled(Vector2 size) => new Vector3(m_BaseScale.x * size.x, m_BaseScale.y * size.x, m_BaseScale.z * size.y);

    // As thick as the arrow, the bright trail would hide the arrow and the archer behind it.
    private static float TrailScale(Vector2 size) => Mathf.Max(1f, size.x * 0.3f);

    // The sweep is as wide as the arrow is at that point of its flight.
    private float SweepRadius(float distance)
    {
        if (!IsGiant) return sphereRadius;
        return Mathf.Max(sphereRadius, giantRadius * Mathf.Max(0.3f, GiantProgress(distance)));
    }

    private void MeasureMesh()
    {
        var filter = GetComponent<MeshFilter>();
        if (filter != null && filter.sharedMesh != null)
        {
            Bounds bounds = filter.sharedMesh.bounds;
            m_TipZ = bounds.max.z;
            m_TailZ = bounds.min.z;
        }
        else
        {
            m_TipZ = 0f;
            m_TailZ = -1f;
        }
    }

    // Walks the path from one distance to another. Returns true at the first thing that stops the
    // arrow. Bounces bend the path on the way, and what the arrow passes through is touched.
    private bool Sweep(SweepMode mode, float from, float to, out RaycastHit hit, out float distance, out Vector3 direction)
    {
        float start = from;
        Vector3 startPoint = Point(start);
        int guard = 0;

        while (start < to - 1e-5f && guard++ < 256)
        {
            float end = Mathf.Min(start + k_SweepStep, to);
            Vector3 endPoint = Point(end);
            Vector3 segment = endPoint - startPoint;
            float length = segment.magnitude;

            if (length > 1e-6f)
            {
                Vector3 segmentDirection = segment / length;
                if (Cast(mode, startPoint, segmentDirection, length, SweepRadius(start), out hit))
                {
                    float at = start + hit.distance;
                    if (TryBounce(hit, at))
                    {
                        start = at;
                        startPoint = Point(start);
                        to = Mathf.Min(Mathf.Max(to, start), m_Path.TotalLength);
                        continue;
                    }

                    if (mode != SweepMode.Follow)
                    {
                        distance = at;
                        direction = segmentDirection;
                        return true;
                    }
                }
            }

            start = end;
            startPoint = endPoint;
        }

        hit = default;
        distance = to;
        direction = Vector3.forward;
        return false;
    }

    private bool TryBounce(RaycastHit hit, float at)
    {
        if (m_BouncesLeft <= 0 || hit.normal.sqrMagnitude < 0.5f) return false;
        if (hit.collider.GetComponentInParent<NetworkObject>() != null) return false; // only the world itself

        Vector3 velocity = Vector3.Reflect(m_Path.VelocityAt(at), hit.normal) * bounceKeep;
        if (velocity.magnitude < minBounceSpeed) return false;

        m_BouncesLeft--;
        if (m_Sealed)
        {
            // Off a wall it is nobody's any more; the new path starts where it struck, bend and all.
            BreakSeal();
            m_BendCutoff = Mathf.Min(m_BendCutoff, at);
        }
        m_Path.Bounce(at, hit.point + hit.normal * 0.06f, velocity, bounceHorizon);
        m_BounceMarks.Add((at, hit.point));
        return true;
    }

    private void ShowBounces(float upTo)
    {
        while (m_BounceMarksShown < m_BounceMarks.Count && m_BounceMarks[m_BounceMarksShown].distance <= upTo)
        {
            Vector3 point = m_BounceMarks[m_BounceMarksShown++].point;
            PartyFx.Sparks(point, PowerUpCatalog.Get(PowerUpType.Bounce).Color, 10);
            if (m_Sub == 0 || m_Sub % 10 == 0) PartyAudio.Play(PartyAudio.Sound.Bounce, point, 0.5f);
        }
    }

    private bool Cast(SweepMode mode, Vector3 origin, Vector3 direction, float length, float radius, out RaycastHit nearest)
    {
        nearest = default;
        bool found = false;

        // A giant arrow's width reaches people and props, but the ground and the walls stop it
        // where its middle meets them: that is where the aim line shows it landing.
        bool wide = radius > sphereRadius;
        if (wide)
        {
            int thin = CastAll(origin, direction, length, sphereRadius);
            for (int i = 0; i < thin; i++)
                if (!IsTarget(s_Hits[i].collider)) Consider(s_Hits[i], sphereRadius, ref nearest, ref found);
        }

        int count = CastAll(origin, direction, length, radius);
        for (int i = 0; i < count; i++)
            if (!wide || IsTarget(s_Hits[i].collider)) Consider(s_Hits[i], radius, ref nearest, ref found);

        // What the arrow flies through on its way to that point.
        for (int i = 0; i < count; i++)
        {
            ref RaycastHit candidate = ref s_Hits[i];
            if (found && candidate.distance > nearest.distance) continue;
            if (m_IgnoreRoot != null && candidate.transform.IsChildOf(m_IgnoreRoot)) continue;
            if (m_DodgedRoot != null && candidate.transform.IsChildOf(m_DodgedRoot)) continue;
            if (!PassesThrough(candidate.collider)) continue;
            Touch(mode, candidate, direction);
        }
        return found;
    }

    private int CastAll(Vector3 origin, Vector3 direction, float length, float radius)
    {
        return radius > 0f
            ? Physics.SphereCastNonAlloc(origin, radius, direction, s_Hits, length, hitMask, triggerInteraction)
            : Physics.RaycastNonAlloc(origin, direction, s_Hits, length, hitMask, triggerInteraction);
    }

    private void Consider(in RaycastHit candidate, float radius, ref RaycastHit nearest, ref bool found)
    {
        if (m_IgnoreRoot != null && candidate.transform.IsChildOf(m_IgnoreRoot)) return; // never the shooter
        if (m_DodgedRoot != null && candidate.transform.IsChildOf(m_DodgedRoot)) return; // nor the one who dodged it
        if (radius > 0f && candidate.distance <= 0f) return; // already touching at the start of the sweep
        if (PassesThrough(candidate.collider)) return;
        if (found && candidate.distance >= nearest.distance) return;
        nearest = candidate;
        found = true;
    }

    // Something in the match an arrow acts on, as opposed to the ground or a wall.
    private static bool IsTarget(Collider collider)
    {
        return collider.GetComponentInParent<IArrowTarget>() != null || collider.GetComponentInParent<IDamagable>() != null;
    }

    private bool PassesThrough(Collider collider)
    {
        if (collider.TryGetComponent(out ArrowPassThrough _)) return true;
        return (IsGiant || IsPiercing) && collider.GetComponentInParent<PlayerHealth>() != null; // giant and piercing arrows go through people
    }

    private void Touch(SweepMode mode, RaycastHit hit, Vector3 direction)
    {
        if (hit.collider.TryGetComponent(out ArrowPassThrough pass))
        {
            int id = pass.GetInstanceID();
            if (m_Touched.Contains(id)) return;
            m_Touched.Add(id);

            if (pass.Zone != null && (m_Mods & pass.Zone.Adds) != pass.Zone.Adds)
            {
                m_Mods |= pass.Zone.Adds; // every peer flies through the same flames
                ApplyLook();
            }

            if (mode == SweepMode.Authority && pass.Target != null)
            {
                m_StruckTarget = true;
                pass.Target.ServerOnArrowHit(new ArrowTargetHit { Collider = hit.collider, Shooter = m_Shooter, Point = hit.point, Direction = direction, Mods = m_Mods });
            }
            return;
        }

        // A giant or piercing arrow passing through a player.
        var victim = hit.collider.GetComponentInParent<PlayerHealth>();
        if (victim == null) return;
        int victimId = victim.GetInstanceID();
        if (m_Touched.Contains(victimId)) return;
        m_Touched.Add(victimId);

        bool sealedOne = SealHolds && victim == m_SealHealth;
        Vector3 sealPoint = sealedOne ? SealPoint : default;
        if (sealedOne) BreakSeal(); // it has reached the one it was sealed to, and goes on as it is

        if (mode != SweepMode.Authority)
        {
            PartyFx.Sparks(sealedOne ? sealPoint : hit.point, new Color(0.85f, 0.1f, 0.1f), 16);
            return;
        }

        if (sealedOne) TouchPlayer(victim, m_SealCollider, sealPoint, m_SealDirect, direction);
        else
        {
            Collider part = FindBodyPart(victim.GetComponent<NetworkObject>(), hit, direction, out Vector3 point, out _, out bool direct);
            TouchPlayer(victim, part, point, direct, direction);
        }
    }

    // Server: a giant or piercing arrow hurts a player it passes through.
    private void TouchPlayer(PlayerHealth victim, Collider part, Vector3 point, bool direct, Vector3 direction)
    {
        if (victim.IsDead) return;

        bool headshot = victim.IsHeadshot(part.transform, direct);
        Vector3 flat = new Vector3(direction.x, 0f, direction.z).normalized;
        float amount = HitDamage(damage * (IsGiant ? giantDamage : 1f) * victim.DamageMultiplier(part.transform, direct), point, out ShotFlags flags);
        m_StruckPlayer = true;
        victim.ServerApplyDamage(new DamageInfo
        {
            Amount = amount,
            Point = point,
            Push = IsGiant ? flat * giantPush + Vector3.up * 4f : direction * 4f,
            Attacker = m_Shooter,
            HasAttacker = true,
            Cause = headshot ? DamageCause.Headshot : DamageCause.Arrow,
            Flags = flags,
        });
        PartyCombat.ServerArrowImpact(m_Mods & (ArrowMods.Fire | ArrowMods.Ice), m_Sub, point, -direction, direction, m_Shooter, victim, false);
    }

    // Size, trail colour and glow follow the power-ups the arrow carries.
    private void ApplyLook()
    {
        Vector2 size = IsGiant ? GiantSize(m_VisualDistance) : Vector2.one;
        if (transform.parent == s_Root) transform.localScale = Scaled(size);

        if (trail != null)
        {
            if (m_BaseTrailWidth < 0f)
            {
                m_BaseTrailWidth = trail.widthMultiplier;
                m_BaseTrailColors = trail.colorGradient;
            }
            trail.widthMultiplier = m_BaseTrailWidth * TrailScale(size);
            // A giant's trail streams from its feathers; from the middle it would hide inside the shaft.
            trail.transform.localPosition = IsGiant ? new Vector3(0f, 0f, m_TailZ) : Vector3.zero;
            trail.colorGradient = IsPiercing ? PartyFx.Fade(k_PierceColor)
                : m_Mods == ArrowMods.None || m_Mods == ArrowMods.Volley ? (m_Sealed ? PartyFx.Fade(k_SealColor) : m_BaseTrailColors)
                : PartyFx.Fade(PowerUpCatalog.TrailColor(m_Mods));
        }

        bool glow = NeedsGlow();
        if (glow && m_Glow == null)
        {
            m_Glow = PartyFx.CreateArrowGlow(transform, Color.white);
            m_GlowSystem = m_Glow.GetComponent<ParticleSystem>();
        }
        if (m_Glow != null)
        {
            m_Glow.transform.localPosition = IsGiant ? new Vector3(0f, 0f, m_TipZ) : Vector3.zero; // round the head
            m_Glow.transform.localScale = Vector3.one * Mathf.Max(1f, size.x * 0.25f);
            m_Glow.SetActive(glow && m_State != State.Stuck && m_State != State.Missed);
            if (glow)
            {
                var main = m_GlowSystem.main;
                Color color = IsPiercing ? k_PierceColor : PowerUpCatalog.TrailColor(m_Mods);
                main.startColor = new ParticleSystem.MinMaxGradient(color, Color.Lerp(color, Color.white, 0.5f));
            }
        }
    }

    private bool NeedsGlow() => IsPiercing || (m_Mods & (ArrowMods.Explosive | ArrowMods.Fire | ArrowMods.Ice | ArrowMods.Teleport | ArrowMods.Bounce)) != 0;

    private void Recycle()
    {
        Release();
        m_State = State.Idle;
        if (s_Root == null || m_Prefab == null)
        {
            Destroy(gameObject);
            return;
        }

        transform.SetParent(s_Root, false);
        transform.localScale = m_BaseScale; // being stuck to a scaled character changes it
        if (trail != null) trail.Clear();
        if (m_Glow != null) m_Glow.SetActive(false);
        gameObject.SetActive(false);

        if (!s_Pool.TryGetValue(m_Prefab, out var stack))
        {
            stack = new Stack<ArrowProjectile>();
            s_Pool[m_Prefab] = stack;
        }
        stack.Push(this);
    }

    private void Release()
    {
        if (m_Launcher != null) m_Launcher.Forget(m_ShotId, m_Sub, this);
        m_Launcher = null;
        m_IgnoreRoot = null;
        m_DodgedRoot = null;
        s_SealedFlying.Remove(this);
    }

    private void OnDestroy()
    {
        Release();
    }
}
