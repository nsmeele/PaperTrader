namespace PaperTrader.Core;

/// <summary>Buy when oversold.</summary>
public sealed record RsiReversion(int Period, double BuyBelow) : IStrategy
{
    public static StrategyFamily Family { get; } = new("rsi", "Buying the dip", "Buys after a sharp fall.",
        new RsiReversion(14, 30),
        [.. from period in new[] { 7, 14, 21 }
            from buy in new[] { 25d, 30d, 35d }
            select new RsiReversion(period, buy)])
    {
        HourlyPick = new OnHours(new RsiReversion(14, 30)),
    };

    public string Name => $"RSI {Period} ({BuyBelow:0})";
    public int Warmup => Period * 10;
    public bool BuysOnFall => true;
    public Reading Read(ReadOnlySpan<double> closes) => new(Indicators.Rsi(closes[^Warmup..], Period), BuyBelow);
    public bool WantsToBuy(ReadOnlySpan<double> closes) => Read(closes) is var (rsi, limit) && rsi < limit;
}
