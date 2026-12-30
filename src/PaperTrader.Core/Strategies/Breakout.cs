namespace PaperTrader.Core;

/// <summary>Buy on a new high over a number of days.</summary>
public sealed record Breakout(int Days) : IStrategy
{
    public static StrategyFamily Family { get; } = new("breakout", "Breakout", "Buys when the price hits a new high.",
        new Breakout(55),
        [.. new[] { 20, 55, 100, 200 }.Select(days => new Breakout(days))])
    {
        HourlyPick = new OnHours(new Breakout(20)),
    };

    public string Name => $"Breakout {Days}";
    public int Warmup => Days + 1;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], Indicators.Max(closes[..^1][^Days..]));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, highest) && last > highest;
}
