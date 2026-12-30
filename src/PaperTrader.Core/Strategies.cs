using System.Text.RegularExpressions;

namespace PaperTrader.Core;

/// <summary>The number a strategy looks at and the limit it compares it with.</summary>
public readonly record struct Reading(double Now, double Limit);

/// <summary>The strategy that decides now.</summary>
/// <param name="Growth">What one euro would have become with it lately, costs included; 1 when nothing was compared.</param>
public readonly record struct Choice(IStrategy Strategy, double Growth = 1);

/// <summary>
/// Says when to buy, and nothing else: every position is sold at a fixed profit or loss.
/// It only receives closes of completed days or hours, so it cannot look ahead.
/// Implementations are stateless and therefore safe to run in parallel.
/// </summary>
public interface IStrategy
{
    string Name { get; }

    /// <summary>Number of closes needed before the strategy may give a signal.</summary>
    int Warmup { get; }

    /// <summary>True when a fall is the reason to buy.</summary>
    bool BuysOnFall => false;

    /// <summary>True when it decides on completed hours; the closes it receives are then hourly.</summary>
    bool Hourly => false;

    bool WantsToBuy(ReadOnlySpan<double> closes);

    /// <summary>The strategy that decides after these closes: itself, unless it picks another one each day or hour.</summary>
    Choice Choose(ReadOnlySpan<double> closes) => new(this);

    /// <summary>The same strategy, for bots that sell at this profit and loss. Only matters when it compares results.</summary>
    IStrategy SellingAt(double change) => this;

    /// <summary>The numbers behind the signal, to explain it. Needs as many closes as the signal itself.</summary>
    Reading Read(ReadOnlySpan<double> closes) => default;
}

public sealed record BuyAndHold : IStrategy
{
    public string Name => "Buy and hold";
    public int Warmup => 0;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => true;
}

/// <summary>Trend following: buy while the fast average is above the slow one.</summary>
public sealed record MovingAverageCross(int Fast, int Slow) : IStrategy
{
    public string Name => $"Moving averages {Fast}/{Slow}";
    public int Warmup => Slow;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.Average(closes[^Fast..]), Indicators.Average(closes[^Slow..]));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (fast, slow) && fast > slow;
}

/// <summary>Buy when oversold.</summary>
public sealed record RsiReversion(int Period, double BuyBelow) : IStrategy
{
    public string Name => $"RSI {Period} ({BuyBelow:0})";
    public int Warmup => Period * 10;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.Rsi(closes[^Warmup..], Period), BuyBelow);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (rsi, limit) && rsi < limit;
}

/// <summary>Buy on a new high over a number of days.</summary>
public sealed record Breakout(int Days) : IStrategy
{
    public string Name => $"Breakout {Days}";
    public int Warmup => Days + 1;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], Indicators.Max(closes[..^1][^Days..]));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, highest) && last > highest;
}

/// <summary>Momentum: buy while the price is higher than it was a number of days ago.</summary>
public sealed record Momentum(int Days) : IStrategy
{
    public string Name => $"Momentum {Days}";
    public int Warmup => Days + 1;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], closes[^(Days + 1)]);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, before) && last > before;
}

/// <summary>Buy well below the average price.</summary>
public sealed record BelowAverage(int Days, int Percent) : IStrategy
{
    public string Name => $"Below average {Days} ({Percent}%)";
    public int Warmup => Days;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(closes[^1], Indicators.Average(closes[^Days..]) * (1 - Percent / 100d));
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (last, limit) && last < limit;
}

/// <summary>Buy after a number of falling days in a row.</summary>
public sealed record Streak(int Falls) : IStrategy
{
    public string Name => $"Streak {Falls}";
    public int Warmup => Falls + 1;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.FallsInARow(closes), Falls);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (falls, limit) && falls >= limit;
}

/// <summary>Day trading: buy a small dip below the average of the last hours.</summary>
public sealed record HourlyDip(int Hours, int Percent) : IStrategy
{
    private readonly BelowAverage _rule = new(Hours, Percent);

    public string Name => $"Hourly dip {Hours} ({Percent}%)";
    public int Warmup => Hours;
    public bool BuysOnFall => true;
    public bool Hourly => true;
    public Reading Read(ReadOnlySpan<double> closes) => _rule.Read(closes);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => _rule.WantsToBuy(closes);
}

/// <summary>Never buys.</summary>
public sealed record StayOut : IStrategy
{
    public string Name => "Stay out";
    public int Warmup => 0;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => false;
}

/// <summary>Applies a daily rule to hours: every day in it becomes an hour.</summary>
public sealed record OnHours(IStrategy Rule) : IStrategy
{
    public const string Prefix = "Hourly: ";

    public string Name => Prefix + Rule.Name;
    public int Warmup => Rule.Warmup;
    public bool BuysOnFall => Rule.BuysOnFall;
    public bool Hourly => true;
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Rule.WantsToBuy(closes);
    public Reading Read(ReadOnlySpan<double> closes) => Rule.Read(closes);
}

/// <summary>
/// Follows, each day or hour anew, the strategy that would have earned most over the last Period days or hours.
/// Buys nothing when none of them made a profit after costs.
/// </summary>
public sealed record BestRule(int Period, bool Hourly = false) : IStrategy
{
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
                var wantsToBuy = strategy.WantsToBuy(closes[..i]);
                blocked &= wantsToBuy;
                if (!wantsToBuy || blocked) continue;
                paid = closes[i - 1];
                growth *= cost;
            }
            growth *= closes[i] / closes[i - 1];
            if (Math.Abs(closes[i] / paid - 1) < SellAt) continue;
            growth *= cost;
            (paid, blocked) = (0, true);
        }
        return growth;
    }
}

public static class Indicators
{
    /// <summary>Number of days up to the last one that all closed lower than the day before.</summary>
    public static int FallsInARow(ReadOnlySpan<double> closes)
    {
        var days = 0;
        for (var i = closes.Length - 1; i > 0 && closes[i] < closes[i - 1]; i--) days++;
        return days;
    }

    public static double Average(ReadOnlySpan<double> values)
    {
        double sum = 0;
        foreach (var v in values) sum += v;
        return sum / values.Length;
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

public static partial class StrategyCatalog
{
    public static readonly IReadOnlyList<StrategyFamily> All =
    [
        new("trend", "Trend following", "Buys while the price is mostly rising.",
            new MovingAverageCross(50, 200),
            [.. from fast in new[] { 5, 10, 20, 50 }
                from slow in new[] { 50, 100, 150, 200 }
                where fast < slow
                select new MovingAverageCross(fast, slow)]),
        new("rsi", "Buying the dip", "Buys after a sharp fall.",
            new RsiReversion(14, 30),
            [.. from period in new[] { 7, 14, 21 }
                from buy in new[] { 25d, 30d, 35d }
                select new RsiReversion(period, buy)]),
        new("breakout", "Breakout", "Buys when the price hits a new high.",
            new Breakout(55),
            [.. new[] { 20, 55, 100, 200 }.Select(days => new Breakout(days))]),
        new("momentum", "Riding the rise", "Buys when the price is higher than a while ago.",
            new Momentum(120),
            [.. new[] { 20, 60, 90, 120, 180, 250 }.Select(days => new Momentum(days))]),
        new("average", "Cheaper than usual", "Buys when the price is well below its recent average.",
            new BelowAverage(50, 5),
            [.. from days in new[] { 20, 50, 100 }
                from percent in new[] { 3, 5, 10, 15 }
                select new BelowAverage(days, percent)]),
        new("streak", "Several falls in a row", "Buys after a few falling days in a row.",
            new Streak(3),
            [.. new[] { 2, 3, 4, 5 }.Select(falls => new Streak(falls))]),
        new("hourly", "Small dip", "Looks every hour. Buys after a small dip below the recent average.",
            new HourlyDip(24, 2),
            [.. from hours in new[] { 12, 24, 48 }
                from percent in new[] { 1, 2, 3 }
                select new HourlyDip(hours, percent)]),
        new("best", "Best rule of the day", "Checks every day which of the daily rules would have earned most lately, and follows that one. Buys nothing if none of them made a profit.",
            new BestRule(120),
            [.. new[] { 60, 120, 250 }.Select(days => new BestRule(days))]),
        new("besthour", "Best rule of the hour", "Follows the hourly rule that would have earned most lately. Meant for experimenting: in a test on two years of prices it lost money.",
            new BestRule(120, Hourly: true),
            [.. new[] { 60, 120, 240 }.Select(hours => new BestRule(hours, Hourly: true))]),
    ];

    /// <summary>The families that decide once a day, and can be compared over the same ten years.</summary>
    public static readonly IReadOnlyList<StrategyFamily> Daily = [.. All.Where(f => !f.Hourly)];

    /// <summary>What <see cref="BestRule"/> picks from each day.</summary>
    public static readonly IReadOnlyList<IStrategy> Pickable = [.. Daily.Select(f => f.Default).Where(s => s is not BestRule)];

    /// <summary>What <see cref="BestRule"/> picks from each hour. Shorter than the daily rules, to react within a day or two.</summary>
    public static readonly IReadOnlyList<IStrategy> PickableHourly =
    [
        new HourlyDip(24, 2),
        new OnHours(new MovingAverageCross(10, 50)),
        new OnHours(new RsiReversion(14, 30)),
        new OnHours(new Breakout(20)),
        new OnHours(new Momentum(20)),
        new OnHours(new Streak(3)),
    ];

    public static StrategyFamily Get(string id) => All.First(f => f.Id == id);

    /// <summary>Finds a variant by its name, which is unique and also how bots are stored.</summary>
    public static IStrategy? Find(string name) => FindCurrent(CurrentName(name));

    /// <summary>
    /// Rules used to decide when to sell as well, and had that in their name: "Breakout 55/20", "Streak 3/2" and
    /// "RSI 14 (30/55)". Those names are still in existing databases.
    /// </summary>
    public static string CurrentName(string name) => OldName().Replace(name, "$1$2");

    [GeneratedRegex(@"\b((?:Breakout|Streak) \d+|RSI \d+ \(\d+)/\d+(\)?)$")]
    private static partial Regex OldName();

    private static IStrategy? FindCurrent(string name) =>
        !IsOnHours(name) ? All.Select(f => f.Find(name)).FirstOrDefault(s => s is not null)
        : Find(DailyName(name)) is { } rule ? new OnHours(rule)
        : null;

    public static StrategyFamily? FamilyOf(string name) =>
        All.FirstOrDefault(f => f.Find(DailyName(CurrentName(name))) is not null);

    public static bool IsOnHours(string name) => name.StartsWith(OnHours.Prefix, StringComparison.Ordinal);

    private static string DailyName(string name) => IsOnHours(name) ? name[OnHours.Prefix.Length..] : name;
}
