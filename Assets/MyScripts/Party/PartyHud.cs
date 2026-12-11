using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The party mode's screen: match clock, scores, kill feed, health, power-ups, names over heads,
/// damage numbers, big moments (countdown, kills, death) and the end-of-round table.
/// Built in code on every peer; it only reads the match and the players.
/// </summary>
public partial class PartyHud : MonoBehaviour
{
    private static PartyHud s_Instance;

    public static void Ensure(PartyMatch match)
    {
        if (s_Instance != null) return;
        var go = new GameObject("PartyHud");
        s_Instance = go.AddComponent<PartyHud>();
        go.AddComponent<SeeThrough>(); // keeps walls from hiding the local archer
        s_Instance.match = match;
        s_Instance.Build();
    }

    public static void Remove()
    {
        if (s_Instance != null) Destroy(s_Instance.gameObject);
        s_Instance = null;
    }

    // ---------------------------------------------------------------- names and colours

    private static readonly Color[] k_PlayerColors =
    {
        new Color(1f, 0.78f, 0.2f), new Color(0.3f, 0.85f, 1f), new Color(1f, 0.42f, 0.78f), new Color(0.55f, 1f, 0.35f),
        new Color(1f, 0.55f, 0.3f), new Color(0.7f, 0.55f, 1f), new Color(0.35f, 1f, 0.85f), new Color(1f, 0.35f, 0.35f),
    };

    public static Color PlayerColor(int character) => k_PlayerColors[Mathf.Abs(character) % k_PlayerColors.Length];

    /// <summary>The archer's name; when two play the same one, the later one is "Elf 2".</summary>
    public static string CharacterName(PlayerScore score)
    {
        int copy = 1;
        var match = PartyMatch.Instance;
        if (match != null)
            foreach (var other in match.Scores)
                if (other.ClientId != score.ClientId && other.Model == score.Model && other.Character < score.Character) copy++;
        return Characters.Name(score.Model) + (copy > 1 ? " " + copy : "");
    }

    private string NameOf(ulong clientId)
    {
        if (match != null && match.TryGetScore(clientId, out var score)) return CharacterName(score) + BotTag(clientId);
        return Loc.T("Player");
    }

    private static string BotTag(ulong id) => PartyPlayer.IsBotId(id) ? " <size=70%>" + Loc.T(MatchSetup.Practice ? "(target)" : "(bot)") + "</size>" : "";

    private Color ColorOf(ulong clientId)
    {
        if (match != null && match.TryGetScore(clientId, out var score)) return PlayerColor(score.Character);
        return Color.white;
    }

    private string Tagged(ulong clientId) => $"<color=#{ColorUtility.ToHtmlStringRGB(ColorOf(clientId))}>{NameOf(clientId)}</color>";

    // ---------------------------------------------------------------- state

    private PartyMatch match;
    private RectTransform canvasRect;
    private TMP_FontAsset font;
    private Sprite rounded;

    private TextMeshProUGUI timerText, timerSub;
    private RectTransform scoreList;
    private readonly List<(Image dot, TextMeshProUGUI name, TextMeshProUGUI kills, Image back)> scoreRows = new List<(Image, TextMeshProUGUI, TextMeshProUGUI, Image)>();
    private RectTransform feed;
    private readonly List<(RectTransform rect, TextMeshProUGUI text, float born)> feedRows = new List<(RectTransform, TextMeshProUGUI, float)>();

    private Image healthFill, healthLag, shieldFill;
    private TextMeshProUGUI healthText, healthLabel;
    private RectTransform tray;
    private readonly List<(Image back, TextMeshProUGUI big, TextMeshProUGUI small)> chips = new List<(Image, TextMeshProUGUI, TextMeshProUGUI)>();

    private TextMeshProUGUI bigText, subText, bannerText, toastText;
    private float bigUntil, bannerUntil, bannerBorn, toastUntil, toastBorn;
    private readonly Queue<(string text, Color color)> toasts = new Queue<(string, Color)>();

    private RectTransform endPanel, tablePanel;
    private TextMeshProUGUI endTitle, endWinner, endFooter;
    private readonly List<TextMeshProUGUI> tableRows = new List<TextMeshProUGUI>();
    private TextMeshProUGUI helpText, tableHeader;
    private Image vignette;

    private RectTransform plateLayer;
    private readonly Dictionary<PlayerHealth, (RectTransform rect, TextMeshProUGUI name, Image fill, Image shield)> plates =
        new Dictionary<PlayerHealth, (RectTransform, TextMeshProUGUI, Image, Image)>();
    private readonly List<PlayerHealth> stalePlates = new List<PlayerHealth>();

    private readonly List<(TextMeshProUGUI text, Vector3 world, float born, float life)> numbers = new List<(TextMeshProUGUI, Vector3, float, float)>();
    private readonly Stack<TextMeshProUGUI> numberPool = new Stack<TextMeshProUGUI>();

    private readonly List<(RectTransform rect, TextMeshProUGUI label)> markers = new List<(RectTransform, TextMeshProUGUI)>();

    private PlayerPowerUps watchedPowerUps;
    private MatchPhase lastPhase = (MatchPhase)255;
    private int lastCountdown = -1;
    private float diedAt = -1f;
    private PlayerHealth deathOf; // the body that died; a respawn brings a new one
    private string deathCause = "";
    private float shownHealth = 100f;
    private float helpUntil;

    private void Build()
    {
        font = PartyAssets.Instance != null && PartyAssets.Instance.font != null ? PartyAssets.Instance.font : TMP_Settings.defaultFontAsset;
        rounded = RoundedSprite();

        var canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 40;
        var scaler = gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasRect = (RectTransform)transform;

        vignette = Panel(canvasRect, "Hurt", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0.8f, 0f, 0f, 0f), false);
        vignette.sprite = VignetteSprite();
        vignette.raycastTarget = false;
        plateLayer = Rect(canvasRect, "Plates", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, Vector2.zero);

        // Clock, top middle.
        var clock = Panel(canvasRect, "Clock", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(230f, 96f), new Color(0.05f, 0.05f, 0.1f, 0.72f));
        timerText = Text(clock.rectTransform, "Time", "3:00", 56, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 12f), new Vector2(230f, 64f));
        timerSub = Text(clock.rectTransform, "Goal", "", 19, new Color(1f, 1f, 1f, 0.75f), TextAlignmentOptions.Center, new Vector2(0f, -30f), new Vector2(230f, 26f));

        // Scores, top left.
        scoreList = Rect(canvasRect, "Scores", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(18f, -18f), new Vector2(300f, 260f));
        for (int i = 0; i < MatchSetup.MaxCharacters; i++)
        {
            var back = Panel(scoreList, "Row" + i, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -i * 46f), new Vector2(290f, 42f), new Color(0.05f, 0.05f, 0.1f, 0.65f));
            var dot = Panel(back.rectTransform, "Dot", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(10f, 0f), new Vector2(22f, 22f), Color.white);
            var name = Text(back.rectTransform, "Name", "", 26, Color.white, TextAlignmentOptions.Left, new Vector2(30f, 0f), new Vector2(190f, 40f), new Vector2(0f, 0.5f));
            var kills = Text(back.rectTransform, "Kills", "", 30, Color.white, TextAlignmentOptions.Right, new Vector2(-12f, 0f), new Vector2(80f, 40f), new Vector2(1f, 0.5f));
            scoreRows.Add((dot, name, kills, back));
        }

        // Kill feed, top right.
        feed = Rect(canvasRect, "Feed", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-18f, -64f), new Vector2(560f, 300f));

        // Health, bottom left.
        var healthBack = Panel(canvasRect, "Health", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(22f, 22f), new Vector2(380f, 70f), new Color(0.05f, 0.05f, 0.1f, 0.72f));
        var barBack = Panel(healthBack.rectTransform, "Bar", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(14f, -6f), new Vector2(280f, 26f), new Color(0.2f, 0.05f, 0.05f, 1f));
        healthLag = Fill(barBack.rectTransform, new Color(1f, 0.9f, 0.6f, 0.9f));
        healthFill = Fill(barBack.rectTransform, new Color(0.3f, 0.95f, 0.4f));
        shieldFill = Fill(barBack.rectTransform, new Color(0.35f, 0.65f, 1f, 0.85f));
        ((RectTransform)shieldFill.transform).sizeDelta = new Vector2(0f, -16f);
        ((RectTransform)shieldFill.transform).anchoredPosition = new Vector2(0f, 8f);
        healthLabel = Text(healthBack.rectTransform, "Label", "", 18, new Color(1f, 1f, 1f, 0.7f), TextAlignmentOptions.Left, new Vector2(14f, 22f), new Vector2(120f, 22f), new Vector2(0f, 0.5f));
        healthText = Text(healthBack.rectTransform, "Value", "100", 34, Color.white, TextAlignmentOptions.Right, new Vector2(-12f, -4f), new Vector2(80f, 50f), new Vector2(1f, 0.5f));

        // Power-up chips, bottom middle.
        tray = Rect(canvasRect, "Tray", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 22f), new Vector2(1100f, 92f));
        for (int i = 0; i < 12; i++)
        {
            var back = Panel(tray, "Chip" + i, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), Vector2.zero, new Vector2(150f, 84f), Color.white);
            var big = Text(back.rectTransform, "Big", "", 34, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 12f), new Vector2(150f, 44f));
            var small = Text(back.rectTransform, "Small", "", 15, Color.white, TextAlignmentOptions.Center, new Vector2(0f, -24f), new Vector2(146f, 24f));
            back.gameObject.SetActive(false);
            chips.Add((back, big, small));
        }

        // Centre messages.
        bigText = Text(canvasRect, "Big", "", 150, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 120f), new Vector2(1400f, 200f));
        subText = Text(canvasRect, "Sub", "", 40, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 10f), new Vector2(1400f, 60f));
        bannerText = Text(canvasRect, "Banner", "", 64, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 250f), new Vector2(1400f, 90f));
        toastText = Text(canvasRect, "Toast", "", 40, Color.white, TextAlignmentOptions.Center, new Vector2(0f, -230f), new Vector2(1200f, 60f));

        // Help, bottom right.
        helpText = Text(canvasRect, "Help", "", 19, new Color(1f, 1f, 1f, 0.85f), TextAlignmentOptions.BottomRight, new Vector2(-22f, 22f), new Vector2(760f, 230f), new Vector2(1f, 0f));

        // Draw meter, under the archer while the bow is drawn.
        var drawBack = Panel(plateLayer, "Draw", Vector2.zero, Vector2.zero, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(120f, 14f), new Color(0f, 0f, 0f, 0.65f));
        drawMeter = drawBack.rectTransform;
        drawFill = Fill(drawMeter, Color.white);
        drawHint = Text(drawMeter, "Hint", "", 24, new Color(1f, 0.85f, 0.25f), TextAlignmentOptions.Center, new Vector2(0f, -24f), new Vector2(260f, 30f));
        drawMeter.gameObject.SetActive(false);

        // Hits in a row, over the health: a run earns a piercing arrow.
        streakText = Text(canvasRect, "HitStreak", "", 24, Color.white, TextAlignmentOptions.Left, new Vector2(36f, 112f), new Vector2(460f, 34f), Vector2.zero);

        // A sealed arrow on its way to this player: a warning over their head.
        incomingText = Text(plateLayer, "Incoming", "", 46, new Color(1f, 0.32f, 0.25f), TextAlignmentOptions.Center, Vector2.zero, new Vector2(300f, 64f), Vector2.zero);
        incomingText.fontStyle = FontStyles.Bold;
        incomingText.outlineWidth = 0.25f;
        incomingText.outlineColor = new Color32(30, 0, 0, 255);
        incomingText.rectTransform.pivot = new Vector2(0.5f, 0f); // centred over the head
        incomingText.gameObject.SetActive(false);

        // Dash charges, over the hit streak.
        dashText = Text(canvasRect, "Dash", "", 24, Color.white, TextAlignmentOptions.Left, new Vector2(36f, 146f), new Vector2(460f, 34f), Vector2.zero);

        // End of round / scoreboard.
        endPanel = Panel(canvasRect, "End", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(0f, 0f, 0.04f, 0.6f), false).rectTransform;
        endTitle = Text(endPanel, "Title", "", 54, new Color(1f, 1f, 1f, 0.85f), TextAlignmentOptions.Center, new Vector2(0f, 330f), new Vector2(1200f, 70f));
        endWinner = Text(endPanel, "Winner", "", 96, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 240f), new Vector2(1400f, 120f));
        endFooter = Text(endPanel, "Footer", "", 30, new Color(1f, 1f, 1f, 0.8f), TextAlignmentOptions.Center, new Vector2(0f, -330f), new Vector2(1200f, 50f));
        endAccurate = Text(endPanel, "Accurate", "", 34, new Color(1f, 0.88f, 0.45f), TextAlignmentOptions.Center, new Vector2(0f, 175f), new Vector2(1400f, 50f));
        endPanel.gameObject.SetActive(false);

        tablePanel = Panel(canvasRect, "Table", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -20f), new Vector2(820f, 380f), new Color(0.05f, 0.05f, 0.1f, 0.85f)).rectTransform;
        tableHeader = Text(tablePanel, "Header", "", 24, new Color(1f, 1f, 1f, 0.6f), TextAlignmentOptions.Left, new Vector2(40f, -30f), new Vector2(760f, 40f), new Vector2(0f, 1f));
        WriteStaticWords();
        Loc.Changed += WriteStaticWords;
        for (int i = 0; i < MatchSetup.MaxCharacters; i++)
            tableRows.Add(Text(tablePanel, "Row" + i, "", 36, Color.white, TextAlignmentOptions.Left, new Vector2(40f, -80f - i * 50f), new Vector2(760f, 48f), new Vector2(0f, 1f)));
        tablePanel.gameObject.SetActive(false);
        BuildHill();

        match.Killed += OnKilled;
        match.HitConfirmed += OnHitConfirmed;
        PartyEvents.LocalPerfect += OnPerfect;
        ArrowProjectile.SealSlipped += OnSealSlipped;
        helpUntil = Time.time + 20f;
    }

    private RectTransform drawMeter;
    private Image drawFill;
    private TextMeshProUGUI drawHint, streakText, endAccurate, dashText, incomingText;
    private float closeCallDue = -1f, closeCallHealth, closeCallShield;
    private PlayerHealth closeCallOf;
    private bool pierceShown;

    // How far the bow is drawn, under the archer: yellow for an arc, blue for a straight shot. Full, it flashes gold
    // with "LET GO!" while letting go would be a perfect release, then turns red as the aim starts to shake.
    // The pull itself is not drawn on screen.
    private void UpdateDrawMeter(PlayerHealth localHealth)
    {
        var launcher = localHealth != null ? localHealth.GetComponent<ArrowLauncher>() : null;
        var camera = Camera.main;
        bool pulling = launcher != null && launcher.Pulling && camera != null && !localHealth.IsDead;
        Color kind = launcher != null && launcher.DrawingStraight ? new Color(0.4f, 0.85f, 1f) : new Color(1f, 0.85f, 0.3f);

        bool drawing = pulling && launcher.PullDrawn;
        Vector3 screen = drawing ? camera.WorldToScreenPoint(localHealth.transform.position) : Vector3.zero;
        drawing &= screen.z > 0f;
        drawMeter.gameObject.SetActive(drawing);
        if (!drawing) return;

        drawMeter.position = screen + Vector3.down * (14f * canvasRect.lossyScale.y);
        float amount = launcher.DrawAmount;
        SetFill(drawFill, amount);
        bool perfect = launcher.PerfectOpen, shaking = launcher.Shaking;
        drawFill.color = perfect ? Color.Lerp(new Color(1f, 0.8f, 0.15f), Color.white, 0.5f + 0.5f * Mathf.Sin(Time.time * 30f))
            : shaking ? new Color(1f, 0.35f, 0.25f)
            : amount >= 1f ? Color.Lerp(kind, Color.white, 0.5f + 0.5f * Mathf.Sin(Time.time * 20f)) : kind;
        drawHint.text = perfect ? Loc.T("LET GO!") : "";
    }

    // The run of hits, over the health: pips, then the piercing arrow it earned, with a message when it is earned.
    private void UpdateHitStreak(PlayerHealth localHealth)
    {
        var launcher = localHealth != null ? localHealth.GetComponent<ArrowLauncher>() : null;
        bool show = launcher != null && match.Phase != MatchPhase.Ended;
        streakText.gameObject.SetActive(show);
        if (!show) return;

        bool ready = launcher.PierceReady;
        if (ready && !pierceShown)
        {
            toasts.Enqueue(($"{Loc.T("PIERCING ARROW READY")}\n<size=55%><color=#FFFFFFE6>{Loc.T("Your next arrow goes through opponents")}</color></size>", new Color(1f, 0.88f, 0.45f)));
            PartyAudio.Play(PartyAudio.Sound.Pickup, null, 0.7f, 1.3f);
        }
        pierceShown = ready;

        if (ready)
        {
            streakText.text = Loc.T("PIERCING ARROW READY");
            streakText.color = Color.Lerp(new Color(1f, 0.8f, 0.3f), Color.white, 0.5f + 0.5f * Mathf.Sin(Time.time * 6f));
            return;
        }
        int hits = launcher.HitStreak;
        var pips = new System.Text.StringBuilder();
        for (int i = 0; i < launcher.HitsForPierce; i++) pips.Append(i < hits ? "<size=140%><color=#FFD966>\u25CF</color></size> " : "<size=140%><color=#FFFFFF66>\u25CB</color></size> ");
        streakText.text = $"{Loc.T("HIT STREAK")}  {pips}";
        streakText.color = Color.white;
    }

    // Dash charges: a full pip for each one ready, the one filling fading in.
    private void UpdateDash(PlayerHealth localHealth)
    {
        var mover = localHealth != null ? localHealth.GetComponent<StarterAssets.ThirdPersonController>() : null;
        bool show = mover != null && mover.enabled && !localHealth.IsDead && match.Phase != MatchPhase.Ended;
        dashText.gameObject.SetActive(show);
        if (show)
        {
            var pips = new System.Text.StringBuilder();
            for (int i = 0; i < StarterAssets.ThirdPersonController.DashCharges; i++)
            {
                float fill = Mathf.Clamp01(mover.DashCharge - i);
                pips.Append(fill >= 1f ? "<size=140%><color=#8FD8FF>\u25CF</color></size> " : $"<size=140%><color=#FFFFFF{Mathf.RoundToInt(30 + 110 * fill):X2}>\u25CB</color></size> ");
            }
            dashText.text = $"{Loc.T("DASH")}  {pips} <size=80%><color=#FFFFFF88>Ctrl / F</color></size>";
        }

        // A close call: a dash took this player out from under a sealed arrow, and nothing struck them after all.
        if (closeCallDue > 0f && Time.time >= closeCallDue)
        {
            closeCallDue = -1f;
            float shield = localHealth != null && localHealth.TryGetComponent(out PlayerPowerUps powerUps) ? powerUps.Shield : 0f;
            if (localHealth != null && localHealth == closeCallOf && !localHealth.IsDead
                && localHealth.HealthValue >= closeCallHealth - 0.5f && shield >= closeCallShield - 0.5f)
            {
                Number(localHealth.transform.position + Vector3.up * 2.3f, Loc.T("CLOSE CALL!"), new Color(0.55f, 0.85f, 1f), 44f);
                PartyAudio.Play(PartyAudio.Sound.Pickup, null, 0.5f, 1.5f);
            }
        }
    }

    // A sealed arrow on its way to the person here: "DASH!" over their head, pulsing faster as it nears; dim with
    // no dash charge ready.
    private void UpdateIncoming(PlayerHealth localHealth)
    {
        var camera = Camera.main;
        var network = NetworkManager.Singleton;
        float soonest = 0f;
        bool show = localHealth != null && !localHealth.IsDead && camera != null && network != null && match.Phase != MatchPhase.Ended
            && ArrowProjectile.Incoming(localHealth, ArrowClock.Now(network), out soonest) > 0;
        Vector3 screen = show ? camera.WorldToScreenPoint(localHealth.transform.position + Vector3.up * 2.9f) : Vector3.zero;
        show &= screen.z > 0f;
        incomingText.gameObject.SetActive(show);
        if (!show) return;

        incomingText.rectTransform.position = screen;
        incomingText.text = Loc.T("DASH!");
        bool ready = localHealth.TryGetComponent(out StarterAssets.ThirdPersonController mover) && mover.DashCharge >= 1f;
        float beat = 0.5f + 0.5f * Mathf.Sin(Time.time * Mathf.Lerp(30f, 12f, Mathf.Clamp01(soonest)));
        incomingText.alpha = (ready ? 0.65f : 0.3f) + (ready ? 0.35f : 0.15f) * beat;
        incomingText.transform.localScale = Vector3.one * (1f + 0.12f * beat);
    }

    // A sealed arrow lost its hold on someone. If that is the person here, and they had just dashed, it may be a close
    // call: that is said once the server has had time to say the arrow struck them after all.
    private void OnSealSlipped(PlayerHealth target)
    {
        var network = NetworkManager.Singleton;
        var localObject = network != null ? network.LocalClient?.PlayerObject : null;
        if (localObject == null || target == null || target.gameObject != localObject.gameObject) return;
        if (!target.TryGetComponent(out StarterAssets.ThirdPersonController mover) || Time.time - mover.LastDashAt > 0.7f) return;
        closeCallOf = target;
        closeCallHealth = target.HealthValue;
        closeCallShield = target.TryGetComponent(out PlayerPowerUps powerUps) ? powerUps.Shield : 0f;
        closeCallDue = Time.time + 0.5f;
    }

    // A perfect release: a word over the bow, and a bright note.
    private void OnPerfect(Vector3 bow)
    {
        Number(bow + Vector3.up * 0.6f, Loc.T("PERFECT!"), new Color(1f, 0.82f, 0.2f), 40f);
        PartyAudio.Play(PartyAudio.Sound.Pickup, null, 0.45f, 1.8f);
    }

    // A white rounded square, sliced so panels of any size keep round corners.
    private static Sprite s_Rounded;

    private static Sprite RoundedSprite()
    {
        if (s_Rounded != null) return s_Rounded;
        const int size = 64;
        const float radius = 24f;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float px = x + 0.5f, py = y + 0.5f;
            float cx = Mathf.Clamp(px, radius, size - radius), cy = Mathf.Clamp(py, radius, size - radius);
            float distance = Mathf.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
            byte alpha = (byte)(Mathf.Clamp01(radius - distance + 0.5f) * 255f);
            pixels[y * size + x] = new Color32(255, 255, 255, alpha);
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        float border = radius + 2f;
        s_Rounded = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(border, border, border, border));
        return s_Rounded;
    }

    // Clear in the middle, solid at the edges: the red frame when badly hurt.
    private static Sprite VignetteSprite()
    {
        const int size = 128;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
            float edge = Mathf.Clamp01((Mathf.Sqrt(dx * dx + dy * dy) - 0.55f) / 0.75f);
            pixels[y * size + x] = new Color32(255, 255, 255, (byte)(edge * edge * 255f));
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }

    // The network stats overlay is a developer tool; it sits where the scores go, so it starts hidden (F3 shows it).
    private static void SetDeveloperStats(bool visible)
    {
        var type = System.Type.GetType("Unity.Multiplayer.Tools.NetStatsMonitor.RuntimeNetStatsMonitor, Unity.Multiplayer.Tools.NetStatsMonitor.Component");
        if (type == null) return;
        var property = type.GetProperty("Visible");
        foreach (var monitor in FindObjectsByType(type, FindObjectsSortMode.None))
            if (property != null && property.CanWrite) property.SetValue(monitor, visible);
    }

    private bool developerStats;

    private void OnDestroy()
    {
        if (match != null)
        {
            match.Killed -= OnKilled;
            match.HitConfirmed -= OnHitConfirmed;
        }
        PartyEvents.LocalPerfect -= OnPerfect;
        ArrowProjectile.SealSlipped -= OnSealSlipped;
        if (watchedPowerUps != null) watchedPowerUps.Granted -= OnGranted;
        Loc.Changed -= WriteStaticWords;
        RemoveHillView();
        if (s_Instance == this) s_Instance = null;
    }

    /// <summary>The words that do not change during a match, written again when the language changes.</summary>
    private void WriteStaticWords()
    {
        healthLabel.text = Loc.T("HEALTH");
        helpText.text = GameShell.ControlsText();
        endTitle.text = Loc.T("MATCH OVER");
        TableHeader();
    }

    // ---------------------------------------------------------------- events

    private void OnKilled(KillEvent kill)
    {
        ulong me = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : ulong.MaxValue;
        string cause = CauseTag(kill.Cause);
        string line = kill.HasKiller && kill.Killer != kill.Victim
            ? $"{Tagged(kill.Killer)}  <color=#ffffffaa>{cause}</color>  {Tagged(kill.Victim)}"
            : $"{Tagged(kill.Victim)}  <color=#ffffffaa>{cause}</color>";
        AddFeed(line, kill.Killer == me || kill.Victim == me);

        if (kill.Victim == me)
        {
            diedAt = Time.time;
            var local = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClient?.PlayerObject : null;
            deathOf = local != null ? local.GetComponent<PlayerHealth>() : null;
            deathCause = kill.HasKiller && kill.Killer != me
                ? $"{Tagged(kill.Killer)} {CauseSentence(kill.Cause)}"
                : SelfSentence(kill.Cause);
        }
        else if (kill.HasKiller && kill.Killer == me)
        {
            string streak = kill.Streak switch
            {
                2 => Loc.T("DOUBLE KILL!"),
                3 => Loc.T("TRIPLE KILL!"),
                4 => Loc.T("QUAD KILL!"),
                >= 5 => Loc.T("UNSTOPPABLE!"),
                _ => Loc.T(kill.Cause == DamageCause.Headshot ? "HEADSHOT!" : "KILL!"),
            };
            Banner($"{streak}  <size=60%>{Tagged(kill.Victim)}</size>", kill.Streak >= 2 ? new Color(1f, 0.75f, 0.2f) : Color.white);
            PartyAudio.Play(PartyAudio.Sound.Kill, null, 0.8f);
        }
    }

    private static string CauseTag(DamageCause cause) => Loc.T(cause switch
    {
        DamageCause.Headshot => "[HEADSHOT]",
        DamageCause.Explosion => "[EXPLOSION]",
        DamageCause.Fire => "[FIRE]",
        DamageCause.Crush => "[CRUSHED]",
        DamageCause.Fall => "[DROWNED]",
        DamageCause.Barrel => "[BARREL]",
        DamageCause.Ice => "[ICE]",
        DamageCause.Slam => "[SHOCKWAVE]",
        _ => "[ARROW]",
    });

    private static string CauseSentence(DamageCause cause) => Loc.T(cause switch
    {
        DamageCause.Headshot => "shot you in the head",
        DamageCause.Explosion => "blew you up",
        DamageCause.Fire => "set you on fire",
        DamageCause.Crush => "crushed you",
        DamageCause.Fall => "knocked you into the water",
        DamageCause.Barrel => "blew up a barrel",
        DamageCause.Ice => "froze you",
        DamageCause.Slam => "flattened you",
        _ => "shot you",
    });

    private static string SelfSentence(DamageCause cause) => Loc.T(cause switch
    {
        DamageCause.Explosion => "Caught in your own blast",
        DamageCause.Fire => "You burned",
        DamageCause.Crush => "You were crushed",
        DamageCause.Fall => "You fell into the water",
        DamageCause.Barrel => "A barrel blew up",
        _ => "You died",
    });

    private void OnHitConfirmed(HitEvent hit)
    {
        string text = hit.Killed ? $"<b>{Mathf.RoundToInt(hit.Amount)}</b>" : Mathf.RoundToInt(hit.Amount).ToString();
        Color color = hit.Killed ? new Color(1f, 0.3f, 0.25f) : hit.Headshot ? new Color(1f, 0.85f, 0.2f)
            : (hit.Flags & ShotFlags.Perfect) != 0 ? new Color(1f, 0.82f, 0.2f) : Color.white;
        if (hit.Headshot) text = Loc.T("HEADSHOT!") + " " + text;
        if ((hit.Flags & ShotFlags.Pierce) != 0) text = Loc.T("PIERCING!") + " " + text;
        if ((hit.Flags & ShotFlags.Long) != 0)
        {
            text = Loc.T("LONG SHOT!") + " " + text;
            Banner(Loc.T("LONG SHOT!"), new Color(0.55f, 0.9f, 1f));
        }
        Number(hit.Point + Vector3.up * 0.4f, text, color, hit.Headshot || hit.Killed ? 46f : 34f);
        PartyAudio.Play(hit.Headshot ? PartyAudio.Sound.Headshot : PartyAudio.Sound.Hit, null, 0.6f, hit.Killed ? 0.8f : 1.15f);
    }

    private void OnGranted(PowerUpType type)
    {
        var info = PowerUpCatalog.Get(type);
        string amount = info.IsArrowMod ? $"  <size=70%>x{info.Charges}</size>" : "";
        toasts.Enqueue(($"+ {info.Name}{amount}\n<size=55%><color=#FFFFFFE6>{info.Description}</color></size>", info.Color));
    }

    // ---------------------------------------------------------------- frame

    private void Update()
    {
        if (match == null || !match.IsSpawned) return;
        var network = NetworkManager.Singleton;
        if (network == null) return;

        var localObject = network.LocalClient?.PlayerObject;
        PlayerHealth localHealth = localObject != null ? localObject.GetComponent<PlayerHealth>() : null;
        PlayerPowerUps localPowerUps = localObject != null ? localObject.GetComponent<PlayerPowerUps>() : null;
        if (localPowerUps != watchedPowerUps)
        {
            if (watchedPowerUps != null) watchedPowerUps.Granted -= OnGranted;
            watchedPowerUps = localPowerUps;
            if (watchedPowerUps != null) watchedPowerUps.Granted += OnGranted;
        }
        // The kill message can arrive a moment before the health that says so: the death ends when a new
        // body arrives, or if the old one is somehow still alive a second later.
        if (diedAt > 0f && (localHealth != deathOf || (localHealth != null && !localHealth.IsDead && Time.time - diedAt > 1f))) diedAt = -1f;

        UpdatePhase();
        UpdateScores(network.LocalClientId);
        UpdateFeed();
        UpdateHealth(localHealth, localPowerUps);
        UpdateTray(localPowerUps);
        UpdateCenter(localHealth);
        UpdatePlates(localHealth);
        UpdateNumbers();
        UpdateMarkers(localHealth);
        UpdateHill(localHealth, network.LocalClientId);

        bool showTable = match.Phase == MatchPhase.Ended || Input.GetKey(KeyCode.Tab);
        tablePanel.gameObject.SetActive(showTable);
        if (showTable) UpdateTable(network.LocalClientId);
        if (Input.GetKeyDown(KeyCode.F3)) SetDeveloperStats(developerStats = !developerStats);
        if (Time.frameCount % 60 == 0 && !developerStats) SetDeveloperStats(false);
        UpdateDrawMeter(localHealth);
        UpdateHitStreak(localHealth);
        UpdateDash(localHealth);
        UpdateIncoming(localHealth);
        if (Input.GetKeyDown(KeyCode.F1) && !GameShell.InputBlocked) helpUntil = helpText.gameObject.activeSelf && Time.time < helpUntil ? 0f : Time.time + 30f;
        helpText.gameObject.SetActive(Time.time < helpUntil && match.Phase != MatchPhase.Ended);
    }

    private void UpdatePhase()
    {
        var phase = match.Phase;
        float left = match.TimeLeft;
        timerText.fontSize = phase == MatchPhase.Playing && MatchSetup.Practice ? 34f : 56f;

        if (phase != lastPhase)
        {
            if (phase == MatchPhase.Playing && lastPhase == MatchPhase.Countdown)
            {
                Big(Loc.T("GO!"), new Color(0.5f, 1f, 0.5f), 1f);
                PartyAudio.Play(PartyAudio.Sound.Go, null, 0.9f);
            }
            if (phase == MatchPhase.Ended)
            {
                PartyAudio.Play(PartyAudio.Sound.MatchEnd, null, 0.9f);
                bigUntil = 0f;
            }
            if (phase == MatchPhase.Countdown) helpUntil = Time.time + 20f;
            lastPhase = phase;
            lastCountdown = -1;
        }

        if (phase == MatchPhase.Countdown)
        {
            int second = Mathf.CeilToInt(left);
            if (second != lastCountdown && second > 0 && second <= 3)
            {
                Big(second.ToString(), Color.white, 0.9f);
                PartyAudio.Play(PartyAudio.Sound.Countdown, null, 0.8f);
            }
            lastCountdown = second;
            timerText.text = Loc.T("READY");
            timerSub.text = match.Round > 1 ? Loc.F("ROUND {0}", match.Round) : "";
        }
        else if (phase == MatchPhase.Playing && MatchSetup.Practice)
        {
            timerText.text = Loc.T("PRACTICE");
            timerText.color = Color.white;
            timerSub.text = Loc.T("NO TIME LIMIT");
        }
        else if (phase == MatchPhase.Playing)
        {
            int seconds = Mathf.CeilToInt(left);
            timerText.text = $"{seconds / 60}:{seconds % 60:00}";
            timerText.color = seconds <= 10 ? Color.Lerp(Color.white, new Color(1f, 0.3f, 0.3f), Mathf.PingPong(Time.time * 2f, 1f)) : Color.white;
            timerSub.text = match.IsHill ? Loc.F("FIRST TO {0} POINTS WINS", match.PointLimit) : Loc.F("FIRST TO {0} KILLS WINS", match.KillLimit);
        }
        else
        {
            timerText.text = Loc.T("OVER");
            timerText.color = Color.white;
            timerSub.text = "";
        }

        endPanel.gameObject.SetActive(phase == MatchPhase.Ended);
        if (phase == MatchPhase.Ended)
        {
            var winners = Leaders(out int best);
            if (winners.Count == 1)
            {
                endWinner.text = Loc.F("WINNER: {0}", Tagged(winners[0]));
            }
            else if (winners.Count > 1)
            {
                endWinner.text = Loc.T("DRAW!");
            }
            endFooter.text = Loc.F("Next round in {0} seconds", Mathf.CeilToInt(left));
            endAccurate.text = MostAccurate(out ulong who, out int accuracy) ? Loc.F("MOST ACCURATE: {0} ({1}%)", Tagged(who), accuracy) : "";
        }
    }

    // The best hit rate among those who shot at least a few times; on a tie, the one with more hits.
    private bool MostAccurate(out ulong who, out int accuracy)
    {
        who = 0;
        accuracy = -1;
        int bestHits = -1;
        foreach (var score in match.Scores)
        {
            if (score.Shots < k_ShotsForAccuracy) continue;
            int rate = score.Accuracy;
            if (rate > accuracy || (rate == accuracy && score.Hits > bestHits))
            {
                who = score.ClientId;
                accuracy = rate;
                bestHits = score.Hits;
            }
        }
        return accuracy >= 0;
    }

    private const int k_ShotsForAccuracy = 5;

    private static string AccuracyText(PlayerScore score) => score.Shots > 0 ? score.Accuracy + "%" : "-";

    // What a place on the board rests on: kills, or on the hill its points and then its kills.
    private int Rank(PlayerScore score) => match.IsHill ? score.Points * 1000 + score.Kills : score.Kills;

    private List<ulong> Leaders(out int best)
    {
        best = -1;
        var leaders = new List<ulong>();
        foreach (var score in match.Scores)
        {
            int rank = Rank(score);
            if (rank > best)
            {
                best = rank;
                leaders.Clear();
            }
            if (rank == best) leaders.Add(score.ClientId);
        }
        return leaders;
    }

    private readonly List<PlayerScore> sorted = new List<PlayerScore>();

    private void SortScores()
    {
        sorted.Clear();
        foreach (var score in match.Scores) sorted.Add(score);
        sorted.Sort((a, b) => Rank(a) != Rank(b) ? Rank(b).CompareTo(Rank(a)) : a.Deaths.CompareTo(b.Deaths));
    }

    private void UpdateScores(ulong me)
    {
        SortScores();
        for (int i = 0; i < scoreRows.Count; i++)
        {
            var row = scoreRows[i];
            bool used = i < sorted.Count;
            row.back.gameObject.SetActive(used);
            if (!used) continue;
            var score = sorted[i];
            Color color = PlayerColor(score.Character);
            row.dot.color = color;
            row.name.text = CharacterName(score) + (score.ClientId == me ? " <size=70%>" + Loc.T("(you)") + "</size>" : BotTag(score.ClientId));
            row.name.color = color;
            row.kills.text = match.IsHill ? score.Points.ToString() : score.Kills.ToString();
            row.back.color = score.ClientId == me ? new Color(0.2f, 0.2f, 0.35f, 0.85f) : new Color(0.05f, 0.05f, 0.1f, 0.65f);
        }
    }

    private void UpdateTable(ulong me)
    {
        SortScores();
        TableHeader();
        tablePanel.sizeDelta = new Vector2(tablePanel.sizeDelta.x, 110f + Mathf.Min(sorted.Count, tableRows.Count) * 50f);
        for (int i = 0; i < tableRows.Count; i++)
        {
            bool used = i < sorted.Count;
            tableRows[i].gameObject.SetActive(used);
            if (!used) continue;
            var score = sorted[i];
            string hex = ColorUtility.ToHtmlStringRGB(PlayerColor(score.Character));
            string you = score.ClientId == me ? " <size=60%>" + Loc.T("(you)") + "</size>" : "";
            tableRows[i].text = match.IsHill
                ? $"{i + 1}. <color=#{hex}>{CharacterName(score)}</color>{you}{BotTag(score.ClientId)}<pos=46%>{score.Points}<pos=60%>{score.Kills}<pos=74%>{score.Deaths}<pos=87%>{AccuracyText(score)}"
                : $"{i + 1}. <color=#{hex}>{CharacterName(score)}</color>{you}{BotTag(score.ClientId)}<pos=46%>{score.Kills}<pos=60%>{score.Deaths}<pos=74%>{score.BestStreak}<pos=87%>{AccuracyText(score)}";
        }
    }

    private void TableHeader()
    {
        tableHeader.text = match != null && match.IsHill
            ? Loc.T("PLAYER<pos=46%>POINTS<pos=60%>KILLS<pos=74%>DEATHS<pos=87%>HITS")
            : Loc.T("PLAYER<pos=46%>KILLS<pos=60%>DEATHS<pos=74%>STREAK<pos=87%>HITS");
    }

    private void AddFeed(string line, bool mine)
    {
        var back = Panel(feed, "Kill", new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(540f, 40f),
            mine ? new Color(0.35f, 0.1f, 0.1f, 0.8f) : new Color(0.05f, 0.05f, 0.1f, 0.65f));
        var text = Text(back.rectTransform, "Text", line, 24, Color.white, TextAlignmentOptions.Right, new Vector2(-12f, 0f), new Vector2(520f, 40f), new Vector2(1f, 0.5f));
        feedRows.Insert(0, (back.rectTransform, text, Time.time));
        while (feedRows.Count > 6)
        {
            Destroy(feedRows[feedRows.Count - 1].rect.gameObject);
            feedRows.RemoveAt(feedRows.Count - 1);
        }
    }

    private void UpdateFeed()
    {
        for (int i = feedRows.Count - 1; i >= 0; i--)
        {
            var row = feedRows[i];
            float age = Time.time - row.born;
            if (age > 7f)
            {
                Destroy(row.rect.gameObject);
                feedRows.RemoveAt(i);
                continue;
            }
            float y = -i * 44f;
            row.rect.anchoredPosition = Vector2.Lerp(row.rect.anchoredPosition, new Vector2(age < 0.25f ? (0.25f - age) * 400f : 0f, y), 0.3f);
            var group = row.text.color;
            row.text.alpha = age > 6f ? 1f - (age - 6f) : 1f;
        }
    }

    private void UpdateHealth(PlayerHealth health, PlayerPowerUps powerUps)
    {
        float value = health != null ? health.HealthValue : 0f;
        float max = health != null ? Mathf.Max(1f, health.MaxHealth) : 100f;
        float fraction = Mathf.Clamp01(value / max);
        shownHealth = Mathf.MoveTowards(shownHealth, fraction, Time.deltaTime * 0.6f);
        if (shownHealth < fraction) shownHealth = fraction;
        SetFill(healthFill, fraction);
        SetFill(healthLag, shownHealth);
        healthFill.color = Color.Lerp(new Color(1f, 0.25f, 0.2f), new Color(0.3f, 0.95f, 0.4f), fraction);
        healthText.text = Mathf.CeilToInt(value).ToString();

        float shield = powerUps != null ? powerUps.Shield : 0f;
        SetFill(shieldFill, Mathf.Clamp01(shield / 150f));
        shieldFill.gameObject.SetActive(shield > 0f);

        // Red edges when hurt.
        float hurt = health != null && !health.IsDead ? Mathf.Clamp01(1f - fraction * 2f) * 0.7f : 0f;
        if (powerUps != null && powerUps.IsBurning) hurt = Mathf.Max(hurt, 0.45f + Mathf.Sin(Time.time * 12f) * 0.15f);
        var c = vignette.color;
        c.a = Mathf.Lerp(c.a, hurt, Time.deltaTime * 6f);
        vignette.color = c;
    }

    private void UpdateTray(PlayerPowerUps powerUps)
    {
        int used = 0;
        if (powerUps != null)
        {
            foreach (var type in PowerUpCatalog.ArrowTypes)
            {
                int count = powerUps.PredictedCharges(PowerUpCatalog.ToMod(type));
                if (count <= 0) continue;
                var info = PowerUpCatalog.Get(type);
                Chip(used++, type == PowerUpType.Volley ? $"{count}x100" : count.ToString(), info.Name, info.Color);
            }
            if (powerUps.IsFast) Chip(used++, Mathf.CeilToInt(powerUps.SpeedTimeLeft) + "s", Loc.T("SPEED"), PowerUpCatalog.Get(PowerUpType.Speed).Color);
            if (powerUps.Shield > 0f) Chip(used++, Mathf.CeilToInt(powerUps.Shield).ToString(), Loc.T("SHIELD"), PowerUpCatalog.Get(PowerUpType.Shield).Color);
            if (powerUps.IsBurning) Chip(used++, Loc.T("FIRE"), Loc.T("BURNING"), new Color(1f, 0.4f, 0.1f));
            if (powerUps.IsSlowed) Chip(used++, Loc.T("ICE"), Loc.T("SLOWED"), new Color(0.5f, 0.85f, 1f));
        }

        float width = used * 158f - 8f;
        for (int i = 0; i < chips.Count; i++)
        {
            bool on = i < used;
            chips[i].back.gameObject.SetActive(on);
            if (!on) continue;
            ((RectTransform)chips[i].back.transform).anchoredPosition = new Vector2(550f - width * 0.5f + i * 158f, 0f);
        }
    }

    private void Chip(int index, string big, string small, Color color)
    {
        if (index >= chips.Count) return;
        var chip = chips[index];
        chip.back.color = new Color(color.r * 0.35f, color.g * 0.35f, color.b * 0.35f, 0.88f);
        chip.big.text = big;
        chip.big.color = color;
        chip.small.text = small;
        chip.small.color = Color.Lerp(color, Color.white, 0.6f);
    }

    private void UpdateCenter(PlayerHealth localHealth)
    {
        // Big countdown numbers punch in and fade.
        float bigLeft = bigUntil - Time.time;
        bigText.gameObject.SetActive(bigLeft > 0f);
        if (bigLeft > 0f)
        {
            float age = 1f - bigLeft / 0.9f;
            bigText.transform.localScale = Vector3.one * (1f + Mathf.Max(0f, 0.25f - age) * 2f);
            bigText.alpha = Mathf.Clamp01(bigLeft * 2.5f);
        }

        // Death.
        bool dead = diedAt > 0f && match.Phase != MatchPhase.Ended;
        if (dead && bigLeft <= 0f)
        {
            float wait = Mathf.Max(0f, match.RespawnSeconds - (Time.time - diedAt));
            subText.gameObject.SetActive(true);
            subText.text = $"<size=150%><color=#ff5555>{Loc.T("YOU DIED")}</color></size>\n{deathCause}\n<size=80%>{Loc.F("Respawn in {0}", wait.ToString("0.0"))}   <color=#ffffff99>{Loc.T("(look around with WASD)")}</color></size>";
            ((RectTransform)subText.transform).sizeDelta = new Vector2(1400f, 260f);
        }
        else
        {
            subText.gameObject.SetActive(false);
        }

        // Kill banner.
        float bannerLeft = bannerUntil - Time.time;
        bannerText.gameObject.SetActive(bannerLeft > 0f);
        if (bannerLeft > 0f)
        {
            float age = Time.time - bannerBorn;
            bannerText.transform.localScale = Vector3.one * (1f + Mathf.Max(0f, 0.2f - age) * 2.5f);
            bannerText.alpha = Mathf.Clamp01(bannerLeft * 2f);
        }

        // Power-up toasts, one after another.
        if (Time.time >= toastUntil && toasts.Count > 0)
        {
            var (text, color) = toasts.Dequeue();
            toastText.text = text;
            toastText.color = color;
            toastBorn = Time.time;
            toastUntil = Time.time + 2.2f;
        }
        float toastLeft = toastUntil - Time.time;
        toastText.gameObject.SetActive(toastLeft > 0f);
        if (toastLeft > 0f)
        {
            float age = Time.time - toastBorn;
            ((RectTransform)toastText.transform).anchoredPosition = new Vector2(0f, -230f + Mathf.Min(age, 0.3f) * 100f);
            toastText.alpha = Mathf.Clamp01(toastLeft * 2f);
            toastText.transform.localScale = Vector3.one * (1f + Mathf.Max(0f, 0.15f - age) * 3f);
        }
    }

    private void Big(string text, Color color, float seconds)
    {
        bigText.text = text;
        bigText.color = color;
        bigUntil = Time.time + seconds;
    }

    private void Banner(string text, Color color)
    {
        bannerText.text = text;
        bannerText.color = color;
        bannerBorn = Time.time;
        bannerUntil = Time.time + 1.8f;
    }

    // Names and health bars over the other players.
    private void UpdatePlates(PlayerHealth localHealth)
    {
        var camera = Camera.main;
        stalePlates.Clear();
        foreach (var pair in plates) if (pair.Key == null || !PlayerHealth.All.Contains(pair.Key)) stalePlates.Add(pair.Key);
        foreach (var gone in stalePlates)
        {
            if (plates.TryGetValue(gone, out var plate) && plate.rect != null) Destroy(plate.rect.gameObject);
            plates.Remove(gone);
        }

        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player == localHealth) continue;
            if (!plates.TryGetValue(player, out var plate))
            {
                var root = Rect(plateLayer, "Plate", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0f), Vector2.zero, new Vector2(160f, 50f));
                var name = Text(root, "Name", "", 22, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 14f), new Vector2(200f, 30f));
                var back = Panel(root, "Bar", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 2f), new Vector2(110f, 10f), new Color(0f, 0f, 0f, 0.6f));
                var fill = Fill(back.rectTransform, Color.green);
                var shieldBar = Fill(back.rectTransform, new Color(0.35f, 0.65f, 1f));
                ((RectTransform)shieldBar.transform).sizeDelta = new Vector2(0f, -6f);
                ((RectTransform)shieldBar.transform).anchoredPosition = new Vector2(0f, 3f);
                plate = (root, name, fill, shieldBar);
                plates[player] = plate;
            }

            bool visible = camera != null && !player.IsDead;
            Vector3 screen = Vector3.zero;
            if (visible)
            {
                screen = camera.WorldToScreenPoint(player.transform.position + Vector3.up * 2.5f);
                visible = screen.z > 0f;
            }
            plate.rect.gameObject.SetActive(visible);
            if (!visible) continue;

            plate.rect.position = screen;
            ulong id = PartyPlayer.IdOf(player);
            plate.name.text = NameOf(id);
            plate.name.color = ColorOf(id);
            float fraction = Mathf.Clamp01(player.HealthValue / Mathf.Max(1f, player.MaxHealth));
            SetFill(plate.fill, fraction);
            plate.fill.color = Color.Lerp(new Color(1f, 0.25f, 0.2f), new Color(0.3f, 0.95f, 0.4f), fraction);
            float shield = player.TryGetComponent(out PlayerPowerUps powerUps) ? powerUps.Shield : 0f;
            SetFill(plate.shield, Mathf.Clamp01(shield / 150f));
            plate.shield.gameObject.SetActive(shield > 0f);
        }
    }

    private void Number(Vector3 world, string text, Color color, float size)
    {
        TextMeshProUGUI label = numberPool.Count > 0 ? numberPool.Pop() : Text(canvasRect, "Number", "", size, color, TextAlignmentOptions.Center, Vector2.zero, new Vector2(400f, 60f));
        label.gameObject.SetActive(true);
        label.text = text;
        label.color = color;
        label.fontSize = size;
        Vector3 jitter = new Vector3(Random.Range(-0.3f, 0.3f), 0f, Random.Range(-0.3f, 0.3f));
        numbers.Add((label, world + jitter, Time.time, 1.1f));
    }

    private void UpdateNumbers()
    {
        var camera = Camera.main;
        for (int i = numbers.Count - 1; i >= 0; i--)
        {
            var number = numbers[i];
            float age = Time.time - number.born;
            if (age >= number.life || camera == null)
            {
                number.text.gameObject.SetActive(false);
                numberPool.Push(number.text);
                numbers.RemoveAt(i);
                continue;
            }
            Vector3 screen = camera.WorldToScreenPoint(number.world + Vector3.up * age * 1.2f);
            number.text.gameObject.SetActive(screen.z > 0f);
            number.text.transform.position = screen;
            number.text.alpha = Mathf.Clamp01((number.life - age) * 3f);
            number.text.transform.localScale = Vector3.one * (1f + Mathf.Max(0f, 0.12f - age) * 4f);
        }
    }

    // Arrows at the screen edge pointing at the nearest balloons that are out of view.
    private readonly List<(PowerUpBalloon balloon, float distance)> nearBalloons = new List<(PowerUpBalloon, float)>();

    private void UpdateMarkers(PlayerHealth localHealth)
    {
        var camera = Camera.main;
        int used = 0;
        nearBalloons.Clear();
        if (camera != null && localHealth != null && !localHealth.IsDead && match.Phase == MatchPhase.Playing)
        {
            Vector3 me = localHealth.transform.position;
            foreach (var balloon in PowerUpBalloon.All)
            {
                if (balloon == null || balloon.Content == PowerUpType.None) continue;
                float distance = Vector3.Distance(me, balloon.transform.position);
                if (distance <= 40f) nearBalloons.Add((balloon, distance));
            }
            nearBalloons.Sort((a, b) => a.distance.CompareTo(b.distance));
        }

        Vector2 size = canvasRect.rect.size;
        foreach (var (balloon, distance) in nearBalloons)
        {
            if (used >= 2) break;
            Vector3 screen = camera.WorldToScreenPoint(balloon.transform.position);
            bool behind = screen.z < 0f;
            if (behind) screen = -screen;
            Vector2 viewport = new Vector2(screen.x / Screen.width, screen.y / Screen.height);
            if (!behind && viewport.x > 0.03f && viewport.x < 0.97f && viewport.y > 0.03f && viewport.y < 0.97f) continue;

            Vector2 fromCenter = viewport - new Vector2(0.5f, 0.5f);
            if (fromCenter.sqrMagnitude < 1e-6f) fromCenter = Vector2.down;
            float scale = 0.45f / Mathf.Max(Mathf.Abs(fromCenter.x), Mathf.Abs(fromCenter.y));
            Vector2 edge = new Vector2(0.5f, 0.5f) + fromCenter * scale;
            edge = new Vector2(Mathf.Clamp(edge.x, 0.05f, 0.95f), Mathf.Clamp(edge.y, 0.18f, 0.8f));

            if (used >= markers.Count)
            {
                var root = Rect(canvasRect, "Marker", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(40f, 40f));
                var arrow = Rect(root, "Arrow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(34f, 34f));
                var image = arrow.gameObject.AddComponent<Image>();
                image.sprite = TriangleSprite();
                image.raycastTarget = false;
                var label = Text(root, "Label", "", 17, Color.white, TextAlignmentOptions.Center, new Vector2(0f, -30f), new Vector2(160f, 24f));
                markers.Add((root, label));
            }
            var marker = markers[used++];
            marker.rect.gameObject.SetActive(true);
            marker.rect.anchoredPosition = new Vector2(edge.x * size.x, edge.y * size.y);
            var info = PowerUpCatalog.Get(balloon.Content);
            var pointer = marker.rect.GetChild(0);
            pointer.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(fromCenter.y, fromCenter.x) * Mathf.Rad2Deg);
            pointer.GetComponent<Image>().color = info.Color;
            pointer.localScale = Vector3.one * (1f + Mathf.Sin(Time.time * 6f) * 0.08f);
            marker.label.text = $"{info.Name} {Mathf.RoundToInt(distance)}m";
            marker.label.color = info.Color;
            // Keep the words inside the screen at the left and right edges.
            marker.label.rectTransform.anchoredPosition = new Vector2(edge.x < 0.2f ? 60f : edge.x > 0.8f ? -60f : 0f, -30f);
        }
        for (int i = used; i < markers.Count; i++) markers[i].rect.gameObject.SetActive(false);
    }

    private static Sprite s_Triangle;

    // A rounded triangle pointing right, for the balloon markers.
    private static Sprite TriangleSprite()
    {
        if (s_Triangle != null) return s_Triangle;
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size, v = (y + 0.5f) / size - 0.5f;
            // Inside when left of the tip and within the narrowing half-height.
            float halfHeight = (0.92f - u) * 0.55f;
            float inside = Mathf.Min(u - 0.08f, halfHeight - Mathf.Abs(v)) * size;
            pixels[y * size + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(inside + 0.5f) * 255f));
        }
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        s_Triangle = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        return s_Triangle;
    }

    // ---------------------------------------------------------------- UI building blocks

    private RectTransform Rect(RectTransform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        return rect;
    }

    private Image Panel(RectTransform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size, Color color, bool round = true)
    {
        var rect = Rect(parent, name, anchorMin, anchorMax, pivot, position, size);
        var image = rect.gameObject.AddComponent<Image>();
        if (round && rounded != null)
        {
            image.sprite = rounded;
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = 2f;
        }
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private Image Fill(RectTransform parent, Color color)
    {
        var rect = Rect(parent, "Fill", Vector2.zero, Vector2.one, new Vector2(0f, 0.5f), Vector2.zero, Vector2.zero);
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    private static void SetFill(Image fill, float fraction)
    {
        var rect = (RectTransform)fill.transform;
        rect.anchorMax = new Vector2(Mathf.Clamp01(fraction), 1f);
    }

    private TextMeshProUGUI Text(RectTransform parent, string name, string text, float size, Color color, TextAlignmentOptions alignment,
        Vector2 position, Vector2 box, Vector2? anchor = null)
    {
        Vector2 at = anchor ?? new Vector2(0.5f, 0.5f);
        var rect = Rect(parent, name, at, at, at, position, box);
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        if (font != null) label.font = font;
        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.raycastTarget = false;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.outlineWidth = 0.18f;
        label.outlineColor = new Color32(0, 0, 0, 180);
        return label;
    }
}
