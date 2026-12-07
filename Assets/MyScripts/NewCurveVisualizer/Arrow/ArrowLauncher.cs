using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class ArrowLauncher : NetworkBehaviour
{
    [Header("Arrow Settings")]
    [SerializeField] private GameObject arrowPrefab;
    [SerializeField] private Transform arrowSpawnPoint;
    [SerializeField] private float maxPower = 25f;
    [SerializeField] private float powerMultiplier = 2f;
    [SerializeField] private float straightArrowSpeedMultiplier = 2f; // Düz atışta hız çarpanı

    [Header("Visual")]
    [SerializeField] private LineRenderer trajectoryLine;
    [SerializeField] private int trajectoryPoints = 50;
    [SerializeField] private float trajectoryTimeStep = 0.1f;
    [SerializeField, Tooltip("Time between points of the aim line. Smaller is smoother.")]
    private float previewTimeStep = 0.03f;

    [Header("Network")]
    [SerializeField, Tooltip("Most seconds of a shooter's network delay the server makes up for.")]
    private float maxLagCompensation = 0.3f;

    [Header("Crosshair Settings")]
    [SerializeField] private GameObject crosshairPrefab;
    [SerializeField] private float crosshairSize = 0.5f;
    [SerializeField] private LayerMask layerMask = ~0; // Default to everything
    private GameObject crosshairInstance;
    [SerializeField] private Transform aim;

    [Header("Isometric Settings")]
    [SerializeField] private bool useIsometricMode = true;

    [Header("Trajectory Curvature")]
    [SerializeField, Range(0.1f, 5f)] private float arcHeightMultiplier = 1f;
    [SerializeField, Range(0.1f, 3f)] private float gravityMultiplier = 1f;

    [Header("Flatten Settings")]
    [SerializeField] private float flattenStartDragDistance = 100f;
    [SerializeField] private float flattenMaxDragDistance = 300f;
    [SerializeField] private float minGravityMultiplier = 0.01f;
    [SerializeField] private float completelyFlatThreshold = 0.95f;

    [Header("Input Thresholds")]
    [SerializeField] private float minDragDistance = 12f; // Atış başlaması için minimum sürükleme (px)

    [Header("Accuracy / Hand Tremor (meters)")]
    [SerializeField] private float maxDeviationRadius = 0.5f; // Maks sapma yarıçapı metre cinsinden
    [SerializeField, Range(0f, 1f)] private float playerExperience = 0f; // 0 = acemi (maks sapma), 1 = usta (0 sapma)

    [Header("Deviation Wave Settings")]
    [SerializeField, Tooltip("Perlin noise ile dalga hızını kontrol eder (Hz)")] private float deviationFrequency = 1.4f;
    [SerializeField, Tooltip("Ofsetin kareler arasında ne kadar hızlı yumuşatılacağını kontrol eder; 0 = kapalı")] private float deviationSmoothing = 8f;

    // Input / durum
    private Vector3 startMousePosition;
    public bool isAiming;
    private bool dragPassedThreshold;

    [SerializeField] private Camera mainCamera; // inspector'dan atanabilir
    [SerializeField] private TrajectoryPredictor trajectoryPredictor; // inspector'dan atanabilir

    // Hesaplanan ara değerler (cache)
    private bool shotStateValid;
    private Vector3 lastLaunchVelocity;
    private Vector3 lastAdjustedVelocity;
    private float lastFlattenFactor;
    private float lastEffectiveGravity;
    private bool lastIsStraightShot;

    // Mevcut sapma ofseti (görsel + spawn için kullanılır). Y ekseni 0 tutulur.
    private Vector3 currentDeviationOffset = Vector3.zero;

    // Perlin noise tohumları ve hedefleme başlangıç zamanı
    private float deviationNoiseSeedX;
    private float deviationNoiseSeedY;
    private float aimStartTime;

    // Arrows are local objects on every peer; only the shot and its outcome are sent.
    private const float k_MaxOriginError = 3f;
    private const float k_RemoteAimSharpness = 20f;
    private ushort nextShotId;
    private readonly Dictionary<ushort, ArrowProjectile> liveArrows = new Dictionary<ushort, ArrowProjectile>();
    private IKControl ikControl;
    private bool dead;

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

    private void CreateCrosshair()
    {
        if (crosshairPrefab != null)
        {
            crosshairInstance = Instantiate(crosshairPrefab, transform);
        }
        else
        {
            crosshairInstance = new GameObject("Crosshair");
            crosshairInstance.transform.SetParent(transform);
            var sr = crosshairInstance.AddComponent<SpriteRenderer>();
            sr.sprite = Resources.Load<Sprite>("UI/Crosshair");
        }

        crosshairInstance.transform.localScale = Vector3.one * crosshairSize;
        crosshairInstance.SetActive(false);
    }

    private void Update()
    {
        if (!IsSpawned) return;
        if (!IsOwner)
        {
            ApplyRemoteAim();
            return;
        }

        if (dead) return;

        HandleInput();
        if (isAiming)
        {
            UpdateAiming();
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
        if (Input.GetMouseButtonDown(0))
        {
            StartAiming();
        }
        else if (Input.GetMouseButtonUp(0) && isAiming)
        {
            FireArrow();
        }
    }

    private void StartAiming()
    {
        startMousePosition = Input.mousePosition;
        isAiming = true;
        shotStateValid = false;
        dragPassedThreshold = false; // Eşik henüz aşılmadı
        currentDeviationOffset = Vector3.zero;

        // Her nişan alma başlangıcında farklı ama yumuşak bir Perlin hareketi başlat
        deviationNoiseSeedX = Random.Range(0f, 1000f);
        deviationNoiseSeedY = Random.Range(1000f, 2000f);
        aimStartTime = Time.time;
    }

    private void UpdateAiming()
    {
        // Eşik aşılmadıysa kontrol et
        if (!dragPassedThreshold)
        {
            if (CurrentDragDistance() < minDragDistance)
                return; // Henüz hedefleme başlamasın

            dragPassedThreshold = true;
            if (trajectoryLine != null) trajectoryLine.enabled = true;
            if (crosshairInstance != null) crosshairInstance.SetActive(true);
        }

        ComputeShotState();
        PredictTrajectoryIfAvailable();
        UpdateCrosshairPosition();
    }

    private void FireArrow()
    {
        // Minimum sürükleme sağlanmadıysa atışı iptal et
        if (!dragPassedThreshold)
        {
            CleanupAfterShot();
            return;
        }
        if (!shotStateValid)
            ComputeShotState(); // Çok hızlı tıklayıp bıraktıysa emin ol

        // Geçersiz/çok küçük hızlar için koruma
        if (lastAdjustedVelocity.sqrMagnitude < 1e-4f)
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

        // The arrow leaves along the line the player was shown.
        var shot = new ArrowShot
        {
            Id = ++nextShotId,
            Origin = arrowSpawnPoint.position,
            Velocity = DeviatedVelocity(),
            GravityMul = lastEffectiveGravity,
            Straight = lastIsStraightShot,
            FireTime = ArrowClock.Now(NetworkManager)
        };

        if (IsServer)
        {
            ServerLaunch(shot);
        }
        else
        {
            // Show our own arrow now; the server starts its copy when the message arrives.
            SpawnArrow(shot, false, 0f);
            FireArrowRpc(shot);
        }

        CleanupAfterShot();
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void FireArrowRpc(ArrowShot shot)
    {
        ServerLaunch(shot);
    }

    private void ServerLaunch(ArrowShot shot)
    {
        if (TryGetComponent(out PlayerHealth shooterHealth) && shooterHealth.IsDead) return; // the dead do not shoot

        double now = ArrowClock.Now(NetworkManager);
        shot.FireTime = System.Math.Clamp(shot.FireTime, now - maxLagCompensation, now);
        shot.Velocity = Vector3.ClampMagnitude(shot.Velocity, maxPower * Mathf.Max(1f, straightArrowSpeedMultiplier) + maxDeviationRadius);
        shot.GravityMul = Mathf.Clamp(shot.GravityMul, 0f, Mathf.Max(gravityMultiplier, minGravityMultiplier));
        if ((shot.Origin - arrowSpawnPoint.position).sqrMagnitude > k_MaxOriginError * k_MaxOriginError)
            shot.Origin = arrowSpawnPoint.position;

        // The server's copy starts as far along as the shooter's own arrow already is.
        SpawnArrow(shot, true, (float)(now - shot.FireTime));
        ArrowFiredRpc(shot);
    }

    [Rpc(SendTo.NotServer)]
    private void ArrowFiredRpc(ArrowShot shot)
    {
        if (IsOwner) return; // already flying since release

        float lag = Mathf.Clamp((float)(ArrowClock.Now(NetworkManager) - shot.FireTime), 0f, maxLagCompensation);
        SpawnArrow(shot, false, lag);
    }

    private void SpawnArrow(in ArrowShot shot, bool authoritative, float lag)
    {
        var arrow = ArrowProjectile.Get(arrowPrefab);
        if (arrow == null) return;

        liveArrows[shot.Id] = arrow;
        arrow.Launch(this, shot, FlightHorizon, shot.Straight ? straightArrowSpeedMultiplier : 1f, authoritative, lag);
    }

    /// <summary>Called by the server's copy of an arrow when it has ended.</summary>
    public void ServerReportHit(ushort shotId, in ArrowHit hit)
    {
        if (IsSpawned) ArrowHitRpc(shotId, hit);
    }

    [Rpc(SendTo.NotServer)]
    private void ArrowHitRpc(ushort shotId, ArrowHit hit)
    {
        if (liveArrows.TryGetValue(shotId, out var arrow) && arrow != null)
            arrow.ApplyServerHit(hit);
    }

    public void Forget(ushort shotId, ArrowProjectile arrow)
    {
        if (liveArrows.TryGetValue(shotId, out var live) && live == arrow)
            liveArrows.Remove(shotId);
    }

    private void CleanupAfterShot()
    {
        isAiming = false;
        shotStateValid = false;
        dragPassedThreshold = false;
        currentDeviationOffset = Vector3.zero;
        if (trajectoryLine != null) trajectoryLine.enabled = false;
        if (crosshairInstance != null) crosshairInstance.SetActive(false);
    }

    // --- Hesaplama Akışı ---
    private void ComputeShotState()
    {
        lastLaunchVelocity = CalculateLaunchVelocity();
        lastFlattenFactor = CalculateFlattenFactor();

        lastEffectiveGravity = Mathf.Lerp(gravityMultiplier, minGravityMultiplier, lastFlattenFactor);
        lastAdjustedVelocity = AdjustVelocityForFlattening(lastLaunchVelocity, lastFlattenFactor);

        lastIsStraightShot = false;
        if (lastFlattenFactor > completelyFlatThreshold)
        {
            float t = (lastFlattenFactor - completelyFlatThreshold) / (1f - completelyFlatThreshold);
            float speedMultiplier = Mathf.Lerp(1f, straightArrowSpeedMultiplier, t);
            lastAdjustedVelocity *= speedMultiplier;
            lastIsStraightShot = true;
        }

        // Her frame sapma offsetini hesapla (Y ekseni 0 kalır). Tecrübe arttıkça sapma azalır.
        currentDeviationOffset = CalculateDeviationOffset(lastAdjustedVelocity);

        shotStateValid = true;
    }

    private void PredictTrajectoryIfAvailable()
    {
        if (trajectoryPredictor == null || trajectoryLine == null) return;

        float step = Mathf.Max(0.005f, previewTimeStep);
        trajectoryPredictor.PredictTrajectory(
            arrowSpawnPoint.position, // sabit çıkış noktası
            DeviatedVelocity(),
            trajectoryLine,
            Mathf.CeilToInt(FlightHorizon / step) + 1,
            step,
            lastEffectiveGravity
        );
    }

    // Sapmayı velocity'ye uygula, pozisyon sabit kalsın (sadece XZ düzleminde)
    private Vector3 DeviatedVelocity()
    {
        Vector3 deviatedVelocity = lastAdjustedVelocity;
        if (currentDeviationOffset.sqrMagnitude > 0.0001f)
        {
            Vector3 deviationDir = currentDeviationOffset;
            deviationDir.y = 0f;
            deviatedVelocity += deviationDir;
        }
        return deviatedVelocity;
    }

    // --- Yardımcı Metotlar ---
    private Vector3 CalculateLaunchVelocity()
    {
        Vector3 currentMouse = Input.mousePosition;
        Vector3 mouseDelta = startMousePosition - currentMouse;

        if (useIsometricMode)
            return CalculateIsometricLaunchVelocity(mouseDelta);

        // Isometric kapalı: Kamera derinliğine göre basit projeksiyon
        float depth = mainCamera.WorldToScreenPoint(arrowSpawnPoint.position).z;
        Vector3 startWorld = mainCamera.ScreenToWorldPoint(new Vector3(startMousePosition.x, startMousePosition.y, depth));
        Vector3 currentWorld = mainCamera.ScreenToWorldPoint(new Vector3(currentMouse.x, currentMouse.y, depth));
        Vector3 dragWorld = startWorld - currentWorld;

        Vector3 launchVelocity = dragWorld * powerMultiplier;
        return Vector3.ClampMagnitude(launchVelocity, maxPower);
    }

    private Vector3 CalculateIsometricLaunchVelocity(Vector3 mouseDelta)
    {
        Vector3 fwd = mainCamera.transform.forward; // Y bileşeni sıfırlanarak yataya projekte edilir
        Vector3 right = mainCamera.transform.right;

        fwd.y = 0f;
        right.y = 0f;
        fwd.Normalize();
        right.Normalize();

        Vector3 horizontal = (mouseDelta.x * right + mouseDelta.y * fwd) * 0.01f;

        float dragMag = mouseDelta.magnitude;
        float vertical = Mathf.Clamp(dragMag * 0.01f * arcHeightMultiplier, 0f, maxPower * 0.5f);

        Vector3 v = horizontal * powerMultiplier;
        v.y = vertical * powerMultiplier;

        return Vector3.ClampMagnitude(v, maxPower);
    }

    private Vector3 AdjustVelocityForFlattening(Vector3 originalVelocity, float flattenFactor)
    {
        if (flattenFactor <= 0f) return originalVelocity;

        Vector3 flat = new Vector3(originalVelocity.x, 0f, originalVelocity.z);
        float speed = originalVelocity.magnitude;
        if (flat.sqrMagnitude > 1e-6f)
            flat = flat.normalized * speed;

        return Vector3.Lerp(originalVelocity, flat, flattenFactor);
    }

    private float CalculateFlattenFactor()
    {
        float dragDistance = (startMousePosition - Input.mousePosition).magnitude;
        if (dragDistance < flattenStartDragDistance) return 0f;
        if (dragDistance >= flattenMaxDragDistance) return 1f;
        float t = (dragDistance - flattenStartDragDistance) / (flattenMaxDragDistance - flattenStartDragDistance);
        return t * t * (3f - 2f * t); // smoothstep
    }

    private float CurrentDragDistance() => (startMousePosition - Input.mousePosition).magnitude;

    private void UpdateCrosshairPosition()
    {
        if (crosshairInstance == null || trajectoryLine == null || trajectoryLine.positionCount <= 0) return;

        Vector3 landing = trajectoryLine.GetPosition(trajectoryLine.positionCount - 1);
        Vector3 surfaceNormal = Vector3.up;

        if (trajectoryLine.positionCount > 1)
        {
            Vector3 prev = trajectoryLine.GetPosition(trajectoryLine.positionCount - 2);
            Vector3 dir = landing - prev;
            float dist = dir.magnitude;

            if (dist > 0.01f)
            {
                dir /= dist;
                if (Physics.Raycast(prev, dir, out RaycastHit hit, dist + 0.1f, layerMask))
                {
                    surfaceNormal = hit.normal;
                    landing = hit.point;
                }
            }
        }

        crosshairInstance.transform.SetPositionAndRotation(landing + surfaceNormal * 0.01f, Quaternion.FromToRotation(Vector3.forward, surfaceNormal));
        Vector3 peak = GetTrajectoryPeakPoint();
        aim.position = peak;
    }

    // Yeni: Perlin-based dalga (wave) sapma; Y=0 korunur. launchVelocity yönüne göre XZ düzleminde dalga üretir.
    private Vector3 CalculateDeviationOffset(Vector3 launchVelocity)
    {
        // Tecrübeye göre yarıçap küçülür (1 => 0 sapma)
        float radius = Mathf.Lerp(maxDeviationRadius, 0f, Mathf.Clamp01(playerExperience));
        if (radius <= 0f)
            return Vector3.zero;

        // Zamanı aim başlangıcından alıyoruz ki nişan alma başladığında ani sıçrama olmasın
        float t = (Time.time - aimStartTime) * deviationFrequency;

        // İki farklı Perlin kanalı: biri lateral (right), biri ileri (forward) için
        float sampleX = (Mathf.PerlinNoise(deviationNoiseSeedX, t) - 0.5f) * 2f;      // [-1,1]
        float sampleY = (Mathf.PerlinNoise(deviationNoiseSeedY, t * 1.17f) - 0.5f) * 2f; // farklı ölçek => daha organik hareket

        Vector2 sample = new Vector2(sampleX, sampleY) * radius; // metre cinsinden hedef ofset

        // Launch yönünün XZ projeksiyonunu al; eğer çok küçükse world forward kullan
        Vector3 forwardXZ = new Vector3(launchVelocity.x, 0f, launchVelocity.z);
        if (forwardXZ.sqrMagnitude < 1e-6f)
            forwardXZ = new Vector3(transform.forward.x, 0f, transform.forward.z);
        forwardXZ.y = 0f;
        forwardXZ.Normalize();

        Vector3 rightXZ = Vector3.Cross(Vector3.up, forwardXZ).normalized;

        Vector3 targetOffset = rightXZ * sample.x + forwardXZ * sample.y;
        targetOffset.y = 0f;

        // İsteğe bağlı yumuşatma — daha doğal, dalgalı hareket için
        if (deviationSmoothing > 0f)
        {
            // basit LERP ile smoothing (daha yüksek değer = daha hızlı takip)
            currentDeviationOffset = Vector3.Lerp(currentDeviationOffset, targetOffset, Mathf.Clamp01(Time.deltaTime * deviationSmoothing));
        }
        else
        {
            currentDeviationOffset = targetOffset;
        }

        return currentDeviationOffset;
    }

    public Vector3 GetLaunchDirection()
    {
        // Aiming sırasında güncel fırlatma yönü; yoksa Vector3.zero döner
        return lastLaunchVelocity;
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