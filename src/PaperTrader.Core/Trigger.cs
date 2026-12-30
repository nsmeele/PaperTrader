namespace PaperTrader.Core;

/// <summary>The price at which a strategy wants to buy.</summary>
/// <param name="Days">Number of days (or hours, for an hourly strategy) in a row that have to close at this price.</param>
/// <param name="Above">True when the price has to be this high, false when it has to be this low.</param>
public sealed record Trigger(double Price, int Days, bool Above)
{
    private const int LongRun = 30;
    private const double Nearby = 0.10;

    /// <summary>
    /// Tries out closing prices on the strategy itself, so the answer always matches what it will do.
    /// Null when it already wants to, or when no realistic price would make it.
    /// </summary>
    public static Trigger? Find(IStrategy strategy, ReadOnlySpan<double> closes)
    {
        if (closes.Length < Math.Max(strategy.Warmup, 1) || strategy.WantsToBuy(closes)) return null;
        var rule = strategy is OnHours hours ? hours.Rule : strategy;
        // Averages move slowly: one day would take an absurd price, so then look at thirty.
        return Search(strategy, closes, 1) is var next && (rule is not MovingAverageCross || IsNear(next, closes[^1]))
            ? next
            : Search(strategy, closes, LongRun);
    }

    private static bool IsNear(Trigger? trigger, double last) => trigger is not null && Math.Abs(trigger.Price / last - 1) <= Nearby;

    private static Trigger? Search(IStrategy strategy, ReadOnlySpan<double> closes, int days)
    {
        var recent = closes[^Math.Min(closes.Length, strategy.Warmup + 1)..];
        var path = new double[recent.Length + days];
        recent.CopyTo(path);
        bool Buys(double price)
        {
            path.AsSpan(path.Length - days).Fill(price);
            return strategy.WantsToBuy(path);
        }

        var above = !strategy.BuysOnFall;
        double no = above ? closes[^1] / 10 : closes[^1] * 10, yes = above ? closes[^1] * 10 : closes[^1] / 10;
        if (Buys(no) || !Buys(yes)) return null;
        for (var i = 0; i < 50; i++)
        {
            var middle = (no + yes) / 2;
            if (Buys(middle)) yes = middle;
            else no = middle;
        }
        return new Trigger(yes, days, above);
    }
}
