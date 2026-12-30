using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using PaperTrader.Core;
using PaperTrader.Web;
using PaperTrader.Web.Components;
using PaperTrader.Web.Market;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

public sealed class BotTextTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
    private readonly IStringLocalizer _texts;

    public BotTextTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
        _texts = _services.GetRequiredService<IStringLocalizer<Texts>>();
    }

    public void Dispose() => _services.Dispose();

    [Theory]
    [InlineData(1, true, false, "Buys if a day closes at about €100.00 or higher.")]
    [InlineData(1, false, false, "Buys if a day closes at about €100.00 or lower.")]
    [InlineData(30, true, false, "Buys if the price stays at about €100.00 or higher for 30 days.")]
    [InlineData(30, false, false, "Buys if the price stays at about €100.00 or lower for 30 days.")]
    [InlineData(1, true, true, "Buys if an hour ends at about €100.00 or higher.")]
    [InlineData(1, false, true, "Buys if an hour ends at about €100.00 or lower.")]
    [InlineData(30, true, true, "Buys if the price stays at about €100.00 or higher for 30 hours.")]
    public void Buy_price_says_what_the_bot_will_do(int days, bool above, bool hourly, string expected) =>
        Assert.Equal(expected, BotText.BuyPrice(_texts, new Trigger(100, days, above), hourly));

    [Fact]
    public void Plan_of_a_bot_that_bought_is_one_profit_and_one_loss()
    {
        var view = View(BotStatus.Invested, true, 2500, b => b with { Sale = new SellPlan(90, 110, -102.4m, 97.2m) });
        Assert.Equal("Sells at about €97 profit (price €110.00), or at about €102 loss (price €90.00).", BotText.Plan(_texts, view));
        Assert.Equal(BotText.Status(_texts, BotStatus.Blocked), BotText.Plan(_texts, View(BotStatus.Blocked, true, 2500)));
    }

    [Theory]
    [InlineData("Breakout 55/20", "Breakout")]
    [InlineData("Hourly: Streak 3/2", "Several falls in a row")]
    [InlineData("Breakout 100/50", "Breakout (Breakout 100)")]
    public void Old_names_in_the_logbook_are_still_explained(string stored, string expected)
    {
        Assert.Equal(expected, BotText.Label(_texts, stored));
        Assert.NotEqual("", BotText.Facts(_texts, stored, new Reading(1, 2)));
    }

    [Fact]
    public void Hourly_rules_are_explained_in_hours()
    {
        Assert.All(StrategyCatalog.PickableHourly, s => Assert.NotEqual("", BotText.Facts(_texts, s.Name, new Reading(1, 2))));
        Assert.Equal("It buys when the price is higher than 20 hours earlier.", BotText.Rule(_texts, "Hourly: Momentum 20", default));
        Assert.Equal("Riding the rise", BotText.Label(_texts, "Hourly: Momentum 20"));
    }

    [Fact]
    public void Buy_price_leaves_out_cents_on_large_amounts() =>
        Assert.Equal("Buys if a day closes at about €77,495 or higher.", BotText.BuyPrice(_texts, new Trigger(77495.11, 1, true)));

    [Theory]
    [InlineData(150, true, "50.0% up")]
    [InlineData(80, false, "20.0% down")]
    [InlineData(90, true, "")]
    [InlineData(110, false, "")]
    public void To_go_says_how_far_the_price_still_has_to_move(double trigger, bool above, string expected) =>
        Assert.Equal(expected, BotText.ToGo(_texts, View(BotStatus.Waiting, true, 2500, b => b with { Trigger = new Trigger(trigger, 1, above) }) with { Quote = new Quote("ASML.AS", 100, default) }));

    [Fact]
    public void Every_status_has_its_own_text()
    {
        var texts = Enum.GetValues<BotStatus>().Select(s => BotText.Status(_texts, s)).ToList();
        Assert.DoesNotContain("", texts);
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    public void Every_strategy_is_explained() =>
        Assert.All(StrategyCatalog.All, f =>
        {
            // The best rule shows the numbers of the rule it picked.
            if (f.Default is not BestRule) Assert.NotEqual("", BotText.Facts(_texts, f.Default.Name, new Reading(1, 2)));
            Assert.NotEqual("", BotText.Rule(_texts, f.Default.Name, new Reading(1, 2)));
        });

    [Theory]
    [InlineData(BotStatus.WantsToBuy, false, 2500, false, "There is no fresh price")]
    [InlineData(BotStatus.WantsToSell, false, 2500, false, "There is no fresh price")]
    [InlineData(BotStatus.WantsToBuy, true, 2500, true, "Buying is paused")]
    [InlineData(BotStatus.WantsToBuy, true, 49, false, "There is too little cash")]
    [InlineData(BotStatus.Blocked, true, 2500, false, "The position was sold")]
    public void Obstacle_explains_why_a_bot_does_not_trade(BotStatus status, bool canTrade, int maxBuy, bool paused, string expected) =>
        Assert.StartsWith(expected, BotText.Obstacle(_texts, View(status, canTrade, maxBuy), paused));

    [Fact]
    public void Last_check_shows_the_time_or_that_it_is_not_looking()
    {
        var time = new DateTimeOffset(2026, 6, 10, 12, 0, 5, TimeSpan.Zero); // two hours later in Amsterdam
        string Check(bool canTrade, DateTimeOffset? at) => BotText.LastCheck(_texts, View(BotStatus.Waiting, canTrade, 50, b => b with { Checked = at }));
        Assert.Equal("Price checked at 14:00:05", Check(true, time));
        Assert.Equal("", Check(true, null));
        Assert.StartsWith("Not checking now, no new prices. Last time: 10 Jun", Check(false, time));
        Assert.Equal("Not checking now, no new prices", Check(false, null));
    }

    [Fact]
    public void Nothing_is_in_the_way_of_a_bot_that_can_trade() =>
        Assert.Equal("", BotText.Obstacle(_texts, View(BotStatus.WantsToBuy, true, 50), false));

    /// <summary>These texts are in existing databases, so they must never change.</summary>
    [Fact]
    public void Order_reasons_keep_their_stored_form_and_lead_back_to_the_strategy()
    {
        Assert.Equal("Manual", OrderReason.Manual);
        Assert.Equal("Bot: stop-loss", OrderReason.StopLoss);
        Assert.Equal("Bot: Breakout 55/20", OrderReason.Rule("Breakout 55/20"));
        Assert.Equal("Breakout 55/20", OrderReason.StrategyOf("Bot: Breakout 55/20"));
        Assert.Null(OrderReason.StrategyOf(OrderReason.Manual));
        Assert.Null(OrderReason.StrategyOf(OrderReason.StopLoss));
        Assert.Equal("Bot: take profit", OrderReason.TakeProfit);
        Assert.Equal("Bot: trailing stop", OrderReason.TrailingStop);
        Assert.Null(OrderReason.StrategyOf(OrderReason.TakeProfit));
        Assert.Null(OrderReason.StrategyOf(OrderReason.TrailingStop));
    }

    private static InstrumentView View(BotStatus status, bool canTrade, decimal maxBuy, Func<BotInfo, BotInfo>? change = null)
    {
        var bot = new BotInfo("Breakout 55/20", status, ByTrader: false, Budget: maxBuy);
        return new(Instrument.All[0], null, null, canTrade, null, 0, 0, maxBuy, change?.Invoke(bot) ?? bot);
    }
}
