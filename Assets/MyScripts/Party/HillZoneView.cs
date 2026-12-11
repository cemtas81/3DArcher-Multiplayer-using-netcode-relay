using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The hill of King of the Hill as every peer sees it: a ring lying on the ground, a beam of light that can be seen
/// from across the map, both in the holder's colour, and in the last seconds a blinking ring where it goes next.
/// Built locally by the HUD from the match's state; nothing here is networked.
/// </summary>
public class HillZoneView : MonoBehaviour
{
    private const int k_Segments = 72;
    private const int k_RayMask = ~((1 << 2) | (1 << 14) | (1 << 15) | (1 << 16) | (1 << PartyLayers.ArrowTarget) | (1 << PartyLayers.Prop));

    private LineRenderer ring, glow, nextRing;
    private Transform beam;
    private MeshRenderer beamRenderer;
    private MaterialPropertyBlock block;
    private Vector3 placedAt = new Vector3(float.NaN, 0f, 0f), nextPlacedAt = new Vector3(float.NaN, 0f, 0f);
    private float radius;

    public static HillZoneView Create(float radius)
    {
        var view = new GameObject("HillZone").AddComponent<HillZoneView>();
        view.radius = radius;
        view.Build();
        return view;
    }

    private void Build()
    {
        block = new MaterialPropertyBlock();
        ring = Line("Ring", 0.28f);
        glow = Line("Glow", 0.9f);
        nextRing = Line("Next", 0.18f);

        // A tall open tube, bright at the bottom and fading out at the top.
        var beamObject = new GameObject("Beam");
        beamObject.transform.SetParent(transform, false);
        beamObject.AddComponent<MeshFilter>().sharedMesh = BeamMesh();
        beamRenderer = beamObject.AddComponent<MeshRenderer>();
        beamRenderer.sharedMaterial = PartyFx.TransparentMaterial;
        beamRenderer.shadowCastingMode = ShadowCastingMode.Off;
        beamRenderer.receiveShadows = false;
        beam = beamObject.transform;
    }

    private LineRenderer Line(string name, float width)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.loop = true;
        line.positionCount = k_Segments;
        line.widthMultiplier = width;
        line.sharedMaterial = PartyFx.TransparentMaterial;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.alignment = LineAlignment.TransformZ; // lies flat on the ground
        go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
        return line;
    }

    /// <summary>Called every frame by the HUD.</summary>
    public void Show(HillState hill, Color color, bool contested, float movesIn, bool visible)
    {
        gameObject.SetActive(visible);
        if (!visible) return;

        if (hill.Center != placedAt)
        {
            Lay(ring, hill.Center, radius);
            Lay(glow, hill.Center, radius - 0.35f);
            placedAt = hill.Center;
            beam.position = hill.Center;
        }

        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * (contested ? 12f : 3f));
        Color ringColor = color;
        ringColor.a = contested ? Mathf.Lerp(0.55f, 1f, pulse) : 0.95f;
        Paint(ring, ringColor);
        Color glowColor = color;
        glowColor.a = 0.18f + 0.12f * pulse;
        Paint(glow, glowColor);

        Color beamColor = color;
        beamColor.a = 0.13f + 0.05f * pulse;
        block.SetColor("_Color", beamColor);
        beamRenderer.SetPropertyBlock(block);
        beam.localScale = new Vector3(radius * 0.22f, 1f, radius * 0.22f);
        beam.Rotate(0f, 40f * Time.deltaTime, 0f, Space.World);

        bool warn = movesIn <= PartyMatch.HillWarning && hill.Next != hill.Center;
        nextRing.gameObject.SetActive(warn);
        if (warn)
        {
            if (hill.Next != nextPlacedAt)
            {
                Lay(nextRing, hill.Next, radius);
                nextPlacedAt = hill.Next;
            }
            // Blinks faster as the move nears.
            float blink = Mathf.PingPong(Time.time * Mathf.Lerp(6f, 2f, movesIn / PartyMatch.HillWarning), 1f);
            Paint(nextRing, new Color(1f, 1f, 1f, 0.3f + 0.6f * blink));
        }
    }

    // Lays a line in a circle on whatever ground is there, just above it.
    private static void Lay(LineRenderer line, Vector3 center, float r)
    {
        for (int i = 0; i < k_Segments; i++)
        {
            float angle = i * Mathf.PI * 2f / k_Segments;
            Vector3 point = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * r;
            float y = center.y;
            if (Physics.Raycast(point + Vector3.up * 2.5f, Vector3.down, out RaycastHit hit, 5f, k_RayMask, QueryTriggerInteraction.Ignore))
                y = hit.point.y;
            line.SetPosition(i, new Vector3(point.x, y + 0.12f, point.z));
        }
    }

    private static void Paint(LineRenderer line, Color color)
    {
        line.startColor = color;
        line.endColor = color;
    }

    private static Mesh s_Beam;

    private static Mesh BeamMesh()
    {
        if (s_Beam != null) return s_Beam;
        const int sides = 20;
        const float height = 28f;
        var vertices = new Vector3[(sides + 1) * 2];
        var colors = new Color[vertices.Length];
        var triangles = new int[sides * 6];
        for (int i = 0; i <= sides; i++)
        {
            float angle = i * Mathf.PI * 2f / sides;
            var around = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            vertices[i * 2] = around;
            vertices[i * 2 + 1] = around * 0.6f + Vector3.up * height;
            colors[i * 2] = Color.white;
            colors[i * 2 + 1] = new Color(1f, 1f, 1f, 0f);
            if (i == sides) continue;
            int t = i * 6, v = i * 2;
            triangles[t] = v;
            triangles[t + 1] = v + 1;
            triangles[t + 2] = v + 2;
            triangles[t + 3] = v + 2;
            triangles[t + 4] = v + 1;
            triangles[t + 5] = v + 3;
        }
        s_Beam = new Mesh { name = "HillBeam", vertices = vertices, colors = colors, triangles = triangles };
        s_Beam.RecalculateBounds();
        return s_Beam;
    }
}
