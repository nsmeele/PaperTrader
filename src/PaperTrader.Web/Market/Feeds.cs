using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using PaperTrader.Core;
using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Market;

/// <summary>Fetches something for each instrument in turn, at a fixed interval. One failure doesn't stop the rest.</summary>
public abstract class PollingFeed(string what, TimeSpan interval, IEnumerable<Instrument> instruments, ILogger log) : BackgroundService
{
    protected abstract Task FetchAsync(string symbol, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            foreach (var instrument in instruments)
            {
                try
                {
                    await FetchAsync(instrument.Symbol, ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("No {What} for {Symbol}: {Message}", what, instrument.Symbol, e.Message);
                }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

/// <summary>Keeps the daily candles behind the bot signals up to date.</summary>
public sealed class HistoryFeed(HistoryStore history, TradingEngine engine, ILogger<HistoryFeed> log)
    : PollingFeed("history", TimeSpan.FromMinutes(10), Instrument.All, log)
{
    protected override async Task FetchAsync(string symbol, CancellationToken ct) =>
        engine.OnHistory(symbol, await history.GetAsync(symbol, ct));
}

/// <summary>Keeps the hourly candles up to date, only for instruments with a bot that decides on them.</summary>
public sealed class HourFeed(YahooClient yahoo, TradingEngine engine, ILogger<HourFeed> log)
    : PollingFeed("hourly prices", TimeSpan.FromMinutes(2), Instrument.All.Where(i => NeedsHours(engine, i)), log)
{
    // Enough for the slowest variant, also for shares that trade eight hours a day.
    protected override async Task FetchAsync(string symbol, CancellationToken ct) =>
        engine.OnHours(symbol, await yahoo.GetHoursAsync(symbol, "1mo", ct));

    private static bool NeedsHours(TradingEngine engine, Instrument instrument) =>
        engine.Snapshot?.Instruments.FirstOrDefault(i => i.Instrument == instrument)?.Bot is { } bot
        && StrategyCatalog.Find(bot) is { Hourly: true };
}

/// <summary>Polls stock quotes.</summary>
public sealed class YahooFeed(YahooClient yahoo, TradingEngine engine, ILogger<YahooFeed> log)
    : PollingFeed("quote", TimeSpan.FromSeconds(60), Instrument.All.Where(i => !i.IsCrypto), log)
{
    protected override async Task FetchAsync(string symbol, CancellationToken ct) =>
        engine.OnPrice(await yahoo.GetQuoteAsync(symbol, ct));
}

/// <summary>Streams crypto prices over one long-lived WebSocket and reconnects when it drops.</summary>
public sealed class CoinbaseFeed(TradingEngine engine, TimeProvider clock, ILogger<CoinbaseFeed> log) : BackgroundService
{
    // The heartbeat channel sends every second, so silence means a dead connection.
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            var started = clock.GetUtcNow();
            try
            {
                await StreamAsync(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Coinbase connection lost: {Message}", e.Message);
            }

            if (clock.GetUtcNow() - started > TimeSpan.FromMinutes(1)) delay = TimeSpan.FromSeconds(1);
            await Task.Delay(delay, ct);
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60));
        }
    }

    private async Task StreamAsync(CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Silence);
        await socket.ConnectAsync(new Uri("wss://ws-feed.exchange.coinbase.com"), timeout.Token);

        var ids = Instrument.All.Where(i => i.IsCrypto).Select(i => i.CoinbaseId!).ToArray();
        await socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(new { type = "subscribe", product_ids = ids, channels = new[] { "ticker", "heartbeat" } }),
            WebSocketMessageType.Text, true, timeout.Token);

        var lastSent = new Dictionary<string, long>();
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            timeout.CancelAfter(Silence);
            var part = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
            if (part.MessageType == WebSocketMessageType.Close) return;
            message.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;

            var update = Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
            message.SetLength(0);
            if (update is null) continue;

            // At most one price per second per coin; busy markets send far more.
            var symbol = update.Quote.Symbol;
            if (lastSent.TryGetValue(symbol, out var last) && clock.GetElapsedTime(last) < TimeSpan.FromSeconds(1)) continue;
            lastSent[symbol] = clock.GetTimestamp();
            engine.OnPrice(update);
        }
    }

    public static PriceUpdate? Parse(ReadOnlyMemory<byte> message)
    {
        using var json = JsonDocument.Parse(message);
        var root = json.RootElement;
        var type = root.GetProperty("type").GetString();
        if (type == "error") throw new InvalidOperationException(root.GetProperty("message").GetString());
        if (type != "ticker") return null;

        var id = root.GetProperty("product_id").GetString();
        if (Instrument.All.FirstOrDefault(i => i.CoinbaseId == id) is not { } instrument) return null;
        return new PriceUpdate(
            new Quote(instrument.Symbol, Decimal(root, "price"), root.GetProperty("time").GetDateTimeOffset()),
            Decimal(root, "open_24h"));
    }

    private static decimal Decimal(JsonElement e, string name) =>
        decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
}
