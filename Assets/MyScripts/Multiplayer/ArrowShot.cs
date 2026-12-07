using Unity.Netcode;
using UnityEngine;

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
    public bool Straight;
    public double FireTime; // ArrowClock time at release

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Id);
        serializer.SerializeValue(ref Origin);
        serializer.SerializeValue(ref Velocity);
        serializer.SerializeValue(ref GravityMul);
        serializer.SerializeValue(ref Straight);
        serializer.SerializeValue(ref FireTime);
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

    public const ushort WholeTarget = ushort.MaxValue;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Distance);
        serializer.SerializeValue(ref Point);
        serializer.SerializeValue(ref Forward);
        serializer.SerializeValue(ref Missed);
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
/// </summary>
public sealed class ArrowPath
{
    private const float k_SampleStep = 0.02f;

    private Vector3 m_Origin;
    private Vector3 m_Velocity;
    private Vector3 m_Gravity;
    private float[] m_Length = new float[256];
    private int m_Count;

    public float TotalLength { get; private set; }

    public void Build(Vector3 origin, Vector3 velocity, float gravityMul, float horizon)
    {
        m_Origin = origin;
        m_Velocity = velocity;
        m_Gravity = Physics.gravity * gravityMul;

        m_Count = Mathf.Max(2, Mathf.CeilToInt(horizon / k_SampleStep) + 1);
        if (m_Length.Length < m_Count) m_Length = new float[m_Count];

        Vector3 previous = origin;
        m_Length[0] = 0f;
        for (int i = 1; i < m_Count; i++)
        {
            Vector3 point = PointAtTime(i * k_SampleStep);
            m_Length[i] = m_Length[i - 1] + Vector3.Distance(previous, point);
            previous = point;
        }
        TotalLength = m_Length[m_Count - 1];
    }

    public Vector3 PositionAt(float distance) => PointAtTime(TimeAt(distance));

    public void Evaluate(float distance, out Vector3 position, out Vector3 forward)
    {
        float time = TimeAt(distance);
        position = PointAtTime(time);
        forward = m_Velocity + m_Gravity * time;
        forward = forward.sqrMagnitude > 1e-8f ? forward.normalized : Vector3.forward;
    }

    private Vector3 PointAtTime(float time) => m_Origin + m_Velocity * time + 0.5f * time * time * m_Gravity;

    private float TimeAt(float distance)
    {
        if (distance <= 0f) return 0f;
        if (distance >= TotalLength) return (m_Count - 1) * k_SampleStep;

        int low = 0;
        int high = m_Count - 1;
        while (high - low > 1)
        {
            int mid = (low + high) >> 1;
            if (m_Length[mid] <= distance) low = mid;
            else high = mid;
        }

        float span = m_Length[high] - m_Length[low];
        float fraction = span > 1e-8f ? (distance - m_Length[low]) / span : 0f;
        return (low + fraction) * k_SampleStep;
    }
}
