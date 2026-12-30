namespace PaperTrader.Core;

/// <summary>
/// Describes one rule: its name and explanation, the variants to test, and what the best-rule bots may pick from it.
/// To add a rule, describe it in its own file and list it in <see cref="StrategyCatalog"/>.
/// </summary>
public sealed record StrategyFamily(string Id, string Name, string Description, IStrategy Default, IReadOnlyList<IStrategy> Variants)
{
    public bool Hourly => Default.Hourly;

    /// <summary>What "Best rule of the day" may pick; null when it may not pick this rule.</summary>
    public IStrategy? DailyPick { get; init; } = Default.Hourly ? null : Default;

    /// <summary>What "Best rule of the hour" may pick. Shorter than the daily rule, to react within a day or two.</summary>
    public IStrategy? HourlyPick { get; init; }

    public IStrategy? Find(string name) => Variants.Prepend(Default).FirstOrDefault(s => s.Name == name);
}
