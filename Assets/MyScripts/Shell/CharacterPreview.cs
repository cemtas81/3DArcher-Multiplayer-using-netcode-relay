using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

/// <summary>
/// A live picture of one archer for the menus: a copy of the character's model (its look and animation only,
/// none of its game scripts) standing far below the world, filmed by its own camera into the RawImage this
/// sits on. The stage goes away with the image.
/// </summary>
[RequireComponent(typeof(RawImage))]
public class CharacterPreview : MonoBehaviour
{
    public const int Layer = 30; // unused by the game; only the preview cameras look at it

    private static int s_NextStage;

    private GameObject stage;
    private Transform model;
    private Camera filmer;
    private RenderTexture texture;
    private int shown = -1;
    private const float k_RestYaw = 20f; // the model faces +z, the camera: a slight turn shows its shape
    private float yaw = k_RestYaw;
    private int frameIn; // frames left before the camera fits itself to the posed model

    /// <summary>Turns slowly when true, otherwise faces the camera at a slight angle.</summary>
    public bool Spin = true;

    /// <summary>Puts a preview of <paramref name="model"/> on a new RawImage under <paramref name="parent"/>.</summary>
    public static CharacterPreview Create(Transform parent, string name, int model, Vector2 size, Color background)
    {
        var rect = ShellUI.Rect(parent, name);
        rect.sizeDelta = size;
        var image = rect.gameObject.AddComponent<RawImage>();
        image.raycastTarget = false;
        var preview = rect.gameObject.AddComponent<CharacterPreview>();
        preview.Build(size, background);
        preview.Show(model);
        return preview;
    }

    private void Build(Vector2 size, Color background)
    {
        // Each stage stands apart from the others, so no camera sees two of them.
        Vector3 at = new Vector3(400f + (s_NextStage++ % 64) * 30f, -3000f, 0f);
        stage = new GameObject("CharacterPreviewStage");
        stage.transform.position = at;
        DontDestroyOnLoad(stage); // it is destroyed with its image, which may live in a kept canvas

        float scale = 2f; // sharper than the canvas pixels at 1080p
        texture = new RenderTexture(Mathf.RoundToInt(size.x * scale), Mathf.RoundToInt(size.y * scale), 24, RenderTextureFormat.ARGB32)
        {
            antiAliasing = 4,
            name = "CharacterPreview",
        };
        GetComponent<RawImage>().texture = texture;

        var cameraObject = new GameObject("Camera");
        cameraObject.transform.SetParent(stage.transform, false);
        float aspect = size.x / Mathf.Max(1f, size.y);
        cameraObject.transform.localPosition = new Vector3(0f, 1.05f, aspect < 0.9f ? 4.6f : 5.4f);
        cameraObject.transform.LookAt(at + new Vector3(0f, 0.92f, 0f));
        filmer = cameraObject.AddComponent<Camera>();
        filmer.fieldOfView = 26f;
        filmer.nearClipPlane = 0.1f;
        filmer.farClipPlane = 20f;
        filmer.cullingMask = 1 << Layer;
        filmer.clearFlags = CameraClearFlags.SolidColor;
        filmer.backgroundColor = background;
        filmer.targetTexture = texture;
        filmer.allowHDR = false; // an HDR buffer has no alpha, and the title shows the archer on a see-through background
        var data = cameraObject.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = false;
        data.renderShadows = false;

        // A warm key from the front-left and a cool rim from behind, so the shape reads on any background.
        AddLight(stage.transform, new Vector3(-1.6f, 2.4f, 2.4f), new Color(1f, 0.93f, 0.82f), 6f);
        AddLight(stage.transform, new Vector3(1.4f, 2.2f, -1.8f), new Color(0.6f, 0.78f, 1f), 4f);
    }

    private static void AddLight(Transform parent, Vector3 local, Color color, float intensity)
    {
        var go = new GameObject("Light");
        go.transform.SetParent(parent, false);
        go.transform.localPosition = local;
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.range = 7f;
        light.color = color;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
    }

    /// <summary>Shows another archer on the same stage.</summary>
    public void Show(int modelIndex)
    {
        modelIndex = Characters.Clamp(modelIndex);
        if (modelIndex == shown && model != null) return;
        shown = modelIndex;
        if (model != null) Destroy(model.gameObject);
        model = MakeModel(modelIndex, stage.transform);
        frameIn = 3;
    }

    // Points the camera at the model's middle from far enough that all of it shows, with a little room.
    private void Frame()
    {
        bool any = false;
        var bounds = new Bounds();
        foreach (var renderer in model.GetComponentsInChildren<Renderer>())
        {
            if (!any) bounds = renderer.bounds;
            else bounds.Encapsulate(renderer.bounds);
            any = true;
        }
        if (!any) return;
        float halfFov = filmer.fieldOfView * 0.5f * Mathf.Deg2Rad;
        float halfWidthFov = Mathf.Atan(Mathf.Tan(halfFov) * filmer.aspect);
        // The height decides; a wide bow may poke out a little rather than shrink the archer.
        float byHeight = bounds.size.y * 0.5f / 0.92f / Mathf.Tan(halfFov);
        float byWidth = Mathf.Max(bounds.size.x, bounds.size.z) * 0.5f / 0.92f / Mathf.Tan(halfWidthFov);
        float distance = Mathf.Min(Mathf.Max(byHeight, byWidth), byHeight * 1.15f) + bounds.extents.z;
        Vector3 center = bounds.center;
        filmer.transform.position = new Vector3(center.x, center.y + bounds.size.y * 0.04f, center.z + distance);
        filmer.transform.LookAt(center);
    }

    // Copies the whole character, then strips it down to what is drawn and animated: the animation clips are
    // bound to the full hierarchy, so the model alone would stand in a T-pose.
    private static Transform MakeModel(int index, Transform stage)
    {
        var prefab = Characters.Prefab(index);
        if (prefab == null) return null;

        // Copied under an inactive holder, nothing in it wakes up before it is stripped.
        var holder = new GameObject("Model");
        holder.SetActive(false);
        holder.transform.SetParent(stage, false);
        var copy = Instantiate(prefab, holder.transform);
        copy.transform.localPosition = Vector3.zero;
        copy.transform.localRotation = Quaternion.identity;

        // Only the child with the body stays (no aim line, camera root or shot points).
        var extras = new List<GameObject>();
        foreach (Transform child in copy.transform)
            if (child.GetComponentInChildren<SkinnedMeshRenderer>(true) == null) extras.Add(child.gameObject);
        foreach (var extra in extras) DestroyImmediate(extra);
        Strip(copy);
        SetLayer(copy.transform, Layer);

        var animator = copy.GetComponent<Animator>();
        if (animator != null)
        {
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.updateMode = AnimatorUpdateMode.UnscaledTime; // still moves while a menu pauses time
        }
        foreach (var renderer in copy.GetComponentsInChildren<Renderer>(true))
        {
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            if (renderer is SkinnedMeshRenderer skinned) skinned.updateWhenOffscreen = true;
        }

        holder.SetActive(true);
        if (animator != null)
            foreach (var parameter in animator.parameters)
                if (parameter.name == "Grounded" && parameter.type == AnimatorControllerParameterType.Bool) animator.SetBool(parameter.nameHash, true);
        return holder.transform;
    }

    private static readonly HashSet<Type> s_Keep = new HashSet<Type> { typeof(Transform), typeof(MeshFilter), typeof(LODGroup) };

    // Everything but drawing and the root animator goes, each part only after whatever needs it, so Unity
    // never refuses a removal.
    private static void Strip(GameObject copy)
    {
        foreach (var system in copy.GetComponentsInChildren<ParticleSystem>(true)) DestroyImmediate(system.gameObject);
        var rootAnimator = copy.GetComponent<Animator>();
        var left = new List<Component>();
        foreach (var component in copy.GetComponentsInChildren<Component>(true))
        {
            if (component == null || component == rootAnimator || s_Keep.Contains(component.GetType())) continue;
            if (component is Renderer && !(component is LineRenderer) && !(component is TrailRenderer)) continue;
            left.Add(component);
        }

        for (int pass = 0; pass < 12 && left.Count > 0; pass++)
        {
            for (int i = left.Count - 1; i >= 0; i--)
            {
                var component = left[i];
                if (component == null)
                {
                    left.RemoveAt(i);
                    continue;
                }
                if (Needed(component, left)) continue;
                DestroyImmediate(component);
                left.RemoveAt(i);
            }
        }
    }

    // True when another component still on the same object requires this one's type.
    private static bool Needed(Component component, List<Component> left)
    {
        var type = component.GetType();
        foreach (var other in left)
        {
            if (other == null || other == component || other.gameObject != component.gameObject) continue;
            foreach (RequireComponent require in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                foreach (var needed in new[] { require.m_Type0, require.m_Type1, require.m_Type2 })
                    if (needed != null && needed.IsAssignableFrom(type)) return true;
        }
        return false;
    }

    private static void SetLayer(Transform root, int layer)
    {
        root.gameObject.layer = layer;
        foreach (Transform child in root) SetLayer(child, layer);
    }

    private void LateUpdate()
    {
        if (model == null) return;
        if (frameIn > 0 && --frameIn == 0) Frame();
        yaw = Spin ? yaw + Time.unscaledDeltaTime * 35f : Mathf.LerpAngle(yaw, k_RestYaw, 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
        model.localRotation = Quaternion.Euler(0f, yaw, 0f);
    }

    private void OnDestroy()
    {
        if (stage != null) Destroy(stage);
        if (texture != null)
        {
            texture.Release();
            Destroy(texture);
        }
    }
}
