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
    [InlineData(false, 1, true, "Buys if a day closes at about €100.00 or higher.")]
    [InlineData(false, 1, false, "Buys if a day closes at about €100.00 or lower.")]
    [InlineData(false, 30, true, "Buys if the price stays at about €100.00 or higher for 30 days.")]
    [InlineData(true, 1, true, "Sells if a day closes at about €100.00 or higher.")]
    [InlineData(true, 1, false, "Sells if a day closes at about €100.00 or lower.")]
    [InlineData(true, 30, false, "Sells if the price stays at about €100.00 or lower for 30 days.")]
    public void Trigger_price_says_what_the_bot_will_do(bool held, int days, bool above, string expected) =>
        Assert.Equal(expected, BotText.TriggerPrice(_texts, new Trigger(100, days, above), held));

    [Fact]
    public void Trigger_price_leaves_out_cents_on_large_amounts() =>
        Assert.Equal("Buys if a day closes at about €77,495 or higher.", BotText.TriggerPrice(_texts, new Trigger(77495.11, 1, true), false));

    [Theory]
    [InlineData(150, true, "50.0% up")]
    [InlineData(80, false, "20.0% down")]
    [InlineData(90, true, "")]
    [InlineData(110, false, "")]
    public void To_go_says_how_far_the_price_still_has_to_move(double trigger, bool above, string expected) =>
        Assert.Equal(expected, BotText.ToGo(_texts, new Trigger(trigger, 1, above), 100));

    [Fact]
    public void Every_status_has_its_own_text()
    {
        var texts = Enum.GetValues<BotStatus>().Select(s => BotText.Status(_texts, s)).ToList();
        Assert.DoesNotContain("", texts);
        Assert.Equal(texts.Count, texts.Distinct().Count());
    }

    [Fact]
    public void Every_strategy_is_explained_both_before_and_after_buying() =>
        Assert.All(StrategyCatalog.All, f => Assert.All(new[] { false, true }, held =>
        {
            // The best rule shows the numbers of the rule it picked.
            if (f.Default is not BestRule) Assert.NotEqual("", BotText.Facts(_texts, f.Default.Name, new Reading(1, 2), held));
            Assert.NotEqual("", BotText.Rule(_texts, f.Default.Name, new Reading(1, 2), held));
        }));

    [Theory]
    [InlineData(BotStatus.WantsToBuy, false, 2500, false, "There is no fresh price")]
    [InlineData(BotStatus.WantsToSell, false, 2500, false, "There is no fresh price")]
    [InlineData(BotStatus.WantsToBuy, true, 2500, true, "Buying is paused")]
    [InlineData(BotStatus.WantsToBuy, true, 49, false, "There is too little cash")]
    [InlineData(BotStatus.Blocked, true, 2500, false, "The position was sold early")]
    public void Obstacle_explains_why_a_bot_does_not_trade(BotStatus status, bool canTrade, int maxBuy, bool paused, string expected) =>
        Assert.StartsWith(expected, BotText.Obstacle(_texts, View(status, canTrade, maxBuy), paused));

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

    private static InstrumentView View(BotStatus status, bool canTrade, decimal maxBuy) =>
        new(Instrument.All[0], null, null, canTrade, null, 0, 0, maxBuy, "Breakout 55/20", status, null, null, null);
}
