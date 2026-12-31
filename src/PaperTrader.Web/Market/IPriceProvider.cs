using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>Where the live prices of an instrument come from.</summary>
public enum PriceSource { Yahoo, Coinbase }

/// <param name="Reference">Price the daily change is measured against.</param>
public sealed record PriceUpdate(Quote Quote, decimal? Reference);

/// <summary>
/// Delivers live prices from one source. To add a source, write its provider, register it in Program.cs and give
/// instruments its <see cref="PriceSource"/>. <see cref="PriceFeed"/> does the rest.
/// </summary>
public interface IPriceProvider
{
    PriceSource Source { get; }

    /// <summary>Keeps delivering prices, by asking or by listening. Ends or throws when the connection is lost.</summary>
    IAsyncEnumerable<PriceUpdate> StreamAsync(IReadOnlyList<Instrument> instruments, CancellationToken ct);
}
