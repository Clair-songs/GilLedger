using System;
using System.Numerics;

namespace GilLedger.Core;

/// <summary>What's tried next for a walk that has a way but isn't moving along it.</summary>
public enum UnstuckMove
{
    /// <summary>A jump and a few steps aside, then on again.</summary>
    Aside,

    /// <summary>Back to the zone's aetheryte, to start the walk afresh.</summary>
    Teleport,
    GiveUp,
}

/// <summary>
/// Getting a stuck walk going again: three steps aside (one way, the other, back), then a teleport to the zone's
/// aetheryte, once, then the same again before giving up. Pure, so it's tested.
/// </summary>
public static class Unstuck
{
    /// <summary>Steps aside before anything more.</summary>
    public const int Asides = 3;

    /// <summary>How far a step aside goes, in yalms.</summary>
    public const float AsideYalms = 4f;

    /// <summary>Stuck again farther than this from the last place is another place: counted from one again.</summary>
    public const float SamePlace = 10f;

    /// <param name="times">Times stuck here, this one included.</param>
    /// <param name="canTeleport">An aetheryte to go back to, and not gone back to yet.</param>
    public static UnstuckMove Next(int times, bool canTeleport) =>
        times <= Asides ? UnstuckMove.Aside : canTeleport ? UnstuckMove.Teleport : UnstuckMove.GiveUp;

    /// <summary>Where the step aside goes, at your height: a little back and to one side of the way on, then the other, then straight back.</summary>
    /// <param name="times">Times stuck here, this one included (<see cref="Asides"/> at most).</param>
    public static Vector3 Spot(Vector3 me, Vector3 to, int times)
    {
        var on = new Vector2(to.X - me.X, to.Z - me.Z);
        on = on.LengthSquared() < 0.01f ? Vector2.UnitY : Vector2.Normalize(on);
        var turn = (times switch { 1 => 110f, 2 => -110f, _ => 180f }) * MathF.PI / 180f;
        var (sin, cos) = MathF.SinCos(turn);
        return new Vector3(me.X + (on.X * cos - on.Y * sin) * AsideYalms, me.Y, me.Z + (on.X * sin + on.Y * cos) * AsideYalms);
    }
}
