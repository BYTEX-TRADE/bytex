# Einju-donchian-trend-atr

Long-only Donchian trend breakout strategy for BTCUSDT on the SIM venue,
1-minute bars, expressed as a Bytex strategy document (v2).

## Idea

A raw 1-minute breakout is mostly noise, so entries must pass three trend
filters before any order is placed, position size is risk-based rather
than fixed, winners are trailed with ATR instead of a fixed target, and a
cooldown after each exit stops the strategy from re-entering the same chop.

## Entry

All of the following must hold:

- Close crosses above the Donchian-50 upper band.
- Price is above a rising EMA200 (slope measured over 10 bars).
- ADX(14) > 25 with +DI > -DI.
- At least 60 bars since the last exit (cooldown).
- Only when flat (`onlyWhenFlat`).

## Exit

- Initial stop at 3x ATR.
- No fixed take-profit target.
- Trailing stop at 3.5x ATR once the trade is up 1R.
- Trend-break exit when price crosses below the Donchian-10 lower band.

## Sizing

`riskPercent` 0.25% per trade, capped at 5% of equity. Note what the
0.25% is measured against: the sizing stop wired into `act.order` is
`donchian:middle` (the Donchian-50 midline), not the 3x ATR protective
stop placed by `risk.exit`. The engine sizes the position so that a
move from entry to the Donchian midline costs 0.25% of equity, so the
actual loss if the 3x ATR stop is hit can be larger or smaller than
0.25% depending on which stop is farther away; the 5% of equity cap
bounds the position either way.

## Data and reproduction

Synthetic catalog generated with `write-sample-catalog`: 5,000 one-minute
bars from 2025-01-01T00:01Z to 2025-01-04T11:20Z. The generator has no
seed option; the seed is fixed at 7 and the starting price at 50,000 in
`examples/Bytex.Examples/TestData.cs` (`RandomWalkBars` defaults).
Starting balance 100,000 USDT, fee 0.1% (see `backtest.json`).

Reproduce from the repository root (repo commit
861579d4de8e525087ecb58f7569b8584a2b1ac3, .NET SDK 10.0.100). These are
the commands that produced the figures below:

```bash
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Einju-donchian-trend-atr/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Einju-donchian-trend-atr/backtest.json --output ./reports
```

The catalog command writes `bx-market:v2/SIM/BTCUSDT` and 5,000 bars of
`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider` into `./catalog`.
Validation reports the strategy as valid with 0 warnings (instrument and
data checks are skipped because no `--catalog` is supplied). The
backtest writes `reports/einju-donchian-trend-atr/result.json`; the
`result.json` in this folder is that file.

To repeat the 20,000-bar sanity run (2025-01-01T00:01Z to
2025-01-14T21:20Z, ending balance 99,953.97 USDT, PnL -46.03 USDT, fees
751.37 USDT), delete the 5,000-bar catalog first, regenerate it with
20,000 bars, and run the backtest against a copy of `backtest.json` with
`runId` changed to `einju-20k-sanity`:

```bash
sed 's/einju-donchian-trend-atr/einju-20k-sanity/' examples/community/Einju-donchian-trend-atr/backtest.json > examples/community/Einju-donchian-trend-atr/backtest-20k.json
rm -rf ./catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Einju-donchian-trend-atr/backtest-20k.json --output ./reports
```

(If the 5,000-bar catalog is left in place, the engine reports 25,000
elements instead of 20,000; the figures above are the same either way,
verified by rerunning both sequences.)

## Results (5,000 bars, seed 7)

| Metric | Value |
| --- | --- |
| Orders | 38 |
| Fills | 30 |
| Positions | 15 |
| Win rate | 60% |
| Starting balance | 100,000 USDT |
| Ending balance | 100,050.35 USDT |
| PnL | +50.35 USDT |
| Fees | 150.33 USDT |
| Max drawdown | 135.69 USDT |
| Profit factor | 1.31 |

Full machine-readable output: `result.json` in this folder.

## Honest notes

- The data is a synthetic random walk, so this result is not evidence of
  a real edge; it only shows the document runs end to end as intended.
- Fees (150.33 USDT) are about 3x the PnL. On real 1-minute data this
  fee load would likely erase the result.
- A 20,000-bar sanity run of the same parameters ended at -46.03 USDT.
- Parameters were iterated in-sample (first version: -1,244.98 USDT with
  1,352.99 USDT of fees, fixed by sizing and lookback changes), so treat
  the headline number as in-sample, not out-of-sample.
- AI disclosure: this strategy and README were prepared with AI
  assistance (Muse), then built, validated, and backtested for real
  before submission.
