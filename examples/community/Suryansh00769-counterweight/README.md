# Counterweight

A long-only BTC/USDT spot experiment on four-hour bars. Can a market hold a
higher low while more BTC trades on down closes, then reverse that entire
volume deficit in one candle? The test asks for both a reversal in signed
volume and a close above the range. **The four-year replay lost 1.14% after
fees.** The later two years gave back the early gains.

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

The first trade illustrates the three tests at **2022-01-20 16:00 UTC**.

| Test | Observed |
| --- | --- |
| The newer six-bar low exceeds the older low. The signal low stays above both. | 41,138.56 → 41,548.00 → 41,900.05 USDT |
| The newer six bars have negative signed volume. Adding the signal bar turns the sum positive. | −5,831.93067 + 10,872.70214 = +5,040.77147 BTC |
| The signal closes above the newer six-bar high. | 43,308.69 > 42,559.13 USDT |

The graph delays the sign of the six-bar OBV change by one bar, then checks
the **seven**-bar change. Both sums therefore start from the same OBV reading.
A rolling six-bar sign flip alone could simply drop an old negative candle.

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

## Checks and limits

[Raw result](result.json) · 84 qualifying bars · 62 round trips · 124 fills ·
25 winners · 55 stop exits · 7 time exits · 0 open positions · 0 strategy faults.
Before fees the replay gained 9.22 USDT. Commissions of 123.36 USDT turned
that into a **114.14 USDT loss**. The largest single loss was 31.76 USDT.

| Run, starting fresh each time | Trades | Ending USDT | Max drawdown |
| --- | ---: | ---: | ---: |
| 2022–23 development | 27 | 10,108.83 | 1.56% |
| 2024–25 held out | 35 | 9,779.42 | 3.30% |
| 2022–25 continuous, submitted | 62 | 9,885.86 | 3.30% |
| Same, high first or low first | 62 | 9,885.86 | 3.30% |
| Same, doubled fees | 62 | 9,765.48 | 3.80% |
| Same, price conditions only | 164 | 9,797.37 | 5.16% |

**What did the volume test add?** Over four years it cut trades from 164
to 62 and fees from 297.08 to 123.36 USDT. Drawdown fell by 1.86 percentage
points. That benefit has a limit. In 2024–25 alone the price-only rule lost
132.91 USDT while Counterweight lost 220.58. Filtering reduced exposure to
trades but also missed profitable moves.

I compared entries and exits on 2022–23, then froze the rules before testing
2024–25. To repeat a row, change just one setting in a copy of
`backtest.json` and run the backtest command with that copy and a separate
output directory. For development set `end` to `2024-01-01T00:00:00Z`.
For the holdout set `start` to `2024-01-01T04:00:00Z`. For the path checks
set `venues[0].barExecution` to `highFirst` or `lowFirst`. For the cost check
add `"fees": {"mode":"custom","maker":0.002,"taker":0.002}` to the venue.
For the price-only comparison, copy `strategy.json`, remove the six nodes
from `obv` through `surplus` and their edges, then move `confirmed:c` and
`confirmed:d` to `confirmed:a` and `confirmed:b`. Point the copied config's
`payload.documentPath` at that document. All risk rules stay in place.

`Verify.cs` checks the submitted configuration only. It calculates signals,
sizing, the trailing stop and cash flows directly from the candles. It checks
every fill's time, side, quantity, price and fee, then compares
`reports/community-counterweight/result.json` with the submitted report,
ignoring only `runStarted`, `runFinished` and `elapsedSeconds`.
