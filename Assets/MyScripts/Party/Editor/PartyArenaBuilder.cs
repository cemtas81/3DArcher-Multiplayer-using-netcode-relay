using System.Collections.Generic;
using System.Linq;
using TMPro;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Sets the party mode up: its layer, materials, font and asset list, the power-up component on the
/// player prefabs, and the props in the arena scene. Safe to run again: it rebuilds the arena root.
/// </summary>
public static class PartyArenaBuilder
{
    private const string Root = "Assets/PartyMode";
    private const string ScenePath = "Assets/ArcherScenes/ArcherTagMultiplayer.unity";
    private const string ArenaName = "PartyArena";

    private static readonly string[] PlayerPrefabs =
    {
        "Assets/MyPrefabs/Arrows/ArcherElfNew.prefab",
        "Assets/MyPrefabs/Arrows/ArcherBlackSmithNew.prefab",
        "Assets/MyPrefabs/Arrows/ArcherRider.prefab",
        "Assets/MyPrefabs/Arrows/ArcherSoldier.prefab",
    };

    [MenuItem("Party/Rebuild Party Arena")]
    public static string BuildAll()
    {
        var log = new System.Text.StringBuilder();
        var assets = PrepareProject(log);
        BuildScene(assets, log);
        return log.ToString();
    }

    // ---------------------------------------------------------------- project setup

    private static void EnsureLayer(System.Text.StringBuilder log)
    {
        var tagManager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        var layers = tagManager.FindProperty("layers");
        foreach (var (index, name) in new[] { (PartyLayers.ArrowTarget, PartyLayers.ArrowTargetName), (PartyLayers.Prop, PartyLayers.PropName) })
        {
            var slot = layers.GetArrayElementAtIndex(index);
            if (slot.stringValue == name) continue;
            slot.stringValue = name;
            tagManager.ApplyModifiedProperties();
            log.AppendLine("layer " + index + " named " + name);
        }
    }

    private static void EnsureFolder(string path)
    {
        if (AssetDatabase.IsValidFolder(path)) return;
        string parent = System.IO.Path.GetDirectoryName(path).Replace('\\', '/');
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, System.IO.Path.GetFileName(path));
    }

    private static Material EnsureMaterial(string name, Color color, bool emissive, float smoothness = 0.3f, float metallic = 0f)
    {
        string path = $"{Root}/Materials/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.SetColor("_BaseColor", color);
        material.SetFloat("_Smoothness", smoothness);
        material.SetFloat("_Metallic", metallic);
        if (emissive)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.white);
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }
        EditorUtility.SetDirty(material);
        return material;
    }

    private static PartyAssets EnsureAssets(System.Text.StringBuilder log)
    {
        EnsureFolder(Root + "/Materials");
        EnsureFolder(Root + "/Fonts");
        EnsureFolder(Root + "/Resources");

        var lit = EnsureMaterial("PartyLit", Color.white, false);
        var glow = EnsureMaterial("PartyGlow", Color.white, true, 0.6f);
        EnsureMaterial("PartyIron", new Color(0.22f, 0.22f, 0.25f), false, 0.55f, 0.7f);

        string assetPath = Root + "/Resources/PartyAssets.asset";
        var assets = AssetDatabase.LoadAssetAtPath<PartyAssets>(assetPath);
        if (assets == null)
        {
            assets = ScriptableObject.CreateInstance<PartyAssets>();
            AssetDatabase.CreateAsset(assets, assetPath);
        }

        GameObject Load(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) log.AppendLine("MISSING " + path);
            return prefab;
        }

        assets.explosion = Load("Assets/MasterStylizedProjectiles/Prefabs/FireExplosion/FireExplosionHit.prefab");
        assets.fireLoop = Load("Assets/PolygonFantasyKingdom/Prefabs/FX_Prefabs/FX_Fire_01.prefab");
        assets.iceHit = Load("Assets/MasterStylizedProjectiles/Prefabs/SmallIceBullet/SmallIceBulletHit.prefab");
        assets.lightningHit = Load("Assets/MasterStylizedProjectiles/Prefabs/LightningExplosion/LightningExplosionHit.prefab");
        assets.smoke = null; // its particles live too long; generated dust is used instead
        assets.pickupHit = Load("Assets/MasterStylizedProjectiles/Prefabs/Star/StarHit.prefab");
        assets.teleportHit = Load("Assets/MasterStylizedProjectiles/Prefabs/PurpleStar/PurpleStarHit.prefab");
        assets.windHit = Load("Assets/MasterStylizedProjectiles/Prefabs/WindShoot/WindHit.prefab");
        assets.arrowHit = Load("Assets/MasterStylizedProjectiles/Prefabs/Arrow/ArrowHit.prefab");
        assets.litMaterial = lit;
        assets.glowMaterial = glow;
        assets.barrelModel = Load("Assets/PolygonFantasyKingdom/Prefabs/Props/SM_Prop_Barrel_01.prefab");
        assets.rockModel = Load("Assets/PolygonFantasyKingdom/Prefabs/Environments/SM_Env_Rock_Chunk_01.prefab");
        assets.crateModel = Load("Assets/PolygonFantasyKingdom/Prefabs/Items/SM_Item_Crate_01.prefab");
        assets.beamModel = Load("Assets/PolygonFantasyKingdom/Prefabs/Castle/SM_Bld_Wood_Beam_01.prefab");
        assets.characters = PlayerPrefabs.Select(Load).ToArray();
        assets.font = EnsureFont(log);
        EditorUtility.SetDirty(assets);
        AssetDatabase.SaveAssets();
        return assets;
    }

    // A rounded party font that can also write Turkish: built from the font file, filled as needed.
    private static TMP_FontAsset EnsureFont(System.Text.StringBuilder log)
    {
        string path = Root + "/Fonts/PartyFont SDF.asset";
        // Carter One: round and bold, and it has every Turkish letter.
        var source = AssetDatabase.LoadAssetAtPath<Font>("Assets/NetcodePlus/Demo/Fonts/CarterOne-Regular.ttf");
        var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
        if (existing != null && existing.sourceFontFile == source) return existing;
        if (existing != null) AssetDatabase.DeleteAsset(path);

        if (source == null)
        {
            log.AppendLine("font file missing; using the default font");
            return null;
        }
        var fontAsset = TMP_FontAsset.CreateFontAsset(source, 64, 6, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024,
            AtlasPopulationMode.Dynamic, true);
        fontAsset.name = "PartyFont SDF";
        AssetDatabase.CreateAsset(fontAsset, path);
        fontAsset.material.name = fontAsset.name + " Material";
        AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);
        foreach (var texture in fontAsset.atlasTextures)
        {
            texture.name = fontAsset.name + " Atlas";
            AssetDatabase.AddObjectToAsset(texture, fontAsset);
        }
        const string characters = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~ÇĞİÖŞÜçğıöşü►•";
        fontAsset.TryAddCharacters(characters, out string missing);
        if (!string.IsNullOrEmpty(missing)) log.AppendLine("font lacks: " + missing);
        if (TMP_Settings.defaultFontAsset != null)
            fontAsset.fallbackFontAssetTable = new List<TMP_FontAsset> { TMP_Settings.defaultFontAsset };
        EditorUtility.SetDirty(fontAsset);
        AssetDatabase.SaveAssets();
        log.AppendLine("font created");
        return fontAsset;
    }

    private static void EnsurePlayerPrefabs(System.Text.StringBuilder log)
    {
        foreach (var path in PlayerPrefabs)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                bool changed = false;
                if (root.GetComponent<PlayerPowerUps>() == null)
                {
                    root.AddComponent<PlayerPowerUps>();
                    changed = true;
                }
                if (root.GetComponent<PartyPlayer>() == null)
                {
                    root.AddComponent<PartyPlayer>(); // tells people and bots apart
                    changed = true;
                }

                int arrowTarget = 1 << PartyLayers.ArrowTarget;
                var mover = root.GetComponent<IsometricCharacterController>();
                if (mover != null)
                {
                    var so = new SerializedObject(mover);
                    var ignored = so.FindProperty("ignoredLayers");
                    if ((ignored.intValue & arrowTarget) == 0)
                    {
                        ignored.intValue |= arrowTarget;
                        so.ApplyModifiedPropertiesWithoutUndo();
                        changed = true;
                    }
                }
                var launcher = root.GetComponent<ArrowLauncher>();
                if (launcher != null)
                {
                    var so = new SerializedObject(launcher);
                    var mask = so.FindProperty("layerMask");
                    if ((mask.intValue & arrowTarget) != 0)
                    {
                        mask.intValue &= ~arrowTarget;
                        so.ApplyModifiedPropertiesWithoutUndo();
                        changed = true;
                    }
                }

                if (changed)
                {
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                    log.AppendLine("updated " + System.IO.Path.GetFileName(path));
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }

    // ---------------------------------------------------------------- the arena

    /// <summary>The top of whatever is at (x, z), arena props aside.</summary>
    public static Vector3 Ground(float x, float z, float above = 0f)
    {
        int mask = ~((1 << 14) | (1 << 15) | (1 << PartyLayers.ArrowTarget) | (1 << 2));
        var hits = Physics.RaycastAll(new Vector3(x, 80f, z), Vector3.down, 200f, mask, QueryTriggerInteraction.Ignore);
        float best = float.MinValue;
        foreach (var hit in hits)
        {
            if (hit.transform.GetComponentInParent<NetworkObject>() != null) continue;
            if (IsUnderArena(hit.transform)) continue;
            best = Mathf.Max(best, hit.point.y);
        }
        if (best == float.MinValue) best = 0f;
        return new Vector3(x, best + above, z);
    }

    private static bool IsUnderArena(Transform transform)
    {
        for (var t = transform; t != null; t = t.parent) if (t.name == ArenaName) return true;
        return false;
    }

    private static GameObject Child(Transform parent, string name, Vector3 position, Quaternion rotation)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.SetPositionAndRotation(position, rotation);
        return go;
    }

    private static NetworkObject Networked(GameObject go, bool synchronizeTransform = true)
    {
        var networkObject = go.AddComponent<NetworkObject>();
        networkObject.SynchronizeTransform = synchronizeTransform;
        return networkObject;
    }

    private static GameObject Model(GameObject prefab, Transform parent, Vector3 localPosition, Quaternion localRotation, Vector3 scale, bool keepColliders)
    {
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        instance.transform.localPosition = localPosition;
        instance.transform.localRotation = localRotation;
        instance.transform.localScale = scale;
        if (!keepColliders)
            foreach (var collider in instance.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
        return instance;
    }

    /// <summary>Layer names, materials, the asset list and the player prefabs: what every map needs first.</summary>
    public static PartyAssets PrepareProject(System.Text.StringBuilder log)
    {
        EnsureLayer(log);
        var assets = EnsureAssets(log);
        EnsurePlayerPrefabs(log);
        return assets;
    }

    // The forest island, the first map.
    private static readonly ArenaLayout ForestLayout = new ArenaLayout
    {
        Spawns = new[]
        {
            new Vector2(-33f, 38f), new Vector2(-38f, -27.8f), new Vector2(43f, -43f), new Vector2(26.3f, 37.4f),
            new Vector2(30f, 10f), new Vector2(36f, -12f), new Vector2(16f, -32f), new Vector2(-35f, -32f),
            new Vector2(6f, 22f), new Vector2(-12f, 12f), new Vector2(-26f, -4f), new Vector2(46f, 30f),
        },
        Pads = new[]
        {
            new Vector2(4f, -6f), new Vector2(28f, 8f), new Vector2(14f, -28f), new Vector2(-12f, -30f),
            new Vector2(13f, 32f), new Vector2(-11f, 20f), new Vector2(-30f, -10f), new Vector2(40f, 35f), new Vector2(-28f, 30f),
        },
        Balloons = new[] { new Vector2(16f, 0f), new Vector2(31f, 20f), new Vector2(-25f, -25f), new Vector2(20f, -38f), new Vector2(-20f, 25f) },
        Barrels = new[]
        {
            new Vector2(11f, -8f), new Vector2(12.1f, -7.1f), new Vector2(12.6f, -8.5f),
            new Vector2(33f, 0f), new Vector2(34.1f, 0.8f),
            new Vector2(0f, -36f), new Vector2(1.1f, -35.2f),
            new Vector2(-20f, -11f), new Vector2(-19f, -10.2f),
            new Vector2(36f, 38f), new Vector2(37.1f, 38.8f),
            new Vector2(8f, 12f), new Vector2(9.1f, 12.8f),
        },
        Ropes = new[]
        {
            new RopeSpot("Boulder_East", new Vector2(17f, 18f), Vector3.right, HazardShape.Boulder),
            new RopeSpot("Log_SouthWest", new Vector2(-17f, -15f), Vector3.back, HazardShape.Log),
            new RopeSpot("Boulder_South", new Vector2(22f, -20f), Vector3.left, HazardShape.Boulder),
            new RopeSpot("SpikeWeight_Center", new Vector2(4f, -6f), Vector3.forward, HazardShape.Weight),
        },
        // The log hangs across the deck and swings along it.
        Swings = new[] { new SwingSpot("Swing_NorthEastBridge", new Vector2(40f, 24.6f), 0f), new SwingSpot("Swing_SouthWestBridge", new Vector2(-25.2f, -37.7f), 90f) },
        Jumps = new[] { new JumpSpot(new Vector2(22.5f, 8f), 270f), new JumpSpot(new Vector2(-36f, -23f), 0f), new JumpSpot(new Vector2(5f, 17f), 270f), new JumpSpot(new Vector2(-12f, 29f), 270f) },
        Braziers = new[] { new Vector2(-1f, -8f), new Vector2(36f, 5f), new Vector2(-5f, -40f) },
    };

    private static void BuildScene(PartyAssets assets, System.Text.StringBuilder log)
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        BuildArena(assets, ForestLayout, log);
    }

    /// <summary>
    /// Builds the party props of a layout into the open scene, under a fresh arena root, and saves the scene.
    /// The ground must already be there: everything is put on whatever is below its spot.
    /// </summary>
    public static void BuildArena(PartyAssets assets, ArenaLayout layout, System.Text.StringBuilder log)
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        foreach (var old in scene.GetRootGameObjects().Where(g => g.name == ArenaName).ToList()) Object.DestroyImmediate(old);
        Physics.SyncTransforms();

        var arena = new GameObject(ArenaName).transform;

        // Match controller and the places players come back.
        var matchObject = Child(arena, "PartyMatch", Vector3.zero, Quaternion.identity);
        Networked(matchObject, false);
        var match = matchObject.AddComponent<PartyMatch>();

        var spawnRoot = Child(arena, "RespawnPoints", Vector3.zero, Quaternion.identity).transform;
        var respawns = new List<Transform>();
        Vector2[] spawnSpots = layout.Spawns;
        for (int i = 0; i < spawnSpots.Length; i++)
            respawns.Add(Child(spawnRoot, "Respawn" + i, Ground(spawnSpots[i].x, spawnSpots[i].y, 0.3f), Quaternion.identity).transform);
        var matchSo = new SerializedObject(match);
        var pointsProperty = matchSo.FindProperty("respawnPoints");
        pointsProperty.arraySize = respawns.Count;
        for (int i = 0; i < respawns.Count; i++) pointsProperty.GetArrayElementAtIndex(i).objectReferenceValue = respawns[i];
        matchSo.ApplyModifiedPropertiesWithoutUndo();

        // Power-up spots: each holds a balloon tied to a stake (PowerUpPad).
        var padRoot = Child(arena, "PowerUpPads", Vector3.zero, Quaternion.identity).transform;
        Vector2[] padSpots = layout.Pads;
        for (int i = 0; i < padSpots.Length; i++)
        {
            var pad = Child(padRoot, "Pad" + i, Ground(padSpots[i].x, padSpots[i].y), Quaternion.identity);
            Networked(pad);
            pad.AddComponent<PowerUpPad>();
        }

        // Balloons drifting over open ground.
        var balloonRoot = Child(arena, "Balloons", Vector3.zero, Quaternion.identity).transform;
        Vector2[] balloonSpots = layout.Balloons;
        for (int i = 0; i < balloonSpots.Length; i++)
        {
            var balloon = Child(balloonRoot, "Balloon" + i, Ground(balloonSpots[i].x, balloonSpots[i].y), Quaternion.identity);
            Networked(balloon, false);
            balloon.AddComponent<PowerUpBalloon>();
        }

        // Explosive barrels in small groups.
        var barrelRoot = Child(arena, "Barrels", Vector3.zero, Quaternion.identity).transform;
        Vector2[] barrelSpots = layout.Barrels;
        for (int i = 0; i < barrelSpots.Length; i++)
        {
            var barrel = Child(barrelRoot, "Barrel" + i, Ground(barrelSpots[i].x, barrelSpots[i].y), Quaternion.Euler(0f, i * 47f, 0f));
            Networked(barrel);
            Model(assets.barrelModel, barrel.transform, Vector3.zero, Quaternion.identity, Vector3.one * 1.25f, true);
            barrel.AddComponent<ExplosiveBarrel>();
        }

        // Hanging things to cut down.
        var hazardRoot = Child(arena, "RopeHazards", Vector3.zero, Quaternion.identity).transform;
        foreach (var rope in layout.Ropes) BuildRopeHazard(assets, hazardRoot, rope.Name, rope.At, rope.Roll, rope.Shape);

        // Swinging logs across the two bridges.
        var swingRoot = Child(arena, "SwingHazards", Vector3.zero, Quaternion.identity).transform;
        foreach (var swing in layout.Swings) BuildSwing(swingRoot, swing.Name, swing.At, swing.Yaw);

        // Jump pads up the cliffs.
        var jumpRoot = Child(arena, "JumpPads", Vector3.zero, Quaternion.identity).transform;
        var jumps = layout.Jumps;
        for (int i = 0; i < jumps.Length; i++)
        {
            var pad = Child(jumpRoot, "JumpPad" + i, Ground(jumps[i].At.x, jumps[i].At.y), Quaternion.Euler(0f, jumps[i].Yaw, 0f));
            pad.AddComponent<JumpPad>();
        }

        // Braziers that light arrows.
        var fireRoot = Child(arena, "Braziers", Vector3.zero, Quaternion.identity).transform;
        Vector2[] braziers = layout.Braziers;
        for (int i = 0; i < braziers.Length; i++)
        {
            var brazier = Child(fireRoot, "Brazier" + i, Ground(braziers[i].x, braziers[i].y), Quaternion.identity);
            brazier.AddComponent<FireBrazier>();
        }

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        // In-scene network objects get their ids from the saved scene; make sure each has one.
        foreach (var networkObject in arena.GetComponentsInChildren<NetworkObject>(true))
        {
            var method = typeof(NetworkObject).GetMethod("OnValidate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method?.Invoke(networkObject, null);
            EditorUtility.SetDirty(networkObject);
        }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);

        foreach (Transform group in arena)
        foreach (Transform item in group)
        {
            var below = Physics.Raycast(item.position + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 30f, ~((1 << 14) | (1 << PartyLayers.ArrowTarget)), QueryTriggerInteraction.Ignore)
                ? hit.collider.name + " y=" + hit.point.y.ToString("F1") : "nothing";
            if (item.GetComponent<SwingHazard>() == null && item.GetComponent<RopeHazard>() == null && !item.name.EndsWith("_Frame"))
                log.AppendLine($"  {item.name} at {item.position.ToString("F1")} on {below}");
        }
        var ids = arena.GetComponentsInChildren<NetworkObject>(true).Select(n => n.PrefabIdHash).ToList();
        log.AppendLine($"arena built: {ids.Count} network objects, ids unique={ids.Distinct().Count() == ids.Count}, zero ids={ids.Count(i => i == 0)}");
    }

    public enum HazardShape { Boulder, Log, Weight }

    public readonly struct RopeSpot
    {
        public readonly string Name;
        public readonly Vector2 At;
        public readonly Vector3 Roll;
        public readonly HazardShape Shape;
        public RopeSpot(string name, Vector2 at, Vector3 roll, HazardShape shape) { Name = name; At = at; Roll = roll; Shape = shape; }
    }

    public readonly struct SwingSpot
    {
        public readonly string Name;
        public readonly Vector2 At;
        public readonly float Yaw;
        public SwingSpot(string name, Vector2 at, float yaw) { Name = name; At = at; Yaw = yaw; }
    }

    public readonly struct JumpSpot
    {
        public readonly Vector2 At;
        public readonly float Yaw;
        public JumpSpot(Vector2 at, float yaw) { At = at; Yaw = yaw; }
    }

    /// <summary>Where a map's party props go, on the ground plan (x, z).</summary>
    public sealed class ArenaLayout
    {
        public Vector2[] Spawns = new Vector2[0];
        public Vector2[] Pads = new Vector2[0];
        public Vector2[] Balloons = new Vector2[0];
        public Vector2[] Barrels = new Vector2[0];
        public RopeSpot[] Ropes = new RopeSpot[0];
        public SwingSpot[] Swings = new SwingSpot[0];
        public JumpSpot[] Jumps = new JumpSpot[0];
        public Vector2[] Braziers = new Vector2[0];
    }

    private static void BuildRopeHazard(PartyAssets assets, Transform parent, string name, Vector2 at, Vector3 rollDirection, HazardShape shape)
    {
        Vector3 ground = Ground(at.x, at.y);
        Vector3 along = rollDirection.normalized;
        Vector3 across = Vector3.Cross(Vector3.up, along).normalized;

        float bottomClearance = shape == HazardShape.Weight ? 3.4f : 2.8f;
        float height = shape == HazardShape.Boulder ? 2.1f : shape == HazardShape.Log ? 0.9f : 1.1f;
        float ropeLength = 1.6f;
        Vector3 weightCenter = ground + Vector3.up * (bottomClearance + height * 0.5f);
        float anchorHeight = bottomClearance + height + ropeLength;
        float halfWidth = shape == HazardShape.Log ? 2.6f : 1.9f;

        // The frame: two posts and a beam, with the anchor under the beam's middle.
        var frame = Child(parent, name + "_Frame", ground, Quaternion.LookRotation(along));
        foreach (float side in new[] { -1f, 1f })
        {
            Vector3 foot = Ground(ground.x + across.x * side * halfWidth, ground.z + across.z * side * halfWidth);
            float postHeight = ground.y + anchorHeight + 0.4f - foot.y;
            var post = Model(assets.beamModel, frame.transform, Vector3.zero, Quaternion.Euler(0f, 0f, 90f), new Vector3(postHeight / 10f, 0.7f, 0.7f), false);
            post.name = "Post";
            post.transform.position = foot + Vector3.up * postHeight * 0.5f;
            var collider = post.AddComponent<BoxCollider>();
            collider.size = new Vector3(10f, 0.68f, 0.68f);
        }
        var beam = Model(assets.beamModel, frame.transform, Vector3.zero, Quaternion.identity, new Vector3((halfWidth * 2f + 0.8f) / 10f, 0.8f, 0.8f), false);
        beam.name = "Beam";
        beam.transform.position = ground + Vector3.up * (anchorHeight + 0.3f);
        var anchor = Child(frame.transform, "Anchor", ground + Vector3.up * anchorHeight, Quaternion.identity);

        // The weight: a network object the server drops and rolls.
        var weight = Child(parent, name, weightCenter, Quaternion.LookRotation(along));
        weight.layer = PartyLayers.Prop;
        Networked(weight);
        var body = weight.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        var networkTransform = weight.AddComponent<NetworkTransform>();
        networkTransform.SyncScaleX = networkTransform.SyncScaleY = networkTransform.SyncScaleZ = false;
        networkTransform.Interpolate = true;

        var physicsMaterial = new PhysicsMaterial(name + "_Friction") { dynamicFriction = 0.9f, staticFriction = 0.9f, bounciness = 0.15f };
        string materialPath = $"{Root}/Materials/{name}_Friction.physicMaterial";
        AssetDatabase.DeleteAsset(materialPath);
        AssetDatabase.CreateAsset(physicsMaterial, materialPath);

        switch (shape)
        {
            case HazardShape.Boulder:
            {
                body.mass = 600f;
                Model(assets.rockModel, weight.transform, Vector3.zero, Quaternion.identity, Vector3.one * 1.25f, false);
                var sphere = weight.AddComponent<SphereCollider>();
                sphere.radius = 1.05f;
                sphere.sharedMaterial = physicsMaterial;
                break;
            }
            case HazardShape.Log:
            {
                body.mass = 450f;
                // The beam model runs along x, which is across the roll direction here.
                Model(assets.beamModel, weight.transform, Vector3.zero, Quaternion.identity, new Vector3(0.4f, 1.35f, 1.35f), false);
                var capsule = weight.AddComponent<CapsuleCollider>();
                capsule.direction = 0;
                capsule.radius = 0.48f;
                capsule.height = 4f;
                capsule.sharedMaterial = physicsMaterial;
                break;
            }
            case HazardShape.Weight:
            {
                body.mass = 900f;
                var iron = AssetDatabase.LoadAssetAtPath<Material>($"{Root}/Materials/PartyIron.mat");
                var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Object.DestroyImmediate(block.GetComponent<Collider>());
                block.transform.SetParent(weight.transform, false);
                block.transform.localScale = new Vector3(1.8f, 1.1f, 1.8f);
                block.GetComponent<MeshRenderer>().sharedMaterial = iron;
                for (int x = -1; x <= 1; x++)
                for (int z = -1; z <= 1; z++)
                {
                    var spike = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Object.DestroyImmediate(spike.GetComponent<Collider>());
                    spike.transform.SetParent(weight.transform, false);
                    spike.transform.localPosition = new Vector3(x * 0.6f, -0.75f, z * 0.6f);
                    spike.transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
                    spike.transform.localScale = Vector3.one * 0.32f;
                    spike.GetComponent<MeshRenderer>().sharedMaterial = iron;
                }
                var box = weight.AddComponent<BoxCollider>();
                box.size = new Vector3(1.8f, 1.5f, 1.8f);
                box.center = new Vector3(0f, -0.2f, 0f);
                box.sharedMaterial = physicsMaterial;
                break;
            }
        }

        PartyLayers.SetLayerRecursively(weight, PartyLayers.Prop);
        var hazard = weight.AddComponent<RopeHazard>();
        var so = new SerializedObject(hazard);
        so.FindProperty("anchor").objectReferenceValue = anchor.transform;
        so.FindProperty("hookLocal").vector3Value = new Vector3(0f, height * 0.5f, 0f);
        so.FindProperty("roll").boolValue = shape != HazardShape.Weight;
        so.FindProperty("rollDirection").vector3Value = along;
        so.FindProperty("rollSpeed").floatValue = shape == HazardShape.Log ? 7f : 8.5f;
        so.FindProperty("swingDegrees").floatValue = shape == HazardShape.Weight ? 3f : 6f;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void BuildSwing(Transform parent, string name, Vector2 at, float yaw)
    {
        Vector3 ground = Ground(at.x, at.y);
        const float length = 5.5f;
        var swing = Child(parent, name, ground + Vector3.up * (length + 0.95f), Quaternion.Euler(0f, yaw, 0f));
        Networked(swing, false);
        var hazard = swing.AddComponent<SwingHazard>();
        var so = new SerializedObject(hazard);
        so.FindProperty("length").floatValue = length;
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
