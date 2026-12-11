using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>Builds the simple meshes, materials and labels the party props are made of.</summary>
public static class PartyLook
{
    private static readonly int s_BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly int s_Color = Shader.PropertyToID("_Color");
    private static readonly int s_Emission = Shader.PropertyToID("_EmissionColor");
    private static MaterialPropertyBlock s_Block;
    private static Material s_RuntimeLit, s_RuntimeGlow;

    public static Material Lit
    {
        get
        {
            var assets = PartyAssets.Instance;
            if (assets != null && assets.litMaterial != null) return assets.litMaterial;
            if (s_RuntimeLit == null) s_RuntimeLit = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "PartyLitRuntime" };
            return s_RuntimeLit;
        }
    }

    public static Material Glow
    {
        get
        {
            var assets = PartyAssets.Instance;
            if (assets != null && assets.glowMaterial != null) return assets.glowMaterial;
            if (s_RuntimeGlow == null)
            {
                s_RuntimeGlow = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "PartyGlowRuntime" };
                s_RuntimeGlow.EnableKeyword("_EMISSION");
                s_RuntimeGlow.SetColor(s_Emission, Color.white);
            }
            return s_RuntimeGlow;
        }
    }

    public static Material Transparent => PartyFx.TransparentMaterial;

    public static void Paint(Renderer renderer, Color color, Color emission = default)
    {
        if (renderer == null) return;
        if (s_Block == null) s_Block = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(s_Block);
        s_Block.SetColor(s_BaseColor, color);
        s_Block.SetColor(s_Color, color);
        s_Block.SetColor(s_Emission, emission);
        renderer.SetPropertyBlock(s_Block);
    }

    public static GameObject Primitive(PrimitiveType type, Transform parent, Vector3 localPosition, Vector3 localScale,
        Material material, Color color, Color emission = default, bool keepCollider = false)
    {
        var go = GameObject.CreatePrimitive(type);
        if (!keepCollider) Object.Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        go.transform.localScale = localScale;
        var renderer = go.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = material == Glow || material == Transparent ? ShadowCastingMode.Off : ShadowCastingMode.On;
        Paint(renderer, color, emission);
        return go;
    }

    /// <summary>World text that always faces the camera.</summary>
    public static TextMeshPro Label(Transform parent, Vector3 localPosition, string text, Color color, float size)
    {
        var go = new GameObject("Label");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        var label = go.AddComponent<TextMeshPro>();
        if (PartyAssets.Instance != null && PartyAssets.Instance.font != null) label.font = PartyAssets.Instance.font;
        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = TextAlignmentOptions.Center;
        label.fontStyle = FontStyles.Bold;
        label.outlineWidth = 0.25f;
        label.outlineColor = new Color32(0, 0, 0, 200);
        label.rectTransform.sizeDelta = new Vector2(6f, 2f);
        go.AddComponent<Billboard>();
        return label;
    }

    public static LineRenderer Rope(Transform parent, float width, Color color)
    {
        var go = new GameObject("RopeLine");
        go.transform.SetParent(parent, false);
        var line = go.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.widthMultiplier = width;
        line.numCapVertices = 2;
        line.sharedMaterial = Lit;
        line.shadowCastingMode = ShadowCastingMode.On;
        Paint(line, color);
        return line;
    }

    public static Light PointLight(Transform parent, Vector3 localPosition, Color color, float range, float intensity)
    {
        var go = new GameObject("Light");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosition;
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = color;
        light.range = range;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
        return light;
    }

    public sealed class Billboard : MonoBehaviour
    {
        private void LateUpdate()
        {
            var camera = Camera.main;
            if (camera == null) return;
            transform.rotation = Quaternion.LookRotation(transform.position - camera.transform.position, camera.transform.up);
        }
    }
}
