using PaperTrader.Core;

namespace PaperTrader.Tests;

public class TriggerTests
{
    public static TheoryData<string> Strategies => [.. StrategyCatalog.All.Where(f => f.Default is not BestRule).Select(f => f.Default.Name)];

    /// <summary>The price shown must really make the strategy buy, and a slightly less extreme one must not.</summary>
    [Theory, MemberData(nameof(Strategies))]
    public void Trigger_price_is_where_the_bot_buys(string name)
    {
        var strategy = StrategyCatalog.Find(name)!;
        var found = 0;
        for (var phase = 0; phase < 12; phase++)
        {
            double[] closes = [.. Enumerable.Range(0, 300).Select(i => 100 + 15 * Math.Sin(i / 40d + phase / 2d) + 2 * Math.Sin(i * 1.7))];
            if (Trigger.Find(strategy, closes) is not { } t) continue;
            found++;
            var miss = t.Price * (t.Above ? 0.999 : 1.001);
            Assert.True(strategy.WantsToBuy([.. closes, .. Enumerable.Repeat(t.Price, t.Days)]));
            Assert.False(strategy.WantsToBuy([.. closes, .. Enumerable.Repeat(miss, t.Days)]));
        }
        Assert.True(found >= 2, $"Only {found} triggers found");
    }

    [Fact]
    public void Breakout_buys_just_above_the_highest_price()
    {
        double[] closes = [.. Enumerable.Repeat(100d, 56), 120, 110];
        var t = Trigger.Find(new Breakout(55), closes)!;
        Assert.Equal((1, true), (t.Days, t.Above));
        Assert.Equal(120, t.Price, 6);
    }
}
