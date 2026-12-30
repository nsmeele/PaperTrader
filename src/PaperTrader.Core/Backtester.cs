namespace PaperTrader.Core;

public sealed record BacktestOptions(double StartCapital = 10_000, CostModel? Costs = null, double? StopLoss = null, double? TakeProfit = null)
{
    /// <summary>Sells at the same profit and loss, as the bots do.</summary>
    public static BacktestOptions LikeBots(decimal sellAt) => new(StopLoss: (double)sellAt, TakeProfit: (double)sellAt);

    public CostModel EffectiveCosts => Costs ?? new CostModel();
}

public readonly record struct EquityPoint(DateOnly Date, double Equity);

public sealed record BacktestResult(
    string Strategy,
    IReadOnlyList<EquityPoint> Curve,
    double TotalReturn,
    double AnnualReturn,
    double MaxDrawdown,
    double Sharpe,
    int Orders,
    double CostsPaid);

public static class Backtester
{
    /// <summary>
    /// Runs a strategy over candles[from..to]. The signal uses closes up to and including yesterday
    /// and is executed at today's open. It sells at the profit or loss in the options, and keeps what it has without them. Candles before <paramref name="from"/> only serve as warm-up.
    /// </summary>
    public static BacktestResult Run(IReadOnlyList<Candle> candles, IStrategy strategy, BacktestOptions options, int from = 0, int? to = null)
    {
        var end = to ?? candles.Count;
        if (from < 0 || end > candles.Count || end - from < 2)
            throw new ArgumentException("A backtest needs at least two candles.");

        if (options.TakeProfit is { } sellAt) strategy = strategy.SellingAt(sellAt);
        var closes = candles.Select(c => c.Close).ToArray();
        var costs = options.EffectiveCosts;
        var cash = options.StartCapital;
        double shares = 0, entryPrice = 0, costsPaid = 0;
        var orders = 0;
        var blocked = false;
        var curve = new List<EquityPoint>(end - from);

        void Sell(double price)
        {
            var fill = price * (1 - costs.Slippage);
            var fee = shares * fill * costs.Fee;
            costsPaid += fee + shares * (price - fill);
            cash += shares * fill - fee;
            shares = 0;
            orders++;
        }

        for (var i = from; i < end; i++)
        {
            var today = candles[i];
            var wantsToBuy = shares == 0 && i >= strategy.Warmup && strategy.WantsToBuy(closes.AsSpan(0, i));
            if (shares == 0 && !wantsToBuy) blocked = false;

            if (wantsToBuy && !blocked)
            {
                entryPrice = today.Open * (1 + costs.Slippage);
                shares = cash / (entryPrice * (1 + costs.Fee));
                costsPaid += shares * entryPrice * costs.Fee + shares * (entryPrice - today.Open);
                cash = 0;
                orders++;
            }

            if (shares > 0)
            {
                // A candle doesn't tell whether its high or its low came first. When both limits were hit, the loss is
                // assumed to be first.
                var floor = options.StopLoss is { } stop ? entryPrice * (1 - stop) : 0;
                var target = options.TakeProfit is { } profit ? entryPrice * (1 + profit) : double.PositiveInfinity;
                if (today.Low <= floor)
                {
                    // A gap below the stop fills at the open, not at the stop price.
                    Sell(Math.Min(today.Open, floor));
                    blocked = true;
                }
                else if (today.High >= target)
                {
                    Sell(Math.Max(today.Open, target));
                    blocked = true;
                }
            }

            // One point per day, also when the candles are hours.
            if (curve.Count > 0 && curve[^1].Date == today.Date) curve.RemoveAt(curve.Count - 1);
            curve.Add(new EquityPoint(today.Date, cash + shares * today.Close));
        }

        return Summarise(strategy.Name, curve, options.StartCapital, orders, costsPaid);
    }

    private static BacktestResult Summarise(string name, List<EquityPoint> curve, double start, int orders, double costsPaid)
    {
        double peak = start, maxDrawdown = 0, sum = 0, sumSquares = 0, previous = start;
        foreach (var point in curve)
        {
            peak = Math.Max(peak, point.Equity);
            maxDrawdown = Math.Max(maxDrawdown, 1 - point.Equity / peak);
            var r = point.Equity / previous - 1;
            sum += r;
            sumSquares += r * r;
            previous = point.Equity;
        }

        var n = curve.Count;
        var years = Math.Max((curve[^1].Date.DayNumber - curve[0].Date.DayNumber) / 365.25, 1 / 365.25);
        var mean = sum / n;
        var deviation = Math.Sqrt(Math.Max(sumSquares / n - mean * mean, 0));
        var growth = curve[^1].Equity / start;

        return new BacktestResult(
            name, curve,
            TotalReturn: growth - 1,
            AnnualReturn: Math.Pow(growth, 1 / years) - 1,
            MaxDrawdown: maxDrawdown,
            Sharpe: deviation < 1e-12 ? 0 : mean / deviation * Math.Sqrt(n / years),
            orders, costsPaid);
    }
}

/// <param name="Training">Best variant on the period it was selected on. Flattering by construction.</param>
/// <param name="Unseen">The same variant on later data that played no part in the selection.</param>
public sealed record OptimisationResult(
    IStrategy Best, int VariantsTested, DateOnly SplitDate,
    BacktestResult Training, BacktestResult Unseen, BacktestResult UnseenBuyAndHold)
{
    public bool BeatsBuyAndHold => Unseen.TotalReturn > UnseenBuyAndHold.TotalReturn;
}

public static class Optimiser
{
    /// <summary>About three years; with less history the result means little.</summary>
    public const int MinimumCandles = 750;

    /// <summary>Tests all variants in parallel on the first part of the data and judges the winner on the rest.</summary>
    public static OptimisationResult Run(IReadOnlyList<Candle> candles, StrategyFamily family, BacktestOptions options,
        double trainingShare = 0.7, CancellationToken cancellationToken = default)
    {
        var split = (int)(candles.Count * trainingShare);
        var results = new BacktestResult[family.Variants.Count];

        Parallel.For(0, results.Length, new ParallelOptions { CancellationToken = cancellationToken },
            i => results[i] = Backtester.Run(candles, family.Variants[i], options, 0, split));

        var best = Enumerable.Range(0, results.Length).MaxBy(i => results[i].Sharpe);
        var strategy = family.Variants[best];

        return new OptimisationResult(
            strategy, results.Length, candles[split].Date,
            results[best],
            Backtester.Run(candles, strategy, options, split),
            Backtester.Run(candles, new BuyAndHold(), options with { StopLoss = null, TakeProfit = null }, split));
    }
}
