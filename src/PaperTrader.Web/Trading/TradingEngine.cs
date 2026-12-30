using System.Threading.Channels;
using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Trading;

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

    /// <summary>
    /// When the day trader buys any of the things it watches. It decides on days, so it trades little and costs stay low.
    /// </summary>
    public static readonly string TraderRule = StrategyCatalog.Get("breakout").Default.Name;

    /// <summary>The profits and losses the user can let the bots sell at.</summary>
    public static readonly IReadOnlyList<decimal> SellChoices = [0.01m, 0.02m, 0.03m, 0.05m, 0.10m, 0.20m];

    public static readonly TimeZoneInfo TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");

    private readonly Channel<(Action Action, TaskCompletionSource? Done)> _channel =
        Channel.CreateUnbounded<(Action, TaskCompletionSource?)>(new() { SingleReader = true });

    private readonly Dictionary<string, PriceUpdate> _updates = [];
    private readonly Dictionary<string, decimal> _prices = [];
    private readonly Signals _signals = new(clock);
    private readonly Dictionary<string, DateTimeOffset> _checked = [];

    private Portfolio _portfolio = NewPortfolio(StartCapital, []);
    private Dictionary<string, BotState> _bots = [];
    private bool _trader;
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

    /// <summary>Takes completed days as well as completed hours.</summary>
    public void OnCandles(string symbol, IReadOnlyList<Candle> candles) => _channel.Writer.TryWrite((() =>
    {
        _signals.Set(symbol, candles);
        RunBot(symbol);
    }, null));

    public Task BuyAsync(string symbol, decimal amount) => Execute(() => Buy(symbol, amount));
    public Task SellAsync(string symbol) => Execute(() => Sell(symbol));
    public Task SetBotAsync(string symbol, string? strategy) => Execute(() => SetBot(symbol, strategy));

    /// <summary>Switches the day trader on or off. It looks after everything the user has no bot or position in.</summary>
    public Task SetTraderAsync(bool on) => Execute(() => SetTrader(on));

    /// <summary>Changes the profit and loss at which all bots sell. Counts at once, also for what they already hold.</summary>
    public Task SetSellAtAsync(decimal change) => Execute(() => SetSellAt(change));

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
        if (_bots.TryGetValue(symbol, out var bot))
        {
            if (!bot.ByTrader) throw new OrderRejectedException("A bot is running this one. Switch it off first.");
            if (_portfolio.Find(symbol) is not null) throw new OrderRejectedException("The day trader holds this one. Sell it first, then you can buy it yourself.");
        }
        if (!DayStarted) throw new OrderRejectedException("Some prices are still on their way. Try again in a moment.");
        if (DailyLossReached) throw new OrderRejectedException("The account is down {0:P0} or more today. You can buy again tomorrow.", Limits.MaxDailyLoss);
        var fill = _portfolio.Buy(quote, amount, _prices, OrderReason.Manual);
        // What the user buys is theirs: the day trader keeps off it.
        _bots.Remove(symbol);
        Commit(fill);
    }

    private void Sell(string symbol)
    {
        var fill = _portfolio.Sell(TradableQuote(symbol), OrderReason.Manual);
        // Without this the bot would buy the position straight back.
        if (_bots.TryGetValue(symbol, out var bot))
        {
            _bots[symbol] = bot with { Blocked = true };
            Commit(fill, Event(symbol, bot, BotEventKind.SoldByUser, fill));
        }
        else
        {
            WatchByTrader(symbol, blocked: true);
            Commit(fill);
        }
    }

    private void SetBot(string symbol, string? strategy)
    {
        Instrument.Get(symbol);
        var current = _bots.GetValueOrDefault(symbol);
        BotEvent change;
        if (strategy is null)
        {
            if (current is null or { ByTrader: true }) return;
            _bots.Remove(symbol);
            WatchByTrader(symbol, blocked: true);
            change = NewEvent(symbol, current.Strategy, BotEventKind.Stopped);
        }
        else if (StrategyCatalog.Find(strategy) is null) throw new OrderRejectedException("That strategy does not exist.");
        else
        {
            if (current is { ByTrader: false } && current.Strategy == strategy) return;
            _bots[symbol] = new BotState(strategy, Blocked: false);
            change = NewEvent(symbol, strategy, BotEventKind.Started);
        }
        store.Save(State(), botEvent: change);
        Remember(change);
        RunBot(symbol);
    }

    private void SetTrader(bool on)
    {
        _trader = on;
        if (on) WatchAllByTrader();
        else
            foreach (var symbol in _bots.Where(b => b.Value.ByTrader).Select(b => b.Key).ToList()) _bots.Remove(symbol);
        store.Save(State());
        foreach (var instrument in Instrument.All) RunBot(instrument.Symbol);
    }

    private void SetSellAt(decimal change)
    {
        if (!SellChoices.Contains(change)) throw new OrderRejectedException("You can't pick that percentage.");
        if (change == _portfolio.SellAt) return;
        UseSellAt(change);
        store.Save(State());
        foreach (var instrument in Instrument.All) RunBot(instrument.Symbol);
    }

    private void UseSellAt(decimal change)
    {
        _portfolio.SellAt = change;
        _signals.SellAt(change);
    }

    private void WatchAllByTrader()
    {
        foreach (var instrument in Instrument.All) WatchByTrader(instrument.Symbol);
    }

    /// <summary>Hands an instrument to the day trader, unless it is off, or the user has a bot or a position there.</summary>
    /// <param name="blocked">Set when the user just let go of it, so it isn't bought straight back.</param>
    private void WatchByTrader(string symbol, bool blocked = false)
    {
        if (!_trader || _portfolio.Find(symbol) is not null) return;
        _bots.TryAdd(symbol, new BotState(TraderRule, blocked, ByTrader: true));
    }

    private void Reset()
    {
        // Where the bots sell is a preference, so that stays.
        _portfolio = NewPortfolio(StartCapital, [], _portfolio.SellAt);
        _bots = [];
        _trader = false;
        _day = new TradingDay(Today, StartCapital);
        store.Reset(State());
        _fills = [];
        _values = [];
        _botEvents = [];
    }

    /// <summary>
    /// Decides with <see cref="BotPolicy"/>, like the backtest. Holding nothing, it buys when its rule says so; the rule uses completed days or hours only.
    /// Holding something, it only waits for the fixed profit or loss, at every fresh price.
    /// </summary>
    private void RunBot(string symbol)
    {
        if (!_bots.TryGetValue(symbol, out var bot) || !_updates.TryGetValue(symbol, out var update) || !IsFresh(update.Quote)) return;
        var quote = update.Quote;
        _checked[symbol] = clock.GetUtcNow();

        if (_portfolio.SellLimits(symbol) is { } limits)
        {
            if (Sale(limits.Check(quote.Price)) is var (kind, reason))
            {
                var sold = _portfolio.Sell(quote, reason);
                _bots[symbol] = bot with { Blocked = true };
                Commit(sold, Event(symbol, bot, kind, sold));
            }
            else LogCheck(symbol, bot, BotEventKind.Holding);
            return;
        }

        if (_signals.Look(symbol, bot.Strategy) is not { } view) return;
        LogChoice(symbol, bot, view.Strategy);

        var move = BotPolicy.Enter(view.WantsToBuy, bot.Blocked);
        if (move == BotMove.Wait)
        {
            if (bot.Blocked)
            {
                _bots[symbol] = bot with { Blocked = false };
                store.Save(State());
            }
            LogCheck(symbol, bot, BotEventKind.Waiting);
            return;
        }
        if (move == BotMove.WaitForDrop)
        {
            LogCheck(symbol, bot, BotEventKind.Blocked);
            return;
        }
        if (!DayStarted) return;
        if (DailyLossReached)
        {
            LogCheck(symbol, bot, BotEventKind.Paused);
            return;
        }
        var amount = bot.ByTrader ? TraderBudget(symbol) : _portfolio.MaxBuyAmount(symbol, _prices);
        if (amount < SmallestBotOrder)
        {
            LogCheck(symbol, bot, BotEventKind.NoCash);
            return;
        }
        var bought = _portfolio.Buy(quote, amount, _prices, OrderReason.Rule(bot.Strategy));
        Commit(bought, Event(symbol, bot, BotEventKind.Bought, bought));
    }

    /// <summary>The most the day trader puts into one instrument.</summary>
    private decimal TraderBudget(string symbol) =>
        Math.Min(_portfolio.MaxBuyAmount(symbol, _prices), Math.Floor(_portfolio.Equity(_prices) * Limits.TraderShare * 100) / 100);

    /// <summary>How a sale is logged and stored. Null when the bot doesn't sell.</summary>
    private static (BotEventKind Kind, string Reason)? Sale(BotMove move) => move switch
    {
        BotMove.TakeProfit => (BotEventKind.TakeProfit, OrderReason.TakeProfit),
        BotMove.StopLoss => (BotEventKind.StopLoss, OrderReason.StopLoss),
        _ => null,
    };

    /// <summary>
    /// Logs a check that led to no order, once per completed day: prices arrive every second, but the signal only
    /// changes when a day is added. The day trader watches so much that its checks would push the orders out of the logbook.
    /// </summary>
    private void LogCheck(string symbol, BotState bot, BotEventKind kind)
    {
        if (bot.ByTrader) return;
        var check = Event(symbol, bot, kind);
        if (_botEvents.Find(e => e.Symbol == symbol)?.Day == check.Day) return;
        store.Save(State(), botEvent: check);
        Remember(check);
    }

    /// <summary>Logs which rule a bot that picks one each day follows, whenever that changes.</summary>
    private void LogChoice(string symbol, BotState bot, IStrategy choice)
    {
        if (bot.ByTrader || choice.Name == bot.Strategy) return;
        var last = _botEvents.Find(e => e.Symbol == symbol && e.Kind is BotEventKind.Chose or BotEventKind.Started);
        if (last is { Kind: BotEventKind.Chose } && last.Strategy == choice.Name) return;
        var chose = NewEvent(symbol, choice.Name, BotEventKind.Chose);
        store.Save(State(), botEvent: chose);
        Remember(chose);
    }

    private BotEvent NewEvent(string symbol, string strategy, BotEventKind kind) =>
        new(clock.GetUtcNow(), symbol, strategy, kind, null, default, 0);

    private BotEvent Event(string symbol, BotState bot, BotEventKind kind, Fill? fill = null)
    {
        var view = _signals.Look(symbol, bot.Strategy);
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
        _values.Add(point);
        if (_values.Count > AccountStore.ValuesKept) _values.RemoveAt(0);
    }

    private void LoadState()
    {
        var state = store.Load() ?? new AccountState(StartCapital, [], new Dictionary<string, BotState>(), null);
        _portfolio = NewPortfolio(state.Cash, state.Positions);
        UseSellAt(state.SellAt);
        _bots = new Dictionary<string, BotState>(state.Bots);
        _trader = state.Trader;
        // What it watches keeps the rule from when it was saved, which may be an older one.
        foreach (var (symbol, bot) in _bots.Where(b => b.Value.ByTrader).ToList())
            _bots[symbol] = bot with { Strategy = TraderRule };
        WatchAllByTrader(); // also what was added to the list since the last time
        _day = state.Day;
        _fills = store.LoadFills();
        _values = store.LoadValues();
        _botEvents = store.LoadBotEvents();
    }

    // Helpers.

    private static Portfolio NewPortfolio(decimal cash, IEnumerable<Position> positions, decimal? sellAt = null) =>
        new(cash, positions, new CostModel(), Limits) { SellAt = sellAt ?? Limits.SellAt };
    private AccountState State() => new(_portfolio.Cash, [.. _portfolio.Positions], _bots, _day, _trader, _portfolio.SellAt);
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
            [.. Instrument.All.Select(View)], [.. _fills], [.. _values], [.. _botEvents], _trader, _portfolio.SellAt);
        try { Changed?.Invoke(); }
        catch (Exception e) { log.LogWarning(e, "A snapshot listener failed"); }
    }

    private InstrumentView View(Instrument instrument)
    {
        var update = _updates.GetValueOrDefault(instrument.Symbol);
        var position = _portfolio.Find(instrument.Symbol);
        var value = position is null ? 0 : position.Quantity * (update?.Quote.Price ?? position.AveragePrice);
        var held = position is not null;
        var limits = _portfolio.SellLimits(instrument.Symbol);
        var bot = _bots.GetValueOrDefault(instrument.Symbol);
        var view = bot is null ? null : _signals.Look(instrument.Symbol, bot.Strategy);
        return new InstrumentView(
            instrument, update?.Quote,
            update?.Reference is > 0 and var reference ? update.Quote.Price / reference - 1 : null,
            update is not null && IsFresh(update.Quote),
            position, value, position is null ? 0 : value - _portfolio.CostOf(position),
            _portfolio.MaxBuyAmount(instrument.Symbol, _prices),
            bot?.Strategy, bot is null ? null : Status(bot, view?.WantsToBuy, limits, update?.Quote.Price),
            view,
            bot is null ? null : limits?.StopLoss,
            // A blocked bot first has to wait for its signal to drop.
            held || bot is null or { Blocked: true } || view is null ? null : _signals.FindTrigger(instrument.Symbol, view.Strategy))
        {
            SellAt = _portfolio.SellAt,
            ByTrader = bot is { ByTrader: true },
            TraderBudget = bot is { ByTrader: true } ? TraderBudget(instrument.Symbol) : null,
            TakeProfitPrice = bot is null ? null : limits?.TakeProfit,
            ProfitAtTakeProfit = bot is null ? null : _portfolio.ProfitAt(instrument.Symbol, limits?.TakeProfit),
            ProfitAtStopLoss = bot is null ? null : _portfolio.ProfitAt(instrument.Symbol, limits?.StopLoss),
            Checked = bot is not null && _checked.TryGetValue(instrument.Symbol, out var time) ? time : null,
        };
    }

    private static BotStatus Status(BotState bot, bool? wantsToBuy, SellLimits<decimal>? held, decimal? price)
    {
        if (held is { } limits) return price is { } now && limits.Check(now) != BotMove.Hold ? BotStatus.WantsToSell : BotStatus.Invested;
        if (wantsToBuy is not { } wants) return BotStatus.NoHistory;
        return BotPolicy.Enter(wants, bot.Blocked) switch
        {
            BotMove.Buy => BotStatus.WantsToBuy,
            BotMove.WaitForDrop => BotStatus.Blocked,
            _ => BotStatus.Waiting,
        };
    }
}
