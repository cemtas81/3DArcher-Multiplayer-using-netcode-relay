using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Local visual effects. Nothing here is networked: the server announces an event and every
/// peer plays it on its own. Event effects are pooled; nothing is created per event after warm-up.
/// </summary>
public static class PartyFx
{
    private static readonly Dictionary<GameObject, Stack<GameObject>> s_Pools = new Dictionary<GameObject, Stack<GameObject>>();
    private static readonly Dictionary<GameObject, GameObject> s_Source = new Dictionary<GameObject, GameObject>();
    private static FxRunner s_Runner;
    private static Material s_ParticleMaterial;
    private static Material s_TransparentMaterial;
    private static Texture2D s_SoftDot;

    // How many of each heavy effect may play at once: a hundred-arrow volley still reads as one event
    // and does not fill the screen (or the frame) with particles and lights.
    private sealed class Budget
    {
        public readonly int Max;
        public int Active;
        public Budget(int max) => Max = max;
    }

    private static readonly Budget s_Explosions = new Budget(24);
    private static readonly Budget s_Fires = new Budget(12);
    private static readonly Budget s_Ice = new Budget(8);
    private static readonly Budget s_Lights = new Budget(10);

    private static bool Take(Budget budget, float seconds)
    {
        if (budget.Active >= budget.Max) return false;
        budget.Active++;
        Runner.StartCoroutine(Release(budget, seconds));
        return true;
    }

    private static IEnumerator Release(Budget budget, float seconds)
    {
        yield return new WaitForSeconds(seconds);
        budget.Active = Mathf.Max(0, budget.Active - 1);
    }

    private static FxRunner Runner
    {
        get
        {
            if (s_Runner == null)
            {
                var go = new GameObject("PartyFx");
                Object.DontDestroyOnLoad(go);
                s_Runner = go.AddComponent<FxRunner>();
                s_Pools.Clear();
                s_Source.Clear();
                s_Explosions.Active = s_Fires.Active = s_Ice.Active = s_Lights.Active = 0;
            }
            return s_Runner;
        }
    }

    // ------------------------------------------------------------------ events

    public static void Explosion(Vector3 position, float radius)
    {
        PartyAudio.Play(PartyAudio.Sound.Explosion, position, Mathf.Clamp(radius / 4f, 0.5f, 1.2f));
        PartyCameraShake.AddAt(position, Mathf.Clamp(radius / 5f, 0.3f, 1f));
        PushBodies(position, radius);

        if (!Take(s_Explosions, 2.5f)) return;

        var assets = PartyAssets.Instance;
        float scale = radius / 1.6f;
        if (assets != null && assets.explosion != null) Spawn(assets.explosion, position, Quaternion.identity, scale, 3f);
        else Burst(position, new Color(1f, 0.45f, 0.1f), 40, radius * 2.5f, 0.6f, 0.6f, 0f);
        if (assets != null && assets.smoke != null) Spawn(assets.smoke, position + Vector3.up * 0.5f, Quaternion.identity, scale * 0.6f, 4f);
        Flash(position, new Color(1f, 0.6f, 0.25f), radius * 3f, 0.25f);
    }

    public static void FireZone(Vector3 position, float radius, float seconds)
    {
        PartyAudio.Play(PartyAudio.Sound.FireStart, position, 0.8f);
        var assets = PartyAssets.Instance;
        if (!Take(s_Fires, seconds))
        {
            Burst(position, new Color(1f, 0.5f, 0.1f), 8, 1.5f, 0.6f, 0.3f, -1f);
            return;
        }
        if (assets != null && assets.fireLoop != null)
        {
            // A few flames spread over the burning area.
            int count = Mathf.Clamp(Mathf.RoundToInt(radius * 1.6f), 1, 4);
            for (int i = 0; i < count; i++)
            {
                float angle = i * Mathf.PI * 2f / count;
                Vector3 offset = i == 0 ? Vector3.zero : new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius * 0.6f;
                Spawn(assets.fireLoop, position + offset, Quaternion.identity, radius * 0.45f, seconds, true);
            }
        }
        else
        {
            Burst(position, new Color(1f, 0.5f, 0.1f), 30, 2f, 1f, 0.5f, -1f);
        }
        Flash(position, new Color(1f, 0.5f, 0.1f), radius * 3f, seconds, 1.5f);
    }

    public static void IceBurst(Vector3 position, float radius)
    {
        PartyAudio.Play(PartyAudio.Sound.Freeze, position, 0.8f);
        var assets = PartyAssets.Instance;
        // The crystal prefab is large; a third of the freeze radius looks right.
        if (assets != null && assets.iceHit != null && Take(s_Ice, 2.5f))
            Spawn(assets.iceHit, position, Quaternion.identity, Mathf.Clamp(radius * 0.22f, 0.2f, 0.45f), 2.5f);
        Burst(position, new Color(0.6f, 0.9f, 1f), 16, radius * 2f, 0.7f, 0.25f, 0.5f);
    }

    /// <summary>A giant arrow's landing: a ring of dust out to the radius it hurts, a thud and a shake.</summary>
    public static void Slam(Vector3 position, float radius)
    {
        PartyAudio.Play(PartyAudio.Sound.Crush, position, 0.9f);
        PartyCameraShake.AddAt(position, Mathf.Clamp(radius / 6f, 0.3f, 0.7f));
        PushBodies(position, radius);
        Ring(position, new Color(0.75f, 0.65f, 0.5f), radius);
        Dust(position, radius * 0.6f);
        Burst(position, new Color(0.55f, 1f, 0.35f), 18, radius * 1.5f, 0.5f, 0.25f, 1f);
    }

    private static readonly Stack<ParticleSystem> s_Rings = new Stack<ParticleSystem>();

    /// <summary>A flat ring of dots running out along the ground to 'radius': shows how far a blast reaches.</summary>
    public static void Ring(Vector3 position, Color color, float radius)
    {
        const float lifetime = 0.35f;
        var runner = Runner;
        ParticleSystem ps = null;
        while (s_Rings.Count > 0 && ps == null) ps = s_Rings.Pop();
        if (ps == null)
        {
            var go = new GameObject("Ring");
            go.transform.SetParent(runner.transform, false);
            ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 120;
            main.startLifetime = lifetime;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Circle; // flat, flying out from the middle
            shape.radius = 0.2f;
            shape.radiusThickness = 0f;
            shape.rotation = new Vector3(90f, 0f, 0f);
            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0.3f));
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = ParticleMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        ps.transform.position = position + Vector3.up * 0.25f;
        var m = ps.main;
        m.startColor = new ParticleSystem.MinMaxGradient(color, Color.Lerp(color, Color.white, 0.4f));
        m.startSpeed = radius / lifetime;
        m.startSize = new ParticleSystem.MinMaxCurve(0.35f, 0.6f);
        m.gravityModifier = 0f;
        ps.Emit(Mathf.Clamp(Mathf.RoundToInt(radius * 16f), 24, 90));
        runner.StartCoroutine(ReturnRing(ps, lifetime + 0.2f));
    }

    private static IEnumerator ReturnRing(ParticleSystem ps, float delay)
    {
        yield return new WaitForSeconds(delay);
        if (ps != null) s_Rings.Push(ps);
    }

    public static void Pop(Vector3 position, Color color)
    {
        PartyAudio.Play(PartyAudio.Sound.Pop, position, 0.9f);
        Burst(position, color, 26, 5f, 0.5f, 0.35f, 1f);
        Burst(position, Color.white, 10, 3f, 0.3f, 0.2f, 0f);
    }

    public static void PickupBurst(Vector3 position, Color color)
    {
        var assets = PartyAssets.Instance;
        if (assets != null && assets.pickupHit != null) Spawn(assets.pickupHit, position, Quaternion.identity, 0.7f, 2f);
        Burst(position, color, 16, 3f, 0.6f, 0.25f, -0.5f);
    }

    public static void Teleport(Vector3 position)
    {
        PartyAudio.Play(PartyAudio.Sound.Teleport, position, 0.9f);
        var assets = PartyAssets.Instance;
        if (assets != null && assets.teleportHit != null) Spawn(assets.teleportHit, position + Vector3.up, Quaternion.identity, 1f, 2f);
        Burst(position + Vector3.up, new Color(0.75f, 0.35f, 1f), 30, 4f, 0.5f, 0.3f, -1f);
    }

    public static void Dust(Vector3 position, float size)
    {
        var assets = PartyAssets.Instance;
        if (assets != null && assets.smoke != null) Spawn(assets.smoke, position, Quaternion.identity, size * 0.4f, 3f);
        else Burst(position, new Color(0.6f, 0.5f, 0.4f), 20, size, 0.8f, 0.6f, -0.2f);
    }

    public static void Jump(Vector3 position)
    {
        var assets = PartyAssets.Instance;
        if (assets != null && assets.windHit != null) Spawn(assets.windHit, position, Quaternion.Euler(-90f, 0f, 0f), 0.6f, 1.5f);
        Burst(position, new Color(0.5f, 1f, 0.6f), 18, 4f, 0.5f, 0.25f, 0.5f);
    }

    public static void ShieldHit(Vector3 position, float strength)
    {
        PartyAudio.Play(PartyAudio.Sound.ShieldHit, position, 0.7f);
        Burst(position, new Color(0.4f, 0.65f, 1f), Mathf.RoundToInt(10 + 20 * strength), 3f, 0.4f, 0.2f, 0f);
    }

    public static void Sparks(Vector3 position, Color color, int count = 10)
    {
        Burst(position, color, count, 3f, 0.3f, 0.12f, 1.5f);
    }

    private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int s_ColorId = Shader.PropertyToID("_Color");
    private static MaterialPropertyBlock s_TintBlock;

    /// <summary>Tints renderers for a moment (hurt flash).</summary>
    public static void Tint(Renderer[] renderers, Color color, float seconds)
    {
        if (renderers == null || renderers.Length == 0) return;
        SetTint(renderers, color);
        Runner.StartCoroutine(Untint(renderers, seconds));
    }

    private static IEnumerator Untint(Renderer[] renderers, float seconds)
    {
        yield return new WaitForSeconds(seconds);
        SetTint(renderers, Color.white);
    }

    private static void SetTint(Renderer[] renderers, Color color)
    {
        if (s_TintBlock == null) s_TintBlock = new MaterialPropertyBlock();
        foreach (var renderer in renderers)
        {
            if (renderer == null) continue;
            renderer.GetPropertyBlock(s_TintBlock);
            s_TintBlock.SetColor(s_BaseColorId, color);
            s_TintBlock.SetColor(s_ColorId, color);
            renderer.SetPropertyBlock(s_TintBlock);
        }
    }

    // ------------------------------------------------------------------ status effects on players

    public static GameObject CreateBurning(Transform player)
    {
        var assets = PartyAssets.Instance;
        GameObject root;
        if (assets != null && assets.fireLoop != null)
        {
            root = Object.Instantiate(assets.fireLoop, player);
            root.transform.localPosition = Vector3.up * 0.6f;
            root.transform.localScale = Vector3.one * 0.35f;
            foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                main.loop = true;
                main.simulationSpace = ParticleSystemSimulationSpace.World;
            }
        }
        else
        {
            root = Looping(player, new Color(1f, 0.5f, 0.1f), 30f, 0.5f, 2f, -1f);
            root.transform.localPosition = Vector3.up;
        }
        return root;
    }

    public static GameObject CreateFrozen(Transform player)
    {
        var root = Looping(player, new Color(0.6f, 0.9f, 1f), 25f, 0.15f, 0.4f, 0.4f);
        root.transform.localPosition = Vector3.up;
        var shell = Shell(root.transform, new Color(0.55f, 0.85f, 1f, 0.28f), new Vector3(1.3f, 2.1f, 1.3f), PrimitiveType.Capsule);
        shell.transform.localPosition = Vector3.zero;
        return root;
    }

    public static GameObject CreateShieldBubble(Transform player)
    {
        var root = new GameObject("ShieldBubble");
        root.transform.SetParent(player, false);
        root.transform.localPosition = Vector3.up * 1.0f;
        Shell(root.transform, new Color(0.35f, 0.6f, 1f, 0.22f), Vector3.one * 2.4f, PrimitiveType.Sphere);
        root.AddComponent<Spin>().speed = 40f;
        return root;
    }

    public static GameObject CreateSpeedTrail(Transform player)
    {
        var root = new GameObject("SpeedTrail");
        root.transform.SetParent(player, false);
        root.transform.localPosition = Vector3.up * 0.9f;
        var trail = root.AddComponent<TrailRenderer>();
        trail.time = 0.35f;
        trail.minVertexDistance = 0.1f;
        trail.widthMultiplier = 0.9f;
        trail.widthCurve = AnimationCurve.Linear(0f, 1f, 1f, 0f);
        trail.material = TransparentMaterial;
        trail.colorGradient = Fade(new Color(1f, 1f, 0.3f, 0.6f));
        trail.shadowCastingMode = ShadowCastingMode.Off;
        return root;
    }

    /// <summary>A small looping glow that rides on an arrow.</summary>
    public static GameObject CreateArrowGlow(Transform arrow, Color color)
    {
        var root = Looping(arrow, color, 40f, 0.25f, 0.18f, 0f, ParticleSystemSimulationSpace.World);
        root.transform.localPosition = Vector3.zero;
        return root;
    }

    // ------------------------------------------------------------------ helpers

    private static void PushBodies(Vector3 position, float radius)
    {
        // Ragdolls are local on every peer, so each peer throws its own bodies around.
        var hits = Physics.OverlapSphere(position, radius * 1.5f, ~0, QueryTriggerInteraction.Ignore);
        foreach (var hit in hits)
        {
            var body = hit.attachedRigidbody;
            if (body == null || body.isKinematic) continue;
            body.AddExplosionForce(900f * Mathf.Max(1f, radius / 4f), position, radius * 1.5f, 1.2f, ForceMode.Impulse);
        }
    }

    private static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, float scale, float lifetime, bool forceLoop = false)
    {
        var runner = Runner;
        GameObject instance = null;
        if (s_Pools.TryGetValue(prefab, out var stack))
        {
            while (stack.Count > 0 && instance == null) instance = stack.Pop();
        }

        if (instance == null)
        {
            instance = Object.Instantiate(prefab, runner.transform);
            s_Source[instance] = prefab;
        }

        instance.transform.SetPositionAndRotation(position, rotation);
        instance.transform.localScale = prefab.transform.localScale * scale;
        instance.SetActive(true);
        foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = ps.main;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            if (forceLoop) main.loop = true;
            ps.Clear(true);
        }
        foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            if (ps.transform.parent == instance.transform || ps.transform == instance.transform) ps.Play(true);

        runner.StartCoroutine(ReturnLater(instance, lifetime));
        return instance;
    }

    private static IEnumerator ReturnLater(GameObject instance, float lifetime)
    {
        yield return new WaitForSeconds(lifetime);
        if (instance == null) yield break;

        // Let looping flames die out instead of vanishing.
        foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        yield return new WaitForSeconds(0.8f);
        if (instance == null) yield break;

        instance.SetActive(false);
        if (s_Source.TryGetValue(instance, out var prefab))
        {
            if (!s_Pools.TryGetValue(prefab, out var stack))
            {
                stack = new Stack<GameObject>();
                s_Pools[prefab] = stack;
            }
            stack.Push(instance);
        }
    }

    private static readonly Stack<ParticleSystem> s_Bursts = new Stack<ParticleSystem>();

    /// <summary>A one-off spray of soft dots from a pooled generated system.</summary>
    public static void Burst(Vector3 position, Color color, int count, float speed, float lifetime, float size, float gravity)
    {
        var runner = Runner;
        ParticleSystem ps = null;
        while (s_Bursts.Count > 0 && ps == null) ps = s_Bursts.Pop();
        if (ps == null)
        {
            var go = new GameObject("Burst");
            go.transform.SetParent(runner.transform, false);
            ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 200;
            var emission = ps.emission;
            emission.enabled = false;
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.2f;
            var sizeOverLife = ps.sizeOverLifetime;
            sizeOverLife.enabled = true;
            sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0f));
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = ParticleMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        ps.transform.position = position;
        var m = ps.main;
        m.startColor = new ParticleSystem.MinMaxGradient(color, Color.Lerp(color, Color.white, 0.4f));
        m.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.4f, speed);
        m.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.6f, lifetime);
        m.startSize = new ParticleSystem.MinMaxCurve(size * 0.5f, size);
        m.gravityModifier = gravity;
        ps.Emit(count);
        runner.StartCoroutine(ReturnBurst(ps, lifetime + 0.2f));
    }

    private static IEnumerator ReturnBurst(ParticleSystem ps, float delay)
    {
        yield return new WaitForSeconds(delay);
        if (ps != null) s_Bursts.Push(ps);
    }

    private static GameObject Looping(Transform parent, Color color, float rate, float size, float lifetime, float gravity,
        ParticleSystemSimulationSpace space = ParticleSystemSimulationSpace.World)
    {
        var go = new GameObject("Glow");
        go.transform.SetParent(parent, false);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = true;
        main.simulationSpace = space;
        main.startColor = new ParticleSystem.MinMaxGradient(color, Color.Lerp(color, Color.white, 0.5f));
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.2f, 1f);
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifetime * 0.5f, lifetime);
        main.startSize = new ParticleSystem.MinMaxCurve(size * 0.5f, size);
        main.gravityModifier = gravity;
        main.maxParticles = 300;
        var emission = ps.emission;
        emission.rateOverTime = rate;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Sphere;
        shape.radius = 0.35f;
        var sizeOverLife = ps.sizeOverLifetime;
        sizeOverLife.enabled = true;
        sizeOverLife.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 1f, 1f, 0f));
        var renderer = go.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = ParticleMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        ps.Play();
        return go;
    }

    private static GameObject Shell(Transform parent, Color color, Vector3 size, PrimitiveType shape)
    {
        var shell = GameObject.CreatePrimitive(shape);
        Object.Destroy(shell.GetComponent<Collider>());
        shell.name = "Shell";
        shell.transform.SetParent(parent, false);
        shell.transform.localScale = size;
        var renderer = shell.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = TransparentMaterial;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        var block = new MaterialPropertyBlock();
        block.SetColor("_Color", color);
        renderer.SetPropertyBlock(block);
        return shell;
    }

    private static void Flash(Vector3 position, Color color, float range, float duration, float intensity = 4f)
    {
        if (!Take(s_Lights, duration)) return;
        var go = new GameObject("Flash");
        go.transform.SetParent(Runner.transform, false);
        go.transform.position = position + Vector3.up;
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = color;
        light.range = range;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
        Runner.StartCoroutine(FadeLight(light, duration));
    }

    private static IEnumerator FadeLight(Light light, float duration)
    {
        float start = light.intensity;
        float t = 0f;
        while (t < duration && light != null)
        {
            t += Time.deltaTime;
            light.intensity = start * (1f - t / duration);
            yield return null;
        }
        if (light != null) Object.Destroy(light.gameObject);
    }

    public static Gradient Fade(Color color)
    {
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
            new[] { new GradientAlphaKey(color.a, 0f), new GradientAlphaKey(0f, 1f) });
        return gradient;
    }

    public static Material ParticleMaterial
    {
        get
        {
            if (s_ParticleMaterial == null)
            {
                s_ParticleMaterial = new Material(Shader.Find("Sprites/Default")) { name = "PartyParticle" };
                s_ParticleMaterial.mainTexture = SoftDot;
            }
            return s_ParticleMaterial;
        }
    }

    public static Material TransparentMaterial
    {
        get
        {
            if (s_TransparentMaterial == null)
                s_TransparentMaterial = new Material(Shader.Find("Sprites/Default")) { name = "PartyTransparent" };
            return s_TransparentMaterial;
        }
    }

    public static Texture2D SoftDot
    {
        get
        {
            if (s_SoftDot == null)
            {
                const int size = 64;
                s_SoftDot = new Texture2D(size, size, TextureFormat.RGBA32, false) { name = "SoftDot", wrapMode = TextureWrapMode.Clamp };
                var pixels = new Color32[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    a = a * a * (3f - 2f * a);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255));
                }
                s_SoftDot.SetPixels32(pixels);
                s_SoftDot.Apply();
            }
            return s_SoftDot;
        }
    }

    private sealed class FxRunner : MonoBehaviour { }

    public sealed class Spin : MonoBehaviour
    {
        public float speed = 90f;
        private void Update() => transform.Rotate(0f, speed * Time.deltaTime, 0f, Space.World);
    }
}

/// <summary>Screen shake for the local camera, applied around rendering so Cinemachine is left alone.</summary>
public static class PartyCameraShake
{
    private static float s_Trauma;
    private static bool s_Hooked;
    private static Vector3 s_Offset;
    private static Camera s_Shaken;

    public static void Add(float amount)
    {
        Hook();
        s_Trauma = Mathf.Clamp01(s_Trauma + amount);
    }

    public static void AddAt(Vector3 position, float amount)
    {
        var camera = Camera.main;
        if (camera == null) return;
        float distance = Vector3.Distance(camera.transform.position, position);
        float falloff = Mathf.Clamp01(1f - (distance - 15f) / 35f);
        if (falloff > 0f) Add(amount * falloff);
    }

    private static void Hook()
    {
        if (s_Hooked) return;
        s_Hooked = true;
        RenderPipelineManager.beginCameraRendering += Begin;
        RenderPipelineManager.endCameraRendering += End;
    }

    private static void Begin(ScriptableRenderContext context, Camera camera)
    {
        if (camera != Camera.main || s_Trauma <= 0f) return;
        s_Trauma = Mathf.Max(0f, s_Trauma - Time.unscaledDeltaTime * 1.6f);
        float shake = s_Trauma * s_Trauma;
        float t = Time.unscaledTime * 25f;
        s_Offset = new Vector3(Mathf.PerlinNoise(t, 0f) - 0.5f, Mathf.PerlinNoise(0f, t) - 0.5f, 0f) * (shake * 0.9f);
        s_Shaken = camera;
        camera.transform.position += camera.transform.rotation * s_Offset;
    }

    private static void End(ScriptableRenderContext context, Camera camera)
    {
        if (camera != s_Shaken || camera == null) return;
        camera.transform.position -= camera.transform.rotation * s_Offset;
        s_Shaken = null;
        s_Offset = Vector3.zero;
    }
}
