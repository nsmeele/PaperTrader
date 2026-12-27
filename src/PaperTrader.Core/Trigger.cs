namespace PaperTrader.Core;

/// <summary>The price at which a strategy changes its mind.</summary>
/// <param name="Days">Number of days in a row that have to close at this price.</param>
/// <param name="Above">True when the price has to be this high, false when it has to be this low.</param>
public sealed record Trigger(double Price, int Days, bool Above)
{
    private const int LongRun = 30;
    private const double Nearby = 0.10;

    /// <summary>
    /// Tries out closing prices on the strategy itself, so the answer always matches what it will do.
    /// Null when no realistic price would change the signal.
    /// </summary>
    public static Trigger? Find(IStrategy strategy, ReadOnlySpan<double> closes, bool isLong)
    {
        if (closes.Length < Math.Max(strategy.Warmup, 1) || strategy.WantsLong(closes, isLong) != isLong) return null;
        // Averages move slowly: one day would take an absurd price, so then look at a month.
        return Search(strategy, closes, isLong, 1) is var next && (strategy is not MovingAverageCross || IsNear(next, closes[^1]))
            ? next
            : Search(strategy, closes, isLong, LongRun);
    }

    private static bool IsNear(Trigger? trigger, double last) => trigger is not null && Math.Abs(trigger.Price / last - 1) <= Nearby;

    private static Trigger? Search(IStrategy strategy, ReadOnlySpan<double> closes, bool isLong, int days)
    {
        var recent = closes[^Math.Min(closes.Length, strategy.Warmup + 1)..];
        var path = new double[recent.Length + days];
        recent.CopyTo(path);
        bool Flips(double price)
        {
            path.AsSpan(path.Length - days).Fill(price);
            return strategy.WantsLong(path, isLong) != isLong;
        }

        // Dip buyers act on a fall and sell on a rise; the others do the opposite.
        var above = strategy is RsiReversion ? isLong : !isLong;
        double no = above ? closes[^1] / 10 : closes[^1] * 10, yes = above ? closes[^1] * 10 : closes[^1] / 10;
        if (Flips(no) || !Flips(yes)) return null;
        for (var i = 0; i < 50; i++)
        {
            var middle = (no + yes) / 2;
            if (Flips(middle)) yes = middle;
            else no = middle;
        }
        return new Trigger(yes, days, above);
    }
}
