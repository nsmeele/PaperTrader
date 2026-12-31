using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>The price at one moment.</summary>
public readonly record struct PricePoint(DateTimeOffset Time, double Price);

/// <summary>Delivers past prices, of every instrument. The bots decide on these, and the charts and tests show them.</summary>
public interface IHistoryProvider
{
    /// <summary>Completed days, about ten years.</summary>
    Task<IReadOnlyList<Candle>> GetHistoryAsync(string symbol, CancellationToken ct);

    /// <summary>Completed hours: all there are, or only the last three months.</summary>
    Task<IReadOnlyList<Candle>> GetHoursAsync(string symbol, bool all, CancellationToken ct);

    /// <summary>The price every five minutes: the past 24 hours for crypto, the last trading day for the rest.</summary>
    Task<IReadOnlyList<PricePoint>> GetDayAsync(Instrument instrument, CancellationToken ct);
}
