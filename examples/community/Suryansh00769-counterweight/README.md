# Counterweight

A long-only BTC/USDT spot experiment on four-hour bars. Can a market hold a
higher low while more BTC trades on down closes, then reverse that entire
volume deficit in one candle? The test asks for both a reversal in signed
volume and a close above both the prior range and the 42-bar simple moving
average. The revised strategy gained **1.31% after fees in 2022–25** and
lost **1.29% on the separate January–November 2026 replay**.

## Try it

From the repository root with the .NET 10 SDK. Tested with 10.0.405 on
[engine 0cc833d](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8).
The strategy is a v2 JSON document. The two file-based C# utilities prepare
data and check results. Neither is a strategy plugin.

```sh
dotnet run --file examples/community/Suryansh00769-counterweight/Prepare.cs
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Suryansh00769-counterweight/strategy.json --catalog ./catalog-counterweight
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Suryansh00769-counterweight/backtest.json --output ./reports
dotnet run --file examples/community/Suryansh00769-counterweight/Verify.cs
```

Run the first command once. It downloads 48 public [Binance spot monthly
archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/4h/)
from January 2022 through December 2025. Offline, place the same ZIPs in
`reports/counterweight-zips/` first. It refuses to append to an existing catalog.
The 8,766 candles are consecutive. Each receives the UTC end of its four-hour
interval so the strategy cannot see the close at the open. Input SHA-256 before
instrument rounding, over UTF-8 rows of `end_ms,open,high,low,close,volume`
with LF and no header, is
`8F0C8D0AAA3C8880DCF60F1ABBC26D9F6E0132F49DDF7C9DE0182D021F3BA6FC`.

## One signal, worked by hand

At each close, compare the six **preceding** candles with the six before
them. Both windows exclude the signal bar. Sign each candle's BTC volume by
its close versus the previous close, assigning zero to ties. This is an
on-balance volume (OBV) change, only a proxy for buying and selling.

The first trade illustrates the entry tests at **2022-01-20 16:00 UTC**.

| Test | Observed |
| --- | --- |
| The newer six-bar low exceeds the older low. The signal low stays above both. | 41,138.56 → 41,548.00 → 41,900.05 USDT |
| The newer six bars have negative signed volume. Adding the signal bar turns the sum positive. | −5,831.93067 + 10,872.70214 = +5,040.77147 BTC |
| The signal closes above the newer six-bar high. | 43,308.69 > 42,559.13 USDT |
| The signal closes above the mean of the last 42 closes, including its own. | 43,308.69 > 42,513.49 USDT |

The graph delays the sign of the six-bar OBV change by one bar, then checks
the **seven**-bar change. Both sums therefore start from the same OBV reading.
A rolling six-bar sign flip alone could simply drop an old negative candle.
The moving average spans seven days. It filters short-term breakouts when
price is still below its recent average. The strategy waits for all 42 closes.

## Risk and execution

- Wait for Wilder ATR(14) and enter by market order only when flat. After
  any exit, the cooldown blocks six evaluations from the first observed close
  event. One position at a time, no leverage or averaging down.
- Let `H` be the signal high, `L` the newer six-bar low and `B` free USDT.
  Round `min(0.003 × B / (H − L), 0.15 × B / H)` down to six BTC decimals.
  Using the high budgets for an adverse fill. The first order sized from
  43,456.00 bought 0.015723 BTC at 43,382.34. Fees and gaps can exceed the
  0.30% planned price risk.
- Place a stop at `L`. Once a close gains one initial fill-to-stop distance,
  trail two ATR below the close, tightening only. Exit after 42 bars (seven
  days) at the latest. No fixed target.
- Start with 10,000 USDT on SIM using the repository's `TestData.BtcUsdt()`
  instrument. Maker and taker fees are 0.10% per fill. Seed 42, no parameter
  overrides, zero latency and no random slippage. The engine visits the
  extreme nearer the open first. A market buy at bar close fills halfway
  toward the high, a timed sale halfway toward the low. The default 10%
  bar-volume cap never bound a fill. OHLC cannot resolve
  real order-book depth or the true path inside the candle.

## Comparison with the original rules

I compared exit timing, maximum breakout extension, and two moving-average
lookbacks on 2022–25. I picked the 42-bar filter for its higher net return
and lower drawdown than the original, then tested it on January–November
2026 without further adjustments. Both versions use the same fees, sizing
and exit rules. Each row starts with 10,000 USDT.

| Replay | Rules | Closed trades | Net P&L | Max drawdown |
| --- | --- | ---: | ---: | ---: |
| 2022–25 | Original | 62 | −114.14 USDT | 3.30% |
| 2022–25 | Revised | 50 | +131.12 USDT | 2.51% |
| Jan–Nov 2026 | Original | 14 | −154.89 USDT | 1.69% |
| Jan–Nov 2026 | Revised | 12 | −128.76 USDT | 1.56% |

The filter reduced turnover and losses in 2026, with only 12 revised trades
in that period. The 2026 results leave profitability after costs unproven.

The [submitted raw result](result.json) covers 2022–25. It records 100 fills,
95.97 USDT in fees, and a final balance of 10,131.12 USDT. There were no open
positions, rejected orders, or strategy faults at the end. The independent
verifier matched 69 setups and every fill's time, side, quantity, price and
fee. It also compares the replay to the submitted report, ignoring only
`runStarted`, `runFinished` and `elapsedSeconds`.

For the separate 2026 check, run the preparation command above with
`-- --holdout`. It writes `./catalog-counterweight-holdout` with 2,004 bars.
The same canonical input format has SHA-256
`37282F62750A2F176FF9F58B741B19FAE23B37E6FAB2F6AC90D8B0657B20BDFB`.
In a copy of `backtest.json`, use that catalog path and set `start` to
`2026-01-01T04:00:00Z` and `end` to `2026-12-01T00:00:00Z`. Run the same
backtest command with a separate output directory. For the original rules,
point the copied config at `strategy.json` from commit `37fc2ba`.
