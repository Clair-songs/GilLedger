using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GilLedger.Automation;
using GilLedger.Core;
using Lumina.Excel.Sheets;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace GilLedger.Game;

/// <summary>
/// What a run reads and does in the game beyond windows: your bags and gil, stack sizes, worlds,
/// aetherytes, the objects around you, talking to one, the retainers' bags, the board's listings, and
/// whether it's safe to carry on (Decorium's plugin's ErrandGame). Framework thread only.
/// </summary>
public static unsafe class InGame
{
    /// <summary>
    /// A retainer's seven bag pages and its crystals: where a withdraw line's item is looked for. (A crystal's
    /// "Retrieve from Retainer" may ask how many: the run then pauses for you to take them by hand.)
    /// </summary>
    public static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerCrystals,
    };

    /// <summary>Shards, crystals and clusters (items 2–19): they go to the crystal bag, taking no bag slot.</summary>
    public static bool IsCrystal(uint itemId) => Crystals.Is(itemId);

    /// <summary>Limsa Lominsa Lower Decks: its aetheryte stands above Hawkers' Alley, where the market boards and summoning bells are.</summary>
    public const uint HubTerritory = 129;

    public const string HubName = "Limsa Lominsa Lower Decks";

    /// <summary>Ul'dah - Steps of Nald: its aetheryte stands by the Sapphire Avenue Exchange's market boards and summoning bells.</summary>
    public const uint UldahTerritory = 130;

    /// <summary>Ul'dah - Steps of Thal: the Sapphire Avenue Exchange, its market boards and bells (an aethernet hop from the aetheryte).</summary>
    public const uint UldahBoardTerritory = 131;

    /// <summary>Where a market city's boards and bells are (Limsa's Hawkers' Alley, Ul'dah's Sapphire Avenue).</summary>
    public static bool AtABoardCity => Territory is HubTerritory or UldahBoardTerritory;

    /// <summary>At a city aetheryte a world visit leaves from (Limsa's, Ul'dah's).</summary>
    public static bool AtAWorldVisitAetheryte => Territory is HubTerritory or UldahTerritory;

    /// <summary>Free slots in your four bags.</summary>
    public static int FreeSlots()
    {
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : (int)mgr->GetEmptySlotsInBag();
    }

    public static long Gil()
    {
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : mgr->GetGil();
    }

    /// <summary>How many of an item your bags hold (HQ and collectable copies too).</summary>
    public static int BagCount(uint itemId)
    {
        var mgr = InventoryManager.Instance();
        if (mgr == null) return 0;
        // Crystals live in their own bag: counted there (as the site counts a line's need, the crystal bag with the bags).
        if (IsCrystal(itemId)) return SlotCount(mgr, itemId, CrystalBag);
        // The game's own count leaves collectables out, so a Rarefied craft looked like none were made: counted
        // slot by slot, as what you hold is sent to the site.
        if (CanBeCollectable(itemId)) return SlotCount(mgr, itemId, Bags);
        return mgr->GetInventoryItemCount(itemId, false, false, false, 0) + mgr->GetInventoryItemCount(itemId, true, false, false, 0);
    }

    /// <summary>What you hold of an item to see a new one come: your bags, and for gear your Armoury Chest and what you wear (the game may put it there).</summary>
    public static int HeldCount(uint itemId) => BagCount(itemId) + StowedCount(itemId);

    /// <summary>How many of a piece of gear are in your Armoury Chest or worn (0 for anything else).</summary>
    public static int StowedCount(uint itemId)
    {
        var mgr = InventoryManager.Instance();
        return mgr == null || !IsGear(itemId) ? 0 : SlotCount(mgr, itemId, Armoury);
    }

    /// <summary>Your Armoury Chest can be counted (it's loaded with your character).</summary>
    public static bool ArmouryRead
    {
        get
        {
            var mgr = InventoryManager.Instance();
            var c = mgr == null ? null : mgr->GetInventoryContainer(InventoryType.ArmoryMainHand);
            return c != null && c->IsLoaded;
        }
    }

    private static readonly InventoryType[] Armoury =
    {
        InventoryType.EquippedItems, InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar, InventoryType.ArmoryNeck,
        InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    };

    private static readonly Dictionary<uint, bool> GearItems = new();

    /// <summary>Whether an item can be worn or wielded.</summary>
    public static bool IsGear(uint itemId)
    {
        if (GearItems.TryGetValue(itemId, out var gear)) return gear;
        gear = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && item.EquipSlotCategory.RowId != 0;
        GearItems[itemId] = gear;
        return gear;
    }

    private static readonly InventoryType[] CrystalBag = { InventoryType.Crystals };

    private static int SlotCount(InventoryManager* mgr, uint itemId, InventoryType[] places)
    {
        var n = 0;
        foreach (var place in places)
        {
            var c = mgr->GetInventoryContainer(place);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item != null && !item->IsEmpty() && item->GetBaseItemId() == itemId) n += (int)item->GetQuantity();
            }
        }
        return n;
    }

    private static readonly Dictionary<uint, bool> Collectables = new();

    /// <summary>Copies of it can be collectables (the Item sheet's IsCollectable): always for a Rarefied craft, by choice for some of what's gathered.</summary>
    public static bool CanBeCollectable(uint itemId)
    {
        if (Collectables.TryGetValue(itemId, out var can)) return can;
        can = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && (item.IsCollectable || item.AlwaysCollectable);
        Collectables[itemId] = can;
        return can;
    }

    /// <summary>How many normal-quality copies of an item your bags hold: what a bought one stacks onto.</summary>
    public static int NqCount(uint itemId)
    {
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : mgr->GetInventoryItemCount(itemId, false, false, false, 0);
    }

    private static readonly Dictionary<uint, int> Stacks = new();

    /// <summary>How many make a stack (the Item sheet's StackSize), 1 when not known.</summary>
    public static int StackSize(uint itemId)
    {
        if (Stacks.TryGetValue(itemId, out var n)) return n;
        n = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? (int)Math.Max(1, item.StackSize) : 1;
        Stacks[itemId] = n;
        return n;
    }

    private static readonly Dictionary<uint, (uint Item, int Amount)[]> Ingredients = new();

    /// <summary>What one synthesis of a recipe takes (crystals too), from the Recipe sheet; none when not known.</summary>
    public static IReadOnlyList<(uint Item, int Amount)> RecipeIngredients(uint recipeId)
    {
        if (Ingredients.TryGetValue(recipeId, out var list)) return list;
        list = Services.Data.GetExcelSheet<Recipe>().TryGetRow(recipeId, out var r)
            ? r.Ingredient.Zip(r.AmountIngredient).Where(x => x.First.RowId != 0 && x.Second > 0).Select(x => (x.First.RowId, (int)x.Second)).ToArray()
            : Array.Empty<(uint, int)>();
        Ingredients[recipeId] = list;
        return list;
    }

    /// <summary>A recipe's level, and whether it can be quick-synthesized.</summary>
    public static (int Level, bool CanQuick) RecipeInfo(uint recipeId) =>
        Services.Data.GetExcelSheet<Recipe>().TryGetRow(recipeId, out var r) ? (r.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0, r.CanQuickSynth) : (0, false);

    /// <summary>The market board sells it.</summary>
    public static bool OnBoard(uint itemId) =>
        Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var i) && i.ItemSearchCategory.RowId != 0;

    /// <summary>How many of a consumable your bags hold in the quality Artisan uses (it counts high and normal quality apart).</summary>
    public static int Held(Consumable c)
    {
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : mgr->GetInventoryItemCount(c.Item, c.Hq, false, false, 0);
    }

    /// <summary>Well Fed, Medicated, an engineering manual's effect, and the squadron manuals'.</summary>
    private const uint WellFed = 48, Medicated = 49, ManualEffect = 45;

    private static readonly uint[] SquadronEffects = { 1082, 1083, 1084, 1085 };

    /// <summary>How many seconds are left of a consumable's effect, 0 when it isn't up (another food's doesn't count; high quality does for normal), as Artisan judges it.</summary>
    public static double SecondsLeft(Consumable c)
    {
        if (Services.Objects.LocalPlayer is not { } me) return 0;
        double left = 0;
        foreach (var s in me.StatusList)
        {
            var it = c.Kind switch
            {
                ConsumableKind.Manual => s.StatusId == ManualEffect,
                ConsumableKind.SquadronManual => SquadronEffects.Contains(s.StatusId),
                _ => s.StatusId == (c.Kind == ConsumableKind.Food ? WellFed : Medicated) && Services.Data.GetExcelSheet<Item>().TryGetRow(c.Item, out var item)
                    && item.ItemAction.ValueNullable is { } a && (s.Param == a.DataHQ[1] + 10000 || (!c.Hq && s.Param == a.Data[1])),
            };
            if (it) left = Math.Max(left, Math.Abs(s.RemainingTime));
        }
        return left;
    }

    /// <summary>How many seconds one lasts: a food's or medicine's own (half an hour when not known), three hours for a manual.</summary>
    public static double SecondsOf(Consumable c)
    {
        if (c.Kind is ConsumableKind.Manual or ConsumableKind.SquadronManual) return 3 * 3600;
        var seconds = Services.Data.GetExcelSheet<Item>().TryGetRow(c.Item, out var item) && item.ItemAction.ValueNullable is { } a ? (c.Hq ? a.DataHQ[2] : a.Data[2]) : 0;
        return seconds > 0 ? seconds : 1800;
    }

    private static readonly Dictionary<uint, string> Names = new();

    /// <summary>An item's name in your client's language (any item, not only furnishings).</summary>
    public static string ItemName(uint itemId)
    {
        if (Names.TryGetValue(itemId, out var n)) return n;
        n = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? item.Name.ExtractText() : string.Empty;
        Names[itemId] = n;
        return n;
    }

    public static string CurrentWorld() => Services.PlayerState.IsLoaded ? Services.PlayerState.CurrentWorld.ValueNullable?.Name.ExtractText() ?? string.Empty : string.Empty;

    /// <summary>The world you're on now (its World row), or 0.</summary>
    public static uint CurrentWorldId() => Services.PlayerState.IsLoaded ? Services.PlayerState.CurrentWorld.RowId : 0;

    public static string HomeWorld() => Services.PlayerState.IsLoaded ? Services.PlayerState.HomeWorld.ValueNullable?.Name.ExtractText() ?? string.Empty : string.Empty;

    private static Dictionary<uint, uint>? aetherytes;

    /// <summary>The main aetheryte standing in a territory (one you teleport to), or 0 when it has none.</summary>
    public static uint AetheryteOf(uint territory)
    {
        if (aetherytes == null)
        {
            aetherytes = new Dictionary<uint, uint>();
            foreach (var a in Services.Data.GetExcelSheet<Aetheryte>())
                if (a.IsAetheryte && a.Territory.RowId != 0 && !aetherytes.ContainsKey(a.Territory.RowId))
                    aetherytes[a.Territory.RowId] = a.RowId;
        }
        return aetherytes.TryGetValue(territory, out var id) ? id : 0;
    }

    /// <summary>Whether the aetheryte is one you've attuned to (else the game won't teleport there).</summary>
    public static bool Attuned(uint aetheryte)
    {
        var ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance();
        return ui != null && ui->IsAetheryteUnlocked(aetheryte);
    }

    /// <summary>The game's questions before it sells you something you can't equip now, or ever (its Addon sheet, in your language).</summary>
    public static IReadOnlyList<string> CantEquipQuestions => cantEquip ??= new uint[] { 1939, 1962, 2436, 2437, 11502, 11503 }
        .Select(id => Services.Data.GetExcelSheet<Addon>().TryGetRow(id, out var row) ? row.Text.ExtractText() : string.Empty).Where(t => t.Length > 0).ToList();

    private static List<string>? cantEquip;

    /// <summary>Whether you've done a quest (a shop's own, say).</summary>
    public static bool QuestDone(uint quest) => QuestManager.IsQuestComplete(quest);

    public static uint Territory => Services.ClientState.TerritoryType;

    public static Vector3? Me => Services.Objects.LocalPlayer?.Position;

    public static float DistanceTo(Vector3 p) => Me is { } me ? Vector3.Distance(me, p) : float.MaxValue;

    /// <summary>Whether something in the game rules out carrying on, and what (null when nothing does).</summary>
    public static string? Blocked(bool travelling)
    {
        var c = Services.Condition;
        if (c[ConditionFlag.InCombat]) return "You're in combat.";
        if (c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]) return "You're in a duty.";
        if (GameUi.IsOpen("ContentsFinderConfirm")) return "A duty popped.";
        if (c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78] || c[ConditionFlag.OccupiedInCutSceneEvent]) return "A cutscene started.";
        if (c[ConditionFlag.LoggingOut]) return "You're logging out.";
        if (c[ConditionFlag.Unconscious]) return "You were knocked out.";
        if (!travelling && Loading) return "You changed zones when no travel was asked for.";
        return null;
    }

    /// <summary>At a gathering node (its window open, or a gathering action under way): no teleport, gear change or craft then.</summary>
    public static bool Gathering => Services.Condition[ConditionFlag.Gathering] || Services.Condition[ConditionFlag.ExecutingGatheringAction];

    /// <summary>At the crafting log after a craft ("preparing to craft"): no teleport or gear change until it's closed.</summary>
    public static bool PreparingToCraft => Services.Condition[ConditionFlag.PreparingToCraft];

    /// <summary>A craft is under way, or the crafting log still open after one.</summary>
    public static bool Crafting => PreparingToCraft || Services.Condition[ConditionFlag.Crafting] || Services.Condition[ConditionFlag.ExecutingCraftingAction];

    /// <summary>A loading screen: between zones, or taken across one by the aethernet.</summary>
    public static bool Loading => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];

    /// <summary>Between zones, teleporting, or casting (a teleport's cast).</summary>
    public static bool Moving => Loading
                                 || Services.Condition[ConditionFlag.Casting] || Services.Condition[ConditionFlag.Jumping61]
                                 || Services.Condition[ConditionFlag.WaitingToVisitOtherWorld];

    /// <summary>What the game is doing with you, for the log, in sentences: your spot, the conditions that are on, and the windows with the focus.</summary>
    public static string Doing()
    {
        var on = Enum.GetValues<ConditionFlag>().Distinct().Where(f => f is not (ConditionFlag.None or ConditionFlag.NormalConditions) && Services.Condition[f]).Select(f => f.ToString()).ToList();
        var at = Me is { } me ? $"You're at {me.X:0.0}, {me.Y:0.0}, {me.Z:0.0} in {ZoneName(Territory)}." : "You're not in the world.";
        var windows = GameUi.Focused();
        var busy = on.Count > 0 ? $"The game has you as: {string.Join(", ", on)}." : "The game isn't keeping you busy.";
        return $"{at} {busy}{(windows.Count > 0 ? $" Window in front: {string.Join(", ", windows)}." : string.Empty)}";
    }

    /// <summary>Standing still somewhere: logged in, not between zones, the player there.</summary>
    public static bool Settled => Services.ClientState.IsLoggedIn && Services.Objects.LocalPlayer != null && !Moving;

    // ---------------------------------------------------------------------------------------------
    // Objects around you.

    private static readonly Dictionary<uint, string> ObjectNames = new();

    /// <summary>An event object's name in your client's language (EObjName), or empty.</summary>
    public static string EObjName(uint row)
    {
        if (ObjectNames.TryGetValue(row, out var n)) return n;
        n = Services.Data.GetExcelSheet<EObjName>().TryGetRow(row, out var r) ? r.Singular.ExtractText() : string.Empty;
        ObjectNames[row] = n;
        return n;
    }

    /// <summary>The nearest targetable object (of those kinds) whose name is one of <paramref name="names"/>, within reach of <paramref name="from"/>.</summary>
    public static IGameObject? Nearest(IReadOnlyCollection<string> names, Vector3 from, float within, params ObjectKind[] kinds) =>
        NearestExcept(names, from, within, Array.Empty<Vector3>(), kinds);

    /// <summary>As <see cref="Nearest"/>, leaving out any standing at one of <paramref name="skip"/> (within a yalm).</summary>
    public static IGameObject? NearestExcept(IReadOnlyCollection<string> names, Vector3 from, float within, IReadOnlyCollection<Vector3> skip, params ObjectKind[] kinds)
    {
        IGameObject? best = null;
        var bestD = within;
        foreach (var o in Services.Objects)
        {
            if (o == null || !o.IsTargetable || (kinds.Length > 0 && Array.IndexOf(kinds, o.ObjectKind) < 0)) continue;
            var d = Vector3.Distance(o.Position, from);
            if (d > bestD || skip.Any(p => Vector3.Distance(p, o.Position) < 1)) continue;
            var name = o.Name.TextValue;
            if (!names.Any(w => string.Equals(w, name, StringComparison.OrdinalIgnoreCase))) continue;
            best = o;
            bestD = d;
        }
        return best;
    }

    /// <summary>The NPC with that ENpcBase row, else one with that name (a subdivision's own Housing Merchant), nearest you within reach.</summary>
    public static IGameObject? NpcOrNamed(uint npcId, string name, float within) =>
        Npc(npcId, within) ?? (Me is { } me && name.Length > 0 ? Nearest(new[] { name }, me, within, ObjectKind.EventNpc) : null);

    /// <summary>The NPC with that ENpcBase row, nearest you within reach.</summary>
    public static IGameObject? Npc(uint npcId, float within)
    {
        if (Me is not { } me) return null;
        IGameObject? best = null;
        var bestD = within;
        foreach (var o in Services.Objects)
        {
            // (Only one that can be targeted and talked to: an NPC can have a copy that can't, 0.9.9.)
            if (o == null || o.ObjectKind != ObjectKind.EventNpc || o.BaseId != npcId || !o.IsTargetable) continue;
            var d = Vector3.Distance(o.Position, me);
            if (d <= bestD)
            {
                best = o;
                bestD = d;
            }
        }
        return best;
    }

    /// <summary>The names of the objects near you (for the log, when the one wanted isn't found).</summary>
    public static string NamesNear(float within)
    {
        if (Me is not { } me) return "nothing";
        var names = Services.Objects.Where(o => o != null && o.IsTargetable && o.ObjectKind is ObjectKind.EventObj or ObjectKind.EventNpc or ObjectKind.HousingEventObject
                                                && Vector3.Distance(o.Position, me) <= within)
            .Select(o => $"{o.Name.TextValue} ({o.ObjectKind}, {o.BaseId}, {Vector3.Distance(o.Position, me):0} y)").Distinct().Take(12).ToList();
        return names.Count == 0 ? "nothing" : string.Join("; ", names);
    }

    private static (nint Address, DateTime At, TimeSpan Wait) targeting;

    /// <summary>
    /// Targets an object before it's used, as you would (0.9.6: the errands used NPCs, the board, bells and
    /// doors without ever targeting them, which the game sends to the server). True while it's still to
    /// wait: it targets it now (if it isn't your target already), then a moment goes by (0.18 to 0.42 s,
    /// never the same) before it's used. Already your target for a while: false at once.
    /// </summary>
    public static bool TargetFirst(IGameObject o)
    {
        var now = DateTime.UtcNow;
        var current = Services.Targets.Target;
        // Targeted a moment ago: the moment first.
        if (targeting.Address == o.Address && now - targeting.At < targeting.Wait) return true;
        if (current == null || current.Address != o.Address)
        {
            // Tried already and it didn't take (an object the game won't target): used anyway, rather than
            // waiting on it until the step times out (0.9.9).
            if (targeting.Address == o.Address && now - targeting.At < TimeSpan.FromSeconds(5)) return false;
            Services.Targets.Target = o;
            targeting = (o.Address, now, TimeSpan.FromMilliseconds(Random.Shared.Next(180, 420)));
            return true;
        }
        return false;
    }

    /// <summary>
    /// Talks to (or uses) an object, as pressing on it does (the game's TargetSystem.InteractWithObject); it's your target then.
    /// Without the game's line of sight check, as Lifestream, Artisan and MappingTheRealm do: with it, a vendor's shop was refused
    /// from every spot by them, over where the camera was most likely, and it opened at once without (31 December 2026).
    /// </summary>
    public static bool Interact(IGameObject o)
    {
        var ts = TargetSystem.Instance();
        if (ts == null || o.Address == nint.Zero) return false;
        // Your target too, if it isn't yet (a press on something targets it).
        if (Services.Targets.Target?.Address != o.Address) Services.Targets.Target = o;
        ts->InteractWithObject((GameObjectStruct*)o.Address, false);
        return true;
    }

    // ---------------------------------------------------------------------------------------------
    // Menus and shops.

    /// <summary>The entries of an open SelectString or SelectIconString menu, or null when neither is open.</summary>
    public static (string Addon, List<string> Entries)? MenuEntries()
    {
        var s = (AddonSelectString*)GameUi.Ready(ErrandTable.SelectString);
        if (s != null) return (ErrandTable.SelectString, Read(s->PopupMenu.PopupMenu.EntryNames, s->PopupMenu.PopupMenu.EntryCount));
        var i = (AddonSelectIconString*)GameUi.Ready(ErrandTable.SelectIconString);
        if (i != null) return (ErrandTable.SelectIconString, Read(i->PopupMenu.PopupMenu.EntryNames, i->PopupMenu.PopupMenu.EntryCount));
        return null;
    }

    private static List<string> Read(InteropGenerator.Runtime.CStringPointer* names, int count)
    {
        var list = new List<string>();
        if (names == null) return list;
        for (var n = 0; n < count && n < 64; n++)
            list.Add(names[n].Value != null ? GameUi.Text(names[n].Value) : string.Empty);
        return list;
    }

    /// <summary>The first entry whose words start with one of <paramref name="words"/> (and none of <paramref name="not"/>), or -1.</summary>
    public static int Find(IReadOnlyList<string> entries, IReadOnlyList<string> words, IReadOnlyList<string>? not = null)
    {
        foreach (var w in words)
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i].Trim().TrimEnd('.');
                if (!e.StartsWith(w, StringComparison.OrdinalIgnoreCase)) continue;
                if (not != null && not.Any(x => e.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
                return i;
            }
        return -1;
    }

    private static readonly Dictionary<uint, List<string>> ShopNames = new();

    /// <summary>The names of a gil shop's items, in the game's order (every item, wanted or not).</summary>
    public static List<string> ShopItemNames(uint shopId)
    {
        if (ShopNames.TryGetValue(shopId, out var list)) return list;
        list = new List<string>();
        if (Services.Data.GetSubrowExcelSheet<GilShopItem>().TryGetRow(shopId, out var rows))
            foreach (var r in rows)
                if (r.Item.RowId != 0) list.Add(ItemName(r.Item.RowId));
        ShopNames[shopId] = list;
        return list;
    }

    /// <summary>
    /// The row of the open shop window that sells an item: its name among the shop's item names as the
    /// window lists them (its text values, in order, that are the shop's items: those it doesn't show,
    /// behind a quest, aren't there). -1 when it isn't shown.
    /// </summary>
    public static int ShopRow(uint shopId, uint itemId)
    {
        var wanted = ItemName(itemId);
        if (wanted.Length == 0) return -1;
        var names = new HashSet<string>(ShopItemNames(shopId));
        var row = 0;
        foreach (var (_, text) in GameUi.TextValues(ErrandTable.Shop).OrderBy(kv => kv.Key))
        {
            if (!names.Contains(text)) continue;
            if (text == wanted) return row;
            row++;
        }
        return -1;
    }

    /// <summary>
    /// The row of an open scrip or tomestone shop that gives an item, by its id: in the list a scrip exchange shows, or in
    /// the tomestone shop's own (the game's AgentShop). -1 when it isn't there.
    /// </summary>
    public static int ExchangeRow(VendorOffer v, uint itemId)
    {
        if (v.Page >= 0)
        {
            var rows = Math.Min(200, GameUi.Number(ErrandTable.InclusionShop, ErrandTable.ScripRows));
            for (var i = 0; i < rows; i++)
                if (GameUi.Number(ErrandTable.InclusionShop, ErrandTable.ScripFirst + i * ErrandTable.ScripEach) == itemId) return i;
            return -1;
        }
        var agent = AgentShop.Instance();
        if (agent == null || agent->ItemReceive == null || agent->ItemReceiveCount <= 0) return -1;
        var gets = agent->ItemReceiveSpan;
        for (var i = 0; i < gets.Length; i++)
            if (gets[i].ItemId == itemId) return i;
        return -1;
    }

    /// <summary>How many of a currency you hold: a scrip or a tomestone (<see cref="Coins"/>).</summary>
    public static long CoinCount(uint currency)
    {
        var cm = CurrencyManager.Instance();
        if (cm != null && cm->HasItem(currency)) return cm->GetItemCount(currency);
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : Math.Max(mgr->GetTomestoneCount(currency), mgr->GetInventoryItemCount(currency));
    }

    // ---------------------------------------------------------------------------------------------
    // Retainers.

    /// <summary>A slot in the open retainer's bags holding the item (the biggest stack first), or null.</summary>
    public static (InventoryType Container, int Slot, int Quantity)? RetainerSlot(uint itemId) => BiggestStack(RetainerPages, itemId);

    /// <summary>Opens the item menu on a slot of the retainer's bags, owned by its open bag window.</summary>
    public static bool OpenRetainerItemMenu(InventoryType container, int slot)
    {
        var agent = AgentInventoryContext.Instance();
        if (agent == null) return false;
        uint owner = 0;
        foreach (var name in ErrandTable.RetainerInventory)
        {
            var a = GameUi.Ready(name);
            if (a != null)
            {
                owner = a->Id;
                break;
            }
        }
        if (owner == 0) return false;
        agent->OpenForItemSlot(container, slot, 0, owner);
        return true;
    }

    public static bool RetainerBagsOpen => ErrandTable.RetainerInventory.Any(GameUi.IsOpen);

    /// <summary>Has the game sent the open retainer's bags (any of their pages)?</summary>
    public static bool RetainerPagesLoaded()
    {
        var mgr = InventoryManager.Instance();
        if (mgr == null) return false;
        foreach (var t in RetainerPages)
        {
            var c = mgr->GetInventoryContainer(t);
            if (c != null && c->IsLoaded) return true;
        }
        return false;
    }

    /// <summary>The retainer's row in the bell's list by their name, or -1 (the run file names retainers).</summary>
    public static int RetainerRowByName(string name)
    {
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return -1;
        for (uint i = 0; i < rm->GetRetainerCount(); i++)
        {
            var r = rm->GetRetainerBySortedIndex(i);
            if (r != null && string.Equals(r->NameString, name, StringComparison.OrdinalIgnoreCase)) return (int)i;
        }
        return -1;
    }

    /// <summary>Whether the game has sent your retainers' list this session (it does at a bell).</summary>
    public static bool RetainerListKnown
    {
        get
        {
            var rm = RetainerManager.Instance();
            return rm != null && rm->IsReady && rm->GetRetainerCount() > 0;
        }
    }

    /// <summary>Your retainers' names by id, from the game's list (empty until it's been sent this session).</summary>
    public static Dictionary<ulong, string> RetainerNames()
    {
        var names = new Dictionary<ulong, string>();
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return names;
        foreach (ref var r in rm->Retainers)
            if (r.RetainerId != 0 && r.NameString.Length > 0) names[r.RetainerId] = r.NameString;
        return names;
    }

    /// <summary>The name of the retainer whose windows are open, or null.</summary>
    public static string? ActiveRetainerName()
    {
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return null;
        var r = rm->GetActiveRetainer();
        return r == null || r->RetainerId == 0 ? null : r->NameString;
    }

    /// <summary>A slot in your bags holding the item (the biggest stack of at most <paramref name="most"/>, of the quality asked), or null.</summary>
    public static (InventoryType Container, int Slot, int Quantity)? BagSlot(uint itemId, bool? hq = null, int most = int.MaxValue) => BiggestStack(Bags, itemId, hq, most);

    /// <summary>The biggest stack of the item in these containers (at most <paramref name="most"/>, of the quality asked), or null.</summary>
    private static (InventoryType Container, int Slot, int Quantity)? BiggestStack(InventoryType[] containers, uint itemId, bool? hq = null, int most = int.MaxValue)
    {
        var mgr = InventoryManager.Instance();
        if (mgr == null) return null;
        (InventoryType, int, int)? best = null;
        foreach (var t in containers)
        {
            var c = mgr->GetInventoryContainer(t);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty() || item->GetBaseItemId() != itemId) continue;
                if (hq is { } wantHq && item->IsHighQuality() != wantHq) continue;
                var q = (int)item->GetQuantity();
                if (q > most) continue;
                if (best == null || q > best.Value.Item3) best = (t, i, q);
            }
        }
        return best;
    }

    /// <summary>Your four bags.</summary>
    public static readonly InventoryType[] Bags =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
    };

    /// <summary>
    /// Opens the item menu on a slot of your bags, owned by your open bag window (with a retainer's bags
    /// open, its menu has "Entrust to Retainer"). Not yet seen working: held for you until trusted.
    /// </summary>
    public static bool OpenBagItemMenu(InventoryType container, int slot)
    {
        var agent = AgentInventoryContext.Instance();
        if (agent == null) return false;
        var owner = GameUi.BagWindowId();
        if (owner == 0) return false;
        agent->OpenForItemSlot(container, slot, 0, owner);
        return true;
    }

    /// <summary>The data center of your home world ("Light"), or empty.</summary>
    public static string DataCentre() =>
        Services.PlayerState.IsLoaded ? Services.PlayerState.HomeWorld.ValueNullable?.DataCenter.ValueNullable?.Name.ExtractText() ?? string.Empty : string.Empty;

    private static volatile Dictionary<string, uint>? itemsByName;

    /// <summary>Reads every item's name once, off the framework thread (for reading the sale history by names).</summary>
    public static void WarmUpNames() => System.Threading.Tasks.Task.Run(() =>
    {
        try
        {
            var names = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Services.Data.GetExcelSheet<Item>())
            {
                var n = item.Name.ExtractText();
                if (n.Length > 0) names.TryAdd(n, item.RowId);
            }
            itemsByName = names;
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Gil Ledger couldn't read the items' names");
            itemsByName = new Dictionary<string, uint>();
        }
    });

    /// <summary>An item by its name in your client's language, or 0 (none, or the names aren't read yet).</summary>
    public static uint ItemByName(string name) =>
        itemsByName is { } names && names.TryGetValue(name, out var id) ? id : 0;

    /// <summary>A zone's name as the map shows it, or its number.</summary>
    public static string ZoneName(uint territory) =>
        Services.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t) && t.PlaceName.ValueNullable?.Name.ExtractText() is { Length: > 0 } name ? name : $"zone {territory}";

    /// <summary>
    /// You can't fly in a zone yet: not all its aether currents are found. Only told for the zones since Heavensward
    /// (before, flying comes with the story); false when it can't be told.
    /// </summary>
    public static unsafe bool NoFlying(uint territory)
    {
        if (!Services.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t) || t.ExVersion.RowId == 0 || t.AetherCurrentCompFlgSet.RowId == 0) return false;
        var me = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return me != null && !me->IsAetherCurrentZoneComplete(t.AetherCurrentCompFlgSet.RowId);
    }

    /// <summary>The territory's own name ("s1h1"), for telling residential wards.</summary>
    public static string TerritoryName(uint territory) =>
        Services.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t) ? t.Name.ExtractText() : string.Empty;

    // ---------------------------------------------------------------------------------------------
    // The market board.

    /// <summary>A listing as the board shows it on this world (its row in the listings shown).</summary>
    public readonly record struct BoardListing(int Row, ulong ListingId, uint UnitPrice, int Quantity, uint TotalTax, bool Hq);

    /// <summary>The item whose listings the board has (or is loading), or 0.</summary>
    public static uint ListingsItem()
    {
        var p = InfoProxyItemSearch.Instance();
        return p == null ? 0 : p->SearchItemId;
    }

    /// <summary>
    /// The saved gear sets for a job (its ClassJob row), with their item level as saved; a set missing its
    /// main hand (the tool) is left out, as the game won't wear it.
    /// </summary>
    public static List<GearSet> GearSets(uint classJob)
    {
        var list = new List<GearSet>();
        var m = RaptureGearsetModule.Instance();
        if (m == null || classJob == 0) return list;
        for (var i = 0; i < 100; i++)
        {
            if (!m->IsValidGearset(i)) continue;
            var g = m->GetGearset(i);
            if (g == null || g->ClassJob != classJob || g->Flags.HasFlag(RaptureGearsetModule.GearsetFlag.MainHandMissing)) continue;
            list.Add(new GearSet(i, g->NameString, g->ItemLevel));
        }
        return list;
    }

    /// <summary>The gear set being worn (its number from 0), or -1.</summary>
    public static int CurrentGearSet()
    {
        var m = RaptureGearsetModule.Instance();
        return m == null ? -1 : m->CurrentGearsetIndex;
    }

    /// <summary>Asks the game to put on a gear set (it changes a moment later, or not at all: a duty, combat, a craft).</summary>
    public static void EquipGearSet(int id)
    {
        var m = RaptureGearsetModule.Instance();
        if (m != null && m->IsValidGearset(id)) m->EquipGearset(id);
    }

    /// <summary>The job you're on (its ClassJob row), or 0.</summary>
    public static uint CurrentJob() => Services.Objects.LocalPlayer?.ClassJob.RowId ?? 0;

    private static readonly Dictionary<string, List<uint>> searchGuesses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every item sold on the board, with its name, in the order of their IDs: read once (in the background when
    /// the plugin loads, <see cref="WarmUpBoardItems"/>), as reading every item's name takes a moment.
    /// </summary>
    private static readonly Lazy<List<(uint Id, string Name)>> boardItems = new(() =>
        Services.Data.GetExcelSheet<Item>().Where(i => i.ItemSearchCategory.RowId != 0)
            .Select(i => (i.RowId, i.Name.ExtractText())).OrderBy(i => i.RowId).ToList());

    /// <summary>Reads <see cref="boardItems"/> in the background, so the first market line doesn't wait for it.</summary>
    public static void WarmUpBoardItems() => System.Threading.Tasks.Task.Run(() =>
    {
        try
        {
            _ = boardItems.Value;
        }
        catch (Exception ex)
        {
            Services.Log.Debug(ex, "Gil Ledger couldn't read the board's items");
        }
    });

    /// <summary>
    /// Where the item ought to be among the results of a search by <paramref name="words"/>, worked out from the
    /// game's own items: every item sold on the board whose name holds the words, in the order of their IDs
    /// (the board's own order), or -1. A guess: what's opened is checked against the item.
    /// </summary>
    public static int GuessedSearchRow(uint itemId, string words)
    {
        if (!searchGuesses.TryGetValue(words, out var ids))
        {
            ids = boardItems.Value.Where(i => i.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).Select(i => i.Id).ToList();
            searchGuesses[words] = ids;
        }
        return ids.IndexOf(itemId);
    }

    /// <summary>What the board's windows hold, for the log when an item isn't found among a search's results.</summary>
    public static string SearchState() =>
        $"search window: {GameUi.DumpValues(ErrandTable.ItemSearch, 3000)}; listings window: {GameUi.DumpValues(ErrandTable.ItemSearchResult, 400)}";

    /// <summary>The listings the board has loaded for an item (in the order shown), or null while it isn't that item's or they're still loading.</summary>
    public static List<BoardListing>? Listings(uint itemId)
    {
        // As received (Dalamud's market board service), once a batch has settled. The game's item search
        // proxy only when that service couldn't be listened to: it said "loaded" before the listings
        // were (0.7.11: an empty list at once, then "closed").
        if (BoardListings.Hooked) return BoardListings.For(itemId, TimeSpan.FromMilliseconds(600));
        var p = InfoProxyItemSearch.Instance();
        if (p == null || p->SearchItemId != itemId || p->WaitingForListings) return null;
        var list = new List<BoardListing>();
        var span = p->Listings;
        var count = (int)Math.Min(p->ListingCount, (uint)span.Length);
        for (var i = 0; i < count; i++)
        {
            ref var l = ref span[i];
            if (l.ItemId != itemId || l.Quantity == 0) continue;
            list.Add(new BoardListing(i, l.ListingId, l.UnitPrice, (int)l.Quantity, l.TotalTax, l.IsHqItem));
        }
        return list;
    }
}
