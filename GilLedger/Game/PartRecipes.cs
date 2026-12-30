using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Lumina.Excel.Sheets;

namespace GilLedger.Game;

/// <summary>
/// The recipes that make each item, from the game's data, for a part the run has to make again: those the site plans with
/// (not expert crafts or specialists' ones), and none from a master book, which you may not have. Read once, when first asked for.
/// </summary>
public static class PartRecipes
{
    // By the recipe's craft type.
    private static readonly string[] JobOf = { "CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL" };

    private static Dictionary<uint, List<PartRecipe>>? all;

    public static IReadOnlyList<PartRecipe> Of(uint item) => (all ??= Read()).TryGetValue(item, out var recipes) ? recipes : Array.Empty<PartRecipe>();

    private static Dictionary<uint, List<PartRecipe>> Read()
    {
        var found = new Dictionary<uint, List<PartRecipe>>();
        foreach (var r in Services.Data.GetExcelSheet<Recipe>())
        {
            // (Artisan takes a recipe by a 16-bit number.)
            if (r.ItemResult.RowId == 0 || r.RowId > ushort.MaxValue || r.IsExpert || r.IsSpecializationRequired || r.SecretRecipeBook.RowId != 0
                || r.CraftType.RowId >= JobOf.Length || r.RecipeLevelTable.ValueNullable is not { } level || r.AmountIngredient.All(n => n == 0)) continue;
            if (!found.TryGetValue(r.ItemResult.RowId, out var list)) found[r.ItemResult.RowId] = list = new();
            list.Add(new PartRecipe(r.RowId, JobOf[r.CraftType.RowId], level.ClassJobLevel, Math.Max(1, (int)r.AmountResult)));
        }
        return found;
    }
}
