using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Everything a player can pick up.</summary>
public enum PowerUpType : byte
{
    None = 0,
    // Arrow modifiers: they stack and each comes with a number of shots.
    Volley = 1,     // 100 arrows in one bundle
    Triple = 2,     // three arrows in a fan
    Explosive = 3,  // blows up where it lands
    Fire = 4,       // sets players and ground alight
    Ice = 5,        // slows whoever it touches
    Teleport = 6,   // the shooter lands where the arrow lands
    Giant = 7,      // huge, hits hard, knocks back
    Bounce = 8,     // ricochets off surfaces
    // Instant ones.
    Speed = 20,
    Shield = 21,
    Health = 22,
}

/// <summary>The arrow modifiers a shot carries. One bit per arrow power-up.</summary>
[Flags]
public enum ArrowMods : ushort
{
    None = 0,
    Volley = 1 << 0,
    Triple = 1 << 1,
    Explosive = 1 << 2,
    Fire = 1 << 3,
    Ice = 1 << 4,
    Teleport = 1 << 5,
    Giant = 1 << 6,
    Bounce = 1 << 7,
}

public readonly struct PowerUpInfo
{
    public readonly PowerUpType Type;
    public readonly string Name;        // shown in the HUD
    public readonly string Short;       // one or two letters for small icons
    public readonly string Description;
    public readonly Color Color;
    public readonly byte Charges;       // shots for arrow modifiers
    public readonly float Weight;       // how often it appears

    public PowerUpInfo(PowerUpType type, string name, string shortName, string description, Color color, byte charges, float weight)
    {
        Type = type;
        Name = name;
        Short = shortName;
        Description = description;
        Color = color;
        Charges = charges;
        Weight = weight;
    }

    public bool IsArrowMod => PowerUpCatalog.ToMod(Type) != ArrowMods.None;
}

public static class PowerUpCatalog
{
    public const float SpeedDuration = 8f;
    public const float SpeedMultiplier = 1.55f;
    public const float ShieldAmount = 75f;
    public const float HealthAmount = 50f;

    public static readonly PowerUpType[] ArrowTypes =
    {
        PowerUpType.Volley, PowerUpType.Triple, PowerUpType.Explosive, PowerUpType.Fire,
        PowerUpType.Ice, PowerUpType.Teleport, PowerUpType.Giant, PowerUpType.Bounce,
    };

    public static readonly PowerUpType[] All =
    {
        PowerUpType.Volley, PowerUpType.Triple, PowerUpType.Explosive, PowerUpType.Fire,
        PowerUpType.Ice, PowerUpType.Teleport, PowerUpType.Giant, PowerUpType.Bounce,
        PowerUpType.Speed, PowerUpType.Shield, PowerUpType.Health,
    };

    public static PowerUpInfo Get(PowerUpType type)
    {
        switch (type)
        {
            case PowerUpType.Volley: return new PowerUpInfo(type, Loc.T("ARROW RAIN"), "100", Loc.T("100 arrows in one shot"), new Color(1f, 0.84f, 0.2f), 1, 0.5f);
            case PowerUpType.Triple: return new PowerUpInfo(type, Loc.T("TRIPLE SHOT"), "x3", Loc.T("3 arrows in a fan"), new Color(0.95f, 0.95f, 0.95f), 6, 1.4f);
            case PowerUpType.Explosive: return new PowerUpInfo(type, Loc.T("EXPLOSIVE ARROW"), "B", Loc.T("Explodes where it lands"), new Color(1f, 0.25f, 0.15f), 3, 1.2f);
            case PowerUpType.Fire: return new PowerUpInfo(type, Loc.T("FIRE ARROW"), "A", Loc.T("Sets everyone around where it lands on fire"), new Color(1f, 0.55f, 0.1f), 4, 1.2f);
            case PowerUpType.Ice: return new PowerUpInfo(type, Loc.T("ICE ARROW"), "D", Loc.T("Freezes and slows everyone around where it lands"), new Color(0.4f, 0.85f, 1f), 4, 1.1f);
            case PowerUpType.Teleport: return new PowerUpInfo(type, Loc.T("TELEPORT ARROW"), "I", Loc.T("Teleports you where it lands"), new Color(0.75f, 0.35f, 1f), 2, 0.9f);
            case PowerUpType.Giant: return new PowerUpInfo(type, Loc.T("GIANT ARROW"), "G", Loc.T("Huge arrow; its landing knocks back everyone around"), new Color(0.55f, 1f, 0.35f), 3, 0.9f);
            case PowerUpType.Bounce: return new PowerUpInfo(type, Loc.T("BOUNCING ARROW"), "S", Loc.T("Bounces off walls 3 times"), new Color(0.2f, 1f, 0.8f), 4, 1f);
            case PowerUpType.Speed: return new PowerUpInfo(type, Loc.T("SPEED"), ">>", Loc.T("Run very fast for 8 seconds"), new Color(1f, 1f, 0.3f), 0, 1f);
            case PowerUpType.Shield: return new PowerUpInfo(type, Loc.T("SHIELD"), "K", Loc.T("Absorbs 75 damage"), new Color(0.35f, 0.6f, 1f), 0, 0.9f);
            case PowerUpType.Health: return new PowerUpInfo(type, Loc.T("HEALTH"), "+", Loc.T("Restores 50 health"), new Color(0.3f, 1f, 0.45f), 0, 1f);
            default: return new PowerUpInfo(PowerUpType.None, "", "", "", Color.white, 0, 0f);
        }
    }

    public static ArrowMods ToMod(PowerUpType type)
    {
        switch (type)
        {
            case PowerUpType.Volley: return ArrowMods.Volley;
            case PowerUpType.Triple: return ArrowMods.Triple;
            case PowerUpType.Explosive: return ArrowMods.Explosive;
            case PowerUpType.Fire: return ArrowMods.Fire;
            case PowerUpType.Ice: return ArrowMods.Ice;
            case PowerUpType.Teleport: return ArrowMods.Teleport;
            case PowerUpType.Giant: return ArrowMods.Giant;
            case PowerUpType.Bounce: return ArrowMods.Bounce;
            default: return ArrowMods.None;
        }
    }

    /// <summary>A weighted pick; the caller supplies the random number so the server decides alone.</summary>
    public static PowerUpType Pick(float random01, bool allowRare = true)
    {
        float total = 0f;
        foreach (var type in All)
        {
            if (!allowRare && type == PowerUpType.Volley) continue;
            total += Get(type).Weight;
        }

        float roll = random01 * total;
        foreach (var type in All)
        {
            if (!allowRare && type == PowerUpType.Volley) continue;
            roll -= Get(type).Weight;
            if (roll <= 0f) return type;
        }
        return PowerUpType.Triple;
    }

    /// <summary>
    /// How big a balloon holding this is: the rarer the power-up, the smaller (and harder to hit) its balloon.
    /// </summary>
    public static float BalloonSize(PowerUpType type)
    {
        switch (type)
        {
            case PowerUpType.Volley: return 0.6f;
            case PowerUpType.Giant:
            case PowerUpType.Explosive:
            case PowerUpType.Teleport: return 0.8f;
            default: return 1f;
        }
    }

    /// <summary>How much faster than usual a drifting balloon holding this flies: the smaller, the faster.</summary>
    public static float BalloonPace(PowerUpType type) => Mathf.Lerp(1.7f, 1f, Mathf.InverseLerp(0.6f, 1f, BalloonSize(type)));

    /// <summary>The colour an arrow and its trail take for the strongest modifier it carries.</summary>
    public static Color TrailColor(ArrowMods mods)
    {
        if ((mods & ArrowMods.Explosive) != 0) return Get(PowerUpType.Explosive).Color;
        if ((mods & ArrowMods.Fire) != 0) return Get(PowerUpType.Fire).Color;
        if ((mods & ArrowMods.Ice) != 0) return Get(PowerUpType.Ice).Color;
        if ((mods & ArrowMods.Teleport) != 0) return Get(PowerUpType.Teleport).Color;
        if ((mods & ArrowMods.Bounce) != 0) return Get(PowerUpType.Bounce).Color;
        if ((mods & ArrowMods.Giant) != 0) return Get(PowerUpType.Giant).Color;
        if ((mods & ArrowMods.Volley) != 0) return Get(PowerUpType.Volley).Color;
        return Color.white;
    }
}

/// <summary>How a player was hurt, for kill credit and the kill feed.</summary>
public enum DamageCause : byte
{
    Arrow = 0,
    Headshot = 1,
    Explosion = 2,
    Fire = 3,
    Crush = 4,
    Fall = 5,
    Barrel = 6,
    Ice = 7,      // an ice arrow's frost around where it lands
    Slam = 8,     // a giant arrow's landing
}

public struct DamageInfo
{
    public float Amount;
    public Vector3 Point;
    public Vector3 Push;         // knockback velocity for the victim, metres per second
    public ulong Attacker;
    public bool HasAttacker;
    public DamageCause Cause;
    public ShotFlags Flags;      // what made an arrow's hit special (a perfect release, a long shot), for the shooter's screen

    public static DamageInfo From(ulong attacker, float amount, Vector3 point, DamageCause cause)
    {
        return new DamageInfo { Amount = amount, Point = point, Attacker = attacker, HasAttacker = true, Cause = cause };
    }
}

/// <summary>Something that reacts when a server arrow touches it.</summary>
public interface IArrowTarget
{
    /// <summary>Called on the server only.</summary>
    ArrowTargetResponse ServerOnArrowHit(in ArrowTargetHit hit);
}

public enum ArrowTargetResponse : byte
{
    Stick,        // the arrow ends here as usual
    PassThrough,  // the arrow carries on (balloons, ropes)
    Vanish,       // the arrow ends here and disappears (the thing blew up)
}

public struct ArrowTargetHit
{
    public Collider Collider; // the one the arrow struck, for a target with parts that react differently
    public ulong Shooter;
    public Vector3 Point;
    public Vector3 Direction;
    public ArrowMods Mods;
}

/// <summary>
/// Something a player's bow locks onto when the shot is drawn close to it: a power-up balloon or a trap's rope.
/// Never a person: shooting people is left to the player's own aim. Listed in <see cref="AimAssistTargets.All"/>.
/// </summary>
public interface IAimAssistTarget
{
    /// <summary>True while it is worth a shot (the balloon holds something, the trap is armed).</summary>
    bool AssistReady { get; }
    /// <summary>Where to send the arrow: the middle of the balloon, of the rope.</summary>
    Vector3 AimPoint { get; }
    /// <summary>How fast that point moves, to lead the shot.</summary>
    Vector3 Velocity { get; }
    Transform transform { get; }
}

public static class AimAssistTargets
{
    public static readonly List<IAimAssistTarget> All = new List<IAimAssistTarget>();
}

/// <summary>
/// A balloon holding a power-up for whoever shoots it (<see cref="PowerUpBalloon"/> drifting, <see cref="PowerUpPad"/>
/// tied down). Bots and the tutorial find them through <see cref="All"/>.
/// </summary>
public interface IPowerUpTarget : IAimAssistTarget
{
    PowerUpType Content { get; }
}

public static class PowerUpTargets
{
    public static readonly List<IPowerUpTarget> All = new List<IPowerUpTarget>();
}

/// <summary>Something that reacts to an explosion (barrels).</summary>
public interface IExplosionReactive
{
    /// <summary>Called on the server only.</summary>
    void ServerOnExplosion(Vector3 center, float radius, ulong attacker, bool hasAttacker);
}

/// <summary>Something that catches fire (barrels).</summary>
public interface IFlammable
{
    void ServerIgnite(ulong attacker);
}
