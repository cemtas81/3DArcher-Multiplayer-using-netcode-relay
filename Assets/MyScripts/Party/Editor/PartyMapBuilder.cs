using System.Collections.Generic;
using System.Linq;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PartyArenaBuilder;

/// <summary>
/// Builds the extra party maps from the first one: each is a copy of its scene (network setup, camera, light and
/// look) that keeps only the sea and the round base island, gets new ground built from the Fantasy Kingdom pieces,
/// its own party props and spawn points, and a walking mesh baked for the bots. Safe to run again: each map is
/// copied afresh.
/// </summary>
public static class PartyMapBuilder
{
    private const string SourceScene = "Assets/ArcherScenes/ArcherTagMultiplayer.unity";
    private const string Kit = "Assets/PolygonFantasyKingdom/Prefabs/";
    private const string Forest = "Assets/RPG Tiny Fantasy Forest PBR/Prefab/"; // the base island's own pack
    // Raised ground stands this high: a straight arrow flies level at about 1.4 m, so from below only an arc reaches
    // the top, and from the top only an arc (or a long straight shot that has started to drop) reaches below.
    private const float Tier = 2.5f;
    private const string GroundName = "MapGround";

    [MenuItem("Party/Build Extra Maps")]
    public static string BuildAll()
    {
        var log = new System.Text.StringBuilder();
        var assets = PrepareProject(log);
        BuildMap("Party_Castle", BuildCastle, CastleLayout, assets, log);
        BuildMap("Party_Camp", BuildCamp, CampLayout, assets, log);
        AddToBuild(log);
        EditorSceneManager.OpenScene(SourceScene, OpenSceneMode.Single);
        return log.ToString();
    }

    // ---------------------------------------------------------------- one map

    private static void BuildMap(string name, System.Action<Transform> buildGround, ArenaLayout layout, PartyAssets assets, System.Text.StringBuilder log)
    {
        string path = $"Assets/ArcherScenes/{name}.unity";
        log.AppendLine("== " + name);
        AssetDatabase.DeleteAsset(path);
        if (!AssetDatabase.CopyAsset(SourceScene, path))
        {
            log.AppendLine("could not copy the scene");
            return;
        }
        var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

        // Only the sea and the base island stay; distant rocks stay too, as a horizon.
        var asset = scene.GetRootGameObjects().First(g => g.name == "Asset").transform;
        foreach (Transform child in asset.Cast<Transform>().ToList())
        {
            if (child.name == "LandMass")
            {
                foreach (Transform land in child.Cast<Transform>().ToList())
                    if (land.name != "Ocean" && land.name != "LM100RND") Object.DestroyImmediate(land.gameObject);
                continue;
            }
            if (child.name == "RockMountain")
            {
                foreach (Transform rock in child.Cast<Transform>().ToList())
                    if (NearIsland(rock)) Object.DestroyImmediate(rock.gameObject);
                continue;
            }
            Object.DestroyImmediate(child.gameObject);
        }
        foreach (var old in scene.GetRootGameObjects().Where(g => g.name == "PartyArena")) Object.DestroyImmediate(old);
        Physics.SyncTransforms();

        var ground = new GameObject(GroundName).transform;
        ground.SetParent(asset, false);
        buildGround(ground);
        foreach (var t in ground.GetComponentsInChildren<Transform>(true))
            GameObjectUtility.SetStaticEditorFlags(t.gameObject, StaticEditorFlags.BatchingStatic);
        Physics.SyncTransforms();

        // The first spawn points (where the first players start) are the layout's first four.
        for (int i = 0; i < 4 && i < layout.Spawns.Length; i++)
        {
            var point = scene.GetRootGameObjects().FirstOrDefault(g => g.name == "pos" + (i + 1));
            if (point == null) continue;
            point.transform.position = Ground(layout.Spawns[i].x, layout.Spawns[i].y, 0.3f);
            var toMiddle = -point.transform.position;
            toMiddle.y = 0f;
            if (toMiddle.sqrMagnitude > 0.01f) point.transform.rotation = Quaternion.LookRotation(toMiddle);
        }

        BuildArena(assets, layout, log);
        Bake(scene, name, log);

        // Every network object of the copy gets an id of this scene.
        var validate = typeof(NetworkObject).GetMethod("OnValidate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        foreach (var root in scene.GetRootGameObjects())
            foreach (var networkObject in root.GetComponentsInChildren<NetworkObject>(true))
            {
                validate?.Invoke(networkObject, null);
                EditorUtility.SetDirty(networkObject);
            }
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Check(layout, log);
    }

    private static bool NearIsland(Transform rock)
    {
        var renderers = rock.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) return true;
        var bounds = renderers[0].bounds;
        foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
        var island = new Bounds(Vector3.zero, new Vector3(110f, 200f, 110f));
        return bounds.Intersects(island);
    }

    private static void Bake(UnityEngine.SceneManagement.Scene scene, string name, System.Text.StringBuilder log)
    {
        var surface = scene.GetRootGameObjects().Select(g => g.GetComponent<NavMeshSurface>()).FirstOrDefault(s => s != null);
        if (surface == null)
        {
            log.AppendLine("no NavMeshSurface");
            return;
        }
        surface.navMeshData = null;
        surface.BuildNavMesh();
        string folder = "Assets/ArcherScenes/" + name;
        if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets/ArcherScenes", name);
        string dataPath = folder + "/NavMesh-Nav.asset";
        AssetDatabase.DeleteAsset(dataPath);
        AssetDatabase.CreateAsset(surface.navMeshData, dataPath);
        EditorUtility.SetDirty(surface);
        log.AppendLine("walking mesh baked: " + dataPath);
    }

    // Every spawn point and pad on the walking mesh, and reachable from the first spawn point.
    private static void Check(ArenaLayout layout, System.Text.StringBuilder log)
    {
        var path = new UnityEngine.AI.NavMeshPath();
        Vector3 from = Ground(layout.Spawns[0].x, layout.Spawns[0].y);
        UnityEngine.AI.NavMesh.SamplePosition(from, out var start, 3f, UnityEngine.AI.NavMesh.AllAreas);
        void Test(string what, Vector2[] spots)
        {
            for (int i = 0; i < spots.Length; i++)
            {
                Vector3 at = Ground(spots[i].x, spots[i].y);
                bool on = UnityEngine.AI.NavMesh.SamplePosition(at, out var hit, 1.5f, UnityEngine.AI.NavMesh.AllAreas);
                bool reach = on && UnityEngine.AI.NavMesh.CalculatePath(start.position, hit.position, UnityEngine.AI.NavMesh.AllAreas, path) && path.status == UnityEngine.AI.NavMeshPathStatus.PathComplete;
                if (!on || !reach || at.y < -1f) log.AppendLine($"  BAD {what}{i} {spots[i]} y={at.y:F1} onMesh={on} reachable={reach}");
            }
        }
        Test("spawn", layout.Spawns);
        Test("pad", layout.Pads);
        Test("balloon", layout.Balloons);
        Test("barrel", layout.Barrels);
        Test("brazier", layout.Braziers);
        var spots = HillSpots.Find(from, 6, 4f, -2.5f);
        log.AppendLine("  hill spots: " + string.Join(" ", spots.Select(s => s.ToString("F0"))));
    }

    private static void AddToBuild(System.Text.StringBuilder log)
    {
        var scenes = EditorBuildSettings.scenes.ToList();
        foreach (var name in new[] { "Party_Castle", "Party_Camp" })
        {
            string path = $"Assets/ArcherScenes/{name}.unity";
            if (scenes.Any(s => s.path == path)) continue;
            scenes.Add(new EditorBuildSettingsScene(path, true));
            log.AppendLine("added to the build: " + path);
        }
        EditorBuildSettings.scenes = scenes.ToArray();
    }

    // ---------------------------------------------------------------- placing pieces

    private static GameObject Put(string prefab, Transform parent, Vector3 position, float yaw, Vector3? scale = null) =>
        PutAsset(Kit + prefab + ".prefab", parent, position, yaw, scale);

    private static GameObject PutAsset(string path, Transform parent, Vector3 position, float yaw, Vector3? scale = null)
    {
        var source = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (source == null)
        {
            Debug.LogWarning("PartyMapBuilder: missing " + path);
            return new GameObject("Missing " + path);
        }
        var piece = (GameObject)PrefabUtility.InstantiatePrefab(source, parent);
        piece.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        if (scale.HasValue) piece.transform.localScale = scale.Value;
        Physics.SyncTransforms(); // the next piece is set on this one
        return piece;
    }

    // On the ground at (x, z).
    private static GameObject Stand(string prefab, Transform parent, float x, float z, float yaw, float lift = 0f, Vector3? scale = null) =>
        Put(prefab, parent, Ground(x, z, lift), yaw, scale);

    // Pieces end to end from a to b. Wall pieces run from their pivot towards their -x; low walls and the
    // palisade run towards their +x.
    private static void Run(Transform parent, Vector3 a, Vector3 b, float length, bool towardsMinusX, System.Func<int, string> pick, float lift = 0f)
    {
        Vector3 along = b - a;
        along.y = 0f;
        int count = Mathf.Max(1, Mathf.RoundToInt(along.magnitude / length));
        Vector3 direction = along.normalized;
        var rotation = Quaternion.LookRotation(Vector3.Cross(direction, Vector3.up), Vector3.up); // its +x along the run
        for (int i = 0; i < count; i++)
        {
            string prefab = pick(i);
            if (prefab == null) continue;
            Vector3 flat = a + direction * length * (towardsMinusX ? i + 1 : i);
            Vector3 middle = a + direction * length * (i + 0.5f);
            float y = Ground(middle.x, middle.z).y + lift;
            var piece = Put(prefab, parent, new Vector3(flat.x, y, flat.z), 0f);
            piece.transform.rotation = rotation;
        }
    }

    // A 5 m stone or wood floor tile, by its middle: the kit's tiles hang off their corner.
    private static Transform Tile(string prefab, Transform parent, Vector3 middleTop, Quaternion rotation)
    {
        var holder = new GameObject(prefab.Substring(prefab.LastIndexOf('/') + 1)).transform;
        holder.SetParent(parent, false);
        holder.SetPositionAndRotation(middleTop, rotation);
        var piece = Put(prefab, holder, Vector3.zero, 0f);
        piece.transform.localPosition = new Vector3(2.5f, 0f, 2.5f);
        piece.transform.localRotation = Quaternion.identity;
        return holder;
    }

    // A slope of one tile from a top edge down to the ground, `rise` metres high, going down towards `yaw`.
    private static void Ramp(Transform parent, Vector3 topEdgeMiddle, float yaw, float rise)
    {
        float tilt = Mathf.Asin(Mathf.Clamp(rise / 5f, 0f, 0.7f)) * Mathf.Rad2Deg;
        var rotation = Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(tilt, 0f, 0f);
        Vector3 down = rotation * Vector3.forward;
        Tile("Castle/SM_Bld_Castle_Floor_Stone_01", parent, topEdgeMiddle + down * 2.5f, rotation);
    }

    // A block of the kit's 5.4 x 5 x 5.6 stone, sized and set on the ground.
    private static GameObject Block(Transform parent, float x, float z, Vector3 size, float yaw = 0f) =>
        Stand("Castle/SM_Bld_Castle_Wall_Block_01", parent, x, z, yaw, 0f, new Vector3(size.x / 5.4f, size.y / 5f, size.z / 5.6f));

    // A square of raised grass, one tier high, with a grass ramp down towards each of the given directions: the
    // island's own land piece (flat on top, a dirt face down the sides) and the same pack's ramp.
    private static void Mound(Transform parent, float x, float z, float size, params float[] rampYaws)
    {
        float baseY = Ground(x, z).y;
        var mound = new GameObject("Mound").transform;
        mound.SetParent(parent, false);
        mound.position = new Vector3(x, baseY, z);
        // A little above the ramp's top, so the ramp's flat end hides under it.
        PutAsset(Forest + "LandMass/LM20.prefab", mound, new Vector3(x, baseY + Tier + 0.05f, z), 0f, new Vector3(size / 20f, 1f, size / 20f));
        foreach (float yaw in rampYaws)
        {
            Vector3 outward = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Vector3 edge = new Vector3(x, baseY, z) + outward * (size * 0.5f);
            // The ramp climbs towards its +z and is at the top by z = 0: turned to climb back up to the edge, and
            // stretched to a gentler slope (about 28 degrees).
            PutAsset(Forest + "BuildingUtilityDeco/Ramp01.prefab", mound, edge, yaw + 180f, new Vector3(0.8f, 1f, 1.5f));
        }
    }

    // ---------------------------------------------------------------- Castle Courtyard

    private static void BuildCastle(Transform root)
    {
        const float wall = 25f;

        // Stone floor over the courtyard.
        var floor = new GameObject("Floor").transform;
        floor.SetParent(root, false);
        for (int ix = 0; ix < 8; ix++)
        for (int iz = 0; iz < 8; iz++)
        {
            float x = -17.5f + ix * 5f, z = -17.5f + iz * 5f;
            // One full tile, turned a quarter at a time so the paving does not repeat; just clear of the grass.
            Tile("Castle/SM_Bld_Castle_Floor_Stone_01", floor, new Vector3(x, Ground(x, z).y + 0.08f, z), Quaternion.Euler(0f, (ix * 3 + iz * 5) % 4 * 90f, 0f));
        }
        Physics.SyncTransforms();

        // Walls: high on the far sides with crenellations, gates east and west, a low wall with openings on the near side.
        var walls = new GameObject("Walls").transform;
        walls.SetParent(root, false);
        string High(int i) => i % 3 == 1 ? "Castle/SM_Bld_Castle_Wall_Arrowslit_01" : "Castle/SM_Bld_Castle_Wall_01";
        Run(walls, new Vector3(-wall, 0f, wall), new Vector3(wall, 0f, wall), 5f, true, High);
        Run(walls, new Vector3(wall, 0f, wall), new Vector3(wall, 0f, -wall), 5f, true, i => i == 4 || i == 5 ? "Castle/SM_Bld_Castle_Wall_Archway_01" : High(i));
        Run(walls, new Vector3(-wall, 0f, -wall), new Vector3(-wall, 0f, wall), 5f, true, i => i == 4 || i == 5 ? "Castle/SM_Bld_Castle_Wall_Archway_01" : High(i));
        Run(walls, new Vector3(-wall, 0f, wall), new Vector3(wall, 0f, wall), 5f, true, i => "Castle/SM_Bld_Castle_Battlements_01"); // on top: the ground there is the wall
        Run(walls, new Vector3(wall, 0f, wall), new Vector3(wall, 0f, -wall), 5f, true, i => "Castle/SM_Bld_Castle_Battlements_01"); // on top: the ground there is the wall
        Run(walls, new Vector3(-wall, 0f, -wall), new Vector3(-wall, 0f, wall), 5f, true, i => "Castle/SM_Bld_Castle_Battlements_01"); // on top: the ground there is the wall
        Run(walls, new Vector3(-wall, 0f, -wall), new Vector3(wall, 0f, -wall), 5f, false, i => i == 2 || i == 4 || i == 5 || i == 7 ? null : "Environments/SM_Env_StoneWall_01");
        foreach (float x in new[] { -wall, wall })
        foreach (float z in new[] { -wall, wall })
            Stand("Castle/SM_Bld_Castle_Wall_Tower_L_01", walls, x, z, 0f, 2.5f);
        foreach (float x in new[] { -5.2f, 5.2f }) Stand("Castle/SM_Bld_Castle_Pillar_Stone_01", walls, x, -wall, 0f);

        // A rampart inside the north wall, with a ramp up at each end.
        Block(root, 0f, wall - 2.8f, new Vector3(40f, 2.5f, 5f));
        float rampartFront = wall - 5.3f;
        foreach (float x in new[] { -17.5f, 17.5f })
            Ramp(root, new Vector3(x, Ground(x, rampartFront - 6f).y + 2.5f, rampartFront), 180f, 2.5f);

        // The raised middle, one tier high, with a ramp on each side, two pillars and two knights.
        Block(root, 0f, 0f, new Vector3(12f, Tier, 12f));
        float dais = Ground(0f, 9f).y + Tier;
        for (int side = 0; side < 4; side++)
        {
            float yaw = side * 90f;
            Vector3 out_ = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
            Ramp(root, new Vector3(out_.x * 6f, dais - 0.02f, out_.z * 6f), yaw, Tier);
        }
        Physics.SyncTransforms();
        foreach (float x in new[] { -4.4f, 4.4f })
        {
            Stand("Castle/SM_Bld_Castle_Pillar_Stone_01", root, x, 4.4f, 0f);
            Stand("Props/SM_Prop_Statue_Knight_01", root, x, -4.4f, 180f);
        }

        // Cover around the courtyard: walls of twice the kit's height, higher than a level arrow flies.
        var cover = new GameObject("Cover").transform;
        cover.SetParent(root, false);
        var tallWall = new Vector3(1f, 2f, 1f);
        Stand("Environments/SM_Env_StoneWall_01", cover, -12f, -6f, 0f, 0f, tallWall);
        Stand("Environments/SM_Env_StoneWall_01", cover, 7f, 6f, 0f, 0f, tallWall);
        Stand("Environments/SM_Env_StoneWall_01", cover, -14f, 7f, 90f, 0f, tallWall);
        Stand("Environments/SM_Env_StoneWall_01", cover, 14f, -2f, 90f, 0f, tallWall);
        Stand("Props/SM_Prop_Crate_Stack_01", cover, -15f, -14f, 20f);
        Stand("Props/SM_Prop_Crate_Stack_01", cover, 15f, 13f, -10f);
        Stand("Props/SM_Prop_Crate_Stack_02", cover, -4f, -17f, 90f);
        Stand("Props/SM_Prop_Hay_Cart_01", cover, -18f, -10f, 0f);
        Stand("Props/SM_Prop_Hay_Cart_01", cover, 18f, -10f, 180f);
        Stand("Castle/SM_Bld_Castle_DestroyedWall_Bottom_01", cover, -4f, 13f, 0f);
        Stand("Castle/SM_Bld_Castle_DestroyedWall_Bottom_01", cover, 4f, -13f, 180f);
        // Two lookouts one tier high, each with a ramp up from the open side.
        foreach (float side in new[] { -1f, 1f })
        {
            float x = -11f * side, z = 11f * side;
            float top = Ground(x, z + 5f * side).y + Tier;
            Block(cover, x, z, new Vector3(5.4f, Tier, 5.6f));
            Ramp(cover, new Vector3(x, top - 0.02f, z + 2.8f * side), side > 0f ? 0f : 180f, Tier);
        }
        Stand("Props/SM_Prop_Well_01", cover, 17f, 8f, 0f, 0.8f);

        // Outside the walls: ruins, boulders and a few trees on the far side.
        var outside = new GameObject("Outside").transform;
        outside.SetParent(root, false);
        Stand("Environments/SM_Env_Structure_02", outside, -35f, -10f, 90f, 1.8f);
        Stand("Environments/SM_Env_Structure_02", outside, 35f, 12f, 90f, 1.8f);
        Stand("Environments/SM_Env_Structure_01", outside, -12f, -35f, 0f, 1.8f);
        Stand("Environments/SM_Env_Structure_01", outside, 16f, -34f, 30f, 1.8f);
        Stand("Environments/SM_Env_StoneWall_01", outside, -38f, 18f, 90f);
        Stand("Environments/SM_Env_StoneWall_01", outside, 38f, -18f, 90f);
        Stand("Environments/SM_Env_StoneWall_01", outside, 3f, -38f, 0f);
        foreach (var (x, z, yaw) in new[] { (-32f, -24f, 10f), (32f, -26f, 80f), (-30f, 22f, 140f), (40f, 30f, 200f), (-42f, 2f, 260f) })
            Stand("Environments/SM_Env_Rock_Cliff_01", outside, x, z, yaw, 0f, Vector3.one * 0.28f);
        foreach (var (x, z) in new[] { (-30f, 36f), (-12f, 38f), (12f, 37f), (30f, 35f) })
            Stand("Environments/SM_Env_Tree_Round_0" + (1 + Mathf.Abs((int)x) % 4), outside, x, z, x * 7f);
    }

    private static readonly ArenaLayout CastleLayout = new ArenaLayout
    {
        Spawns = new[]
        {
            new Vector2(-20f, -18f), new Vector2(20f, -18f), new Vector2(-20f, 15f), new Vector2(20f, 15f),
            new Vector2(-36f, 0f), new Vector2(36f, 0f), new Vector2(0f, -36f), new Vector2(-30f, -30f),
            new Vector2(30f, -30f), new Vector2(-32f, 30f), new Vector2(32f, 30f), new Vector2(0f, 33f),
        },
        Pads = new[]
        {
            new Vector2(-13f, 0f), new Vector2(13f, 0f), new Vector2(0f, -16f), new Vector2(0f, 12f), new Vector2(-34f, -18f),
            new Vector2(34f, 18f), new Vector2(-24f, 36f), new Vector2(24f, -36f), new Vector2(0f, -30f),
        },
        Balloons = new[] { new Vector2(-7f, -12f), new Vector2(7f, 12f), new Vector2(-33f, 10f), new Vector2(33f, -10f), new Vector2(0f, -40f) },
        Barrels = new[]
        {
            new Vector2(-15f, -9f), new Vector2(-14.1f, -8.3f),
            new Vector2(14f, 10f), new Vector2(13.2f, 10.7f),
            new Vector2(-22f, -20f), new Vector2(-21.2f, -19.4f),
            new Vector2(22f, 18f), new Vector2(22.8f, 18.6f),
            new Vector2(-38f, -26f), new Vector2(-37.2f, -25.4f),
            new Vector2(38f, 26f), new Vector2(38.8f, 26.6f),
        },
        Ropes = new[]
        {
            new RopeSpot("Boulder_West", new Vector2(-18f, 0f), Vector3.right, HazardShape.Boulder),
            new RopeSpot("Log_East", new Vector2(18f, 0f), Vector3.left, HazardShape.Log),
            new RopeSpot("SpikeWeight_South", new Vector2(0f, -16f), Vector3.forward, HazardShape.Weight),
        },
        Braziers = new[] { new Vector2(-8f, -19f), new Vector2(8f, 17f), new Vector2(-30f, 6f) },
    };

    // ---------------------------------------------------------------- War Camp

    private static void BuildCamp(Transform root)
    {
        // Trodden ground in the middle.
        var dirt = new GameObject("Dirt").transform;
        dirt.SetParent(root, false);
        for (int ix = 0; ix < 4; ix++)
        for (int iz = 0; iz < 4; iz++)
        {
            float x = -15.6f + ix * 10.4f, z = -15.6f + iz * 10.4f;
            Stand("Environments/SM_Env_Ground_Flat_Dirt_0" + (1 + (ix + iz) % 2), dirt, x, z, (ix * 2 + iz) * 90f, -0.22f);
        }
        Physics.SyncTransforms();

        // A palisade all round with a gate on each side, and a watchtower between each two gates.
        var palisade = new GameObject("Palisade").transform;
        palisade.SetParent(root, false);
        const float ring = 33f;
        const int segments = 40;
        for (int k = 0; k < segments; k++)
        {
            float from = k * 360f / segments, to = (k + 1) * 360f / segments, middle = (from + to) * 0.5f;
            if (Mathf.Abs(Mathf.DeltaAngle(middle, 0f)) < 9f || Mathf.Abs(Mathf.DeltaAngle(middle, 90f)) < 9f ||
                Mathf.Abs(Mathf.DeltaAngle(middle, 180f)) < 9f || Mathf.Abs(Mathf.DeltaAngle(middle, 270f)) < 9f) continue;
            Vector3 a = Quaternion.Euler(0f, -from, 0f) * Vector3.right * ring;
            Vector3 b = Quaternion.Euler(0f, -to, 0f) * Vector3.right * ring;
            Run(palisade, a, b, Vector3.Distance(a, b), false, i => "Props/BattleGround/SM_Prop_Spike_Wall_02");
        }
        foreach (float angle in new[] { 45f, 135f, 225f, 315f })
        {
            Vector3 at = Quaternion.Euler(0f, -angle, 0f) * Vector3.right * (ring - 3f);
            Stand("Buildings/SM_Bld_Wooden_Tower_0" + (angle < 180f ? 1 : 2), palisade, at.x, at.z, 270f - angle);
        }

        // Tents round the middle: the command tent at the back.
        var tents = new GameObject("Tents").transform;
        tents.SetParent(root, false);
        Stand("Buildings/SM_Bld_Tent_Large_01", tents, 0f, 19f, 180f);
        Stand("Buildings/SM_Bld_Tent_Square_01", tents, -19f, -12f, 90f);
        Stand("Buildings/SM_Bld_Tent_Square_01", tents, 19f, 9f, -90f);

        // Two raised mounds among the tents, each with a ramp towards the middle and one along the ring.
        var mounds = new GameObject("Mounds").transform;
        mounds.SetParent(root, false);
        Mound(mounds, -19f, 8f, 8f, 90f, 180f);
        Mound(mounds, 19f, -12f, 8f, 270f, 0f);
        Physics.SyncTransforms();
        Stand("Buildings/SM_Bld_Tent_Open_01", tents, -12f, 26f, 0f);
        Stand("Buildings/SM_Bld_Tent_Open_02", tents, 12f, 26f, 0f);

        // Supplies in the middle, for cover.
        var cover = new GameObject("Cover").transform;
        cover.SetParent(root, false);
        Stand("Props/BattleGround/SM_Prop_Camp_Firepit_01", cover, 0f, 4f, 0f);
        Stand("Props/SM_Prop_Crate_Stack_01", cover, -7f, 5f, 30f);
        Stand("Props/SM_Prop_Crate_Stack_01", cover, 7f, -5f, 210f);
        Stand("Props/SM_Prop_Crate_Stack_02", cover, -8f, -16f, 80f);
        Stand("Props/SM_Prop_Crate_Stack_04", cover, 9f, -17f, 100f);
        foreach (var (x, z) in new[] { (6f, 6f), (6.9f, 6.4f), (6.4f, 7.1f), (-6f, -7f), (-6.9f, -7.4f) })
            Stand("Props/SM_Prop_Hay_Bale_01", cover, x, z, x * 31f, 0.5f);
        Stand("Props/BattleGround/SM_Prop_Camp_Weapon_Rack_01", cover, -3f, 10f, 0f);
        Stand("Props/BattleGround/SM_Prop_Camp_Weapon_Rack_01", cover, 3f, -10f, 180f);
        Stand("Props/SM_Prop_Hay_Cart_01", cover, -12f, -24f, 40f);
        Stand("Props/SM_Prop_Hay_Cart_01", cover, 14f, 22f, 220f);
        Stand("Buildings/SM_Bld_Tent_Small_01", cover, -7f, -25f, 20f);
        Stand("Buildings/SM_Bld_Tent_Single_01", cover, 8f, -26f, -15f);
        Stand("Props/BattleGround/SM_Prop_Spike_Fortification_02", cover, -27f, 7f, 90f);
        Stand("Props/BattleGround/SM_Prop_Spike_Fortification_01", cover, 27f, -9f, 90f);
        Stand("Props/SM_Prop_Crate_Stack_03", cover, -23f, -17f, 120f);
        Stand("Props/SM_Prop_Crate_Stack_01", cover, 24f, 16f, 60f);

        // Stake walls taller than a level arrow flies: from behind one, only an arc gets over.
        foreach (var (x, z, alongZ) in new[] { (-6f, -0.5f, true), (6f, 0.5f, true), (-13f, -17f, false), (13f, 17f, false), (-24f, -8f, true), (24f, 8f, true) })
        {
            // The piece runs 5 m along its +x from its end.
            if (alongZ) Stand("Props/BattleGround/SM_Prop_Spike_Wall_02", cover, x, z + 2.5f, 90f);
            else Stand("Props/BattleGround/SM_Prop_Spike_Wall_02", cover, x - 2.5f, z, 0f);
        }

        // Outside: the siege engines, facing away from the camp, and stakes at the gates.
        var siege = new GameObject("Siege").transform;
        siege.SetParent(root, false);
        Stand("SiegeEngines/SM_Wep_Trebuchet_01", siege, -22f, 37f, 150f);
        Stand("SiegeEngines/SM_Wep_Siege_Tower_01", siege, 12f, 40f, 180f);
        Stand("SiegeEngines/SM_Wep_Catapult_01", siege, 37f, 21f, -60f);
        Stand("SiegeEngines/SM_Wep_Catapult_01", siege, -38f, -14f, 90f);
        Stand("SiegeEngines/SM_Wep_Ballista_Mobile_01", siege, 38f, -20f, -90f);
        Stand("SiegeEngines/SM_Wep_Ballista_Mobile_01", siege, -30f, 30f, 45f);
        Stand("SiegeEngines/SM_Wep_Rammer_01", siege, 22f, -38f, 0f);
        Stand("Props/BattleGround/SM_Prop_Spike_Fortification_01", siege, 38f, -6f, 90f);
        Stand("Props/BattleGround/SM_Prop_Spike_Fortification_02", siege, -38f, 7f, 90f);
        Stand("Props/BattleGround/SM_Prop_Spike_Fortification_03", siege, 7f, -38f, 0f);
        Stand("Props/SM_Prop_Crate_Stack_01", siege, 29f, -30f, 15f);
        Stand("Props/SM_Prop_Crate_Stack_02", siege, -29f, -31f, 75f);
    }

    private static readonly ArenaLayout CampLayout = new ArenaLayout
    {
        Spawns = new[]
        {
            new Vector2(-26f, -3f), new Vector2(26f, -3f), new Vector2(0f, -26f), new Vector2(0f, 28f),
            new Vector2(-40f, 0f), new Vector2(41f, 4f), new Vector2(0f, -41f), new Vector2(-28f, -28f),
            new Vector2(28f, -28f), new Vector2(-35f, 18f), new Vector2(24f, 36f), new Vector2(-8f, 40f),
        },
        Pads = new[]
        {
            new Vector2(0f, -4f), new Vector2(-11f, 2f), new Vector2(11f, 0f), new Vector2(0f, -18f), new Vector2(-9f, 16f),
            new Vector2(-40f, 14f), new Vector2(40f, -14f), new Vector2(16f, -38f), new Vector2(-4f, 40f),
        },
        Balloons = new[] { new Vector2(-8f, -10f), new Vector2(8f, 10f), new Vector2(-38f, -20f), new Vector2(36f, 13f), new Vector2(0f, 36f) },
        Barrels = new[]
        {
            new Vector2(-10f, 12f), new Vector2(-10.8f, 12.7f),
            new Vector2(10f, 13f), new Vector2(10.8f, 12.4f),
            new Vector2(-13f, -20f), new Vector2(-12.2f, -20.6f),
            new Vector2(13f, -21f), new Vector2(13.8f, -20.4f),
            new Vector2(-38f, -6f), new Vector2(-38.6f, -5.2f),
            new Vector2(37f, -10f), new Vector2(37.8f, -9.4f),
        },
        Ropes = new[]
        {
            new RopeSpot("Log_SouthGate", new Vector2(0f, -30f), Vector3.forward, HazardShape.Log),
            new RopeSpot("Boulder_North", new Vector2(-6f, 30f), Vector3.right, HazardShape.Boulder),
            new RopeSpot("SpikeWeight_Center", new Vector2(0f, -4f), Vector3.forward, HazardShape.Weight),
        },
        Braziers = new[] { new Vector2(-14f, -5f), new Vector2(14f, -4f), new Vector2(8f, 30f) },
    };
}
