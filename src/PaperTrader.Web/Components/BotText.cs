using Microsoft.Extensions.Localization;
using PaperTrader.Core;
using PaperTrader.Web.Trading;

namespace PaperTrader.Web.Components;

/// <summary>Puts what a bot sees and does into plain words.</summary>
public static class BotText
{
    private static readonly string StayOut = new StayOut().Name;

    /// <summary>The rule a bot that picks one each day follows now; empty for other bots.</summary>
    public static string Choice(IStringLocalizer L, string bot, string chosen) =>
        chosen == bot ? ""
        : chosen == StayOut ? L["Today's rule: none. No rule made a profit lately, so it stays out."]
        : L["Today's rule: {0}", Label(L, chosen)];

    /// <summary>The plain family name; a variant picked by a backtest keeps its settings, to tell it apart.</summary>
    public static string Label(IStringLocalizer L, string strategy) => StrategyCatalog.FamilyOf(strategy) switch
    {
        null => strategy,
        var f when f.Default.Name == strategy => L[f.Name],
        var f => $"{L[f.Name]} ({strategy})",
    };

    public static string Status(IStringLocalizer L, BotStatus? status) => status switch
    {
        BotStatus.NoHistory => L["It's waiting for enough price history."],
        BotStatus.Invested => L["It has bought and is holding on for now."],
        BotStatus.Blocked => L["It's waiting for a new moment to buy."],
        BotStatus.WantsToBuy => L["It wants to buy as soon as it can."],
        BotStatus.WantsToSell => L["It wants to sell as soon as it can."],
        BotStatus.Waiting => L["It's waiting for a good moment to buy."],
        _ => "",
    };

    /// <summary>Why a bot that wants to trade hasn't done so yet; empty when nothing is in the way.</summary>
    public static string Obstacle(IStringLocalizer L, InstrumentView i, bool buyingPaused) => i.BotStatus switch
    {
        BotStatus.WantsToBuy or BotStatus.WantsToSell when !i.CanTrade => L["There is no fresh price now, probably because the exchange is closed."],
        BotStatus.WantsToBuy when buyingPaused => L["Buying is paused until tomorrow, because the account is down 5% or more today."],
        BotStatus.WantsToBuy when i.MaxBuy < TradingEngine.SmallestBotOrder => L["There is too little cash for an order."],
        BotStatus.Blocked => L["The position was sold early. The bot only buys again after its rule has first advised against buying."],
        _ => "",
    };

    /// <summary>The numbers the bot looked at.</summary>
    public static string Facts(IStringLocalizer L, string strategy, Reading r, bool held) => StrategyCatalog.Find(strategy) switch
    {
        MovingAverageCross m => L["Average price over {0} days: {1}. Over {2} days: {3}.", m.Fast, Price(r.Now), m.Slow, Price(r.Limit)],
        RsiReversion => L["Score from 0 (fell a lot) to 100 (rose a lot): {0}.", Format.Score(r.Now)],
        Breakout b when held => L["Last closing price: {0}. Lowest of the {1} days before: {2}.", Price(r.Now), b.Exit, Price(r.Limit)],
        Breakout b => L["Last closing price: {0}. Highest of the {1} days before: {2}.", Price(r.Now), b.Entry, Price(r.Limit)],
        Momentum m => L["Last closing price: {0}. The price {1} days earlier: {2}.", Price(r.Now), m.Days, Price(r.Limit)],
        BelowAverage b when held => L["Last closing price: {0}. Average over {1} days: {2}.", Price(r.Now), b.Days, Price(r.Limit)],
        BelowAverage b => L["Last closing price: {0}. {1}% below the average over {2} days: {3}.", Price(r.Now), b.Percent, b.Days, Price(r.Limit)],
        HourlyDip h when held => L["Price at the end of the last hour: {0}. Average over {1} hours: {2}.", Price(r.Now), h.Hours, Price(r.Limit)],
        HourlyDip h => L["Price at the end of the last hour: {0}. {1}% below the average over {2} hours: {3}.", Price(r.Now), h.Percent, h.Hours, Price(r.Limit)],
        Streak when held => L["Rising days in a row: {0}.", (int)r.Now],
        Streak => L["Falling days in a row: {0}.", (int)r.Now],
        _ => "",
    };

    /// <summary>What has to happen before the bot trades.</summary>
    public static string Rule(IStringLocalizer L, string strategy, Reading r, bool held) => StrategyCatalog.Find(strategy) switch
    {
        MovingAverageCross m when held => L["It sells once the {0}-day average is no longer above the {1}-day average.", m.Fast, m.Slow],
        MovingAverageCross m => L["It buys when the {0}-day average is above the {1}-day average.", m.Fast, m.Slow],
        RsiReversion when held => L["It sells when the score is {0} or higher.", Format.Score(r.Limit)],
        RsiReversion => L["It buys when the score is below {0}.", Format.Score(r.Limit)],
        Breakout when held => L["It sells when a day closes below the lowest price."],
        Breakout => L["It buys when a day closes above the highest price."],
        Momentum m when held => L["It sells when the price is no longer higher than {0} days earlier.", m.Days],
        Momentum m => L["It buys when the price is higher than {0} days earlier.", m.Days],
        BelowAverage b when held => L["It sells when the price is back at its average over {0} days.", b.Days],
        BelowAverage b => L["It buys when the price is more than {0}% below its average over {1} days.", b.Percent, b.Days],
        HourlyDip h when held => L["It sells when the price is back at its average over {0} hours.", h.Hours],
        HourlyDip h => L["It buys when the price is more than {0}% below its average over {1} hours.", h.Percent, h.Hours],
        Streak s when held => L["It sells when the number of rising days in a row reaches {0}.", s.Rises],
        Streak s => L["It buys when the number of falling days in a row reaches {0}.", s.Falls],
        BestRule b => L["Every day it follows the rule that would have earned most over the last {0} days.", b.Days],
        _ => "",
    };

    /// <summary>The price at which the bot trades.</summary>
    public static string TriggerPrice(IStringLocalizer L, Trigger t, bool held, bool hourly = false) => (held, t.Days > 1, t.Above) switch
    {
        (false, _, _) when hourly => L["Buys if an hour ends at about {0} or lower.", Format.PriceRough((decimal)t.Price)],
        (true, _, _) when hourly => L["Sells if an hour ends at about {0} or higher.", Format.PriceRough((decimal)t.Price)],
        (false, false, true) => L["Buys if a day closes at about {0} or higher.", Format.PriceRough((decimal)t.Price)],
        (false, false, false) => L["Buys if a day closes at about {0} or lower.", Format.PriceRough((decimal)t.Price)],
        (false, true, _) => L["Buys if the price stays at about {0} or higher for {1} days.", Format.PriceRough((decimal)t.Price), t.Days],
        (true, false, true) => L["Sells if a day closes at about {0} or higher.", Format.PriceRough((decimal)t.Price)],
        (true, false, false) => L["Sells if a day closes at about {0} or lower.", Format.PriceRough((decimal)t.Price)],
        (true, true, _) => L["Sells if the price stays at about {0} or lower for {1} days.", Format.PriceRough((decimal)t.Price), t.Days],
    };

    /// <summary>How far the price still has to move; empty when it is already there.</summary>
    public static string ToGo(IStringLocalizer L, Trigger t, decimal price)
    {
        var change = t.Price / (double)price - 1;
        if (t.Above ? change <= 0 : change >= 0) return "";
        return t.Above ? L["{0} up", Format.Percent(change)] : L["{0} down", Format.Percent(-change)];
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
        BotEventKind.Bought => L["Bought for {0}.", Format.Euro(e.Amount)],
        BotEventKind.Sold => L["Sold for {0}, because its rule said so.", Format.Euro(e.Amount)],
        BotEventKind.StopLoss => L["Sold for {0} to limit losses: the price was down 10% or more.", Format.Euro(e.Amount)],
        BotEventKind.TakeProfit => L["Sold for {0} to lock in profit: the price was up 8% or more.", Format.Euro(e.Amount)],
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
        BotEventKind.Holding or BotEventKind.Sold => Facts(L, e.Strategy, e.Reading, held: true),
        BotEventKind.Waiting or BotEventKind.Blocked or BotEventKind.Paused or BotEventKind.NoCash or BotEventKind.Bought
            => Facts(L, e.Strategy, e.Reading, held: false),
        _ => "",
    };

    private static string Price(double value) => Format.Price((decimal)value);
}
