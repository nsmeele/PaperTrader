using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaperTrader.Core;
using PaperTrader.Web.Components;
using PaperTrader.Web.Market;
using PaperTrader.Web.Trading;

namespace PaperTrader.Tests;

public class BotActivityTests
{
    [Theory]
    [InlineData(100, 50, 50, 0)]
    [InlineData(105, 75, 50, 25)] // halfway to the profit
    [InlineData(95, 25, 25, 25)] // halfway to the loss
    [InlineData(150, 100, 50, 50)] // past the end
    [InlineData(50, 0, 0, 50)]
    public void Price_lies_between_the_loss_and_the_profit(int now, double expected, double start, double length)
    {
        var track = PriceTrack.Held(now, 100, 90, 110);
        Assert.Equal(expected, track.Now, 6);
        Assert.Equal(50, track.Middle, 6);
        Assert.Equal(start, track.FillStart, 6);
        Assert.Equal(length, track.FillLength, 6);
    }

    [Fact]
    public void Without_room_between_loss_and_profit_the_price_is_in_the_middle() =>
        Assert.Equal(new PriceTrack(50, 50), PriceTrack.Held(100, 100, 100, 100));

    [Theory]
    [InlineData(100, 50)]
    [InlineData(105, 75)]
    [InlineData(95, 25)]
    [InlineData(200, 100)]
    public void Price_to_buy_at_is_in_the_middle(int now, double expected) =>
        Assert.Equal(expected, PriceTrack.Buying(now, 100).Now, 6);

    [Fact]
    public async Task Gauge_is_drawn_with_decimal_points_in_dutch()
    {
        var html = await Render(new Trigger(100, 1, false), 102.5m);
        Assert.Contains("left:50%;width:12.5%", html);
        Assert.Contains("class=\"now\" style=\"left:62.5%\"", html);
        Assert.Contains("2,4% omlaag", html);
    }

    [Theory]
    [InlineData(105, "gauge gain", "left:75%")]
    [InlineData(95, "gauge loss", "left:25%")]
    public async Task Position_shows_whether_it_is_in_profit(int price, string look, string place)
    {
        var html = WebUtility.HtmlDecode(await Render(null, price, 100));
        Assert.Contains(look, html);
        Assert.Contains($"class=\"now\" style=\"{place}\"", html);
        Assert.Contains("Verkoopt bij ongeveer €\u00a010 winst (prijs €\u00a0110,00), of bij ongeveer €\u00a010 verlies (prijs €\u00a090,00).", html);
        Assert.Contains("omhoog", html);
        Assert.DoesNotContain("tot hij koopt", html);
    }

    [Fact]
    public async Task No_way_to_go_when_the_price_is_already_there()
    {
        var html = await Render(new Trigger(95, 1, true), 100);
        Assert.Contains("gauge buying", html);
        Assert.DoesNotContain("omhoog", html);
    }

    [Fact]
    public async Task No_gauge_without_a_trigger() =>
        Assert.DoesNotContain("class=\"gauge", await Render(null, 100));

    private static async Task<string> Render(Trigger? trigger, decimal price, decimal? paid = null)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("nl");
        await using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var instrument = Instrument.All[0];
        var position = paid is { } p ? new Position(instrument.Symbol, 1, p) : null;
        var bot = new BotInfo("Breakout 55/20", BotStatus.Waiting, ByTrader: false, Budget: 2500)
        {
            Trigger = trigger,
            Sale = paid is { } cost ? new SellPlan(cost * 0.9m, cost * 1.1m, cost * -0.1m, cost * 0.1m) : null,
        };
        var view = new InstrumentView(instrument, new Quote(instrument.Symbol, price, DateTimeOffset.UnixEpoch), null, true,
            position, position is null ? 0 : price, position is null ? 0 : price - position.AveragePrice, 2500, bot);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BotBoard>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Bots"] = new[] { view } }))).ToHtmlString());
    }
}
