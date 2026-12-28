using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Xunit;

// A stand-in for GatherBuddy Reborn 7.5.8.9, shaped as GatherBuddyDirect finds it (the same names, kinds and
// access: a static AutoGather whose private _plugin holds an internal AutoGatherListsManager field, and so on).
namespace GatherBuddy
{
    public interface IGatherable
    {
        uint ItemId { get; }
    }

    public class Gatherable(uint id) : IGatherable
    {
        public uint ItemId { get; } = id;

        // Its perception check refuses a list with this one on.
        public bool NeedsMorePerception { get; init; }
    }

    // Frozen, as its own are.
    public class GameData(IEnumerable<Gatherable> gatherables, IEnumerable<Gatherable> fishes)
    {
        public FrozenDictionary<uint, Gatherable> Gatherables { get; } = gatherables.ToFrozenDictionary(g => g.ItemId);
        public FrozenDictionary<uint, Gatherable> Fishes { get; } = fishes.ToFrozenDictionary(g => g.ItemId);
    }

    public class GatherBuddy
    {
        internal readonly AutoGather.Lists.AutoGatherListsManager AutoGatherListsManager = new();

        public static GameData GameData { get; private set; } = null!;
        public static AutoGather.AutoGather AutoGather { get; private set; } = null!;

        public static GatherBuddy Start(GameData data)
        {
            var plugin = new GatherBuddy();
            GameData = data;
            AutoGather = new AutoGather.AutoGather(plugin);
            return plugin;
        }

        public static void Stop() => AutoGather = null!;
    }
}

namespace GatherBuddy.AutoGather
{
    public class AutoGather(GatherBuddy plugin)
    {
        private readonly GatherBuddy _plugin = plugin;
        internal readonly Lists.ActiveItemList _activeItemList = new();

        public bool Enabled { get; set; }
    }
}

namespace GatherBuddy.AutoGather.Lists
{
    public readonly record struct GatherTarget(IGatherable Item, uint Quantity);

    internal sealed class ActiveItemList
    {
        private GatherTarget _currentItem;

        public void After(IGatherable item) => _currentItem = new GatherTarget(item, 1);
    }

    public class AutoGatherList
    {
        private readonly List<IGatherable> items = [];

        public AutoGatherList() { }

        public AutoGatherList(string name) => Name = name;

        public IReadOnlyList<IGatherable> Items => items;
        public Dictionary<IGatherable, uint> Quantities { get; } = new();
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool Enabled { get; set; }

        public bool Add(IGatherable item, uint quantity = 1)
        {
            if (Quantities.ContainsKey(item)) return false;
            items.Add(item);
            Quantities[item] = quantity;
            return true;
        }
    }

    public class AutoGatherListsManager
    {
        private readonly List<AutoGatherList> lists = [];

        public IEnumerable<AutoGatherList> Lists => lists;

        public int Saves { get; private set; }

        public void AddList(AutoGatherList list, object? folder = null)
        {
            lists.Add(list);
            Saves++;
        }

        public void DeleteList(AutoGatherList list)
        {
            if (lists.Remove(list)) Saves++;
        }

        public void ToggleList(AutoGatherList list)
        {
            if (!list.Enabled && list.Items.OfType<Gatherable>().Any(g => g.NeedsMorePerception)) return;
            list.Enabled = !list.Enabled;
            Saves++;
        }
    }
}

namespace GilLedger.Tests
{
    using GatherBuddy;
    using GatherBuddy.AutoGather.Lists;

    // One class, so its tests don't run alongside each other (the stand-in is static, as GatherBuddy Reborn is).
    public class GatherBuddyDirectTests
    {
        private static readonly GatherBuddyDirect Direct = new(() => [typeof(GatherBuddy).Assembly]);

        private static AutoGatherListsManager Start(params Gatherable[] known)
        {
            return GatherBuddy.Start(new GameData(known, [new Gatherable(900)])).AutoGatherListsManager;
        }

        [Fact]
        public void Makes_the_runs_list_off_with_what_to_own_and_says_how_many_it_took()
        {
            var lists = Start(new Gatherable(44007), new Gatherable(44006));
            var took = Direct.SetList("Gil Ledger · Run", new Dictionary<uint, uint> { [44007] = 8, [44006] = 6, [12345] = 3, [900] = 2 }, "Made by Gil Ledger");
            Assert.Equal(3, took); // 12345 isn't gatherable; a fish is
            var list = Assert.Single(lists.Lists);
            Assert.Equal("Gil Ledger · Run", list.Name);
            Assert.Equal("Made by Gil Ledger", list.Description);
            Assert.False(list.Enabled);
            Assert.Equal(8u, list.Quantities.Single(q => q.Key.ItemId == 44007).Value);
            Assert.Equal(new Dictionary<string, bool> { ["Gil Ledger · Run"] = false }, Direct.Lists());
        }

        [Fact]
        public void Makes_no_list_when_it_gathers_none_of_them()
        {
            var lists = Start(new Gatherable(44007));
            Assert.Equal(0, Direct.SetList("Gil Ledger · Run", new Dictionary<uint, uint> { [1] = 1 }, ""));
            Assert.Empty(lists.Lists);
        }

        [Fact]
        public void A_list_of_the_same_name_is_replaced()
        {
            var lists = Start(new Gatherable(44007), new Gatherable(44006));
            Direct.SetList("Gil Ledger · Run", new Dictionary<uint, uint> { [44007] = 8 }, "");
            Direct.SetList("Gil Ledger · Run", new Dictionary<uint, uint> { [44006] = 6 }, "");
            var list = Assert.Single(lists.Lists);
            Assert.Equal(44006u, Assert.Single(list.Items).ItemId);
        }

        [Fact]
        public void Turns_lists_on_and_off_through_its_own_checks()
        {
            var lists = Start(new Gatherable(44007), new Gatherable(5) { NeedsMorePerception = true });
            lists.AddList(new AutoGatherList("Mine") { Enabled = true });
            Direct.SetList("Run", new Dictionary<uint, uint> { [44007] = 8 }, "");
            Direct.SetList("Hard", new Dictionary<uint, uint> { [5] = 1 }, "");

            Assert.True(Direct.SetListEnabled("Mine", false));
            Assert.True(Direct.SetListEnabled("Run", true));
            Assert.True(Direct.SetListEnabled("Run", true)); // already on: left alone
            Assert.False(Direct.SetListEnabled("Hard", true)); // refused, as its perception check does
            Assert.False(Direct.SetListEnabled("Nobody", true));
            Assert.Equal(new Dictionary<string, bool> { ["Mine"] = false, ["Run"] = true, ["Hard"] = false }, Direct.Lists());

            Assert.True(Direct.DeleteList("Run"));
            Assert.False(Direct.DeleteList("Run"));
            Assert.Equal(new[] { "Mine", "Hard" }, lists.Lists.Select(l => l.Name));
        }

        [Fact]
        public void Says_the_item_its_after()
        {
            Start();
            Assert.Null(Direct.Target());
            GatherBuddy.AutoGather._activeItemList.After(new Gatherable(12943));
            Assert.Equal(12943u, Direct.Target());
            GatherBuddy.Stop();
            Assert.Throws<InvalidOperationException>(() => Direct.Target());
        }

        [Fact]
        public void Not_started_or_not_there_throws_so_the_list_goes_by_hand()
        {
            Start();
            GatherBuddy.Stop();
            Assert.Throws<InvalidOperationException>(() => Direct.Lists());
            Assert.Throws<InvalidOperationException>(() => new GatherBuddyDirect(() => []).Lists());
            Assert.Throws<InvalidOperationException>(() => new GatherBuddyDirect(() => [typeof(string).Assembly]).Lists());
        }
    }
}
