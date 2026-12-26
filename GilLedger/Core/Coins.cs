using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// The currencies a run may spend at a vendor besides gil: the Allagan tomestones in use and the crafters' and
/// gatherers' scrips. Never others (Grand Company seals, Bicolor Gemstones, the allied societies'…). Pure, so it's tested.
/// </summary>
public static class Coins
{
    /// <summary>A shop's cost of the "scrips" kind names them by these numbers, not by their items.</summary>
    private static readonly Dictionary<uint, uint> Scrips = new() { [2] = 33913, [4] = 33914, [6] = 41784, [7] = 41785 };

    /// <summary>The currency (its item) of a SpecialShop's cost, or 0 when it isn't one a run may spend.</summary>
    /// <param name="cost">The cost's item as the shop's row has it: below 10, a number within its kind.</param>
    /// <param name="kind">The shop's <c>UseCurrencyType</c>: 16 scrips, 4 tomestones.</param>
    /// <param name="tomestones">The game's TomestonesItem: a tomestone's number to its item.</param>
    public static uint Of(uint cost, byte kind, IReadOnlyDictionary<uint, uint> tomestones)
    {
        if (cost == 0) return 0;
        if (cost < 10) return (kind switch { 16 => Scrips, 4 => tomestones, _ => null })?.GetValueOrDefault(cost) ?? 0;
        return Scrips.ContainsValue(cost) || tomestones.Values.Contains(cost) ? cost : 0;
    }

    /// <summary>How many exchanges bring what's missing, as far as what's held of the currency goes (<paramref name="gives"/>: items in one, <paramref name="price"/>: its cost).</summary>
    public static int Exchanges(int missing, int gives, long price, long held) =>
        missing <= 0 || gives <= 0 || price <= 0 ? 0 : (int)Math.Min((missing + gives - 1) / gives, Math.Max(0, held) / price);

    /// <summary>An exchange costs no more for one item than the run's line says.</summary>
    public static bool WithinPrice(long price, int gives, long linePrice, int lineGives) =>
        price * Math.Max(1, lineGives) <= linePrice * Math.Max(1, gives);

    /// <summary>"4,000 Purple Crafters' Scrips", "10 Allagan Tomestones of Mathematics".</summary>
    public static string Words(long amount, string name)
    {
        var of = name.IndexOf(" of ", StringComparison.Ordinal);
        var many = amount == 1 || name.Length == 0 ? name : of > 0 ? $"{name[..of]}s{name[of..]}" : name + "s";
        return $"{amount:N0} {many}";
    }
}
