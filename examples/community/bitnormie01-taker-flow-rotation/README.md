# Taker-flow rotation

**Buy the coins that aggressive buyers are chasing, short the ones aggressive sellers are dumping, in equal amounts, and
swap once a week.**

Every trade has someone who waits and someone who pays the spread to trade now. Binance publishes how much of each
candle's volume came from impatient buyers. Averaged over a week and compared between coins, that share says where urgent
demand is. The strategy ranks the 40 most traded perpetuals by it, holds the top 8 long and the bottom 8 short, and does it
again next Monday. No price, trend or indicator enters the decision.

| Backtest, 25 May 2020 (first trade) to 1 December 2026 | |
| --- | --- |
| Account | 100,000 USDT to 1,960,153 USDT, open positions valued at the last price |
| Growth | 58% a year |
| Largest drawdown | 22.5%, from November 2023 to September 2024 |
| Sharpe ratio (365 days) | 1.68: 2.22 up to 2022, **1.31 from 2023** |
| Trades | 8,478 orders, 8,724 fills |
| Costs charged | 340,503 USDT (0.15% of every trade: 0.05% fee, 0.10% slippage) |
| Funding received | 559,874 USDT, 30% of the profit |

**Read this first:**

- **The result depends on how orders fill.** With plain market orders, the engine fills an hourly candle halfway to its
  worst price, about 0.65% a trade here. Then the Sharpe ratio is 0.84, and only **0.46 from 2023**. This entry
  fills at the next traded price and charges 0.10% for slippage. The same halfway rule on one-minute candles costs 0.078%.
- **Monday was a lucky day.** Over the seven possible weekdays the average Sharpe ratio is 1.38, and up to 2022 it is
  1.35 against Monday's 2.22. From 2023 Monday is slightly worse than average (1.31 against 1.39).
- **It lost 2.6% in the only month nobody had looked at**, December 2026, and was down 11.8% on the way.

## Rules

Fixed in [RULES.md](RULES.md) before the evidence below was produced. All times are UTC.

| | |
| --- | --- |
| Market | Binance USD-M perpetuals quoted in USDT whose underlying is a coin, delisted ones included |
| Data | Daily taker-buy and total volume for the signal, hourly candles for trading, every funding payment |
| Universe | The 40 with the highest average daily volume over 90 days, with all 90 days traded |
| Score | Taker-buy volume / total volume - 0.5, averaged over 7 days |
| Entry | Monday 01:00:01, using days that ended by 00:00. Long the 8 highest, short the 8 lowest |
| Exit | The next Monday a coin is not in its group, or a risk rule below |
| Size | 6.25% of equity each: 50% long, 50% short, 100% in total |
| Order | Fills at the first price after it is sent (`AtTheOpen`), for at most 10% of that hour's volume. The rest is sent the next day |

| Risk rule | |
| --- | --- |
| Position cap | Never more than 0.1% of the coin's average daily volume |
| Runaway position | Checked daily. Past twice its intended size, it is cut back to it |
| Halted or delisted coin | Closed the day after it stops trading |
| Too few coins | Fewer than 24 to rank: hold cash |
| Brake | 20% below the equity peak on a Monday: half size until the loss is under 10% |
| Stop | 40% below the equity peak: close everything, for good. Never reached |

The brake did not pay for itself here: without it the Sharpe ratio is 1.80 instead of 1.68, and the largest drawdown is the
same. It stays, as insurance fixed in advance rather than something fitted to the past.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (1.0.1). Needs the .NET 10 SDK, 1 GB of disk and, for the
checks, Python 3.9 or later without packages. No account or key. Run from the repository root:

```sh
dotnet build examples/community/bitnormie01-taker-flow-rotation/Strategy -c Release -o out/taker-flow/plugins/taker

dotnet run --project examples/community/bitnormie01-taker-flow-rotation/Prepare -c Release -- --manifest examples/community/bitnormie01-taker-flow-rotation/data/manifest.csv --archive out/taker-flow/archive --catalog out/taker-flow/catalog

dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins out/taker-flow/plugins backtest --config examples/community/bitnormie01-taker-flow-rotation/backtest.json --output out/taker-flow/reports
```

The second command downloads 21,744 files (about 450 MB) from Binance's public archive, `data.binance.vision`, and stops
if any differs from the SHA-256 hashes in [data/manifest.csv](data/manifest.csv). It took five minutes here. The backtest takes one to two minutes.
Then compare it with the submitted result, and check it against Binance's own files:

```sh
python examples/community/bitnormie01-taker-flow-rotation/compact.py out/taker-flow/reports/taker-flow-rotation/result.json --check examples/community/bitnormie01-taker-flow-rotation/result.json

python examples/community/bitnormie01-taker-flow-rotation/audit.py out/taker-flow/reports/taker-flow-rotation/result.json out/taker-flow/archive

dotnet test examples/community/bitnormie01-taker-flow-rotation/Tests
```

Expected: `different: nothing`, `PASSED`, and 15 tests passed. The engine prints a Sharpe ratio of 1.41 because it counts
252 days a year and includes the months before the first trade. Its `end` is cash only; add the unrealized profit.

`result.json` is the engine's file without two tables, `accounts` and `funding`, which make up most of its 80 MB.
`compact.py` does that and nothing else.

`audit.py` shares no code with the strategy or the engine. It works from the raw downloads and confirms that:

- all 8,717 ordinary fills are at the exact open of Binance's 01:00 candle; the other 7 are exits from coins that had stopped trading;
- fills, prices, fees and funding add up to the reported profit;
- all 341 weekly portfolios are what the written rules give.

One of the tests rewrites the future in a made-up market and checks that no earlier order changes.

## Evidence

Each row is `backtest.json` with one change to the strategy's `payload` or to the fee rate. Sharpe ratios use 365 days.

| Run | Change | All | To 2022 | From 2023 |
| --- | --- | ---: | ---: | ---: |
| **Submitted** | | **1.68** | **2.22** | **1.31** |
| Seven weekdays, average | `rebalanceDay` | 1.38 | 1.35 | 1.39 |
| Seven weekdays, worst to best | | 1.05 to 1.69 | 0.80 to 2.22 | 1.00 to 1.71 |
| Scores dealt to random coins, average of 20 | `placeboSeed` 1 to 20 | -0.51 | -0.69 | -0.31 |
| Scores dealt to random coins, best of 20 | | 0.30 | 0.61 | 0.09 |
| Flow one day older | `signalLagDays` 1 | 1.57 | 1.67 | 1.51 |
| 3, 5, 10, 14 days of flow | `lookbackDays` | 1.50, 1.72, 1.27, 1.38 | 1.49, 1.88, 1.81, 1.60 | 1.51, 1.61, 0.91, 1.23 |
| 6 or 10 a side | `perSide` | 1.30, 1.72 | 1.72, 2.03 | 1.04, 1.52 |
| 30 coins | `universeSize` | 1.55 | 1.95 | 1.30 |
| Cost 0.10% a trade | `rate` | 1.80 | 2.29 | 1.45 |
| Cost 0.20% | | 1.54 | 2.15 | 1.13 |
| Cost 0.30% | | 1.41 | 2.03 | 0.98 |
| Cost 0.50% | | 1.02 | 1.75 | 0.45 |
| Plain market orders, 0.05% fee | `execution` `market`, no `feeModel` | 0.84 | 1.29 | 0.46 |
| Longs only, no brake or stop | `shortScale` 0 | 1.09 | 1.34 | 0.90 |
| Shorts only, no brake or stop | `longScale` 0 | 0.21 | 0.09 | 0.32 |
| No brake or stop | `brakeDrawdown`, `stopDrawdown` 0 | 1.80 | 2.26 | 1.47 |
| No trimming | `trimMultiple` 0 | 1.64 | 2.17 | 1.28 |

What this says:

- **The ranking is what earns the money.** Same coins, same dates, same costs, shuffled scores: none of 20 comes close.
- **The shorts are a hedge, not a second source of profit.** They take the worst drawdown from 56% for the longs alone to 22%.
- **It is not a hidden bet on the market.** Against Bitcoin and an equal holding of the same 40 coins, the unexplained return
  is 50% a year (t = 4.3), 37% from 2023 (t = 2.4), with market exposure under 0.1. Measured against the *median* coin,
  which nobody can hold, it falls to 22% (t = 1.9): part of the profit comes from being short typical small coins while
  they fade.

## When it loses

| Year | 2020 (from May) | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 (to November) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Return | +89% | +148% | +10% | +44% | **-6%** | +77% | +59% |

- **When flow and price part ways for months,** as in 2024. The worst drawdown lasted ten months to its low.
- **When a short explodes.** Trimming limits this but acts once a day.
- **When a few big winners are missing.** Five coins made 1,104,489 USDT of the 1,300,279 earned before funding. One
  position still open at the end, EVAA, holds 159,356 of unrealized profit.
- **When trading gets expensive.** At 0.50% a trade most of the edge since 2023 is gone.

**December 2026.** The data was downloaded after the rules were committed. Carried on to 24 December, the account
went from 1,959,719 to 1,908,713 USDT: -2.6%, with a low of -11.8% on the 9th. Three rebalances prove nothing either
way, but it is the only truly unseen data here. Binance had not published December's funding files, so those rates came
from its public API. That run is not part of `result.json`.

## Limits

- **How it was chosen.** About 30 ideas were tested before this one, and it was kept because it did well, so expect less than the table shows.
  Its settings are round numbers and were not tuned, but daily prototypes with other settings had been seen for all years.
  2023 to 2026 is a second period, not an untouched one.
- **The fill model was chosen after seeing the plain market-order result,** because 0.65% a trade was eight times what
  one-minute candles showed. The replacement was fixed before its own result was seen.
- **Which coins are in the data.** All 682 coin perpetuals in the archive were screened. The manifest holds the 299 that
  were among the 40 most traded on any day, so a larger `universeSize` needs more data.
- **Repairs.** Binance's monthly files miss 26 to 28 February and 1 to 2 April 2022 for some coins; single-day files fill the gap.
  One impossible row is dropped (QNT, 20 September 2023) and 27 coin volumes are recomputed from USDT volume. TLM has no funding files.
- **Not modelled:** exchange failure, liquidation queues, maker orders, and Binance's own position limits.

## Files

| | |
| --- | --- |
| `Strategy/` | The plugin: ranking, risk rules and orders |
| `Prepare/` | Downloads and checks the data and writes the catalog |
| `Tests/` | 15 tests, nine of them run the strategy in the engine |
| `backtest.json`, `result.json` | The configuration and its result |
| `audit.py`, `compact.py` | The independent check, and the tool that shortens the result |

Written with Claude Code (Anthropic) under the direction of @bitnormie01: research, code, tests and this text. No code was taken from other
projects. A research example, not financial advice.
