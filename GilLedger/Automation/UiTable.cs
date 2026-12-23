using GilLedger.Core;

namespace GilLedger.Automation;

/// <summary>
/// The game's general windows and clicks a run uses (the item menu, the yes/no box, the bags), with
/// where each came from: Decorium's plugin's table, whose values were seen working in the game
/// (its recordings 1 and 4, English client, patch 7.5, October 2026).
/// </summary>
public static class UiTable
{
    /// <summary>The menu that opens on an item. [Decorium: Recording 1; ECommons]</summary>
    public const string ContextMenu = "ContextMenu";

    /// <summary>The game's yes/no box. [ECommons]</summary>
    public const string YesNo = "SelectYesno";

    /// <summary>A gathering node's windows (normal, and collectables): while one is open you're "gathering", and the game takes no gear change or craft.</summary>
    public static readonly string[] GatheringWindows = { "Gathering", "GatheringMasterpiece" };

    /// <summary>The crafting log (and Cosmic Exploration's): while one is open after a craft you're "preparing to craft", and the game takes no teleport or gear change. [Artisan: PreCrafting.TaskExitCraft]</summary>
    public static readonly string[] CraftingLogs = { "RecipeNote", "WKSRecipeNotebook" };

    /// <summary>The bag windows, whichever layout you use; an item menu is opened "from" the open one.</summary>
    public static readonly string[] BagWindows = { "Inventory", "InventoryLarge", "InventoryExpansion" };

    /// <summary>Choose an item menu's entry. [Decorium: Recordings 1 and 2]</summary>
    public static readonly UiCall MenuChoose = new(ContextMenu, "i:0 i:{entry} u:0 empty empty", true, "Decorium, Recording 1");

    /// <summary>Close an item menu without choosing. [Decorium: Recording 4]</summary>
    public static readonly UiCall MenuCancel = new(ContextMenu, "i:0 i:-1 u:0 empty empty", true, "Decorium, Recording 4");

    /// <summary>Press Yes. [ECommons; Decorium: Recording 4]</summary>
    public static readonly UiCall YesNoYes = new(YesNo, "i:0", true, "Decorium, Recording 4");
}
