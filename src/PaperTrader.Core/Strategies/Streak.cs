namespace PaperTrader.Core;

/// <summary>Buy after a number of falling days in a row.</summary>
public sealed record Streak(int Falls) : IStrategy
{
    public static StrategyFamily Family { get; } = new("streak", "Several falls in a row", "Buys after a few falling days in a row.",
        new Streak(3),
        [.. new[] { 2, 3, 4, 5 }.Select(falls => new Streak(falls))])
    {
        HourlyPick = new OnHours(new Streak(3)),
    };

    public string Name => $"Streak {Falls}";
    public int Warmup => Falls + 1;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.FallsInARow(closes), Falls);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (falls, limit) && falls >= limit;
}
