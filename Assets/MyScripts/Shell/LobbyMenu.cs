using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.Netcode;
using Unity.Services.Lobbies.Models;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// The lobby in the game's own look: the list of open online matches beside the bot matches, the form to
/// create a match, and the waiting room where players get ready and the host starts. The networking stays in
/// <see cref="LobbyOrchestrator"/>; this only draws it and passes the player's choices on. Bot matches are
/// started here directly with <see cref="LocalMatch"/>, without a lobby.
/// </summary>
public class LobbyMenu : MonoBehaviour
{
    private const float k_ListRefresh = 2f; // the Lobby service allows about one query a second
    private const int k_MaxRows = 5;
    private static readonly string[] s_PlayerCounts = { "2", "3", "4", "5", "6" };
    private static readonly string[] s_BotCounts = { "0", "1", "2", "3", "4" };
    private static readonly string[] s_Skills = { "Rookie", "Easy", "Medium", "Hard", "Extreme" };
    private const float k_ColumnWidth = 790f;
    private const float k_BotRowHeight = 100f; // name, skill, then map and mode

    private RectTransform canvas, page;
    private LobbyView shown = (LobbyView)(-1);
    private float nextRefresh;
    private bool fetching;
    private List<Lobby> lobbies = new List<Lobby>();

    // List
    private RectTransform rows, botRows;
    private GameObject emptyState, offlineState;
    private string listSignature = "";
    private bool retrying;

    // Create
    private TMP_InputField nameField;
    private int playerCountIndex = 2;
    private static int botCount;
    private static int mapChoice = PartyMaps.Random;
    private static PartyMode modeChoice = PartyMode.Deathmatch;
    private static BotSkill botSkill = BotSkill.Medium;

    // Room
    private TextMeshProUGUI roomTitle, roomStatus, startHint;
    private readonly List<(UnityEngine.UI.Image stripe, TextMeshProUGUI name, TextMeshProUGUI tags, TextMeshProUGUI state, GameObject root)> seats =
        new List<(UnityEngine.UI.Image, TextMeshProUGUI, TextMeshProUGUI, TextMeshProUGUI, GameObject)>();
    private ShellButton readyButton, startButton;

    private void Start()
    {
        var host = new GameObject("LobbyCanvas");
        host.transform.SetParent(transform, false);
        canvas = ShellUI.Canvas(host, 10);
        ShellBackdrop.Create(canvas, 0.35f);

        var kicker = ShellUI.Text(canvas, "Kicker", "3D ARCHER", ShellUI.Caption, ShellUI.Sky, TextAlignmentOptions.Left);
        kicker.rectTransform.Place(new Vector2(0f, 1f), new Vector2(80f, -48f), new Vector2(600f, 30f));
        kicker.fontStyle = FontStyles.Bold;
        kicker.characterSpacing = 14f;
        TopButtons();

        LobbyOrchestrator.ViewChanged += OnViewChanged;
        LobbyOrchestrator.LobbyPlayersUpdated += OnPlayersUpdated;
        Loc.Changed += OnLanguageChanged;
        Show(LobbyOrchestrator.Instance != null ? LobbyOrchestrator.Instance.View : LobbyView.List);
    }

    private void OnDestroy()
    {
        LobbyOrchestrator.ViewChanged -= OnViewChanged;
        LobbyOrchestrator.LobbyPlayersUpdated -= OnPlayersUpdated;
        Loc.Changed -= OnLanguageChanged;
    }

    private void OnViewChanged(LobbyView view) => Show(view);

    // Menu, and the archer picker beside it: the choice is used when the next match starts.
    private void TopButtons()
    {
        var menu = ShellUI.Button(canvas, "Menu", Loc.T("MENU"), ShellUI.Style.Secondary, new Vector2(200f, 64f), () => GameShell.Instance?.OpenMenu());
        ((RectTransform)menu.transform).Place(new Vector2(1f, 1f), new Vector2(-60f, -36f), new Vector2(200f, 64f));
        var character = ShellUI.Button(canvas, "Character", Loc.T("CHARACTER"), ShellUI.Style.Secondary, new Vector2(260f, 64f), () => GameShell.Instance?.OpenCharacters());
        ((RectTransform)character.transform).Place(new Vector2(1f, 1f), new Vector2(-280f, -36f), new Vector2(260f, 64f));
    }

    private void OnLanguageChanged()
    {
        // Everything is drawn again in the new words; the typed match name survives.
        string typed = nameField != null ? nameField.text : null;
        foreach (Transform child in canvas) if (child.name == "Menu" || child.name == "Character") Destroy(child.gameObject);
        TopButtons();
        var view = shown;
        shown = (LobbyView)(-1);
        Show(view);
        if (typed != null && nameField != null) nameField.text = typed;
    }

    private void Show(LobbyView view)
    {
        if (view == shown && page != null) return;
        shown = view;
        if (page != null) Destroy(page.gameObject);
        listSignature = "";
        seats.Clear();
        page = view switch
        {
            LobbyView.Create => BuildCreate(),
            LobbyView.Room => BuildRoom(),
            _ => BuildList(),
        };
        if (view == LobbyView.List) nextRefresh = 0f;
        if (view == LobbyView.Room && LobbyOrchestrator.Instance != null) OnPlayersUpdated(null);
        SelectFirst(view == LobbyView.Room ? readyButton.gameObject : null);
    }

    private void SelectFirst(GameObject preferred = null)
    {
        if (EventSystem.current == null || GameShell.InputBlocked || page == null) return;
        if (preferred != null && preferred.activeInHierarchy)
        {
            EventSystem.current.SetSelectedGameObject(preferred);
            return;
        }
        var first = page.GetComponentsInChildren<UnityEngine.UI.Selectable>().FirstOrDefault(s => s.IsInteractable() && s.navigation.mode != UnityEngine.UI.Navigation.Mode.None);
        EventSystem.current.SetSelectedGameObject(first != null ? first.gameObject : null);
    }

    private void Update()
    {
        if (shown == LobbyView.List && !fetching && Authentication.SignedIn && Time.unscaledTime >= nextRefresh) FetchLobbies();
        if (shown == LobbyView.Room)
        {
            UpdateRoomHeader();
            if (Time.frameCount % 30 == 0) OnPlayersUpdated(null);
        }
    }

    // ---------------------------------------------------------------- list

    // Online matches on the left, bot matches on the right.
    private RectTransform BuildList()
    {
        var card = ShellUI.Card(canvas, "List", new Vector2(50f + k_ColumnWidth * 2f + 40f + 50f, 850f));
        bool online = Authentication.SignedIn;

        var left = Column(card, "Online", 50f, "ONLINE MATCHES", online ? "Join a match or create your own." : "You are offline.");
        rows = RowArea(left, 5 * 88f + 4 * 12f);
        var create = ShellUI.Button(left, "Create", Loc.T("CREATE MATCH"), ShellUI.Style.Primary, new Vector2(380f, 80f), () => LobbyOrchestrator.Instance?.ShowCreate());
        ((RectTransform)create.transform).Place(new Vector2(0f, 0f), new Vector2(0f, 40f), new Vector2(380f, 80f));
        create.gameObject.SetActive(online); // offline it could only fail

        emptyState = Notice(left, "Empty", "No open matches right now.", "Create one, or play a bot match while you wait.");
        emptyState.SetActive(online && lobbies.Count == 0);
        offlineState = Notice(left, "Offline", "No connection.", "Bot matches work offline. Online matches need the internet.");
        var retry = ShellUI.Button(offlineState.transform, "Retry", Loc.T("TRY AGAIN"), ShellUI.Style.Secondary, new Vector2(300f, 68f), RetrySignIn);
        ((RectTransform)retry.transform).Place(new Vector2(0.5f, 0.5f), new Vector2(0f, -110f), new Vector2(300f, 68f));
        offlineState.SetActive(!online);

        var divider = ShellUI.Panel(card, "Divider", new Color(1f, 1f, 1f, 0.08f), rounded: false);
        divider.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(50f + k_ColumnWidth + 19f, 0f), new Vector2(2f, 750f));

        var right = Column(card, "Bots", 50f + k_ColumnWidth + 40f, "BOT MATCHES", "Start right away. Harder further down.");
        botRows = RowArea(right, BotLobbies.MaxLobbies * k_BotRowHeight + (BotLobbies.MaxLobbies - 1) * 12f);
        FillBotRows();
        FillRows();
        return card;
    }

    private static RectTransform Column(RectTransform card, string name, float x, string heading, string note)
    {
        var column = ShellUI.Rect(card, name);
        column.anchorMin = new Vector2(0f, 0f);
        column.anchorMax = new Vector2(0f, 1f);
        column.pivot = new Vector2(0f, 0.5f);
        column.anchoredPosition = new Vector2(x, 0f);
        column.sizeDelta = new Vector2(k_ColumnWidth, 0f);

        var title = Heading(column, heading);
        title.fontSize = ShellUI.Heading * 0.8f;
        title.alignment = TextAlignmentOptions.Left;
        title.textWrappingMode = TextWrappingModes.NoWrap;
        title.rectTransform.Place(new Vector2(0f, 1f), new Vector2(0f, -36f), new Vector2(k_ColumnWidth, 60f));
        var sub = ShellUI.Text(column, "Subtitle", Loc.T(note), ShellUI.Body, ShellUI.TextDim, TextAlignmentOptions.Left);
        sub.rectTransform.Place(new Vector2(0f, 1f), new Vector2(2f, -100f), new Vector2(k_ColumnWidth, 40f));
        return column;
    }

    private static RectTransform RowArea(RectTransform column, float height)
    {
        var area = ShellUI.Rect(column, "Rows").Place(new Vector2(0f, 1f), new Vector2(0f, -160f), new Vector2(k_ColumnWidth, height));
        var layout = area.gameObject.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
        layout.spacing = 12f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return area;
    }

    // A message in the middle of the online column, for when it has no rows.
    private static GameObject Notice(RectTransform column, string name, string heading, string body)
    {
        var notice = ShellUI.Rect(column, name).Place(new Vector2(0.5f, 1f), new Vector2(0f, -250f), new Vector2(k_ColumnWidth, 200f)).gameObject;
        var title = ShellUI.Text(notice.transform, "Title", Loc.T(heading), ShellUI.Label + 4f, ShellUI.TextMain);
        title.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, 36f), new Vector2(k_ColumnWidth, 50f));
        title.fontStyle = FontStyles.Bold;
        var text = ShellUI.Text(notice.transform, "Hint", Loc.T(body), ShellUI.Body, ShellUI.TextDim);
        text.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, -24f), new Vector2(k_ColumnWidth - 40f, 70f));
        return notice;
    }

    private async void RetrySignIn()
    {
        if (retrying) return;
        retrying = true;
        using (new Load("Logging you in..."))
        {
            try
            {
                await Authentication.Login();
            }
            catch (Exception e)
            {
                Debug.LogWarning("Still offline: " + e.Message);
            }
        }
        retrying = false;
        if (this == null) return;
        if (!Authentication.SignedIn)
        {
            CanvasUtilities.Instance?.ShowError("Still no connection.");
            return;
        }
        nextRefresh = 0f;
        if (shown == LobbyView.List)
        {
            shown = (LobbyView)(-1);
            Show(LobbyView.List);
        }
    }

    // Each lobby: its name, how hard its bots are (five steps, coloured green to red), its map and mode, and how many bots.
    private void FillBotRows()
    {
        if (botRows == null) return;
        foreach (Transform child in botRows) Destroy(child.gameObject);
        foreach (var lobby in BotLobbies.All)
        {
            Color color = BotLobbies.SkillColor(lobby.Skill);
            var row = ShellUI.Panel(botRows, lobby.Id, ShellUI.RowIdle);
            row.rectTransform.sizeDelta = new Vector2(0f, k_BotRowHeight);
            var stripe = ShellUI.Panel(row.transform, "Stripe", color, rounded: false);
            stripe.rectTransform.anchorMin = Vector2.zero;
            stripe.rectTransform.anchorMax = new Vector2(0f, 1f);
            stripe.rectTransform.pivot = new Vector2(0f, 0.5f);
            stripe.rectTransform.anchoredPosition = Vector2.zero;
            stripe.rectTransform.sizeDelta = new Vector2(8f, -16f);

            var name = ShellUI.Text(row.transform, "Name", Loc.T(lobby.Name), ShellUI.Label, ShellUI.TextMain, TextAlignmentOptions.Left);
            name.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f, 26f), new Vector2(360f, 40f));
            name.fontStyle = FontStyles.Bold;
            name.textWrappingMode = TextWrappingModes.NoWrap;
            name.enableAutoSizing = true;
            name.fontSizeMin = ShellUI.Caption;
            name.fontSizeMax = ShellUI.Label;
            var where = ShellUI.Text(row.transform, "Map", PartyMaps.Describe(lobby.Map, lobby.Mode), ShellUI.Caption, ShellUI.TextDim, TextAlignmentOptions.Left);
            where.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f, -32f), new Vector2(380f, 28f));
            where.textWrappingMode = TextWrappingModes.NoWrap;

            int level = (int)lobby.Skill;
            for (int i = 0; i <= (int)BotSkill.Extreme; i++)
            {
                var pip = ShellUI.Panel(row.transform, "Pip" + i, i <= level ? color : new Color(1f, 1f, 1f, 0.12f), rounded: false);
                pip.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f + i * 24f, -4f), new Vector2(18f, 8f));
            }
            var skill = ShellUI.Text(row.transform, "Skill", Loc.T(BotLobbies.SkillName(lobby.Skill)).ToUpperInvariant(), ShellUI.Caption, color, TextAlignmentOptions.Left);
            skill.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f + 5 * 24f + 8f, -4f), new Vector2(220f, 30f));
            skill.fontStyle = FontStyles.Bold;
            skill.characterSpacing = 4f;

            var count = ShellUI.Text(row.transform, "Count", Loc.F(lobby.Bots == 1 ? "{0} bot" : "{0} bots", lobby.Bots), ShellUI.Label, ShellUI.Sky);
            count.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(-222f, 0f), new Vector2(150f, 60f));
            count.fontStyle = FontStyles.Bold;
            var target = lobby;
            var play = ShellUI.Button(row.transform, "Join", Loc.T("PLAY"), ShellUI.Style.Primary, new Vector2(190f, 64f), () => StartBotMatch(target));
            ((RectTransform)play.transform).Place(new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(190f, 64f));
        }
    }

    private void StartBotMatch(BotLobby lobby)
    {
        if (!LocalMatch.StartBotMatch(lobby)) CanvasUtilities.Instance?.ShowError("Could not start the bot match.");
    }

    private async void FetchLobbies()
    {
        fetching = true;
        nextRefresh = Time.unscaledTime + k_ListRefresh;
        try
        {
            var found = await MatchmakingService.GatherLobbies();
            // Our own match can still be listed for a moment after leaving it.
            lobbies = found.Where(l => l.HostId != Authentication.PlayerId).OrderByDescending(l => l.Players.Count).ToList();
        }
        catch (Exception e)
        {
            Debug.LogWarning("Could not list matches: " + e.Message);
        }
        fetching = false;
        if (this != null && shown == LobbyView.List) FillRows();
    }

    private void FillRows()
    {
        if (rows == null) return;
        string signature = string.Join("|", lobbies.Take(k_MaxRows).Select(l => l.Id + ":" + l.Players.Count + "/" + l.MaxPlayers + ":" + l.Name));
        if (signature == listSignature) return;
        listSignature = signature;

        string picked = EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null ? EventSystem.current.currentSelectedGameObject.transform.parent?.name : null;
        foreach (Transform child in rows) Destroy(child.gameObject);
        GameObject again = null;
        foreach (var lobby in lobbies.Take(k_MaxRows))
        {
            var row = ShellUI.Panel(rows, lobby.Id, ShellUI.RowIdle);
            row.rectTransform.sizeDelta = new Vector2(0f, 88f);
            var name = ShellUI.Text(row.transform, "Name", lobby.Name, ShellUI.Label, ShellUI.TextMain, TextAlignmentOptions.Left);
            name.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f, 14f), new Vector2(390f, 50f));
            var where = ShellUI.Text(row.transform, "Map", Describe(lobby), ShellUI.Caption, ShellUI.TextDim, TextAlignmentOptions.Left);
            where.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(32f, -24f), new Vector2(390f, 30f));
            where.textWrappingMode = TextWrappingModes.NoWrap;
            name.fontStyle = FontStyles.Bold;
            name.textWrappingMode = TextWrappingModes.NoWrap;
            name.enableAutoSizing = true;
            name.fontSizeMin = ShellUI.Caption;
            name.fontSizeMax = ShellUI.Label;
            bool full = lobby.Players.Count >= lobby.MaxPlayers;
            var count = ShellUI.Text(row.transform, "Count", $"{lobby.Players.Count} / {lobby.MaxPlayers}", ShellUI.Label, full ? ShellUI.TextFaint : ShellUI.Sky);
            count.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(-222f, 0f), new Vector2(150f, 60f));
            count.fontStyle = FontStyles.Bold;
            var target = lobby;
            var join = ShellUI.Button(row.transform, "Join", Loc.T(full ? "FULL" : "JOIN"), ShellUI.Style.Primary, new Vector2(190f, 64f), () => LobbyOrchestrator.Instance?.JoinMatch(target));
            ((RectTransform)join.transform).Place(new Vector2(1f, 0.5f), new Vector2(-16f, 0f), new Vector2(190f, 64f));
            join.Button.interactable = !full;
            if (lobby.Id == picked) again = join.gameObject;
        }
        if (emptyState != null) emptyState.SetActive(Authentication.SignedIn && lobbies.Count == 0);
        if (again != null && EventSystem.current != null) EventSystem.current.SetSelectedGameObject(again);
    }

    // The map and mode a lobby was made with: kept in its public "type" and "difficulty" fields.
    private static string Describe(Lobby lobby)
    {
        if (lobby?.Data == null) return "";
        int mode = lobby.Data.TryGetValue(Constants.GameTypeKey, out var type) && int.TryParse(type.Value, out int t) ? t : 0;
        int map = lobby.Data.TryGetValue(Constants.DifficultyKey, out var difficulty) && int.TryParse(difficulty.Value, out int d) ? d : 0;
        return PartyMaps.Describe(PartyMaps.Clamp(map), mode == (int)PartyMode.KingOfTheHill ? PartyMode.KingOfTheHill : PartyMode.Deathmatch);
    }

    // ---------------------------------------------------------------- create

    private RectTransform BuildCreate()
    {
        var card = ShellUI.Card(canvas, "Create", new Vector2(1000f, 780f));
        Heading(card, "CREATE MATCH").rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(900f, 70f));

        var list = ShellUI.Rect(card, "Rows").Place(new Vector2(0.5f, 1f), new Vector2(0f, -140f), new Vector2(880f, 480f));
        var layout = list.gameObject.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
        layout.spacing = 12f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        nameField = InputRow(list, Loc.T("Match name"), Loc.F("Archer match {0}", UnityEngine.Random.Range(100, 1000)));
        var maps = new List<string> { PartyMaps.Name(PartyMaps.Random) };
        for (int i = 0; i < PartyMaps.Count; i++) maps.Add(PartyMaps.Name(i));
        ShellUI.ChoiceRow(list, Loc.T("Map"), maps, mapChoice + 1, i => mapChoice = i - 1, out _);
        ShellUI.ChoiceRow(list, Loc.T("Mode"), new[] { PartyMaps.ModeName(PartyMode.Deathmatch), PartyMaps.ModeName(PartyMode.KingOfTheHill) },
            (int)modeChoice, i => modeChoice = (PartyMode)i, out _);
        ShellUI.ChoiceRow(list, Loc.T("Players"), s_PlayerCounts, playerCountIndex, i => playerCountIndex = i, out _);
        // Bots join when the match starts and stay on as extra opponents; they are not counted in the seats above.
        ShellUI.ChoiceRow(list, Loc.T("Bots"), s_BotCounts, Mathf.Clamp(botCount, 0, s_BotCounts.Length - 1), i => botCount = i, out _);
        ShellUI.ChoiceRow(list, Loc.T("Bot skill"), Array.ConvertAll(s_Skills, Loc.T), (int)botSkill, i => botSkill = (BotSkill)i, out _);

        var back = ShellUI.Button(card, "Back", Loc.T("BACK"), ShellUI.Style.Secondary, new Vector2(260f, 76f), () => LobbyOrchestrator.Instance?.ShowList());
        ((RectTransform)back.transform).Place(new Vector2(0f, 0f), new Vector2(60f, 40f), new Vector2(260f, 76f));
        var create = ShellUI.Button(card, "Create", Loc.T("CREATE"), ShellUI.Style.Primary, new Vector2(320f, 76f), Create);
        ((RectTransform)create.transform).Place(new Vector2(1f, 0f), new Vector2(-60f, 40f), new Vector2(320f, 76f));
        return card;
    }

    private void Create()
    {
        if (LobbyOrchestrator.Instance == null) return;
        string name = nameField != null ? nameField.text.Trim() : "";
        if (string.IsNullOrEmpty(name)) name = Loc.F("Archer match {0}", UnityEngine.Random.Range(100, 1000));
        MatchSetup.Practice = false;
        MatchSetup.Bots = botCount;
        MatchSetup.Skill = botSkill;
        MatchSetup.Map = PartyMaps.Resolve(mapChoice); // a random map is drawn now, so the list can show it
        MatchSetup.Mode = modeChoice;
        LobbyOrchestrator.Instance.CreateMatch(new LobbyData
        {
            Name = name,
            MaxPlayers = playerCountIndex + 2,
            Type = (int)MatchSetup.Mode,
            Difficulty = MatchSetup.Map,
        });
    }

    private static TMP_InputField InputRow(Transform parent, string label, string value)
    {
        var row = ShellUI.Panel(parent, label, ShellUI.RowIdle);
        row.rectTransform.sizeDelta = new Vector2(0f, 68f);
        var text = ShellUI.Text(row.transform, "Label", label, ShellUI.Body, ShellUI.TextDim, TextAlignmentOptions.Left);
        text.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(28f, 0f), new Vector2(300f, 60f));

        var box = ShellUI.Panel(row.transform, "Field", new Color(0f, 0f, 0f, 0.35f));
        box.rectTransform.Place(new Vector2(1f, 0.5f), new Vector2(-24f, 0f), new Vector2(520f, 50f));
        box.raycastTarget = true;
        var area = ShellUI.Rect(box.transform, "Text Area").Stretch();
        area.offsetMin = new Vector2(18f, 4f);
        area.offsetMax = new Vector2(-18f, -4f);
        area.gameObject.AddComponent<UnityEngine.UI.RectMask2D>();
        var placeholder = ShellUI.Text(area, "Placeholder", label, ShellUI.Label, ShellUI.TextFaint, TextAlignmentOptions.Left);
        placeholder.rectTransform.Stretch();
        placeholder.textWrappingMode = TextWrappingModes.NoWrap;
        var typed = ShellUI.Text(area, "Text", "", ShellUI.Label, ShellUI.TextMain, TextAlignmentOptions.Left);
        typed.rectTransform.Stretch();
        typed.textWrappingMode = TextWrappingModes.NoWrap;
        typed.fontStyle = FontStyles.Bold;

        var field = box.gameObject.AddComponent<TMP_InputField>();
        field.textViewport = area;
        field.textComponent = typed;
        field.placeholder = placeholder;
        field.characterLimit = 28;
        field.targetGraphic = box;
        field.transition = UnityEngine.UI.Selectable.Transition.ColorTint;
        var colors = field.colors;
        colors.highlightedColor = new Color(1.4f, 1.4f, 1.6f);
        colors.selectedColor = new Color(1.6f, 1.6f, 1.9f);
        field.colors = colors;
        field.caretColor = ShellUI.Accent;
        field.customCaretColor = true;
        field.caretWidth = 3;
        field.selectionColor = new Color(1f, 0.78f, 0.23f, 0.35f);
        field.fontAsset = ShellUI.Font;
        field.pointSize = ShellUI.Label;
        field.text = value;
        return field;
    }

    // ---------------------------------------------------------------- room

    private RectTransform BuildRoom()
    {
        var card = ShellUI.Card(canvas, "Room", new Vector2(1240f, 760f));
        roomTitle = Heading(card, "");
        roomTitle.alignment = TextAlignmentOptions.Left;
        roomTitle.textWrappingMode = TextWrappingModes.NoWrap;
        roomTitle.enableAutoSizing = true; // long names shrink instead of running off the card
        roomTitle.fontSizeMin = ShellUI.Label;
        roomTitle.fontSizeMax = ShellUI.Heading;
        roomTitle.rectTransform.Place(new Vector2(0f, 1f), new Vector2(60f, -30f), new Vector2(1120f, 80f));
        roomStatus = ShellUI.Text(card, "Status", "", ShellUI.Body, ShellUI.TextDim, TextAlignmentOptions.Left);
        roomStatus.rectTransform.Place(new Vector2(0f, 1f), new Vector2(62f, -104f), new Vector2(1000f, 40f));

        var grid = ShellUI.Rect(card, "Seats").Place(new Vector2(0.5f, 1f), new Vector2(0f, -170f), new Vector2(1120f, 380f));
        for (int i = 0; i < 6; i++)
        {
            var seat = ShellUI.Panel(grid, "Seat" + i, ShellUI.RowIdle);
            seat.rectTransform.Place(new Vector2(0f, 1f), new Vector2((i % 3) * 380f, -(i / 3) * 190f), new Vector2(360f, 170f));
            var stripe = ShellUI.Panel(seat.transform, "Stripe", Color.white);
            stripe.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(320f, 8f));
            var name = ShellUI.Text(seat.transform, "Name", "", ShellUI.Label + 2f, ShellUI.TextMain, TextAlignmentOptions.Left);
            name.rectTransform.Place(new Vector2(0f, 1f), new Vector2(24f, -36f), new Vector2(320f, 44f));
            name.fontStyle = FontStyles.Bold;
            var tags = ShellUI.Text(seat.transform, "Tags", "", ShellUI.Caption, ShellUI.Sky, TextAlignmentOptions.Left);
            tags.rectTransform.Place(new Vector2(0f, 1f), new Vector2(24f, -80f), new Vector2(320f, 28f));
            tags.fontStyle = FontStyles.Bold;
            tags.characterSpacing = 6f;
            var state = ShellUI.Text(seat.transform, "State", "", ShellUI.Body, ShellUI.TextFaint, TextAlignmentOptions.Left);
            state.rectTransform.Place(new Vector2(0f, 0f), new Vector2(24f, 18f), new Vector2(320f, 36f));
            state.fontStyle = FontStyles.Bold;
            seats.Add((stripe, name, tags, state, seat.gameObject));
        }

        var leave = ShellUI.Button(card, "Leave", Loc.T("LEAVE"), ShellUI.Style.Danger, new Vector2(240f, 76f), () => LobbyOrchestrator.Instance?.LeaveMatch());
        ((RectTransform)leave.transform).Place(new Vector2(0f, 0f), new Vector2(60f, 40f), new Vector2(240f, 76f));
        startHint = ShellUI.Text(card, "Hint", "", ShellUI.Caption, ShellUI.TextFaint, TextAlignmentOptions.Right);
        startHint.rectTransform.Place(new Vector2(1f, 0f), new Vector2(-400f, 60f), new Vector2(420f, 40f));
        readyButton = ShellUI.Button(card, "Ready", Loc.T("I'M READY"), ShellUI.Style.Primary, new Vector2(320f, 76f), () => LobbyOrchestrator.Instance?.OnReadyClicked());
        ((RectTransform)readyButton.transform).Place(new Vector2(1f, 0f), new Vector2(-60f, 40f), new Vector2(320f, 76f));
        startButton = ShellUI.Button(card, "Start", Loc.T("START MATCH"), ShellUI.Style.Primary, new Vector2(320f, 76f), () => LobbyOrchestrator.Instance?.StartMatch());
        ((RectTransform)startButton.transform).Place(new Vector2(1f, 0f), new Vector2(-60f, 40f), new Vector2(320f, 76f));
        startButton.gameObject.SetActive(false);
        UpdateRoomHeader();
        return card;
    }

    private void OnPlayersUpdated(Dictionary<ulong, bool> _)
    {
        if (shown != LobbyView.Room || seats.Count == 0 || LobbyOrchestrator.Instance == null) return;
        var network = NetworkManager.Singleton;
        ulong me = network != null ? network.LocalClientId : ulong.MaxValue;
        var players = LobbyOrchestrator.Instance.Players.OrderBy(p => p.Key).ToList();
        int max = MatchmakingService.CurrentLobby != null ? MatchmakingService.CurrentLobby.MaxPlayers : players.Count;
        for (int i = 0; i < seats.Count; i++)
        {
            var seat = seats[i];
            bool used = i < players.Count;
            seat.root.SetActive(i < Mathf.Max(players.Count, max));
            if (!used)
            {
                // A seat still free in this match.
                seat.stripe.color = new Color(1f, 1f, 1f, 0.08f);
                seat.name.text = Loc.T("Open seat");
                seat.name.color = ShellUI.TextFaint;
                seat.tags.text = "";
                seat.state.text = "";
                continue;
            }
            seat.name.color = ShellUI.TextMain;
            ulong id = players[i].Key;
            bool ready = players[i].Value;
            seat.stripe.color = PartyHud.PlayerColor(i);
            seat.name.text = Loc.F("Player {0}", i + 1);
            var tags = new List<string>();
            if (id == NetworkManager.ServerClientId) tags.Add(Loc.T("HOST"));
            if (id == me) tags.Add(Loc.T("YOU"));
            seat.tags.text = string.Join("  •  ", tags);
            seat.state.text = Loc.T(ready ? "READY" : "NOT READY");
            seat.state.color = ready ? new Color(0.45f, 1f, 0.5f) : ShellUI.TextFaint;
        }

        bool meReady = LobbyOrchestrator.Instance.Players.TryGetValue(me, out bool r) && r;
        bool allReady = players.Count > 0 && players.All(p => p.Value);
        bool hosting = network != null && network.IsHost;
        bool readyWasPicked = EventSystem.current != null && EventSystem.current.currentSelectedGameObject == readyButton.gameObject;
        readyButton.gameObject.SetActive(!meReady);
        startButton.gameObject.SetActive(hosting && meReady);
        startButton.Button.interactable = allReady;
        startHint.text = hosting && meReady && !allReady ? Loc.T("Waiting for everyone to be ready") : "";
        if (readyWasPicked && meReady && EventSystem.current != null && !GameShell.InputBlocked)
            EventSystem.current.SetSelectedGameObject(startButton.gameObject.activeSelf ? startButton.gameObject : null);
    }

    private void UpdateRoomHeader()
    {
        if (roomTitle == null) return;
        var lobby = MatchmakingService.CurrentLobby;
        roomTitle.text = lobby != null ? lobby.Name : "";
        int count = LobbyOrchestrator.Instance != null ? LobbyOrchestrator.Instance.Players.Count : 0;
        int max = lobby != null ? lobby.MaxPlayers : 0;
        bool allReady = count > 0 && LobbyOrchestrator.Instance.Players.All(p => p.Value);
        string where = lobby != null ? Describe(lobby) + "     " : "";
        roomStatus.text = where + (allReady ? Loc.T("Everyone is ready!") : Loc.F("Waiting for players... {0}/{1}", count, max));
    }

    // ---------------------------------------------------------------- helpers

    private static TextMeshProUGUI Heading(Transform card, string english)
    {
        var title = ShellUI.Text(card, "Title", Loc.T(english), ShellUI.Heading, ShellUI.Accent);
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 6f;
        return title;
    }
}
