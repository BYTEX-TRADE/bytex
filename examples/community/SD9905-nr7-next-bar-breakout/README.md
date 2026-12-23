# NR7 next-bar breakout

A long-only breakout strategy for BTCUSDT spot on 4-hour bars, built on the classic "NR7" idea
(Toby Crabel): a bar whose high-low range is the narrowest of the last seven bars marks a
volatility contraction, and the move that follows a contraction is often directional.

## Idea

When the previous 4-hour bar was an NR7 bar and the current bar closes above that NR7 bar's high,
the contraction has resolved upward, so the strategy buys at the close. The setup is only valid for
the bar right after the NR7 bar; if that bar does not close above the NR7 high, nothing happens and
the strategy waits for the next NR7 bar.

## Rules

| Item | Value |
| --- | --- |
| Market | `bx-market:v2/BINANCE/BTCUSDT` (spot, long only) |
| Bars | 4-hour, last price, `bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider` |
| NR7 test | The previous bar's range (high - low) is less than or equal to the range of each of the six bars before it. Ranges are computed with `level.prevBar` (`back` 1 to 7) and `ind.math` (subtract); the six comparisons are `cond.compare` (`lte`), combined with two `cond.all` nodes. |
| Entry | The NR7 test holds for the previous bar **and** the current bar closes above the previous bar's high. Market buy at the bar close, only when flat (`onlyWhenFlat`). |
| Stop | `risk.exit` stop anchored at the NR7 bar's low, offset 1 x ATR(14) below it (`stopAtr`). |
| Target | 2R (`targetR`), a resting limit sell. |
| Time stop | Close at market after 30 bars (5 days) in the position. |
| Sizing | `riskPercent` 1 % of the balance (`riskPct`), measured to the NR7 low that is wired into the order's `stop` input. On this cash account the resulting size is close to the whole balance, because the stop is near the entry. |
| Risk | One position at a time; every position carries a stop, a target and a time stop. |

All parameters are the defaults written in `strategy.json`. None of them was tuned on the data below.

## Data

Binance public spot klines, BTCUSDT, 4-hour, every month of 2025 (2,190 bars, 2025-01-01 00:00 to
2025-12-31 20:00 UTC open times). Source: `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`.
`fetch-data.sh` downloads the twelve archives and checks each one against the SHA-256 Binance publishes
next to it. The joined CSV has SHA-256
`200381b33eda5897098b2a4b736469cc6ad3dc6cfa5eefafb5a7826474b0036c`.

Since 2025 Binance publishes spot kline timestamps in **microseconds**, so the import uses
`--timestamp-format unix_us` (with `unix_ms` the timestamps would be read as dates far in the future).

## Reproduce

Engine commit `a0e400c` (upstream `main`), .NET SDK 10.0.405, from the repository root.

```sh
S=examples/community/SD9905-nr7-next-bar-breakout
bash $S/fetch-data.sh
dotnet run --project src/Bytex.Cli -- documents validate --document $S/strategy.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path $S/catalog --file $S/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path $S/catalog --file $S/btcusdt-4h-2025.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_us --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
dotnet run --project src/Bytex.Cli -- catalog check --path $S/catalog
dotnet run --project src/Bytex.Cli -- documents validate --document $S/strategy.json --catalog $S/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $S/backtest.json --output ./reports
```

`instrument.json` describes the spot pair with 2-decimal prices, 5-decimal sizes and the 0.1 % maker and
taker fee. The backtest uses the simulated BINANCE venue with those fees and the default fill model
(`simulation`: `bookDepth`, `partialFills`). There is no random seed; running it twice gives identical
results apart from the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds`.

## Result (committed in `result.json`)

All amounts are USDT.

| Figure | Value |
| --- | --- |
| Orders / fills | 189 / 119 |
| Positions | 60 (59 closed, 1 still open at the end of the data) |
| Winners / losers (closed) | 24 / 35 (win rate 40.7 %) |
| Starting balance | 100,000.00 |
| Total P&L | -2,844.63 (-2.84 %) |
| Realized / unrealized P&L | -2,562.37 / -282.26 |
| Fees paid | 9,341.91 |
| Maximum drawdown | 18,422.93 (18.01 %) |
| Profit factor | 0.96 |
| Sharpe / Sortino | -0.07 / -0.11 |

How the 59 closed positions ended: 32 by the protective stop, 18 at the 2R target, 9 by the time stop.

Note on `endingBalance`: the USDT `endingBalance` in `result.json` is 390.86 because the last position
(1.10401 BTC) was still open, so almost all of the cash was held as BTC. The account result is the
total P&L of -2,844.63, not the USDT cash balance.

**The strategy lost money over 2025.** Fees (9,341.91) are larger than the loss, so before costs the
trades were slightly positive, but with 0.1 % taker fees and position sizes close to the whole balance
the idea does not survive costs on this data. This entry publishes the numbers as they came out and
makes no claim of profit.

## Checks done

- `documents validate`: valid, 0 warnings, both without and with `--catalog`.
- `catalog check`: nothing to report.
- Independent check of the entries: recomputing the NR7 and breakout rule from the raw CSV in Python
  gives 92 signal bars. All 60 entries in `positions.csv` fall on a signal bar, and every signal bar
  that happened while the strategy was flat produced an entry.
- The backtest was run three times (twice with absolute paths, once with the relative paths above);
  `result.json` was identical every time apart from the wall-clock fields.
