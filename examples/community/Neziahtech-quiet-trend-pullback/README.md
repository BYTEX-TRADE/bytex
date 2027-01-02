# Quiet trend pullback

A long-only JSON strategy document (Engine format v2) that refuses to chase.
It only buys a pullback inside an already-established uptrend, after momentum
shows the pullback is ending. The idea is to pay for trend quality and a
nearby invalidation level, not for excitement.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (simulated venue, spot cash account)
- Input: 1-minute bars, last price, provider source
- Direction: long only, one position at a time (`onlyWhenFlat`, entry phase
  is inactive while a position is open)

## Entry — all of these on the same bar close

Trend regime:

1. EMA21 above EMA55.
2. ADX(14) at least 30 — the trend is strong, not just present.
3. +DI above −DI — the strong trend points up.

Pullback quality:

4. Close is less than 0.5% above the EMA21 — price came back to the trend
   line instead of running away from it. Extended entries are skipped.
5. RSI(14) is above 42 and below 60 — momentum is recovering but not
   overheated.

Trigger:

6. The close crosses back above the EMA9 on a completed bar
   (`confirm: barClose`), so an intra-bar spike that reverses never fires.

## Exit and risk rules

- Position sizing: `riskPercent` 0.5% of balance per trade, with a hard
  ceiling of 10% of free balance as estimated notional.
- Stop: EMA21 minus 2.5 × ATR(14), placed as a resting stop by `risk.exit`.
  The same level is wired into the entry order so sizing uses the real stop
  distance.
- Target: 1.8R.
- Trail: stop moves to breakeven after 1R.
- Time stop: 240 bars. A pullback that has not worked in four hours of
  minute bars is closed instead of being held on hope.
- No averaging down, no second entry while a position is open, no leverage.

Parameters (`adxMin`, `maxDistancePct`, `rsiMax`, `atrMult`, `riskPct`) are
declared in the document so a reviewer can sweep them; the submitted result
uses the defaults above with no overrides.

## Data

Synthetic, generated locally by the Engine's own example generator — no
download and no subscription needed:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

That writes the SIM BTCUSDT instrument and 20,000 deterministic random-walk
minute bars (seed 7, start price 50,000 USDT, from 2025-01-01T00:01:00Z).
Fees are the sample instrument's 0.1% maker / 0.1% taker. Starting balance:
100,000 USDT, no BTC. This is a reproducibility check on synthetic data, not
evidence of performance on a real venue.

## Reproduce

From the repository root, at Engine commit `3019939`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Neziahtech-quiet-trend-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Neziahtech-quiet-trend-pullback/backtest.json --output ./reports
```

Validation result: `Quiet trend pullback: valid (0 warnings)`.

## Result (`result.json`, USDT)

| Figure | Value |
| --- | ---: |
| Period | 2025-01-01T00:01:00Z → 2025-01-14T21:20:00Z (20,000 bars) |
| Orders | 133 |
| Positions | 44 closed, 0 open (28 winners, 16 losers, 63.6% win rate) |
| Starting balance | 100,000.00 |
| Ending balance | 101,008.69216909 |
| Realized P&L | +1,008.69216909 (+1.01%) |
| Commissions | 885.85627163 |
| Max drawdown | 163.06935015 (0.16%) |
| Profit factor | 2.34 |
| Expectancy per position | 22.92 |
| Average duration | 1h 28m 52s |

Rerunning the same config reproduces every figure exactly (only the run
timestamps and elapsed seconds in `result.json` differ).

## Honest limits

- The data is a seeded random walk with a slight upward drift, so the
  positive result mostly proves the document runs, sizes, stops and repeats
  as written. It does not prove an edge on BTCUSDT or any live venue.
- Minute-bar fills are simulated; real spreads, queue position and partial
  fills will differ.
- The strategy is long-only and will sit out downtrends by design.
