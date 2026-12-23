# Compression-failure breakout

Original community strategy (JSON document, no C#). Long-only, spot-safe.

## Idea
Most breakouts are taken in any regime and then held until a stop decides.
This strategy does the opposite on both ends:

1. **Regime first.** A breakout is only armed out of compression: ADX(70)
   below 20 (no established trend) **and** Bollinger(100,2) width at least
   0.8 standard deviations below its own 500-bar mean (z-score < -0.8).
   The width z-score is the percentile substitute the node catalog offers:
   it says "narrower than usual for this instrument" without a hard-coded
   width that would break on another symbol or timeframe.
2. **Confirmation.** Close crosses above the 200-bar Donchian top
   (`excludeCurrent`, so the current bar can actually break it) while the
   VWAP slope over 25 bars is positive.
3. **Failure exit (the differentiator).** If, after entry, the close spends
   ten consecutive bars back below the channel midpoint (the top ratchets
   up to the breakout bar itself, so it cannot serve as the failure
   reference — an earlier version used the top and exited almost every
   trade within two bars, win rate 5.4%), the position is closed at
   market immediately. A breakout that cannot stay outside its channel
   has failed; waiting for the wider stop only pays more to learn the
   same thing. This rule lives in the "In position" phase, so it cannot
   count bars before entry.

## Market / timeframe
BTCUSDT, 1-minute bars as shipped (SIM catalog), with every period-like
quantity scaled x5 versus the first version — i.e. roughly 5-minute-
equivalent lookbacks (200-bar channel = 200 minutes) while execution is
still checked every minute. Why: at the original 1-minute scale the
rules were gross-positive but taker fees (0.1%/fill) turned them
negative; larger lookbacks mean larger moves per trade against the same
per-fill fee rate. A true computed-5m variant was also tested (see
history) and was positive but weaker. Warm-up: the width z-score needs
500 bars before the first possible entry.

## Entry / exit
- Entry: market buy on the bar close that satisfies all of the above.
- Stop: channel midpoint minus 0.5 x ATR(70), placed by `risk.exit`.
- Target: 2R. Trail: stop to breakeven after 1R.
- Time stop: 125 bars. Failure exit: as above, whichever comes first.

## Sizing / risk
- `riskPercent` 0.5% of balance per trade, capped at 10% of free balance
  notional (a near stop must not turn "0.5% risk" into the whole account).
- One open position maximum, 50-bar cooldown after a losing close,
  entries halted after a 1.5% realised daily loss (UTC day).

## Parameters
`channelPeriod` 200, `adxCap` 20, `widthZCap` -0.8, `riskPct` 0.5,
`stopAtrMult` 0.5. Indicator periods (Bollinger 100, width-z 500,
ADX/ATR 70, VWAP slope 25) are fixed in the graph at the x5 scale.

## Reproduce
Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.405.
Dataset: deterministic sample catalog, 20,000 synthetic 1-minute bars.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/abidkenzoe-compression-failure/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/abidkenzoe-compression-failure/backtest.json --output ./reports
```

Validator: `valid (0 warnings)`. Starting balances 1,000,000 USDT + 10 BTC
on the SIM cash venue; simulated venue default fees/fills (taker 0.1%).

## Result (2025-01-01 to 2025-01-14, 20,000 bars, `result.json`)
- Orders 109, positions 23 (22 closed, 1 open), win rate 77.3% (17W/5L),
  average duration 2h01m
- USDT PnL **+6,716.67 (+0.67%)**, fees 4,488.56, max drawdown
  1,443.77 (0.14%), Sharpe 8.77, profit factor 4.70, expectancy +308.30
- **Honest reading — read this before the numbers above.** The sample
  catalog is synthetic and strongly trending (fills span roughly
  51k -> 95k over the window); a long-only breakout rule is flattered by
  that drift, and 22 closed trades is a small sample. This is evidence
  the document runs, validates and survives its fee model at this
  scale — not evidence of a live edge.
- Fee sensitivity (same document, `feeModel` percent): half fees
  (0.05%) -> +8,209.48, PF 4.88; double fees (0.2%) -> +2,219.93,
  PF 1.74, win rate 54.5%. It survives 2x fees on this catalog, unlike
  the 1-minute-scale version.
- Parameter perturbation ±20% (one at a time): channel 160/240 ->
  +7,978.48 / +5,787.17; ADX cap 16/24 -> +5,433.56 / +6,393.96;
  width-z cap -0.64/-0.96 -> +5,091.21 / +3,861.90. All six cells
  positive, PF 1.99-5.11; no sign flip.

## Iteration history (documented, not hidden)
- v1 failure exit referenced the channel top -> win rate 5.4%,
  PnL -28,380.37. Midpoint reference -> 32.4%. Tightened selectivity
  at 1-minute scale (channel 40, ADX 20, width-z -0.8, cap 10%) ->
  11 positions, win 45.5%, PnL -397.28 after 2,201.80 fees
  (gross +1,804.52; fees were the dominant term). Its ±20%
  perturbations were mostly negative; the one positive cell (ADX 16,
  +330.11, 4 trades) was not adopted.
- v2 (pre-declared grid, all cells run and reported): true computed
  5m bars -> 9 positions, +1,105.84, PF 1.47 (but -697.55 at 2x fees);
  computed 15m -> 1 position, +1,957.79 (too few to mean anything);
  period scaling on 1m bars x3 -> 26 positions, +2,075.37, PF 1.52;
  x5 -> this result; x15 -> 17 positions, +9,153.56, PF 3.37.
  Selection rule declared before running: >=8 positions, PF and PnL
  above v1, no majority sign flip under ±20% perturbation, best PF
  wins — that is x5. Computed-bar aggregation from the 1m provider
  catalog worked in backtest, which is worth knowing on its own.
- Fade mode (fading a failed breakout) remains deferred: long-only
  cash spot cannot short the failure, and a dip-buy fade is a
  different strategy, not a tweak of this one.

## AI disclosure
Designed and drafted with AI assistance; every number reported is from
a run executed and checked by the author.
