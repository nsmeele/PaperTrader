using System.Text.RegularExpressions;

namespace PaperTrader.Core;

/// <summary>All rules, in the order the app shows them.</summary>
public static partial class StrategyCatalog
{
    public static readonly IReadOnlyList<StrategyFamily> All =
    [
        MovingAverageCross.Family,
        RsiReversion.Family,
        Breakout.Family,
        Momentum.Family,
        BelowAverage.Family,
        Streak.Family,
        HourlyDip.Family,
        BestRule.OfTheDay,
        BestRule.OfTheHour,
    ];

    /// <summary>The families that decide once a day, and can be compared over the same ten years.</summary>
    public static readonly IReadOnlyList<StrategyFamily> Daily = [.. All.Where(f => !f.Hourly)];

    /// <summary>What <see cref="BestRule"/> picks from each day.</summary>
    public static readonly IReadOnlyList<IStrategy> Pickable = [.. All.Select(f => f.DailyPick).OfType<IStrategy>()];

    /// <summary>
    /// What <see cref="BestRule"/> picks from each hour. On a tie the first one wins, so rules made for hours
    /// go before daily rules applied to hours.
    /// </summary>
    public static readonly IReadOnlyList<IStrategy> PickableHourly =
        [.. All.Select(f => f.HourlyPick).OfType<IStrategy>().OrderBy(s => s is OnHours)];

    public static StrategyFamily Get(string id) => All.First(f => f.Id == id);

    /// <summary>Finds a variant by its name, which is unique and also how bots are stored.</summary>
    public static IStrategy? Find(string name) => FindCurrent(CurrentName(name));

    /// <summary>
    /// Rules used to decide when to sell as well, and had that in their name: "Breakout 55/20", "Streak 3/2" and
    /// "RSI 14 (30/55)". Those names are still in existing databases.
    /// </summary>
    public static string CurrentName(string name) => OldName().Replace(name, "$1$2");

    [GeneratedRegex(@"\b((?:Breakout|Streak) \d+|RSI \d+ \(\d+)/\d+(\)?)$")]
    private static partial Regex OldName();

    private static IStrategy? FindCurrent(string name) =>
        !IsOnHours(name) ? All.Select(f => f.Find(name)).FirstOrDefault(s => s is not null)
        : Find(DailyName(name)) is { } rule ? new OnHours(rule)
        : null;

    public static StrategyFamily? FamilyOf(string name) =>
        All.FirstOrDefault(f => f.Find(DailyName(CurrentName(name))) is not null);

    public static bool IsOnHours(string name) => name.StartsWith(OnHours.Prefix, StringComparison.Ordinal);

    private static string DailyName(string name) => IsOnHours(name) ? name[OnHours.Prefix.Length..] : name;
}
