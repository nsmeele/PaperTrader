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
    public void Breakout_buys_on_a_new_high()
    {
        var s = new Breakout(3);
        Assert.True(s.WantsToBuy([1, 2, 3, 4]));
        Assert.False(s.WantsToBuy([1, 2, 3, 3]));
    }

    [Fact]
    public void Momentum_compares_the_price_with_a_number_of_days_ago()
    {
        var s = new Momentum(2);
        Assert.True(s.WantsToBuy([9, 2, 1, 3]));
        Assert.False(s.WantsToBuy([1, 3, 1, 3]));
    }

    [Fact]
    public void Below_average_buys_well_below_the_average()
    {
        var s = new BelowAverage(4, 10);
        Assert.False(s.WantsToBuy([100, 100, 100, 90])); // 7.7% below the average of 97.5
        Assert.True(s.WantsToBuy([100, 100, 100, 80]));
    }

    [Fact]
    public void Streak_buys_after_falls_in_a_row()
    {
        var s = new Streak(3);
        Assert.True(s.WantsToBuy([4, 3, 2, 1]));
        Assert.False(s.WantsToBuy([4, 3, 3, 2])); // an unchanged day breaks the streak
    }

    [Theory]
    [InlineData("Breakout 55/20", "Breakout 55")]
    [InlineData("Hourly: Breakout 20/10", "Hourly: Breakout 20")]
    [InlineData("Streak 3/2", "Streak 3")]
    [InlineData("RSI 14 (30/55)", "RSI 14 (30)")]
    [InlineData("Hourly: RSI 14 (30/55)", "Hourly: RSI 14 (30)")]
    [InlineData("Moving averages 50/200", "Moving averages 50/200")]
    [InlineData("Below average 50 (5%)", "Below average 50 (5%)")]
    public void Names_from_before_rules_only_bought_still_lead_to_the_rule(string stored, string current)
    {
        Assert.Equal(current, StrategyCatalog.Find(stored)!.Name);
        Assert.NotNull(StrategyCatalog.FamilyOf(stored));
    }

    [Fact]
    public void Best_rule_follows_the_rule_that_earned_most_lately()
    {
        var best = new BestRule(60);
        double[] rising = [.. Enumerable.Range(0, 300).Select(i => 100 * Math.Pow(1.01, i))];
        Assert.IsType<MovingAverageCross>(best.Choose(rising).Strategy); // the first of the rules that bought
        Assert.True(best.WantsToBuy(rising));

        // Sharp falls that recover at once, on the way up: only buying after a few falling days pays.
        double[] pattern = [100, 97, 94, 91, 96];
        double[] waves = [.. Enumerable.Range(0, 300).Select(i => pattern[i % 5] * Math.Pow(1.004, i))];
        Assert.IsType<Streak>(best.Choose(waves).Strategy);
    }

    [Fact]
    public void Best_rule_compares_results_with_the_profit_and_loss_the_bots_sell_at()
    {
        double[] rising = [.. Enumerable.Range(0, 300).Select(i => 100 * Math.Pow(1.01, i))];
        IStrategy best = new BestRule(60);
        Assert.InRange(best.SellingAt(0.05).Choose(rising).Growth, 1.04, 1.07);
        Assert.InRange(best.SellingAt(0.20).Choose(rising).Growth, 1.19, 1.22);
    }

    [Fact]
    public void Best_rule_stays_out_when_no_rule_made_a_profit()
    {
        double[] falling = [.. Enumerable.Range(0, 300).Select(i => 100 * Math.Pow(0.99, i))];
        var best = new BestRule(60);
        Assert.IsType<StayOut>(best.Choose(falling).Strategy);
        Assert.False(best.WantsToBuy(falling));
    }

    [Fact]
    public void Best_hourly_rule_picks_from_the_hourly_rules_and_says_what_they_earned()
    {
        var best = new BestRule(60, Hourly: true);
        double[] rising = [.. Enumerable.Range(0, best.Warmup).Select(i => 100 * Math.Pow(1.01, i))];
        var choice = best.Choose(rising);
        Assert.True(choice.Strategy.Hourly);
        Assert.InRange(choice.Growth, 1.09, 1.12); // sold at 10% profit, and the signal never dropped
        Assert.All(StrategyCatalog.PickableHourly, s => Assert.Equal(s, StrategyCatalog.Find(s.Name)));
        Assert.All(StrategyCatalog.PickableHourly, s => Assert.NotNull(StrategyCatalog.FamilyOf(s.Name)));
    }

    [Fact]
    public void Every_variant_has_its_own_name() // bots are stored by name
    {
        var names = StrategyCatalog.All.SelectMany(f => f.Variants.Append(f.Default).Distinct()).Select(s => s.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }
}

public class BotPolicyTests
{
    [Theory]
    [InlineData(false, false, BotMove.Wait)]
    [InlineData(false, true, BotMove.Wait)] // the signal dropped, so the next one counts again
    [InlineData(true, true, BotMove.WaitForDrop)]
    [InlineData(true, false, BotMove.Buy)]
    public void Buys_on_a_signal_unless_it_just_sold(bool wantsToBuy, bool blocked, BotMove expected) =>
        Assert.Equal(expected, BotPolicy.Enter(wantsToBuy, blocked));

    [Theory]
    [InlineData(90, 90, BotMove.StopLoss)]
    [InlineData(91, 109, BotMove.Hold)]
    [InlineData(110, 110, BotMove.TakeProfit)]
    [InlineData(80, 120, BotMove.StopLoss)] // both hit: the loss is assumed to be first
    public void Sells_at_the_limits_only(int low, int high, BotMove expected) =>
        Assert.Equal(expected, BotPolicy.LimitsFor<decimal>(100, 0.10m, 0.10m).Check(low, high));

    [Fact]
    public void Keeps_what_it_has_without_limits() =>
        Assert.Equal(BotMove.Hold, BotPolicy.LimitsFor<double>(100, null, null).Check(1, 1000));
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
        public bool WantsToBuy(ReadOnlySpan<double> closes) => Signals[closes.Length - 1];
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
        public bool WantsToBuy(ReadOnlySpan<double> closes) { LastSeen.Add(closes[^1]); return false; }
    }

    [Fact]
    public void Costs_reduce_the_result()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (90, 90, 90));
        var result = Backtester.Run(candles, new Scripted(true, false), new BacktestOptions(1000, new CostModel(0.01, 0), StopLoss: 0.10));
        Assert.Equal(2, result.Orders);
        Assert.Equal(1000 / 1.01 * 0.9 * 0.99, result.Curve[^1].Equity, 6);
        Assert.Equal(1000 / 1.01 * 0.01 * 1.9, result.CostsPaid, 6);
    }

    [Fact]
    public void Slippage_makes_buying_dearer_and_selling_cheaper()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (80, 80, 80));
        var result = Backtester.Run(candles, new Scripted(true, false), new BacktestOptions(1000, new CostModel(0, 0.01), StopLoss: 0.10));
        Assert.Equal(1000 / 101d * 80 * 0.99, result.Curve[^1].Equity, 6);
        Assert.Equal(1000 / 101d * (1 + 0.8), result.CostsPaid, 6);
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
        var options = Free with { TakeProfit = 0.10 };
        Assert.Equal(1100, Backtester.Run(Candles((100, 100, 100), (100, 100, 120), (120, 120, 200)), new Scripted(true, true), options).Curve[^1].Equity, 6);
        Assert.Equal(1200, Backtester.Run(Candles((100, 100, 100), (100, 100, 100), (120, 120, 200)), new Scripted(true, true), options).Curve[^1].Equity, 6);
    }

    [Fact]
    public void Position_is_kept_when_the_signal_drops_between_the_limits()
    {
        var candles = Candles((100, 100, 100), (100, 100, 100), (95, 95, 95), (105, 105, 105));
        var result = Backtester.Run(candles, new Scripted(true, false, false), BacktestOptions.LikeBots(0.10m) with { StartCapital = 1000, Costs = CostModel.Free });
        Assert.Equal(1, result.Orders);
        Assert.Equal(1050, result.Curve[^1].Equity, 6);
    }

    [Fact]
    public void Lower_limit_goes_first_when_both_were_hit()
    {
        var candles = Candles((100, 100, 100), (100, 90, 120));
        Assert.Equal(900, Backtester.Run(candles, new Scripted(true), BacktestOptions.LikeBots(0.10m) with { StartCapital = 1000, Costs = CostModel.Free }).Curve[^1].Equity, 6);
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
    private static Quote At(decimal price, string symbol = "A") => new(symbol, price, DateTimeOffset.UnixEpoch);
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
    public void Expected_profit_is_what_the_sale_then_earns()
    {
        var p = New(new CostModel());
        Assert.Null(p.ProfitAt("A", 110));
        p.Buy(At(100), 1000, Prices, "test");
        foreach (var price in new[] { p.SellLimits("A")?.StopLoss, p.SellLimits("A")?.TakeProfit })
        {
            var expected = p.ProfitAt("A", price);
            Assert.Equal(expected, p.Sell(At(price!.Value), "test").RealizedProfit);
            p.Buy(At(100), 1000, Prices, "test");
        }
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
    public void Limits_lie_ten_percent_from_the_purchase()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        Assert.Equal(new SellLimits<decimal>(90, 110), p.SellLimits("A"));
        Assert.Null(p.SellLimits("B"));
    }

    [Fact]
    public void Selling_one_position_leaves_the_others_alone()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        p.Buy(At(50, "B"), 2000, Prices, "test");
        var fill = p.Sell(At(120), "test");
        Assert.Equal(200, fill.RealizedProfit);
        Assert.Equal(8200, p.Cash);
        Assert.Equal(new Position("B", 40, 50), Assert.Single(p.Positions));
    }

    [Fact]
    public void Account_value_counts_every_position_at_its_own_price()
    {
        var p = New();
        p.Buy(At(100), 1000, Prices, "test");
        p.Buy(At(50, "B"), 2000, Prices, "test");
        p.Buy(At(10, "C"), 500, Prices, "test");
        // Cash 6500, A 10 x 120, B 40 x 45, and C without a price at the 500 it cost.
        Assert.Equal(10_000, p.Equity(new Dictionary<string, decimal> { ["A"] = 120, ["B"] = 45 }));
    }

    [Fact]
    public void Position_limit_is_a_share_of_the_whole_account()
    {
        var p = New();
        p.Buy(At(100), 2500, Prices, "test");
        Assert.Equal(0, p.MaxBuyAmount("A", Prices));
        Assert.Equal(2500, p.MaxBuyAmount("B", Prices));
        // A doubles: the account is worth 12,500, so there is more room for B but still none for A.
        var risen = new Dictionary<string, decimal> { ["A"] = 200 };
        Assert.Equal(0, p.MaxBuyAmount("A", risen));
        Assert.Equal(3125, p.MaxBuyAmount("B", risen));
    }

    [Fact]
    public void Positions_share_the_same_cash()
    {
        var p = New();
        foreach (var symbol in new[] { "A", "B", "C" }) p.Buy(At(100, symbol), 2500, Prices, "test");
        p.Buy(At(100, "D"), 2000, Prices, "test");
        Assert.Equal(500, p.MaxBuyAmount("E", Prices));
        var error = Assert.Throws<OrderRejectedException>(() => p.Buy(At(100, "E"), 501, Prices, "test"));
        Assert.StartsWith("Not enough cash", error.Message);
        Assert.Equal(4, p.Positions.Count);
    }

    [Fact]
    public void Profits_of_all_sales_add_up_to_what_the_account_gained()
    {
        var p = New(new CostModel(0.01, 0.01));
        p.Buy(At(100), 1000, Prices, "test");
        p.Buy(At(50, "B"), 2000, Prices, "test");
        var profit = p.Sell(At(120), "test").RealizedProfit;
        var loss = p.Sell(At(45, "B"), "test").RealizedProfit;
        Assert.True(profit > 0 && loss < 0);
        Assert.Equal(p.Cash - 10_000, profit + loss, 10);
    }
}
