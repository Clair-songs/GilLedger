using System;
using System.Collections.Generic;

namespace GilLedger.Core;

/// <summary>
/// Where each helper plugin comes from: the custom repository Dalamud installs it from (null: Dalamud's own list),
/// as the plugins' own pages give them (and Questionable's installer uses).
/// </summary>
public static class HelperRepos
{
    public const string PuniSh = "https://love.puni.sh/ment.json";

    public static readonly IReadOnlyDictionary<string, (string? Url, string From)> ByPlugin =
        new Dictionary<string, (string? Url, string From)>(StringComparer.OrdinalIgnoreCase)
        {
            ["Artisan"] = (PuniSh, "the Puni.sh repository"),
            ["AutoRetainer"] = (PuniSh, "the Puni.sh repository"),
            ["MappingTheRealm"] = (PuniSh, "the Puni.sh repository"),
            ["vnavmesh"] = ("https://puni.sh/api/repository/veyn", "Veyn's repository"),
            ["GatherBuddyReborn"] = ("https://raw.githubusercontent.com/FFXIV-CombatReborn/CombatRebornRepo/main/pluginmaster.json", "the Combat Reborn repository"),
            ["Lifestream"] = ("https://raw.githubusercontent.com/NightmareXIV/MyDalamudPlugins/main/pluginmaster.json", "NightmareXIV's repository"),
            ["InventoryTools"] = (null, "Dalamud's own list"),
        };

    /// <summary>The same repository, written either way ("…/raw/main/…" and raw.githubusercontent.com, a slash at the end, the case).</summary>
    public static bool Same(string? a, string? b) => Norm(a) == Norm(b);

    private static string Norm(string? url)
    {
        var u = (url ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();
        // github.com/{owner}/{repo}/raw/{branch}/… is raw.githubusercontent.com/{owner}/{repo}/{branch}/…
        if (u.StartsWith("https://github.com/", StringComparison.Ordinal))
        {
            var parts = u["https://github.com/".Length..].Split('/');
            if (parts.Length > 3 && parts[2] == "raw")
                u = "https://raw.githubusercontent.com/" + string.Join("/", parts[0], parts[1], string.Join("/", parts[3..]));
        }
        if (u == "https://puni.sh/api/plugins") u = PuniSh;
        return u;
    }
}
