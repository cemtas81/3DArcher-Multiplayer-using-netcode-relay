using Unity.Netcode;
using UnityEngine;

/// <summary>
/// On the server: where a player has stood over the last moments, stamped on the shared arrow clock, so an arrow
/// can be judged against them as its shooter saw them (see <see cref="LagCompensation"/>). Every archer gets one on
/// the server.
/// </summary>
public sealed class PoseHistory : MonoBehaviour
{
    private const int k_Size = 128;   // over a second at a hundred frames a second
    private const float k_Jump = 2f;  // metres between two frames: a teleport or a respawn, never rewound across

    private struct Pose
    {
        public double Time;
        public Vector3 Position;
        public Quaternion Rotation;
    }

    private readonly Pose[] poses = new Pose[k_Size];
    private int newest = -1;
    private int count;
    private NetworkManager network;

    public PlayerHealth Health { get; private set; }

    private void Awake()
    {
        Health = GetComponent<PlayerHealth>();
    }

    // After everything has moved this frame.
    private void LateUpdate()
    {
        if (network == null) network = NetworkManager.Singleton;
        if (network == null || !network.IsServer) return;

        double now = ArrowClock.Now(network);
        if (count > 0 && now <= poses[newest].Time) return;
        newest = (newest + 1) % k_Size;
        poses[newest] = new Pose { Time = now, Position = transform.position, Rotation = transform.rotation };
        if (count < k_Size) count++;
    }

    private Pose Aged(int age) => poses[(newest - age + k_Size) % k_Size]; // 0 is the newest

    /// <summary>
    /// Where it stood at 'time', between the two records either side; the oldest or newest beyond them. Never from
    /// before it last jumped (a respawn or a teleport): then where it landed.
    /// </summary>
    public bool TryGetPose(double time, out Vector3 position, out Quaternion rotation)
    {
        position = transform.position;
        rotation = transform.rotation;
        if (count == 0) return false;

        Pose later = Aged(0);
        if (time >= later.Time)
        {
            position = later.Position;
            rotation = later.Rotation;
            return true;
        }
        for (int age = 1; age < count; age++)
        {
            Pose earlier = Aged(age);
            if ((later.Position - earlier.Position).sqrMagnitude > k_Jump * k_Jump) break;
            if (time >= earlier.Time)
            {
                float t = (float)((time - earlier.Time) / System.Math.Max(1e-6, later.Time - earlier.Time));
                position = Vector3.Lerp(earlier.Position, later.Position, t);
                rotation = Quaternion.Slerp(earlier.Rotation, later.Rotation, t);
                return true;
            }
            later = earlier;
        }
        position = later.Position;
        rotation = later.Rotation;
        return true;
    }

    /// <summary>
    /// When, between 'from' and 'to', it stood nearest 'position', and how far off that is. 'moved' is how far it
    /// strayed in that time from where it stands now: someone who stood still could have been seen at any of it.
    /// </summary>
    public bool TryFindTime(Vector3 position, double from, double to, out double time, out float error, out float moved)
    {
        time = to;
        error = float.MaxValue;
        moved = 0f;
        if (count < 2) return false;

        Pose later = Aged(0);
        Vector3 reference = later.Position;
        for (int age = 1; age < count; age++)
        {
            Pose earlier = Aged(age);
            if (later.Time < from) break;
            if ((later.Position - earlier.Position).sqrMagnitude > k_Jump * k_Jump) break;
            if (earlier.Time <= to)
            {
                Vector3 step = later.Position - earlier.Position;
                float u = step.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(position - earlier.Position, step) / step.sqrMagnitude) : 1f;
                double at = earlier.Time + u * (later.Time - earlier.Time);
                if (at >= from && at <= to)
                {
                    float off = Vector3.Distance(position, earlier.Position + step * u);
                    if (off < error)
                    {
                        error = off;
                        time = at;
                    }
                }
                moved = Mathf.Max(moved, Vector3.Distance(reference, earlier.Position));
            }
            later = earlier;
        }
        return error < float.MaxValue;
    }
}
