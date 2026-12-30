using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Report;

public sealed record InstrumentReport(Instrument Instrument, IReadOnlyList<(StrategyFamily Family, OptimisationResult Outcome)> Results)
{
    public BacktestResult BuyAndHold => Results[0].Outcome.UnseenBuyAndHold;
    public DateOnly From => Results[0].Outcome.SplitDate;
}

/// <summary>Writes the static results page. Any failure throws, so an incomplete page is never published.</summary>
public static class ReportGenerator
{
    public static async Task RunAsync(IServiceProvider services, IWebHostEnvironment environment, string folder)
    {
        var history = services.GetRequiredService<IHistoryProvider>();
        var reports = new List<InstrumentReport>();
        foreach (var instrument in Instrument.All)
            reports.Add(Analyse(instrument, await FetchAsync(history, instrument.Symbol)));

        var html = await RenderAsync(services, reports, DateOnly.FromDateTime(DateTime.UtcNow));
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(environment.WebRootPath, "app.css"), Path.Combine(folder, "app.css"), true);
        var fonts = Directory.CreateDirectory(Path.Combine(folder, "fonts")).FullName;
        foreach (var font in Directory.GetFiles(Path.Combine(environment.WebRootPath, "fonts")))
            File.Copy(font, Path.Combine(fonts, Path.GetFileName(font)), true);
        File.Copy(Path.Combine(environment.ContentRootPath, "Components", "Charts", "LineChart.razor.js"), Path.Combine(folder, "chart.js"), true);
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), html);
        Console.WriteLine($"Report for {reports.Count} instruments written to {Path.GetFullPath(folder)}");
    }

    public static InstrumentReport Analyse(Instrument instrument, IReadOnlyList<Candle> candles)
    {
        if (candles.Count < Optimiser.MinimumCandles) throw new InvalidOperationException($"Only {candles.Count} days of history for {instrument.Symbol}.");
        return new InstrumentReport(instrument, [.. StrategyCatalog.Daily.Select(f => (f, Optimiser.Run(candles, f, BacktestOptions.LikeBots(new RiskLimits().SellAt))))]);
    }

    public static async Task<string> RenderAsync(IServiceProvider services, IReadOnlyList<InstrumentReport> reports, DateOnly date)
    {
        // The published page is in English, whatever the machine is set to.
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
        await using var scope = services.CreateAsyncScope();
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, services.GetRequiredService<ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<ResultsPage>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(ResultsPage.Reports)] = reports,
                [nameof(ResultsPage.Date)] = date,
            }));
            return "<!DOCTYPE html>\n" + page.ToHtmlString();
        });
    }

    private static async Task<IReadOnlyList<Candle>> FetchAsync(IHistoryProvider history, string symbol)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await history.GetHistoryAsync(symbol, CancellationToken.None);
            }
            catch (Exception e) when (attempt < 4)
            {
                Console.WriteLine($"{symbol}: {e.Message} Trying again.");
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
            }
        }
    }
}
