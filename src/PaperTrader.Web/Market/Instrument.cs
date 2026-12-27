namespace PaperTrader.Web.Market;

/// <param name="About">One plain line for people who are new to investing.</param>
/// <param name="CoinbaseId">Set for crypto, which gets live prices from Coinbase instead of Yahoo.</param>
/// <param name="MaxQuoteAge">Older quotes mean the exchange is closed or the feed is down; no orders are filled on them.</param>
public sealed record Instrument(string Symbol, string Name, string About, string? CoinbaseId, TimeSpan MaxQuoteAge)
{
    public bool IsCrypto => CoinbaseId is not null;

    /// <summary>How old the last daily candle may be before bots stop trusting it. Stocks have long weekends.</summary>
    public int MaxHistoryAgeDays => IsCrypto ? 2 : 6;

    // Yahoo quotes for European exchanges can lag by about fifteen minutes.
    private static Instrument Stock(string symbol, string name, string about) => new(symbol, name, about, null, TimeSpan.FromMinutes(30));
    private static Instrument Crypto(string symbol, string name, string about) => new(symbol, name, about, symbol, TimeSpan.FromMinutes(5));

    public static readonly IReadOnlyList<Instrument> All =
    [
        Stock("ASML.AS", "ASML", "Makes machines that produce computer chips"),
        Stock("ADYEN.AS", "Adyen", "Handles payments for shops and apps"),
        Stock("INGA.AS", "ING", "Bank"),
        Stock("SHELL.AS", "Shell", "Oil and gas company"),
        Stock("IWDA.AS", "iShares MSCI World", "Fund that spreads your money over large companies worldwide"),
        Stock("VWCE.DE", "Vanguard All-World", "Fund that spreads your money over companies worldwide"),
        Crypto("BTC-EUR", "Bitcoin", "Digital currency, with big ups and downs"),
        Crypto("ETH-EUR", "Ethereum", "Digital currency, with big ups and downs"),
    ];

    public static Instrument Get(string symbol) => All.First(i => i.Symbol == symbol);
}
