using System.Globalization;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;
using PaperTrader.Web;
using PaperTrader.Web.Components;
using PaperTrader.Web.Market;
using PaperTrader.Web.Report;
using PaperTrader.Web.Trading;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-GB");

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddLocalization();

var data = Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(data);
builder.Services.AddDbContextFactory<TradingDb>(o => o.UseSqlite($"Data Source={Path.Combine(data, "papertrader.db")}"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AccountStore>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton(services => new YahooClient(
    new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(15) })
    {
        BaseAddress = new Uri("https://query1.finance.yahoo.com/"),
        Timeout = TimeSpan.FromSeconds(20),
        DefaultRequestHeaders = { { "User-Agent", "Mozilla/5.0" } },
    },
    services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<IHistoryProvider>(services => services.GetRequiredService<YahooClient>());
builder.Services.AddSingleton<IPriceProvider, YahooPrices>();
builder.Services.AddSingleton<IPriceProvider, CoinbasePrices>();

builder.Services.AddSingleton<TradingEngine>();
builder.Services.AddHostedService(services => services.GetRequiredService<TradingEngine>());
builder.Services.AddHostedService<HistoryFeed>();
builder.Services.AddHostedService<HourFeed>();
builder.Services.AddHostedService<PriceFeed>();

var app = builder.Build();

// "report <folder>" writes the static results page and exits without starting the server or the feeds.
if (args is ["report", var folder])
{
    await ReportGenerator.RunAsync(app.Services, app.Environment, folder);
    return;
}

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error", createScopeForErrors: true);
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

// The visitor's own choice first, then the browser's language.
var languages = Languages.All.Select(l => l.Code).ToArray();
var localization = new RequestLocalizationOptions()
    .SetDefaultCulture(languages[0]).AddSupportedCultures(languages).AddSupportedUICultures(languages);
localization.RequestCultureProviders = [new CookieRequestCultureProvider(), new AcceptLanguageHeaderRequestCultureProvider()];
app.UseRequestLocalization(localization);

app.UseAntiforgery();
app.MapGet("/language/{code}", (string code, string? page, HttpContext http) =>
{
    if (languages.Contains(code))
        http.Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(code)),
            new CookieOptions { MaxAge = TimeSpan.FromDays(365), IsEssential = true, SameSite = SameSiteMode.Lax });
    return Results.LocalRedirect("~/" + page?.TrimStart('/', '\\'));
});
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
