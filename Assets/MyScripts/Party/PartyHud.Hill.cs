using TMPro;
using UnityEngine;
using UnityEngine.UI;

// King of the Hill on screen: who holds the hill and when it moves, a pointer to it, and the ring in the world.
public partial class PartyHud
{
    private static readonly Color k_HillFree = new Color(1f, 0.86f, 0.35f);
    private static readonly Color k_HillContested = new Color(1f, 0.45f, 0.2f);

    private Image hillChip;
    private TextMeshProUGUI hillState, hillTimer;
    private RectTransform hillMarker, hillPointer;
    private Image hillArrow;
    private TextMeshProUGUI hillMarkerLabel;
    private HillZoneView hillView;
    private byte hillMoves;
    private int myPoints = -1;

    private void BuildHill()
    {
        hillChip = Panel(canvasRect, "Hill", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -122f), new Vector2(400f, 66f), new Color(0.05f, 0.05f, 0.1f, 0.72f));
        hillState = Text(hillChip.rectTransform, "State", "", 25, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 11f), new Vector2(390f, 32f));
        hillTimer = Text(hillChip.rectTransform, "Timer", "", 18, new Color(1f, 1f, 1f, 0.75f), TextAlignmentOptions.Center, new Vector2(0f, -17f), new Vector2(390f, 24f));
        hillChip.gameObject.SetActive(false);

        hillMarker = Rect(canvasRect, "HillMarker", Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(48f, 48f));
        hillPointer = Rect(hillMarker, "Arrow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(42f, 42f));
        hillArrow = hillPointer.gameObject.AddComponent<Image>();
        hillArrow.sprite = TriangleSprite();
        hillArrow.raycastTarget = false;
        hillMarkerLabel = Text(hillMarker, "Label", "", 19, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 38f), new Vector2(200f, 26f));
        hillMarker.gameObject.SetActive(false);
    }

    private void UpdateHill(PlayerHealth localHealth, ulong me)
    {
        bool hillMatch = match.IsHill;
        bool on = hillMatch && match.Phase != MatchPhase.Ended;
        hillChip.gameObject.SetActive(on);
        if (hillMatch && hillView == null) hillView = HillZoneView.Create(match.HillRadius);
        if (!on)
        {
            if (hillView != null) hillView.Show(default, Color.white, false, 99f, false);
            hillMarker.gameObject.SetActive(false);
            myPoints = -1;
            return;
        }

        var hill = match.Hill;
        bool playing = match.Phase == MatchPhase.Playing;
        if (hill.Moves != hillMoves)
        {
            if (hillMoves != 0 && playing)
            {
                Banner(Loc.T("THE HILL HAS MOVED!"), k_HillFree);
                PartyAudio.Play(PartyAudio.Sound.Countdown, null, 0.7f, 0.8f);
            }
            hillMoves = hill.Moves;
        }

        bool held = hill.Holder != PartyEvents.NoOne;
        bool mine = held && hill.Holder == me;
        Color color = hill.Contested ? k_HillContested : held ? ColorOf(hill.Holder) : k_HillFree;
        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 10f);
        if (hill.Contested)
        {
            hillState.text = Loc.T("CONTESTED!");
            hillState.color = Color.Lerp(Color.white, k_HillContested, pulse);
        }
        else if (mine)
        {
            hillState.text = Loc.T("YOU HOLD THE HILL");
            hillState.color = new Color(0.55f, 1f, 0.55f);
        }
        else if (held)
        {
            hillState.text = Loc.F("HILL: {0}", Tagged(hill.Holder));
            hillState.color = Color.white;
        }
        else
        {
            hillState.text = Loc.T("THE HILL IS FREE");
            hillState.color = k_HillFree;
        }

        float movesIn = match.HillMovesIn;
        int seconds = Mathf.CeilToInt(movesIn);
        bool warning = playing && movesIn <= PartyMatch.HillWarning;
        hillTimer.text = warning ? Loc.F("MOVING IN {0}", seconds) : Loc.F("Moves in {0}", $"{seconds / 60}:{seconds % 60:00}");
        hillTimer.color = warning ? Color.Lerp(Color.white, k_HillFree, pulse) : new Color(1f, 1f, 1f, 0.75f);
        Color back = held || hill.Contested ? Color.Lerp(new Color(0.05f, 0.05f, 0.1f), color, 0.35f) : new Color(0.05f, 0.05f, 0.1f);
        back.a = 0.78f;
        hillChip.color = back;

        // A soft tick for each point of one's own.
        if (match.TryGetScore(me, out var score))
        {
            if (myPoints >= 0 && score.Points > myPoints && playing) PartyAudio.Play(PartyAudio.Sound.UiHover, null, 0.45f, 1.45f);
            myPoints = score.Points;
        }

        hillView.Show(hill, color, hill.Contested, playing ? movesIn : 99f, true);
        UpdateHillMarker(localHealth, hill, color, mine);
    }

    // Over the hill while it is on screen, at the screen's edge while it is not; hidden when standing on it.
    private void UpdateHillMarker(PlayerHealth localHealth, HillState hill, Color color, bool mine)
    {
        var camera = Camera.main;
        bool show = camera != null && localHealth != null && !localHealth.IsDead && !mine && !match.OnHill(localHealth.transform.position);
        hillMarker.gameObject.SetActive(show);
        if (!show) return;

        Vector3 world = hill.Center + Vector3.up * 3.2f;
        Vector3 screen = camera.WorldToScreenPoint(world);
        bool behind = screen.z < 0f;
        if (behind) screen = -screen;
        Vector2 viewport = new Vector2(screen.x / Screen.width, screen.y / Screen.height);
        Vector2 size = canvasRect.rect.size;
        float distance = Vector3.Distance(localHealth.transform.position, hill.Center);
        hillMarkerLabel.text = Loc.F("HILL {0}m", Mathf.RoundToInt(distance));
        hillMarkerLabel.color = color;
        hillArrow.color = color;
        hillPointer.localScale = Vector3.one * (1f + Mathf.Sin(Time.time * 5f) * 0.08f);

        if (!behind && viewport.x > 0.04f && viewport.x < 0.96f && viewport.y > 0.06f && viewport.y < 0.94f)
        {
            // In view: a pointer straight down at the ring, kept below the clock and the hill's status.
            hillMarker.anchoredPosition = new Vector2(viewport.x * size.x, Mathf.Min(viewport.y, 0.78f) * size.y);
            hillPointer.localRotation = Quaternion.Euler(0f, 0f, -90f);
            hillMarkerLabel.rectTransform.anchoredPosition = new Vector2(0f, 38f);
            return;
        }

        Vector2 fromCenter = viewport - new Vector2(0.5f, 0.5f);
        if (fromCenter.sqrMagnitude < 1e-6f) fromCenter = Vector2.down;
        float scale = 0.45f / Mathf.Max(Mathf.Abs(fromCenter.x), Mathf.Abs(fromCenter.y));
        Vector2 edge = new Vector2(0.5f, 0.5f) + fromCenter * scale;
        edge = new Vector2(Mathf.Clamp(edge.x, 0.05f, 0.95f), Mathf.Clamp(edge.y, 0.16f, 0.78f));
        hillMarker.anchoredPosition = new Vector2(edge.x * size.x, edge.y * size.y);
        hillPointer.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(fromCenter.y, fromCenter.x) * Mathf.Rad2Deg);
        hillMarkerLabel.rectTransform.anchoredPosition = new Vector2(edge.x < 0.2f ? 70f : edge.x > 0.8f ? -70f : 0f, -36f);
    }

    private void RemoveHillView()
    {
        if (hillView != null) Destroy(hillView.gameObject);
        hillView = null;
    }
}
