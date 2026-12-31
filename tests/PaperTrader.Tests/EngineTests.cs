using System.Runtime.CompilerServices;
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
    private const string Sol = "SOL-EUR";
    private const string Trend = "Moving averages 5/50";

    private readonly Clock _clock = new();
    private readonly TestDatabase _database = new();
    private readonly AccountStore _store;
    private TradingEngine _engine;

    public EngineTests()
    {
        _store = new AccountStore(_database);
        _engine = NewEngine();
    }

    public Task InitializeAsync() => _engine.StartAsync(default);

    public async Task DisposeAsync()
    {
        await _engine.StopAsync(default);
        _engine.Dispose();
        _database.Dispose();
    }

    /// <summary>Loses its connection once, then delivers one price.</summary>
    private sealed class ShakyProvider(DateTimeOffset now) : IPriceProvider
    {
        private int _connections;
        public IReadOnlyList<Instrument> Asked { get; private set; } = [];
        public PriceSource Source => PriceSource.Coinbase;

        public async IAsyncEnumerable<PriceUpdate> StreamAsync(IReadOnlyList<Instrument> instruments, [EnumeratorCancellation] CancellationToken ct)
        {
            Asked = instruments;
            if (++_connections == 1) throw new IOException("connection lost");
            yield return new PriceUpdate(new Quote(Btc, 123, now), null);
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task Price_feed_reconnects_and_asks_each_source_for_its_own_instruments()
    {
        var arrived = new TaskCompletionSource();
        _engine.Changed += () =>
        {
            if (_engine.Snapshot!.Instruments.Any(i => i.Instrument.Symbol == Btc && i.Quote?.Price == 123)) arrived.TrySetResult();
        };
        var provider = new ShakyProvider(_clock.Now);
        using var feed = new PriceFeed([provider], _engine, _clock, NullLogger<PriceFeed>.Instance);
        await feed.StartAsync(default);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await feed.StopAsync(default);
        Assert.Equal(Instrument.All.Where(i => i.IsCrypto), provider.Asked);
    }

    private TradingEngine NewEngine() => new(_store, _clock, NullLogger<TradingEngine>.Instance);

    private void Price(decimal price, string symbol = Btc) =>
        _engine.OnPrice(new PriceUpdate(new Quote(symbol, price, _clock.Now), null));

    private void History(bool rising, int lastDayAge = 1, string symbol = Btc)
    {
        var last = DateOnly.FromDateTime(_clock.Now.UtcDateTime).AddDays(-lastDayAge);
        _engine.OnCandles(symbol, [.. Enumerable.Range(0, 60).Select(i =>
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

    private static InstrumentView View(EngineSnapshot s, string symbol = Btc) => s.Instruments.Single(i => i.Instrument.Symbol == symbol);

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
        Assert.Equal(Trend, View(s).Bot?.Strategy);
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
    public async Task Bot_keeps_its_position_when_the_signal_drops()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        History(rising: false);
        Price(109);
        Price(91);
        var s = await Settled();
        Assert.NotNull(View(s).Position);
        Assert.Single(s.Fills);
        Assert.Equal(BotStatus.Invested, View(s).Bot?.Status);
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
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Price(110);
        var held = View(await Settled());
        Assert.NotNull(held.Position); // the purchase price includes slippage
        Assert.InRange(held.Bot!.Sale!.TakeProfit, 110.01m, 110.1m);
        Price(110.1m);
        Price(105);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(OrderReason.TakeProfit, s.Fills[0].Reason);
        Assert.Equal(BotEventKind.TakeProfit, s.BotEvents[0].Kind);
        Assert.Equal(2, s.Fills.Count);
        Assert.True(s.Fills[0].RealizedProfit > 0);
    }

    [Fact]
    public async Task Chosen_percentage_counts_at_once_and_survives_a_restart_and_a_reset()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Price(104);
        Assert.NotNull(View(await Settled()).Position);
        await _engine.SetSellAtAsync(0.03m);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(OrderReason.TakeProfit, s.Fills[0].Reason);

        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.SetSellAtAsync(0.5m));
        await Restart();
        Assert.Equal(0.03m, (await Settled()).SellAt);
        await _engine.ResetAsync();
        Assert.Equal(0.03m, _engine.Snapshot!.SellAt);
    }

    [Fact]
    public async Task Databases_from_before_the_chosen_percentage_still_work()
    {
        await _engine.SetBotAsync(Btc, Trend);
        Sql("ALTER TABLE Accounts DROP COLUMN SellAt");
        await Restart();
        Assert.Equal(0.10m, (await Settled()).SellAt);
    }

    [Fact]
    public async Task Bot_also_sells_without_usable_history()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await Settled();
        await Restart();
        Price(111);
        Assert.Null(View(await Settled()).Position);
    }

    [Fact]
    public async Task Starting_the_same_bot_again_keeps_it_blocked()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await _engine.SellAsync(Btc);
        await _engine.SetBotAsync(Btc, Trend);
        Assert.Null(View(await Settled()).Position);
    }

    [Fact]
    public async Task Day_trading_decides_on_hours_and_ignores_old_ones()
    {
        void Hours(double last)
        {
            var start = _clock.Now.AddHours(-24);
            _engine.OnCandles(Btc, [.. Enumerable.Range(0, 24).Select(i =>
            {
                var p = i == 23 ? last : 100d;
                var hour = start.AddHours(i);
                return new Candle(DateOnly.FromDateTime(hour.UtcDateTime), p, p, p, p) { Hour = hour };
            })]);
        }

        await _engine.SetBotAsync(Btc, "Hourly dip 24 (2%)");
        History(rising: true);
        Price(100);
        Assert.Equal(BotStatus.NoHistory, View(await Settled()).Bot?.Status);
        Hours(95);
        Assert.NotNull(View(await Settled()).Position);
        _clock.Now += TimeSpan.FromHours(1);
        Price(111);
        Hours(101);
        Assert.Null(View(await Settled()).Position);
        _clock.Now += TimeSpan.FromHours(5);
        Assert.Equal(BotStatus.NoHistory, View(await Settled()).Bot?.Status);
    }

    [Fact]
    public async Task Best_rule_logs_each_switch_once_and_trades_by_the_chosen_rule()
    {
        void Days(double change)
        {
            var last = DateOnly.FromDateTime(_clock.Now.UtcDateTime).AddDays(-1);
            _engine.OnCandles(Btc, [.. Enumerable.Range(0, 400).Select(i =>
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
        Assert.Equal("Best rule 120", View(s).Bot?.Strategy);
        Assert.Equal("Moving averages 50/200", View(s).Bot!.View!.Strategy.Name);
        Assert.Equal("Moving averages 50/200", s.BotEvents.Single(e => e.Kind == BotEventKind.Chose).Strategy);

        await Restart();
        Days(0.01);
        Price(101);
        Assert.Single((await Settled()).BotEvents, e => e.Kind == BotEventKind.Chose);

        Price(89);
        Days(-0.01);
        s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(new StayOut().Name, s.BotEvents.First(e => e.Kind == BotEventKind.Chose).Strategy);
    }

    [Fact]
    public async Task Day_trader_buys_what_rises_and_leaves_what_falls()
    {
        await _engine.SetTraderAsync(true);
        History(rising: true);
        History(rising: false, symbol: "SOL-EUR");
        Price(100);
        Price(100, "SOL-EUR");
        var s = await Settled();
        Assert.True(s.Trader);
        Assert.InRange(View(s).Value, 495m, 500m); // a twentieth of the account
        Assert.Equal(OrderReason.Rule(TradingEngine.TraderRule), Assert.Single(s.Fills).Reason);
        Assert.Equal(BotEventKind.Bought, Assert.Single(s.BotEvents).Kind); // checks without an order stay out of the logbook
    }

    [Theory]
    [InlineData(89, OrderReason.StopLoss)]
    [InlineData(111, OrderReason.TakeProfit)]
    public async Task Day_trader_sells_at_the_fixed_loss_or_profit(int price, string reason)
    {
        await _engine.SetTraderAsync(true);
        History(rising: true);
        Price(100);
        Assert.NotNull(View(await Settled()).Position);
        Price(price);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(reason, s.Fills[0].Reason);
    }

    [Fact]
    public async Task Day_trader_switches_to_its_current_rule_after_an_update()
    {
        await _engine.SetTraderAsync(true);
        History(rising: true);
        Price(100);
        await Settled();
        await _engine.StopAsync(default);
        Sql("UPDATE Bots SET Strategy = 'Best hourly rule 120'");
        _engine = NewEngine();
        await _engine.StartAsync(default);
        var view = View(await Settled());
        Assert.Equal(TradingEngine.TraderRule, view.Bot?.Strategy);
        Assert.NotNull(view.Position);
    }

    [Fact]
    public async Task Day_trader_keeps_off_what_the_user_has()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.SetBotAsync("SOL-EUR", Trend);
        await _engine.SetTraderAsync(true);
        History(rising: false);
        Price(100);
        var s = await Settled();
        Assert.NotNull(View(s).Position);
        Assert.Null(View(s).Bot);
        Assert.False(s.Instruments.Single(i => i.Instrument.Symbol == "SOL-EUR").ByTrader);

        // Once sold it may watch it, but not buy it straight back.
        History(rising: true);
        await _engine.SellAsync(Btc);
        Price(100);
        s = await Settled();
        Assert.True(View(s).ByTrader);
        Assert.Null(View(s).Position);

        // And the user can still buy it back by hand.
        await _engine.BuyAsync(Btc, 500);
        Assert.Null(View(_engine.Snapshot!).Bot);
    }

    [Fact]
    public async Task Day_trader_survives_a_restart_and_leaves_its_positions_when_stopped()
    {
        await _engine.SetTraderAsync(true);
        History(rising: true);
        Price(100);
        await Settled();
        await Assert.ThrowsAsync<OrderRejectedException>(() => _engine.BuyAsync(Btc, 100));
        await Restart();
        var s = await Settled();
        Assert.True(s.Trader);
        Assert.True(View(s).ByTrader);

        await _engine.SetTraderAsync(false);
        s = await Settled();
        Assert.All(s.Instruments, i => Assert.Null(i.Bot));
        Assert.NotNull(View(s).Position);
    }

    [Fact]
    public async Task Databases_from_before_the_day_trader_still_work()
    {
        await _engine.SetBotAsync(Btc, Trend);
        Sql("ALTER TABLE Bots DROP COLUMN ByTrader");
        Sql("ALTER TABLE Accounts DROP COLUMN Trader");
        await Restart();
        var s = await Settled();
        Assert.False(s.Trader);
        Assert.Equal(Trend, View(s).Bot?.Strategy);
    }

    [Fact]
    public async Task Databases_with_the_old_exits_and_rule_names_still_work()
    {
        await _engine.SetBotAsync(Btc, Trend);
        await _engine.StopAsync(default);
        foreach (var column in new[] { "TakeProfit INTEGER NOT NULL DEFAULT 0", "TrailingStop INTEGER NOT NULL DEFAULT 0", "Peak TEXT NULL" })
            Sql($"ALTER TABLE Bots ADD COLUMN {column}");
        Sql("UPDATE Bots SET Strategy = 'RSI 14 (30/55)', TrailingStop = 1, Peak = '120'");
        _engine = NewEngine();
        await _engine.StartAsync(default);
        await _engine.SetBotAsync("SOL-EUR", Trend);
        Assert.Equal("RSI 14 (30)", View(await Settled()).Bot?.Strategy);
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
        var reading = View(s).Bot!.View!.Reading;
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
        Assert.InRange(View(await Settled()).Bot!.Sale!.StopLoss, 90m, 90.1m);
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
    public async Task Finished_trades_are_kept_with_their_rule_also_after_a_reset()
    {
        Price(100);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.BuyAsync(Btc, 500);
        await _engine.SellAsync(Btc);
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        Price(89);
        var s = await Settled();
        await _engine.ResetAsync();

        var trades = _store.LoadTrades();
        Assert.Equal(2, trades.Count);
        Assert.Equal((OrderReason.Manual, OrderReason.Manual, null), (trades[0].BuyReason, trades[0].SellReason, trades[0].Rule));
        Assert.InRange(trades[0].Paid, 1499.99m, 1500m);
        Assert.Equal((OrderReason.StopLoss, Trend), (trades[1].SellReason, trades[1].Rule));
        Assert.True(trades[1].Now > trades[1].Limit);
        var sales = s.Fills.Where(f => f.Side == Side.Sell).Reverse().ToList();
        Assert.All(trades.Zip(sales), t => Assert.Equal(t.Second.RealizedProfit, t.First.Received - t.First.Paid, 6));
    }

    [Fact]
    public async Task Sales_from_before_trades_were_kept_are_added_once()
    {
        await _engine.SetBotAsync(Btc, Trend);
        History(rising: true);
        Price(100);
        await _engine.SellAsync(Btc);
        Sql("DROP TABLE Trades");
        await Restart();
        await Settled();
        await Restart();
        await Settled();
        Assert.Equal(Trend, Assert.Single(_store.LoadTrades()).Rule);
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
        Assert.Equal(BotStatus.Blocked, view.Bot?.Status);
    }

    [Fact]
    public async Task Bot_status_follows_what_the_bot_is_doing()
    {
        async Task Expect(BotStatus status) => Assert.Equal(status, View(await Settled()).Bot?.Status);

        await _engine.SetBotAsync(Btc, Trend);
        await Expect(BotStatus.NoHistory);
        History(rising: true);
        await Expect(BotStatus.WantsToBuy);
        Price(100);
        await Expect(BotStatus.Invested);
        _clock.Now += TimeSpan.FromMinutes(6);
        // A price that is too old to trade on.
        _clock.Now += TimeSpan.FromMinutes(20);
        _engine.OnPrice(new PriceUpdate(new Quote(Btc, 89, _clock.Now.AddMinutes(-10)), null));
        await Expect(BotStatus.WantsToSell);
        Price(89);
        await Expect(BotStatus.Blocked);
        History(rising: false);
        await Expect(BotStatus.Waiting);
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
        using var command = _database.Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task Several_positions_survive_a_restart_and_are_sold_one_by_one()
    {
        Price(100);
        Price(20, Sol);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.BuyAsync(Sol, 2000);
        var before = await Settled();
        await Restart();
        var s = await Settled();
        Assert.NotNull(View(s).Position);
        Assert.NotNull(View(s, Sol).Position);
        Assert.Equal(View(before).Position, View(s).Position);
        Assert.Equal(View(before, Sol).Position, View(s, Sol).Position);

        Price(100);
        await _engine.SellAsync(Btc);
        await Restart();
        s = await Settled();
        Assert.Null(View(s).Position);
        Assert.Equal(View(before, Sol).Position, View(s, Sol).Position);
    }

    [Fact]
    public async Task Bot_sells_only_the_position_that_reached_its_limit()
    {
        foreach (var symbol in new[] { Btc, Sol })
        {
            await _engine.SetBotAsync(symbol, Trend);
            History(rising: true, symbol: symbol);
            Price(100, symbol);
        }
        Price(105, Sol);
        Price(89);
        var s = await Settled();
        Assert.Null(View(s).Position);
        Assert.NotNull(View(s, Sol).Position);
        Assert.Equal(3, s.Fills.Count);
        Assert.Equal((Btc, OrderReason.StopLoss), (s.Fills[0].Symbol, s.Fills[0].Reason));
    }

    [Fact]
    public async Task Daily_loss_is_measured_over_all_positions_together()
    {
        Price(100);
        Price(100, Sol);
        await _engine.BuyAsync(Btc, 2400);
        await _engine.BuyAsync(Sol, 2400);
        Price(140, Sol);
        Price(70);
        Assert.False((await Settled()).BuyingPaused); // the profit on one makes up for the loss on the other
        Price(100, Sol);
        Assert.True((await Settled()).BuyingPaused);
    }

    [Fact]
    public async Task Account_value_is_recorded_once_every_position_has_a_price()
    {
        Price(100);
        Price(100, Sol);
        await _engine.BuyAsync(Btc, 1000);
        await _engine.BuyAsync(Sol, 1000);
        var recorded = (await Settled()).Values.Count;
        await Restart();
        _clock.Now += TimeSpan.FromDays(1);
        Price(110);
        Assert.Equal(recorded, (await Settled()).Values.Count);
        Price(120, Sol);
        var s = await Settled();
        Assert.Equal(recorded + 1, s.Values.Count);
        Assert.Equal(s.Value, s.Values[^1].Value);
    }
}
