namespace PaperTrader.Web.Market;

/// <summary>Where an instrument trades, in plain words.</summary>
/// <param name="Name">Short label for the list.</param>
/// <param name="Details">Exchange, currency and opening hours, shown before buying.</param>
public sealed record Venue(string Name, string Details)
{
    public static readonly Venue Amsterdam = new("Amsterdam stock exchange", "You buy on the Amsterdam stock exchange, in euros. Open on weekdays from 9:00 to 17:30, Dutch time.");
    public static readonly Venue Xetra = new("German stock exchange (Xetra)", "You buy on the German stock exchange Xetra, in euros. Open on weekdays from 9:00 to 17:30, Dutch time.");
    public static readonly Venue Coinbase = new("Crypto platform Coinbase", "You buy at the price on Coinbase, a crypto trading platform, in euros. Open day and night.");
}

/// <param name="About">One plain line for people who are new to investing.</param>
/// <param name="Venue">The exchange or platform the price comes from.</param>
/// <param name="CoinbaseId">Set for crypto, which gets live prices from Coinbase instead of Yahoo.</param>
/// <param name="MaxQuoteAge">Older quotes mean the exchange is closed or the feed is down; no orders are filled on them.</param>
public sealed record Instrument(string Symbol, string Name, string About, Venue Venue, string? CoinbaseId, TimeSpan MaxQuoteAge)
{
    public bool IsCrypto => CoinbaseId is not null;

    /// <summary>How old the last daily candle may be before bots stop trusting it. Stocks have long weekends.</summary>
    public int MaxHistoryAgeDays => IsCrypto ? 2 : 6;

    // Yahoo quotes for European exchanges can lag by about fifteen minutes.
    private static Instrument Stock(string symbol, string name, string about, Venue venue) => new(symbol, name, about, venue, null, TimeSpan.FromMinutes(30));
    private static Instrument Crypto(string symbol, string name, string about) => new(symbol, name, about, Venue.Coinbase, symbol, TimeSpan.FromMinutes(5));

    public static readonly IReadOnlyList<Instrument> All =
    [
        Stock("ASML.AS", "ASML", "Makes machines that produce computer chips", Venue.Amsterdam),
        Stock("ADYEN.AS", "Adyen", "Handles payments for shops and apps", Venue.Amsterdam),
        Stock("INGA.AS", "ING", "Bank", Venue.Amsterdam),
        Stock("SHELL.AS", "Shell", "Oil and gas company", Venue.Amsterdam),
        Stock("IWDA.AS", "iShares MSCI World", "Fund that spreads your money over large companies worldwide", Venue.Amsterdam),
        Stock("VWCE.DE", "Vanguard All-World", "Fund that spreads your money over companies worldwide", Venue.Xetra),
        Crypto("BTC-EUR", "Bitcoin", "Digital currency, with big ups and downs"),
        Crypto("ETH-EUR", "Ethereum", "Digital currency, with big ups and downs"),
    ];

    public static Instrument Get(string symbol) => All.First(i => i.Symbol == symbol);
}
