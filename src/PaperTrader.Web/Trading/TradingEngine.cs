using System.Threading.Channels;
using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Trading;

/// <summary>What a bot sees: the numbers behind its signal and the last completed day they cover.</summary>
/// <param name="Strategy">The strategy that decides now. Differs from the bot's own when that picks another one each day.</param>
public sealed record BotView(IStrategy Strategy, Reading Reading, DateOnly Day);

public enum BotStatus { NoHistory, Invested, Blocked, WantsToBuy, WantsToSell, Waiting }

/// <summary>Who placed an order. These texts are stored with every order, so changing them breaks existing accounts.</summary>
public static class OrderReason
{
    private const string Bot = "Bot: ";
    public const string Manual = "Manual";
    public const string StopLoss = Bot + "stop-loss";
    public const string TakeProfit = Bot + "take profit";
    public const string TrailingStop = Bot + "trailing stop";

    public static string Rule(string strategy) => Bot + strategy;

    /// <summary>The strategy that placed the order; null when it was something else.</summary>
    public static string? StrategyOf(string reason) =>
        reason is not (StopLoss or TakeProfit or TrailingStop) && reason.StartsWith(Bot, StringComparison.Ordinal) ? reason[Bot.Length..] : null;
}

public sealed record InstrumentView(
    Instrument Instrument, Quote? Quote, decimal? DayChange, bool CanTrade,
    Position? Position, decimal Value, decimal Profit, decimal MaxBuy, string? Bot, BotStatus? BotStatus,
    BotView? BotView, decimal? StopLossPrice, Trigger? Trigger)
{
    /// <summary>What the position cost, buying fee included.</summary>
    public decimal Paid => Value - Profit;
    public BotExits Exits { get; init; }
    public decimal? TrailingStopPrice { get; init; }
    public decimal? TakeProfitPrice { get; init; }

    /// <summary>When the bot last looked at a fresh price; null if it hasn't since the app started.</summary>
    public DateTimeOffset? Checked { get; init; }

    /// <summary>The price at which the bot sells to protect the money, whichever limit comes first.</summary>
    public decimal? FloorPrice => TrailingStopPrice is { } t && !(StopLossPrice > t) ? t : StopLossPrice;
    public double ProfitShare => Paid > 0 ? (double)(Profit / Paid) : 0;
}

/// <summary>Immutable picture of the account; safe to read from any thread.</summary>
public sealed record EngineSnapshot(
    decimal Cash, decimal Value, decimal DayProfit, bool BuyingPaused,
    IReadOnlyList<InstrumentView> Instruments, IReadOnlyList<Fill> Fills, IReadOnlyList<ValuePoint> Values,
    IReadOnlyList<BotEvent> BotEvents);

/// <summary>
/// Sole owner of the portfolio. Prices, candles and user commands all arrive through one channel and are handled
/// one by one, so the state needs no locks.
/// </summary>
public sealed class TradingEngine(AccountStore store, TimeProvider clock, ILogger<TradingEngine> log) : BackgroundService
{
    public const decimal StartCapital = 10_000;
    public const decimal SmallestBotOrder = 50;
    private static readonly TimeSpan ValueInterval = TimeSpan.FromMinutes(5);
    private static readonly RiskLimits Limits = new();
    public static readonly TimeZoneInfo TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");

    private readonly Channel<(Action Action, TaskCompletionSource? Done)> _channel =
        Channel.CreateUnbounded<(Action, TaskCompletionSource?)>(new() { SingleReader = true });

    private readonly Dictionary<string, PriceUpdate> _updates = [];
    private readonly Dictionary<string, decimal> _prices = [];
    private readonly Dictionary<string, (double[] Closes, DateOnly Last)> _history = [];
    private readonly Dictionary<string, (double[] Closes, DateOnly Last, DateTimeOffset Hour)> _hours = [];
    private readonly Dictionary<string, DateTimeOffset> _checked = [];
    private readonly Dictionary<string, (string Strategy, double[] Closes, IStrategy Choice)> _choices = [];

    /// <summary>Crypto never closes, so a longer gap means the hourly prices no longer arrive.</summary>
    private static readonly TimeSpan MaxCryptoHourAge = TimeSpan.FromHours(4);

    private Portfolio _portfolio = NewPortfolio(StartCapital, []);
    private Dictionary<string, BotState> _bots = [];
    private TradingDay? _day;
    private List<Fill> _fills = [];
    private List<ValuePoint> _values = [];
    private List<BotEvent> _botEvents = [];

    /// <summary>Null until the saved state has been loaded.</summary>
    public EngineSnapshot? Snapshot { get; private set; }

    /// <summary>Raised on the engine's own thread; handlers must return quickly.</summary>
    public event Action? Changed;

    // Input. These methods only queue work and may be called from any thread.

    public void OnPrice(PriceUpdate update) => _channel.Writer.TryWrite((() => ApplyPrice(update), null));

    public void OnHistory(string symbol, IReadOnlyList<Candle> candles) => _channel.Writer.TryWrite((() =>
    {
        if (candles.Count == 0) return;
        _history[symbol] = ([.. candles.Select(c => c.Close)], candles[^1].Date);
        RunBot(symbol);
    }, null));

    public void OnHours(string symbol, IReadOnlyList<Candle> candles) => _channel.Writer.TryWrite((() =>
    {
        if (candles.Count == 0 || candles[^1].Hour is not { } hour) return;
        _hours[symbol] = ([.. candles.Select(c => c.Close)], candles[^1].Date, hour);
        RunBot(symbol);
    }, null));

    public Task BuyAsync(string symbol, decimal amount) => Execute(() => Buy(symbol, amount));
    public Task SellAsync(string symbol) => Execute(() => Sell(symbol));
    public Task SetBotAsync(string symbol, string? strategy, BotExits exits = default) => Execute(() => SetBot(symbol, strategy, exits));
    public Task ResetAsync() => Execute(Reset);

    private Task Execute(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite((action, done)))
            done.SetException(new OrderRejectedException("The app is shutting down."));
        return done.Task;
    }

    // Loop.

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        store.Initialise();
        LoadState();
        Publish();
        using var timer = clock.CreateTimer(_ => _channel.Writer.TryWrite((() => { }, null)), null,
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        try
        {
            await foreach (var (action, done) in _channel.Reader.ReadAllAsync(ct)) Handle(action, done);
        }
        finally
        {
            _channel.Writer.TryComplete();
            while (_channel.Reader.TryRead(out var left))
                left.Done?.TrySetException(new OrderRejectedException("The app is shutting down."));
        }
    }

    private void Handle(Action action, TaskCompletionSource? done)
    {
        Exception? error = null;
        try
        {
            StartDayIfNeeded();
            action();
            RecordValueIfDue();
        }
        catch (OrderRejectedException e)
        {
            error = e;
        }
        catch (Exception e)
        {
            log.LogError(e, "Engine action failed; restoring the last saved state");
            error = new OrderRejectedException("Saving failed. Your account is back to its last saved state.");
            try { LoadState(); }
            catch (Exception inner) { log.LogCritical(inner, "The saved state could not be read"); }
        }

        Publish();
        if (error is null) done?.TrySetResult();
        else done?.TrySetException(error);
    }

    // State changes. Only called from the loop.

    private void ApplyPrice(PriceUpdate update)
    {
        var symbol = update.Quote.Symbol;
        if (update.Quote.Price <= 0) return;
        if (_updates.TryGetValue(symbol, out var known) && known.Quote.Time > update.Quote.Time) return;
        _updates[symbol] = update;
        _prices[symbol] = update.Quote.Price;
        RunBot(symbol);
    }

    private void Buy(string symbol, decimal amount)
    {
        var quote = TradableQuote(symbol);
        if (_bots.ContainsKey(symbol)) throw new OrderRejectedException("A bot is running this one. Switch it off first.");
        if (!DayStarted) throw new OrderRejectedException("Some prices are still on their way. Try again in a moment.");
        if (DailyLossReached) throw new OrderRejectedException("The account is down {0:P0} or more today. You can buy again tomorrow.", Limits.MaxDailyLoss);
        Commit(_portfolio.Buy(quote, amount, _prices, OrderReason.Manual));
    }

    private void Sell(string symbol)
    {
        var fill = _portfolio.Sell(TradableQuote(symbol), OrderReason.Manual);
        // Without this the bot would buy the position straight back.
        if (_bots.TryGetValue(symbol, out var bot))
        {
            _bots[symbol] = bot with { Blocked = true, Peak = null };
            Commit(fill, Event(symbol, bot, BotEventKind.SoldByUser, held: true, fill));
        }
        else Commit(fill);
    }

    private void SetBot(string symbol, string? strategy, BotExits exits)
    {
        Instrument.Get(symbol);
        BotEvent? change = null;
        if (strategy is null)
        {
            if (_bots.Remove(symbol, out var old)) change = NewEvent(symbol, old.Strategy, BotEventKind.Stopped);
        }
        else if (StrategyCatalog.Find(strategy) is null) throw new OrderRejectedException("That strategy does not exist.");
        else
        {
            var current = _bots.GetValueOrDefault(symbol);
            var sameRule = current?.Strategy == strategy;
            // A trailing stop that is switched on starts from the price now, not from a peak long gone.
            var peak = exits.TrailingStop && current is { Exits.TrailingStop: false } ? null : current?.Peak;
            _bots[symbol] = new BotState(strategy, sameRule && current!.Blocked, exits, peak);
            change = NewEvent(symbol, strategy, sameRule ? BotEventKind.Changed : BotEventKind.Started);
        }
        store.Save(State(), botEvent: change);
        Remember(change);
        RunBot(symbol);
    }

    private void Reset()
    {
        _portfolio = NewPortfolio(StartCapital, []);
        _bots = [];
        _day = new TradingDay(Today, StartCapital);
        store.Reset(State());
        _fills = [];
        _values = [];
        _botEvents = [];
    }

    /// <summary>
    /// Same rules as the backtest: the signal uses completed days only and is executed at the first fresh price after that.
    /// </summary>
    private void RunBot(string symbol)
    {
        if (!_bots.TryGetValue(symbol, out var bot) || !_updates.TryGetValue(symbol, out var update) || !IsFresh(update.Quote)) return;
        var quote = update.Quote;
        _checked[symbol] = clock.GetUtcNow();

        var held = _portfolio.Find(symbol) is not null;
        decimal? peak = held ? Math.Max(bot.Peak ?? 0, quote.Price) : null;
        // Saved together with the next change, or at the latest with the next point of the chart.
        if (peak != bot.Peak) _bots[symbol] = bot = bot with { Peak = peak };

        if (EarlyExit(bot, quote) is var (kind, reason))
        {
            var fill = _portfolio.Sell(quote, reason);
            _bots[symbol] = bot with { Blocked = true, Peak = null };
            Commit(fill, Event(symbol, bot, kind, held: true, fill));
            return;
        }

        if (Look(symbol, bot, held) is not { } look) return;
        LogChoice(symbol, bot, look.View.Strategy);

        if (!look.WantsLong)
        {
            if (held)
            {
                var sold = _portfolio.Sell(quote, OrderReason.Rule(bot.Strategy));
                _bots[symbol] = bot with { Peak = null };
                Commit(sold, Event(symbol, bot, BotEventKind.Sold, held, sold));
                return;
            }
            if (bot.Blocked)
            {
                _bots[symbol] = bot with { Blocked = false };
                store.Save(State());
            }
            LogCheck(symbol, bot, BotEventKind.Waiting, held);
            return;
        }

        if (held)
        {
            LogCheck(symbol, bot, BotEventKind.Holding, held);
            return;
        }
        if (bot.Blocked)
        {
            LogCheck(symbol, bot, BotEventKind.Blocked, held);
            return;
        }
        if (!DayStarted) return;
        if (DailyLossReached)
        {
            LogCheck(symbol, bot, BotEventKind.Paused, held);
            return;
        }
        var amount = _portfolio.MaxBuyAmount(symbol, _prices);
        if (amount < SmallestBotOrder)
        {
            LogCheck(symbol, bot, BotEventKind.NoCash, held);
            return;
        }
        var bought = _portfolio.Buy(quote, amount, _prices, OrderReason.Rule(bot.Strategy));
        _bots[symbol] = bot with { Peak = quote.Price };
        Commit(bought, Event(symbol, bot, BotEventKind.Bought, held, bought));
    }

    /// <summary>A reason to sell that doesn't wait for the rule; null when there is none, or no position.</summary>
    private (BotEventKind Kind, string Reason)? EarlyExit(BotState bot, Quote quote)
    {
        if (_portfolio.HitsStopLoss(quote)) return (BotEventKind.StopLoss, OrderReason.StopLoss);
        if (bot is { Exits.TrailingStop: true, Peak: { } peak } && quote.Price <= _portfolio.TrailingStopPrice(peak))
            return (BotEventKind.TrailingStop, OrderReason.TrailingStop);
        if (bot.Exits.TakeProfit && quote.Price >= _portfolio.TakeProfitPrice(quote.Symbol))
            return (BotEventKind.TakeProfit, OrderReason.TakeProfit);
        return null;
    }

    /// <summary>
    /// Logs a check that led to no order, once per completed day: prices arrive every second, but the signal only
    /// changes when a day is added.
    /// </summary>
    private void LogCheck(string symbol, BotState bot, BotEventKind kind, bool held)
    {
        var check = Event(symbol, bot, kind, held);
        if (_botEvents.Find(e => e.Symbol == symbol)?.Day == check.Day) return;
        store.Save(State(), botEvent: check);
        Remember(check);
    }

    /// <summary>Logs which rule a bot that picks one each day follows, whenever that changes.</summary>
    private void LogChoice(string symbol, BotState bot, IStrategy choice)
    {
        if (choice.Name == bot.Strategy) return;
        var last = _botEvents.Find(e => e.Symbol == symbol && e.Kind is BotEventKind.Chose or BotEventKind.Started);
        if (last is { Kind: BotEventKind.Chose } && last.Strategy == choice.Name) return;
        var chose = NewEvent(symbol, choice.Name, BotEventKind.Chose);
        store.Save(State(), botEvent: chose);
        Remember(chose);
    }

    private BotEvent NewEvent(string symbol, string strategy, BotEventKind kind) =>
        new(clock.GetUtcNow(), symbol, strategy, kind, null, default, 0);

    /// <param name="held">Whether there was a position when the bot decided, so before any order.</param>
    private BotEvent Event(string symbol, BotState bot, BotEventKind kind, bool held, Fill? fill = null)
    {
        var view = Look(symbol, bot, held)?.View;
        return NewEvent(symbol, view?.Strategy.Name ?? bot.Strategy, kind) with
        {
            Day = view?.Day, Reading = view?.Reading ?? default, Amount = fill?.Amount ?? 0,
        };
    }

    private void Remember(BotEvent? botEvent)
    {
        if (botEvent is not null) AddFirst(_botEvents, botEvent, AccountStore.BotEventsKept);
    }

    private static void AddFirst<T>(List<T> list, T item, int kept)
    {
        list.Insert(0, item);
        if (list.Count > kept) list.RemoveAt(list.Count - 1);
    }

    /// <summary>Null when there is no reliable signal: too little history, or history that is out of date.</summary>
    private (bool WantsLong, BotView View)? Look(string symbol, BotState bot, bool held)
    {
        if (StrategyCatalog.Find(bot.Strategy) is not { } strategy || HistoryFor(symbol, strategy) is not { } history) return null;
        if (history.Closes.Length < Math.Max(strategy.Warmup, 1)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today.DayNumber - history.Last.DayNumber > Instrument.Get(symbol).MaxHistoryAgeDays) return null;
        var choice = Choice(symbol, strategy, history.Closes);
        return (choice.WantsLong(history.Closes, held), new BotView(choice, choice.Read(history.Closes, held), history.Last));
    }

    /// <summary>Remembered until the prices are refreshed: picking a rule is too much work to repeat at every price.</summary>
    private IStrategy Choice(string symbol, IStrategy strategy, double[] closes)
    {
        if (_choices.TryGetValue(symbol, out var known) && known.Strategy == strategy.Name && known.Closes == closes) return known.Choice;
        var choice = strategy.Choose(closes);
        _choices[symbol] = (strategy.Name, closes, choice);
        return choice;
    }

    /// <summary>The closes a strategy decides on: days or hours.</summary>
    private (double[] Closes, DateOnly Last)? HistoryFor(string symbol, IStrategy strategy)
    {
        if (!strategy.Hourly) return _history.TryGetValue(symbol, out var days) ? days : null;
        if (!_hours.TryGetValue(symbol, out var hours)) return null;
        if (Instrument.Get(symbol).IsCrypto && clock.GetUtcNow() - hours.Hour > MaxCryptoHourAge) return null;
        return (hours.Closes, hours.Last);
    }

    private void Commit(Fill fill, BotEvent? botEvent = null)
    {
        store.Save(State(), fill, botEvent);
        Remember(botEvent);
        AddFirst(_fills, fill, AccountStore.FillsKept);
        log.LogInformation("{Side} {Quantity} {Symbol} at {Price} ({Reason})", fill.Side, fill.Quantity, fill.Symbol, fill.Price, fill.Reason);
    }

    private void StartDayIfNeeded()
    {
        if (DayStarted || !AllPositionsPriced) return;
        _day = new TradingDay(Today, _portfolio.Equity(_prices));
        store.Save(State());
    }

    private void RecordValueIfDue()
    {
        var now = clock.GetUtcNow();
        if (!AllPositionsPriced || (_values.Count > 0 && now - _values[^1].Time < ValueInterval)) return;
        var point = new ValuePoint(now, _portfolio.Equity(_prices));
        store.AddValue(point);
        if (_bots.Values.Any(b => b.Peak is not null)) store.Save(State());
        _values.Add(point);
        if (_values.Count > AccountStore.ValuesKept) _values.RemoveAt(0);
    }

    private void LoadState()
    {
        var state = store.Load() ?? new AccountState(StartCapital, [], new Dictionary<string, BotState>(), null);
        _portfolio = NewPortfolio(state.Cash, state.Positions);
        _bots = new Dictionary<string, BotState>(state.Bots);
        _day = state.Day;
        _fills = store.LoadFills();
        _values = store.LoadValues();
        _botEvents = store.LoadBotEvents();
    }

    // Helpers.

    private static Portfolio NewPortfolio(decimal cash, IEnumerable<Position> positions) => new(cash, positions, new CostModel(), Limits);
    private AccountState State() => new(_portfolio.Cash, [.. _portfolio.Positions], _bots, _day);
    private DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZone).DateTime);
    private bool DayStarted => _day?.Date == Today;
    private bool AllPositionsPriced => _portfolio.Positions.All(p => _prices.ContainsKey(p.Symbol));
    private bool DailyLossReached => DayStarted && _portfolio.Equity(_prices) <= _day!.StartValue * (1 - Limits.MaxDailyLoss);
    private bool IsFresh(Quote quote) => clock.GetUtcNow() - quote.Time <= Instrument.Get(quote.Symbol).MaxQuoteAge;

    private Quote TradableQuote(string symbol)
    {
        if (!_updates.TryGetValue(symbol, out var update)) throw new OrderRejectedException("There is no price for this one yet.");
        if (!IsFresh(update.Quote)) throw new OrderRejectedException("This price is out of date. The market is probably closed.");
        return update.Quote;
    }

    private void Publish()
    {
        var value = _portfolio.Equity(_prices);
        Snapshot = new EngineSnapshot(
            _portfolio.Cash, value, DayStarted ? value - _day!.StartValue : 0, DailyLossReached,
            [.. Instrument.All.Select(View)], [.. _fills], [.. _values], [.. _botEvents]);
        try { Changed?.Invoke(); }
        catch (Exception e) { log.LogWarning(e, "A snapshot listener failed"); }
    }

    private InstrumentView View(Instrument instrument)
    {
        var update = _updates.GetValueOrDefault(instrument.Symbol);
        var position = _portfolio.Find(instrument.Symbol);
        var value = position is null ? 0 : position.Quantity * (update?.Quote.Price ?? position.AveragePrice);
        var held = position is not null;
        var bot = _bots.GetValueOrDefault(instrument.Symbol);
        var look = bot is null ? null : Look(instrument.Symbol, bot, held);
        return new InstrumentView(
            instrument, update?.Quote,
            update?.Reference is > 0 and var reference ? update.Quote.Price / reference - 1 : null,
            update is not null && IsFresh(update.Quote),
            position, value, position is null ? 0 : value - _portfolio.CostOf(position),
            _portfolio.MaxBuyAmount(instrument.Symbol, _prices),
            bot?.Strategy, bot is null ? null : Status(bot, look?.WantsLong, held),
            look?.View,
            bot is null ? null : _portfolio.StopLossPrice(instrument.Symbol),
            bot is null || look is null ? null : FindTrigger(instrument.Symbol, bot, look.Value.View.Strategy, held))
        {
            Exits = bot?.Exits ?? default,
            TrailingStopPrice = held && bot is { Exits.TrailingStop: true, Peak: { } peak } ? _portfolio.TrailingStopPrice(peak) : null,
            TakeProfitPrice = bot is { Exits.TakeProfit: true } ? _portfolio.TakeProfitPrice(instrument.Symbol) : null,
            Checked = bot is not null && _checked.TryGetValue(instrument.Symbol, out var time) ? time : null,
        };
    }

    /// <summary>Null when the bot is about to trade anyway, or first has to wait for its signal to drop.</summary>
    private Trigger? FindTrigger(string symbol, BotState bot, IStrategy strategy, bool held) =>
        !bot.Blocked && HistoryFor(symbol, strategy) is { } history
            ? Trigger.Find(strategy, history.Closes, held)
            : null;

    private static BotStatus Status(BotState bot, bool? wantsLong, bool held) => wantsLong switch
    {
        null => BotStatus.NoHistory,
        true when held => BotStatus.Invested,
        true when bot.Blocked => BotStatus.Blocked,
        true => BotStatus.WantsToBuy,
        false when held => BotStatus.WantsToSell,
        false => BotStatus.Waiting,
    };
}
