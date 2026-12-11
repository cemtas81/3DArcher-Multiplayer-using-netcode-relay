using System;
using System.Collections.Generic;
using StarterAssets;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A player's power-ups and status effects. The server owns all of it; the owner reads it to
/// predict its own shots, and every peer reads it to show burning, freezing, shields and speed.
/// </summary>
public class PlayerPowerUps : NetworkBehaviour
{
    public struct Inventory : INetworkSerializable, IEquatable<Inventory>
    {
        public byte Volley, Triple, Explosive, Fire, Ice, Teleport, Giant, Bounce;
        public ushort ShotsProcessed; // id of the last shot of this player the server has charged for

        public byte Get(ArrowMods mod)
        {
            switch (mod)
            {
                case ArrowMods.Volley: return Volley;
                case ArrowMods.Triple: return Triple;
                case ArrowMods.Explosive: return Explosive;
                case ArrowMods.Fire: return Fire;
                case ArrowMods.Ice: return Ice;
                case ArrowMods.Teleport: return Teleport;
                case ArrowMods.Giant: return Giant;
                case ArrowMods.Bounce: return Bounce;
                default: return 0;
            }
        }

        public void Set(ArrowMods mod, byte value)
        {
            switch (mod)
            {
                case ArrowMods.Volley: Volley = value; break;
                case ArrowMods.Triple: Triple = value; break;
                case ArrowMods.Explosive: Explosive = value; break;
                case ArrowMods.Fire: Fire = value; break;
                case ArrowMods.Ice: Ice = value; break;
                case ArrowMods.Teleport: Teleport = value; break;
                case ArrowMods.Giant: Giant = value; break;
                case ArrowMods.Bounce: Bounce = value; break;
            }
        }

        public ArrowMods Active
        {
            get
            {
                ArrowMods mods = ArrowMods.None;
                foreach (var type in PowerUpCatalog.ArrowTypes)
                {
                    var mod = PowerUpCatalog.ToMod(type);
                    if (Get(mod) > 0) mods |= mod;
                }
                return mods;
            }
        }

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Volley);
            serializer.SerializeValue(ref Triple);
            serializer.SerializeValue(ref Explosive);
            serializer.SerializeValue(ref Fire);
            serializer.SerializeValue(ref Ice);
            serializer.SerializeValue(ref Teleport);
            serializer.SerializeValue(ref Giant);
            serializer.SerializeValue(ref Bounce);
            serializer.SerializeValue(ref ShotsProcessed);
        }

        public bool Equals(Inventory other) =>
            Volley == other.Volley && Triple == other.Triple && Explosive == other.Explosive && Fire == other.Fire &&
            Ice == other.Ice && Teleport == other.Teleport && Giant == other.Giant && Bounce == other.Bounce &&
            ShotsProcessed == other.ShotsProcessed;
    }

    public struct Status : INetworkSerializable, IEquatable<Status>
    {
        public double SpeedUntil;
        public double SlowUntil;
        public double BurnUntil;
        public float Shield;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref SpeedUntil);
            serializer.SerializeValue(ref SlowUntil);
            serializer.SerializeValue(ref BurnUntil);
            serializer.SerializeValue(ref Shield);
        }

        public bool Equals(Status other) =>
            SpeedUntil == other.SpeedUntil && SlowUntil == other.SlowUntil && BurnUntil == other.BurnUntil && Shield == other.Shield;
    }

    [Header("Status effects")]
    [SerializeField] private float slowMultiplier = 0.45f;
    [SerializeField] private float burnDamagePerSecond = 9f;
    [SerializeField] private float burnTick = 0.5f;

    private readonly NetworkVariable<Inventory> inventory = new NetworkVariable<Inventory>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private readonly NetworkVariable<Status> status = new NetworkVariable<Status>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    // Shots the owner has fired that the server has not charged for yet.
    private readonly List<(ushort id, ArrowMods mods)> pendingShots = new List<(ushort, ArrowMods)>();

    private PlayerHealth health;
    private ThirdPersonController mover;
    private ulong burnAttacker;
    private float nextBurnTick;
    private StatusVisuals visuals;

    public event Action<PowerUpType> Granted; // on every peer, for toasts and sounds

    public Inventory CurrentInventory => inventory.Value;
    public Status CurrentStatus => status.Value;

    private double Now => ArrowClock.Now(NetworkManager);
    public bool IsBurning => IsSpawned && status.Value.BurnUntil > Now;
    public bool IsSlowed => IsSpawned && status.Value.SlowUntil > Now;
    public bool IsFast => IsSpawned && status.Value.SpeedUntil > Now;
    public float Shield => status.Value.Shield;
    public float SpeedTimeLeft => IsSpawned ? Mathf.Max(0f, (float)(status.Value.SpeedUntil - Now)) : 0f;

    private void Awake()
    {
        health = GetComponent<PlayerHealth>();
        mover = GetComponent<ThirdPersonController>();
        visuals = new StatusVisuals(this);
    }

    public override void OnNetworkSpawn()
    {
        inventory.OnValueChanged += OnInventoryChanged;
    }

    public override void OnNetworkDespawn()
    {
        inventory.OnValueChanged -= OnInventoryChanged;
        visuals.Dispose();
    }

    private void OnInventoryChanged(Inventory previous, Inventory current)
    {
        // Forget the shots the server has now charged for.
        pendingShots.RemoveAll(shot => (short)(shot.id - current.ShotsProcessed) <= 0);
    }

    // ---------------------------------------------------------------- owner side

    /// <summary>The modifiers the owner's next shot will carry, counting shots still on their way to the server.</summary>
    public ArrowMods PredictedMods()
    {
        var inv = inventory.Value;
        ArrowMods mods = ArrowMods.None;
        foreach (var type in PowerUpCatalog.ArrowTypes)
        {
            var mod = PowerUpCatalog.ToMod(type);
            int left = inv.Get(mod);
            foreach (var shot in pendingShots)
                if ((shot.mods & mod) != 0) left--;
            if (left > 0) mods |= mod;
        }
        return mods;
    }

    /// <summary>Charges the owner's view of the inventory for a shot it has just sent.</summary>
    public void NotePredictedShot(ushort shotId, ArrowMods mods)
    {
        if (IsServer || mods == ArrowMods.None) return;
        pendingShots.Add((shotId, mods));
    }

    public int PredictedCharges(ArrowMods mod)
    {
        int left = inventory.Value.Get(mod);
        foreach (var shot in pendingShots)
            if ((shot.mods & mod) != 0) left--;
        return Mathf.Max(0, left);
    }

    // ---------------------------------------------------------------- server side

    /// <summary>Uses up one charge of every requested modifier the player still has; returns what was used.</summary>
    public ArrowMods ServerConsumeShot(ushort shotId, ArrowMods requested)
    {
        if (!IsServer) return ArrowMods.None;

        var inv = inventory.Value;
        ArrowMods used = ArrowMods.None;
        foreach (var type in PowerUpCatalog.ArrowTypes)
        {
            var mod = PowerUpCatalog.ToMod(type);
            if ((requested & mod) == 0) continue;
            byte left = inv.Get(mod);
            if (left == 0) continue;
            inv.Set(mod, (byte)(left - 1));
            used |= mod;
        }
        inv.ShotsProcessed = shotId;
        inventory.Value = inv;
        return used;
    }

    public void ServerGrant(PowerUpType type)
    {
        if (!IsServer || type == PowerUpType.None) return;

        var info = PowerUpCatalog.Get(type);
        var mod = PowerUpCatalog.ToMod(type);
        if (mod != ArrowMods.None)
        {
            var inv = inventory.Value;
            inv.Set(mod, (byte)Mathf.Min(255, inv.Get(mod) + info.Charges));
            inventory.Value = inv;
        }
        else
        {
            var st = status.Value;
            switch (type)
            {
                case PowerUpType.Speed:
                    st.SpeedUntil = Math.Max(st.SpeedUntil, Now) + PowerUpCatalog.SpeedDuration;
                    break;
                case PowerUpType.Shield:
                    st.Shield = Mathf.Min(150f, st.Shield + PowerUpCatalog.ShieldAmount);
                    break;
                case PowerUpType.Health:
                    if (health != null) health.ServerHeal(PowerUpCatalog.HealthAmount);
                    break;
            }
            status.Value = st;
        }

        GrantedRpc(type);
    }

    [Rpc(SendTo.Everyone)]
    private void GrantedRpc(PowerUpType type)
    {
        Granted?.Invoke(type);
        PartyAudio.Play(PartyAudio.Sound.Pickup, transform.position + Vector3.up, IsOwner ? 1f : 0.6f);
        PartyFx.PickupBurst(transform.position + Vector3.up, PowerUpCatalog.Get(type).Color);
    }

    /// <summary>Takes what it can of the damage on the shield and returns the rest.</summary>
    public float ServerAbsorb(float amount)
    {
        if (!IsServer) return amount;
        var st = status.Value;
        if (st.Shield <= 0f) return amount;

        float absorbed = Mathf.Min(st.Shield, amount);
        st.Shield -= absorbed;
        status.Value = st;
        if (absorbed > 0f) PartyMatch.Instance?.ServerFx(FxKind.ShieldHit, transform.position + Vector3.up * 1.2f, Vector3.up, st.Shield <= 0f ? 1f : 0.5f);
        return amount - absorbed;
    }

    public void ServerIgnite(ulong attacker, float seconds)
    {
        if (!IsServer || (health != null && health.IsDead)) return;
        var st = status.Value;
        bool wasBurning = st.BurnUntil > Now;
        st.BurnUntil = Math.Max(st.BurnUntil, Now + seconds);
        status.Value = st;
        burnAttacker = attacker;
        if (!wasBurning) nextBurnTick = Time.time + burnTick;
    }

    public void ServerSlow(float seconds)
    {
        if (!IsServer || (health != null && health.IsDead)) return;
        var st = status.Value;
        st.SlowUntil = Math.Max(st.SlowUntil, Now + seconds);
        status.Value = st;
    }

    /// <summary>On death: statuses end, arrow power-ups are lost.</summary>
    public void ServerClearAll()
    {
        if (!IsServer) return;
        var inv = new Inventory { ShotsProcessed = inventory.Value.ShotsProcessed };
        inventory.Value = inv;
        status.Value = default;
    }

    public void ServerExtinguish()
    {
        if (!IsServer) return;
        var st = status.Value;
        st.BurnUntil = 0;
        status.Value = st;
    }

    private void Update()
    {
        if (!IsSpawned) return;

        if (IsServer && status.Value.BurnUntil > Now && Time.time >= nextBurnTick)
        {
            nextBurnTick = Time.time + burnTick;
            if (health != null && !health.IsDead)
                health.ServerApplyDamage(new DamageInfo
                {
                    Amount = burnDamagePerSecond * burnTick,
                    Point = transform.position + Vector3.up,
                    Attacker = burnAttacker,
                    HasAttacker = true,
                    Cause = DamageCause.Fire,
                });
        }

        if (IsOwner && mover != null)
        {
            float speed = 1f;
            if (IsFast) speed *= PowerUpCatalog.SpeedMultiplier;
            if (IsSlowed) speed *= slowMultiplier;
            mover.SpeedMultiplier = speed;
        }

        visuals.Update();
    }

    // ---------------------------------------------------------------- visuals on every peer

    private sealed class StatusVisuals
    {
        private readonly PlayerPowerUps owner;
        private GameObject fire, ice, shield, speed;

        public StatusVisuals(PlayerPowerUps owner) => this.owner = owner;

        public void Update()
        {
            bool alive = owner.health == null || !owner.health.IsDead;
            Toggle(ref fire, alive && owner.IsBurning, () => PartyFx.CreateBurning(owner.transform));
            Toggle(ref ice, alive && owner.IsSlowed, () => PartyFx.CreateFrozen(owner.transform));
            Toggle(ref shield, alive && owner.Shield > 0f, () => PartyFx.CreateShieldBubble(owner.transform));
            Toggle(ref speed, alive && owner.IsFast, () => PartyFx.CreateSpeedTrail(owner.transform));
        }

        private static void Toggle(ref GameObject effect, bool on, Func<GameObject> create)
        {
            if (on && effect == null) effect = create();
            if (effect != null && effect.activeSelf != on) effect.SetActive(on);
        }

        public void Dispose()
        {
            if (fire != null) UnityEngine.Object.Destroy(fire);
            if (ice != null) UnityEngine.Object.Destroy(ice);
            if (shield != null) UnityEngine.Object.Destroy(shield);
            if (speed != null) UnityEngine.Object.Destroy(speed);
        }
    }
}
