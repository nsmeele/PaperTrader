namespace PaperTrader.Core;

/// <summary>Trend following: buy while the fast average is above the slow one.</summary>
public sealed record MovingAverageCross(int Fast, int Slow) : IStrategy
{
    public static StrategyFamily Family { get; } = new("trend", "Trend following", "Buys while the price is mostly rising.",
        new MovingAverageCross(50, 200),
        [.. from fast in new[] { 5, 10, 20, 50 }
            from slow in new[] { 50, 100, 150, 200 }
            where fast < slow
            select new MovingAverageCross(fast, slow)])
    {
        HourlyPick = new OnHours(new MovingAverageCross(10, 50)),
    };

    public string Name => $"Moving averages {Fast}/{Slow}";
    public int Warmup => Slow;
    public bool MovesSlowly => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.Average(closes[^Fast..]), Indicators.Average(closes[^Slow..]));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (fast, slow) && fast > slow;
}
