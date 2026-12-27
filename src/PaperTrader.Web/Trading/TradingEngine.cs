using System.Threading.Channels;
using PaperTrader.Core;
using PaperTrader.Web.Market;

namespace PaperTrader.Web.Trading;

public sealed record InstrumentView(
    Instrument Instrument, Quote? Quote, decimal? DayChange, bool CanTrade,
    Position? Position, decimal Value, decimal Profit, decimal MaxBuy, string? Bot, string? BotStatus);

/// <summary>Immutable picture of the account; safe to read from any thread.</summary>
public sealed record EngineSnapshot(
    decimal Cash, decimal Value, decimal DayProfit, bool BuyingPaused,
    IReadOnlyList<InstrumentView> Instruments, IReadOnlyList<Fill> Fills, IReadOnlyList<ValuePoint> Values);

/// <summary>
/// Sole owner of the portfolio. Prices, candles and user commands all arrive through one channel and are handled
/// one by one, so the state needs no locks.
/// </summary>
public sealed class TradingEngine(AccountStore store, TimeProvider clock, ILogger<TradingEngine> log) : BackgroundService
{
    public const decimal StartCapital = 10_000;
    private const decimal SmallestBotOrder = 50;
    private static readonly TimeSpan ValueInterval = TimeSpan.FromMinutes(5);
    private static readonly RiskLimits Limits = new();
    public static readonly TimeZoneInfo TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");

    private readonly Channel<(Action Action, TaskCompletionSource? Done)> _channel =
        Channel.CreateUnbounded<(Action, TaskCompletionSource?)>(new() { SingleReader = true });

    private readonly Dictionary<string, PriceUpdate> _updates = [];
    private readonly Dictionary<string, decimal> _prices = [];
    private readonly Dictionary<string, (double[] Closes, DateOnly Last)> _history = [];

    private Portfolio _portfolio = NewPortfolio(StartCapital, []);
    private Dictionary<string, BotState> _bots = [];
    private TradingDay? _day;
    private List<Fill> _fills = [];
    private List<ValuePoint> _values = [];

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

    public Task BuyAsync(string symbol, decimal amount) => Execute(() => Buy(symbol, amount));
    public Task SellAsync(string symbol) => Execute(() => Sell(symbol));
    public Task SetBotAsync(string symbol, string? strategy) => Execute(() => SetBot(symbol, strategy));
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
        Commit(_portfolio.Buy(quote, amount, _prices, "Manual"));
    }

    private void Sell(string symbol)
    {
        var fill = _portfolio.Sell(TradableQuote(symbol), "Manual");
        // Without this the bot would buy the position straight back.
        if (_bots.TryGetValue(symbol, out var bot)) _bots[symbol] = bot with { Blocked = true };
        Commit(fill);
    }

    private void SetBot(string symbol, string? strategy)
    {
        Instrument.Get(symbol);
        if (strategy is null) _bots.Remove(symbol);
        else if (StrategyCatalog.Find(strategy) is null) throw new OrderRejectedException("That strategy does not exist.");
        else _bots[symbol] = new BotState(strategy, false);
        store.Save(State());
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
    }

    /// <summary>
    /// Same rules as the backtest: the signal uses completed days only and is executed at the first fresh price after that.
    /// </summary>
    private void RunBot(string symbol)
    {
        if (!_bots.TryGetValue(symbol, out var bot) || !_updates.TryGetValue(symbol, out var update) || !IsFresh(update.Quote)) return;
        var quote = update.Quote;

        if (_portfolio.HitsStopLoss(quote))
        {
            var fill = _portfolio.Sell(quote, "Bot: stop-loss");
            _bots[symbol] = bot with { Blocked = true };
            Commit(fill);
            return;
        }

        var held = _portfolio.Find(symbol) is not null;
        if (Signal(symbol, bot, held) is not { } wantsLong) return;

        if (!wantsLong)
        {
            if (held) Commit(_portfolio.Sell(quote, $"Bot: {bot.Strategy}"));
            else if (bot.Blocked)
            {
                _bots[symbol] = bot with { Blocked = false };
                store.Save(State());
            }
            return;
        }

        if (held || bot.Blocked || !DayStarted || DailyLossReached) return;
        var amount = _portfolio.MaxBuyAmount(symbol, _prices);
        if (amount < SmallestBotOrder) return;
        Commit(_portfolio.Buy(quote, amount, _prices, $"Bot: {bot.Strategy}"));
    }

    /// <summary>Null when there is no reliable signal: too little history, or history that is out of date.</summary>
    private bool? Signal(string symbol, BotState bot, bool held)
    {
        if (StrategyCatalog.Find(bot.Strategy) is not { } strategy || !_history.TryGetValue(symbol, out var history)) return null;
        if (history.Closes.Length < Math.Max(strategy.Warmup, 1)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (today.DayNumber - history.Last.DayNumber > Instrument.Get(symbol).MaxHistoryAgeDays) return null;
        return strategy.WantsLong(history.Closes, held);
    }

    private void Commit(Fill fill)
    {
        store.Save(State(), fill);
        _fills.Insert(0, fill);
        if (_fills.Count > AccountStore.FillsKept) _fills.RemoveAt(_fills.Count - 1);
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
        _bots = new Dictionary<string, BotState>(state.Bots);
        _day = state.Day;
        _fills = store.LoadFills();
        _values = store.LoadValues();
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
            [.. Instrument.All.Select(View)], [.. _fills], [.. _values]);
        try { Changed?.Invoke(); }
        catch (Exception e) { log.LogWarning(e, "A snapshot listener failed"); }
    }

    private InstrumentView View(Instrument instrument)
    {
        var update = _updates.GetValueOrDefault(instrument.Symbol);
        var position = _portfolio.Find(instrument.Symbol);
        var value = position is null ? 0 : position.Quantity * (update?.Quote.Price ?? position.AveragePrice);
        var bot = _bots.GetValueOrDefault(instrument.Symbol);
        return new InstrumentView(
            instrument, update?.Quote,
            update?.Reference is > 0 and var reference ? update.Quote.Price / reference - 1 : null,
            update is not null && IsFresh(update.Quote),
            position, value, position is null ? 0 : value - position.Quantity * position.AveragePrice,
            _portfolio.MaxBuyAmount(instrument.Symbol, _prices),
            bot?.Strategy, bot is null ? null : BotStatus(instrument.Symbol, bot, position is not null));
    }

    private string BotStatus(string symbol, BotState bot, bool held) => Signal(symbol, bot, held) switch
    {
        null => "waiting for daily prices",
        true when held => "invested",
        true when bot.Blocked => "waiting for a new signal",
        true => "wants to buy",
        false when held => "wants to sell",
        false => "no buy signal",
    };
}
