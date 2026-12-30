namespace PaperTrader.Core;

public enum Side { Buy, Sell }

public sealed record Position(string Symbol, decimal Quantity, decimal AveragePrice);

public sealed record Fill(string Symbol, Side Side, decimal Quantity, decimal Price, decimal Fee, decimal RealizedProfit, DateTimeOffset Time, string Reason)
{
    /// <summary>Value of the order, before the fee.</summary>
    public decimal Amount => Quantity * Price;
}

/// <param name="SellAt">Bots sell at this profit and at this loss, unless the user picked another share. There are no other reasons to sell.</param>
/// <param name="TraderShare">The part of the account the day trader puts into one position: small, so it can hold many.</param>
public sealed record RiskLimits(decimal MaxPositionShare = 0.25m, decimal SellAt = 0.10m, decimal MaxDailyLoss = 0.05m,
    decimal TraderShare = 0.05m);

/// <summary>Raised when an order is refused; shown to the user, who may read it in another language.</summary>
public sealed class OrderRejectedException(string template, params object[] values)
    : Exception(string.Format(System.Globalization.CultureInfo.InvariantCulture, template, values))
{
    public string Template => template;
    public object[] Values => values;
}

/// <summary>Simulated account. Not thread-safe: the trading engine is its only owner.</summary>
public sealed class Portfolio
{
    private readonly Dictionary<string, Position> _positions;
    private readonly decimal _fee, _slippage;
    private readonly RiskLimits _limits;

    public Portfolio(decimal cash, IEnumerable<Position> positions, CostModel costs, RiskLimits limits)
    {
        Cash = cash;
        _positions = positions.ToDictionary(p => p.Symbol);
        // Converting a double can leave a tail of digits that would show up in every price.
        _fee = Math.Round((decimal)costs.Fee, 10);
        _slippage = Math.Round((decimal)costs.Slippage, 10);
        _limits = limits;
        SellAt = limits.SellAt;
    }

    public decimal Cash { get; private set; }

    /// <summary>The profit and the loss at which bots sell, as a fraction of the purchase price.</summary>
    public decimal SellAt { get; set; }
    public IReadOnlyCollection<Position> Positions => _positions.Values;
    public Position? Find(string symbol) => _positions.GetValueOrDefault(symbol);

    /// <summary>Positions without a known price are valued at their purchase price.</summary>
    public decimal Equity(IReadOnlyDictionary<string, decimal> prices) =>
        Cash + _positions.Values.Sum(p => p.Quantity * prices.GetValueOrDefault(p.Symbol, p.AveragePrice));

    /// <summary>The largest amount that still fits within both the cash balance and the position limit.</summary>
    public decimal MaxBuyAmount(string symbol, IReadOnlyDictionary<string, decimal> prices)
    {
        var held = Find(symbol) is { } p ? p.Quantity * prices.GetValueOrDefault(symbol, p.AveragePrice) : 0;
        var room = Equity(prices) * _limits.MaxPositionShare - held;
        return Math.Max(0, Math.Floor(Math.Min(room, Cash) * 100) / 100);
    }

    /// <param name="amount">Total to spend, fee included.</param>
    public Fill Buy(Quote quote, decimal amount, IReadOnlyDictionary<string, decimal> prices, string reason)
    {
        if (amount <= 0) throw new OrderRejectedException("The amount must be more than zero.");
        if (amount > Cash) throw new OrderRejectedException("Not enough cash: you have €{0:N2} available.", Cash);
        var max = MaxBuyAmount(quote.Symbol, prices);
        if (amount > max)
            throw new OrderRejectedException("That is over the limit of {0:P0} per position. You can buy up to €{1:N2}.", _limits.MaxPositionShare, max);

        var price = quote.Price * (1 + _slippage);
        var quantity = Math.Round(amount / (price * (1 + _fee)), 8, MidpointRounding.ToZero);
        if (quantity <= 0) throw new OrderRejectedException("The amount is too small for an order.");

        var fee = quantity * price * _fee;
        Cash -= quantity * price + fee;

        var old = Find(quote.Symbol);
        var total = (old?.Quantity ?? 0) + quantity;
        var average = ((old?.Quantity ?? 0) * (old?.AveragePrice ?? 0) + quantity * price) / total;
        _positions[quote.Symbol] = new Position(quote.Symbol, total, average);
        return new Fill(quote.Symbol, Side.Buy, quantity, price, fee, 0, quote.Time, reason);
    }

    /// <summary>Sells the whole position.</summary>
    public Fill Sell(Quote quote, string reason)
    {
        var position = Find(quote.Symbol) ?? throw new OrderRejectedException("You don't hold a position in this.");
        var (price, fee, profit) = SaleOf(position, quote.Price);
        Cash += position.Quantity * price - fee;
        _positions.Remove(quote.Symbol);
        return new Fill(quote.Symbol, Side.Sell, position.Quantity, price, fee, profit, quote.Time, reason);
    }

    /// <summary>What selling the whole position at this market price comes down to, all costs included.</summary>
    private (decimal Price, decimal Fee, decimal Profit) SaleOf(Position position, decimal marketPrice)
    {
        var price = marketPrice * (1 - _slippage);
        var fee = position.Quantity * price * _fee;
        return (price, fee, position.Quantity * price - fee - CostOf(position));
    }

    /// <summary>What selling at this market price would earn, negative for a loss. Null without a position or a price.</summary>
    public decimal? ProfitAt(string symbol, decimal? marketPrice) =>
        Find(symbol) is { } position && marketPrice is { } price ? SaleOf(position, price).Profit : null;

    /// <summary>What was paid for a position, fee included. The average price leaves the fee out.</summary>
    public decimal CostOf(Position position) => position.Quantity * position.AveragePrice * (1 + _fee);

    /// <summary>Null without a position.</summary>
    public decimal? StopLossPrice(string symbol) => Find(symbol)?.AveragePrice * (1 - SellAt);

    /// <summary>Null without a position.</summary>
    public decimal? TakeProfitPrice(string symbol) => Find(symbol)?.AveragePrice * (1 + SellAt);
}
