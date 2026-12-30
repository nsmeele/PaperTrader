using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web;

/// <summary>Everything the feeds and the engine write to the log.</summary>
internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No {What} for {Symbol}: {Message}")]
    public static partial void FetchFailed(this ILogger log, string what, string symbol, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Source} connection lost: {Message}")]
    public static partial void ConnectionLost(this ILogger log, PriceSource source, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing history for {Symbol} failed; using the older copy")]
    public static partial void UsingOlderHistory(this ILogger log, Exception e, string symbol);

    [LoggerMessage(Level = LogLevel.Error, Message = "Engine action failed; restoring the last saved state")]
    public static partial void ActionFailed(this ILogger log, Exception e);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The saved state could not be read")]
    public static partial void StateUnreadable(this ILogger log, Exception e);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A snapshot listener failed")]
    public static partial void ListenerFailed(this ILogger log, Exception e);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Side} {Quantity} {Symbol} at {Price} ({Reason})")]
    public static partial void OrderFilled(this ILogger log, Side side, decimal quantity, string symbol, decimal price, string reason);
}
