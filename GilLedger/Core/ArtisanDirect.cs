using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GilLedger.Core;

/// <summary>What Artisan's settings say of one recipe's consumables: the items (0: none), and when it uses them at all.</summary>
/// <param name="StopsWithout">It refuses to craft without them (its setting for missing food or medicine).</param>
/// <param name="LevelGap">It leaves them out when your job is more than this many levels above the recipe.</param>
/// <param name="QuickWithout">It quick-synthesizes where it can, and uses none then.</param>
public sealed record ArtisanConsumables(uint Food, bool FoodHq, uint Medicine, bool MedicineHq, uint Manual, uint SquadronManual,
    bool StopsWithout, int LevelGap, bool QuickWithout);

/// <summary>
/// The food, medicine and manuals Artisan is set to use for a recipe, read in its loaded code: its IPC can change them
/// but has no call to read them. Only read, never changed. Every read throws when something isn't where it was (another
/// version): the caller catches that (<see cref="IpcGuard"/>), and Artisan then crafts as it's set, unwatched. No
/// Dalamud or game references, so it's tested.
/// </summary>
/// <remarks>
/// What's used, checked in Artisan's source (PunishXIV/Artisan, commit 516afcb, 11 Dec 2026) and in the built 5.0.4.0 and 5.0.5.0:
/// the static field <c>Artisan.Artisan.P</c>, its <c>Config</c>: <c>RecipeConfigs</c> (recipe → its settings),
/// <c>AbortIfNoFoodPot</c>, <c>ConsumableLevelGapDifference</c>, <c>QuickSynthMode</c>, <c>UseConsumablesQuickSynth</c>;
/// and <c>Artisan.CraftingLogic.RecipeConfig</c>'s <c>RequiredFood</c>, <c>RequiredFoodHQ</c>, <c>RequiredPotion</c>,
/// <c>RequiredPotionHQ</c>, <c>RequiredManual</c>, <c>RequiredSquadronManual</c> (the recipe's own, else Artisan's
/// defaults: a recipe without settings is asked through a new one; 1 is "none").
/// </remarks>
public sealed class ArtisanDirect
{
    public const string AssemblyName = "Artisan";

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private readonly Func<IEnumerable<Assembly>> loaded;

    /// <param name="loaded">Where to look (tests hand in their own); by default every assembly loaded.</param>
    public ArtisanDirect(Func<IEnumerable<Assembly>>? loaded = null) =>
        this.loaded = loaded ?? (() => AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == AssemblyName));

    public ArtisanConsumables Read(uint recipe)
    {
        // The newest load: an update leaves the old one behind for a while.
        var assembly = loaded().LastOrDefault() ?? throw new InvalidOperationException("Artisan isn't loaded.");
        var main = assembly.GetType("Artisan.Artisan") ?? throw Missing("Artisan.Artisan");
        var plugin = Get(null, main, "P") ?? throw Missing("Artisan.P (not started yet?)");
        var config = Get(plugin, plugin.GetType(), "Config") ?? throw Missing("Artisan.Config");
        var type = config.GetType();
        var own = Get(config, type, "RecipeConfigs") is IDictionary all && all.Contains(recipe) ? all[recipe] : null;
        var settings = own ?? Activator.CreateInstance(assembly.GetType("Artisan.CraftingLogic.RecipeConfig") ?? throw Missing("RecipeConfig"))
            ?? throw Missing("a new RecipeConfig");
        uint Item(string name) => Convert.ToUInt32(Get(settings, settings.GetType(), name)) is var id && id > 1 ? id : 0;
        bool Is(object of, string name) => Convert.ToBoolean(Get(of, of.GetType(), name));
        return new ArtisanConsumables(Item("RequiredFood"), Is(settings, "RequiredFoodHQ"), Item("RequiredPotion"), Is(settings, "RequiredPotionHQ"),
            Item("RequiredManual"), Item("RequiredSquadronManual"),
            Is(config, "AbortIfNoFoodPot"), Convert.ToInt32(Get(config, type, "ConsumableLevelGapDifference")),
            Is(config, "QuickSynthMode") && !Is(config, "UseConsumablesQuickSynth"));
    }

    private static object? Get(object? of, Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            if (t.GetField(name, Any) is { } f) return f.GetValue(f.IsStatic ? null : of);
            if (t.GetProperty(name, Any) is { } p) return p.GetValue(p.GetMethod?.IsStatic == true ? null : of);
        }
        throw Missing($"{type.Name}.{name}");
    }

    private static MissingMemberException Missing(string what) => new($"{what} isn't where it was (another version of Artisan?).");
}
