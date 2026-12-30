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
/// <param name="Group">Heading it is listed under.</param>
/// <param name="Venue">The exchange or platform the price comes from.</param>
/// <param name="Source">Who delivers the live prices.</param>
/// <param name="IsCrypto">Trades day and night, unlike the rest.</param>
/// <param name="MaxQuoteAge">Older quotes mean the exchange is closed or the feed is down; no orders are filled on them.</param>
public sealed record Instrument(string Symbol, string Name, string About, string Group, Venue Venue, PriceSource Source, bool IsCrypto, TimeSpan MaxQuoteAge)
{
    /// <summary>How old the last daily candle may be before bots stop trusting it. Stocks have long weekends.</summary>
    public int MaxHistoryAgeDays => IsCrypto ? 2 : 6;

    // Yahoo quotes for European exchanges can lag by about fifteen minutes.
    private static Instrument Stock(string symbol, string name, string about, Venue venue) => new(symbol, name, about, "Companies", venue, PriceSource.Yahoo, IsCrypto: false, TimeSpan.FromMinutes(30));
    private static Instrument Fund(string symbol, string name, string about, Venue venue) => Stock(symbol, name, about, venue) with { Group = "Funds and gold" };
    private static Instrument Crypto(string symbol, string name, string about) => new(symbol, name, about, "Crypto", Venue.Coinbase, PriceSource.Coinbase, IsCrypto: true, TimeSpan.FromMinutes(5));

    // Only coins that trade often enough in euros on Coinbase: without a trade in MaxQuoteAge there is no fresh price.
    // One unknown coin makes Coinbase refuse all of them, so check new ones first.
    public static readonly IReadOnlyList<Instrument> All =
    [
        Stock("ASML.AS", "ASML", "Makes machines that produce computer chips", Venue.Amsterdam),
        Stock("ADYEN.AS", "Adyen", "Handles payments for shops and apps", Venue.Amsterdam),
        Stock("AD.AS", "Ahold Delhaize", "Supermarkets, such as Albert Heijn", Venue.Amsterdam),
        Stock("HEIA.AS", "Heineken", "Brews beer", Venue.Amsterdam),
        Stock("INGA.AS", "ING", "Bank", Venue.Amsterdam),
        Stock("KPN.AS", "KPN", "Phone and internet provider", Venue.Amsterdam),
        Stock("PHIA.AS", "Philips", "Makes equipment for hospitals", Venue.Amsterdam),
        Stock("SHELL.AS", "Shell", "Oil and gas company", Venue.Amsterdam),
        Stock("UNA.AS", "Unilever", "Makes food and personal care products", Venue.Amsterdam),
        Stock("ABEA.DE", "Alphabet", "The company behind Google and YouTube", Venue.Xetra),
        Stock("AMZ.DE", "Amazon", "Online shop that also rents out computing power", Venue.Xetra),
        Stock("APC.DE", "Apple", "Makes the iPhone and Mac", Venue.Xetra),
        Stock("MSF.DE", "Microsoft", "Makes Windows and Office", Venue.Xetra),
        Stock("SAP.DE", "SAP", "Makes software for businesses", Venue.Xetra),
        Stock("TL0.DE", "Tesla", "Makes electric cars", Venue.Xetra),
        Fund("IWDA.AS", "iShares MSCI World", "Fund that spreads your money over large companies worldwide", Venue.Amsterdam),
        Fund("VWCE.DE", "Vanguard All-World", "Fund that spreads your money over companies worldwide", Venue.Xetra),
        Fund("VUSA.AS", "Vanguard S&P 500", "Fund that spreads your money over 500 large American companies", Venue.Amsterdam),
        Fund("4GLD.DE", "Xetra-Gold", "Follows the price of gold", Venue.Xetra),
        Crypto("BTC-EUR", "Bitcoin", "Digital currency, with big ups and downs"),
        Crypto("ETH-EUR", "Ethereum", "Digital currency, with big ups and downs"),
        Crypto("SOL-EUR", "Solana", "Digital currency, with big ups and downs"),
        Crypto("XRP-EUR", "XRP", "Digital currency, with big ups and downs"),
        Crypto("ADA-EUR", "Cardano", "Digital currency, with big ups and downs"),
        Crypto("DOT-EUR", "Polkadot", "Digital currency, with big ups and downs"),
    ];

    public static Instrument Get(string symbol) => All.First(i => i.Symbol == symbol);
}
