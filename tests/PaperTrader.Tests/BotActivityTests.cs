using System.Globalization;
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
    [InlineData(105, 75)] // 5% up: halfway, because the line reaches at least 10%
    [InlineData(95, 25)]
    [InlineData(150, 100)] // a goal far away sets the reach itself
    [InlineData(50, 0)]
    public void Goal_lies_on_the_side_the_price_has_to_move_to(int goal, double expected) =>
        Assert.Equal(expected, PriceTrack.Of(100, goal, null).Goal, 6);

    [Fact]
    public void Stop_loss_shares_the_scale_of_the_goal()
    {
        var track = PriceTrack.Of(100, 110, 80);
        Assert.Equal(75, track.Goal, 6);
        Assert.Equal(0, track.Stop!.Value, 6);
        Assert.Equal((50, 25), (track.WayStart, Math.Round(track.WayLength, 6)));
    }

    [Fact]
    public async Task Line_is_drawn_with_decimal_points_in_dutch()
    {
        var html = await Render(new Trigger(102.5, 1, true), 100);
        Assert.Contains("left:50%;width:12.5%", html);
        Assert.Contains("class=\"goal\" style=\"left:62.5%\"", html);
        Assert.Contains("Nog te gaan", html);
    }

    [Fact]
    public async Task No_way_to_go_when_the_price_is_already_there()
    {
        var html = await Render(new Trigger(95, 1, true), 100);
        Assert.Contains("class=\"goal\"", html);
        Assert.DoesNotContain("class=\"way\"", html);
        Assert.DoesNotContain("Nog te gaan", html);
    }

    [Fact]
    public async Task No_line_without_a_trigger() =>
        Assert.DoesNotContain("class=\"track\"", await Render(null, 100));

    private static async Task<string> Render(Trigger? trigger, decimal price)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("nl");
        await using var services = new ServiceCollection().AddLogging().AddLocalization().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var instrument = Instrument.All[0];
        var view = new InstrumentView(instrument, new Quote(instrument.Symbol, price, DateTimeOffset.UnixEpoch), null, true,
            null, 0, 0, 2500, "Breakout 55/20", BotStatus.Waiting, null, null, trigger);
        var snapshot = new EngineSnapshot(10_000, 10_000, 0, false, [view], [], [], []);
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<BotActivity>(
            ParameterView.FromDictionary(new Dictionary<string, object?> { ["Snapshot"] = snapshot }))).ToHtmlString());
    }
}
