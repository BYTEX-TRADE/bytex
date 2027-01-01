# Anomaly-filtered oversold snapback

Community strategy for the DoraHacks **Bytex Open-Source Trading Engine Hackathon** (Community strategy track), by [@akhmedov33](https://github.com/akhmedov33).

## Idea

Mean-reversion entries fail in two situations that look alike on a price chart:

1. the dip is part of a real trend, so price keeps falling after the "snapback" entry;
2. the dip comes with an abnormal burst of volume, the kind of print a liquidation cascade, a stop run or a manipulated spike leaves behind. In fraud work such outliers are treated as suspicious until proven otherwise, and the same caution applies here: do not buy into a bar whose volume is far outside its recent norm.

So this strategy waits for an oversold dip below the lower Bollinger band, buys only when price closes back **above** the lower band (the snapback has started), and refuses the entry when either warning sign is present: a strong trend (ADX) or anomalous volume on the entry bar (volume z-score).

## Market and timeframe

- Instrument: `SIM/BTCUSDT` in the submitted document (change the `marketKey` to retarget it)
- Input: 1-minute bars, evaluated on bar close
- Direction: long only, one position at a time (`onlyWhenFlat`)

## Entry

**Arming (setup).** On a bar close where both hold, a latch is set:

1. close is below the lower Bollinger band (20, 2.0);
2. RSI(14) is at or below 35.

**Trigger.** A later bar (or the same bar) where **all** of these hold:

3. the close crosses back above the lower Bollinger band;
4. **volume anomaly filter:** the z-score of bar volume over the last 50 bars is at or below 2.5, so entries on abnormal volume bursts are skipped;
5. **range filter:** ADX(14) is at or below 25, so entries during strong trends are skipped;
6. **cooldown:** at least 20 bars have passed since the last closed position.

The latch resets when the scan phase is entered again, i.e. after the previous position closes.

## Exit and risk

- **Position size:** 0.5% of the balance at risk, measured from the close to a stop 4 × ATR(14) below it, and capped at 25% of the balance (`maxPercentOfBalance`).
- **Stop:** 4 × ATR(14) below the fill price.
- **Target:** 2R (twice the entry-to-stop distance).
- **Time stop:** close the position after 240 bars (4 hours) if neither stop nor target was hit.
- **Cooldown:** 20 bars after every closed position.

The stop is wide on purpose. On 1-minute bars a tight stop sits inside the noise, and the round-trip fee (0.1% taker on entry, 0.1% on exit) is then larger than the typical move to the target. With a 1.5 × ATR stop and the middle band as target, 45 of 47 trades lost money after fees. The variants tried are listed below.

All thresholds are document parameters (`bbPeriod`, `bbK`, `rsiCeil`, `volCeiling`, `adxCeil`, `atrMult`, `riskPct`), so a reviewer can change them without editing the graph.

## Files

| File | Contents |
| --- | --- |
| `strategy.json` | The strategy document (schema 2.0) |
| `backtest.json` | Backtest configuration: SIM cash account, 100,000 USDT, sample catalog at `./catalog` |
| `result.json` | The engine's own result from the run below |
| `README.md` | This file |

## Reproduce

Engine commit `3019939` (main, 31 Dec 2026), .NET SDK 10.0.405, Debian 13 x86_64. The data is the engine's deterministic synthetic sample catalog (seeded random walk, default seed), **not real market data**. The figures show that the document validates, trades and follows its risk rules; they are not a claim about live profitability.

From the repository root, with this directory at `examples/community/akhmedov33-anomaly-filtered-snapback/`:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/akhmedov33-anomaly-filtered-snapback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/akhmedov33-anomaly-filtered-snapback/backtest.json \
  --output ./reports
```

The engine writes `reports/anomaly-filtered-snapback/result.json`. Running it twice gives identical trading results; only the wall-clock fields `runStarted`, `runFinished` and `elapsedSeconds` differ.

Dataset identity (SHA-256 of the generated catalog files):

```
360b9bab76d6ee772094f9de76ee802e5f94c6b0740561af6c1cfc764d760b93  catalog/bars/.../segments/8bf5b6db5b4343c2984a011daf1072a3.parquet
1d4b4f5dafe723815636910e2d58d2a4ecf190202a6da5ec6fd05d2db03e66f0  catalog/bars/.../commits/46034763e3ea455ea6064fd1a2690a6c.json
1609235db73fe2f6091842c8ee0a6834e39d9e16f8c3a51e27835f711cb1fe3a  catalog/instruments/bx-market%3Av2%2FSIM%2FBTCUSDT.json
```

## Result (synthetic 20,000 one-minute bars, 2025-01-01 00:01 to 2025-01-14 21:20 UTC)

Validation: `Anomaly-filtered oversold snapback: valid (0 warnings)`, also with `--catalog ./catalog`.

| Figure | Value |
| --- | --- |
| Orders | 242 |
| Positions | 77 (76 closed, 1 open at the end) |
| Win rate | 50.0% (38 winners, 38 losers) |
| Exits | 34 stop, 31 target, 11 time stop (reported as `market`), 1 still open |
| Total PnL | +3,129.47 USDT (+3.13%): realized +3,031.29, unrealized +98.18 |
| Fees | 3,889.21 USDT |
| Max drawdown | 786.40 USDT (0.79%) |
| Profit factor | 1.56 |
| Ending balances | 77,255.38 USDT + 0.273335 BTC (open position) |

Typical position notional is about 25,450 USDT (median), and the median loss on a stopped trade is about 188 USDT, well under the 500 USDT that 0.5% of the starting balance would allow. The 25% notional cap is what bounds the size, because a 4 × ATR stop is narrow in percent.

## Variants tried (same data, same engine)

| Variant | Positions | PnL (USDT) | Profit factor | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Stop 1.5 ATR, target middle band, time stop 90 (first draft) | 47 | -2,823.03 | 0.00 | 2.83% |
| Stop 3 ATR, target 2R, time stop 90 | 102 | -166.01 | 0.96 | 0.96% |
| Stop 4 ATR, target 2R, time stop 90 | 92 | +321.32 | 1.05 | 0.88% |
| **Stop 4 ATR, target 2R, time stop 240 (submitted)** | 77 | **+3,129.47** | **1.56** | **0.79%** |
| Submitted, volume ceiling 1.5 | 76 | +2,714.88 | 1.47 | 0.79% |
| Submitted, volume ceiling 1.0 | 73 | +2,315.08 | 1.42 | 0.82% |
| Submitted, volume filter off (ceiling 6) | 77 | +3,129.47 | 1.56 | 0.79% |
| Submitted, ADX ceiling 20 | 56 | +2,817.51 | 1.73 | 0.85% |
| Submitted, ADX filter off (ceiling 50) | 81 | +3,804.33 | 1.70 | 0.93% |

Honest reading: on this synthetic random walk the volume filter at 2.5 blocks no entry, because the generated volume (uniform between 1 and 11) almost never reaches a z-score of 2.5 at an entry bar. Tightening it to 1.5 or 1.0 removes 1 to 4 trades. The filter is kept as a safety rule for real markets, where volume bursts do happen, but this backtest does not show that it helps. The ADX filter removes 4 trades here and lowers PnL slightly while also lowering drawdown. Neither filter was tuned to the result.

## AI disclosure

The strategy document, this README and the backtest configuration were drafted with AI assistance. Every command above was run locally, and every figure comes from the engine output of those runs.
