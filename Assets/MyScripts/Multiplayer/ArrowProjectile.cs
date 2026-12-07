using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A local arrow. It is not a network object: each peer flies its own copy from the same
/// <see cref="ArrowShot"/>, every frame, on the exact curve. The server's copy also decides
/// what was hit and tells the others through <see cref="ArrowLauncher"/>.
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

    [Header("Visual")]
    [SerializeField] private TrailRenderer trail;

    private enum State { Idle, Flying, Stopped, Stuck, Missed }

    private const float k_SweepStep = 0.5f;
    private const float k_ResumeTolerance = 0.25f;
    private const float k_MaxResumeCatchUp = 0.5f;
    private const float k_BodyDepth = 1.2f; // how far past a character's capsule the body is looked for

    private static readonly Dictionary<GameObject, Stack<ArrowProjectile>> s_Pool = new Dictionary<GameObject, Stack<ArrowProjectile>>();
    private static readonly RaycastHit[] s_Hits = new RaycastHit[16];
    private static readonly List<Collider> s_Parts = new List<Collider>();
    private static Transform s_Root;

    private readonly ArrowPath m_Path = new ArrowPath();
    private GameObject m_Prefab;
    private Vector3 m_BaseScale;
    private ArrowLauncher m_Launcher;
    private Transform m_IgnoreRoot;
    private ushort m_ShotId;
    private State m_State;
    private bool m_Authoritative;
    private float m_FlightSpeed;
    private float m_StateTimer;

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
        }

        arrow.gameObject.SetActive(true);
        return arrow;
    }

    /// <param name="lag">Seconds since the shot was released, on the shared clock.</param>
    public void Launch(ArrowLauncher launcher, in ArrowShot shot, float horizon, float speedScale, bool authoritative, float lag)
    {
        m_Launcher = launcher;
        m_IgnoreRoot = launcher != null ? launcher.transform : null;
        m_ShotId = shot.Id;
        m_Authoritative = authoritative;
        m_FlightSpeed = Mathf.Max(0.01f, speed * speedScale);
        m_Path.Build(shot.Origin, shot.Velocity, shot.GravityMul, horizon);

        m_Resolved = false;
        m_VisualElapsed = 0f;
        m_PendingCatchUp = Mathf.Max(0f, lag);
        m_SimElapsed = Mathf.Max(0f, lag);
        m_SimDistance = 0f;
        m_StateTimer = 0f;

        MoveTo(0f);
        if (trail != null)
        {
            trail.Clear();
            trail.emitting = true;
        }
        m_State = State.Flying;
    }

    /// <summary>The server's verdict, received on a peer that is not the server.</summary>
    public void ApplyServerHit(in ArrowHit hit)
    {
        m_Resolved = true;
        m_ResolvedHit = hit;

        switch (m_State)
        {
            case State.Flying:
                if (m_VisualDistance >= hit.Distance) FinishResolved();
                break;

            case State.Stopped:
                if (hit.Distance > m_VisualDistance + k_ResumeTolerance)
                {
                    // The server's arrow went further than this peer guessed: carry on.
                    transform.SetParent(s_Root, true);
                    m_PendingCatchUp += Mathf.Min(m_StateTimer, k_MaxResumeCatchUp);
                    if (trail != null) trail.emitting = true;
                    m_State = State.Flying;
                }
                else
                {
                    FinishResolved();
                }
                break;

            case State.Missed:
                if (!hit.Missed) Stick(hit);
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
            if (target >= m_ResolvedHit.Distance)
            {
                FinishResolved();
                return;
            }
        }
        else if (!m_Authoritative)
        {
            // Guess the impact locally so the arrow never flies through what it visibly hit.
            if (Sweep(m_VisualDistance, target, out RaycastHit hit, out float distance, out Vector3 direction))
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

        MoveTo(target);
    }

    private void SimulateAuthority(float deltaTime)
    {
        m_SimElapsed += deltaTime;
        float target = Mathf.Min(m_SimElapsed * m_FlightSpeed, m_Path.TotalLength);

        if (Sweep(m_SimDistance, target, out RaycastHit hit, out float distance, out Vector3 direction))
        {
            var verdict = new ArrowHit { Distance = distance, Point = hit.point, Forward = direction };
            Collider part = hit.collider;
            bool direct = true;

            var targetObject = hit.collider.GetComponentInParent<NetworkObject>();
            if (targetObject != null && targetObject.IsSpawned)
            {
                part = FindBodyPart(targetObject, hit, direction, out Vector3 point, out float depth, out direct);
                verdict.Point = point;
                verdict.Distance = distance + depth;
                verdict.HasTarget = true;
                verdict.Target = targetObject;
                verdict.Part = PartIndex(targetObject, part);
                Transform space = verdict.Part == ArrowHit.WholeTarget ? targetObject.transform : part.transform;
                verdict.LocalPoint = space.InverseTransformPoint(point);
                verdict.LocalForward = space.InverseTransformDirection(direction);
            }

            var damagable = hit.collider.GetComponentInParent<IDamagable>();
            if (damagable != null)
            {
                var zones = hit.collider.GetComponentInParent<IHitZones>();
                float amount = zones != null ? damage * zones.DamageMultiplier(part.transform, direct) : damage;
                damagable.Damage(amount, verdict.Point);
            }

            Resolve(verdict);
            return;
        }

        m_SimDistance = target;
        if (target >= m_Path.TotalLength)
        {
            m_Path.Evaluate(target, out Vector3 end, out Vector3 forward);
            Resolve(new ArrowHit { Distance = target, Point = end, Forward = forward, Missed = true });
        }
    }

    private void Resolve(in ArrowHit verdict)
    {
        m_Resolved = true;
        m_ResolvedHit = verdict;
        if (m_Launcher != null) m_Launcher.ServerReportHit(m_ShotId, verdict);
    }

    private void FinishResolved()
    {
        if (m_ResolvedHit.Missed)
        {
            MoveTo(m_ResolvedHit.Distance);
            EnterMissed();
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
        transform.SetParent(parent != null ? parent : s_Root, true);
        transform.SetPositionAndRotation(point - forward.normalized * surfaceBackOffset, Quaternion.LookRotation(forward));
        m_VisualDistance = hit.Distance;

        if (trail != null) trail.emitting = false;
        m_StateTimer = 0f;
        m_State = State.Stuck;
    }

    private void PredictStop(RaycastHit hit, float distance, Vector3 direction)
    {
        Vector3 point = hit.point;
        Transform parent = null;

        // Ride along with whatever was hit until the server confirms.
        var targetObject = hit.collider.GetComponentInParent<NetworkObject>();
        if (targetObject != null)
        {
            parent = FindBodyPart(targetObject, hit, direction, out point, out float depth, out _).transform;
            distance += depth;
        }

        transform.SetPositionAndRotation(point - direction * surfaceBackOffset, Quaternion.LookRotation(direction));
        m_VisualDistance = distance;
        if (parent != null) transform.SetParent(parent, true);

        if (trail != null) trail.emitting = false;
        m_StateTimer = 0f;
        m_State = State.Stopped;
    }

    // A character's capsule is hit before its body. The arrow is carried on to the body part it
    // would strike next (direct), which is where it sticks and what decides the damage. If it only
    // clips the capsule and misses the body, it counts for the nearest part instead (not direct).
    // Sticking to a body part makes the arrow move with that limb, and fall with it in a ragdoll.
    private static Collider FindBodyPart(NetworkObject target, RaycastHit hit, Vector3 direction, out Vector3 point, out float depth, out bool direct)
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

    private static Transform PartTransform(NetworkObject target, ushort part)
    {
        if (part == ArrowHit.WholeTarget) return target.transform;
        target.GetComponentsInChildren(true, s_Parts);
        return part < s_Parts.Count ? s_Parts[part].transform : target.transform;
    }

    private void EnterMissed()
    {
        if (trail != null) trail.emitting = false;
        m_StateTimer = 0f;
        m_State = State.Missed;
    }

    private void MoveTo(float distance)
    {
        m_Path.Evaluate(distance, out Vector3 position, out Vector3 forward);
        transform.SetPositionAndRotation(position, Quaternion.LookRotation(forward));
        m_VisualDistance = distance;
    }

    private bool Sweep(float from, float to, out RaycastHit hit, out float distance, out Vector3 direction)
    {
        float start = from;
        Vector3 startPoint = m_Path.PositionAt(start);

        while (start < to - 1e-5f)
        {
            float end = Mathf.Min(start + k_SweepStep, to);
            Vector3 endPoint = m_Path.PositionAt(end);
            Vector3 segment = endPoint - startPoint;
            float length = segment.magnitude;

            if (length > 1e-6f)
            {
                direction = segment / length;
                if (Cast(startPoint, direction, length, out hit))
                {
                    distance = start + hit.distance;
                    return true;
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

    private bool Cast(Vector3 origin, Vector3 direction, float length, out RaycastHit nearest)
    {
        int count = sphereRadius > 0f
            ? Physics.SphereCastNonAlloc(origin, sphereRadius, direction, s_Hits, length, hitMask, triggerInteraction)
            : Physics.RaycastNonAlloc(origin, direction, s_Hits, length, hitMask, triggerInteraction);

        nearest = default;
        bool found = false;
        for (int i = 0; i < count; i++)
        {
            Transform hitTransform = s_Hits[i].transform;
            if (m_IgnoreRoot != null && hitTransform.IsChildOf(m_IgnoreRoot)) continue; // never the shooter
            if (found && s_Hits[i].distance >= nearest.distance) continue;
            nearest = s_Hits[i];
            found = true;
        }
        return found;
    }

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
        if (m_Launcher != null) m_Launcher.Forget(m_ShotId, this);
        m_Launcher = null;
        m_IgnoreRoot = null;
    }

    private void OnDestroy()
    {
        Release();
    }
}
