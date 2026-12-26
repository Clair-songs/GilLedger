using GilLedger.Core;
using GilLedger.Session;
using Dalamud.Plugin.Ipc;

namespace GilLedger.Ipc;

/// <summary>
/// Lifestream (NightmareXIV/Lifestream), through its IPC: teleporting, a city's aethernet, a residential
/// district's ward, visiting another world on your data center (Decorium's plugin's wrapper).
/// Every call is wrapped (<see cref="IpcGuard"/>). Framework thread.
/// </summary>
/// <remarks>
/// Verified in Lifestream's source (<c>Lifestream/IPC/IPCProvider.cs</c>, commit b363201, 16 Oct 2026;
/// ECommons' EzIPC, each published as "Lifestream.Name"): <c>ExecuteCommand</c> (string) (line 35),
/// <c>GoToHousingAddress</c> (AddressBookEntryTuple) (line 59), <c>IsBusy</c> → bool (line 65),
/// <c>Abort</c> (line 71), <c>CanVisitSameDC</c> (string) → bool (line 78), <c>ChangeWorld</c> (string) →
/// bool (line 102), <c>AethernetTeleportById</c> (uint, an Aetheryte row) → bool (line 167), <c>Teleport</c> (uint aetheryte,
/// byte subIndex) → bool (line 241).
/// </remarks>
public sealed class Lifestream
{
    public const string InternalName = "Lifestream";

    private readonly IpcGuard guard = Plugins.Guard(HelperNames.Lifestream);
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<object> abort;
    private readonly ICallGateSubscriber<uint, byte, bool> teleport;
    private readonly ICallGateSubscriber<uint, bool> aethernet;
    private readonly ICallGateSubscriber<string, bool> changeWorld;
    private readonly ICallGateSubscriber<string, bool> canVisitSameDc;
    private readonly ICallGateSubscriber<string, object> executeCommand;
    private readonly ICallGateSubscriber<(string Name, int World, int City, int Ward, int PropertyType, int Plot, int Apartment, bool ApartmentSubdivision, bool AliasEnabled, string Alias), object> goToAddress;

    public Lifestream()
    {
        var pi = Services.PluginInterface;
        isBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        abort = pi.GetIpcSubscriber<object>("Lifestream.Abort");
        teleport = pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport");
        aethernet = pi.GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportById");
        changeWorld = pi.GetIpcSubscriber<string, bool>("Lifestream.ChangeWorld");
        canVisitSameDc = pi.GetIpcSubscriber<string, bool>("Lifestream.CanVisitSameDC");
        executeCommand = pi.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
        goToAddress = pi.GetIpcSubscriber<(string Name, int World, int City, int Ward, int PropertyType, int Plot, int Apartment, bool ApartmentSubdivision, bool AliasEnabled, string Alias), object>(
            "Lifestream.GoToHousingAddress");
    }

    public static string Calls => "Teleport · AethernetTeleportById · ChangeWorld · GoToHousingAddress · IsBusy · Abort";

    public bool Installed => Plugins.Loaded(InternalName);

    /// <summary>Missing, turned off, held back for an update, or running.</summary>
    public HelperState State => Plugins.State(InternalName);

    public string? Version => Plugins.Version(InternalName);

    /// <summary>Travelling. (When it doesn't answer: not busy, so the run's own timeouts decide.)</summary>
    public bool Busy => guard.Call("IsBusy", () => isBusy.InvokeFunc(), false);

    /// <summary>Stops whatever it's doing (safe to call whenever).</summary>
    public void Abort() => guard.Do("Abort", () => abort.InvokeAction());

    /// <summary>Teleports to an aetheryte. False when Lifestream wouldn't.</summary>
    public bool Teleport(uint aetheryte) => guard.Call("Teleport", () => teleport.InvokeFunc(aetheryte, 0), false);

    /// <summary>
    /// By the aethernet of the city you're in to one of its stops (its Aetheryte row), from beside a shard or within 30 yalms
    /// of the city's aetheryte (walked up to by Lifestream). False when Lifestream wouldn't; true says only that it'll try.
    /// </summary>
    public bool Aethernet(uint stop) => guard.Call("AethernetTeleportById", () => aethernet.InvokeFunc(stop), false);

    // The "/li" command is the way only when the IPC call isn't there at all (an older Lifestream): a call
    // that answers false said no (Lifestream busy, or a place it can't go), and the command would go anyway.

    /// <summary>
    /// A world visit (or back to your home world). Lifestream's <c>ChangeWorld</c> crosses to another data
    /// center too when the world is in one, so callers check <see cref="CanVisit"/> (the same data center) first.
    /// </summary>
    public bool ChangeWorld(string world) =>
        guard.Call<bool?>("ChangeWorld", () => changeWorld.InvokeFunc(world), null) ?? Command(world);

    /// <summary>Whether a world can be visited from here (null when Lifestream doesn't say).</summary>
    public bool? CanVisit(string world) => guard.Call<bool?>("CanVisitSameDC", () => canVisitSameDc.InvokeFunc(world), null);

    /// <summary>
    /// To ward 1 of a residential district: the city's aetheryte, then its Residential District Aethernet.
    /// <paramref name="cityAetheryte"/> is the district's city's aetheryte row (Lifestream's ResidentialAetheryteKind).
    /// </summary>
    public bool GoToWard(uint world, uint cityAetheryte) =>
        guard.Do("GoToHousingAddress", () => goToAddress.InvokeAction((string.Empty, (int)world, (int)cityAetheryte, 1, 0, 1, 1, false, false, string.Empty)));

    /// <summary>"/li" and the text, as typed. False when it couldn't be sent.</summary>
    public bool Command(string text) => guard.Do("ExecuteCommand", () => executeCommand.InvokeAction(text));

    public (int Answered, int Asked) Probe()
    {
        guard.Reset();
        return (guard.Call<bool?>("IsBusy", () => isBusy.InvokeFunc(), null) != null ? 1 : 0, 1);
    }
}
