using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

/// <summary>
/// The menus that live over every screen, made once and kept across scenes: the Esc menu, settings,
/// the controls card, yes/no questions and notices. It also watches the connection during a match and
/// tells the player when the host has gone, with a way back to the lobby.
/// The match never pauses (it is online); while a menu is open the player's own character ignores input.
/// </summary>
public class GameShell : MonoBehaviour
{
    public const string TitleScene = "Auth";
    public const string LobbyScene = "Lobby";

    public static GameShell Instance { get; private set; }

    /// <summary>True while a menu covers the game: gameplay should ignore the mouse and keys.</summary>
    public static bool InputBlocked => Instance != null && Instance.stack.Count > 0;

    private class MenuScreen
    {
        public Func<RectTransform> Build;
        public bool Sticky; // Esc does not close it
        public RectTransform Root;
        public GameObject LastSelected;
    }

    private readonly List<MenuScreen> stack = new List<MenuScreen>();
    private RectTransform canvas;
    private UnityEngine.UI.Image dim;
    private NetworkManager watched;
    private bool leaving;

    private static string SceneName => SceneManager.GetActiveScene().name;
    private static bool InMatch => SceneName != TitleScene && SceneName != LobbyScene;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        if (Instance != null) return;
        var host = new GameObject("GameShell");
        DontDestroyOnLoad(host);
        host.AddComponent<GameShell>();
    }

    private void Awake()
    {
        Instance = this;
        canvas = ShellUI.Canvas(gameObject, 200);
        dim = ShellUI.Panel(canvas, "Dim", ShellUI.Dim, false);
        dim.rectTransform.Stretch();
        dim.raycastTarget = true;
        dim.gameObject.SetActive(false);

        SceneManager.sceneLoaded += OnSceneLoaded;
        Loc.Changed += Rebuild;
        Application.quitting += OnQuitting;
        EnsureEventSystem();
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        Loc.Changed -= Rebuild;
        Application.quitting -= OnQuitting;
        if (watched != null) watched.OnClientStopped -= OnClientStopped;
        if (Instance == this) Instance = null;
    }

    private void OnQuitting() => leaving = true;

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode != LoadSceneMode.Single) return;
        CloseAll();
        leaving = false;
        EnsureEventSystem();
    }

    /// <summary>Menus need an EventSystem; a scene without one gets a plain one.</summary>
    private static void EnsureEventSystem()
    {
        if (EventSystem.current != null || FindFirstObjectByType<EventSystem>() != null) return;
        var go = new GameObject("EventSystem", typeof(EventSystem));
        go.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
    }

    private void Update()
    {
        WatchConnection();

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (stack.Count > 0) Back();
            else if (SceneName != TitleScene) OpenMenu();
        }

        // Keep something picked, so the keys and a pad always have a place to start.
        if (stack.Count > 0 && EventSystem.current != null)
        {
            var top = stack[stack.Count - 1];
            var picked = EventSystem.current.currentSelectedGameObject;
            if (picked != null && picked.activeInHierarchy && picked.transform.IsChildOf(top.Root)) top.LastSelected = picked;
            else SelectIn(top); // nothing picked, or something under the menu
        }
    }

    // ---------------------------------------------------------------- stack

    private void Push(Func<RectTransform> build, bool sticky = false)
    {
        if (stack.Count > 0) stack[stack.Count - 1].Root.gameObject.SetActive(false);
        var screen = new MenuScreen { Build = build, Sticky = sticky };
        screen.Root = build();
        stack.Add(screen);
        dim.gameObject.SetActive(true);
        SelectIn(screen);
    }

    /// <summary>Closes the top menu, as Esc does, unless it must be answered.</summary>
    public void Back()
    {
        if (stack.Count == 0 || stack[stack.Count - 1].Sticky) return;
        Pop();
    }

    private void Pop()
    {
        if (stack.Count == 0) return;
        var top = stack[stack.Count - 1];
        stack.RemoveAt(stack.Count - 1);
        Destroy(top.Root.gameObject);
        if (stack.Count > 0)
        {
            var below = stack[stack.Count - 1];
            below.Root.gameObject.SetActive(true);
            SelectIn(below);
        }
        else
        {
            dim.gameObject.SetActive(false);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }
    }

    public void CloseAll()
    {
        foreach (var screen in stack) if (screen.Root != null) Destroy(screen.Root.gameObject);
        stack.Clear();
        if (dim != null) dim.gameObject.SetActive(false);
    }

    /// <summary>Writes every open menu again in the new language, keeping the same place in it.</summary>
    private void Rebuild()
    {
        for (int i = 0; i < stack.Count; i++)
        {
            var screen = stack[i];
            string picked = screen.LastSelected != null ? PathIn(screen.Root, screen.LastSelected.transform) : null;
            Destroy(screen.Root.gameObject);
            screen.Root = screen.Build();
            screen.Root.gameObject.SetActive(i == stack.Count - 1);
            var again = picked != null ? screen.Root.Find(picked) : null;
            screen.LastSelected = again != null ? again.gameObject : null;
        }
        if (stack.Count > 0) SelectIn(stack[stack.Count - 1]);
    }

    private static string PathIn(Transform root, Transform child)
    {
        string path = child.name;
        for (var t = child.parent; t != null && t != root; t = t.parent) path = t.name + "/" + path;
        return path;
    }

    private static void SelectIn(MenuScreen screen)
    {
        if (EventSystem.current == null || screen.Root == null) return;
        GameObject target = screen.LastSelected != null && screen.LastSelected.activeInHierarchy ? screen.LastSelected : null;
        if (target == null)
        {
            foreach (var selectable in screen.Root.GetComponentsInChildren<UnityEngine.UI.Selectable>())
            {
                if (!selectable.IsInteractable() || selectable.navigation.mode == UnityEngine.UI.Navigation.Mode.None) continue;
                target = selectable.gameObject;
                break;
            }
        }
        EventSystem.current.SetSelectedGameObject(target);
    }

    // ---------------------------------------------------------------- menus

    /// <summary>The Esc menu. In a match: resume, controls, settings, leave, quit. In the lobby: resume, settings, quit.</summary>
    public void OpenMenu() => Push(BuildMenu);

    public void OpenSettings() => Push(BuildSettings);

    public void OpenControls() => Push(BuildControls);

    public void Confirm(string title, string body, string yes, Action onYes) => Push(() => BuildQuestion(title, body, yes, onYes));

    /// <summary>The practice card: how many bots, how good, then start.</summary>
    public void OpenPractice() => Push(BuildPractice);

    /// <summary>Opens the archer picker.</summary>
    public void OpenCharacters() => Push(BuildCharacters);

    private RectTransform BuildMenu()
    {
        bool match = InMatch;
        var buttons = new List<(string label, ShellUI.Style style, Action action)>
        {
            ("RESUME", ShellUI.Style.Primary, Pop),
        };
        if (match) buttons.Add(("CONTROLS", ShellUI.Style.Secondary, OpenControls));
        buttons.Add(("SETTINGS", ShellUI.Style.Secondary, OpenSettings));
        if (match) buttons.Add((MatchSetup.Practice ? "LEAVE PRACTICE" : "LEAVE MATCH", ShellUI.Style.Danger, AskLeave));
        else buttons.Add(("MAIN MENU", ShellUI.Style.Secondary, LeaveToTitle));
        buttons.Add(("QUIT GAME", ShellUI.Style.Danger, AskQuit));

        float height = (match ? 180f : 130f) + buttons.Count * 92f + 24f;
        var card = ShellUI.Card(canvas, "Menu", new Vector2(620f, height));
        var title = ShellUI.Text(card, "Title", Loc.T("MENU"), ShellUI.Heading, ShellUI.Accent);
        title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(560f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 8f;

        float y = -130f;
        if (match)
        {
            var note = ShellUI.Text(card, "Note", Loc.T("The match keeps running while this menu is open."), ShellUI.Caption, ShellUI.TextDim);
            note.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -110f), new Vector2(540f, 40f));
            y -= 50f;
        }
        foreach (var (label, style, action) in buttons)
        {
            var button = ShellUI.Button(card, label, Loc.T(label), style, new Vector2(460f, 72f), () => action());
            ((RectTransform)button.transform).Place(new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(460f, 72f));
            y -= 92f;
        }
        return card;
    }

    private RectTransform BuildSettings()
    {
        var card = ShellUI.Card(canvas, "Settings", new Vector2(1240f, 1060f));
        var title = ShellUI.Text(card, "Title", Loc.T("SETTINGS"), ShellUI.Heading, ShellUI.Accent);
        title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -34f), new Vector2(1100f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 8f;

        var list = ShellUI.Rect(card, "Rows").Place(new Vector2(0.5f, 1f), new Vector2(0f, -120f), new Vector2(1120f, 820f));
        var layout = list.gameObject.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
        layout.spacing = 8f;
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        Section(list, "GAME");
        var languages = new[] { Loc.NameOf(GameLanguage.English), Loc.NameOf(GameLanguage.Turkish) };
        ShellUI.ChoiceRow(list, Loc.T("Language"), languages, (int)Loc.Language, i => GameSettings.SetLanguage((GameLanguage)i), out _);
        ShellUI.ChoiceRow(list, Loc.T("Sealed arrows"), new[] { Loc.T("Off"), Loc.T("On") }, GameSettings.SealedArrows ? 1 : 0, i => GameSettings.SetSealedArrows(i == 1), out _);

        Section(list, "AUDIO");
        ShellUI.SliderRow(list, Loc.T("Master volume"), GameSettings.MasterVolume, GameSettings.SetMasterVolume, out _);
        ShellUI.SliderRow(list, Loc.T("Music volume"), GameSettings.MusicVolume, GameSettings.SetMusicVolume, out _);
        ShellUI.SliderRow(list, Loc.T("Effects volume"), GameSettings.EffectsVolume, GameSettings.SetEffectsVolume, out _);

        Section(list, "DISPLAY");
        var resolutions = GameSettings.Resolutions();
        var sizeNames = resolutions.ConvertAll(r => $"{r.x} × {r.y}");
        int sizeIndex = Mathf.Max(0, resolutions.IndexOf(GameSettings.Resolution));
        ShellUI.ChoiceRow(list, Loc.T("Display mode"), Array.ConvertAll(GameSettings.DisplayModeNames, Loc.T), GameSettings.DisplayMode,
            i => GameSettings.SetDisplay(i, GameSettings.Resolution), out _);
        ShellUI.ChoiceRow(list, Loc.T("Resolution"), sizeNames, sizeIndex,
            i => GameSettings.SetDisplay(GameSettings.DisplayMode, resolutions[i]), out _);
        ShellUI.ChoiceRow(list, Loc.T("Graphics quality"), Array.ConvertAll(GameSettings.QualityNames, Loc.T), GameSettings.Quality, GameSettings.SetQuality, out _);
        ShellUI.ChoiceRow(list, Loc.T("VSync"), new[] { Loc.T("Off"), Loc.T("On") }, GameSettings.VSync ? 1 : 0, i => GameSettings.SetVSync(i == 1), out _);

        var hint = ShellUI.Text(card, "Hint", Loc.T("Changes are saved as you make them."), ShellUI.Caption, ShellUI.TextFaint, TextAlignmentOptions.Left);
        hint.rectTransform.Place(new Vector2(0f, 0f), new Vector2(64f, 52f), new Vector2(560f, 40f));

        var reset = ShellUI.Button(card, "Reset", Loc.T("RESET"), ShellUI.Style.Secondary, new Vector2(240f, 72f), () =>
        {
            GameSettings.ResetToDefaults();
            Rebuild();
        });
        ((RectTransform)reset.transform).Place(new Vector2(1f, 0f), new Vector2(-330f, 36f), new Vector2(240f, 72f));
        var back = ShellUI.Button(card, "Back", Loc.T("BACK"), ShellUI.Style.Primary, new Vector2(240f, 72f), Pop);
        ((RectTransform)back.transform).Place(new Vector2(1f, 0f), new Vector2(-60f, 36f), new Vector2(240f, 72f));
        return card;
    }

    private static void Section(Transform list, string name)
    {
        var text = ShellUI.Text(list, name, Loc.T(name), ShellUI.Caption, ShellUI.Sky, TextAlignmentOptions.BottomLeft);
        text.rectTransform.sizeDelta = new Vector2(0f, 40f);
        text.fontStyle = FontStyles.Bold;
        text.characterSpacing = 10f;
        text.margin = new Vector4(8f, 0f, 0f, 2f);
    }

    private RectTransform BuildControls()
    {
        var card = ShellUI.Card(canvas, "Controls", new Vector2(1000f, 760f));
        var title = ShellUI.Text(card, "Title", Loc.T("CONTROLS"), ShellUI.Heading, ShellUI.Accent);
        title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -34f), new Vector2(900f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 8f;
        var body = ShellUI.Text(card, "Body", ControlsText(), ShellUI.Body, ShellUI.TextMain, TextAlignmentOptions.TopLeft);
        body.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -130f), new Vector2(880f, 500f));
        body.lineSpacing = 18f;
        var back = ShellUI.Button(card, "Back", Loc.T("BACK"), ShellUI.Style.Primary, new Vector2(240f, 72f), Pop);
        ((RectTransform)back.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 36f), new Vector2(240f, 72f));
        return card;
    }

    /// <summary>The controls, as the match's help card and the controls menu show them.</summary>
    public static string ControlsText() =>
        Loc.T("<b>Left click</b>: press, pull back, let go for a straight shot") + "\n" +
        Loc.T("<b>Right click</b>: press, pull back, let go for an arcing shot") + "\n" +
        Loc.T("Pull further for a stronger shot; let go unpulled to cancel") + "\n" +
        Loc.T("Full draw, then let go at once: PERFECT shot. 3 hits in a row: a piercing arrow") + "\n" +
        Loc.T("<b>WASD</b>: run   <b>Shift</b>: sprint   <b>Space</b>: jump   <b>Q / E</b>: camera") + "\n" +
        Loc.T("<b>Ctrl / F</b>: dash   <b>Wheel</b>: zoom   <b>Tab</b>: scores   <b>F1</b>: help   <b>Esc</b>: menu") + "\n" +
        (PartyMatch.SealsOn ? Loc.T("Let go with an opponent under the line (an arc locks onto one): the arrow is sealed and follows them. Dash to shake one off") + "\n" : "") +
        Loc.T("Shoot balloons for power-ups, shoot ropes to drop traps, blow up barrels!");

    private static readonly string[] s_PracticeTopics =
    {
        "Straight and arcing shots",
        "Balloons: power-ups",
        "Traps: shoot the rope to drop them",
        "Red barrels: explosions",
    };

    private RectTransform BuildPractice()
    {
        var card = ShellUI.Card(canvas, "Practice", new Vector2(1000f, 540f));
        var title = ShellUI.Text(card, "Title", Loc.T("PRACTICE"), ShellUI.Heading, ShellUI.Accent);
        title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(900f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 8f;
        var note = ShellUI.Text(card, "Note", Loc.T("Shoot at target dummies on your own and learn the game step by step."), ShellUI.Body, ShellUI.TextDim);
        note.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -112f), new Vector2(880f, 40f));

        // What the tutorial goes through.
        for (int i = 0; i < s_PracticeTopics.Length; i++)
        {
            var row = ShellUI.Panel(card, "Topic" + i, ShellUI.RowIdle);
            row.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -172f - i * 64f), new Vector2(880f, 54f));
            var dot = ShellUI.Panel(row.transform, "Dot", ShellUI.Accent);
            dot.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(26f, 0f), new Vector2(14f, 14f));
            var text = ShellUI.Text(row.transform, "Text", Loc.T(s_PracticeTopics[i]), ShellUI.Body, ShellUI.TextMain, TextAlignmentOptions.Left);
            text.rectTransform.Place(new Vector2(0f, 0.5f), new Vector2(60f, 0f), new Vector2(800f, 50f));
        }

        var back = ShellUI.Button(card, "Back", Loc.T("BACK"), ShellUI.Style.Secondary, new Vector2(260f, 76f), Pop);
        ((RectTransform)back.transform).Place(new Vector2(0f, 0f), new Vector2(60f, 40f), new Vector2(260f, 76f));
        var start = ShellUI.Button(card, "Start", Loc.T("START"), ShellUI.Style.Primary, new Vector2(320f, 76f), StartPractice);
        ((RectTransform)start.transform).Place(new Vector2(1f, 0f), new Vector2(-60f, 40f), new Vector2(320f, 76f));
        return card;
    }

    private void StartPractice()
    {
        if (leaving) return;
        CloseAll();
        if (!LocalMatch.StartPractice()) CanvasUtilities.Instance?.ShowError("Could not start the practice match.");
    }

    // Four live archers side by side; the chosen one turns and has a gold frame.
    private RectTransform BuildCharacters()
    {
        var card = ShellUI.Card(canvas, "Characters", new Vector2(1320f, 780f));
        var title = ShellUI.Text(card, "Title", Loc.T("CHOOSE YOUR ARCHER"), ShellUI.Heading, ShellUI.Accent);
        title.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(1200f, 70f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 8f;
        var note = ShellUI.Text(card, "Note", Loc.T("Only the look changes: every archer plays the same."), ShellUI.Body, ShellUI.TextDim);
        note.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -108f), new Vector2(1200f, 40f));

        var frames = new UnityEngine.UI.Image[Characters.Count];
        var previews = new CharacterPreview[Characters.Count];
        var tags = new TextMeshProUGUI[Characters.Count];
        void Mark()
        {
            for (int i = 0; i < Characters.Count; i++)
            {
                bool chosen = i == GameSettings.Character;
                frames[i].enabled = chosen;
                previews[i].Spin = chosen;
                tags[i].text = chosen ? Loc.T("CHOSEN") : "";
            }
        }

        ShellButton chosenButton = null;
        for (int i = 0; i < Characters.Count; i++)
        {
            int model = i;
            var at = new Vector2((i - 1.5f) * 300f, -170f);
            frames[i] = ShellUI.Panel(card, "Frame" + i, ShellUI.Accent);
            frames[i].rectTransform.Place(new Vector2(0.5f, 1f), at + new Vector2(0f, 7f), new Vector2(284f, 474f));
            var tile = ShellUI.Button(card, "Tile" + i, "", ShellUI.Style.Secondary, new Vector2(270f, 460f), () =>
            {
                GameSettings.SetCharacter(model);
                Mark();
            });
            ((RectTransform)tile.transform).Place(new Vector2(0.5f, 1f), at, new Vector2(270f, 460f));
            previews[i] = CharacterPreview.Create(tile.transform, "Preview", model, new Vector2(250f, 360f), new Color(0.07f, 0.085f, 0.15f, 1f));
            ((RectTransform)previews[i].transform).Place(new Vector2(0.5f, 1f), new Vector2(0f, -10f), new Vector2(250f, 360f));
            var name = ShellUI.Text(tile.transform, "Name", Characters.Name(model), ShellUI.Label, ShellUI.TextMain);
            name.rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0f, 42f), new Vector2(250f, 44f));
            name.fontStyle = FontStyles.Bold;
            tags[i] = ShellUI.Text(tile.transform, "Tag", "", ShellUI.Caption, ShellUI.Accent);
            tags[i].rectTransform.Place(new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(250f, 28f));
            tags[i].fontStyle = FontStyles.Bold;
            tags[i].characterSpacing = 6f;
            if (i == GameSettings.Character) chosenButton = tile;
        }
        Mark();

        var done = ShellUI.Button(card, "Done", Loc.T("DONE"), ShellUI.Style.Primary, new Vector2(320f, 76f), Pop);
        ((RectTransform)done.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 40f), new Vector2(320f, 76f));
        // Frames behind every tile; the chosen tile first, where the keyboard starts.
        // (A card's first two children are its shadow and its body.)
        foreach (var frame in frames) frame.transform.SetSiblingIndex(2);
        if (chosenButton != null) chosenButton.transform.SetSiblingIndex(2 + Characters.Count);
        return card;
    }

    private RectTransform BuildQuestion(string title, string body, string yes, Action onYes, string no = "STAY", bool canSayNo = true)
    {
        var card = ShellUI.Card(canvas, "Question", new Vector2(760f, 380f));
        var heading = ShellUI.Text(card, "Title", Loc.T(title), ShellUI.Heading * 0.8f, ShellUI.Accent);
        heading.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -40f), new Vector2(680f, 60f));
        heading.fontStyle = FontStyles.Bold;
        heading.characterSpacing = 4f;
        var text = ShellUI.Text(card, "Body", Loc.T(body), ShellUI.Body, ShellUI.TextDim);
        text.rectTransform.Place(new Vector2(0.5f, 1f), new Vector2(0f, -120f), new Vector2(660f, 110f));

        var yesButton = ShellUI.Button(card, "Yes", Loc.T(yes), canSayNo ? ShellUI.Style.Danger : ShellUI.Style.Primary, new Vector2(280f, 72f), () => onYes());
        if (canSayNo)
        {
            var noButton = ShellUI.Button(card, "No", Loc.T(no), ShellUI.Style.Primary, new Vector2(280f, 72f), Pop);
            ((RectTransform)noButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(160f, 40f), new Vector2(280f, 72f));
            ((RectTransform)yesButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(-160f, 40f), new Vector2(280f, 72f));
            noButton.transform.SetSiblingIndex(yesButton.transform.GetSiblingIndex()); // the safe answer is picked first
        }
        else
        {
            ((RectTransform)yesButton.transform).Place(new Vector2(0.5f, 0f), new Vector2(0f, 40f), new Vector2(360f, 72f));
        }
        return card;
    }

    // ---------------------------------------------------------------- leaving

    private void AskLeave()
    {
        if (MatchSetup.Practice)
        {
            Confirm("LEAVE PRACTICE?", "You will go back to the main menu.", "LEAVE", LeaveToTitle);
            return;
        }
        var network = NetworkManager.Singleton;
        bool hosting = network != null && network.IsHost && network.ConnectedClientsIds.Count > 1;
        Confirm("LEAVE THE MATCH?",
            hosting ? "You are hosting this match. Everyone will be sent back to the lobby." : "You will go back to the lobby.",
            "LEAVE", LeaveToLobby);
    }

    private void AskQuit()
    {
        var network = NetworkManager.Singleton;
        bool hosting = InMatch && network != null && network.IsHost && network.ConnectedClientsIds.Count > 1;
        Confirm("QUIT THE GAME?", hosting ? "You are hosting this match. Everyone will be sent back to the lobby." : "", "QUIT", Quit);
    }

    /// <summary>Quits the game; in the editor it ends Play mode.</summary>
    public static void Quit()
    {
        if (Instance != null) Instance.leaving = true;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    /// <summary>Leaves the match and the lobby, then shows the lobby list. A practice match goes back to the main menu.</summary>
    public void LeaveToLobby()
    {
        if (leaving) return;
        if (MatchSetup.Practice)
        {
            LeaveToTitle();
            return;
        }
        StartCoroutine(Leave());
    }

    /// <summary>Leaves any match and lobby, then shows the title screen.</summary>
    public void LeaveToTitle()
    {
        if (leaving) return;
        StartCoroutine(LeaveForTitle());
    }

    private IEnumerator LeaveForTitle()
    {
        leaving = true;
        CloseAll();
        using (new Load("Going back to the main menu..."))
        {
            var network = NetworkManager.Singleton;
            if (network != null && (network.IsListening || network.ShutdownInProgress))
            {
                network.Shutdown();
                float until = Time.realtimeSinceStartup + 5f;
                while (network != null && network.ShutdownInProgress && Time.realtimeSinceStartup < until) yield return null;
            }
            Task left = MatchmakingService.LeaveLobby();
            float wait = Time.realtimeSinceStartup + 5f;
            while (!left.IsCompleted && Time.realtimeSinceStartup < wait) yield return null;

            // The title scene brings its own NetworkManager; the one kept from before would be a second.
            if (network != null) Destroy(network.gameObject);
            yield return null;
            MatchSetup.Clear();
            var load = SceneManager.LoadSceneAsync(TitleScene);
            while (load != null && !load.isDone) yield return null;
        }
        leaving = false;
    }

    private IEnumerator Leave()
    {
        leaving = true;
        CloseAll();
        using (new Load("Leaving the match..."))
        {
            var network = NetworkManager.Singleton;
            if (network != null && (network.IsListening || network.ShutdownInProgress))
            {
                network.Shutdown();
                float until = Time.realtimeSinceStartup + 5f;
                while (network != null && network.ShutdownInProgress && Time.realtimeSinceStartup < until) yield return null;
            }
            Task left = MatchmakingService.LeaveLobby();
            float wait = Time.realtimeSinceStartup + 5f;
            while (!left.IsCompleted && Time.realtimeSinceStartup < wait) yield return null;
            MatchSetup.Clear(); // a bot match's choices must not carry into an online one
            var load = SceneManager.LoadSceneAsync(LobbyScene);
            while (load != null && !load.isDone) yield return null;
        }
        leaving = false;
    }

    private void WatchConnection()
    {
        var network = NetworkManager.Singleton;
        if (network == watched) return;
        if (watched != null) watched.OnClientStopped -= OnClientStopped;
        watched = network;
        if (watched != null) watched.OnClientStopped += OnClientStopped;
    }

    private void OnClientStopped(bool wasHost)
    {
        // The lobby handles its own goodbyes; here only a match that ends without the player asking counts.
        if (leaving || !InMatch || wasHost) return;
        CloseAll();
        Push(() => BuildQuestion("CONNECTION LOST", "The host left the match or the connection dropped.", "BACK TO LOBBY", LeaveToLobby, canSayNo: false), sticky: true);
    }
}
