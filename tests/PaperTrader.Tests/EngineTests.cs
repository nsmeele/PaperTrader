using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PaperTrader.Core;
using PaperTrader.Web.Market;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

public sealed class EngineTests : IAsyncLifetime
{
    private const string Btc = "BTC-EUR";
    private const string Trend = "Moving averages 5/50";

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Factory(string connection) : IDbContextFactory<TradingDb>
    {
        public TradingDb CreateDbContext() => new(new DbContextOptionsBuilder<TradingDb>().UseSqlite(connection).Options);
    }

    private readonly Clock _clock = new();
    private readonly SqliteConnection _keepAlive;
    private readonly AccountStore _store;
    private TradingEngine _engine;

    public EngineTests()
    {
        // A named in-memory database lives as long as one connection stays open.
        var connection = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(connection);
        _keepAlive.Open();
        _store = new AccountStore(new Factory(connection));
        _engine = NewEngine();
    }

    public Task InitializeAsync() => _engine.StartAsync(default);

    public async Task DisposeAsync()
    {
        await _engine.StopAsync(default);
        _engine.Dispose();
        _keepAlive.Dispose();
    }

    private TradingEngine NewEngine() => new(_store, _clock, NullLogger<TradingEngine>.Instance);

    private void Price(decimal price, string symbol = Btc) =>
        _engine.OnPrice(new PriceUpdate(new Quote(symbol, price, _clock.Now), null));

    private void History(bool rising, int lastDayAge = 1)
    {
        var last = DateOnly.FromDateTime(_clock.Now.UtcDateTime).AddDays(-lastDayAge);
        _engine.OnHistory(Btc, [.. Enumerable.Range(0, 60).Select(i =>
        {
            var p = rising ? 100d + i : 200d - i;
            return new Candle(last.AddDays(i - 59), p, p, p, p);
        })]);
    }

    /// <summary>The engine handles its queue in order, so everything queued before this has been processed.</summary>
    private async Task<EngineSnapshot> Settled()
    {
        await _engine.SetBotAsync("ETH-EUR", null);
        return _engine.Snapshot!;
    }

    private static InstrumentView View(EngineSnapshot s) => s.Instruments.Single(i => i.Instrument.Symbol == Btc);

    [Fact]
    public async Task Orders_and_bots_survive_a_restart()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.SetBotAsync(Btc, Trend);
        await _engine.StopAsync(default);

        _engine = NewEngine();
        await _engine.StartAsync(default);
        var s = await Settled();
        Assert.InRange(s.Cash, 9000m, 9000.01m);
        Assert.NotNull(View(s).Position);
        Assert.Equal(Trend, View(s).Bot);
        Assert.Single(s.Fills);
    }

    [Fact]
    public async Task Stale_prices_are_refused()
    {
        Price(100);
        await Settled();
        _clock.Now += TimeSpan.FromMinutes(6);
        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.BuyAsync(Btc, 1000));
    }

    [Fact]
    public async Task Bot_buys_on_its_signal_and_respects_the_position_limit()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Assert.Null(View(await Settled()).Position);
        Price(100);
        var s = await Settled();
        Assert.InRange(s.Cash, 7500m, 7500.01m);
        Price(101);
        Assert.Single((await Settled()).Fills);
    }

    [Fact]
    public async Task Bot_sells_when_the_signal_drops()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        History(rising: false);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(2, s.Fills.Count);
    }

    [Fact]
    public async Task Bot_ignores_outdated_history()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true, lastDayAge: 5);
        Price(100);
        Assert.Empty((await Settled()).Fills);
    }

    [Fact]
    public async Task Stop_loss_blocks_reentry_until_the_signal_has_dropped()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Price(89);
        Price(95);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal("Bot: stop-loss", s.Fills[0].Reason);
        Assert.Equal(2, s.Fills.Count);

        History(rising: false);
        History(rising: true);
        Assert.NotNull(View(await Settled()).Position);
    }

    [Fact]
    public async Task Manual_sale_is_not_undone_by_the_bot()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await _engine.SellAsync(Btc);
        Price(101);
        Assert.Null(View(await Settled()).Position);
    }

    [Fact]
    public async Task Buying_pauses_after_five_percent_daily_loss_and_resumes_the_next_day()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 2500);
        Price(70);
        Price(10, "ETH-EUR");
        Assert.True((await Settled()).BuyingPaused);
        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.BuyAsync("ETH-EUR", 100));

        _clock.Now += TimeSpan.FromDays(1);
        Price(10, "ETH-EUR");
        await _engine.BuyAsync("ETH-EUR", 100);
    }

    [Fact]
    public async Task Failed_save_restores_the_last_saved_state()
    {
        Price(100);
        await Settled();
        Sql("CREATE TRIGGER fail BEFORE INSERT ON Fills BEGIN SELECT RAISE(ABORT, 'test'); END");
        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.BuyAsync(Btc, 1000));
        var s = await Settled();
        Assert.Equal(10_000, s.Cash);
        Assert.Null(View(s).Position);
        Assert.Empty(s.Fills);

        Sql("DROP TRIGGER fail");
        await _engine.BuyAsync(Btc, 1000);
        Assert.Single(_engine.Snapshot!.Fills);
    }

    [Fact]
    public async Task Reset_clears_everything()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.ResetAsync();
        Assert.Equal(10_000, _engine.Snapshot!.Cash);
        Assert.Empty(_engine.Snapshot.Fills);
        Assert.Empty(_store.Load()!.Positions);
        Assert.Empty(_store.LoadFills());
    }

    private void Sql(string sql)
    {
        using var command = _keepAlive.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
