using UnityEngine;

/// <summary>
/// Put on a collider that arrows fly through: balloons, ropes, flames. Arrows never stop on it.
/// The server's arrow tells the <see cref="IArrowTarget"/> it belongs to that it was struck, and an
/// <see cref="IArrowModifierZone"/> changes the arrow on every peer (a brazier lights it).
/// Blasts and fire that reach the collider are passed on to the same owner.
/// </summary>
public class ArrowPassThrough : MonoBehaviour, IExplosionReactive, IFlammable
{
    public IArrowTarget Target { get; private set; }
    public IArrowModifierZone Zone { get; private set; }

    private void Awake()
    {
        if (Target == null) Target = GetComponentInParent<IArrowTarget>();
        if (Zone == null) Zone = GetComponentInParent<IArrowModifierZone>();
    }

    /// <summary>For a collider that does not sit under what it belongs to (a rope hanging from a frame).</summary>
    public void SetOwner(IArrowTarget target, IArrowModifierZone zone = null)
    {
        Target = target;
        Zone = zone;
    }

    public void ServerOnExplosion(Vector3 center, float radius, ulong attacker, bool hasAttacker)
    {
        if (Target is IExplosionReactive reactive) reactive.ServerOnExplosion(center, radius, attacker, hasAttacker);
    }

    public void ServerIgnite(ulong attacker)
    {
        if (Target is IFlammable flammable) flammable.ServerIgnite(attacker);
    }
}

/// <summary>A place that gives arrows flying through it a power-up, the same on every peer.</summary>
public interface IArrowModifierZone
{
    ArrowMods Adds { get; }
}
