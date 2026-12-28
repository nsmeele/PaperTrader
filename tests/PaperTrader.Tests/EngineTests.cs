using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PaperTrader.Core;
using PaperTrader.Web.Market;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

internal sealed class Clock : TimeProvider
{
    public DateTimeOffset Now = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class EngineTests : IAsyncLifetime
{
    private const string Btc = "BTC-EUR";
    private const string Trend = "Moving averages 5/50";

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

    private async Task Restart()
    {
        await _engine.StopAsync(default);
        _engine = NewEngine();
        await _engine.StartAsync(default);
    }

    /// <summary>
    /// The engine handles its queue in order, so everything queued before this has been processed. An engine that
    /// failed to start never answers; the time limit turns that into a failed test.
    /// </summary>
    private async Task<EngineSnapshot> Settled()
    {
        await _engine.SetBotAsync("ETH-EUR", null).WaitAsync(TimeSpan.FromSeconds(10));
        return _engine.Snapshot!;
    }

    private static InstrumentView View(EngineSnapshot s) => s.Instruments.Single(i => i.Instrument.Symbol == Btc);

    [Fact]
    public async Task Orders_and_bots_survive_a_restart()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.SetBotAsync(Btc, Trend);
        var position = View(await Settled()).Position;
        await Restart();

        var s = await Settled();
        Assert.InRange(s.Cash, 9000m, 9000.01m);
        Assert.NotNull(position);
        Assert.Equal(position, View(s).Position);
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
    public async Task Take_profit_sells_during_the_day_and_blocks_reentry()
    {
        await _engine.SetBotAsync(Btc, Trend, new BotExits(TakeProfit: true, TrailingStop: false));
        History(rising: true);
        Price(100);
        Price(108);
        Assert.NotNull(View(await Settled()).Position); // the purchase price includes slippage
        Price(108.1m);
        Price(105);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(OrderReason.TakeProfit, s.Fills[0].Reason);
        Assert.Equal(BotEventKind.TakeProfit, s.BotEvents[0].Kind);
        Assert.Equal(2, s.Fills.Count);
    }

    [Fact]
    public async Task Trailing_stop_moves_up_with_the_price_and_survives_a_restart()
    {
        await _engine.SetBotAsync(Btc, Trend, new BotExits(TakeProfit: false, TrailingStop: true));
        History(rising: true);
        Price(100);
        Assert.Equal(95, View(await Settled()).TrailingStopPrice);
        Price(130);
        Price(125);
        Assert.Equal(123.5m, View(await Settled()).FloorPrice);
        _clock.Now += TimeSpan.FromMinutes(5);
        Price(125);
        await Settled();
        await Restart();
        Price(124);
        Assert.NotNull(View(await Settled()).Position);
        Price(123.5m);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(OrderReason.TrailingStop, s.Fills[0].Reason);
    }

    [Fact]
    public async Task Without_the_extra_exits_only_the_rule_and_the_stop_loss_sell()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Price(130);
        Price(100);
        Assert.NotNull(View(await Settled()).Position);
        // Switching the trailing stop on must not sell at once because of the old peak.
        await _engine.SetBotAsync(Btc, Trend, new BotExits(false, true));
        var s = await Settled();
        Assert.Equal(95, View(s).TrailingStopPrice);
        Assert.Contains(s.BotEvents, e => e.Kind == BotEventKind.Changed);
    }

    [Fact]
    public async Task Changing_the_exits_keeps_the_bot_blocked()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await _engine.SellAsync(Btc);
        await _engine.SetBotAsync(Btc, Trend, new BotExits(true, true));
        Assert.Null(View(await Settled()).Position);
    }

    [Fact]
    public async Task Day_trading_decides_on_hours_and_ignores_old_ones()
    {
        void Hours(double last)
        {
            var start = _clock.Now.AddHours(-24);
            _engine.OnHours(Btc, [.. Enumerable.Range(0, 24).Select(i =>
            {
                var p = i == 23 ? last : 100d;
                var hour = start.AddHours(i);
                return new Candle(DateOnly.FromDateTime(hour.UtcDateTime), p, p, p, p) { Hour = hour };
            })]);
        }

        await _engine.SetBotAsync(Btc, "Hourly dip 24 (2%)");
        History(rising: true);
        Price(100);
        Assert.Equal(BotStatus.NoHistory, View(await Settled()).BotStatus);
        Hours(95);
        Assert.NotNull(View(await Settled()).Position);
        _clock.Now += TimeSpan.FromHours(1);
        Price(100);
        Hours(101);
        Assert.Null(View(await Settled()).Position);
        _clock.Now += TimeSpan.FromHours(5);
        Assert.Equal(BotStatus.NoHistory, View(await Settled()).BotStatus);
    }

    [Fact]
    public async Task Best_rule_logs_each_switch_once_and_trades_by_the_chosen_rule()
    {
        void Days(double change)
        {
            var last = DateOnly.FromDateTime(_clock.Now.UtcDateTime).AddDays(-1);
            _engine.OnHistory(Btc, [.. Enumerable.Range(0, 400).Select(i =>
            {
                var p = 100 * Math.Pow(1 + change, i);
                return new Candle(last.AddDays(i - 399), p, p, p, p);
            })]);
        }

        await _engine.SetBotAsync(Btc, "Best rule 120");
        Days(0.01);
        Price(100);
        Price(101);
        Days(0.01);
        var s = await Settled();
        Assert.NotNull(View(s).Position);
        Assert.Equal("Best rule 120", View(s).Bot);
        Assert.Equal("Moving averages 50/200", View(s).BotView!.Strategy.Name);
        Assert.Equal("Moving averages 50/200", s.BotEvents.Single(e => e.Kind == BotEventKind.Chose).Strategy);

        await Restart();
        Days(0.01);
        Price(101);
        Assert.Single((await Settled()).BotEvents, e => e.Kind == BotEventKind.Chose);

        Days(-0.01);
        s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(new StayOut().Name, s.BotEvents.First(e => e.Kind == BotEventKind.Chose).Strategy);
    }

    [Fact]
    public async Task Databases_from_before_the_extra_exits_still_work()
    {
        await _engine.SetBotAsync(Btc, Trend);
        foreach (var column in new[] { "TakeProfit", "TrailingStop", "Peak" }) Sql($"ALTER TABLE Bots DROP COLUMN {column}");
        await Restart();
        var view = View(await Settled());
        Assert.Equal(Trend, view.Bot);
        Assert.Equal(default, view.Exits);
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
    public async Task Bot_logs_a_check_once_per_day_and_explains_it()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: false);
        Price(100);
        Price(101);
        var s = await Settled();
        Assert.Equal([BotEventKind.Waiting, BotEventKind.Started], s.BotEvents.Select(e => e.Kind));
        var reading = View(s).BotView!.Reading;
        Assert.Equal(reading, s.BotEvents[0].Reading);
        Assert.True(reading.Now < reading.Limit);

        _clock.Now += TimeSpan.FromDays(1);
        History(rising: false);
        Price(100);
        Assert.Equal(3, (await Settled()).BotEvents.Count);
    }

    [Fact]
    public async Task Bot_logbook_covers_orders_and_survives_a_restart()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Assert.InRange(View(await Settled()).StopLossPrice!.Value, 90m, 90.1m);
        Price(89);
        await _engine.SetBotAsync(Btc, null);
        BotEventKind[] expected = [BotEventKind.Stopped, BotEventKind.StopLoss, BotEventKind.Bought, BotEventKind.Started];
        var events = _engine.Snapshot!.BotEvents;
        Assert.Equal(expected, events.Select(e => e.Kind));
        Assert.InRange(events[2].Amount, 2490m, 2500m);
        await Restart();
        Assert.Equal(events, (await Settled()).BotEvents);
    }

    [Fact]
    public async Task Databases_from_before_the_logbook_still_work()
    {
        await Settled();
        Sql("DROP TABLE BotEvents");
        await Restart();
        await Settled();
        await _engine.SetBotAsync(Btc, Trend);
        Assert.Single(_store.LoadBotEvents());
    }

    [Fact]
    public async Task Reset_clears_everything()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        _clock.Now += TimeSpan.FromMinutes(5);
        Price(100);
        var before = await Settled();
        Assert.NotNull(View(before).Position);
        Assert.NotEmpty(before.BotEvents);
        Assert.Equal(2, before.Values.Count);

        await _engine.ResetAsync();
        var s = _engine.Snapshot!;
        Assert.Equal(10_000, s.Cash);
        Assert.Null(View(s).Position);
        Assert.Null(View(s).Bot);
        Assert.Empty(s.Fills);
        Assert.Empty(s.BotEvents);
        // The chart starts again with one new point.
        Assert.Equal(10_000, Assert.Single(s.Values).Value);

        Assert.Empty(_store.Load()!.Positions);
        Assert.Empty(_store.Load()!.Bots);
        Assert.Empty(_store.LoadFills());
        Assert.Empty(_store.LoadBotEvents());
        Assert.Single(_store.LoadValues());
    }

    [Fact]
    public async Task Orders_keep_their_sequence_after_a_restart()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.SellAsync(Btc);
        var fills = _engine.Snapshot!.Fills;
        Assert.Equal([Side.Sell, Side.Buy], fills.Select(f => f.Side));
        await Restart();
        Assert.Equal(fills, (await Settled()).Fills);
    }

    [Fact]
    public async Task Bot_stays_blocked_after_a_restart()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await _engine.SellAsync(Btc);
        await Restart();
        History(rising: true);
        Price(100);
        var view = View(await Settled());
        Assert.Null(view.Position);
        Assert.Equal(BotStatus.Blocked, view.BotStatus);
    }

    [Fact]
    public async Task Bot_status_follows_what_the_bot_is_doing()
    {
        async Task Expect(BotStatus status) => Assert.Equal(status, View(await Settled()).BotStatus);

        await _engine.SetBotAsync(Btc, Trend);
        await Expect(BotStatus.NoHistory);
        History(rising: true);
        await Expect(BotStatus.WantsToBuy);
        Price(100);
        await Expect(BotStatus.Invested);
        _clock.Now += TimeSpan.FromMinutes(6);
        History(rising: false);
        await Expect(BotStatus.WantsToSell);
        Price(100);
        await Expect(BotStatus.Waiting);
        History(rising: true);
        await _engine.SellAsync(Btc);
        await Expect(BotStatus.Blocked);
    }

    [Fact]
    public async Task Daily_loss_pauses_bots_until_the_next_day()
    {
        Price(100, "ETH-EUR");
        await _engine.BuyAsync("ETH-EUR", 2500);
        Price(70, "ETH-EUR");
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(BotEventKind.Paused, s.BotEvents[0].Kind);

        _clock.Now += TimeSpan.FromDays(1);
        History(rising: true);
        Price(100);
        Assert.NotNull(View(await Settled()).Position);
    }

    [Fact]
    public async Task Bot_skips_orders_that_are_too_small()
    {
        foreach (var symbol in new[] { "ETH-EUR", "ASML.AS", "ADYEN.AS", "INGA.AS" })
        {
            Price(100, symbol);
            await _engine.BuyAsync(symbol, 2490);
        }
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        var s = await Settled();
        Assert.InRange(s.Cash, 40m, 41m);
        Assert.Null(View(s).Position);
        Assert.Equal(BotEventKind.NoCash, s.BotEvents[0].Kind);
    }

    [Fact]
    public async Task Buying_by_hand_is_refused_while_a_bot_runs()
    {
        Price(100);
        await _engine.SetBotAsync(Btc, Trend);
        var error = await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.BuyAsync(Btc, 1000));
        Assert.StartsWith("A bot is running this one", error.Message);
        Assert.Empty(_engine.Snapshot!.Fills);
    }

    [Fact]
    public async Task Unknown_strategies_are_refused()
    {
        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.SetBotAsync(Btc, "No such strategy"));
        Assert.Null(View(await Settled()).Bot);
    }

    [Fact]
    public async Task Older_and_impossible_prices_are_ignored()
    {
        Price(100);
        _engine.OnPrice(new PriceUpdate(new Quote(Btc, 90, _clock.Now.AddMinutes(-1)), null));
        Price(0);
        Assert.Equal(100, View(await Settled()).Quote!.Value.Price);
    }

    [Fact]
    public async Task Day_profit_starts_again_every_day()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        Price(110);
        // 10% of 1,000, minus the costs of buying.
        var s = await Settled();
        Assert.InRange(s.DayProfit, 98m, 99m);
        Assert.Equal(s.DayProfit, View(s).Profit, 10);

        _clock.Now += TimeSpan.FromDays(1);
        Price(110);
        Assert.Equal(0, (await Settled()).DayProfit);
    }

    [Fact]
    public async Task Chart_gets_a_saved_point_every_five_minutes()
    {
        Price(100);
        Price(101);
        Assert.Single((await Settled()).Values);
        _clock.Now += TimeSpan.FromMinutes(5);
        Price(102);
        var values = (await Settled()).Values;
        Assert.Equal(2, values.Count);
        Assert.Equal(values, _store.LoadValues());
    }

    private void Sql(string sql)
    {
        using var command = _keepAlive.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
