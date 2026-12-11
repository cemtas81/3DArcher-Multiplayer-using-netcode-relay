using UnityEngine;

/// <summary>
/// The picture of the arena behind the title and the lobby, drifting slowly, with the left side and the
/// bottom darkened so words stay readable. The picture is Resources/Shell/Backdrop; without it the
/// screen is plain night blue.
/// </summary>
public class ShellBackdrop : MonoBehaviour
{
    private RectTransform view;

    /// <summary>Fills <paramref name="parent"/> with the backdrop. <paramref name="dim"/> darkens all of it (0 = none).</summary>
    public static ShellBackdrop Create(Transform parent, float dim)
    {
        var root = ShellUI.Rect(parent, "Backdrop").Stretch();
        var backdrop = root.gameObject.AddComponent<ShellBackdrop>();
        var clip = root.gameObject.AddComponent<UnityEngine.UI.RectMask2D>();
        clip.enabled = true;

        var picture = Resources.Load<Texture2D>("Shell/Backdrop");
        var view = ShellUI.Rect(root, "Picture").Stretch();
        if (picture != null)
        {
            var image = view.gameObject.AddComponent<UnityEngine.UI.RawImage>();
            image.texture = picture;
            image.raycastTarget = false;
            // Fill the screen whatever its shape, cropping the picture rather than stretching it.
            var fitter = view.gameObject.AddComponent<UnityEngine.UI.AspectRatioFitter>();
            fitter.aspectMode = UnityEngine.UI.AspectRatioFitter.AspectMode.EnvelopeParent;
            fitter.aspectRatio = (float)picture.width / picture.height;
        }
        else
        {
            var plain = view.gameObject.AddComponent<UnityEngine.UI.Image>();
            plain.color = new Color(0.05f, 0.07f, 0.14f);
            plain.raycastTarget = false;
        }
        backdrop.view = view;

        if (dim > 0f)
        {
            var veil = ShellUI.Panel(root, "Dim", new Color(0.02f, 0.03f, 0.08f, dim), false);
            veil.rectTransform.Stretch();
        }

        var side = ShellUI.Rect(root, "Shade");
        side.anchorMin = Vector2.zero;
        side.anchorMax = new Vector2(0f, 1f);
        side.pivot = new Vector2(0f, 0.5f);
        side.sizeDelta = new Vector2(1250f, 0f);
        var shade = side.gameObject.AddComponent<UnityEngine.UI.RawImage>();
        shade.texture = Ramp(horizontal: true);
        shade.color = new Color(0.02f, 0.03f, 0.08f, 0.92f);
        shade.raycastTarget = false;

        var bottom = ShellUI.Rect(root, "Floor");
        bottom.anchorMin = Vector2.zero;
        bottom.anchorMax = new Vector2(1f, 0f);
        bottom.pivot = new Vector2(0.5f, 0f);
        bottom.sizeDelta = new Vector2(0f, 220f);
        var floor = bottom.gameObject.AddComponent<UnityEngine.UI.RawImage>();
        floor.texture = Ramp(horizontal: false);
        floor.color = new Color(0.02f, 0.03f, 0.08f, 0.85f);
        floor.raycastTarget = false;
        return backdrop;
    }

    private void Update()
    {
        // A slow drift, so the arena feels alive.
        if (view == null) return;
        float drift = Time.unscaledTime * 0.05f;
        view.localScale = Vector3.one * (1.08f + Mathf.Sin(drift) * 0.03f);
        view.anchoredPosition = new Vector2(Mathf.Sin(drift * 0.7f) * 30f, Mathf.Cos(drift * 0.5f) * 12f);
    }

    private static Texture2D s_RampH, s_RampV;

    /// <summary>Opaque at the left (or bottom), clear at the right (or top), eased.</summary>
    private static Texture2D Ramp(bool horizontal)
    {
        var cached = horizontal ? s_RampH : s_RampV;
        if (cached != null) return cached;
        const int size = 256;
        var texture = new Texture2D(horizontal ? size : 1, horizontal ? 1 : size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "ShellRamp" };
        for (int i = 0; i < size; i++)
        {
            float alpha = Mathf.SmoothStep(1f, 0f, i / (size - 1f));
            texture.SetPixel(horizontal ? i : 0, horizontal ? 0 : i, new Color(1f, 1f, 1f, alpha));
        }
        texture.Apply(false, true);
        if (horizontal) s_RampH = texture; else s_RampV = texture;
        return texture;
    }
}
