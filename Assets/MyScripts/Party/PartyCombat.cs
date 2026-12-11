using System.Collections.Generic;
using UnityEngine;

public static class PartyLayers
{
    /// <summary>
    /// Ropes, balloons and flames: arrows and explosions find them, nothing physically bumps into them.
    /// </summary>
    public const int ArrowTarget = 17;
    public const string ArrowTargetName = "ArrowTarget";

    /// <summary>
    /// Things that fall and roll (boulders, logs, weights). The project's Default layer does not touch the
    /// ground layer, so they need their own: it touches the world but not players or arrows, so a boulder
    /// rolls over people instead of stopping against them (the crush is checked by distance).
    /// </summary>
    public const int Prop = 18;
    public const string PropName = "PartyProp";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void SetUpCollisions()
    {
        for (int layer = 0; layer < 32; layer++)
        {
            Physics.IgnoreLayerCollision(ArrowTarget, layer, true);
            bool passesThrough = layer == 14 || layer == 15 || layer == 16 || layer == ArrowTarget;
            Physics.IgnoreLayerCollision(Prop, layer, passesThrough);
        }
    }

    public static void SetLayerRecursively(GameObject root, int layer)
    {
        foreach (var child in root.GetComponentsInChildren<Transform>(true))
            if (child.gameObject.layer != ArrowTarget) child.gameObject.layer = layer;
    }
}

/// <summary>What power-ups and props do when they go off. Server only; peers play the effects themselves.</summary>
public static class PartyCombat
{
    public const float ExplosionRadius = 3.4f;
    public const float ExplosionDamage = 75f;
    public const float ExplosionMinDamage = 15f;
    public const float ExplosionPush = 11f;
    public const float SelfDamageScale = 0.5f;
    public const float MiniScale = 0.6f;       // the extra arrows of a volley make small bangs
    public const float MiniDamageScale = 0.45f;

    public const float FireZoneRadius = 1.8f;
    public const float FireZoneSeconds = 5f;
    public const float BurnSeconds = 4f;

    // Fire, ice and the giant arrow also hurt everyone close to where they land: full damage in the middle,
    // BurstEdgeShare of it at the edge, a third of that behind a wall. The shooter and whoever the arrow itself
    // hit are spared (they already took the hit).
    public const float FireBurstRadius = 3f;
    public const float FireBurstDamage = 30f;   // and it sets them on fire

    public const float IceRadius = 3f;
    public const float IceBurstDamage = 25f;    // and it slows them
    public const float SlowSeconds = 4f;

    public const float SlamRadius = 3.5f;       // the giant arrow's landing shakes the ground
    public const float SlamDamage = 40f;
    public const float SlamPush = 9f;

    public const float BurstEdgeShare = 0.35f;

    public const float ArcSplashRadius = 1.6f;  // an arc's landing: the same whatever the draw
    public const float ArcSplashDamage = 20f;

    private static readonly Collider[] s_Overlap = new Collider[96];
    private static readonly HashSet<IExplosionReactive> s_Reacted = new HashSet<IExplosionReactive>();
    private static readonly HashSet<IFlammable> s_Ignited = new HashSet<IFlammable>();
    private static readonly List<PlayerHealth> s_Players = new List<PlayerHealth>();

    /// <summary>
    /// What an arrow's power-ups do where it lands. A giant arrow also calls this for each person it passes through,
    /// with 'landing' false: they burn or slow, but the blast around waits for where it lands. 'spared' holds the
    /// instance ids of the people it passed through.
    /// </summary>
    public static void ServerArrowImpact(ArrowMods mods, byte sub, Vector3 point, Vector3 normal, Vector3 direction, ulong shooter,
        PlayerHealth directVictim, bool landing = true, List<int> spared = null)
    {
        bool mini = (mods & ArrowMods.Volley) != 0 && sub > 0;
        float reach = mini ? MiniScale : 1f;
        float strength = mini ? MiniDamageScale : 1f;
        Vector3 center = point + (normal.sqrMagnitude > 0.5f ? normal : -direction) * 0.15f;

        if ((mods & ArrowMods.Explosive) != 0)
        {
            ServerExplosion(center, ExplosionRadius * (mini ? MiniScale : 1f), ExplosionDamage * (mini ? MiniDamageScale : 1f),
                shooter, true, DamageCause.Explosion);
        }

        if ((mods & ArrowMods.Fire) != 0)
        {
            if (directVictim != null && directVictim.TryGetComponent(out PlayerPowerUps burning))
                burning.ServerIgnite(shooter, BurnSeconds);
            if (PartyMatch.Instance != null)
                PartyMatch.Instance.ServerAddFireZone(point, FireZoneRadius * (mini ? 0.7f : 1f), FireZoneSeconds, shooter);
            if (landing)
            {
                ServerIgniteAround(point, FireBurstRadius * reach, shooter);
                ServerBurst(center, FireBurstRadius * reach, FireBurstDamage * strength, 2f, shooter, DamageCause.Fire, directVictim, spared,
                    player => { if (player.TryGetComponent(out PlayerPowerUps caught)) caught.ServerIgnite(shooter, BurnSeconds); });
            }
        }

        if ((mods & ArrowMods.Ice) != 0)
        {
            if (directVictim != null && directVictim.TryGetComponent(out PlayerPowerUps frozen))
                frozen.ServerSlow(SlowSeconds + 1.5f);
            if (landing)
                ServerBurst(center, IceRadius * reach, IceBurstDamage * strength, 2f, shooter, DamageCause.Ice, directVictim, spared,
                    player => { if (player.TryGetComponent(out PlayerPowerUps slowed)) slowed.ServerSlow(SlowSeconds); });
        }

        if ((mods & ArrowMods.Giant) != 0 && landing)
            ServerBurst(center, SlamRadius * reach, SlamDamage * strength, SlamPush, shooter, DamageCause.Slam, directVictim, spared, null);
    }

    /// <summary>
    /// Where an arcing shot lands it splashes a little, so a lob that comes down at someone's feet still counts. The one
    /// it struck and the ones it passed through are spared.
    /// </summary>
    public static void ServerArcSplash(Vector3 point, Vector3 normal, Vector3 direction, ulong shooter, PlayerHealth directVictim, List<int> spared)
    {
        Vector3 center = point + (normal.sqrMagnitude > 0.5f ? normal : -direction) * 0.15f;
        ServerBurst(center, ArcSplashRadius, ArcSplashDamage, 1.5f, shooter, DamageCause.Arrow, directVictim, spared, null);
    }

    // Hurts the players around a point (see FireBurstRadius) and pushes them away from it, then does 'also' to each.
    private static void ServerBurst(Vector3 center, float radius, float maxDamage, float push, ulong shooter, DamageCause cause,
        PlayerHealth directVictim, List<int> spared, System.Action<PlayerHealth> also)
    {
        s_Players.Clear();
        s_Players.AddRange(PlayerHealth.All); // a kill must not change the list being walked
        foreach (var player in s_Players)
        {
            if (player == null || player.IsDead || player == directVictim) continue;
            if (PartyPlayer.IdOf(player) == shooter) continue;
            if (spared != null && spared.Contains(player.GetInstanceID())) continue;
            float distance = DistanceToBody(player, center);
            if (distance > radius) continue;

            float t = Mathf.Clamp01(distance / radius);
            float amount = maxDamage * Mathf.Lerp(1f, BurstEdgeShare, t);
            Vector3 chest = player.transform.position + Vector3.up;
            if (Physics.Linecast(center, chest, out RaycastHit blocker, StaticMask, QueryTriggerInteraction.Ignore)
                && blocker.collider.GetComponentInParent<PlayerHealth>() == null)
                amount *= 0.35f; // behind a wall

            Vector3 away = player.transform.position - center;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : Random.insideUnitSphere.normalized;
            float strength = Mathf.Lerp(1f, 0.45f, t);

            player.ServerApplyDamage(new DamageInfo
            {
                Amount = amount,
                Point = center,
                Push = (away * push + Vector3.up * push * 0.45f) * strength,
                Attacker = shooter,
                HasAttacker = true,
                Cause = cause,
            });
            if (!player.IsDead) also?.Invoke(player);
        }
    }

    /// <summary>Hurts and throws the players around a point and sets off what reacts to blasts.</summary>
    public static void ServerExplosion(Vector3 center, float radius, float maxDamage, ulong attacker, bool hasAttacker, DamageCause cause)
    {
        float scale = maxDamage / ExplosionDamage;
        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead) continue;
            float distance = DistanceToBody(player, center);
            if (distance > radius) continue;

            float t = Mathf.Clamp01(distance / radius);
            float amount = Mathf.Lerp(maxDamage, ExplosionMinDamage * scale, t);
            if (hasAttacker && PartyPlayer.IdOf(player) == attacker) amount *= SelfDamageScale;

            Vector3 chest = player.transform.position + Vector3.up;
            if (Physics.Linecast(center, chest, out RaycastHit blocker, StaticMask, QueryTriggerInteraction.Ignore)
                && blocker.collider.GetComponentInParent<PlayerHealth>() == null)
                amount *= 0.35f; // behind a wall

            Vector3 away = player.transform.position - center;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : Random.insideUnitSphere.normalized;
            float strength = Mathf.Lerp(1f, 0.45f, t) * Mathf.Max(0.5f, scale);
            Vector3 push = away * ExplosionPush * strength + Vector3.up * 7f * strength;

            player.ServerApplyDamage(new DamageInfo
            {
                Amount = amount,
                Point = center,
                Push = push,
                Attacker = attacker,
                HasAttacker = hasAttacker,
                Cause = cause,
            });
        }

        s_Reacted.Clear();
        int count = Physics.OverlapSphereNonAlloc(center, radius, s_Overlap, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            var reactive = s_Overlap[i].GetComponentInParent<IExplosionReactive>();
            if (reactive == null || !s_Reacted.Add(reactive)) continue;
            reactive.ServerOnExplosion(center, radius, attacker, hasAttacker);
        }
    }

    public static void ServerIgniteAround(Vector3 center, float radius, ulong attacker)
    {
        s_Ignited.Clear();
        int count = Physics.OverlapSphereNonAlloc(center, radius, s_Overlap, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            var flammable = s_Overlap[i].GetComponentInParent<IFlammable>();
            if (flammable == null || !s_Ignited.Add(flammable)) continue;
            flammable.ServerIgnite(attacker);
        }
    }

    /// <summary>Distance from a point to the nearest of a player's feet, chest and head.</summary>
    public static float DistanceToBody(PlayerHealth player, Vector3 point)
    {
        Vector3 feet = player.transform.position + Vector3.up * 0.3f;
        Vector3 head = player.transform.position + Vector3.up * 1.8f;
        Vector3 closest = feet + Vector3.Project(point - feet, head - feet);
        if ((closest - feet).y < 0f) closest = feet;
        if ((closest - head).y > 0f) closest = head;
        return Vector3.Distance(point, closest);
    }

    /// <summary>The world without characters and arrow-only targets: what blocks blasts and line of sight.</summary>
    public static int StaticMask => ~((1 << 14) | (1 << PartyLayers.ArrowTarget) | (1 << 15) | (1 << 2));
}
