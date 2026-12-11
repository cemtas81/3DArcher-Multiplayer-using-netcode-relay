using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A burning brazier. Arrows shot through its flames catch fire on every peer, and it burns anyone
/// who walks into it.
/// </summary>
public class FireBrazier : MonoBehaviour, IArrowModifierZone
{
    [SerializeField] private float burnRadius = 0.9f;
    [SerializeField] private float flameHeight = 1.5f;

    public ArrowMods Adds => ArrowMods.Fire;

    private float nextTick;

    private void Start()
    {
        Build();
    }

    private void Update()
    {
        var network = NetworkManager.Singleton;
        if (network == null || !network.IsServer || Time.time < nextTick) return;
        nextTick = Time.time + 0.25f;

        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead) continue;
            Vector3 offset = player.transform.position - transform.position;
            if (offset.y < -0.5f || offset.y > flameHeight + 0.5f) continue;
            offset.y = 0f;
            if (offset.sqrMagnitude > burnRadius * burnRadius) continue;
            if (player.TryGetComponent(out PlayerPowerUps powerUps))
            {
                ulong blame = player.TryGetRecentAttacker(out ulong attacker) ? attacker : PartyPlayer.IdOf(player);
                powerUps.ServerIgnite(blame, 3f);
            }
        }
    }

    private void Build()
    {
        var root = new GameObject("BrazierVisual").transform;
        root.SetParent(transform, false);
        Color iron = new Color(0.22f, 0.2f, 0.2f);
        for (int i = 0; i < 3; i++)
        {
            float angle = i * 120f;
            var leg = PartyLook.Primitive(PrimitiveType.Cube, root, Quaternion.Euler(0f, angle, 0f) * new Vector3(0f, 0.45f, 0.35f), new Vector3(0.1f, 0.95f, 0.1f), PartyLook.Lit, iron, default, true);
            leg.transform.localRotation = Quaternion.Euler(0f, angle, 0f) * Quaternion.Euler(-12f, 0f, 0f);
        }
        PartyLook.Primitive(PrimitiveType.Cylinder, root, new Vector3(0f, 0.95f, 0f), new Vector3(1.0f, 0.12f, 1.0f), PartyLook.Lit, iron, default, true);
        PartyLook.Primitive(PrimitiveType.Cylinder, root, new Vector3(0f, 1.03f, 0f), new Vector3(0.8f, 0.04f, 0.8f), PartyLook.Glow, new Color(1f, 0.5f, 0.1f), new Color(1f, 0.4f, 0.05f) * 3f);

        var assets = PartyAssets.Instance;
        if (assets != null && assets.fireLoop != null)
        {
            var fire = Instantiate(assets.fireLoop, root);
            fire.transform.localPosition = new Vector3(0f, 1.05f, 0f);
            fire.transform.localScale = Vector3.one * 0.6f;
            foreach (var ps in fire.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                main.loop = true;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                ps.Play();
            }
        }
        var light = PartyLook.PointLight(root, new Vector3(0f, 1.6f, 0f), new Color(1f, 0.55f, 0.2f), 7f, 3f);
        light.gameObject.AddComponent<Flicker>();

        // The flames arrows fly through.
        var zone = new GameObject("FlameZone");
        zone.layer = PartyLayers.ArrowTarget;
        zone.transform.SetParent(transform, false);
        zone.transform.localPosition = new Vector3(0f, 1.1f + flameHeight * 0.4f, 0f);
        var sphere = zone.AddComponent<SphereCollider>();
        sphere.radius = 0.85f;
        zone.AddComponent<ArrowPassThrough>();
    }

    private sealed class Flicker : MonoBehaviour
    {
        private Light target;
        private float baseIntensity;

        private void Start()
        {
            target = GetComponent<Light>();
            baseIntensity = target.intensity;
        }

        private void Update()
        {
            target.intensity = baseIntensity * (0.8f + Mathf.PerlinNoise(Time.time * 6f, 0.3f) * 0.4f);
        }
    }
}
