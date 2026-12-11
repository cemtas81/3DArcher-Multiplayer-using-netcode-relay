
using StarterAssets;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>Lets a target say how much a hit on one of its body parts should hurt.</summary>
public interface IHitZones
{
    /// <param name="part">The transform of the collider that was struck.</param>
    /// <param name="direct">False when the shot only clipped the character's capsule and missed the body itself.</param>
    float DamageMultiplier(Transform part, bool direct);
}

public class PlayerHealth : NetworkBehaviour, IHealable, IDamagable, IHitZones
{
    public float health = 100;
    public float currentHealth;

    [Header("Hit zones (multiplies the weapon's damage)")]
    [SerializeField] private float headMultiplier = 5f;        // a 20-damage arrow kills outright
    [SerializeField] private float torsoMultiplier = 2f;       // chest: 3 arrows
    [SerializeField] private float hipsMultiplier = 1.5f;      // belly and pelvis: 4 arrows
    [SerializeField] private float upperLimbMultiplier = 1f;   // upper arm, thigh: 5 arrows
    [SerializeField] private float lowerLimbMultiplier = 0.75f; // forearm, hand, shin, foot: 7 arrows
    [SerializeField, Tooltip("Most a shot can do when it clips the capsule but misses the body.")]
    private float grazeMaxMultiplier = 1f;
    private Dictionary<Transform, float> _zoneByBone;
    private TopDownCharacter playerController;
    private Animator anim;
    private NetworkVariable<HealthUpdate> healthVariable = new NetworkVariable<HealthUpdate>(new HealthUpdate { Health = 100, dead = false },
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private Rigidbody rb;
    private List<ISeekable> seekableList = new List<ISeekable>();
    ThirdPersonController thirdPersonController;
    private Rigidbody[] _ragdollRigidbodies;
    private ClientNetworkTransform networkTransform;


    public struct HealthUpdate : INetworkSerializable
    {
        public float Health;
        public bool dead;
        public Vector3 HitPoint; // travels with the state so every peer plays the same death
        public Vector3 Push;     // how hard the killing blow throws the body, the same on every peer

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Health);
            serializer.SerializeValue(ref dead);
            serializer.SerializeValue(ref HitPoint);
            serializer.SerializeValue(ref Push);
        }
    }

    /// <summary>Every spawned player on this peer.</summary>
    public static readonly List<PlayerHealth> All = new List<PlayerHealth>();

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        healthVariable.OnValueChanged += OnHealthChanged;
        if (!All.Contains(this)) All.Add(this);
        if (IsServer && !TryGetComponent(out PoseHistory _)) gameObject.AddComponent<PoseHistory>(); // for lag compensation

        if (IsServer)
        {
            healthVariable.Value = new HealthUpdate { Health = health, dead = false, HitPoint = Vector3.zero };
        }
        currentHealth = healthVariable.Value.Health;
    }

    public override void OnNetworkDespawn()
    {
        healthVariable.OnValueChanged -= OnHealthChanged;
        All.Remove(this);
        base.OnNetworkDespawn();
    }

    // ClientMove disables this component on players this peer does not own, so Start never runs
    // for them. Awake still does, and every peer needs these references to play the death ragdoll.
    private void Awake()
    {
        playerController = GetComponent<TopDownCharacter>();
        thirdPersonController = GetComponent<ThirdPersonController>();
        _ragdollRigidbodies = GetComponentsInChildren<Rigidbody>();
        anim = GetComponent<Animator>();
        rb = GetComponent<Rigidbody>();
        networkTransform = GetComponent<ClientNetworkTransform>();

        foreach (var rigidbody in _ragdollRigidbodies)
        {
            if (rigidbody != rb) rigidbody.isKinematic = true; // limbs follow the animation until death
        }
    }

    private void Start()
    {
        DisableRagdoll();
    }

    // A short red tint on every peer when the player is hurt. This component is disabled on other
    // players' characters, so the effect runs on the shared effect runner instead of here.
    private Renderer[] _renderers;

    private void HurtFlash()
    {
        if (_renderers == null) _renderers = GetComponentsInChildren<SkinnedMeshRenderer>();
        PartyFx.Tint(_renderers, new Color(1f, 0.3f, 0.3f), 0.12f);
    }

    // Single death path: every peer reacts to the server-written NetworkVariable exactly once.
    private void OnHealthChanged(HealthUpdate previous, HealthUpdate current)
    {
        currentHealth = current.Health;
        if (current.Health < previous.Health && !current.dead) HurtFlash();
        if (current.dead && !previous.dead)
        {
            Death(current.HitPoint);
        }
    }

    private void DisableRagdoll()
    {
        rb.isKinematic = false; // Set the main Rigidbody to non-kinematic
        foreach (var rigidbody in _ragdollRigidbodies)
        {
            rigidbody.isKinematic = true;
        }

        anim.enabled = true;
        networkTransform.enabled = true; // Enable the NetworkTransform component
        if (playerController != null) playerController.enabled = true;
        if (thirdPersonController != null) thirdPersonController.enabled = true;
    }
    private void EnableRagdoll(Vector3 forceDirection)
    {
        // The root stays where the character died and only the limbs go limp. Left dynamic it has
        // nothing to rest on: it fell through the ground and took the body and the camera with it.
        rb.isKinematic = true;

        // The limbs sit inside the character's capsule; left on, it shoves the body metres away.
        if (TryGetComponent(out CharacterController capsule)) capsule.enabled = false;

        foreach (var rigidbody in _ragdollRigidbodies)
        {
            if (rigidbody == rb) continue;
            rigidbody.isKinematic = false;
            // Explosions and heavy hits throw the body; the same push on every peer.
            if (forceDirection.sqrMagnitude > 0.01f) rigidbody.linearVelocity = forceDirection;
        }
        if (IsOwner) networkTransform.enabled = false;
    }

    public bool IsDead => healthVariable.Value.dead;
    public float HealthValue => healthVariable.Value.Health;
    public float MaxHealth => health;

    // Who hurt this player last, so a fall into the water or a fire still credits them.
    private ulong _lastAttacker;
    private float _lastAttackTime = -100f;
    private const float k_CreditWindow = 6f;

    public bool TryGetRecentAttacker(out ulong attacker)
    {
        attacker = _lastAttacker;
        return Time.time - _lastAttackTime < k_CreditWindow;
    }

    /// <summary>True when the part is the head and the shot struck it directly.</summary>
    public bool IsHeadshot(Transform part, bool direct)
    {
        if (!direct || part == null) return false;
        if (_zoneByBone == null) BuildZones();
        for (Transform bone = part; bone != null && bone != transform; bone = bone.parent)
            if (_zoneByBone.TryGetValue(bone, out float multiplier)) return multiplier >= headMultiplier;
        return false;
    }

    public float DamageMultiplier(Transform part, bool direct)
    {
        if (_zoneByBone == null) BuildZones();

        float multiplier = 1f;
        for (Transform bone = part; bone != null && bone != transform; bone = bone.parent)
        {
            if (_zoneByBone.TryGetValue(bone, out multiplier)) break;
            multiplier = 1f;
        }
        return direct ? multiplier : Mathf.Min(multiplier, grazeMaxMultiplier);
    }

    // Zones come from the humanoid avatar, so they do not depend on how a rig names its bones.
    private void BuildZones()
    {
        _zoneByBone = new Dictionary<Transform, float>();
        if (anim == null || !anim.isHuman) return;

        AddZone(headMultiplier, HumanBodyBones.Head, HumanBodyBones.Neck);
        AddZone(torsoMultiplier, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest,
            HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder);
        AddZone(hipsMultiplier, HumanBodyBones.Hips);
        AddZone(upperLimbMultiplier, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg);
        AddZone(lowerLimbMultiplier, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm,
            HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot);
    }

    private void AddZone(float multiplier, params HumanBodyBones[] bones)
    {
        foreach (HumanBodyBones bone in bones)
        {
            Transform boneTransform = anim.GetBoneTransform(bone);
            if (boneTransform != null) _zoneByBone[boneTransform] = multiplier;
        }
    }

    // Server-authoritative damage: only the server can change health; clients cannot request it.
    public void Damage(float damage, Vector3 hitPoint)
    {
        ServerApplyDamage(new DamageInfo { Amount = damage, Point = hitPoint, Cause = DamageCause.Arrow });
    }

    /// <summary>Applies damage on the server. Returns how much health it took.</summary>
    public float ServerApplyDamage(DamageInfo info)
    {
        if (!IsServer || !IsSpawned || healthVariable.Value.dead || info.Amount <= 0f) return 0f;
        if (PartyMatch.Instance != null && !PartyMatch.Instance.DamageAllowed) return 0f;

        float amount = info.Amount;
        // On the easier levels a bot's hits on a person land softer.
        if (info.HasAttacker && PartyPlayer.IsBotId(info.Attacker) && !PartyPlayer.IsBotOf(this))
            amount *= BotBrain.DamageScale(MatchSetup.Skill);
        if (TryGetComponent(out PlayerPowerUps powerUps) && info.Cause != DamageCause.Fall)
            amount = powerUps.ServerAbsorb(amount);

        if (info.HasAttacker && info.Attacker != PartyPlayer.IdOf(this))
        {
            _lastAttacker = info.Attacker;
            _lastAttackTime = Time.time;
        }

        float before = healthVariable.Value.Health;
        float newHealth = Mathf.Max(0f, before - amount);
        bool killed = newHealth <= 0f;

        Vector3 push = info.Push;
        if (killed && push.sqrMagnitude < 0.01f)
        {
            Vector3 away = transform.position + Vector3.up - info.Point;
            push = (away.sqrMagnitude > 1e-4f ? away.normalized : -transform.forward) * 3f;
        }

        healthVariable.Value = new HealthUpdate
        {
            Health = newHealth,
            dead = killed,
            HitPoint = info.Point,
            Push = push,
        };

        if (!killed && info.Push.sqrMagnitude > 0.01f) KnockbackRpc(info.Push);
        if (killed && powerUps != null) powerUps.ServerClearAll();

        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerOnDamage(this, info, before - newHealth, killed);
        return before - newHealth;
    }

    public void ServerHeal(float amount)
    {
        if (!IsServer || healthVariable.Value.dead) return;
        var state = healthVariable.Value;
        state.Health = Mathf.Min(health, state.Health + amount);
        healthVariable.Value = state;
    }

    public void Heal(float heal)
    {
        ServerHeal(heal);
    }

    [Rpc(SendTo.Owner)]
    private void KnockbackRpc(Vector3 push)
    {
        if (thirdPersonController != null && !IsDead) thirdPersonController.AddImpulse(push);
    }

    void Death(Vector3 hitPoint)
    {
        Debug.LogWarning("Player is dead");
        bool localHuman = PartyPlayer.IsLocalHumanOf(this);
        if (IsOwner) // Only the owner disables their controls (the server, for a bot)
        {
            if (playerController != null) playerController.enabled = false;
            if (thirdPersonController != null) thirdPersonController.enabled = false;

            // No more shooting or turning the body; the camera is theirs to fly around the match.
            if (TryGetComponent(out ArrowLauncher launcher)) launcher.StopForDeath();
            if (localHuman && TryGetComponent(out IsometricCharacterController mover)) mover.BeginSpectating();
        }

        // Every peer plays the ragdoll itself; the bones are no longer sent over the network.
        anim.enabled = false;
        Vector3 push = healthVariable.Value.Push;
        EnableRagdoll(push);
        PartyAudio.Play(PartyAudio.Sound.Death, transform.position + Vector3.up, localHuman ? 1f : 0.7f);
    }

}
