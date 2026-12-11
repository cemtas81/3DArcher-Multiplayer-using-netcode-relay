using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Keeps the local archer in sight. The arena camera always looks from the same side, so on the walled maps a
/// player just past the far wall of the castle, or behind a tent or the camp's palisade, would vanish behind it.
/// Scenery between the camera and the archer stops drawing while it is in the way; its shadow stays. While the
/// archer is down, the point the camera looks at is kept clear instead.
/// </summary>
public class SeeThrough : MonoBehaviour
{
    private const int k_Mask = 1 << 0;      // Default: walls, towers, tents, rocks. Players, arrows and props are on other layers.
    private const float k_Radius = 0.5f;
    private const float k_Linger = 0.3f;    // a piece stays hidden this long after the last hit, so edges do not flicker
    private const float k_MinRise = 1.4f;   // pieces lower than this over the archer's feet never block the view
    private const float k_MaxSize = 24f;    // the island and the big rocks are left alone

    private static readonly RaycastHit[] s_Hits = new RaycastHit[32];
    private readonly Dictionary<Collider, Renderer[]> renderersOf = new Dictionary<Collider, Renderer[]>();
    private readonly Dictionary<Renderer, Hidden> hidden = new Dictionary<Renderer, Hidden>();
    private readonly List<Renderer> expired = new List<Renderer>();

    private struct Hidden
    {
        public ShadowCastingMode Mode;
        public float Until;
    }

    private void LateUpdate()
    {
        float now = Time.time;
        var cam = Camera.main;
        if (cam != null && Target(cam, out Vector3 feet))
        {
            Vector3 from = cam.transform.position;
            Cast(from, feet + Vector3.up * 0.5f, feet.y, now);
            Cast(from, feet + Vector3.up * 1.7f, feet.y, now);
        }

        expired.Clear();
        foreach (var pair in hidden)
            if (pair.Key == null || pair.Value.Until < now) expired.Add(pair.Key);
        foreach (var renderer in expired)
        {
            if (renderer != null) Show(renderer, hidden[renderer]);
            hidden.Remove(renderer);
        }
    }

    private void OnDisable()
    {
        foreach (var pair in hidden)
            if (pair.Key != null) Show(pair.Key, pair.Value);
        hidden.Clear();
    }

    private static void Show(Renderer renderer, Hidden state)
    {
        if (state.Mode == ShadowCastingMode.Off) renderer.forceRenderingOff = false;
        else renderer.shadowCastingMode = state.Mode;
    }

    // The local archer's feet, or the ground the camera looks at while the archer is down.
    private static bool Target(Camera cam, out Vector3 feet)
    {
        foreach (var player in PartyPlayer.All)
        {
            if (player == null || !player.IsLocalHuman) continue;
            var health = player.GetComponent<PlayerHealth>();
            if (health != null && health.IsDead) break;
            feet = player.transform.position;
            return true;
        }
        var forward = cam.transform.forward;
        if (forward.y > -0.1f)
        {
            feet = default;
            return false;
        }
        feet = cam.transform.position + forward * (cam.transform.position.y / -forward.y);
        return true;
    }

    private void Cast(Vector3 from, Vector3 to, float footY, float now)
    {
        Vector3 path = to - from;
        float distance = path.magnitude - k_Radius;
        if (distance <= 0f) return;
        int count = Physics.SphereCastNonAlloc(from, k_Radius, path.normalized, s_Hits, distance, k_Mask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++) Hide(s_Hits[i].collider, footY, now);
    }

    private void Hide(Collider collider, float footY, float now)
    {
        if (collider == null) return;
        if (!renderersOf.TryGetValue(collider, out var renderers))
        {
            // Game pieces (pads, swings, weights) always stay in view.
            renderers = collider.GetComponentInParent<NetworkObject>() != null
                ? new Renderer[0]
                : collider.GetComponentsInChildren<Renderer>();
            renderersOf[collider] = renderers;
        }
        foreach (var renderer in renderers)
        {
            if (renderer == null || !renderer.enabled || renderer is ParticleSystemRenderer || renderer is LineRenderer || renderer is TrailRenderer) continue;
            var bounds = renderer.bounds;
            if (bounds.max.y < footY + k_MinRise || bounds.size.x > k_MaxSize || bounds.size.z > k_MaxSize) continue;
            if (hidden.TryGetValue(renderer, out var state))
            {
                state.Until = now + k_Linger;
                hidden[renderer] = state;
                continue;
            }
            hidden[renderer] = new Hidden { Mode = renderer.shadowCastingMode, Until = now + k_Linger };
            // A piece keeps its shadow; one that never had a shadow is simply not drawn.
            if (renderer.shadowCastingMode == ShadowCastingMode.Off) renderer.forceRenderingOff = true;
            else renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        }
    }
}
