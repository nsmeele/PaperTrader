namespace PaperTrader.Core;

/// <summary>The number a strategy looks at and the limit it compares it with.</summary>
public readonly record struct Reading(double Now, double Limit);

/// <summary>
/// A long-or-flat strategy. It only receives closes of completed days, so it cannot look ahead.
/// Implementations are stateless and therefore safe to run in parallel.
/// </summary>
public interface IStrategy
{
    string Name { get; }

    /// <summary>Number of closes needed before the strategy may give a signal.</summary>
    int Warmup { get; }

    bool WantsLong(ReadOnlySpan<double> closes, bool isLong);

    /// <summary>The numbers behind the signal, to explain it. Needs as many closes as the signal itself.</summary>
    Reading Read(ReadOnlySpan<double> closes, bool isLong) => default;
}

public sealed record BuyAndHold : IStrategy
{
    public string Name => "Buy and hold";
    public int Warmup => 0;
    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong) => true;
}

/// <summary>Trend following: long while the fast average is above the slow one.</summary>
public sealed record MovingAverageCross(int Fast, int Slow) : IStrategy
{
    public string Name => $"Moving averages {Fast}/{Slow}";
    public int Warmup => Slow;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong) =>
        new(Indicators.Average(closes[^Fast..]), Indicators.Average(closes[^Slow..]));

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (fast, slow) = Read(closes, isLong);
        return fast > slow;
    }
}

/// <summary>Mean reversion: buy when oversold, sell once the price has recovered.</summary>
public sealed record RsiReversion(int Period, double BuyBelow, double SellAbove) : IStrategy
{
    public string Name => $"RSI {Period} ({BuyBelow:0}/{SellAbove:0})";
    public int Warmup => Period * 10;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong) =>
        new(Indicators.Rsi(closes[^Warmup..], Period), isLong ? SellAbove : BuyBelow);

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (rsi, limit) = Read(closes, isLong);
        return rsi < limit;
    }
}

/// <summary>Buy on a new high over Entry days, sell on a new low over Exit days.</summary>
public sealed record Breakout(int Entry, int Exit) : IStrategy
{
    public string Name => $"Breakout {Entry}/{Exit}";
    public int Warmup => Math.Max(Entry, Exit) + 1;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong)
    {
        var previous = closes[..^1];
        return new(closes[^1], isLong ? Indicators.Min(previous[^Exit..]) : Indicators.Max(previous[^Entry..]));
    }

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (last, limit) = Read(closes, isLong);
        return isLong ? last >= limit : last > limit;
    }
}

public static class Indicators
{
    public static double Average(ReadOnlySpan<double> values)
    {
        double sum = 0;
        foreach (var v in values) sum += v;
        return sum / values.Length;
    }

    public static double Min(ReadOnlySpan<double> values)
    {
        var min = double.MaxValue;
        foreach (var v in values) min = Math.Min(min, v);
        return min;
    }

    public static double Max(ReadOnlySpan<double> values)
    {
        var max = double.MinValue;
        foreach (var v in values) max = Math.Max(max, v);
        return max;
    }

    /// <summary>Relative Strength Index with Wilder smoothing.</summary>
    public static double Rsi(ReadOnlySpan<double> closes, int period)
    {
        if (closes.Length <= period) throw new ArgumentException("Not enough closes for this period.", nameof(closes));

        double gain = 0, loss = 0;
        for (var i = 1; i < closes.Length; i++)
        {
            var change = closes[i] - closes[i - 1];
            var up = Math.Max(change, 0);
            var down = Math.Max(-change, 0);
            if (i <= period)
            {
                gain += up / period;
                loss += down / period;
            }
            else
            {
                gain = (gain * (period - 1) + up) / period;
                loss = (loss * (period - 1) + down) / period;
            }
        }

        if (gain + loss == 0) return 50;
        return 100 * gain / (gain + loss);
    }
}

public sealed record StrategyFamily(string Id, string Name, string Description, IStrategy Default, IReadOnlyList<IStrategy> Variants)
{
    public IStrategy? Find(string name) => Variants.Prepend(Default).FirstOrDefault(s => s.Name == name);
}

public static class StrategyCatalog
{
    public static readonly IReadOnlyList<StrategyFamily> All =
    [
        new("trend", "Trend following", "Holds on while the price is mostly rising and sells when that turns.",
            new MovingAverageCross(50, 200),
            [.. from fast in new[] { 5, 10, 20, 50 }
                from slow in new[] { 50, 100, 150, 200 }
                where fast < slow
                select new MovingAverageCross(fast, slow)]),
        new("rsi", "Buying the dip", "Buys after a sharp fall and sells once the price recovers.",
            new RsiReversion(14, 30, 55),
            [.. from period in new[] { 7, 14, 21 }
                from buy in new[] { 25d, 30d, 35d }
                from sell in new[] { 50d, 60d, 70d }
                select new RsiReversion(period, buy, sell)]),
        new("breakout", "Breakout", "Buys when the price hits a new high and sells when it hits a new low.",
            new Breakout(55, 20),
            [.. from entry in new[] { 20, 55, 100, 200 }
                from exit in new[] { 10, 20, 50 }
                where exit < entry
                select new Breakout(entry, exit)]),
    ];

    public static StrategyFamily Get(string id) => All.First(f => f.Id == id);

    /// <summary>Finds a variant by its name, which is unique and also how bots are stored.</summary>
    public static IStrategy? Find(string name) =>
        All.Select(f => f.Find(name)).FirstOrDefault(s => s is not null);

    public static StrategyFamily? FamilyOf(string name) =>
        All.FirstOrDefault(f => f.Find(name) is not null);
}
