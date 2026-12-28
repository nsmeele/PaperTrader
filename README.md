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

Run the tests with `dotnet test`.

## What's inside

**Portfolio** shows what you have: the value of your account over time, and for each holding what it is worth now, what you paid and your profit. One bar shows how your money is spread. Click a holding for its own page, with the price over time, your orders, and everything to buy, sell or hand it to a bot.

**Buy** lists everything on offer, with a search box and a filter per kind. Trade by hand, or hand an instrument over to a bot.

**Bots** shows, for each bot, the numbers it looks at, what it is waiting for, and a logbook of what it did and why.

**Test** puts a strategy through its paces. It tries every variant on the first 70% of the price history, picks the best, then judges it on the remaining 30%, which played no part in the choice. The result sits next to plain buy and hold, which is often harder to beat than you'd think.

Day trading is tested on hourly prices, which go back about two years.

The [results page](https://nsmeele.github.io/PaperTrader/) runs that same backtest for every instrument and every strategy that decides once a day. GitHub Actions rebuilds it each week; to make one yourself, run:

```sh
dotnet run --project src/PaperTrader.Web --no-launch-profile -- report /path/to/folder
```

## Languages

The app comes in English and Dutch. It follows your browser until you pick a language at the top of the page. The published results page is in English only.

To add a language, put it in `Languages.All` in `Web/Texts.cs` and copy `Texts.nl.resx` to `Texts.<code>.resx`. The English text is the key; the tests check that nothing is missing.

## How the bots behave

- They decide on completed days only, then trade at the next fresh price. The backtest works the same way, at the next day's opening price. **Day trading** is the exception: it decides on completed hours.
- **Best rule of the day** picks its rule anew after every completed day: the daily rule that would have earned most over the last 120 days, costs included. If none made a profit, it buys nothing and sells what it holds. The logbook shows each switch.
- They put no more than 25% of the account into a single instrument. The same cap applies when you buy by hand.
- They sell once a position is down 10%, and won't buy back in until the buy signal has gone away and returned. Selling a bot's position yourself has the same effect.
- Two extra reasons to sell can be switched on per bot: at 8% profit, and at a 5% fall from the highest price while holding. Like the stop-loss, they are checked at every new price and block buying back in until the signal has reset.
- If the account is down 5% on the day, all buying stops, yours included.

The 10% stop-loss only covers instruments run by a bot. Positions you manage yourself are yours to watch.

## Under the bonnet

| Part | What it does |
|---|---|
| `PaperTrader.Core` | Strategies, backtester and portfolio, with no external dependencies |
| `Web/Market` | Polls Yahoo Finance every minute for shares and ETFs, and streams crypto from Coinbase over a WebSocket |
| `Web/Trading/TradingEngine` | Sole owner of the account. Prices and orders queue up in a `Channel` and are handled one at a time, so there are no locks |
| `Web/Trading/AccountStore` | Saves everything to SQLite in `src/PaperTrader.Web/data/papertrader.db` |
| `Web/Components` | The Blazor Server front end |
| `Web/Report` | Builds the static results page from the same components |

The database is created on first run. There are no migrations, so if you change the data model, delete the file and start afresh.

## Worth knowing

- **Keep it on your own machine.** There is no login.
- **Bots only trade while the app is running.**
- **Share prices can lag by about 15 minutes.** They come from an unofficial Yahoo endpoint that could change without warning.
- **Costs are an estimate:** 0.1% per order plus 0.05% slippage. The profit shown per position includes the buying fee; the selling fee is taken off once you sell.
- **You can hold fractions of a share,** even where a real broker wouldn't allow it.
- **Dividends and share splits don't reach open positions.** A split can therefore look like a crash and trigger the stop-loss.
- **Backtests flatter to deceive.** The instruments are today's well-known names, and picking winners is easy in hindsight.
