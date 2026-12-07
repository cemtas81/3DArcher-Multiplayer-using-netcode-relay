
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

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Health);
            serializer.SerializeValue(ref dead);
            serializer.SerializeValue(ref HitPoint);
        }
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        healthVariable.OnValueChanged += OnHealthChanged;

        if (IsServer)
        {
            healthVariable.Value = new HealthUpdate { Health = health, dead = false, HitPoint = Vector3.zero };
        }
        currentHealth = healthVariable.Value.Health;
    }

    public override void OnNetworkDespawn()
    {
        healthVariable.OnValueChanged -= OnHealthChanged;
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

    // Single death path: every peer reacts to the server-written NetworkVariable exactly once.
    private void OnHealthChanged(HealthUpdate previous, HealthUpdate current)
    {
        Debug.Log($"[{NetworkManager.Singleton.LocalClientId}] Health updated: {current.Health}, Dead: {current.dead}");

        currentHealth = current.Health;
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
            if (rigidbody != rb) rigidbody.isKinematic = false;
        }
        if (IsOwner) networkTransform.enabled = false;
    }

    public bool IsDead => healthVariable.Value.dead;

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
        if (!IsServer || healthVariable.Value.dead) return;

        float newHealth = Mathf.Max(0f, healthVariable.Value.Health - damage);
        healthVariable.Value = new HealthUpdate
        {
            Health = newHealth,
            dead = newHealth <= 0f,
            HitPoint = hitPoint
        };
    }

    public void Heal(float heal)
    {
        Debug.Log("Player heals: " + heal);
    }

    void Death(Vector3 hitPoint)
    {
        Debug.LogWarning("Player is dead");
        if (IsOwner) // Only the owner disables their controls
        {
            if (playerController != null) playerController.enabled = false;
            if (thirdPersonController != null) thirdPersonController.enabled = false;

            // No more shooting or turning the body; the camera is theirs to fly around the match.
            if (TryGetComponent(out ArrowLauncher launcher)) launcher.StopForDeath();
            if (TryGetComponent(out IsometricCharacterController mover)) mover.BeginSpectating();
        }

        // Every peer plays the ragdoll itself; the bones are no longer sent over the network.
        anim.enabled = false;
        Vector3 forceDirection = (hitPoint-transform.position).normalized; // Calculate the direction opposite to the hit point            
        //rb.AddForce(forceDirection * 10, ForceMode.Impulse); // Apply force in the opposite direction        
        EnableRagdoll(forceDirection);
        
    }

}
