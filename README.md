# PaperTrader

Try out trading strategies on real market prices without risking a penny. PaperTrader gives you a pretend €10,000, a handful of shares, ETFs and cryptocurrencies, and bots that trade while you get on with something else.

There is no broker integration, so it cannot spend real money. It won't make you rich either: a strategy that did well in a backtest can still do badly tomorrow.

**[See the latest backtest results](https://nsmeele.github.io/PaperTrader/)**, refreshed every week.

## Getting started

You'll need the .NET 11 SDK.

```sh
dotnet run --project src/PaperTrader.Web --launch-profile http
```

Then head to http://localhost:5039. If you use Rider, pick the `PaperTrader.Web: http` run configuration.

Run the tests with `dotnet test`. The .NET analyzers run with every build; CI fails on any warning, which you can check with `dotnet build --no-incremental -warnaserror`.

## What's inside

**Portfolio** shows what you have: the value of your account over time, and for each holding what it is worth now and your profit. One bar shows how your money is spread, and a gauge per holding shows whether you are above or below what you paid. Click a holding for its own page, with the price over time, your orders, and everything to buy, sell or hand it to a bot.

**Buy** lists everything on offer, with a search box and a filter per kind. Trade by hand, or hand an instrument over to a bot.

**Bots** shows, for each bot, the numbers it looks at, what it is waiting for, and a logbook of what it did and why.

The **day trader** on the same page is one switch for everything at once: it watches all instruments you have no bot or position in, and buys when a price closes higher than in the past 55 trading days. Like every bot, it sells at a fixed profit or loss, which you choose on that page.

**Test** puts a strategy through its paces. It tries every variant on the first 70% of the price history, picks the best, then judges it on the remaining 30%, which played no part in the choice. The result sits next to plain buy and hold, which is often harder to beat than you'd think.

**Small dip** and **Best rule of the hour** are tested on hourly prices, which go back about two years.

The [results page](https://nsmeele.github.io/PaperTrader/) runs that same backtest for every instrument and every strategy that decides once a day. GitHub Actions rebuilds it each week; to make one yourself, run:

```sh
dotnet run --project src/PaperTrader.Web --no-launch-profile -- report /path/to/folder
```

## Languages

The app comes in English and Dutch. It follows your browser until you pick a language at the top of the page. The published results page is in English only.

To add a language, put it in `Languages.All` in `Web/Texts.cs` and copy `Texts.nl.resx` to `Texts.<code>.resx`. The English text is the key; the tests check that nothing is missing.

## How the bots behave

- **The rule only decides when to buy.** Every bot sells everything at a fixed profit or an equally large loss, whichever comes first. That is 10% unless you pick another percentage on the Bots page, from 1% to 20%, for all bots at once. There are no other reasons to sell.
- They decide to buy on completed days only, then trade at the next fresh price. The profit and loss are checked at every new price. The backtest works the same way, at the next day's opening price. **Small dip** and **Best rule of the hour** are the exceptions: they decide on completed hours.
- **Best rule of the day** picks its rule anew after every completed day: the daily rule that would have earned most over the last 120 days, costs included. If none made a profit, it buys nothing. The logbook shows each switch. **Best rule of the hour** does the same with hourly rules over the last 120 hours.
- The **day trader** buys with the Breakout 55 rule on daily prices, on every instrument without a bot or position of yours. It puts at most 5% of the account into each, and sells like any other bot. Stop it and its positions stay, unwatched.
- They put no more than 25% of the account into a single instrument. The same cap applies when you buy by hand.
- After a sale they won't buy back in until the buy signal has gone away and returned. Selling a bot's position yourself has the same effect.
- If the account is down 5% on the day, all buying stops, yours included.

These limits only cover instruments run by a bot. Positions you manage yourself are yours to watch.

## What past prices say

Each buying rule, with selling at 10% profit or 10% loss, on the daily prices of all 25 instruments. The figures are averages per instrument, costs included, up to December 2026:

| | Last 2 years | Last 10 years |
|---|---|---|
| Trend following | +6% | +16% |
| Buying the dip | −3% | +16% |
| Breakout (day trader) | +1% | +83% |
| Riding the rise | +6% | +16% |
| Cheaper than usual | −3% | +21% |
| Several falls in a row | +8% | +125% |
| Holding everything | +6% | +879% |

So no bot is proven to earn money. Selling at 10% profit is easy to follow, but it also means missing the rare big winners: the ten-year figure for holding comes mostly from a few cryptocurrencies.

## Under the bonnet

| Part | What it does |
|---|---|
| `PaperTrader.Core` | Strategies, backtester and portfolio, with no external dependencies. `BotPolicy` holds how every bot buys and sells; the live bots and the backtest both use it |
| `Web/Market` | Polls Yahoo Finance every five seconds for shares and ETFs, all in one request, and streams crypto from Coinbase over a WebSocket. Each source is an `IPriceProvider`; past prices come from an `IHistoryProvider` |
| `Web/Trading/TradingEngine` | Sole owner of the account. Prices and orders queue up in a `Channel` and are handled one at a time, so there are no locks |
| `Web/Trading/Signals` | Keeps the price history and tells what a strategy makes of it |
| `Web/Trading/AccountStore` | Saves everything to SQLite in `src/PaperTrader.Web/data/papertrader.db` |
| `Web/Components` | The Blazor Server front end |
| `Web/Report` | Builds the static results page from the same components |

Every sale also adds a row to the `Trades` table: when and for how much it was bought and sold, by which rule, on which numbers, and why it was sold. It is meant for training bots later, and stays when you start again with a fresh account.

The database is created on first run. There are no EF migrations: `Web/Trading/DatabaseUpgrade` brings older databases up to date at every start. If you change the data model, add a step there.

## Worth knowing

- **Keep it on your own machine.** There is no login.
- **Bots only trade while the app is running.**
- **Share prices can lag by about 15 minutes.** They come from an unofficial Yahoo endpoint that could change without warning.
- **Costs are an estimate:** 0.1% per order plus 0.05% slippage. The profit shown per position includes the buying fee; the selling fee is taken off once you sell.
- **You can hold fractions of a share,** even where a real broker wouldn't allow it.
- **Dividends and share splits don't reach open positions.** A split can therefore look like a crash and trigger the stop-loss.
- **Backtests flatter to deceive.** The instruments are today's well-known names, and picking winners is easy in hindsight.
