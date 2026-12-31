using Microsoft.Extensions.Localization;
using PaperTrader.Core;
using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Components;

/// <summary>Puts what a bot sees and does into plain words.</summary>
public static class BotText
{
    private static readonly string StayOut = new StayOut().Name;

    /// <summary>The rule that a bot which keeps picking one follows now; empty for other bots.</summary>
    public static string Choice(IStringLocalizer L, string bot, string chosen) =>
        chosen == bot ? ""
        : chosen == StayOut ? L["Rule it follows now: none. No rule made a profit lately, so it stays out."]
        : L["Rule it follows now: {0}", Label(L, chosen)];

    /// <summary>The plain family name; a variant picked by a backtest keeps its settings, to tell it apart.</summary>
    public static string Label(IStringLocalizer L, string stored)
    {
        var strategy = StrategyCatalog.CurrentName(stored);
        return StrategyCatalog.FamilyOf(strategy) switch
        {
            null => strategy,
            var f when f.Default.Name == strategy || StrategyCatalog.IsOnHours(strategy) => L[f.Name],
            var f => $"{L[f.Name]} ({strategy})",
        };
    }

    public static string Status(IStringLocalizer L, BotStatus? status) => status switch
    {
        BotStatus.NoHistory => L["It's waiting for enough price history."],
        BotStatus.Invested => L["It has bought and waits for its profit or its loss."],
        BotStatus.Blocked => L["It's waiting for a new moment to buy."],
        BotStatus.WantsToBuy => L["It wants to buy as soon as it can."],
        BotStatus.WantsToSell => L["It wants to sell as soon as it can."],
        BotStatus.Waiting => L["It's waiting for a good moment to buy."],
        _ => "",
    };

    /// <summary>Why a bot that wants to trade hasn't done so yet; empty when nothing is in the way.</summary>
    public static string Obstacle(IStringLocalizer L, InstrumentView i, bool buyingPaused) => i.Bot?.Status switch
    {
        BotStatus.WantsToBuy or BotStatus.WantsToSell when !i.CanTrade => L["There is no fresh price now, probably because the exchange is closed."],
        BotStatus.WantsToBuy when buyingPaused => L["Buying is paused until tomorrow, because the account is down {0} or more today.", Format.PercentShort(TradingEngine.Limits.MaxDailyLoss)],
        BotStatus.WantsToBuy when i.Bot.Budget < TradingEngine.SmallestBotOrder => L["There is too little cash for an order."],
        BotStatus.Blocked => L["The position was sold. The bot only buys again after its rule has first advised against buying."],
        _ => "",
    };

    /// <summary>The rule behind a strategy, and whether its days are really hours.</summary>
    private static (IStrategy? Rule, bool Hourly) Unwrap(string strategy) => StrategyCatalog.Find(strategy) switch
    {
        OnHours h => (h.Rule, true),
        HourlyDip h => (new BelowAverage(h.Hours, h.Percent), true),
        var s => (s, s is { Hourly: true }),
    };

    private static string Span(IStringLocalizer L, int count, bool hourly) => hourly ? L["{0} hours", count] : L["{0} days", count];

    /// <summary>The numbers the bot looked at to decide whether to buy.</summary>
    public static string Facts(IStringLocalizer L, string strategy, Reading r)
    {
        var (rule, hourly) = Unwrap(strategy);
        string Over(int count) => Span(L, count, hourly);
        return rule switch
        {
            MovingAverageCross m => L["Average price over {0}: {1}. Over {2}: {3}.", Over(m.Fast), Price(r.Now), Over(m.Slow), Price(r.Limit)],
            RsiReversion => L["Score from 0 (fell a lot) to 100 (rose a lot): {0}.", Format.Score(r.Now)],
            Breakout b => L["Last closing price: {0}. Highest of the {1} before: {2}.", Price(r.Now), Over(b.Days), Price(r.Limit)],
            Momentum m => L["Last closing price: {0}. The price {1} earlier: {2}.", Price(r.Now), Over(m.Days), Price(r.Limit)],
            BelowAverage b => L["Last closing price: {0}. {1}% below the average over {2}: {3}.", Price(r.Now), b.Percent, Over(b.Days), Price(r.Limit)],
            Streak => L["Falls in a row: {0}.", (int)r.Now],
            _ => "",
        };
    }

    /// <summary>What has to happen before the bot buys.</summary>
    public static string Rule(IStringLocalizer L, string strategy, Reading r)
    {
        var (rule, hourly) = Unwrap(strategy);
        string Over(int count) => Span(L, count, hourly);
        return rule switch
        {
            MovingAverageCross m => L["It buys when the average over {0} is above the average over {1}.", Over(m.Fast), Over(m.Slow)],
            RsiReversion => L["It buys when the score is below {0}.", Format.Score(r.Limit)],
            Breakout => L["It buys when the closing price is above that highest price."],
            Momentum m => L["It buys when the price is higher than {0} earlier.", Over(m.Days)],
            BelowAverage b => L["It buys when the price is more than {0}% below its average over {1}.", b.Percent, Over(b.Days)],
            Streak s => L["It buys when the number of falls in a row reaches {0}.", s.Falls],
            BestRule b => L["It keeps switching to the rule that would have earned most over the last {0}.", Over(b.Period)],
            _ => "",
        };
    }

    /// <summary>At which price the bot buys or sells; its status when there is no such price.</summary>
    public static string Plan(IStringLocalizer L, InstrumentView i) => i.Bot switch
    {
        { Sale: var (low, high, loss, profit) } =>
            L["Sells at about {0} profit (price {1}), or at about {2} loss (price {3}).",
                Format.EuroShort((double)profit), Format.PriceRough(high), Format.EuroShort((double)-loss), Format.PriceRough(low)],
        { Trigger: { } trigger, Hourly: var hourly } => BuyPrice(L, trigger, hourly),
        _ => Status(L, i.Bot?.Status),
    };

    /// <summary>When the bot last looked at the price, or why it isn't looking now.</summary>
    public static string LastCheck(IStringLocalizer L, InstrumentView i) => (i.CanTrade, i.Bot?.Checked) switch
    {
        (true, { } time) => L["Price checked at {0}", Format.Clock(time)],
        (true, null) => "",
        (false, _) when i.Instrument.IsCrypto => L["Waiting for a new price to check"],
        (false, { } time) => L["Not checking now, no new prices. Last time: {0}", Format.Moment(time)],
        (false, null) => L["Not checking now, no new prices"],
    };

    /// <summary>How often the bot looks at the price. Follows the feeds.</summary>
    public static string CheckRhythm(IStringLocalizer L, bool crypto) => crypto
        ? L["Crypto: day and night, at every new price. That is at most once a second."]
        : L["Shares and funds: every 5 seconds while the exchange is open, on weekdays from 9:00 to 17:30. These prices can be 15 minutes behind."];

    /// <summary>The price at which the bot buys.</summary>
    public static string BuyPrice(IStringLocalizer L, Trigger t, bool hourly = false)
    {
        var price = Format.PriceRough((decimal)t.Price);
        return (t.Days > 1, hourly, t.Above) switch
        {
            (true, _, true) => L["Buys if the price stays at about {0} or higher for {1}.", price, Span(L, t.Days, hourly)],
            (true, _, false) => L["Buys if the price stays at about {0} or lower for {1}.", price, Span(L, t.Days, hourly)],
            (_, false, true) => L["Buys if a day closes at about {0} or higher.", price],
            (_, false, false) => L["Buys if a day closes at about {0} or lower.", price],
            (_, true, true) => L["Buys if an hour ends at about {0} or higher.", price],
            (_, true, false) => L["Buys if an hour ends at about {0} or lower.", price],
        };
    }

    /// <summary>How far the price still has to move to the goal; empty without one, or when it is already there.</summary>
    public static string ToGo(IStringLocalizer L, InstrumentView i)
    {
        if (i is not { Bot: { Goal: { } goal } bot, Quote: { } quote }) return "";
        var above = bot.Sale is not null || bot.Trigger!.Above;
        var change = (double)(goal / quote.Price - 1);
        if (above ? change <= 0 : change >= 0) return "";
        return above ? L["{0} up", Format.Percent(change)] : L["{0} down", Format.Percent(-change)];
    }

    public static string Event(IStringLocalizer L, BotEvent e) => e.Kind switch
    {
        BotEventKind.Started => L["Started with the rule: {0}.", Label(L, e.Strategy)],
        BotEventKind.Stopped => L["Stopped by you."],
        BotEventKind.Waiting => L["Checked the prices: no reason to buy yet."],
        BotEventKind.Holding => L["Checked the prices: no reason to sell yet."],
        BotEventKind.Blocked => L["Checked the prices: still waiting for a new moment to buy."],
        BotEventKind.Paused => L["Wanted to buy, but buying was paused for the day."],
        BotEventKind.NoCash => L["Wanted to buy, but there was too little cash."],
        BotEventKind.Bought => L["Bought for {0} by the rule: {1}.", Format.Euro(e.Amount), Label(L, e.Strategy)],
        BotEventKind.Sold => L["Sold for {0}, because its rule said so.", Format.Euro(e.Amount)],
        BotEventKind.StopLoss => L["Sold for {0} to limit losses.", Format.Euro(e.Amount)],
        BotEventKind.TakeProfit => L["Sold for {0} to lock in profit.", Format.Euro(e.Amount)],
        BotEventKind.TrailingStop => L["Sold for {0}: the price had fallen 5% or more from its highest point.", Format.Euro(e.Amount)],
        BotEventKind.Changed => L["You changed the settings."],
        BotEventKind.Chose when e.Strategy == StayOut => L["None of the rules made a profit lately, so it stays out for now."],
        BotEventKind.Chose => L["Now follows the rule that did best lately: {0}.", Label(L, e.Strategy)],
        BotEventKind.SoldByUser => L["You sold the position yourself. The bot now waits for a new moment to buy."],
        _ => "",
    };

    /// <summary>The numbers behind an event; empty when the rule played no part in it.</summary>
    public static string EventFacts(IStringLocalizer L, BotEvent e) => e.Kind switch
    {
        BotEventKind.Waiting or BotEventKind.Blocked or BotEventKind.Paused or BotEventKind.NoCash or BotEventKind.Bought
            => Facts(L, e.Strategy, e.Reading),
        _ => "",
    };

    private static string Price(double value) => Format.Price((decimal)value);
}
