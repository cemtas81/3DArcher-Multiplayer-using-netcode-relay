using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The bow, drawn like a slingshot: press a mouse button anywhere, pull back, and let go. The arrow flies the
/// opposite way to the pull; the longer the pull, the harder the shot, and pulling back in softens it again. The
/// left button sends the arrow straight, the right button up in an arc. Let go without pulling and nothing is
/// shot. The aim line ends where the arrow will touch, and the marker there turns red when that is someone or
/// something that reacts to arrows. A straight shot goes to whatever the drawn line crosses on screen (a head, a
/// leg, an arm held out); balloons and trap ropes near the drawn direction pull the shot onto them (never people).
/// Skill pays: a harder draw hits harder, letting go just as the draw is full is a perfect release (harder and
/// faster; held on past that moment the aim starts to shake), and hits on opponents in a row earn a piercing arrow.
/// </summary>
public class ArrowLauncher : NetworkBehaviour, IPartyResettable
{
    [Header("Arrow Settings")]
    [SerializeField] private GameObject arrowPrefab;
    [SerializeField] private Transform arrowSpawnPoint;

    [Header("Pull")]
    [SerializeField, Range(0.005f, 0.1f), Tooltip("How far the pointer must be pulled back from where it was pressed before a shot is drawn, as a share of the screen height. Let go closer than this and no arrow is shot.")]
    private float minPull = 0.02f;
    [SerializeField, Range(0.1f, 0.6f), Tooltip("A pull this long, as a share of the screen height, is a full draw. Pulling back in lowers it again.")]
    private float fullPull = 0.3f;
    [SerializeField, Tooltip("Shortest time between two shots (seconds).")] private float shotCooldown = 0.6f;
    [SerializeField, Tooltip("Bots: seconds from the start of a draw to a full one.")] private float fullDrawSeconds = 0.8f;

    [Header("Skill")]
    [SerializeField, Tooltip("Letting go within this many seconds of the draw becoming full is a perfect release.")]
    private float perfectWindow = 0.3f;
    [SerializeField, Tooltip("A perfect release flies this many times faster, along the same line (it also hits harder: see the arrow).")]
    private float perfectSpeed = 1.25f;
    [SerializeField, Tooltip("Held at full draw past the perfect moment, the aim shakes up to this many degrees either way.")]
    private float shakeDegrees = 3f;
    [SerializeField, Tooltip("Seconds the shake takes to grow to its full size.")]
    private float shakeGrowSeconds = 1.2f;
    [SerializeField, Tooltip("Hits on opponents in a row, with no miss between, that earn a piercing arrow.")]
    private int hitsForPierce = 3;

    [Header("Right button: arc")]
    [SerializeField, Range(15f, 60f), Tooltip("Launch angle above level ground.")] private float arcAngle = 40f;
    [SerializeField, Tooltip("Reach over level ground at the lightest and at a full draw (metres).")] private Vector2 arcRange = new Vector2(4f, 40f);
    [SerializeField, Tooltip("Flight speed at the lightest and at a full draw, as a multiple of the arrow's own.")] private Vector2 arcSpeedScale = new Vector2(1.1f, 1.6f);
    [SerializeField, Range(0.1f, 3f)] private float gravityMultiplier = 1f;

    [Header("Left button: straight")]
    [SerializeField, Tooltip("How far the arrow flies before it drops away, at the lightest and at a full draw (metres).")] private Vector2 straightRange = new Vector2(12f, 60f);
    [SerializeField, Tooltip("Flight speed at the lightest and at a full draw, as a multiple of the arrow's own.")] private Vector2 straightSpeedScale = new Vector2(1.2f, 2.2f);
    [SerializeField, Tooltip("Over open ground, a player's straight shot flies to this height over their feet at the end of its reach; someone the drawn line crosses on screen is aimed at where it crosses them instead (metres).")]
    private float straightHeight = 1.5f;
    [SerializeField, Tooltip("How quickly the aim line, the crosshair and the archer's turn follow the pull. Higher is snappier, lower is smoother.")]
    private float aimSharpness = 18f;

    [Header("Bots")]
    [SerializeField, Range(0f, 0.5f), Tooltip("A bot's arc lands right on its target when the drawn reach is within this share of what the target needs.")]
    private float arcSnapShare = 0.25f;
    [SerializeField, Tooltip("A bot's arc lands right on its target when the drawn reach is at least this close to what it needs (metres).")]
    private float arcSnapMeters = 3f;

    [Header("Visual")]
    [SerializeField] private LineRenderer trajectoryLine;
    [SerializeField] private int trajectoryPoints = 50;
    [SerializeField] private float trajectoryTimeStep = 0.1f;
    [SerializeField, Tooltip("Time between points of the aim line. Smaller is smoother.")]
    private float previewTimeStep = 0.03f;

    [Header("Network")]
    [SerializeField, Tooltip("Most seconds of a shooter's network delay the server makes up for.")]
    private float maxLagCompensation = 0.3f;

    [Header("Aim Marker")]
    [SerializeField, Tooltip("Its picture is the ring laid on the spot the drawn shot will touch.")]
    private GameObject crosshairPrefab;
    [SerializeField, Tooltip("Across the ring, in metres, at the archer's own distance from the camera: it keeps that size on screen.")]
    private float markerSize = 1.1f;
    [SerializeField, Tooltip("Across the dot on the very spot, in metres, at the archer's own distance from the camera.")]
    private float markerDotSize = 0.25f;
    [SerializeField, Tooltip("Marker colour when the shot as drawn would hit an opponent or something that reacts to arrows.")]
    private Color crosshairOnTargetColor = new Color(1f, 0.12f, 0.08f, 1f);
    [SerializeField, Tooltip("Marker colour otherwise.")]
    private Color markerColor = new Color(1f, 1f, 1f, 0.95f);
    private GameObject crosshairInstance; // the marker: a ring on the surface and a dot on the spot
    private Transform markerRing, markerRingShadow, markerDot, markerDotShadow;
    private float markerRingWidth = 1f;
    private readonly List<Material> markerMaterials = new List<Material>();
    private Material markerRingMaterial, markerDotMaterial;
    private static Material s_MarkerMaterial;
    private static Mesh s_DotMesh;
    private static readonly int k_ColorId = Shader.PropertyToID("_Color");

    /// <summary>True while the shot as drawn would hit an opponent, a balloon, a rope or a barrel.</summary>
    public bool OnTarget { get; private set; }
    [SerializeField] private Transform aim;

    [SerializeField] private Camera mainCamera; // inspector'dan atanabilir
    [SerializeField] private TrajectoryPredictor trajectoryPredictor; // inspector'dan atanabilir

    // The shot being drawn.
    public bool isAiming;      // a button is held; IsometricCharacterController turns the archer to the shot
    private bool drawStraight; // drawn with the left button
    private float drawStart;   // bots: when the draw began
    private Vector2 pullStart; // where the button went down, on screen
    private float pull;        // how hard the pull is, from 0 to 1
    private bool pulled;       // pulled back far enough for a shot
    private bool fireQueued;   // let go, waiting for the cooldown to end
    private Vector2 releasePointer;
    private float lastFireTime = -10f;
    private float fullSince = -1f;  // a player's draw: when it first became full (-1: not yet)
    private bool releasePerfect;    // the shot being let go is a perfect release
    private float releaseDraw;      // and how far it is drawn
    private const float k_FullDraw = 0.98f;
    private bool shotStateValid;
    // The shot as shown and fired: it follows the shot the pointer asks for (raw*) smoothly.
    private Vector3 lastLaunchVelocity;
    private float lastGravity = 1f;
    private float lastSpeedScale = 1f;
    private Vector3 shotOrigin; // the bow, with the archer turned to the shot
    private Vector3 rawVelocity;
    private float rawGravity = 1f;
    private float rawSpeedScale = 1f;

    /// <summary>How far the bow is drawn, from 0 to 1: by the pull for a player, by time for a bot.</summary>
    public float DrawAmount => !isAiming ? 0f
        : BotDriven ? Mathf.Clamp01((Time.time - drawStart) / Mathf.Max(0.05f, fullDrawSeconds))
        : pull;
    /// <summary>True while the bow is drawn for a straight shot (left button) rather than an arc (right button).</summary>
    public bool DrawingStraight => isAiming && drawStraight;
    /// <summary>True while a player holds a button down to pull the bow, pulled far enough or not.</summary>
    public bool Pulling => isAiming && !BotDriven;
    /// <summary>True once the pull is long enough to shoot.</summary>
    public bool PullDrawn => Pulling && pulled;
    /// <summary>Where the pull started, on screen.</summary>
    public Vector2 PullStart => pullStart;

    private const float k_MaxShotSpeed = 60f;  // most launch speed the server lets through
    private const float k_StraightDrop = 1.9f; // a straight arrow has fallen this far by the end of its range
    private const float k_MaxStraightPitch = 40f;
    private const float k_MaxLockedPitch = 8f;   // a bot's straight shot tilts only a little: higher or lower targets take an arc
    private const float k_AssistAngle = 7f;      // a balloon or a trap rope this close to the drawn direction locks the shot on
    private const float k_AssistKeepAngle = 11f; // and keeps it until the pull turns this far away
    private const float k_AssistRange = 45f;
    private const int k_PointerMask = ~((1 << 2) | (1 << 15) | (1 << 16)); // not arrows, not "ignore raycast"
    private const float k_SightStep = 4f; // pixels between looks along the drawn line on screen
    private static readonly RaycastHit[] s_PointerHits = new RaycastHit[16];

    // Arrows are local objects on every peer; only the shot and its outcome are sent.
    private const float k_MaxOriginError = 3f;
    private const float k_SealTolerance = 0.6f; // metres between a seal's spot and the shot's path, for the server to keep it
    private const float k_RemoteAimSharpness = 20f;
    private ushort nextShotId;
    private float viewDelay = -1f; // on the server: how far in the past this shooter sees the others (-1: not known yet)
    private const float k_ViewDelaySmoothing = 0.3f;
    private readonly Dictionary<int, ArrowProjectile> liveArrows = new Dictionary<int, ArrowProjectile>();
    private IKControl ikControl;
    private bool dead;
    private IAimAssistTarget assistTarget; // what the shot being drawn is locked onto, if anything
    private PlayerHealth arcPerson;        // the opponent an arc being drawn is locked onto, if anyone
    private const float k_ArcAimHeight = 1.4f; // an arc locked onto someone comes down on their chest
    private const float k_ArcLockAngle = 10f;  // an opponent this close to the drawn direction locks a lob on
    private const float k_ArcKeepAngle = 14f;  // and keeps it until the pull turns this far away
    private const float k_ArcLockMeters = 4f;  // drawn within this far of the reach they need (or k_ArcLockShare of it)
    private const float k_ArcLockShare = 0.35f;
    private float arrowSpeed;
    private Vector3 assistShotPoint; // where a locked shot is sent through: on the target, or ahead of a moving one
    private ArrowProjectile arrowRules;

    // Power-ups: a volley is 100 arrows, a triple shot 3, all derived from one shot on every peer.
    public const int VolleyCount = 100;
    private const float k_VolleyCone = 9f;
    private const float k_TripleSpread = 10f;
    private PlayerPowerUps powerUps;
    private Color baseLineStart = Color.yellow, baseLineEnd = new Color(1f, 0.5f, 0f, 0.5f);

    private static int ArrowKey(ushort shotId, byte sub) => (shotId << 8) | sub;

    // Hits on opponents in a row, kept by the server; at hitsForPierce the next arrow pierces.
    private readonly NetworkVariable<byte> hitStreak = new NetworkVariable<byte>(
        0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

    /// <summary>Hits on opponents in a row so far, up to <see cref="HitsForPierce"/>.</summary>
    public int HitStreak => Mathf.Min(hitStreak.Value, hitsForPierce);
    public int HitsForPierce => hitsForPierce;
    /// <summary>The next arrow goes through people: the reward for a run of hits.</summary>
    public bool PierceReady => hitStreak.Value >= hitsForPierce;

    /// <summary>When the draw being held became full (-1 if it is not).</summary>
    public float FullSince => !isAiming ? -1f
        : BotDriven ? (DrawAmount >= 1f ? drawStart + fullDrawSeconds : -1f)
        : fullSince;
    /// <summary>Letting go now would be a perfect release.</summary>
    public bool PerfectOpen => PerfectNow();
    /// <summary>Held at full draw past the perfect moment: the aim shakes.</summary>
    public bool Shaking => isAiming && !BotDriven && fullSince >= 0f && Time.time - fullSince > perfectWindow;
    public float PerfectWindow => perfectWindow;

    // The owner's aim, so other peers can pose the bow arm the same way.
    private readonly NetworkVariable<bool> netAiming = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    private readonly NetworkVariable<Vector3> netAimPoint = new NetworkVariable<Vector3>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private float FlightHorizon => Mathf.Max(1, trajectoryPoints - 1) * trajectoryTimeStep;


    private void Start()
    {
        if (mainCamera == null) mainCamera = Camera.main;
        if (trajectoryPredictor == null) trajectoryPredictor = FindFirstObjectByType<TrajectoryPredictor>();

        if (trajectoryLine == null) SetupTrajectoryLine();
        trajectoryLine.numCornerVertices = 4;
        trajectoryLine.numCapVertices = 4;
        if (arrowSpawnPoint == null) arrowSpawnPoint = transform;
        ikControl = GetComponent<IKControl>();
        powerUps = GetComponent<PlayerPowerUps>();
        if (trajectoryLine != null)
        {
            baseLineStart = trajectoryLine.startColor;
            baseLineEnd = trajectoryLine.endColor;
        }
        CreateCrosshair();
    }

    private void SetupTrajectoryLine()
    {
        GameObject lineObj = new GameObject("ArrowTrajectoryLine");
        lineObj.transform.SetParent(transform);
        trajectoryLine = lineObj.AddComponent<LineRenderer>();

        trajectoryLine.material = new Material(Shader.Find("Sprites/Default"));
        trajectoryLine.startColor = Color.yellow;
        trajectoryLine.endColor = new Color(1f, 0.5f, 0f, 0.5f);
        trajectoryLine.startWidth = 0.05f;
        trajectoryLine.endWidth = 0.02f;
        trajectoryLine.positionCount = trajectoryPoints;
        trajectoryLine.enabled = false;
        trajectoryLine.useWorldSpace = true;
    }

    // The marker on the spot the drawn shot will touch: a ring laid on the surface there and a round dot on the very
    // spot, which looks the same from every side. Both are drawn over everything, so a spot on the far side of a body
    // or past the edge of a wall still shows. Dark copies just larger behind them keep them readable on any colour.
    private void CreateCrosshair()
    {
        DestroyMarker();
        // Not under the archer: the archer turns to the shot after the marker is placed, and would carry it off the spot.
        // It lives in the archer's scene and goes with the archer.
        crosshairInstance = new GameObject("AimMarker (" + name + ")");
        if (gameObject.scene.IsValid()) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(crosshairInstance, gameObject.scene);

        Sprite picture = null;
        if (crosshairPrefab != null)
        {
            var source = crosshairPrefab.GetComponentInChildren<SpriteRenderer>(true);
            if (source != null) picture = source.sprite;
        }
        if (picture == null) picture = Resources.Load<Sprite>("UI/Crosshair");
        if (picture != null) markerRingWidth = Mathf.Max(0.01f, picture.bounds.size.x);

        Material shared = MarkerMaterial();
        int queue = shared.renderQueue;
        Color shade = new Color(0f, 0f, 0f, 0.55f);
        markerRingShadow = MarkerSprite("RingShadow", picture, MarkerCopy(shared, queue, shade));
        markerRingMaterial = MarkerCopy(shared, queue + 1, markerColor);
        markerRing = MarkerSprite("Ring", picture, markerRingMaterial);
        markerDotShadow = MarkerDot("DotShadow", MarkerCopy(shared, queue + 2, shade));
        markerDotMaterial = MarkerCopy(shared, queue + 3, markerColor);
        markerDot = MarkerDot("Dot", markerDotMaterial);

        TintCrosshair(false);
        crosshairInstance.SetActive(false);
    }

    private Material MarkerCopy(Material shared, int queue, Color color)
    {
        var material = new Material(shared) { name = shared.name + "Copy", renderQueue = queue };
        material.SetColor(k_ColorId, color);
        markerMaterials.Add(material);
        return material;
    }

    private Transform MarkerSprite(string name, Sprite picture, Material material)
    {
        var sprite = new GameObject(name).AddComponent<SpriteRenderer>();
        sprite.transform.SetParent(crosshairInstance.transform, false);
        sprite.sprite = picture;
        sprite.sharedMaterial = material;
        return sprite.transform;
    }

    private Transform MarkerDot(string name, Material material)
    {
        var dot = new GameObject(name);
        dot.transform.SetParent(crosshairInstance.transform, false);
        dot.AddComponent<MeshFilter>().sharedMesh = DotMesh();
        var renderer = dot.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        return dot.transform;
    }

    // Drawn over everything (Party/AimMarker, kept in a build by the material in Resources).
    private static Material MarkerMaterial()
    {
        if (s_MarkerMaterial != null) return s_MarkerMaterial;
        s_MarkerMaterial = Resources.Load<Material>("PartyAimMarker");
        if (s_MarkerMaterial == null)
        {
            Shader shader = Shader.Find("Party/AimMarker");
            if (shader == null) shader = Shader.Find("Sprites/Default");
            s_MarkerMaterial = new Material(shader) { name = "PartyAimMarker", renderQueue = 4000 };
        }
        return s_MarkerMaterial;
    }

    // A ball, white in every vertex so the marker's colour shows on it.
    private static Mesh DotMesh()
    {
        if (s_DotMesh != null) return s_DotMesh;
        var probe = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        s_DotMesh = Instantiate(probe.GetComponent<MeshFilter>().sharedMesh);
        s_DotMesh.name = "AimMarkerDot";
        DestroyImmediate(probe);
        var white = new Color32[s_DotMesh.vertexCount];
        for (int i = 0; i < white.Length; i++) white[i] = new Color32(255, 255, 255, 255);
        s_DotMesh.colors32 = white;
        return s_DotMesh;
    }

    private void OnDisable()
    {
        if (crosshairInstance != null) crosshairInstance.SetActive(false);
    }

    public override void OnDestroy()
    {
        DestroyMarker();
        base.OnDestroy();
    }

    private void DestroyMarker()
    {
        if (crosshairInstance != null) Destroy(crosshairInstance);
        foreach (Material material in markerMaterials)
            if (material != null) Destroy(material);
        markerMaterials.Clear();
    }

    private void Update()
    {
        if (!IsSpawned) return;
        if (!IsOwner)
        {
            ApplyRemoteAim();
            return;
        }

        if (BotDriven)
        {
            if (!dead) PublishAim(); // the brain draws and lets go; others still see the bow arm
            return;
        }

        if (dead) return;

        HandleInput();
        if (isAiming)
        {
            UpdateAiming(fireQueued ? releasePointer : Shaken(Input.mousePosition));
        }
        PublishAim();
    }

    /// <summary>Called on the owner when their character dies: drops any drawn shot and stops reading input.</summary>
    public void StopForDeath()
    {
        dead = true;
        CleanupAfterShot();
        if (ikControl != null) ikControl.iKactive = false;
        PublishAim();
    }

    // ---------------------------------------------------------------- bots

    /// <summary>Set by a bot's brain: the bow then takes its orders from it instead of the mouse.</summary>
    public bool BotDriven { get; set; }

    /// <summary>True when a new draw can start: nothing drawn and the last shot's cooldown is over.</summary>
    public bool BowReady => !dead && !isAiming && Time.time >= lastFireTime + shotCooldown;

    public float FullDrawSeconds => fullDrawSeconds;
    public float ArcReach => arcRange.y;
    public float StraightReach => straightRange.y;

    /// <summary>The draw, from 0 to 1, an arc needs to pass through this point, higher or lower than the bow or level
    /// with it. False when no draw of the arc reaches it (too high for the angle, or too far).</summary>
    public bool ArcDrawTo(Vector3 point, out float draw)
    {
        draw = 1f;
        float angle = arcAngle * Mathf.Deg2Rad;
        float gravity = Mathf.Max(0.01f, -Physics.gravity.y * gravityMultiplier);
        Vector3 origin = BowPosition(FlatDirection(transform.position, point));
        if (!ArcSpeedTo(origin, point, angle, gravity, out float speed)) return false;
        float reach = speed * speed * Mathf.Sin(2f * angle) / gravity; // the same shot, as a reach over level ground
        draw = Mathf.InverseLerp(arcRange.x, arcRange.y, reach);
        return reach <= arcRange.y;
    }

    /// <summary>The draw, from 0 to 1, a straight shot needs to fly this far before it drops away.</summary>
    public float StraightDrawFor(float distance) => Mathf.InverseLerp(straightRange.x, straightRange.y, distance);

    /// <summary>Bot: starts drawing the bow, for a straight shot or for an arc.</summary>
    public void BotBeginDraw(bool straight)
    {
        if (dead || isAiming) return;
        isAiming = true;
        drawStraight = straight;
        drawStart = Mathf.Max(Time.time, lastFireTime + shotCooldown);
        fireQueued = false;
        shotStateValid = false;
    }

    /// <summary>Bot: where the bow arm points while it draws.</summary>
    public void BotAimAt(Vector3 point)
    {
        if (aim != null) aim.position = point;
    }

    /// <summary>Bot: lets go towards a point in the world, aimed the way a locked-on player's shot is, at the draw it
    /// holds (no more than it has drawn so far; by default all of it). False if the bow was not ready.</summary>
    public bool BotRelease(Vector3 target, float hold = 1f)
    {
        if (dead || !isAiming || Time.time < lastFireTime + shotCooldown) return false;
        if (PartyMatch.Instance != null && !PartyMatch.Instance.ShootingAllowed)
        {
            CleanupAfterShot();
            return false;
        }

        Vector3 origin = BowPosition(FlatDirection(transform.position, target));
        float draw = Mathf.Min(DrawAmount, hold);
        releasePerfect = draw >= 1f && PerfectNow();
        releaseDraw = draw;
        if (drawStraight) StraightShot(origin, target, draw, true, k_MaxLockedPitch);
        else ArcShot(origin, target, draw, true);
        lastLaunchVelocity = rawVelocity;
        lastGravity = rawGravity;
        lastSpeedScale = rawSpeedScale;
        shotOrigin = BowPosition(new Vector3(rawVelocity.x, 0f, rawVelocity.z));
        shotStateValid = true;
        FireArrow();
        return true;
    }

    /// <summary>Bot: lowers the bow without shooting.</summary>
    public void BotCancel()
    {
        if (isAiming) CleanupAfterShot();
    }

    private void PublishAim()
    {
        if (netAiming.Value != isAiming) netAiming.Value = isAiming;
        if (isAiming && aim != null && (netAimPoint.Value - aim.position).sqrMagnitude > 0.01f)
            netAimPoint.Value = aim.position;
    }

    private void ApplyRemoteAim()
    {
        bool aiming = netAiming.Value;
        if (ikControl != null) ikControl.iKactive = aiming;
        if (aiming && aim != null)
            aim.position = Vector3.Lerp(aim.position, netAimPoint.Value, 1f - Mathf.Exp(-k_RemoteAimSharpness * Time.deltaTime));
    }

    private void HandleInput()
    {
        // No shooting before the round starts, or while a menu covers the game.
        if ((PartyMatch.Instance != null && !PartyMatch.Instance.ShootingAllowed) || GameShell.InputBlocked)
        {
            if (isAiming) CleanupAfterShot();
            return;
        }

        // Left button pulls a straight shot, right button an arc.
        if (!isAiming)
        {
            bool left = Input.GetMouseButtonDown(0);
            bool right = Input.GetMouseButtonDown(1);
            if (left || right) StartDrawing(straight: left);
            return;
        }
        if (fireQueued)
        {
            if (Time.time >= lastFireTime + shotCooldown) Release();
            return;
        }

        // The other button calls the shot off.
        if (Input.GetMouseButtonDown(drawStraight ? 1 : 0))
        {
            CleanupAfterShot();
            return;
        }

        // Let go (or the button was let go while the window was not listening).
        if (Input.GetMouseButton(drawStraight ? 0 : 1)) return;
        releasePointer = Shaken(Input.mousePosition);
        UpdatePull(releasePointer);
        if (!pulled)
        {
            CleanupAfterShot(); // let go without pulling back: no shot
            return;
        }
        releasePerfect = PerfectNow(); // judged as the button comes up, even if the cooldown holds the shot back
        fireQueued = true;
        if (Time.time >= lastFireTime + shotCooldown) Release();
    }

    private void Release()
    {
        ComputeShotState(releasePointer); // the pull as it was let go
        releaseDraw = pull;
        PartyEvents.RaiseLocalShot(drawStraight);
        if (releasePerfect) PartyEvents.RaiseLocalPerfect(arrowSpawnPoint != null ? arrowSpawnPoint.position : transform.position);
        FireArrow();
    }

    // Letting go now would be a perfect release: a full draw, let go within a moment of becoming full.
    private bool PerfectNow()
    {
        if (!isAiming) return false;
        if (BotDriven) return DrawAmount >= 1f && Time.time - (drawStart + fullDrawSeconds) <= perfectWindow;
        if (!pulled || pull < k_FullDraw) return false;
        float since = fullSince >= 0f ? fullSince : Time.time; // full in this very frame
        return Time.time - since <= perfectWindow;
    }

    // Held at full draw past the perfect moment, the pull shakes: the drawn line wanders a little either way,
    // more the longer it is held. What the line and the marker show is still exactly where the arrow goes.
    private Vector2 Shaken(Vector2 pointer)
    {
        if (fullSince < 0f || shakeDegrees <= 0f) return pointer;
        float held = Time.time - fullSince - perfectWindow;
        if (held <= 0f) return pointer;
        float size = shakeDegrees * Mathf.Clamp01(held / Mathf.Max(0.01f, shakeGrowSeconds));
        float wander = Mathf.PerlinNoise(Time.time * 1.6f, 0.37f) * 2f - 1f;
        float angle = Mathf.Clamp(size * (wander * 1.3f + 0.3f * Mathf.Sin(Time.time * 9f)), -size, size);
        return pullStart + (Vector2)(Quaternion.Euler(0f, 0f, angle) * (pointer - pullStart));
    }

    private void StartDrawing(bool straight)
    {
        isAiming = true;
        drawStraight = straight;
        pullStart = Input.mousePosition;
        pull = 0f;
        pulled = false;
        fullSince = -1f;
        releasePerfect = false;
        fireQueued = false;
        shotStateValid = false;
        // The aim line and the marker show once the pull is long enough.
        if (trajectoryLine != null) trajectoryLine.enabled = false;
        if (crosshairInstance != null) crosshairInstance.SetActive(false);
    }

    // How hard the bow is pulled: the pointer's distance from where it was pressed, as a share of the screen.
    private void UpdatePull(Vector2 pointer)
    {
        float length = (pullStart - pointer).magnitude / Mathf.Max(1f, Screen.height);
        pulled = length >= minPull;
        pull = Mathf.InverseLerp(minPull, Mathf.Max(minPull + 0.01f, fullPull), length);
    }

    private void UpdateAiming(Vector2 pointer)
    {
        bool wasPulled = pulled;
        UpdatePull(pointer);
        if (!pulled)
        {
            // Back inside the dead zone: nothing to show, and letting go here shoots nothing.
            if (wasPulled)
            {
                shotStateValid = false;
                OnTarget = false;
                TintCrosshair(false);
                if (trajectoryLine != null) trajectoryLine.enabled = false;
                if (crosshairInstance != null) crosshairInstance.SetActive(false);
            }
            Vector3 ahead = FlatDirection(transform.position, transform.position + transform.forward);
            if (aim != null) aim.position = BowPosition(ahead) + ahead * 6f;
            return;
        }
        if (pull >= k_FullDraw && fullSince < 0f) fullSince = Time.time;
        if (!wasPulled)
        {
            if (crosshairInstance == null) CreateCrosshair(); // went with a scene the archer outlived
            if (trajectoryLine != null) trajectoryLine.enabled = true;
            if (crosshairInstance != null) crosshairInstance.SetActive(true);
        }

        ComputeShotState(pointer);
        PredictTrajectoryIfAvailable();
        TintAimLine();
        Vector3 spot = FindImpact(out Vector3 normal, out bool onTarget);
        if (assistTarget != null)
        {
            // Locked on: red, on the spot the shot is sent through (ahead of a moving balloon, where they will meet).
            onTarget = true;
            spot = assistShotPoint;
            normal = -lastLaunchVelocity.normalized;
        }
        OnTarget = onTarget;
        UpdateMarker(spot, normal);
        TintCrosshair(OnTarget);

        // The bow arm points along the shot, up the arc or straight ahead.
        if (aim != null) aim.position = shotOrigin + lastLaunchVelocity.normalized * 6f;
    }

    // Where the drawn shot first touches something, found along the aim line by the rules a flying arrow keeps
    // (ArrowProjectile): it flies through balloons, ropes and flames, a giant one through people too, it never hits
    // its own archer, and once in a character's capsule it carries on to the body part behind. The aim line is cut
    // there, so it ends where the arrow will. 'onTarget' tells whether that is a live opponent or something that
    // reacts to arrows, or whether a balloon or a rope is shot through on the way: then that is the spot given.
    private Vector3 FindImpact(out Vector3 normal, out bool onTarget)
    {
        normal = Vector3.up;
        onTarget = false;
        if (trajectoryLine == null || trajectoryLine.positionCount <= 0) return transform.position;
        int points = trajectoryLine.positionCount;
        Vector3 end = trajectoryLine.GetPosition(points - 1);

        if (arrowRules == null && arrowPrefab != null) arrowPrefab.TryGetComponent(out arrowRules);
        int mask = arrowRules != null ? (int)arrowRules.HitMask : k_PointerMask;
        QueryTriggerInteraction triggers = arrowRules != null ? arrowRules.TriggerInteraction : QueryTriggerInteraction.Ignore;
        bool giant = (powerUps != null && (powerUps.PredictedMods() & ArrowMods.Giant) != 0) || PierceReady; // both go through people

        bool pierced = false;
        Vector3 piercedAt = default, piercedNormal = default;
        for (int i = 1; i < points; i++)
        {
            Vector3 from = trajectoryLine.GetPosition(i - 1);
            Vector3 step = trajectoryLine.GetPosition(i) - from;
            float length = step.magnitude;
            if (length < 1e-4f) continue;
            Vector3 direction = step / length;
            if (i == points - 1) length += 0.05f; // the line may end right on what stops it

            int count = Physics.RaycastNonAlloc(from, direction, s_PointerHits, length, mask, triggers);
            System.Array.Sort(s_PointerHits, 0, count, s_ByDistance);
            for (int h = 0; h < count; h++)
            {
                RaycastHit hit = s_PointerHits[h];
                Collider struck = hit.collider;
                if (struck.transform.IsChildOf(transform)) continue;

                var player = struck.GetComponentInParent<PlayerHealth>();
                bool passes = struck.TryGetComponent(out ArrowPassThrough passThrough) || (giant && player != null);
                if (passes)
                {
                    bool worth = passThrough != null ? passThrough.Target != null : !player.IsDead;
                    if (worth && !pierced)
                    {
                        pierced = true;
                        piercedAt = hit.point;
                        piercedNormal = -direction;
                    }
                    continue;
                }

                Vector3 point = hit.point;
                normal = hit.normal;
                bool target;
                if (player != null)
                {
                    target = !player.IsDead;
                    normal = -direction;
                    var body = struck.GetComponentInParent<NetworkObject>();
                    if (struck is CharacterController && body != null)
                    {
                        ArrowProjectile.FindBodyPart(body, hit, direction, out Vector3 inside, out _, out bool direct);
                        if (direct) point = inside;
                    }
                }
                else target = struck.GetComponentInParent<IArrowTarget>() != null; // a barrel; anything else just stops it

                trajectoryLine.positionCount = i + 1;
                trajectoryLine.SetPosition(i, point);
                onTarget = pierced || target;
                if (!pierced) return point;
                normal = piercedNormal;
                return piercedAt;
            }
        }

        // Nothing stops it along the line: the spot is where the line ends.
        onTarget = pierced;
        if (!pierced) return end;
        normal = piercedNormal;
        return piercedAt;
    }

    private sealed class HitDistance : IComparer<RaycastHit>
    {
        public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
    }
    private static readonly HitDistance s_ByDistance = new HitDistance();

    private void TintCrosshair(bool onTarget)
    {
        Color color = onTarget ? crosshairOnTargetColor : markerColor;
        if (markerRingMaterial != null) markerRingMaterial.SetColor(k_ColorId, color);
        if (markerDotMaterial != null) markerDotMaterial.SetColor(k_ColorId, color);
    }

    // The aim line takes the colour of the power-up the next shot carries.
    private void TintAimLine()
    {
        if (trajectoryLine == null) return;
        ArrowMods mods = powerUps != null ? powerUps.PredictedMods() : ArrowMods.None;
        if (mods == ArrowMods.None)
        {
            // A piercing arrow earned by a run of hits: a pale gold line.
            trajectoryLine.startColor = PierceReady ? new Color(1f, 0.9f, 0.5f) : baseLineStart;
            trajectoryLine.endColor = PierceReady ? new Color(1f, 0.9f, 0.5f, 0.4f) : baseLineEnd;
            return;
        }
        Color color = PowerUpCatalog.TrailColor(mods);
        trajectoryLine.startColor = color;
        trajectoryLine.endColor = new Color(color.r, color.g, color.b, 0.4f);
        float width = (mods & ArrowMods.Giant) != 0 ? 0.12f : 0.07f;
        trajectoryLine.startWidth = width;
        trajectoryLine.endWidth = width * 0.4f;
    }

    private void FireArrow()
    {
        if (!shotStateValid)
            ComputeShotState(releasePointer); // let go in the very frame the pull passed the dead zone

        // Geçersiz/çok küçük hızlar için koruma
        if (lastLaunchVelocity.sqrMagnitude < 1e-4f)
        {
            CleanupAfterShot();
            return;
        }

        PredictTrajectoryIfAvailable(); // Son bir kez (görsel tutarlılık)

        if (arrowPrefab == null) // Emniyet
        {
            CleanupAfterShot();
            return;
        }

        ArrowMods mods = powerUps != null ? powerUps.PredictedMods() : ArrowMods.None;
        if ((mods & ArrowMods.Volley) != 0) mods &= ~ArrowMods.Triple; // a volley keeps the triple shots for later
        ShotFlags flags = ShotFlags.None;
        if (releasePerfect) flags |= ShotFlags.Perfect;
        if (PierceReady) flags |= ShotFlags.Pierce;
        if (!drawStraight) flags |= ShotFlags.Arc;

        // The arrow leaves along the line the player was shown; a perfect release flies it faster.
        var shot = new ArrowShot
        {
            Id = ++nextShotId,
            Origin = shotOrigin,
            Velocity = lastLaunchVelocity,
            GravityMul = lastGravity,
            SpeedScale = lastSpeedScale * (releasePerfect ? perfectSpeed : 1f),
            FireTime = ArrowClock.Now(NetworkManager),
            Mods = mods,
            Draw = (byte)Mathf.RoundToInt(Mathf.Clamp01(releaseDraw) * 255f),
            Flags = flags,
        };
        SealShot(ref shot);
        lastFireTime = Time.time;

        if (IsServer)
        {
            ServerLaunch(shot);
        }
        else
        {
            // Show our own arrows now; the server starts its copy when the message arrives.
            SpawnArrows(shot, false, 0f);
            if (powerUps != null) powerUps.NotePredictedShot(shot.Id, mods);
            FireArrowRpc(shot, LagCompensation.Capture(gameObject)); // and where we saw everyone as we let go
        }

        CleanupAfterShot();
    }

    // The seal (see ArrowShot): if the shot's path meets a live opponent before anything else, the hit is theirs from the
    // moment the bow is let go, on the part and the spot the line crossed. The arrow then bends after that part.
    private void SealShot(ref ArrowShot shot)
    {
        if (!PartyMatch.SealsOn) return;
        if (arrowRules == null && arrowPrefab != null) arrowPrefab.TryGetComponent(out arrowRules);
        if (arrowRules == null) return;
        if (!ArrowProjectile.FindSeal(transform, shot.Origin, shot.Velocity, shot.GravityMul, FlightHorizon, arrowRules.HitMask,
                arrowRules.TriggerInteraction, out NetworkObject target, out ushort part, out Vector3 local, out float distance, out bool direct))
            return;

        shot.Sealed = true;
        shot.SealTarget = target;
        shot.SealPart = part;
        shot.SealLocal = local;
        shot.SealDistance = distance;
        shot.SealDirect = direct;
        if (PartyPlayer.IsLocalHumanOf(this))
            PartyAudio.Play(PartyAudio.Sound.UiClick, shot.Origin, 0.6f, 1.5f); // the seal is set: a short click
    }

    // Server: a seal stays only where sealed arrows are on, on a live opponent, and where the shot's path really runs
    // through the spot it names, with that player where the shooter saw it.
    private bool ServerSealHolds(ref ArrowShot shot, LagCompensation.Shot rewind)
    {
        if (!PartyMatch.SealsOn) return false;
        if (!shot.SealTarget.TryGet(out NetworkObject target) || target.gameObject == gameObject) return false;
        if (!target.TryGetComponent(out PlayerHealth health) || health.IsDead) return false;

        bool rewound = rewind != null && LagCompensation.Rewind(rewind, shot.FireTime, target.transform.position, 0f, target.transform);
        try
        {
            return ArrowProjectile.SealPlausible(ref shot, FlightHorizon, k_SealTolerance);
        }
        finally
        {
            if (rewound) LagCompensation.Restore();
        }
    }

    // How far back a client may say it dashed: about the worst round trip a match is played on.
    private const double k_MaxDashLag = 0.35;

    /// <summary>
    /// The owner dashed. Sealed arrows flying at it may let go (see <see cref="ArrowProjectile.Dodge"/>): this peer's
    /// at once, the server's when it hears of it, judged by when the dash began.
    /// </summary>
    public void OwnerDashed()
    {
        if (!IsSpawned || !TryGetComponent(out PlayerHealth health)) return;
        double at = ArrowClock.Now(NetworkManager);
        ArrowProjectile.Dodge(health, at);
        if (!IsServer) DashedRpc(at);
    }

    // The server's own count of a client's dash charges, so a client cannot dodge more often than a dash allows.
    // It refills a little faster than the client's, to allow for timing jitter.
    private float serverDashCharge = StarterAssets.ThirdPersonController.DashCharges;
    private double serverDashClock = double.NegativeInfinity;

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void DashedRpc(double at)
    {
        if (!TryGetComponent(out PlayerHealth health) || health.IsDead) return;
        double now = ArrowClock.Now(NetworkManager);
        if (!double.IsNegativeInfinity(serverDashClock))
            serverDashCharge = Mathf.Min(StarterAssets.ThirdPersonController.DashCharges,
                serverDashCharge + (float)(now - serverDashClock) / (StarterAssets.ThirdPersonController.DashRecharge * 0.85f));
        serverDashClock = now;
        if (serverDashCharge < 1f) return; // more dashes than its charges allow
        serverDashCharge -= 1f;
        ArrowProjectile.Dodge(health, System.Math.Clamp(at, now - k_MaxDashLag, now)); // no dashing in the past
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void FireArrowRpc(ArrowShot shot, ArrowView view)
    {
        ServerLaunch(shot, view);
    }

    // 'view': where the shooter saw the others as it let go; empty for shots made on the server, which see its present.
    private void ServerLaunch(ArrowShot shot, ArrowView view = default)
    {
        if (TryGetComponent(out PlayerHealth shooterHealth) && shooterHealth.IsDead) return; // the dead do not shoot
        if (PartyMatch.Instance != null && !PartyMatch.Instance.ShootingAllowed) return;

        // The server decides which power-ups the shot really carries, and uses them up.
        shot.Mods = powerUps != null ? powerUps.ServerConsumeShot(shot.Id, shot.Mods) : ArrowMods.None;

        double now = ArrowClock.Now(NetworkManager);
        shot.FireTime = System.Math.Clamp(shot.FireTime, now - maxLagCompensation, now);
        shot.Velocity = Vector3.ClampMagnitude(shot.Velocity, k_MaxShotSpeed);
        shot.GravityMul = Mathf.Clamp(shot.GravityMul, 0f, Mathf.Max(1f, gravityMultiplier));
        bool perfect = (shot.Flags & ShotFlags.Perfect) != 0;
        shot.SpeedScale = Mathf.Clamp(shot.SpeedScale, 0.5f, Mathf.Max(1f, arcSpeedScale.y, straightSpeedScale.y) * (perfect ? perfectSpeed : 1f));
        shot.Flags &= ShotFlags.Perfect | ShotFlags.Pierce | ShotFlags.Arc; // a long shot is only known where it lands
        if ((shot.Flags & ShotFlags.Pierce) != 0)
        {
            if (PierceReady) hitStreak.Value = 0; // used up; this arrow's own hits start the next run
            else shot.Flags &= ~ShotFlags.Pierce;
        }
        if (PartyMatch.Instance != null) PartyMatch.Instance.ServerCountShot(PartyPlayer.IdOf(this));
        if ((shot.Origin - arrowSpawnPoint.position).sqrMagnitude > k_MaxOriginError * k_MaxOriginError)
            shot.Origin = arrowSpawnPoint.position;

        // The others are judged where the shooter saw them, and that is a little in the past.
        LagCompensation.Shot rewind = LagCompensation.Measure(view, shot.FireTime, now, UsualViewDelay(), NetworkManager, out float measured);
        if (measured >= 0f) viewDelay = viewDelay < 0f ? measured : Mathf.Lerp(viewDelay, measured, k_ViewDelaySmoothing);
        if (shot.Sealed && !ServerSealHolds(ref shot, rewind)) shot.Sealed = false;

        // The server's copy starts as far along as the shooter's own arrow already is.
        SpawnArrows(shot, true, (float)(now - shot.FireTime), rewind);
        ArrowFiredRpc(shot);
    }

    [Rpc(SendTo.NotServer)]
    private void ArrowFiredRpc(ArrowShot shot)
    {
        if (IsOwner) return; // already flying since release

        float lag = Mathf.Clamp((float)(ArrowClock.Now(NetworkManager) - shot.FireTime), 0f, maxLagCompensation);
        SpawnArrows(shot, false, lag);
    }

    public static int ArrowCount(ArrowMods mods) =>
        (mods & ArrowMods.Volley) != 0 ? VolleyCount : (mods & ArrowMods.Triple) != 0 ? 3 : 1;

    // How far in the past this shooter sees the others, for a shot whose own report cannot tell: what its earlier
    // shots told, or else a guess from its round trip (the moves come to it half a trip late, are shown a little after,
    // and its shot takes the other half to arrive).
    private float UsualViewDelay()
    {
        if (viewDelay >= 0f) return viewDelay;
        if (NetworkManager == null || OwnerClientId == NetworkManager.ServerClientId) return 0f;
        float rtt = NetworkManager.NetworkConfig.NetworkTransport.GetCurrentRtt(OwnerClientId) * 0.001f;
        return Mathf.Clamp(rtt + 2f * NetworkManager.LocalTime.FixedDeltaTime, 0f, LagCompensation.MaxRewind);
    }

    private void SpawnArrows(in ArrowShot shot, bool authoritative, float lag, LagCompensation.Shot rewind = null)
    {
        int count = ArrowCount(shot.Mods);
        float speedScale = shot.SpeedScale > 0f ? shot.SpeedScale : 1f;
        for (int sub = 0; sub < count; sub++)
        {
            var arrow = ArrowProjectile.Get(arrowPrefab);
            if (arrow == null) return;

            liveArrows[ArrowKey(shot.Id, (byte)sub)] = arrow;
            arrow.Launch(this, shot, SubVelocity(shot, sub, count), (byte)sub, FlightHorizon, speedScale, authoritative, lag);
            if (rewind != null) arrow.CompensateFor(rewind);
        }

        Vector3 from = shot.Origin;
        if (count > 3)
        {
            PartyAudio.Play(PartyAudio.Sound.Dash, from, 1f, 0.6f);
            PartyCameraShake.AddAt(from, 0.25f);
        }
        else
        {
            PartyAudio.Play(PartyAudio.Sound.Dash, from, PartyPlayer.IsLocalHumanOf(this) ? 0.35f : 0.2f, 1.6f);
        }
    }

    // Every peer spreads a volley the same way: the angles come from the shot, not from chance.
    private Vector3 SubVelocity(in ArrowShot shot, int sub, int count)
    {
        if (sub == 0) return shot.Velocity;
        if (count == 3) return Quaternion.AngleAxis(sub == 1 ? -k_TripleSpread : k_TripleSpread, Vector3.up) * shot.Velocity;

        uint seed = (uint)PartyPlayer.IdOf(this) * 73856093u ^ (uint)shot.Id * 19349663u ^ (uint)sub * 83492791u;
        float angle = Next01(ref seed) * Mathf.PI * 2f;
        float tilt = Mathf.Sqrt(Next01(ref seed)) * k_VolleyCone;
        float speedScale = Mathf.Lerp(0.85f, 1.12f, Next01(ref seed));

        Vector3 direction = shot.Velocity.normalized;
        Vector3 axis = Quaternion.LookRotation(direction) * new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
        return Quaternion.AngleAxis(tilt, axis) * direction * (shot.Velocity.magnitude * speedScale);
    }

    private static float Next01(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFF) / (float)0x1000000;
    }

    /// <summary>Called by the server's copy of an arrow when it has ended.</summary>
    public void ServerReportHit(ushort shotId, byte sub, in ArrowHit hit, ShotOutcome outcome)
    {
        if (sub == 0) ServerCountOutcome(outcome); // a volley or a triple counts once, by its aimed arrow
        if (IsSpawned) ArrowHitRpc(shotId, sub, hit);
    }

    // Hits on opponents in a row earn a piercing arrow; a shot that hits nothing it was meant for starts the run
    // again. Balloons, ropes and barrels leave it as it is.
    private void ServerCountOutcome(ShotOutcome outcome)
    {
        if (outcome == ShotOutcome.Neutral || !IsSpawned) return;
        bool hit = outcome == ShotOutcome.Hit;
        if (hit && PartyMatch.Instance != null) PartyMatch.Instance.ServerCountHit(PartyPlayer.IdOf(this));
        if (PierceReady) return; // earned: it waits for the next shot
        hitStreak.Value = hit ? (byte)Mathf.Min(hitsForPierce, hitStreak.Value + 1) : (byte)0;
    }

    /// <summary>A new match: the run of hits starts again.</summary>
    public void ServerResetForMatch()
    {
        if (IsServer && IsSpawned) hitStreak.Value = 0;
    }

    [Rpc(SendTo.NotServer)]
    private void ArrowHitRpc(ushort shotId, byte sub, ArrowHit hit)
    {
        if (liveArrows.TryGetValue(ArrowKey(shotId, sub), out var arrow) && arrow != null)
            arrow.ApplyServerHit(hit);
    }

    public void Forget(ushort shotId, byte sub, ArrowProjectile arrow)
    {
        int key = ArrowKey(shotId, sub);
        if (liveArrows.TryGetValue(key, out var live) && live == arrow)
            liveArrows.Remove(key);
    }

    /// <summary>Teleport arrow: the shooter lands where it struck.</summary>
    public void ServerTeleportShooter(Vector3 point, Vector3 normal, PlayerHealth victim)
    {
        if (!IsServer || !IsSpawned) return;
        if (TryGetComponent(out PlayerHealth self) && self.IsDead) return;

        Vector3 destination = point + (normal.sqrMagnitude > 0.5f ? normal : Vector3.up) * 0.6f;
        if (victim != null && victim != self)
        {
            Vector3 back = transform.position - victim.transform.position;
            back.y = 0f;
            destination = victim.transform.position + (back.sqrMagnitude > 0.01f ? back.normalized : Vector3.forward) * 1.3f;
        }

        int mask = ~((1 << gameObject.layer) | (1 << PartyLayers.ArrowTarget));
        if (!Physics.Raycast(destination + Vector3.up * 1.5f, Vector3.down, out RaycastHit ground, 40f, mask, QueryTriggerInteraction.Ignore))
            return; // nowhere to stand
        TeleportRpc(transform.position, ground.point + Vector3.up * 0.05f);
    }

    [Rpc(SendTo.Everyone)]
    private void TeleportRpc(Vector3 from, Vector3 to)
    {
        PartyFx.Teleport(from);
        PartyFx.Teleport(to);
        if (!IsOwner) return;

        if (TryGetComponent(out StarterAssets.ThirdPersonController mover)) mover.Warp(to);
        else transform.position = to;
        if (TryGetComponent(out ClientNetworkTransform networkTransform) && networkTransform.enabled && networkTransform.CanCommitToTransform)
            networkTransform.Teleport(to, transform.rotation, transform.localScale);
    }

    private void CleanupAfterShot()
    {
        isAiming = false;
        shotStateValid = false;
        fireQueued = false;
        pull = 0f;
        pulled = false;
        fullSince = -1f;
        releasePerfect = false;
        releaseDraw = 0f;
        OnTarget = false;
        assistTarget = null;
        arcPerson = null;
        TintCrosshair(false);
        if (trajectoryLine != null) trajectoryLine.enabled = false;
        if (crosshairInstance != null) crosshairInstance.SetActive(false);
    }

    // --- The shot being drawn ---

    // Works out the shot the pull asks for, then moves the shot shown and fired a little way towards it.
    // Everything is measured from the archer's upright axis, not from where the bow is this frame: the archer
    // turns to the shot, so the bow's own swing would otherwise feed back into the aim and make it shake.
    private void ComputeShotState(Vector2 pointer)
    {
        UpdatePull(pointer);
        Vector3 direction = PullDirection(pointer);
        Vector3 origin = BowPosition(direction);
        bool person = false;
        Vector3 sighted = drawStraight ? SightedAimPoint(pointer, origin, direction, pull, out person) : default;
        assistTarget = FindAssist(origin, direction, person, sighted, out Vector3 lockPoint);

        // An arc also locks onto an opponent near the drawn direction (the nearer in angle wins over a balloon).
        Vector3 personPoint = default;
        float personAngle = 0f;
        PlayerHealth lobbed = drawStraight ? null : FindArcPerson(origin, direction, out personPoint, out personAngle);
        if (lobbed != null && assistTarget != null && Vector3.Angle(direction, FlatDirection(origin, lockPoint)) <= personAngle) lobbed = null;
        arcPerson = lobbed;
        if (arcPerson != null)
        {
            // Solved to come down on them; where it really lands, and whether it is red, is still the aim line's call.
            assistTarget = null;
            ArcShot(BowPosition(FlatDirection(transform.position, personPoint)), personPoint, pull, true, true);
        }
        else if (assistTarget != null)
        {
            // A balloon or a trap rope close to the drawn direction: the shot goes right through it, ahead of a moving one.
            LockedShot(lockPoint);
            assistShotPoint = lockPoint;
            Vector3 drift = assistTarget.Velocity;
            if (drift.sqrMagnitude > 0.01f)
            {
                float speedScale = rawSpeedScale * ((fireQueued ? releasePerfect : PerfectNow()) ? perfectSpeed : 1f);
                float flight = Vector3.Distance(origin, lockPoint) * (drawStraight ? 1f : 1.2f) / Mathf.Max(1f, ArrowSpeed * speedScale);
                assistShotPoint = lockPoint + drift * flight;
                LockedShot(assistShotPoint);
            }
        }
        else if (drawStraight) StraightShot(BowPosition(FlatDirection(transform.position, sighted)), sighted, pull, true, k_MaxStraightPitch);
        else ArcShot(origin, origin + direction * 10f, pull, false);

        // Locked onto someone, the line keeps to them exactly: eased, it trails a running one by half a metre and misses.
        float follow = shotStateValid && arcPerson == null ? 1f - Mathf.Exp(-aimSharpness * Time.deltaTime) : 1f;
        lastLaunchVelocity = Vector3.Slerp(lastLaunchVelocity, rawVelocity, follow);
        lastGravity = Mathf.Lerp(lastGravity, rawGravity, follow);
        lastSpeedScale = Mathf.Lerp(lastSpeedScale, rawSpeedScale, follow);
        shotOrigin = BowPosition(new Vector3(lastLaunchVelocity.x, 0f, lastLaunchVelocity.z));
        shotStateValid = true;
    }

    private void LockedShot(Vector3 point)
    {
        Vector3 origin = BowPosition(FlatDirection(transform.position, point));
        if (drawStraight) StraightShot(origin, point, pull, true, k_MaxStraightPitch);
        else ArcShot(origin, point, pull, true);
    }

    private float ArrowSpeed
    {
        get
        {
            if (arrowSpeed <= 0f)
                arrowSpeed = arrowPrefab != null && arrowPrefab.TryGetComponent(out ArrowProjectile prefab) ? prefab.Speed : 20f;
            return arrowSpeed;
        }
    }

    // Where a player's straight shot is sent: what the drawn line crosses on screen. The line runs from the archer
    // away from the pull. The nearest opponent it crosses within the shot's reach is aimed at, on the body part it
    // crosses most squarely (a head, a leg, an arm held out), at the spot it crosses it; where it runs along someone
    // from head to foot (straight up or down the screen from the archer), on the part nearest chest height. With no
    // one under the line, a barrel it crosses; over open ground, chest high at the end of the reach, under the line.
    // Seen from above, a line on screen that crosses someone's head runs past them on the ground, so a level shot
    // would fly on behind them: this sends the arrow to what the line is seen to cross. 'person' tells whether it is someone.
    private Vector3 SightedAimPoint(Vector2 pointer, Vector3 origin, Vector3 flatDirection, float draw, out bool person)
    {
        person = false;
        float reach = Mathf.Lerp(straightRange.x, straightRange.y, draw);
        Vector3 feet = transform.position;
        Vector3 chest = feet + Vector3.up * straightHeight;
        Vector3 aimed = chest + flatDirection * reach;
        var view = mainCamera != null ? mainCamera : Camera.main;
        Vector2 drag = pullStart - pointer;
        if (view == null || drag.sqrMagnitude < 1f) return aimed;

        // The line starts on the archer's own upright axis at bow height, which stays put on screen as the archer turns.
        Vector3 start = view.WorldToScreenPoint(new Vector3(feet.x, origin.y, feet.z));
        if (start.z <= 0f) return aimed;
        Vector2 along = drag.normalized;

        float nearest = float.MaxValue;
        Vector3 best = default;
        foreach (PlayerHealth player in PlayerHealth.All)
        {
            if (player == null || player.IsDead || player.gameObject == gameObject) continue;
            float distance = FlatDistance(feet, player.transform.position);
            if (distance > reach || distance >= nearest) continue;
            if (!CrossedSpot(view, start, along, player.transform, true, out Vector3 spot)) continue;
            nearest = distance;
            best = spot;
            person = true;
        }
        if (person) return best;

        foreach (ExplosiveBarrel barrel in ExplosiveBarrel.All)
        {
            if (barrel == null || !barrel.IsReady) continue;
            float distance = FlatDistance(feet, barrel.transform.position);
            if (distance > reach || distance >= nearest) continue;
            if (!CrossedSpot(view, start, along, barrel.transform, false, out Vector3 spot)) continue;
            nearest = distance;
            best = spot;
        }
        if (nearest < float.MaxValue) return best;

        // Over open ground: chest high where the line reaches the end of the shot's reach.
        var chestLevel = new Plane(Vector3.up, chest);
        float limit = 2f * Mathf.Max(Screen.width, Screen.height);
        for (float step = k_SightStep; step < limit; step += k_SightStep)
        {
            Ray sight = view.ScreenPointToRay((Vector2)start + along * step);
            if (!chestLevel.Raycast(sight, out float enter)) break;
            Vector3 outward = sight.GetPoint(enter) - chest;
            outward.y = 0f;
            if (outward.sqrMagnitude > 1f) aimed = chest + outward.normalized * reach;
            if (outward.sqrMagnitude > reach * reach) break;
        }
        return aimed;
    }

    private static float FlatDistance(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

    // Where the screen line from 'start' along 'along' crosses one of 'root's colliders (only its body parts for a
    // person): on the one whose middle it passes nearest, for its size on screen, so a line through a head takes the
    // head and not an arm held out across it. Nearer chest height breaks ties, as where the line runs along someone
    // from head to foot. False if it crosses none.
    private bool CrossedSpot(Camera view, Vector2 start, Vector2 along, Transform root, bool bodyOnly, out Vector3 spot)
    {
        spot = default;
        float chestY = root.position.y + straightHeight;
        float bestScore = float.MaxValue;
        root.GetComponentsInChildren(false, s_SightParts);
        foreach (Collider part in s_SightParts)
        {
            if (part is CharacterController || part.isTrigger || !part.enabled) continue;
            if (bodyOnly && part.attachedRigidbody == null) continue;
            PartSegment(part, out Vector3 a, out Vector3 b, out float radius);

            Vector3 sa = view.WorldToScreenPoint(a), sb = view.WorldToScreenPoint(b);
            if (sa.z <= 0.1f || sb.z <= 0.1f) continue;
            float pixels = PixelsPerMetre(view, (sa.z + sb.z) * 0.5f);
            float reachPx = Mathf.Max(3f, radius * pixels);

            // The part's own line on screen against the drawn line: how close they come, and where along the part.
            Vector2 a2 = (Vector2)sa - start, b2 = (Vector2)sb - start;
            float ca = along.x * a2.y - along.y * a2.x, cb = along.x * b2.y - along.y * b2.x;
            float u, gap;
            if (ca * cb <= 0f && Mathf.Abs(ca - cb) > 1e-4f)
            {
                u = ca / (ca - cb);
                gap = 0f;
            }
            else if (Mathf.Abs(ca) <= Mathf.Abs(cb))
            {
                u = 0f;
                gap = Mathf.Abs(ca);
            }
            else
            {
                u = 1f;
                gap = Mathf.Abs(cb);
            }
            if (gap > reachPx) continue;
            if (Vector2.Dot(along, Vector2.Lerp(a2, b2, u)) <= 0f) continue; // behind the archer on screen

            Vector3 point = Vector3.Lerp(a, b, u);
            Vector2 middle = (a2 + b2) * 0.5f;
            float offMiddle = Mathf.Abs(along.x * middle.y - along.y * middle.x);
            float score = offMiddle / ((b2 - a2).magnitude * 0.5f + reachPx) + 0.1f * Mathf.Abs(point.y - chestY);
            if (score < bestScore)
            {
                bestScore = score;
                spot = point;
            }
        }
        return bestScore < float.MaxValue;
    }

    private static readonly List<Collider> s_SightParts = new List<Collider>();

    // A collider as a line with a thickness: a capsule's core, a box's long middle, a ball's centre.
    private static void PartSegment(Collider part, out Vector3 a, out Vector3 b, out float radius)
    {
        Transform t = part.transform;
        Vector3 scale = t.lossyScale;
        float size = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        switch (part)
        {
            case CapsuleCollider capsule:
            {
                Vector3 axis = capsule.direction == 0 ? Vector3.right : capsule.direction == 2 ? Vector3.forward : Vector3.up;
                float half = Mathf.Max(0f, capsule.height * 0.5f - capsule.radius);
                a = t.TransformPoint(capsule.center + axis * half);
                b = t.TransformPoint(capsule.center - axis * half);
                radius = capsule.radius * size;
                return;
            }
            case SphereCollider sphere:
                a = b = t.TransformPoint(sphere.center);
                radius = sphere.radius * size;
                return;
            case BoxCollider box:
            {
                Vector3 s = Vector3.Scale(box.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                int longest = s.x >= s.y && s.x >= s.z ? 0 : s.y >= s.z ? 1 : 2;
                Vector3 axis = longest == 0 ? Vector3.right : longest == 1 ? Vector3.up : Vector3.forward;
                float across = (s.x + s.y + s.z - s[longest]) * 0.25f;
                float half = Mathf.Max(0f, box.size[longest] * 0.5f - across / Mathf.Max(0.0001f, Mathf.Abs(scale[longest])));
                a = t.TransformPoint(box.center + axis * half);
                b = t.TransformPoint(box.center - axis * half);
                radius = across;
                return;
            }
            default:
            {
                Bounds bounds = part.bounds;
                a = b = bounds.center;
                Vector3 e = bounds.extents;
                radius = Mathf.Min(e.x, Mathf.Min(e.y, e.z));
                return;
            }
        }
    }

    private static float PixelsPerMetre(Camera view, float depth)
    {
        if (view.orthographic) return view.pixelHeight / (2f * Mathf.Max(0.01f, view.orthographicSize));
        return view.pixelHeight / (2f * Mathf.Max(0.01f, depth) * Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad));
    }

    // The balloon or armed trap rope nearest the drawn direction that this shot can reach, if one is close
    // enough to lock onto. None past someone standing in the way of a straight shot.
    private IAimAssistTarget FindAssist(Vector3 origin, Vector3 flatDirection, bool personInLine, Vector3 personAt, out Vector3 point)
    {
        point = default;
        IAimAssistTarget best = null;
        float bestAngle = float.MaxValue;
        float straightReach = Mathf.Lerp(straightRange.x, straightRange.y, pull);
        float arcReach = Mathf.Lerp(arcRange.x, arcRange.y, pull);
        float upAngle = arcAngle * Mathf.Deg2Rad;
        float gravity = Mathf.Max(0.01f, -Physics.gravity.y * gravityMultiplier);

        foreach (var candidate in AimAssistTargets.All)
        {
            if (!(candidate is Object alive) || alive == null || !candidate.AssistReady) continue;
            Vector3 at = candidate.AimPoint;
            Vector3 offset = at - origin;
            Vector3 flat = new Vector3(offset.x, 0f, offset.z);
            float distance = flat.magnitude;
            if (distance < 2f || distance > k_AssistRange) continue;
            float angle = Vector3.Angle(flatDirection, flat);
            if (angle >= bestAngle || angle > (candidate == assistTarget ? k_AssistKeepAngle : k_AssistAngle)) continue;

            if (drawStraight)
            {
                if (distance > straightReach) continue;
                if (Mathf.Atan2(offset.y, distance) * Mathf.Rad2Deg > k_MaxStraightPitch - 2f) continue;
                if (Physics.Linecast(origin, at, PartyCombat.StaticMask, QueryTriggerInteraction.Ignore)) continue; // a wall, the trap's own weight
            }
            else
            {
                // The arc locks on only when it is drawn about as far as the target needs.
                if (!ArcSpeedTo(origin, at, upAngle, gravity, out float exact)) continue;
                float needed = exact * exact * Mathf.Sin(2f * upAngle) / gravity;
                if (Mathf.Abs(arcReach - needed) > Mathf.Max(arcSnapMeters, needed * arcSnapShare)) continue;
            }
            best = candidate;
            bestAngle = angle;
            point = at;
        }

        if (best != null && drawStraight && personInLine)
        {
            Vector3 toBest = point - origin;
            if (new Vector2(personAt.x - origin.x, personAt.z - origin.z).magnitude < new Vector2(toBest.x, toBest.z).magnitude)
                return null; // someone nearer is under the drawn line: the shot is theirs to aim
        }
        return best;
    }

    // An arc drawn near an opponent locks onto them the way it does onto a balloon: within k_ArcLockAngle of the drawn
    // direction (kept up to k_ArcKeepAngle) and drawn about as far as they need (k_ArcLockMeters / k_ArcLockShare).
    // By hand a lob only struck in a 2 m window of reach (about 15 px of pull) and within 0.5-1.6 degrees. Over cover
    // too: that is what a lob is for. No lead: a sealed arc follows its target (ArrowProjectile).
    private PlayerHealth FindArcPerson(Vector3 origin, Vector3 flatDirection, out Vector3 point, out float bestAngle)
    {
        point = default;
        bestAngle = float.MaxValue;
        PlayerHealth best = null;
        float arcReach = Mathf.Lerp(arcRange.x, arcRange.y, pull);
        float upAngle = arcAngle * Mathf.Deg2Rad;
        float gravity = Mathf.Max(0.01f, -Physics.gravity.y * gravityMultiplier);

        foreach (var player in PlayerHealth.All)
        {
            if (player == null || player.IsDead || player.gameObject == gameObject) continue;
            Vector3 at = player.transform.position + Vector3.up * k_ArcAimHeight;
            Vector3 flat = at - origin;
            flat.y = 0f;
            float distance = flat.magnitude;
            if (distance < 2f || distance > k_AssistRange) continue;
            float angle = Vector3.Angle(flatDirection, flat);
            if (angle >= bestAngle || angle > (player == arcPerson ? k_ArcKeepAngle : k_ArcLockAngle)) continue;
            if (!ArcSpeedTo(origin, at, upAngle, gravity, out float exact)) continue;
            float needed = exact * exact * Mathf.Sin(2f * upAngle) / gravity;
            if (Mathf.Abs(arcReach - needed) > Mathf.Max(k_ArcLockMeters, needed * k_ArcLockShare)) continue;
            best = player;
            bestAngle = angle;
            point = at;
        }
        return best;
    }

    // The way the pull sends the arrow, like a slingshot: from the pointer back towards where it was pressed, as
    // seen on the ground at the archer's feet, so it stays right whichever way the camera is turned.
    private Vector3 PullDirection(Vector2 pointer)
    {
        var view = mainCamera != null ? mainCamera : Camera.main;
        if (view == null) return FlatDirection(transform.position, transform.position + transform.forward);

        var ground = new Plane(Vector3.up, transform.position);
        Ray from = view.ScreenPointToRay(pullStart), to = view.ScreenPointToRay(pointer);
        if (ground.Raycast(from, out float a) && ground.Raycast(to, out float b))
        {
            Vector3 flat = from.GetPoint(a) - to.GetPoint(b);
            flat.y = 0f;
            if (flat.sqrMagnitude > 1e-4f) return flat.normalized;
        }

        // Pressed above the horizon: the camera's own axes, laid flat.
        Vector2 drag = pullStart - pointer;
        Vector3 right = view.transform.right, forward = view.transform.forward;
        right.y = 0f;
        forward.y = 0f;
        Vector3 direction = right.normalized * drag.x + forward.normalized * drag.y;
        return direction.sqrMagnitude > 1e-6f ? direction.normalized : FlatDirection(transform.position, transform.position + transform.forward);
    }

    // Where the bow is once the archer faces 'flatDirection': the spawn point turned about the archer's upright axis.
    private Vector3 BowPosition(Vector3 flatDirection)
    {
        Vector3 facing = new Vector3(transform.forward.x, 0f, transform.forward.z);
        if (flatDirection.sqrMagnitude < 1e-6f || facing.sqrMagnitude < 1e-6f) return arrowSpawnPoint.position;
        float turn = Vector3.SignedAngle(facing, flatDirection, Vector3.up);
        return transform.position + Quaternion.AngleAxis(turn, Vector3.up) * (arrowSpawnPoint.position - transform.position);
    }

    // Up at a fixed angle, towards the target; the draw decides how far it carries. A bot's shot ('locked'),
    // drawn about the right amount, lands right on its target; 'snapped' (a lob locked onto someone, its draw already
    // judged near enough) lands on it whatever the draw.
    private void ArcShot(Vector3 origin, Vector3 target, float draw, bool locked, bool snapped = false)
    {
        Vector3 direction = FlatDirection(origin, target);
        float range = Mathf.Lerp(arcRange.x, arcRange.y, draw);
        float angle = arcAngle * Mathf.Deg2Rad;
        float gravity = Mathf.Max(0.01f, -Physics.gravity.y * gravityMultiplier);
        float speed = Mathf.Sqrt(range * gravity / Mathf.Sin(2f * angle)); // reaches 'range' over level ground
        if (locked && ArcSpeedTo(origin, target, angle, gravity, out float exact))
        {
            float needed = exact * exact * Mathf.Sin(2f * angle) / gravity; // the same shot, as a reach over level ground
            if (snapped || Mathf.Abs(range - needed) <= Mathf.Max(arcSnapMeters, needed * arcSnapShare)) speed = exact;
        }
        rawVelocity = (direction * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle)) * Mathf.Min(speed, k_MaxShotSpeed);
        rawGravity = gravityMultiplier;
        rawSpeedScale = Mathf.Lerp(arcSpeedScale.x, arcSpeedScale.y, draw);
    }

    // Straight at the target; the draw decides how far it flies before it drops away. Sent 'through' a target within
    // that reach (a bot's mark, the spot a player's line crosses on screen, a locked balloon) it is aimed a little high so that it
    // goes right through it, but never steeper than 'maxPitch' up or down.
    private void StraightShot(Vector3 origin, Vector3 target, float draw, bool through, float maxPitch)
    {
        Vector3 toTarget = target - origin;
        Vector3 flat = FlatDirection(origin, target);
        if (new Vector2(toTarget.x, toTarget.z).sqrMagnitude < 0.25f) toTarget = flat; // pointing at our own feet
        Vector3 direction = toTarget.normalized;

        // The curve is the arrow's falling: nearly none along its range, then down. Fast enough to look straight,
        // slow enough that ordinary gravity at most still brings it down by the end of the range.
        float range = Mathf.Lerp(straightRange.x, straightRange.y, draw);
        float g = -Physics.gravity.y;
        float speed = Mathf.Min(30f, range * Mathf.Sqrt(g / (2f * k_StraightDrop)));
        float time = range / speed;
        rawGravity = Mathf.Clamp(2f * k_StraightDrop / (g * time * time), 0f, 1f);

        float distance = new Vector2(toTarget.x, toTarget.z).magnitude;
        if (through && distance <= range && AimThrough(toTarget, speed, g * rawGravity, out Vector3 aimed))
            direction = aimed;

        float maxRise = Mathf.Sin(maxPitch * Mathf.Deg2Rad);
        if (Mathf.Abs(direction.y) > maxRise)
            direction = flat * Mathf.Cos(maxPitch * Mathf.Deg2Rad) + Vector3.up * (Mathf.Sign(direction.y) * maxRise);

        rawVelocity = direction * speed;
        rawSpeedScale = Mathf.Lerp(straightSpeedScale.x, straightSpeedScale.y, draw);
    }

    // The launch speed at 'angle' that brings an arrow down onto 'target'. False if that angle cannot reach it.
    private static bool ArcSpeedTo(Vector3 origin, Vector3 target, float angle, float gravity, out float speed)
    {
        speed = 0f;
        float distance = new Vector2(target.x - origin.x, target.z - origin.z).magnitude;
        float rise = target.y - origin.y;
        float cos = Mathf.Cos(angle);
        float denominator = 2f * cos * cos * (distance * Mathf.Tan(angle) - rise);
        if (distance < 0.5f || denominator <= 0.01f) return false; // too close, or too high for this angle
        speed = Mathf.Sqrt(gravity * distance * distance / denominator);
        return speed <= k_MaxShotSpeed;
    }

    // The direction, at 'speed', of the flatter of the two paths that pass through 'offset'. False if it is out of reach.
    private static bool AimThrough(Vector3 offset, float speed, float gravity, out Vector3 direction)
    {
        direction = offset.normalized;
        Vector3 flat = new Vector3(offset.x, 0f, offset.z);
        float distance = flat.magnitude;
        if (distance < 0.5f || gravity < 0.001f) return true; // nothing to make up for
        float v2 = speed * speed;
        float discriminant = v2 * v2 - gravity * (gravity * distance * distance + 2f * offset.y * v2);
        if (discriminant < 0f) return false;
        float pitch = Mathf.Atan((v2 - Mathf.Sqrt(discriminant)) / (gravity * distance));
        direction = flat / distance * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch);
        return true;
    }

    private Vector3 FlatDirection(Vector3 origin, Vector3 target)
    {
        Vector3 flat = new Vector3(target.x - origin.x, 0f, target.z - origin.z);
        if (flat.sqrMagnitude > 0.0001f) return flat.normalized;
        Vector3 forward = new Vector3(transform.forward.x, 0f, transform.forward.z);
        return forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
    }

    private void PredictTrajectoryIfAvailable()
    {
        if (trajectoryPredictor == null || trajectoryLine == null) return;

        float step = Mathf.Max(0.005f, previewTimeStep);
        bool throughPeople = PierceReady || (powerUps != null && (powerUps.PredictedMods() & ArrowMods.Giant) != 0);
        trajectoryPredictor.PredictTrajectory(
            shotOrigin,
            lastLaunchVelocity,
            trajectoryLine,
            Mathf.CeilToInt(FlightHorizon / step) + 1,
            step,
            lastGravity,
            throughPeople
        );
    }

    // On the spot the shot will touch, exactly: the ring lies on the surface there, the dot sits on the very spot.
    // Both keep the same size on screen however far away the spot is.
    private void UpdateMarker(Vector3 spot, Vector3 normal)
    {
        if (crosshairInstance == null) return;

        float scale = 1f;
        var view = mainCamera != null ? mainCamera : Camera.main;
        if (view != null && !view.orthographic)
        {
            Transform eye = view.transform;
            float depth = Vector3.Dot(spot - eye.position, eye.forward);
            float archerDepth = Vector3.Dot(transform.position - eye.position, eye.forward);
            if (depth > 0.1f && archerDepth > 0.1f) scale = depth / archerDepth;
        }

        if (normal.sqrMagnitude < 0.5f) normal = Vector3.up;
        Quaternion flat = Quaternion.LookRotation(normal); // a sprite lies across its forward axis
        crosshairInstance.transform.position = spot;
        float ring = markerSize * scale / markerRingWidth;
        markerRing.SetPositionAndRotation(spot, flat);
        markerRing.localScale = Vector3.one * ring;
        markerRingShadow.SetPositionAndRotation(spot, flat);
        markerRingShadow.localScale = Vector3.one * ring * 1.12f;
        markerDot.position = spot;
        markerDot.localScale = Vector3.one * markerDotSize * scale;
        markerDotShadow.position = spot;
        markerDotShadow.localScale = Vector3.one * markerDotSize * scale * 1.45f;
    }

    /// <summary>The way the drawn shot will leave; before the pull is long enough, the way the archer faces, so it holds still.</summary>
    public Vector3 GetLaunchDirection()
    {
        if (isAiming && (BotDriven || pulled) && shotStateValid) return lastLaunchVelocity;
        return new Vector3(transform.forward.x, 0f, transform.forward.z);
    }

    // LineRenderer'a erişim sağlayan metod
    public LineRenderer GetTrajectoryLine()
    {
        return trajectoryLine;
    }

    // Trajectory'nin en yüksek (pik) noktasını hesaplayan metod
    public Vector3 GetTrajectoryPeakPoint()
    {
        if (trajectoryLine == null || trajectoryLine.positionCount <= 0)
            return Vector3.zero;

        Vector3 highestPoint = trajectoryLine.GetPosition(0);
        float maxHeight = highestPoint.y;

        // Tüm noktaları kontrol ederek en yüksek y değerine sahip olanı bul
        for (int i = 1; i < trajectoryLine.positionCount; i++)
        {
            Vector3 point = trajectoryLine.GetPosition(i);
            if (point.y > maxHeight)
            {
                maxHeight = point.y;
                highestPoint = point;
            }
        }

        return highestPoint;
    }
}
