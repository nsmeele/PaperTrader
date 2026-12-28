using PaperTrader.Core;

namespace PaperTrader.Tests;

public class TriggerTests
{
    public static TheoryData<string> Strategies => [.. StrategyCatalog.All.Where(f => f.Default is not BestRule).Select(f => f.Default.Name)];

    /// <summary>The price shown must really make the strategy act, and a slightly less extreme one must not.</summary>
    [Theory, MemberData(nameof(Strategies))]
    public void Trigger_price_is_where_the_signal_changes(string name)
    {
        var strategy = StrategyCatalog.Find(name)!;
        var found = 0;
        foreach (var isLong in new[] { false, true })
        for (var phase = 0; phase < 12; phase++)
        {
            double[] closes = [.. Enumerable.Range(0, 300).Select(i => 100 + 15 * Math.Sin(i / 40d + phase / 2d) + 2 * Math.Sin(i * 1.7))];
            if (Trigger.Find(strategy, closes, isLong) is not { } t) continue;
            found++;
            var miss = t.Price * (t.Above ? 0.999 : 1.001);
            Assert.NotEqual(isLong, strategy.WantsLong([.. closes, .. Enumerable.Repeat(t.Price, t.Days)], isLong));
            Assert.Equal(isLong, strategy.WantsLong([.. closes, .. Enumerable.Repeat(miss, t.Days)], isLong));
        }
        Assert.True(found >= 4, $"Only {found} triggers found");
    }

    [Fact]
    public void Breakout_buys_just_above_the_highest_price()
    {
        double[] closes = [.. Enumerable.Repeat(100d, 56), 120, 110];
        var t = Trigger.Find(new Breakout(55, 20), closes, false)!;
        Assert.Equal((1, true), (t.Days, t.Above));
        Assert.Equal(120, t.Price, 6);
    }
}
