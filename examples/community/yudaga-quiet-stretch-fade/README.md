# Quiet-regime stretch fade

A long-only BTC/USDT spot strategy (strategy document v2, no C#) that fades a
downside stretch **only while volatility is quiet and not expanding**. Most
mean-reversion rules buy every dip; this one refuses to fade a dip that arrives
with rising volatility, because that dip is more likely to be the start of a
move than noise around a mean.

**Read this first:** over the three years tested the rule lost a small amount
after fees (−172.47 USDT on 100,000 USDT, −0.17%). Before commissions it made
+873.89 USDT; the 0.1%-per-side fee on a 25%-of-balance position ate all of it
and a little more. Treat this as a reproducible experiment in
volatility-regime gating with explicit risk rules, not as a proven edge. The
parameters are round numbers, but I did check the signal frequency on this
same dataset before running the backtest, so the result is in-sample and
there is no holdout period. 21 trades is a small sample.

## Idea

Three conditions have to agree before the strategy will buy weakness:

1. **Stretch.** The hourly close sits at least 1.5 standard deviations below
   its 72-hour mean (`ind.zscore`, period 72). Price is statistically far
   from where it has been trading for three days.
2. **Quiet regime.** Hourly ATR(14) is under 0.55% of the close price, and the
   24-bar slope of ATR is not positive (`ind.atr`, `ind.math` for ATR/close,
   `ind.slope`). The market is calm and getting calmer, so a stretch is more
   likely to snap back than to keep going.
3. **Exhaustion.** The signal bar itself shows sellers failing: a bullish pin
   bar (lower wick at least half the range, body at most 40% of the range) or
   a bullish engulfing bar (`cond.pattern.pinBar`, `cond.pattern.engulfing`).

What separates this from a plain oversold bounce: the volatility gate is the
strategy, not a filter bolted on. In a loud market the same z-score reading
produces no trade at all.

## Rules

| | |
| --- | --- |
| Market | BTC/USDT spot on Binance, long only, no leverage, one position at a time |
| Candles | 1 hour, UTC, decisions on the bar close |
| Entry | Market buy when stretch + quiet regime + exhaustion all hold, the strategy is flat, the cooldown and daily-loss gates are open |
| Stop | 1.4 × ATR(14) below the signal close, resting at the venue (`risk.exit`, anchored to the computed stop level) |
| Target | 1.8R, where R is the entry-to-stop distance |
| Trail | Stop moves to breakeven after +1R, never loosens |
| Time stop | Closed at market after 48 hourly bars if neither stop nor target hit |
| Size | `riskPercent` 0.75% of balance to the stop, hard-capped at 25% of the free balance (`maxPercentOfBalance`). In this run the cap bound on every entry (estimated notional 24,796–25,000 USDT), so the effective risk per trade was roughly 0.2% of balance, not 0.75% |
| Cooldown | No new entry for 24 bars after a losing position closes (`risk.cooldown`) |
| Daily loss limit | No new entry once the UTC day's realised loss reaches 2% of the free balance (`risk.dailyLoss`) |
| Averaging / pyramiding | None. `onlyWhenFlat` is on; phases keep the entry conditions inactive while a position is open |

All thresholds are document parameters (`zPeriod`, `zEntry`,
`quietAtrRatio`, `stopAtrMult`, `targetR`, `riskPct`, `timeStopBars`), so a
reviewer can sweep them without editing the graph.

## Result (the run in `result.json`)

Engine commit `0cc833d`, .NET SDK 10.0.405, Binance BTCUSDT 1h spot candles
2023-01-01 to 2025-12-31 UTC (26,303 bars, one hour missing from the archive
itself), starting balance 100,000 USDT, maker/taker fee 0.1% each,
`barExecution: ohlcPath`, `probSlippage: 1` with `fillModelSeed: 7` (every
fill slipped adversely, deterministically), positions closed at the end.
All money figures are USDT.

| Figure | Value |
| --- | --- |
| Fills | 42 (21 entries, 21 exits) |
| Orders | 66 (entry + stop + target per trade) |
| Positions | 21 closed, 0 open; 8 winners, 13 losers, win rate 38.1% |
| Exits | 12 stop, 6 target, 3 time stop (market) |
| Final account value | 99,827.53260302 USDT |
| Realised PnL | −172.46739698 USDT (−0.17%) |
| Commissions | 1,046.35594558 USDT |
| Maximum drawdown | 861.87862457 USDT (0.86%) |
| Profit factor | 0.91 |
| Average duration | 14 h 40 m |

By entry year, realised PnL was −761.70 USDT in 2023 (9 trades), +183.36 USDT
in 2024 (4 trades) and +405.87 USDT in 2025 (8 trades). The gross edge before
fees (+873.89 USDT) is real in this sample but smaller than the fee bill;
anyone taking this further should start with the fee/notional relationship
(smaller cap, wider target, or maker entries), not with the signal.

## Reproduce

Run from the repository root. Needs Python 3 (standard library only) and
network access to Binance's public archive for the data step; no account or
API key. The data script downloads the 36 monthly archives (about 4 MB),
verifies each against the SHA-256 checksum Binance publishes beside it, and
writes the CSV the catalog import reads. Expected output:

```
candles: 26303, missing hours inside the range: 1
54f7d5bdf393d574cd521b5a8e5d51a5f89b039a4d31fe5052e3e0a7e0dd962d btcusdt-1h.csv
```

```sh
P=examples/community/yudaga-quiet-stretch-fade

python3 $P/prepare_data.py --out quiet-stretch-fade-data

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path quiet-stretch-fade-data/catalog --file quiet-stretch-fade-data/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path quiet-stretch-fade-data/catalog --file quiet-stretch-fade-data/btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate --document $P/strategy.json --catalog quiet-stretch-fade-data/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $P/backtest.json --output ./reports
```

Run the two catalog commands once; importing into a catalog that already
holds the candles is not needed for a rerun. Validation reports
`Quiet-regime stretch fade: valid (0 warnings)`. The backtest writes
`reports/yudaga-quiet-stretch-fade/result.json`; the submitted `result.json`
is that file from this exact configuration. I ran the backtest twice and the
currencies, trades, orders, fills, positions and equity-curve sections were
identical between runs (only the run timestamps and elapsed time differ).

**Data provenance.** Binance public archive, `data.binance.vision`, monthly
BTCUSDT 1h spot klines, January 2023–December 2025. Candles are stamped at
their close boundary (open time + 1 hour) because the engine treats a bar's
timestamp as the moment the bar is known. The instrument definition
(price increment 0.01, size increment 0.00001, 0.1% maker/taker fees) is
written by the same script. No market data is redistributed in this
directory; the script fetches it from the source and checks it.
