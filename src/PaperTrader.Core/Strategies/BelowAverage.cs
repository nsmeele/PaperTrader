namespace PaperTrader.Core;

/// <summary>Buy well below the average price.</summary>
public sealed record BelowAverage(int Days, int Percent) : IStrategy
{
    public static StrategyFamily Family { get; } = new("average", "Cheaper than usual", "Buys when the price is well below its recent average.",
        new BelowAverage(50, 5),
        [.. from days in new[] { 20, 50, 100 }
            from percent in new[] { 3, 5, 10, 15 }
            select new BelowAverage(days, percent)]);

    public string Name => $"Below average {Days} ({Percent}%)";
    public int Warmup => Days;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], Indicators.Average(closes[^Days..]) * (1 - Percent / 100d));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, limit) && last < limit;
}
