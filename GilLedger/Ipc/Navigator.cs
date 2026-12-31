using System.Collections.Generic;
using System.Numerics;
using GilLedger.Core;
using GilLedger.Session;
using Dalamud.Plugin.Ipc;

namespace GilLedger.Ipc;

/// <summary>
/// Walking to a spot in the zone you're in (Decorium's plugin's wrapper), with MappingTheRealm
/// (PunishXIV/MappingTheRealm), or with vnavmesh (awgil/ffxiv_navmesh), which it replaced, where that's still on
/// (<see cref="WalkWith"/>). Every call is wrapped (<see cref="IpcGuard"/>). Framework thread.
/// </summary>
/// <remarks>
/// MappingTheRealm answers vnavmesh's own names while vnavmesh is off or not there (its
/// <c>Compatibility/LegacyNavigationIpc.cs</c>, 2.0.0.7, December 2026), all of those below but
/// <c>Nav.PathfindCancelAll</c> (its <c>Path.Stop</c> cancels a path being worked out too) and
/// <c>Path.GetMovementAllowed</c> and <c>SetMovementAllowed</c>. It turns a walk down while it's taking you
/// somewhere itself: its own <c>MappingTheRealm.IsPathing</c> → bool says so.
/// Verified in vnavmesh's source (<c>vnavmesh/IPCProvider.cs</c>, commit 6fc8072, 31 Aug 2026; each name
/// prefixed "vnavmesh."): <c>Nav.IsReady</c> → bool (line 17), <c>Nav.PathfindCancelAll</c> (line 25; it
/// reloads the mesh, so it's only called while a path is being worked out),
/// <c>SimpleMove.PathfindInProgress</c> → bool (line 55), <c>Path.IsRunning</c> → bool (line 43),
/// <c>Path.Stop</c> (line 42). Checked again on master in November 2026 (lines unchanged), with
/// <c>SimpleMove.PathfindAndMoveCloseTo</c> (Vector3, bool fly, float range) → bool (line 54) and
/// <c>Query.Mesh.NearestPointReachable</c> (Vector3, float halfExtentXZ, float halfExtentY) → Vector3? (line 37),
/// for an NPC behind a counter (as Decorium's plugin 1.0.4). For a walk that's stuck (December 2026):
/// <c>Path.GetMovementAllowed</c> → bool, <c>Path.SetMovementAllowed</c> (bool), <c>Path.ListWaypoints</c> → List of Vector3.
/// </remarks>
public sealed class Navigator
{
    private readonly IpcGuard guard = Plugins.Guard("The walking plugin");
    private readonly ICallGateSubscriber<bool> isReady;
    private readonly ICallGateSubscriber<bool> pathfindInProgress;
    private readonly ICallGateSubscriber<bool> isRunning;
    private readonly ICallGateSubscriber<object> stop;
    private readonly ICallGateSubscriber<object> cancelPathfinds;
    private readonly ICallGateSubscriber<Vector3, bool, float, bool> pathfindAndMoveCloseTo;
    private readonly ICallGateSubscriber<Vector3, float, float, Vector3?> nearestReachable;
    private readonly ICallGateSubscriber<bool> movementAllowed;
    private readonly ICallGateSubscriber<bool, object> allowMovement;
    private readonly ICallGateSubscriber<List<Vector3>> waypoints;
    private readonly ICallGateSubscriber<bool> isPathing;

    public Navigator()
    {
        var pi = Services.PluginInterface;
        isReady = pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady");
        pathfindInProgress = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
        isRunning = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
        stop = pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop");
        cancelPathfinds = pi.GetIpcSubscriber<object>("vnavmesh.Nav.PathfindCancelAll");
        pathfindAndMoveCloseTo = pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo");
        nearestReachable = pi.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPointReachable");
        movementAllowed = pi.GetIpcSubscriber<bool>("vnavmesh.Path.GetMovementAllowed");
        allowMovement = pi.GetIpcSubscriber<bool, object>("vnavmesh.Path.SetMovementAllowed");
        waypoints = pi.GetIpcSubscriber<List<Vector3>>("vnavmesh.Path.ListWaypoints");
        isPathing = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing");
    }

    public static string Calls => "vnavmesh's names, which MappingTheRealm answers: Nav.IsReady · SimpleMove.PathfindAndMoveCloseTo · SimpleMove.PathfindInProgress · Query.Mesh.NearestPointReachable · Path.IsRunning · Path.Stop · Path.GetMovementAllowed · Path.SetMovementAllowed · Path.ListWaypoints; MappingTheRealm.IsPathing";

    /// <summary>The one that walks now, or the one to get: its internal name, which is its name too.</summary>
    public string Name => Now.Name;

    /// <summary>Missing, turned off, held back for an update, or running.</summary>
    public HelperState State => Now.State;

    public bool Installed => State == HelperState.Running;

    public string? Version => Plugins.Version(Name);

    /// <summary>MappingTheRealm is taking you somewhere (you or another plugin asked it): it walks nowhere for the run meanwhile.</summary>
    public bool Elsewhere => ByMapping && guard.Call("MappingTheRealm.IsPathing", () => isPathing.InvokeFunc(), false);

    private static (string Name, HelperState State) Now =>
        WalkWith.Pick(Plugins.State(HelperNames.MappingTheRealm), Plugins.State(HelperNames.Vnavmesh));

    private bool ByMapping => Name == HelperNames.MappingTheRealm;

    /// <summary>The mesh for this zone is built.</summary>
    public bool Ready => guard.Call("Nav.IsReady", () => isReady.InvokeFunc(), false);

    /// <summary>
    /// Starts walking until within <paramref name="range"/> yalms of a spot: the path ends as soon as it's that
    /// close, so a spot behind a counter is walked up to from the front. False when it couldn't start.
    /// </summary>
    public bool MoveCloseTo(Vector3 to, float range)
    {
        // A walk still going is stopped first, so two never race.
        if (Walking) Stop();
        return guard.Call("SimpleMove.PathfindAndMoveCloseTo", () => pathfindAndMoveCloseTo.InvokeFunc(to, false, range), false);
    }

    /// <summary>
    /// The nearest point of the floor you can reach to a spot (within <paramref name="acrossXZ"/> yalms across
    /// and <paramref name="acrossY"/> up or down), or null: for an NPC behind a counter, the floor in front of it.
    /// </summary>
    public Vector3? NearestReachable(Vector3 to, float acrossXZ, float acrossY) =>
        guard.Call("Query.Mesh.NearestPointReachable", () => nearestReachable.InvokeFunc(to, acrossXZ, acrossY), null);

    /// <summary>Working out a path (it starts walking once found).</summary>
    public bool Pathfinding => guard.Call("SimpleMove.PathfindInProgress", () => pathfindInProgress.InvokeFunc(), false);

    /// <summary>Walking a path found (not still working one out).</summary>
    public bool Walking => guard.Call("Path.IsRunning", () => isRunning.InvokeFunc(), false);

    /// <summary>Finding a path or walking one.</summary>
    public bool Busy => Pathfinding || Walking;

    /// <summary>Another plugin has it hold still: it says it's walking, and doesn't move you (vnavmesh only).</summary>
    public bool Held => !ByMapping && !guard.Call("Path.GetMovementAllowed", () => movementAllowed.InvokeFunc(), true);

    /// <summary>Lets it move you again (<see cref="Held"/>).</summary>
    public void LetGo() => guard.Do("Path.SetMovementAllowed", () => allowMovement.InvokeAction(true));

    /// <summary>The points still ahead on the path it's walking.</summary>
    public List<Vector3> Ahead => guard.Call("Path.ListWaypoints", () => waypoints.InvokeFunc(), new List<Vector3>());

    /// <summary>Stops walking (safe to call whenever: nothing happens when it isn't).</summary>
    public void Stop()
    {
        // A path still being worked out starts walking once it's found: cancelled too (MappingTheRealm's stop does both).
        if (!ByMapping && Pathfinding) guard.Do("Nav.PathfindCancelAll", () => cancelPathfinds.InvokeAction());
        guard.Do("Path.Stop", () => stop.InvokeAction());
    }

    public (int Answered, int Asked) Probe()
    {
        guard.Reset();
        var answered = 0;
        if (guard.Call<bool?>("Nav.IsReady", () => isReady.InvokeFunc(), null) != null) answered++;
        if (guard.Call<bool?>("Path.IsRunning", () => isRunning.InvokeFunc(), null) != null) answered++;
        return (answered, 2);
    }
}
