namespace PaperTrader.Core;

/// <summary>
/// Follows, each day or hour anew, the strategy that would have earned most over the last Period days or hours.
/// Buys nothing when none of them made a profit after costs.
/// </summary>
public sealed record BestRule(int Period, bool Hourly = false) : IStrategy
{
    public static StrategyFamily OfTheDay { get; } = new("best", "Best rule of the day", "Checks every day which of the daily rules would have earned most lately, and follows that one. Buys nothing if none of them made a profit.",
        new BestRule(120),
        [.. new[] { 60, 120, 250 }.Select(days => new BestRule(days))])
    {
        DailyPick = null, // it does the picking, so it cannot be picked itself
    };

    public static StrategyFamily OfTheHour { get; } = new("besthour", "Best rule of the hour", "Follows the hourly rule that would have earned most lately. Meant for experimenting: in a test on two years of prices it lost money.",
        new BestRule(120, Hourly: true),
        [.. new[] { 60, 120, 240 }.Select(hours => new BestRule(hours, Hourly: true))]);

    private static readonly StayOut None = new();
    private static readonly CostModel Costs = new();

    private double SellAt { get; init; } = (double)new RiskLimits().SellAt;

    public string Name => Hourly ? $"Best hourly rule {Period}" : $"Best rule {Period}";
    public int Warmup => Candidates.Max(s => s.Warmup) + Period;

    private IReadOnlyList<IStrategy> Candidates => Hourly ? StrategyCatalog.PickableHourly : StrategyCatalog.Pickable;

    public IStrategy SellingAt(double change) => this with { SellAt = change };

    public Choice Choose(ReadOnlySpan<double> closes)
    {
        var best = new Choice(None);
        foreach (var strategy in Candidates)
        {
            var growth = Growth(strategy, closes);
            if (growth > best.Growth) best = new Choice(strategy, growth);
        }
        return best;
    }

    public bool WantsToBuy(ReadOnlySpan<double> closes) => Choose(closes).Strategy.WantsToBuy(closes);

    public Reading Read(ReadOnlySpan<double> closes) => Choose(closes).Strategy.Read(closes);

    /// <summary>
    /// What one euro became over the last Period closes, selling at the same profit and loss as the bots do.
    /// Trades at the closes themselves, as the prices in between are unknown here.
    /// </summary>
    private double Growth(IStrategy strategy, ReadOnlySpan<double> closes)
    {
        var cost = 1 - Costs.Fee - Costs.Slippage;
        double growth = 1, paid = 0;
        var blocked = false;
        for (var i = closes.Length - Period; i < closes.Length; i++)
        {
            if (paid == 0)
            {
                var move = BotPolicy.Enter(strategy.WantsToBuy(closes[..i]), blocked);
                blocked = move == BotMove.WaitForDrop;
                if (move != BotMove.Buy) continue;
                paid = closes[i - 1];
                growth *= cost;
            }
            growth *= closes[i] / closes[i - 1];
            if (BotPolicy.LimitsFor<double>(paid, SellAt, SellAt).Check(closes[i]) == BotMove.Hold) continue;
            growth *= cost;
            (paid, blocked) = (0, true);
        }
        return growth;
    }
}
