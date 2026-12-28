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
    public void Rsi_uses_wilder_smoothing_after_the_first_period()
    {
        // The first three changes average to 2/3 up and 1/3 down; the rise of 2 makes that 10/9 and 2/9.
        Assert.Equal(100 * 10 / 12d, Indicators.Rsi([1, 2, 1, 2, 4], 3), 6);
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

    [Fact]
    public void Momentum_compares_the_price_with_a_number_of_days_ago()
    {
        var s = new Momentum(2);
        Assert.True(s.WantsLong([9, 2, 1, 3], false));
        Assert.False(s.WantsLong([1, 3, 1, 3], true));
    }

    [Fact]
    public void Below_average_buys_well_below_the_average_and_sells_at_the_average()
    {
        var s = new BelowAverage(4, 10);
        Assert.False(s.WantsLong([100, 100, 100, 90], false)); // 7.7% below the average of 97.5
        Assert.True(s.WantsLong([100, 100, 100, 80], false));
        Assert.True(s.WantsLong([100, 100, 100, 90], true));
        Assert.False(s.WantsLong([90, 90, 90, 90], true));
    }

    [Fact]
    public void Streak_buys_after_falls_in_a_row_and_sells_after_rises_in_a_row()
    {
        var s = new Streak(3, 2);
        Assert.True(s.WantsLong([4, 3, 2, 1], false));
        Assert.False(s.WantsLong([4, 3, 3, 2], false)); // an unchanged day breaks the streak
        Assert.True(s.WantsLong([4, 3, 2, 3], true));
        Assert.False(s.WantsLong([4, 2, 3, 4], true));
    }

    [Fact]
    public void Best_rule_follows_the_rule_that_earned_most_lately()
    {
        var best = new BestRule(60);
        double[] rising = [.. Enumerable.Range(0, 300).Select(i => 100 * Math.Pow(1.01, i))];
        Assert.IsType<MovingAverageCross>(best.Choose(rising)); // the first of the rules that held on all the way
        Assert.True(best.WantsLong(rising, false));

        // Sharp falls that recover at once: only buying after a few falling days pays.
        double[] pattern = [100, 97, 94, 91, 96];
        double[] waves = [.. Enumerable.Range(0, 300).Select(i => pattern[i % 5])];
        Assert.IsType<Streak>(best.Choose(waves));
    }

    [Fact]
    public void Best_rule_stays_out_when_no_rule_made_a_profit()
    {
        double[] falling = [.. Enumerable.Range(0, 300).Select(i => 100 * Math.Pow(0.99, i))];
        var best = new BestRule(60);
        Assert.IsType<StayOut>(best.Choose(falling));
        Assert.False(best.WantsLong(falling, true));
    }

    [Fact]
    public void Every_variant_has_its_own_name() // bots are stored by name
    {
        var names = StrategyCatalog.All.SelectMany(f => f.Variants.Append(f.Default).Distinct()).Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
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
    public void Slippage_makes_buying_dearer_and_selling_cheaper()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (100, 100, 100));
        var result = Backtester.Run(candles, new Scripted(true, false), new BacktestOptions(1000, new CostModel(0, 0.01)));
        Assert.Equal(1000 / 101d * 99, result.Curve[^1].Equity, 6);
        Assert.Equal(1000 - result.Curve[^1].Equity, result.CostsPaid, 6);
    }

    [Fact]
    public void Stop_loss_allows_reentry_once_the_signal_has_dropped()
    {
        var candles = Candles((100, 100, 100), (100, 80, 85), (85, 85, 85), (85, 85, 170));
        var result = Backtester.Run(candles, new Scripted(true, false, true), Free with { StopLoss = 0.10 });
        Assert.Equal(1800, result.Curve[^1].Equity, 6);
    }

    [Fact]
    public void Annual_return_spreads_the_growth_over_the_years()
    {
        List<Candle> candles = [new(new DateOnly(2022, 1, 1), 100, 100, 100, 100), new(new DateOnly(2024, 1, 1), 121, 121, 121, 121)];
        var result = Backtester.Run(candles, new BuyAndHold(), Free);
        Assert.Equal(0.21, result.TotalReturn, 6);
        Assert.Equal(0.10, result.AnnualReturn, 3);
    }

    [Fact]
    public void Sharpe_is_the_yearly_average_return_divided_by_its_spread()
    {
        // Daily returns of 0, 10% and 0: the average is the spread times the square root of a half.
        var result = Backtester.Run(Candles((100, 100, 100), (100, 100, 110), (110, 110, 110)), new BuyAndHold(), Free);
        Assert.Equal(Math.Sqrt(0.5) * Math.Sqrt(3 / (2 / 365.25)), result.Sharpe, 6);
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
    public void Take_profit_fills_at_the_target_or_at_a_higher_open()
    {
        var options = Free with { TakeProfit = 0.08 };
        Assert.Equal(1080, Backtester.Run(Candles((100, 100, 100), (100, 100, 120), (120, 120, 200)), new Scripted(true, true), options).Curve[^1].Equity, 6);
        Assert.Equal(1200, Backtester.Run(Candles((100, 100, 100), (100, 100, 100), (120, 120, 200)), new Scripted(true, true), options).Curve[^1].Equity, 6);
    }

    [Fact]
    public void Trailing_stop_follows_earlier_highs_only()
    {
        // The rise to 200 and the low of 100 fall on the same day, so that low must not trigger a stop at 190.
        var candles = Candles((100, 100, 100), (100, 100, 200), (200, 150, 160));
        Assert.Equal(1900, Backtester.Run(candles, new Scripted(true, true), Free with { TrailingStop = 0.05 }).Curve[^1].Equity, 6);
    }

    [Fact]
    public void Lower_limit_goes_first_when_both_were_hit()
    {
        var candles = Candles((100, 100, 100), (100, 90, 120));
        Assert.Equal(950, Backtester.Run(candles, new Scripted(true), Free with { TakeProfit = 0.08, TrailingStop = 0.05 }).Curve[^1].Equity, 6);
    }

    [Fact]
    public void Hours_of_one_day_become_one_point()
    {
        var day = new DateOnly(2024, 1, 1);
        List<Candle> hours = [.. Enumerable.Range(0, 48).Select(i => new Candle(day.AddDays(i / 24), 100 + i, 100 + i, 100 + i, 100 + i))];
        var result = Backtester.Run(hours, new BuyAndHold(), Free);
        Assert.Equal([day, day.AddDays(1)], result.Curve.Select(p => p.Date));
        Assert.Equal(1470, result.Curve[^1].Equity, 6);
    }

    [Fact]
    public void Max_drawdown_is_measured_from_the_peak()
    {
        var candles = Candles((100, 100, 100), (100, 100, 200), (200, 100, 100), (100, 100, 150));
        Assert.Equal(0.5, Backtester.Run(candles, new BuyAndHold(), Free).MaxDrawdown, 6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Optimiser_picks_the_best_variant_and_compares_it_with_holding(bool rising)
    {
        double[] prices = [.. Enumerable.Range(0, 20).Select(i => rising ? 100d + i : 100d - i)];
        var candles = Candles([.. prices.Select(p => (p, p, p))]);
        IStrategy hold = new BuyAndHold(), stayOut = new Scripted(new bool[20]);
        var result = Optimiser.Run(candles, new StrategyFamily("x", "x", "x", hold, [stayOut, hold]), Free);
        Assert.Same(rising ? hold : stayOut, result.Best);
        Assert.Equal(!rising, result.BeatsBuyAndHold);
    }

    [Fact]
    public void Holding_is_compared_without_a_stop_loss()
    {
        var candles = Candles([.. Enumerable.Range(0, 20).Select(i => i == 17 ? (80d, 80d, 80d) : (100d, 100d, 100d))]);
        var result = Optimiser.Run(candles, StrategyCatalog.Get("trend"), Free with { StopLoss = 0.10 });
        Assert.Equal(0, result.UnseenBuyAndHold.TotalReturn, 6);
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
    public void Buying_more_averages_the_purchase_price()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        p.Buy(At(50), 500, Prices, "test");
        Assert.Equal(new Position("A", 20, 75), p.Find("A"));
    }

    [Fact]
    public void Selling_takes_slippage_and_the_fee_off_the_proceeds_and_the_profit()
    {
        var p = New(new CostModel(0.01, 0.01));
        p.Buy(At(100), 1000, Prices, "test");
        var before = p.Cash;
        var fill = p.Sell(At(120), "test");
        Assert.Equal(118.8m, fill.Price);
        Assert.Equal(before + fill.Quantity * 118.8m * 0.99m, p.Cash);
        Assert.Equal(fill.Quantity * (118.8m * 0.99m - 101m * 1.01m), fill.RealizedProfit, 10);
    }

    [Fact]
    public void Profit_is_exactly_what_the_account_gained()
    {
        var p = New(new CostModel(0.01, 0.01));
        p.Buy(At(100), 1000, Prices, "test");
        p.Buy(At(50), 500, Prices, "test");
        var fill = p.Sell(At(120), "test");
        Assert.Equal(p.Cash - 10_000, fill.RealizedProfit, 10);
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
    [InlineData(0, "The amount must be more than zero.")]
    [InlineData(-5, "The amount must be more than zero.")]
    [InlineData(20_000, "Not enough cash")]
    [InlineData(3000, "That is over the limit")]
    public void Invalid_amounts_are_refused_with_the_right_reason(int amount, string reason)
    {
        var p = New();
        var error = Assert.Throws<OrderRejectedException>(() => p.Buy(At(100), amount, Prices, "test"));
        Assert.StartsWith(reason, error.Message);
        Assert.Equal(10_000, p.Cash);
    }

    [Fact]
    public void Stop_loss_triggers_at_ten_percent_below_purchase()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        Assert.False(p.HitsStopLoss(At(90.01m)));
        Assert.True(p.HitsStopLoss(At(90)));
    }
}
