using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Where a shooter saw the other players when it let go: one spot for each.
/// </summary>
public struct ArrowView : INetworkSerializable
{
    public const int Max = 16;

    public byte Count;
    public ulong[] Ids;          // their NetworkObjectIds
    public Vector3[] Positions;  // where the shooter saw them

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Count);
        if (serializer.IsReader)
        {
            Ids = new ulong[Count];
            Positions = new Vector3[Count];
        }
        for (int i = 0; i < Count; i++)
        {
            serializer.SerializeValue(ref Ids[i]);
            serializer.SerializeValue(ref Positions[i]);
        }
    }
}

/// <summary>
/// Lag compensation for arrows. A shooter on a client sees the other players a little in the past: their moves
/// reach it late and are smoothed on arrival. With each shot it reports where it saw each of them; the server finds
/// when they stood there (<see cref="PoseHistory"/>) and, while that shot's arrows fly, judges them against each
/// player that much in the past. What the shooter saw an arrow hit is what it hits. Shots from the host, and from
/// bots, see the server's own present and are judged against it.
/// </summary>
public static class LagCompensation
{
    public const float MaxRewind = 0.5f;          // seconds: the furthest back a shot is judged
    private const float k_MatchTolerance = 0.75f; // metres between a reported spot and the history, to trust the match
    private const float k_StillLimit = 0.2f;      // moved less than this: when they were seen cannot be told

    /// <summary>One shot's players and how far in the past the shooter saw each.</summary>
    public sealed class Shot
    {
        internal readonly List<PoseHistory> Targets = new List<PoseHistory>();
        internal readonly List<float> Delays = new List<float>();
    }

    private static readonly List<Transform> s_Moved = new List<Transform>();
    private static readonly List<Vector3> s_Positions = new List<Vector3>();
    private static readonly List<Quaternion> s_Rotations = new List<Quaternion>();
    private static readonly List<int> s_Unsure = new List<int>();

    /// <summary>The shooter's side: where this peer sees every other live player right now.</summary>
    public static ArrowView Capture(GameObject shooter)
    {
        var view = new ArrowView { Ids = new ulong[ArrowView.Max], Positions = new Vector3[ArrowView.Max] };
        foreach (PlayerHealth player in PlayerHealth.All)
        {
            if (view.Count >= ArrowView.Max) break;
            if (player == null || player.gameObject == shooter || player.IsDead || !player.IsSpawned) continue;
            view.Ids[view.Count] = player.NetworkObjectId;
            view.Positions[view.Count] = player.transform.position;
            view.Count++;
        }
        return view;
    }

    /// <summary>
    /// The server's side, when a shot arrives: how far in the past its shooter saw each player it reported, from
    /// when they stood where it saw them. Players who stood still get the shooter's usual delay, 'usual', as do
    /// spots that match nothing. 'measured' is the average of the delays that could be told (-1 if none).
    /// </summary>
    public static Shot Measure(in ArrowView view, double fireTime, double now, float usual, NetworkManager network, out float measured)
    {
        measured = -1f;
        if (view.Count == 0 || view.Ids == null || view.Positions == null || network == null) return null;

        var shot = new Shot();
        float sum = 0f;
        int told = 0;
        s_Unsure.Clear();
        int count = Mathf.Min(view.Count, Mathf.Min(view.Ids.Length, view.Positions.Length));
        for (int i = 0; i < count; i++)
        {
            if (!network.SpawnManager.SpawnedObjects.TryGetValue(view.Ids[i], out NetworkObject player)) continue;
            if (!player.TryGetComponent(out PoseHistory history)) continue;

            if (history.TryFindTime(view.Positions[i], fireTime - MaxRewind, now, out double seenAt, out float error, out float moved)
                && error <= k_MatchTolerance && moved >= k_StillLimit)
            {
                float delay = Mathf.Clamp((float)(fireTime - seenAt), 0f, MaxRewind);
                shot.Targets.Add(history);
                shot.Delays.Add(delay);
                sum += delay;
                told++;
            }
            else
            {
                s_Unsure.Add(shot.Targets.Count);
                shot.Targets.Add(history);
                shot.Delays.Add(0f);
            }
        }

        if (told > 0) measured = sum / told;
        float stand = Mathf.Clamp(told > 0 ? measured : usual, 0f, MaxRewind);
        foreach (int i in s_Unsure) shot.Delays[i] = stand;
        return shot.Targets.Count > 0 ? shot : null;
    }

    /// <summary>
    /// Puts every player of 'shot' within 'radius' of 'near' where its shooter saw them at 'now' (on the arrow
    /// clock). True if any was moved: then <see cref="Restore"/> must follow before anything else looks at them.
    /// 'always' is put back however far it is (the player a sealed arrow is bound to).
    /// </summary>
    public static bool Rewind(Shot shot, double now, Vector3 near, float radius, Transform always = null)
    {
        if (shot == null) return false;
        for (int i = 0; i < shot.Targets.Count; i++)
        {
            PoseHistory target = shot.Targets[i];
            if (target == null || !target.isActiveAndEnabled) continue;
            if (target.Health != null && target.Health.IsDead) continue;
            Transform body = target.transform;
            if (body != always && (body.position - near).sqrMagnitude > radius * radius) continue;
            if (!target.TryGetPose(now - shot.Delays[i], out Vector3 position, out Quaternion rotation)) continue;

            s_Moved.Add(body);
            s_Positions.Add(body.position);
            s_Rotations.Add(body.rotation);
            body.SetPositionAndRotation(position, rotation);
        }
        if (s_Moved.Count == 0) return false;
        Physics.SyncTransforms();
        return true;
    }

    /// <summary>Puts back everyone <see cref="Rewind"/> moved.</summary>
    public static void Restore()
    {
        for (int i = s_Moved.Count - 1; i >= 0; i--)
            if (s_Moved[i] != null) s_Moved[i].SetPositionAndRotation(s_Positions[i], s_Rotations[i]);
        bool any = s_Moved.Count > 0;
        s_Moved.Clear();
        s_Positions.Clear();
        s_Rotations.Clear();
        if (any) Physics.SyncTransforms();
    }
}
