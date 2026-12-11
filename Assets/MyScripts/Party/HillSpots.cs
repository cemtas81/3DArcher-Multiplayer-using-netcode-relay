using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// Where the hill of King of the Hill can stand on any map: open ground on the walkable mesh, reachable from where
/// players start and well above the water, spread out as far from one another as the map allows.
/// </summary>
public static class HillSpots
{
    private const int k_Samples = 900;

    /// <param name="from">A point players can walk from, such as a spawn point.</param>
    /// <param name="count">How many spots at most.</param>
    /// <param name="radius">The hill's radius: a spot needs about this much open ground around it.</param>
    /// <param name="lowest">Spots below this height are left out (the water).</param>
    public static List<Vector3> Find(Vector3 from, int count, float radius, float lowest)
    {
        var spots = new List<Vector3>();
        var mesh = NavMesh.CalculateTriangulation();
        if (mesh.indices == null || mesh.indices.Length < 3) return spots;
        if (!NavMesh.SamplePosition(from, out NavMeshHit start, 6f, NavMesh.AllAreas)) return spots;

        // Triangles picked by their area, so big open ground gets more tries than steps and slopes.
        int triangles = mesh.indices.Length / 3;
        var area = new float[triangles];
        float total = 0f;
        for (int i = 0; i < triangles; i++)
        {
            Vector3 a = mesh.vertices[mesh.indices[i * 3]], b = mesh.vertices[mesh.indices[i * 3 + 1]], c = mesh.vertices[mesh.indices[i * 3 + 2]];
            total += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
            area[i] = total;
        }
        if (total <= 0f) return spots;

        var random = new System.Random(triangles * 7919 + Mathf.RoundToInt(total));
        var path = new NavMeshPath();
        var candidates = new List<Vector3>();
        for (int n = 0; n < k_Samples; n++)
        {
            float pick = (float)random.NextDouble() * total;
            int i = System.Array.BinarySearch(area, pick);
            if (i < 0) i = ~i;
            i = Mathf.Min(i, triangles - 1);
            Vector3 a = mesh.vertices[mesh.indices[i * 3]], b = mesh.vertices[mesh.indices[i * 3 + 1]], c = mesh.vertices[mesh.indices[i * 3 + 2]];
            float u = (float)random.NextDouble(), v = (float)random.NextDouble();
            if (u + v > 1f)
            {
                u = 1f - u;
                v = 1f - v;
            }
            Vector3 point = a + (b - a) * u + (c - a) * v;

            if (point.y < lowest) continue;
            if (NavMesh.FindClosestEdge(point, out NavMeshHit edge, NavMesh.AllAreas) && edge.distance < radius * 0.6f) continue; // cramped
            if (!NavMesh.CalculatePath(start.position, point, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) continue;
            bool wet = false;
            foreach (var corner in path.corners) wet |= corner.y < lowest;
            if (wet) continue;
            candidates.Add(point);
        }
        if (candidates.Count == 0) return spots;

        // The first spot is the one nearest the middle of all open ground; each next one is the farthest from
        // those already chosen, until they would crowd each other. The map's outskirts (by the water) are left out:
        // the hill belongs where the fighting is.
        Vector3 middle = Vector3.zero;
        foreach (var candidate in candidates) middle += candidate;
        middle /= candidates.Count;
        float reach = 0f;
        foreach (var candidate in candidates) reach = Mathf.Max(reach, Flat(candidate - middle).magnitude);
        candidates.RemoveAll(candidate => Flat(candidate - middle).magnitude > reach * 0.5f);
        if (candidates.Count == 0) return spots;
        spots.Add(Nearest(candidates, middle));
        while (spots.Count < count)
        {
            float bestGap = 0f;
            Vector3 best = default;
            foreach (var candidate in candidates)
            {
                float gap = float.MaxValue;
                foreach (var spot in spots) gap = Mathf.Min(gap, Flat(candidate - spot).magnitude);
                if (gap > bestGap)
                {
                    bestGap = gap;
                    best = candidate;
                }
            }
            if (bestGap < radius * 3f) break;
            spots.Add(best);
        }
        return spots;
    }

    private static Vector3 Nearest(List<Vector3> points, Vector3 to)
    {
        Vector3 best = points[0];
        float bestDistance = float.MaxValue;
        foreach (var point in points)
        {
            float distance = Flat(point - to).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = point;
        }
        return best;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
}
