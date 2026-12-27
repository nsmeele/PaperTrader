namespace PaperTrader.Core;

/// <summary>One completed trading day, or one completed hour. Daily prices are adjusted for dividends and splits.</summary>
public readonly record struct Candle(DateOnly Date, double Open, double High, double Low, double Close)
{
    /// <summary>When the hour began; null for a day.</summary>
    public DateTimeOffset? Hour { get; init; }
}

public readonly record struct Quote(string Symbol, decimal Price, DateTimeOffset Time);

/// <summary>Trading costs as fractions: 0.001 means 0.1%.</summary>
public sealed record CostModel(double Fee = 0.001, double Slippage = 0.0005)
{
    public static readonly CostModel Free = new(0, 0);
}
