using Unity.Netcode;
using UnityEngine;

/// <summary>What the archer's own skill added to a shot, or to a hit.</summary>
[System.Flags]
public enum ShotFlags : byte
{
    None = 0,
    Perfect = 1 << 0, // let go within a moment of reaching a full draw: it hits harder and flies faster
    Pierce = 1 << 1,  // the reward for hits in a row: it goes through people
    Long = 1 << 2,    // on a hit only: struck from far away, for more
    Arc = 1 << 3,     // shot up in an arc rather than straight: a sealed arc bends less
}

/// <summary>How a shot ended, for the run of hits that earns a piercing arrow.</summary>
public enum ShotOutcome : byte
{
    Missed,  // nothing it was meant for: the run starts again
    Neutral, // a balloon, a rope or a barrel: the run carries on
    Hit,     // an opponent
}

/// <summary>
/// The cause of an arrow. Every peer flies its own local arrow from these values,
/// so nothing about the flight itself has to travel over the network.
/// </summary>
public struct ArrowShot : INetworkSerializable
{
    public ushort Id;
    public Vector3 Origin;
    public Vector3 Velocity;
    public float GravityMul;
    public float SpeedScale; // flight speed, as a multiple of the arrow's own
    public double FireTime; // ArrowClock time at release
    public ArrowMods Mods;  // power-ups this shot carries; a volley's arrows are derived from the shot on every peer
    public byte Draw;       // how far the bow was drawn, 0 to 255 for nothing to full: a harder pull hits harder
    public ShotFlags Flags; // a perfect release, a piercing arrow

    // The seal: the body part the shot was let go on. The hit is decided at release, the way a shot is in a shooter;
    // the arrow still flies there, and bends after that part as its owner moves (see ArrowProjectile).
    public bool Sealed;
    public NetworkObjectReference SealTarget;
    public ushort SealPart;       // the part's index among the target's colliders (ArrowHit.WholeTarget: the body)
    public Vector3 SealLocal;     // the spot on it, in the part's own space
    public float SealDistance;    // how far along the path the arrow meets it
    public bool SealDirect;       // the line crossed the part itself, not only the edge of the character's capsule

    public float DrawAmount => Draw / 255f;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Origin);
        serializer.SerializeValue(ref Velocity);
        serializer.SerializeValue(ref GravityMul);
        serializer.SerializeValue(ref SpeedScale);
        serializer.SerializeValue(ref FireTime);
        ushort mods = (ushort)Mods;
        serializer.SerializeValue(ref mods);
        Mods = (ArrowMods)mods;
        serializer.SerializeValue(ref Draw);
        byte flags = (byte)Flags;
        serializer.SerializeValue(ref flags);
        Flags = (ShotFlags)flags;
        serializer.SerializeValue(ref Sealed);
        if (Sealed)
        {
            serializer.SerializeValue(ref SealTarget);
            serializer.SerializeValue(ref SealPart);
            serializer.SerializeValue(ref SealLocal);
            serializer.SerializeValue(ref SealDistance);
            serializer.SerializeValue(ref SealDirect);
        }
    }
}

/// <summary>
/// The server's verdict on where an arrow ended.
/// </summary>
public struct ArrowHit : INetworkSerializable
{
    public float Distance; // travelled along the path when it ended
    public Vector3 Point;
    public Vector3 Forward;
    public bool Missed; // the path ran out without hitting anything
    public bool HasTarget;
    public NetworkObjectReference Target;
    public ushort Part; // which of the target's colliders it is stuck in; the prefab gives every peer the same order
    public Vector3 LocalPoint; // in that part's space, so it sticks where each peer sees the limb
    public Vector3 LocalForward;
    public ArrowMods Mods; // what the arrow carried when it ended (it can pick some up on the way)
    public bool Vanish;    // the arrow does not stay (what it hit blew up)

    public const ushort WholeTarget = ushort.MaxValue;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Distance);
        serializer.SerializeValue(ref Point);
        serializer.SerializeValue(ref Forward);
        serializer.SerializeValue(ref Missed);
        serializer.SerializeValue(ref Vanish);
        ushort mods = (ushort)Mods;
        serializer.SerializeValue(ref mods);
        Mods = (ArrowMods)mods;
        serializer.SerializeValue(ref HasTarget);
        if (HasTarget)
        {
            serializer.SerializeValue(ref Target);
            serializer.SerializeValue(ref Part);
            serializer.SerializeValue(ref LocalPoint);
            serializer.SerializeValue(ref LocalForward);
        }
    }
}

/// <summary>
/// One clock every peer agrees on: the server's current time.
/// A client's LocalTime runs one buffer ahead of it, so that buffer is taken off.
/// </summary>
public static class ArrowClock
{
    public static double Now(NetworkManager networkManager)
    {
        if (networkManager.IsServer) return networkManager.ServerTime.Time;
        return networkManager.LocalTime.Time - networkManager.NetworkTimeSystem.LocalBufferSec;
    }
}

/// <summary>
/// A ballistic curve that can be read by distance travelled, so an arrow can move
/// along it at a constant speed and still sit exactly on the parabola every frame.
/// A bouncing arrow adds a new curve where it struck; distances keep counting from the start.
/// </summary>
public sealed class ArrowPath
{
    private const float k_SampleStep = 0.02f;

    private sealed class Segment
    {
        public Vector3 Origin;
        public Vector3 Velocity;
        public Vector3 Gravity;
        public float Start;  // distance along the whole path where this curve begins
        public float Length; // its own length
        public float[] Lengths = new float[256];
        public int Count;
    }

    private readonly System.Collections.Generic.List<Segment> m_Segments = new System.Collections.Generic.List<Segment>();
    private int m_Used;
    private float m_GravityMul;

    public float TotalLength
    {
        get
        {
            var last = m_Segments[m_Used - 1];
            return last.Start + last.Length;
        }
    }

    public int Bounces => m_Used - 1;

    public void Build(Vector3 origin, Vector3 velocity, float gravityMul, float horizon)
    {
        m_Used = 0;
        m_GravityMul = gravityMul;
        Add(0f, origin, velocity, horizon);
    }

    /// <summary>Ends the path at a distance and starts a new curve from there.</summary>
    public void Bounce(float atDistance, Vector3 origin, Vector3 velocity, float horizon)
    {
        int index = SegmentAt(atDistance);
        var segment = m_Segments[index];
        segment.Length = Mathf.Max(0f, atDistance - segment.Start);
        m_Used = index + 1;
        Add(atDistance, origin, velocity, horizon);
    }

    private void Add(float start, Vector3 origin, Vector3 velocity, float horizon)
    {
        if (m_Used == m_Segments.Count) m_Segments.Add(new Segment());
        var segment = m_Segments[m_Used++];
        segment.Origin = origin;
        segment.Velocity = velocity;
        segment.Gravity = Physics.gravity * m_GravityMul;
        segment.Start = start;

        segment.Count = Mathf.Max(2, Mathf.CeilToInt(horizon / k_SampleStep) + 1);
        if (segment.Lengths.Length < segment.Count) segment.Lengths = new float[segment.Count];

        Vector3 previous = origin;
        segment.Lengths[0] = 0f;
        for (int i = 1; i < segment.Count; i++)
        {
            Vector3 point = PointAtTime(segment, i * k_SampleStep);
            segment.Lengths[i] = segment.Lengths[i - 1] + Vector3.Distance(previous, point);
            previous = point;
        }
        segment.Length = segment.Lengths[segment.Count - 1];
    }

    public Vector3 PositionAt(float distance)
    {
        var segment = m_Segments[SegmentAt(distance)];
        return PointAtTime(segment, TimeAt(segment, distance - segment.Start));
    }

    public void Evaluate(float distance, out Vector3 position, out Vector3 forward)
    {
        var segment = m_Segments[SegmentAt(distance)];
        float time = TimeAt(segment, distance - segment.Start);
        position = PointAtTime(segment, time);
        forward = segment.Velocity + segment.Gravity * time;
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;
    }

    /// <summary>The arrow's velocity at a distance along the path.</summary>
    public Vector3 VelocityAt(float distance)
    {
        var segment = m_Segments[SegmentAt(distance)];
        return segment.Velocity + segment.Gravity * TimeAt(segment, distance - segment.Start);
    }

    private int SegmentAt(float distance)
    {
        for (int i = m_Used - 1; i > 0; i--)
            if (distance >= m_Segments[i].Start) return i;
        return 0;
    }

    private static Vector3 PointAtTime(Segment segment, float time) =>
        segment.Origin + segment.Velocity * time + 0.5f * time * time * segment.Gravity;

    private static float TimeAt(Segment segment, float distance)
    {
        if (distance <= 0f) return 0f;
        if (distance >= segment.Lengths[segment.Count - 1]) return (segment.Count - 1) * k_SampleStep;

        int low = 0;
        int high = segment.Count - 1;
        while (high - low > 1)
        {
            int mid = (low + high) >> 1;
            if (segment.Lengths[mid] <= distance) low = mid;
            else high = mid;
        }

        float span = segment.Lengths[high] - segment.Lengths[low];
        float fraction = span > 1e-8f ? (distance - segment.Lengths[low]) / span : 0f;
        return (low + fraction) * k_SampleStep;
    }
}
