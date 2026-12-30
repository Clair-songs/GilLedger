using System;

namespace GilLedger.Core;

/// <summary>
/// GatherBuddy Reborn handing in the collectables in your bags by itself while a run gathers (its "Auto turn in
/// collectables" setting, off unless turned on, once enough have piled up). What it hands in is gone from your bags, so a
/// run that gets collectables would gather them over again. Pure, so it's tested.
/// </summary>
public static class HandIn
{
    /// <summary>Whether that's what it says it's doing. (Its words: "Turning in collectables...".)</summary>
    public static bool Under(string? status) => status?.Contains("Turning in collectables", StringComparison.OrdinalIgnoreCase) == true;
}
