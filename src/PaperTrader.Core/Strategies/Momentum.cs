namespace PaperTrader.Core;

/// <summary>Momentum: buy while the price is higher than it was a number of days ago.</summary>
public sealed record Momentum(int Days) : IStrategy
{
    public static StrategyFamily Family { get; } = new("momentum", "Riding the rise", "Buys when the price is higher than a while ago.",
        new Momentum(120),
        [.. new[] { 20, 60, 90, 120, 180, 250 }.Select(days => new Momentum(days))])
    {
        HourlyPick = new OnHours(new Momentum(20)),
    };

    public string Name => $"Momentum {Days}";
    public int Warmup => Days + 1;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], closes[^(Days + 1)]);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, before) && last > before;
}
