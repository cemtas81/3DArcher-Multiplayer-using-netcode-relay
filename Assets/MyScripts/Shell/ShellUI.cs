using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;

/// <summary>
/// The look of the menus, in one place: palette, type sizes, the rounded shape, and builders for
/// panels, words, buttons, sliders and choice rows. Direction: dark night-blue cards with a warm gold
/// accent, the same family as the match HUD, chunky and friendly for a party game.
/// </summary>
public static class ShellUI
{
    // Palette
    public static readonly Color Dim = new Color(0.01f, 0.02f, 0.05f, 0.72f);
    public static readonly Color CardFill = new Color(0.06f, 0.075f, 0.14f, 0.97f);
    public static readonly Color CardEdge = new Color(0.22f, 0.26f, 0.42f, 1f);
    public static readonly Color Control = new Color(0.13f, 0.155f, 0.26f, 1f);
    public static readonly Color ControlLit = new Color(0.22f, 0.26f, 0.42f, 1f);
    public static readonly Color Accent = new Color(1f, 0.78f, 0.23f);
    public static readonly Color AccentLit = new Color(1f, 0.87f, 0.45f);
    public static readonly Color OnAccent = new Color(0.17f, 0.1f, 0f);
    public static readonly Color Sky = new Color(0.45f, 0.85f, 1f);
    public static readonly Color Danger = new Color(0.86f, 0.27f, 0.22f);
    public static readonly Color DangerLit = new Color(1f, 0.4f, 0.33f);
    public static readonly Color RowIdle = new Color(0.085f, 0.1f, 0.175f, 1f);
    public static readonly Color RowLit = new Color(0.16f, 0.19f, 0.32f, 1f);
    public static readonly Color TextMain = Color.white;
    public static readonly Color TextDim = new Color(0.8f, 0.84f, 0.95f, 0.75f);
    public static readonly Color TextFaint = new Color(0.8f, 0.84f, 0.95f, 0.45f);

    // Type sizes at 1920x1080
    public const float Caption = 20f;
    public const float Body = 26f;
    public const float Label = 30f;
    public const float Heading = 52f;

    public enum Style { Primary, Secondary, Danger }

    private static Sprite s_Rounded, s_Triangle;
    private static TMP_FontAsset s_Font;

    public static TMP_FontAsset Font
    {
        get
        {
            if (s_Font == null)
                s_Font = PartyAssets.Instance != null && PartyAssets.Instance.font != null ? PartyAssets.Instance.font : TMP_Settings.defaultFontAsset;
            return s_Font;
        }
    }

    // ---------------------------------------------------------------- canvas and layout

    public static RectTransform Canvas(GameObject host, int order)
    {
        var canvas = host.AddComponent<UnityEngine.Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = order;
        var scaler = host.AddComponent<UnityEngine.UI.CanvasScaler>();
        scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        host.AddComponent<UnityEngine.UI.GraphicRaycaster>();
        return (RectTransform)host.transform;
    }

    public static RectTransform Rect(Transform parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.layer = 5; // UI
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    /// <summary>Anchors, pivot, position and size in one call; anchor and pivot are the same point.</summary>
    public static RectTransform Place(this RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        return rect;
    }

    public static RectTransform Stretch(this RectTransform rect, float inset = 0f)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = new Vector2(inset, inset);
        rect.offsetMax = new Vector2(-inset, -inset);
        return rect;
    }

    public static UnityEngine.UI.Image Panel(Transform parent, string name, Color color, bool rounded = true)
    {
        var image = Rect(parent, name).gameObject.AddComponent<UnityEngine.UI.Image>();
        image.color = color;
        if (rounded)
        {
            image.sprite = Rounded;
            image.type = UnityEngine.UI.Image.Type.Sliced;
        }
        image.raycastTarget = false;
        return image;
    }

    /// <summary>A card: a rounded panel with a thin lighter edge and a soft shadow under it.</summary>
    public static RectTransform Card(Transform parent, string name, Vector2 size)
    {
        var shadow = Panel(parent, name + "Shadow", new Color(0f, 0f, 0f, 0.45f));
        shadow.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, -10f), size + new Vector2(16f, 16f));
        var edge = Panel(parent, name, CardEdge);
        edge.rectTransform.Place(new Vector2(0.5f, 0.5f), Vector2.zero, size + new Vector2(4f, 4f));
        edge.raycastTarget = true; // clicks on the card do not reach the game
        var body = Panel(edge.transform, "Body", CardFill);
        body.rectTransform.Stretch(2f);
        shadow.transform.SetParent(edge.transform, true);
        shadow.transform.SetAsFirstSibling();
        return edge.rectTransform;
    }

    public static TextMeshProUGUI Text(Transform parent, string name, string text, float size, Color color, TextAlignmentOptions alignment = TextAlignmentOptions.Center)
    {
        var label = Rect(parent, name).gameObject.AddComponent<TextMeshProUGUI>();
        if (Font != null) label.font = Font;
        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.overflowMode = TextOverflowModes.Overflow;
        label.raycastTarget = false;
        return label;
    }

    // ---------------------------------------------------------------- controls

    public static ShellButton Button(Transform parent, string name, string label, Style style, Vector2 size, UnityAction onClick)
    {
        var rect = Rect(parent, name);
        rect.sizeDelta = size;

        var ring = Panel(rect, "Ring", style == Style.Danger ? DangerLit : AccentLit);
        ring.rectTransform.Stretch(-4f);
        var back = Panel(rect, "Back", Color.white);
        back.rectTransform.Stretch();
        back.raycastTarget = true;

        var text = Text(rect, "Label", label, Label, Color.white);
        text.rectTransform.Stretch();
        text.fontStyle = FontStyles.Bold;
        text.characterSpacing = 4f;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.enableAutoSizing = true;
        text.fontSizeMin = Caption;
        text.fontSizeMax = Label;
        text.margin = new Vector4(16f, 0f, 16f, 0f);

        var button = rect.gameObject.AddComponent<UnityEngine.UI.Button>();
        button.targetGraphic = back;
        button.transition = UnityEngine.UI.Selectable.Transition.None;
        button.onClick.AddListener(onClick);

        var look = rect.gameObject.AddComponent<ShellButton>();
        look.Init(back, ring, text, style);
        return look;
    }

    /// <summary>A labelled row with a slider from 0 to 100 percent.</summary>
    public static UnityEngine.UI.Slider SliderRow(Transform parent, string label, float value, Action<float> changed, out ShellRow row)
    {
        row = Row(parent, label);
        var area = Rect(row.transform, "Slider").Place(new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(460f, 40f));

        var track = Panel(area, "Track", new Color(0f, 0f, 0f, 0.45f));
        track.rectTransform.anchorMin = new Vector2(0f, 0.5f);
        track.rectTransform.anchorMax = new Vector2(1f, 0.5f);
        track.rectTransform.sizeDelta = new Vector2(-140f, 14f);
        track.rectTransform.anchoredPosition = new Vector2(-70f, 0f);

        var fillArea = Rect(track.transform, "FillArea").Stretch();
        var fill = Panel(fillArea, "Fill", Accent);
        fill.rectTransform.anchorMin = Vector2.zero;
        fill.rectTransform.anchorMax = new Vector2(0f, 1f);
        fill.rectTransform.sizeDelta = Vector2.zero;

        var handleArea = Rect(track.transform, "HandleArea").Stretch();
        var handle = Panel(handleArea, "Handle", Color.white);
        handle.rectTransform.sizeDelta = new Vector2(30f, 30f);
        handle.raycastTarget = true;

        var readout = Text(area, "Value", "", Label, TextMain, TextAlignmentOptions.Right);
        readout.rectTransform.Place(new Vector2(1f, 0.5f), Vector2.zero, new Vector2(124f, 40f));
        readout.fontStyle = FontStyles.Bold;
        readout.textWrappingMode = TextWrappingModes.NoWrap;

        var slider = area.gameObject.AddComponent<UnityEngine.UI.Slider>();
        slider.fillRect = fill.rectTransform;
        slider.handleRect = handle.rectTransform;
        slider.targetGraphic = handle;
        slider.transition = UnityEngine.UI.Selectable.Transition.None;
        slider.minValue = 0f;
        slider.maxValue = 100f;
        slider.wholeNumbers = true;
        slider.SetValueWithoutNotify(Mathf.Round(value * 100f));
        readout.text = Mathf.RoundToInt(slider.value) + "%";
        slider.onValueChanged.AddListener(v =>
        {
            readout.text = Mathf.RoundToInt(v) + "%";
            changed(v / 100f);
        });
        row.Watch(slider);
        return slider;
    }

    /// <summary>A labelled row whose value steps through a list with the arrows, a click, or left and right.</summary>
    public static ShellChoice ChoiceRow(Transform parent, string label, IList<string> options, int index, Action<int> changed, out ShellRow row)
    {
        row = Row(parent, label);
        var area = Rect(row.transform, "Choice").Place(new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(460f, 48f));
        var back = Panel(area, "Back", new Color(0f, 0f, 0f, 0.35f));
        back.rectTransform.Stretch();
        back.raycastTarget = true;

        var value = Text(area, "Value", "", Label, TextMain);
        value.rectTransform.Stretch();
        value.fontStyle = FontStyles.Bold;
        value.textWrappingMode = TextWrappingModes.NoWrap;
        value.enableAutoSizing = true;
        value.fontSizeMin = Caption;
        value.fontSizeMax = Label;
        value.margin = new Vector4(56f, 0f, 56f, 0f);

        var left = Arrow(area, "Left", new Vector2(0f, 0.5f), 90f);
        var right = Arrow(area, "Right", new Vector2(1f, 0.5f), -90f);

        var choice = area.gameObject.AddComponent<ShellChoice>();
        choice.targetGraphic = back;
        choice.transition = UnityEngine.UI.Selectable.Transition.None;
        choice.Init(options, index, value, left, right, changed);
        row.Watch(choice);
        return choice;
    }

    private static UnityEngine.UI.Button Arrow(Transform parent, string name, Vector2 anchor, float angle)
    {
        var rect = Rect(parent, name).Place(anchor, new Vector2(anchor.x < 0.5f ? 6f : -6f, 0f), new Vector2(44f, 44f));
        var hit = rect.gameObject.AddComponent<UnityEngine.UI.Image>();
        hit.color = Color.clear;
        var icon = Panel(rect, "Icon", Accent, false);
        icon.sprite = Triangle;
        icon.rectTransform.Place(new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(22f, 22f));
        icon.rectTransform.localRotation = Quaternion.Euler(0f, 0f, angle);
        var button = rect.gameObject.AddComponent<UnityEngine.UI.Button>();
        button.targetGraphic = icon;
        button.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
        var colors = button.colors;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f);
        colors.pressedColor = new Color(0.7f, 0.7f, 0.7f);
        button.colors = colors;
        return button;
    }

    private static ShellRow Row(Transform parent, string label)
    {
        var back = Panel(parent, label, RowIdle);
        back.rectTransform.sizeDelta = new Vector2(0f, 68f);
        var bar = Panel(back.transform, "Bar", Accent);
        bar.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(6f, 40f));
        var text = Text(back.transform, "Label", label, Body, TextDim, TextAlignmentOptions.Left);
        text.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(28f, 0f), new Vector2(420f, 60f));
        text.textWrappingMode = TextWrappingModes.NoWrap;
        var row = back.gameObject.AddComponent<ShellRow>();
        row.Init(back, bar, text);
        return row;
    }

    // ---------------------------------------------------------------- shapes

    public static Sprite Rounded
    {
        get
        {
            if (s_Rounded != null) return s_Rounded;
            const int size = 64;
            const float radius = 16f;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "ShellRounded" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = x + 0.5f, py = y + 0.5f;
                float cx = Mathf.Clamp(px, radius, size - radius), cy = Mathf.Clamp(py, radius, size - radius);
                float distance = Mathf.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(radius - distance + 0.5f) * 255f));
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            float border = radius + 2f;
            s_Rounded = Sprite.Create(texture, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(border, border, border, border));
            return s_Rounded;
        }
    }

    /// <summary>A triangle pointing up, for arrows; rotate it to point elsewhere.</summary>
    public static Sprite Triangle
    {
        get
        {
            if (s_Triangle != null) return s_Triangle;
            const int size = 48;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "ShellTriangle" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float px = (x + 0.5f) / size, py = (y + 0.5f) / size;
                float halfWidth = 0.5f * (1f - py); // apex at the top
                float inside = Mathf.Min(halfWidth - Mathf.Abs(px - 0.5f), py - 0.08f, 0.94f - py);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(inside * size + 0.5f) * 255f));
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            s_Triangle = Sprite.Create(texture, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            return s_Triangle;
        }
    }

    // ---------------------------------------------------------------- sound hooks

    /// <summary>Called when a control is pointed at or picked; plays a soft tick. Swap in a real UI sound here.</summary>
    public static void HoverSound() => PartyAudio.Play(PartyAudio.Sound.UiHover, null, 0.35f);

    /// <summary>Called when a control is pressed.</summary>
    public static void ClickSound() => PartyAudio.Play(PartyAudio.Sound.UiClick, null, 0.6f);

    public static float Ease(float sharpness) => 1f - Mathf.Exp(-sharpness * Time.unscaledDeltaTime);
}

/// <summary>A menu button's look: it lifts and glows while pointed at or picked with the keys, and dips when pressed.</summary>
public class ShellButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler, IPointerDownHandler, IPointerUpHandler, ISubmitHandler
{
    private UnityEngine.UI.Image back, ring;
    private TextMeshProUGUI label;
    private Color normal, lit, text, textLit;
    private bool pointed, selected, pressed;
    private float glow;

    public UnityEngine.UI.Button Button { get; private set; }
    public TextMeshProUGUI Label => label;

    public void Init(UnityEngine.UI.Image back, UnityEngine.UI.Image ring, TextMeshProUGUI label, ShellUI.Style style)
    {
        this.back = back;
        this.ring = ring;
        this.label = label;
        Button = GetComponent<UnityEngine.UI.Button>();
        Button.onClick.AddListener(ShellUI.ClickSound);
        switch (style)
        {
            case ShellUI.Style.Primary:
                normal = ShellUI.Accent; lit = ShellUI.AccentLit; text = textLit = ShellUI.OnAccent;
                break;
            case ShellUI.Style.Danger:
                normal = ShellUI.Control; lit = ShellUI.Danger; text = new Color(1f, 0.75f, 0.7f); textLit = Color.white;
                break;
            default:
                normal = ShellUI.Control; lit = ShellUI.ControlLit; text = new Color(0.9f, 0.92f, 1f); textLit = Color.white;
                break;
        }
        Apply(1f);
    }

    private void OnDisable()
    {
        pointed = pressed = false;
        glow = 0f;
        transform.localScale = Vector3.one;
    }

    private void Update() => Apply(ShellUI.Ease(14f));

    private void Apply(float blend)
    {
        if (back == null) return;
        bool on = (pointed || selected) && Button.interactable;
        glow = Mathf.Lerp(glow, on ? 1f : 0f, blend);
        back.color = Color.Lerp(normal, lit, glow);
        label.color = Color.Lerp(text, textLit, glow);
        var ringColor = ring.color;
        ringColor.a = glow;
        ring.color = ringColor;
        float scale = pressed ? 0.96f : 1f + glow * 0.04f;
        transform.localScale = Vector3.Lerp(transform.localScale, Vector3.one * scale, blend);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        pointed = true;
        // The mouse and the keys share one highlight, as in most games.
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != gameObject) EventSystem.current.SetSelectedGameObject(gameObject);
    }

    public void OnPointerExit(PointerEventData eventData) { pointed = false; pressed = false; }
    public void OnSelect(BaseEventData eventData) { if (!selected) ShellUI.HoverSound(); selected = true; }
    public void OnDeselect(BaseEventData eventData) => selected = false;
    public void OnPointerDown(PointerEventData eventData) => pressed = true;
    public void OnPointerUp(PointerEventData eventData) => pressed = false;
    public void OnSubmit(BaseEventData eventData) => transform.localScale = Vector3.one * 0.95f;
}

/// <summary>A settings row: lights up while its control is pointed at or picked with the keys.</summary>
public class ShellRow : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    private UnityEngine.UI.Image back, bar;
    private TextMeshProUGUI label;
    private UnityEngine.UI.Selectable control;
    private bool pointed;
    private float glow;

    public void Init(UnityEngine.UI.Image back, UnityEngine.UI.Image bar, TextMeshProUGUI label)
    {
        this.back = back;
        this.bar = bar;
        this.label = label;
        back.raycastTarget = true;
        Apply(1f);
    }

    public void Watch(UnityEngine.UI.Selectable selectable) => control = selectable;

    public void OnPointerEnter(PointerEventData eventData)
    {
        pointed = true;
        if (control != null && EventSystem.current != null && EventSystem.current.currentSelectedGameObject != control.gameObject)
            EventSystem.current.SetSelectedGameObject(control.gameObject);
    }

    public void OnPointerExit(PointerEventData eventData) => pointed = false;

    private void Update() => Apply(ShellUI.Ease(14f));

    private void Apply(float blend)
    {
        bool picked = control != null && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == control.gameObject;
        glow = Mathf.Lerp(glow, picked ? 1f : pointed ? 0.5f : 0f, blend);
        back.color = Color.Lerp(ShellUI.RowIdle, ShellUI.RowLit, glow);
        var barColor = bar.color;
        barColor.a = glow;
        bar.color = barColor;
        label.color = Color.Lerp(ShellUI.TextDim, ShellUI.TextMain, glow);
    }
}

/// <summary>Steps through a list of values: the arrows, a click on the value, or left and right on the keys.</summary>
public class ShellChoice : UnityEngine.UI.Selectable, IPointerClickHandler, ISubmitHandler
{
    private IList<string> options;
    private TextMeshProUGUI value;
    private Action<int> changed;

    public int Index { get; private set; }

    public void Init(IList<string> options, int index, TextMeshProUGUI value, UnityEngine.UI.Button left, UnityEngine.UI.Button right, Action<int> changed)
    {
        this.options = options;
        this.value = value;
        this.changed = changed;
        Index = Mathf.Clamp(index, 0, Mathf.Max(0, options.Count - 1));
        left.onClick.AddListener(() => Step(-1));
        right.onClick.AddListener(() => Step(1));
        Show();
    }

    public void Step(int direction)
    {
        if (options == null || options.Count < 2) return;
        Index = (Index + direction + options.Count) % options.Count;
        Show();
        ShellUI.ClickSound();
        changed?.Invoke(Index);
    }

    private void Show() => value.text = options != null && options.Count > 0 ? options[Index] : "";

    public override void OnMove(AxisEventData eventData)
    {
        if (eventData.moveDir == MoveDirection.Left) { Step(-1); return; }
        if (eventData.moveDir == MoveDirection.Right) { Step(1); return; }
        base.OnMove(eventData);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Left) Step(1);
    }

    public void OnSubmit(BaseEventData eventData) => Step(1);

    public override void OnSelect(BaseEventData eventData)
    {
        base.OnSelect(eventData);
        ShellUI.HoverSound();
    }
}
