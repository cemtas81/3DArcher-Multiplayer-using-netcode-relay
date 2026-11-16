
using StarterAssets;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class PlayerHealth : NetworkBehaviour, IHealable, IDamagable
{
    public float health = 100;
    public float currentHealth;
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

    private void Start()
    {
        playerController = GetComponent<TopDownCharacter>();
        thirdPersonController = GetComponent<ThirdPersonController>();
        _ragdollRigidbodies = GetComponentsInChildren<Rigidbody>();
        anim = GetComponent<Animator>();
        rb = GetComponent<Rigidbody>();
        networkTransform = GetComponent<ClientNetworkTransform>();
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
     
        foreach (var rigidbody in _ragdollRigidbodies)
        {
            rigidbody.isKinematic = false;
        }
        networkTransform.enabled = false;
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
        if (!IsOwner) return; // Only the owner disables their controls
        if (playerController != null) playerController.enabled = false;
        if (thirdPersonController != null) thirdPersonController.enabled = false;
      
        anim.enabled = false;
        Vector3 forceDirection = (hitPoint-transform.position).normalized; // Calculate the direction opposite to the hit point            
        //rb.AddForce(forceDirection * 10, ForceMode.Impulse); // Apply force in the opposite direction        
        EnableRagdoll(forceDirection);
        
    }

}
