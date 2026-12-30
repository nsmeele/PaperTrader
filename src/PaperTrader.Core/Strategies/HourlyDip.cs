namespace PaperTrader.Core;

/// <summary>Day trading: buy a small dip below the average of the last hours.</summary>
public sealed record HourlyDip(int Hours, int Percent) : IStrategy
{
    public static StrategyFamily Family { get; } = new("hourly", "Small dip", "Looks every hour. Buys after a small dip below the recent average.",
        new HourlyDip(24, 2),
        [.. from hours in new[] { 12, 24, 48 }
            from percent in new[] { 1, 2, 3 }
            select new HourlyDip(hours, percent)])
    {
        HourlyPick = new HourlyDip(24, 2),
    };

    private readonly BelowAverage _rule = new(Hours, Percent);

    public string Name => $"Hourly dip {Hours} ({Percent}%)";
    public int Warmup => Hours;
    public bool BuysOnFall => true;
    public bool Hourly => true;
    public Reading Read(ReadOnlySpan<double> closes) => _rule.Read(closes);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => _rule.WantsToBuy(closes);
}
