using System;
using System.Collections.Generic;
using System.Numerics;

namespace GilLedger.Core;

/// <summary>A stop of a city's aethernet: its aetheryte (<paramref name="Main"/>) or one of the shards. <paramref name="Id"/> is its Aetheryte row.</summary>
public readonly record struct AethernetStop(uint Id, string Name, Vector3 At, bool Main);

/// <summary>Whether a city's aethernet gets you somewhere sooner than walking. Pure, so it's tested.</summary>
public static class Aethernet
{
    /// <summary>The walk it must save, in yalms: about what's walked in the time the aethernet itself takes.</summary>
    public const float WorthIt = 60f;

    /// <summary>
    /// From which stop to which, and the walk left with it (to the first and from the second), or null when walking is as good.
    /// Straight distances: the real walk is longer, with or without it.
    /// </summary>
    public static (AethernetStop From, AethernetStop To, float Walk)? Way(Vector3 me, Vector3 to, IReadOnlyList<AethernetStop> stops)
    {
        if (Nearest(me, stops) is not { } from || Nearest(to, stops) is not { } off || from.Id == off.Id) return null;
        var walk = Vector3.Distance(me, from.At) + Vector3.Distance(off.At, to);
        return Vector3.Distance(me, to) - walk >= WorthIt ? (from, off, walk) : null;
    }

    private static AethernetStop? Nearest(Vector3 p, IReadOnlyList<AethernetStop> stops)
    {
        AethernetStop? best = null;
        foreach (var s in stops)
            if (best is not { } b || Vector3.DistanceSquared(p, s.At) < Vector3.DistanceSquared(p, b.At)) best = s;
        return best;
    }
}

/// <summary>Tells a trip that never started from one whose loading screen is still to come: idle for a while on end, not since it was asked for.</summary>
public sealed class TripWatch
{
    public static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(6);
    private DateTime? idleSince;

    /// <param name="busy">On the way: the helper at work, or you not standing still.</param>
    public bool GaveUp(bool busy, DateTime now)
    {
        if (busy) idleSince = null;
        else idleSince ??= now;
        return idleSince is { } since && now - since >= IdleFor;
    }
}
