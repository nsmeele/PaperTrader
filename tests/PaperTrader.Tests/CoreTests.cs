using PaperTrader.Core;

namespace PaperTrader.Tests;

public class IndicatorTests
{
    [Fact]
    public void Rsi_is_100_when_only_rising_0_when_only_falling_and_50_when_flat()
    {
        double[] up = [.. Enumerable.Range(1, 30).Select(i => (double)i)];
        double[] down = [.. up.Reverse()];
        Assert.Equal(100, Indicators.Rsi(up, 14), 6);
        Assert.Equal(0, Indicators.Rsi(down, 14), 6);
        Assert.Equal(50, Indicators.Rsi(new double[30], 14), 6);
    }

    [Fact]
    public void Breakout_enters_on_new_high_and_leaves_on_new_low()
    {
        var s = new Breakout(3, 2);
        Assert.True(s.WantsLong([1, 2, 3, 4], false));
        Assert.False(s.WantsLong([1, 2, 3, 3], false));
        Assert.True(s.WantsLong([1, 2, 3, 2], true));
        Assert.False(s.WantsLong([1, 2, 3, 1], true));
    }
}

public class BacktesterTests
{
    private static readonly BacktestOptions Free = new(1000, CostModel.Free);

    private static List<Candle> Candles(params (double Open, double Low, double Close)[] days) =>
        [.. days.Select((d, i) => new Candle(new DateOnly(2024, 1, 1).AddDays(i), d.Open, Math.Max(d.Open, d.Close), d.Low, d.Close))];

    private sealed record Scripted(params bool[] Signals) : IStrategy
    {
        public string Name => "test";
        public int Warmup => 1;
        public bool WantsLong(ReadOnlySpan<double> closes, bool isLong) => Signals[closes.Length - 1];
    }

    [Fact]
    public void Signal_is_executed_at_the_next_open()
    {
        // Signal after day 0; the jump from 100 to 200 happens overnight and must be missed.
        var candles = Candles((100, 100, 100), (200, 200, 200), (220, 220, 220));
        var result = Backtester.Run(candles, new Scripted(true, true), Free);
        Assert.Equal(0.10, result.TotalReturn, 6);
    }

    [Fact]
    public void Strategy_never_sees_the_current_day()
    {
        var candles = Candles((1, 1, 1), (2, 2, 2), (3, 3, 3));
        var spy = new Spy();
        Backtester.Run(candles, spy, Free);
        Assert.Equal([1, 2], spy.LastSeen);
    }

    private sealed class Spy : IStrategy
    {
        public List<double> LastSeen { get; } = [];
        public string Name => "spy";
        public int Warmup => 1;
        public bool WantsLong(ReadOnlySpan<double> closes, bool isLong) { LastSeen.Add(closes[^1]); return false; }
    }

    [Fact]
    public void Costs_reduce_the_result()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (100, 100, 100));
        var result = Backtester.Run(candles, new Scripted(true, false), new BacktestOptions(1000, new CostModel(0.01, 0)));
        Assert.Equal(2, result.Orders);
        Assert.Equal(1000 / 1.01 * 0.99, result.Curve[^1].Equity, 6);
        Assert.Equal(1000 - result.Curve[^1].Equity, result.CostsPaid, 6);
    }

    [Fact]
    public void Stop_loss_fills_at_the_stop_and_blocks_reentry_until_the_signal_resets()
    {
        var candles = Candles((100, 100, 100), (100, 80, 85), (85, 85, 200));
        var result = Backtester.Run(candles, new Scripted(true, true), Free with { StopLoss = 0.10 });
        Assert.Equal(900, result.Curve[^1].Equity, 6);
    }

    [Fact]
    public void Stop_loss_fills_at_the_open_after_a_gap_down()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (70, 70, 75));
        var result = Backtester.Run(candles, new Scripted(true, true), Free with { StopLoss = 0.10 });
        Assert.Equal(700, result.Curve[^1].Equity, 6);
    }

    [Fact]
    public void Max_drawdown_is_measured_from_the_peak()
    {
        var candles = Candles((100, 100, 100), (100, 100, 200), (200, 100, 100), (100, 100, 150));
        Assert.Equal(0.5, Backtester.Run(candles, new BuyAndHold(), Free).MaxDrawdown, 6);
    }

    [Fact]
    public void Changing_unseen_data_does_not_change_the_selected_variant()
    {
        var random = new Random(42);
        var price = 100d;
        var candles = Enumerable.Range(0, 1000).Select(i =>
        {
            price *= 1 + (random.NextDouble() - 0.49) * 0.04;
            return new Candle(new DateOnly(2020, 1, 1).AddDays(i), price, price, price, price);
        }).ToList();
        var family = StrategyCatalog.Get("trend");
        var first = Optimiser.Run(candles, family, Free);
        for (var i = 700; i < 1000; i++)
            candles[i] = candles[i] with { Open = 1000 - i / 2d, High = 1000 - i / 2d, Low = 1000 - i / 2d, Close = 1000 - i / 2d };
        var second = Optimiser.Run(candles, family, Free);
        Assert.Equal(first.Best, second.Best);
        Assert.NotEqual(first.Unseen.TotalReturn, second.Unseen.TotalReturn);
    }
}

public class PortfolioTests
{
    private static readonly Dictionary<string, decimal> Prices = new() { ["A"] = 100 };
    private static Quote At(decimal price) => new("A", price, DateTimeOffset.UnixEpoch);
    private static Portfolio New(CostModel? costs = null) => new(10_000, [], costs ?? CostModel.Free, new RiskLimits());

    [Fact]
    public void Buying_and_selling_updates_cash_and_profit()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        Assert.Equal(9000, p.Cash);
        var fill = p.Sell(At(120), "test");
        Assert.Equal(200, fill.RealizedProfit);
        Assert.Equal(10_200, p.Cash);
        Assert.Empty(p.Positions);
    }

    [Fact]
    public void Costs_never_push_spending_above_the_requested_amount()
    {
        var p = New(new CostModel(0.01, 0.01));
        p.Buy(At(33), 1000, Prices, "test");
        Assert.InRange(p.Cash, 9000m, 9000.01m);
    }

    [Fact]
    public void Default_costs_give_exact_prices()
    {
        var fill = New(new CostModel()).Buy(At(46164.55m), 1000, Prices, "test");
        Assert.Equal(46187.632275m, fill.Price);
    }

    [Fact]
    public void Position_limit_counts_what_is_already_held()
    {
        var p = New();
        p.Buy(At(100), 2000, Prices, "test");
        Assert.Equal(500, p.MaxBuyAmount("A", Prices));
        Assert.Throws<OrderRejectedException>(() => p.Buy(At(100), 501, Prices, "test"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(20_000)]
    public void Invalid_amounts_are_refused(int amount) =>
        Assert.Throws<OrderRejectedException>(() => New().Buy(At(100), amount, Prices, "test"));

    [Fact]
    public void Stop_loss_triggers_at_ten_percent_below_purchase()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        Assert.False(p.HitsStopLoss(At(90.01m)));
        Assert.True(p.HitsStopLoss(At(90)));
    }
}
