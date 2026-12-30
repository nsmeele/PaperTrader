using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using PaperTrader.Core;
using PaperTrader.Web.Components.Pages;
using PaperTrader.Web.Market;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

/// <summary>Uses the pages the way a visitor does, on top of a real engine.</summary>
public sealed class ScreenTests : IAsyncLifetime
{
    private const string Btc = "BTC-EUR";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private sealed class FakeHistory : IHistoryProvider
    {
        public bool Fails { get; set; }
        public IReadOnlyList<Candle> Candles { get; } = [.. Enumerable.Range(0, 900).Select(i =>
        {
            var price = 100 + i * 0.1 + 10 * Math.Sin(i / 15d);
            return new Candle(new DateOnly(2026, 6, 9).AddDays(i - 899), price, price, price, price);
        })];

        public Task<IReadOnlyList<Candle>> GetHistoryAsync(string symbol, CancellationToken ct) =>
            Fails ? throw new IOException("no connection") : Task.FromResult(Candles);
        public Task<IReadOnlyList<Candle>> GetHoursAsync(string symbol, bool all, CancellationToken ct) => GetHistoryAsync(symbol, ct);
        public Task<IReadOnlyList<PricePoint>> GetDayAsync(Instrument instrument, CancellationToken ct) => Task.FromResult<IReadOnlyList<PricePoint>>([]);
    }

    private readonly Clock _clock = new();
    private readonly TestDatabase _database = new();
    private readonly FakeHistory _history = new();
    private readonly BunitContext _browser = new();
    private readonly TradingEngine _engine;

    public ScreenTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
        _engine = new TradingEngine(new AccountStore(_database), _clock, NullLogger<TradingEngine>.Instance);
        _browser.JSInterop.Mode = JSRuntimeMode.Loose;
        _browser.Services.AddLogging().AddLocalization()
            .AddSingleton<TimeProvider>(_clock).AddSingleton(_engine)
            .AddSingleton<IHistoryProvider>(_history).AddSingleton<HistoryStore>();
    }

    public async Task InitializeAsync()
    {
        await _engine.StartAsync(default);
        await Price(100);
    }

    public async Task DisposeAsync()
    {
        await _browser.DisposeAsync();
        await _engine.StopAsync(default);
        _engine.Dispose();
        _database.Dispose();
    }

    /// <summary>Returns once the engine has handled the price.</summary>
    private async Task Price(decimal price, string symbol = Btc)
    {
        _engine.OnPrice(new PriceUpdate(new Quote(symbol, price, _clock.Now), null));
        await _engine.SetBotAsync("ETH-EUR", null).WaitAsync(Patience);
    }

    private InstrumentView View(string symbol = Btc) => _engine.Snapshot!.Instruments.Single(i => i.Instrument.Symbol == symbol);

    private IRenderedComponent<Details> OpenDetails(string symbol = Btc) => _browser.Render<Details>(p => p.Add(d => d.Symbol, symbol));

    private static void Click<T>(IRenderedComponent<T> page, string button) where T : IComponent =>
        page.FindAll("button").First(b => b.TextContent.Trim() == button).Click();

    private static void Shows<T>(IRenderedComponent<T> page, string text) where T : IComponent =>
        page.WaitForAssertion(() => Assert.Contains(text, string.Concat(page.Nodes.Select(n => n.TextContent))), Patience);

    [Fact]
    public void Buying_and_selling_by_hand()
    {
        var page = OpenDetails();
        page.Find("input[type=number]").Change("1500");
        page.Find("aside.trade section form").Submit();
        Shows(page, "Bought €1,500.00 of Bitcoin.");
        Assert.InRange(View().Paid, 1499.99m, 1500m);

        Click(page, "Sell all");
        Shows(page, "Sold all your Bitcoin. You made a loss of");
        Assert.Null(View().Position);
    }

    [Fact]
    public void Refused_order_says_why()
    {
        var page = OpenDetails();
        page.Find("input[type=number]").Change("4000");
        page.Find("aside.trade section form").Submit();
        Shows(page, "That is over the limit of 25% per position. You can buy up to €2,500.00.");
        Assert.Null(View().Position);
        // The form can be used again.
        page.Find("input[type=number]").Change("100");
        page.Find("aside.trade section form").Submit();
        Shows(page, "Bought €100.00 of Bitcoin.");
    }

    [Fact]
    public void Without_a_price_nothing_can_be_bought()
    {
        var page = OpenDetails("ASML.AS");
        Shows(page, "Waiting for the first price.");
        Assert.True(page.Find("aside.trade button.primary").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Full_position_can_only_be_sold()
    {
        await _engine.BuyAsync(Btc, 2500);
        await Price(120);
        var page = OpenDetails();
        Shows(page, "This position is already at the limit of 25% of your account.");
        Assert.Empty(page.FindAll("input[type=number]"));
        Assert.Contains(page.FindAll("button"), b => b.TextContent == "Sell all");
    }

    [Fact]
    public void Starting_and_stopping_a_bot()
    {
        var page = OpenDetails();
        page.Find("aside.trade select").Change("Breakout 55");
        page.Find("aside.trade details form").Submit();
        Shows(page, "The bot is running: Breakout.");
        Shows(page, "What the bot is doing");
        Assert.Empty(page.FindAll("input[type=number]"));

        Click(page, "Stop bot");
        Shows(page, "The bot has stopped.");
        Assert.Contains(page.FindAll("button"), b => b.TextContent == "Start bot");
    }

    [Fact]
    public void Unknown_instrument_is_not_found() => Shows(OpenDetails("NOPE"), "This page doesn't exist.");

    [Fact]
    public void Missing_history_is_reported()
    {
        _history.Fails = true;
        Shows(OpenDetails(), "The price history couldn't be loaded.");
    }

    [Fact]
    public async Task Position_with_a_bot_shows_where_it_sells()
    {
        await _engine.BuyAsync(Btc, 1000);
        await _engine.SetBotAsync(Btc, "Breakout 55");
        var page = OpenDetails();
        Shows(page, "Sells at about");
        Shows(page, "How this bot decides");
    }

    [Fact]
    public async Task Home_follows_the_account()
    {
        var page = _browser.Render<Home>();
        Shows(page, "Make your first trade");
        await _engine.BuyAsync(Btc, 1000);
        Shows(page, "What you own");
        await Price(150);
        Shows(page, "+€497");
        Assert.DoesNotContain("Make your first trade", page.Markup);
    }

    [Fact]
    public async Task Home_lists_every_holding_with_the_largest_profit_first()
    {
        const string sol = "SOL-EUR", asml = "ASML.AS";
        await Price(100, sol);
        await Price(100, asml);
        foreach (var symbol in new[] { Btc, sol, asml }) await _engine.BuyAsync(symbol, 1000);
        await _engine.SetBotAsync(sol, "Breakout 55");
        await Price(95);
        await Price(105, sol);
        await Price(120, asml);

        var page = _browser.Render<Home>();
        Assert.Equal(["ASML", "Solana", "Bitcoin"], page.FindAll(".holdings a.pick").Select(a => a.TextContent));
        Assert.Contains("Solana", Assert.Single(page.FindAll(".holdings li"), li => li.TextContent.Contains("Bot on")).TextContent);
        Assert.Equal(3, page.FindAll("ul.shares li").Count); // shares, crypto and cash

        await _engine.SellAsync(sol);
        page.WaitForAssertion(() =>
            Assert.Equal(["ASML", "Bitcoin"], page.FindAll(".holdings a.pick").Select(a => a.TextContent)), Patience);
    }

    [Fact]
    public async Task Starting_again_asks_for_confirmation()
    {
        await _engine.BuyAsync(Btc, 1000);
        var page = _browser.Render<Home>();
        Click(page, "Start again with €10,000");
        Assert.NotNull(View().Position);
        Click(page, "Clear everything");
        Shows(page, "Your account has been reset.");
        Assert.Null(View().Position);
    }

    [Fact]
    public async Task Buying_stops_after_a_bad_day()
    {
        await _engine.BuyAsync(Btc, 2500);
        await Price(70);
        const string paused = "The account is down 5% or more today";
        Shows(_browser.Render<Home>(), paused);
        Shows(_browser.Render<Market>(), paused);
    }

    [Fact]
    public void Market_can_be_searched_and_filtered()
    {
        var page = _browser.Render<Market>();
        Assert.Equal(Instrument.All.Count, page.FindAll("a.pick").Count);
        page.Find("input[type=search]").Input("bitc");
        Assert.Equal("Bitcoin", Assert.Single(page.FindAll("a.pick")).TextContent);
        page.Find("input[type=search]").Input("");
        Click(page, "Crypto");
        Assert.Equal(Instrument.All.Count(i => i.IsCrypto), page.FindAll("a.pick").Count);
        page.Find("input[type=search]").Input("nothing like this");
        Shows(page, "Nothing found.");
    }

    [Fact]
    public void Day_trader_can_be_switched()
    {
        var page = _browser.Render<Bots>();
        Shows(page, "higher than in the past 55 trading days");
        Shows(page, "It puts up to 5% of your account into one thing.");
        Click(page, "Start the day trader");
        Shows(page, "What else it is watching (25)");
        Click(page, "Stop the day trader");
        page.WaitForAssertion(() => Assert.False(_engine.Snapshot!.Trader), Patience);
    }

    [Fact]
    public void Selling_percentage_can_be_changed()
    {
        var page = _browser.Render<Bots>();
        Click(page, "5%");
        Shows(page, "All bots sell at 5% profit or at 5% loss");
        Shows(page, "cost about 0.3%, so at 1% about 30% of your profit goes to costs.");
        Assert.Equal(0.05m, _engine.Snapshot!.SellAt);
    }

    [Fact]
    public void Backtest_result_can_be_handed_to_a_bot()
    {
        var page = _browser.Render<Backtest>();
        page.Find("form").Submit();
        Shows(page, "invested on");
        page.Find(".act button").Click();
        Shows(page, "The bot is running for ASML.");
        Assert.True(View("ASML.AS").InBotHands);
    }

    [Fact]
    public void Failed_backtest_is_reported()
    {
        _history.Fails = true;
        var page = _browser.Render<Backtest>();
        page.Find("form").Submit();
        Shows(page, "The price history couldn't be loaded.");
    }
}
