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

    /// <summary>True when a fall is the reason to buy and a rise the reason to sell.</summary>
    bool BuysOnFall => false;

    /// <summary>True when it decides on completed hours; the closes it receives are then hourly.</summary>
    bool Hourly => false;

    bool WantsLong(ReadOnlySpan<double> closes, bool isLong);

    /// <summary>The strategy that decides after these closes: itself, unless it picks another one each day.</summary>
    IStrategy Choose(ReadOnlySpan<double> closes) => this;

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
    public bool BuysOnFall => true;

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

/// <summary>Momentum: long while the price is higher than it was a number of days ago.</summary>
public sealed record Momentum(int Days) : IStrategy
{
    public string Name => $"Momentum {Days}";
    public int Warmup => Days + 1;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong) => new(closes[^1], closes[^(Days + 1)]);

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (last, before) = Read(closes, isLong);
        return last > before;
    }
}

/// <summary>Mean reversion: buy well below the average price, sell once the price is back at the average.</summary>
public sealed record BelowAverage(int Days, int Percent) : IStrategy
{
    public string Name => $"Below average {Days} ({Percent}%)";
    public int Warmup => Days;
    public bool BuysOnFall => true;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong)
    {
        var average = Indicators.Average(closes[^Days..]);
        return new(closes[^1], isLong ? average : average * (1 - Percent / 100d));
    }

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (last, limit) = Read(closes, isLong);
        return last < limit;
    }
}

/// <summary>Buy after Falls falling days in a row, sell after Rises rising days in a row.</summary>
public sealed record Streak(int Falls, int Rises) : IStrategy
{
    public string Name => $"Streak {Falls}/{Rises}";
    public int Warmup => Math.Max(Falls, Rises) + 1;
    public bool BuysOnFall => true;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong) =>
        new(Indicators.DaysInARow(closes, rising: isLong), isLong ? Rises : Falls);

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (days, limit) = Read(closes, isLong);
        return isLong ? days < limit : days >= limit;
    }
}

/// <summary>Day trading: buy a small dip below the average of the last hours, sell once the price is back at it.</summary>
public sealed record HourlyDip(int Hours, int Percent) : IStrategy
{
    public string Name => $"Hourly dip {Hours} ({Percent}%)";
    public int Warmup => Hours;
    public bool BuysOnFall => true;
    public bool Hourly => true;

    public Reading Read(ReadOnlySpan<double> closes, bool isLong)
    {
        var average = Indicators.Average(closes[^Hours..]);
        return new(closes[^1], isLong ? average : average * (1 - Percent / 100d));
    }

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong)
    {
        var (last, limit) = Read(closes, isLong);
        return last < limit;
    }
}

/// <summary>Never buys, and sells what is held.</summary>
public sealed record StayOut : IStrategy
{
    public string Name => "Stay out";
    public int Warmup => 0;
    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong) => false;
}

/// <summary>
/// Follows, each day anew, the daily strategy that would have earned most over the last Days days.
/// Stays out when none of them made a profit after costs.
/// </summary>
public sealed record BestRule(int Days) : IStrategy
{
    private static readonly StayOut None = new();
    private static readonly CostModel Costs = new();

    public string Name => $"Best rule {Days}";
    public int Warmup => StrategyCatalog.Pickable.Max(s => s.Warmup) + Days;

    public IStrategy Choose(ReadOnlySpan<double> closes)
    {
        IStrategy best = None;
        var most = 1d;
        foreach (var strategy in StrategyCatalog.Pickable)
        {
            var growth = Growth(strategy, closes);
            if (growth > most) (best, most) = (strategy, growth);
        }
        return best;
    }

    public bool WantsLong(ReadOnlySpan<double> closes, bool isLong) => Choose(closes).WantsLong(closes, isLong);

    public Reading Read(ReadOnlySpan<double> closes, bool isLong) => Choose(closes).Read(closes, isLong);

    /// <summary>What one euro became over the last Days days. Trades at the close that gave the signal, as opens are unknown here.</summary>
    private double Growth(IStrategy strategy, ReadOnlySpan<double> closes)
    {
        var growth = 1d;
        var isLong = false;
        for (var i = closes.Length - Days; i < closes.Length; i++)
        {
            var wantsLong = strategy.WantsLong(closes[..i], isLong);
            if (wantsLong != isLong) growth *= 1 - Costs.Fee - Costs.Slippage;
            isLong = wantsLong;
            if (isLong) growth *= closes[i] / closes[i - 1];
        }
        return growth;
    }
}

public static class Indicators
{
    /// <summary>Number of days up to the last one that all closed higher, or all lower, than the day before.</summary>
    public static int DaysInARow(ReadOnlySpan<double> closes, bool rising)
    {
        var days = 0;
        for (var i = closes.Length - 1; i > 0 && (rising ? closes[i] > closes[i - 1] : closes[i] < closes[i - 1]); i--) days++;
        return days;
    }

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
    public bool Hourly => Default.Hourly;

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
        new("momentum", "Riding the rise", "Buys when the price is higher than a while ago and sells when it is lower.",
            new Momentum(120),
            [.. new[] { 20, 60, 90, 120, 180, 250 }.Select(days => new Momentum(days))]),
        new("average", "Cheaper than usual", "Buys when the price is well below its recent average and sells once it is back.",
            new BelowAverage(50, 5),
            [.. from days in new[] { 20, 50, 100 }
                from percent in new[] { 3, 5, 10, 15 }
                select new BelowAverage(days, percent)]),
        new("streak", "Several falls in a row", "Buys after a few falling days in a row and sells after a few rising days.",
            new Streak(3, 2),
            [.. from falls in new[] { 2, 3, 4, 5 }
                from rises in new[] { 1, 2, 3 }
                select new Streak(falls, rises)]),
        new("hourly", "Day trading", "Looks every hour. Buys after a small dip and sells once the price is back at its recent average.",
            new HourlyDip(24, 2),
            [.. from hours in new[] { 12, 24, 48 }
                from percent in new[] { 1, 2, 3 }
                select new HourlyDip(hours, percent)]),
        new("best", "Best rule of the day", "Checks every day which of the daily rules would have earned most lately, and follows that one. Buys nothing if none of them made a profit.",
            new BestRule(120),
            [.. new[] { 60, 120, 250 }.Select(days => new BestRule(days))]),
    ];

    /// <summary>The families that decide once a day, and can be compared over the same ten years.</summary>
    public static readonly IReadOnlyList<StrategyFamily> Daily = [.. All.Where(f => !f.Hourly)];

    /// <summary>What <see cref="BestRule"/> picks from.</summary>
    public static readonly IReadOnlyList<IStrategy> Pickable = [.. Daily.Select(f => f.Default).Where(s => s is not BestRule)];

    public static StrategyFamily Get(string id) => All.First(f => f.Id == id);

    /// <summary>Finds a variant by its name, which is unique and also how bots are stored.</summary>
    public static IStrategy? Find(string name) =>
        All.Select(f => f.Find(name)).FirstOrDefault(s => s is not null);

    public static StrategyFamily? FamilyOf(string name) =>
        All.FirstOrDefault(f => f.Find(name) is not null);
}
