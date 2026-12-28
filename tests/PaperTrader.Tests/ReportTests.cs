using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using PaperTrader.Core;
using PaperTrader.Web.Market;
using PaperTrader.Web.Report;

namespace PaperTrader.Tests;

public class ReportTests
{
    private sealed class NoJs : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new NotSupportedException();
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken ct, object?[]? args) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Page_is_complete_and_shows_every_instrument()
    {
        var random = new Random(7);
        var price = 100d;
        List<Candle> candles = [.. Enumerable.Range(0, 1500).Select(i =>
        {
            price *= 1 + (random.NextDouble() - 0.49) * 0.03;
            return new Candle(new DateOnly(2020, 1, 1).AddDays(i), price, price, price, price);
        })];
        await using var services = new ServiceCollection().AddLogging().AddLocalization().AddScoped<IJSRuntime, NoJs>().BuildServiceProvider();
        var results = ReportGenerator.Analyse(Instrument.All[0], candles).Results;
        var html = await ReportGenerator.RenderAsync(services,
            [.. Instrument.All.Select(i => new InstrumentReport(i, results))], new DateOnly(2026, 1, 2));

        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.EndsWith("</html>", html.TrimEnd());
        Assert.All(Instrument.All, i => Assert.Contains($"<h2>{System.Net.WebUtility.HtmlEncode(i.Name)}</h2>", html));
        Assert.Equal(Instrument.All.Count * (StrategyCatalog.Daily.Count + 1), Regex.Count(html, "<path class=\"line"));
        Assert.DoesNotContain("NaN", html);
    }

    [Fact]
    public void Too_little_history_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => ReportGenerator.Analyse(Instrument.All[0], []));
}
