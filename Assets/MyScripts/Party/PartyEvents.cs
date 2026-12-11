using System;
using UnityEngine;

/// <summary>
/// Things that happen in a match, for whatever wants to follow them (the practice tutorial, for now).
/// Raised on the server, except <see cref="LocalShot"/>, which the peer of the person who fired raises.
/// </summary>
public static class PartyEvents
{
    /// <summary>Victim, attacker (<see cref="NoOne"/> when none), health taken, killed, what did it.</summary>
    public static event Action<ulong, ulong, float, bool, DamageCause> Damaged;

    /// <summary>Who popped a balloon that held a power-up.</summary>
    public static event Action<ulong> BalloonPopped;

    /// <summary>Who shot a trap's rope and set it off.</summary>
    public static event Action<ulong> TrapSprung;

    /// <summary>Who set off a barrel (<see cref="NoOne"/> when nobody did).</summary>
    public static event Action<ulong> BarrelExploded;

    /// <summary>The person on this peer let an arrow go: true for a straight shot, false for an arc.</summary>
    public static event Action<bool> LocalShot;

    /// <summary>The person on this peer let go at just the right moment: a perfect release, from the bow at this point.</summary>
    public static event Action<Vector3> LocalPerfect;

    public const ulong NoOne = ulong.MaxValue;

    public static void RaiseDamaged(ulong victim, ulong attacker, float dealt, bool killed, DamageCause cause) => Damaged?.Invoke(victim, attacker, dealt, killed, cause);
    public static void RaiseBalloonPopped(ulong shooter) => BalloonPopped?.Invoke(shooter);
    public static void RaiseTrapSprung(ulong by) => TrapSprung?.Invoke(by);
    public static void RaiseBarrelExploded(ulong by) => BarrelExploded?.Invoke(by);
    public static void RaiseLocalShot(bool straight) => LocalShot?.Invoke(straight);
    public static void RaiseLocalPerfect(Vector3 bow) => LocalPerfect?.Invoke(bow);

    // Play mode starts without a domain reload in this project: listeners from the last session must go.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset()
    {
        Damaged = null;
        BalloonPopped = null;
        TrapSprung = null;
        BarrelExploded = null;
        LocalShot = null;
        LocalPerfect = null;
    }
}
