using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// The first screen: the game's name over a view of the arena, with Play, Practice, Settings and Quit.
/// Play signs the player in and opens the match list (online and bot matches; bot matches only when offline);
/// Practice starts the solo tutorial against target dummies.
/// </summary>
public class TitleScreen : MonoBehaviour
{
    [SerializeField, Tooltip("The game's name, as the title shows it.")] private string gameTitle = "3D ARCHER";

    private static readonly string[] s_Tips =
    {
        "Tip: pull with right click for an arcing shot over cover.",
        "Tip: shoot balloons for power-ups; the rarer ones are smaller.",
        "Tip: a headshot does five times the damage.",
        "Tip: shoot the red barrels when someone is near.",
    };

    private RectTransform canvas;
    private readonly List<(RectTransform rect, CanvasGroup group, Vector2 home, float delay)> entrance = new List<(RectTransform, CanvasGroup, Vector2, float)>();
    private readonly List<ShellButton> buttons = new List<ShellButton>();
    private TextMeshProUGUI tip, subtitle, version;
    private int tipIndex;
    private float shownAt, tipShownAt, signInStarted = -1f;

    private CharacterPreview hero;
    private TextMeshProUGUI heroName;

    private void Start()
    {
        Build();
        Loc.Changed += Rebuild;
        GameSettings.Changed += ShowHero;
    }

    private void OnDestroy()
    {
        Loc.Changed -= Rebuild;
        GameSettings.Changed -= ShowHero;
    }

    private void ShowHero()
    {
        if (hero == null) return;
        hero.Show(GameSettings.Character);
        heroName.text = Characters.Name(GameSettings.Character).ToUpperInvariant();
    }

    private void Rebuild()
    {
        foreach (Transform child in transform) Destroy(child.gameObject);
        if (canvas != null && canvas.gameObject != gameObject) Destroy(canvas.gameObject);
        entrance.Clear();
        buttons.Clear();
        Build(animate: false);
    }

    private void Build(bool animate = true)
    {
        var host = new GameObject("TitleCanvas");
        host.transform.SetParent(transform, false);
        canvas = ShellUI.Canvas(host, 10);

        ShellBackdrop.Create(canvas, 0f);

        // Name.
        subtitle = ShellUI.Text(canvas, "Subtitle", Loc.T("PARTY ARENA"), 34f, ShellUI.Sky, TextAlignmentOptions.Left);
        subtitle.fontStyle = FontStyles.Bold;
        subtitle.characterSpacing = 22f;
        Enter(subtitle.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(150f, 300f), new Vector2(900f, 50f)), 0.05f);

        var title = ShellUI.Text(canvas, "Title", gameTitle, 150f, ShellUI.Accent, TextAlignmentOptions.Left);
        title.fontStyle = FontStyles.Bold;
        title.textWrappingMode = TextWrappingModes.NoWrap;
        title.enableAutoSizing = true;
        title.fontSizeMin = 80f;
        title.fontSizeMax = 150f;
        title.outlineWidth = 0.12f;
        title.outlineColor = new Color32(40, 22, 0, 255);
        title.fontMaterial.EnableKeyword("UNDERLAY_ON");
        title.fontMaterial.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, 0.6f));
        title.fontMaterial.SetFloat("_UnderlayOffsetY", -0.6f);
        title.fontMaterial.SetFloat("_UnderlaySoftness", 0.4f);
        Enter(title.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(140f, 190f), new Vector2(1100f, 170f)), 0f);

        // Choices.
        AddButton("Play", "PLAY", ShellUI.Style.Primary, new Vector2(520f, 88f), new Vector2(150f, 46f), Play, 0.18f);
        AddButton("Character", "CHARACTER", ShellUI.Style.Secondary, new Vector2(520f, 72f), new Vector2(150f, -48f), () => GameShell.Instance?.OpenCharacters(), 0.22f);
        AddButton("Practice", "PRACTICE", ShellUI.Style.Secondary, new Vector2(520f, 72f), new Vector2(150f, -130f), () => GameShell.Instance?.OpenPractice(), 0.26f);
        AddButton("Settings", "SETTINGS", ShellUI.Style.Secondary, new Vector2(520f, 72f), new Vector2(150f, -212f), () => GameShell.Instance?.OpenSettings(), 0.3f);
        AddButton("Quit", "QUIT", ShellUI.Style.Secondary, new Vector2(520f, 72f), new Vector2(150f, -294f), GameShell.Quit, 0.34f);

        // The chosen archer, turning on the right.
        hero = CharacterPreview.Create(canvas, "Hero", GameSettings.Character, new Vector2(620f, 860f), new Color(0f, 0f, 0f, 0f));
        Enter(((RectTransform)hero.transform).Place(new Vector2(1f, 0.5f), new Vector2(-170f, 10f), new Vector2(620f, 860f)), 0.3f);
        heroName = ShellUI.Text(canvas, "HeroName", "", ShellUI.Label + 6f, ShellUI.TextMain);
        heroName.fontStyle = FontStyles.Bold;
        heroName.characterSpacing = 6f;
        Enter(heroName.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(-170f, -430f), new Vector2(620f, 50f)), 0.34f);
        ShowHero();

        // Footer.
        version = ShellUI.Text(canvas, "Version", $"v{Application.version}  •  {Loc.T("Early build")}", ShellUI.Caption, ShellUI.TextFaint, TextAlignmentOptions.BottomLeft);
        version.rectTransform.Place(Vector2.zero, new Vector2(150f, 48f), new Vector2(700f, 40f));
        if (TMP_Settings.defaultFontAsset != null) version.font = TMP_Settings.defaultFontAsset; // plain digits read better here
        tip = ShellUI.Text(canvas, "Tip", Loc.T(s_Tips[tipIndex]), ShellUI.Body, ShellUI.TextDim, TextAlignmentOptions.BottomRight);
        tip.rectTransform.Place(new Vector2(1f, 0f), new Vector2(-80f, 48f), new Vector2(1000f, 40f));

        shownAt = animate ? Time.unscaledTime : -10f;
        tipShownAt = Time.unscaledTime;
        Animate();
        if (EventSystem.current != null && !GameShell.InputBlocked) EventSystem.current.SetSelectedGameObject(buttons[0].gameObject);
    }

    private void AddButton(string name, string label, ShellUI.Style style, Vector2 size, Vector2 position, UnityEngine.Events.UnityAction onClick, float delay)
    {
        var button = ShellUI.Button(canvas, name, Loc.T(label), style, size, onClick);
        var rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = position;
        button.Label.alignment = TextAlignmentOptions.Left;
        button.Label.margin = new Vector4(36f, 0f, 16f, 0f);
        Enter(rect, delay);
        buttons.Add(button);
    }

    private void Enter(RectTransform rect, float delay)
    {
        var group = rect.gameObject.AddComponent<CanvasGroup>();
        entrance.Add((rect, group, rect.anchoredPosition, delay));
    }

    private void Play()
    {
        var auth = FindFirstObjectByType<AuthenticationManager>();
        if (auth == null || signInStarted > 0f) return;
        signInStarted = Time.unscaledTime;
        foreach (var button in buttons) button.Button.interactable = false;
        auth.LoginAnonymously();
    }

    private void Update()
    {
        Animate();

        // Signing in failed (no internet, say): let the player try again.
        if (signInStarted > 0f && Time.unscaledTime - signInStarted > 12f)
        {
            signInStarted = -1f;
            foreach (var button in buttons) button.Button.interactable = true;
        }

        if (Time.unscaledTime - tipShownAt > 6f)
        {
            tipIndex = (tipIndex + 1) % s_Tips.Length;
            tip.text = Loc.T(s_Tips[tipIndex]);
            tipShownAt = Time.unscaledTime;
        }
        float tipAge = Time.unscaledTime - tipShownAt;
        tip.alpha = Mathf.Clamp01(tipAge * 2f) * Mathf.Clamp01((6f - tipAge) * 2f);
    }

    private void Animate()
    {
        float age = Time.unscaledTime - shownAt;
        foreach (var (rect, group, home, delay) in entrance)
        {
            float t = Mathf.Clamp01((age - delay) / 0.55f);
            float eased = 1f - Mathf.Pow(1f - t, 3f);
            group.alpha = eased;
            rect.anchoredPosition = home + new Vector2(-60f * (1f - eased), 0f);
        }

    }
}
