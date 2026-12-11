using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The practice's lesson: one thing to try at a time, ticked off as the player does it, with a marker over the
/// nearest balloon, trap rope or barrel when the step needs one. The practice is hosted alone, so this runs on the host
/// and follows the server's <see cref="PartyEvents"/>.
/// </summary>
public class PracticeTutorial : MonoBehaviour
{
    private enum Step { Straight, Arc, Balloon, Rope, Barrel, Done }

    private static readonly string[] s_Steps =
    {
        "Straight shot: press <b>left click</b>, pull back, let go, hit a target",
        "Arcing shot: press <b>right click</b>, pull back, let go, hit a target",
        "Shoot a balloon to win its power-up",
        "Shoot a trap's rope to drop it",
        "Shoot a red barrel to blow it up",
    };

    private static readonly Color s_Done = new Color(0.45f, 1f, 0.5f);
    private static readonly Color s_Back = new Color(0.05f, 0.05f, 0.1f, 0.78f);

    private Step step;
    private bool lastShotStraight = true;

    private PowerUpBalloon[] balloons;
    private PowerUpPad[] tiedBalloons;
    private RopeHazard[] ropes;
    private SwingHazard[] swings;
    private ExplosiveBarrel[] barrels;

    private Canvas canvas;
    private RectTransform panel, marker;
    private TextMeshProUGUI counter, task, markerDistance;
    private readonly Image[] pips = new Image[s_Steps.Length];
    private float pulseAt = -10f;

    private ulong Me => NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : 0;

    private void Start()
    {
        balloons = FindObjectsByType<PowerUpBalloon>(FindObjectsSortMode.None);
        tiedBalloons = FindObjectsByType<PowerUpPad>(FindObjectsSortMode.None);
        ropes = FindObjectsByType<RopeHazard>(FindObjectsSortMode.None);
        swings = FindObjectsByType<SwingHazard>(FindObjectsSortMode.None);
        barrels = FindObjectsByType<ExplosiveBarrel>(FindObjectsSortMode.None);

        PartyEvents.LocalShot += OnLocalShot;
        PartyEvents.Damaged += OnDamaged;
        PartyEvents.BalloonPopped += OnBalloonPopped;
        PartyEvents.TrapSprung += OnTrapSprung;
        PartyEvents.BarrelExploded += OnBarrelExploded;
        Loc.Changed += Build;

        Build();
        SkipMissing();
    }

    private void OnDestroy()
    {
        PartyEvents.LocalShot -= OnLocalShot;
        PartyEvents.Damaged -= OnDamaged;
        PartyEvents.BalloonPopped -= OnBalloonPopped;
        PartyEvents.TrapSprung -= OnTrapSprung;
        PartyEvents.BarrelExploded -= OnBarrelExploded;
        Loc.Changed -= Build;
        if (canvas != null) Destroy(canvas.gameObject);
    }

    // ---------------------------------------------------------------- progress

    private void OnLocalShot(bool straight) => lastShotStraight = straight;

    private void OnDamaged(ulong victim, ulong attacker, float dealt, bool killed, DamageCause cause)
    {
        if (attacker != Me || dealt <= 0f || !PartyPlayer.IsBotId(victim)) return;
        if (cause != DamageCause.Arrow && cause != DamageCause.Headshot) return;
        if (step == Step.Straight && lastShotStraight) Complete(Step.Straight);
        else if (step == Step.Arc && !lastShotStraight) Complete(Step.Arc);
    }

    private void OnBalloonPopped(ulong by)
    {
        if (by == Me) Complete(Step.Balloon);
    }

    private void OnTrapSprung(ulong by)
    {
        if (by == Me) Complete(Step.Rope);
    }

    private void OnBarrelExploded(ulong by)
    {
        if (by == Me) Complete(Step.Barrel);
    }

    // Steps are done in order; doing a later one early does not count yet.
    private void Complete(Step done)
    {
        if (done != step) return;
        step++;
        pulseAt = Time.time;
        SkipMissing();
        PartyAudio.Play(step == Step.Done ? PartyAudio.Sound.Go : PartyAudio.Sound.Pickup, null, 0.8f);
        Refresh();
    }

    // A map without balloons, traps or barrels cannot teach them.
    private void SkipMissing()
    {
        while ((step == Step.Balloon && balloons.Length + tiedBalloons.Length == 0) || (step == Step.Rope && ropes.Length + swings.Length == 0)
            || (step == Step.Barrel && barrels.Length == 0))
            step++;
        Refresh();
    }

    // ---------------------------------------------------------------- drawing

    // A small card under the scoreboard: the step count, a bar of five, and what to do now.
    private void Build()
    {
        if (canvas != null) Destroy(canvas.gameObject);
        var host = new GameObject("PracticeTutorial");
        var root = ShellUI.Canvas(host, 45); // over the match HUD, under the menus
        Destroy(host.GetComponent<GraphicRaycaster>()); // nothing here takes clicks
        canvas = host.GetComponent<Canvas>();

        panel = ShellUI.Panel(root, "Card", s_Back).rectTransform;
        panel.Place(new Vector2(0f, 1f), new Vector2(18f, -230f), new Vector2(470f, 128f));

        var title = ShellUI.Text(panel, "Title", Loc.T("TUTORIAL"), 20f, ShellUI.Accent, TextAlignmentOptions.Left);
        title.rectTransform.Place(new Vector2(0f, 1f), new Vector2(18f, -10f), new Vector2(300f, 30f));
        title.fontStyle = FontStyles.Bold;
        title.characterSpacing = 6f;
        title.raycastTarget = false;
        counter = ShellUI.Text(panel, "Counter", "", 20f, ShellUI.TextDim, TextAlignmentOptions.Right);
        counter.rectTransform.Place(new Vector2(1f, 1f), new Vector2(-18f, -10f), new Vector2(120f, 30f));
        counter.fontStyle = FontStyles.Bold;
        counter.raycastTarget = false;

        const float gap = 6f;
        float width = (470f - 36f - gap * (s_Steps.Length - 1)) / s_Steps.Length;
        for (int i = 0; i < s_Steps.Length; i++)
        {
            pips[i] = ShellUI.Panel(panel, "Pip" + i, Color.white, rounded: false);
            pips[i].rectTransform.Place(new Vector2(0f, 1f), new Vector2(18f + i * (width + gap), -46f), new Vector2(width, 6f));
        }

        task = ShellUI.Text(panel, "Task", "", 21f, Color.white, TextAlignmentOptions.TopLeft);
        task.rectTransform.Place(new Vector2(0f, 1f), new Vector2(18f, -62f), new Vector2(434f, 58f));
        task.fontStyle = FontStyles.Bold;
        task.enableAutoSizing = true;
        task.fontSizeMin = 15f;
        task.fontSizeMax = 21f;
        task.raycastTarget = false;

        // Floats over the next balloon, pad or barrel to go for.
        marker = ShellUI.Rect(root, "Marker");
        marker.anchorMin = marker.anchorMax = Vector2.zero;
        marker.pivot = new Vector2(0.5f, 0.5f);
        marker.sizeDelta = new Vector2(120f, 80f);
        var diamond = ShellUI.Panel(marker, "Diamond", ShellUI.Accent, rounded: false);
        diamond.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, 12f), new Vector2(26f, 26f));
        diamond.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
        markerDistance = ShellUI.Text(marker, "Distance", "", 20f, Color.white);
        markerDistance.rectTransform.Place(new Vector2(0.5f, 0.5f), new Vector2(0f, -22f), new Vector2(120f, 30f));
        markerDistance.fontStyle = FontStyles.Bold;
        markerDistance.raycastTarget = false;
        marker.gameObject.SetActive(false);

        Refresh();
    }

    private void Refresh()
    {
        if (task == null) return;
        int index = (int)step;
        for (int i = 0; i < s_Steps.Length; i++)
            pips[i].color = i < index ? s_Done : i == index ? ShellUI.Accent : new Color(1f, 1f, 1f, 0.15f);
        bool done = step == Step.Done;
        counter.text = done ? "" : $"{index + 1}/{s_Steps.Length}";
        task.text = done
            ? Loc.T("All done! You are ready for a real match.") + "\n<size=80%><color=#C8D0F0>" + Loc.T("Esc: menu") + "</color></size>"
            : Loc.T(s_Steps[index]);
        task.color = done ? s_Done : Color.white;
    }

    // ---------------------------------------------------------------- marker

    private void LateUpdate()
    {
        if (marker == null) return;

        // A short swell when a step is ticked off.
        float pulse = Mathf.Clamp01((Time.time - pulseAt) / 0.35f);
        panel.localScale = Vector3.one * (1f + 0.06f * Mathf.Sin(pulse * Mathf.PI));

        Transform me = LocalBody();
        Vector3? target = me != null ? StepTarget(me.position) : null;
        var camera = Camera.main;
        if (target == null || camera == null)
        {
            marker.gameObject.SetActive(false);
            return;
        }

        Vector3 world = target.Value + Vector3.up * (2.4f + Mathf.Sin(Time.time * 4f) * 0.2f);
        Vector3 screen = camera.WorldToScreenPoint(world);
        if (screen.z < 0f)
        {
            // Behind the camera: keep it on the edge on the side it is on.
            screen.x = Screen.width - screen.x;
            screen.y = 0f;
        }
        const float margin = 60f;
        screen.x = Mathf.Clamp(screen.x, margin, Screen.width - margin);
        screen.y = Mathf.Clamp(screen.y, margin, Screen.height - margin);
        marker.anchoredPosition = new Vector2(screen.x, screen.y) / Mathf.Max(0.01f, canvas.scaleFactor);
        markerDistance.text = Mathf.RoundToInt(Vector3.Distance(me.position, target.Value)) + " m";
        marker.gameObject.SetActive(true);
    }

    private static Transform LocalBody()
    {
        foreach (var player in PartyPlayer.All)
            if (player != null && player.IsLocalHuman) return player.transform;
        return null;
    }

    // The nearest thing this step is about that can be used right now.
    private Vector3? StepTarget(Vector3 from)
    {
        Vector3? best = null;
        float bestDistance = float.MaxValue;
        void Consider(Component thing, bool usable, Vector3 point)
        {
            if (thing == null || !usable) return;
            float distance = Vector3.Distance(from, point);
            if (distance >= bestDistance) return;
            bestDistance = distance;
            best = point;
        }

        switch (step)
        {
            case Step.Balloon:
                foreach (var balloon in balloons) if (balloon != null) Consider(balloon, balloon.Content != PowerUpType.None, balloon.AimPoint);
                foreach (var tied in tiedBalloons) if (tied != null) Consider(tied, tied.Content != PowerUpType.None, tied.AimPoint);
                break;
            case Step.Rope:
                foreach (var rope in ropes) if (rope != null) Consider(rope, rope.Armed, rope.RopePoint);
                foreach (var swing in swings) if (swing != null) Consider(swing, swing.Armed, swing.RopePoint);
                break;
            case Step.Barrel:
                foreach (var barrel in barrels) if (barrel != null) Consider(barrel, barrel.IsReady, barrel.transform.position);
                break;
        }
        return best;
    }
}
