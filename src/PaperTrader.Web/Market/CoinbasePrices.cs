using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PaperTrader.Core;

namespace PaperTrader.Web.Market;

/// <summary>Streams crypto prices over one long-lived WebSocket.</summary>
public sealed class CoinbasePrices(TimeProvider clock) : IPriceProvider
{
    // The heartbeat channel sends every second, so silence means a dead connection.
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(30);

    private static readonly string[] Channels = ["ticker", "heartbeat"];

    public PriceSource Source => PriceSource.Coinbase;

    public async IAsyncEnumerable<PriceUpdate> StreamAsync(IReadOnlyList<Instrument> instruments, [EnumeratorCancellation] CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Silence);
        await socket.ConnectAsync(new Uri("wss://ws-feed.exchange.coinbase.com"), timeout.Token);

        // Coinbase uses the same symbols as this app.
        var ids = instruments.Select(i => i.Symbol).ToArray();
        await socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(new { type = "subscribe", product_ids = ids, channels = Channels }),
            WebSocketMessageType.Text, true, timeout.Token);

        var lastSent = new Dictionary<string, long>();
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        while (true)
        {
            timeout.CancelAfter(Silence);
            var part = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
            if (part.MessageType == WebSocketMessageType.Close) yield break;
            message.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;

            var update = Parse(message.GetBuffer().AsMemory(0, (int)message.Length));
            message.SetLength(0);
            if (update is null) continue;

            // At most one price per second per coin; busy markets send far more.
            var symbol = update.Quote.Symbol;
            if (lastSent.TryGetValue(symbol, out var last) && clock.GetElapsedTime(last) < TimeSpan.FromSeconds(1)) continue;
            lastSent[symbol] = clock.GetTimestamp();
            yield return update;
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
        if (id is null || !Instrument.All.Any(i => i.Source == PriceSource.Coinbase && i.Symbol == id)) return null;
        return new PriceUpdate(
            new Quote(id, Decimal(root, "price"), root.GetProperty("time").GetDateTimeOffset()),
            Decimal(root, "open_24h"));
    }

    private static decimal Decimal(JsonElement e, string name) =>
        decimal.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
}
