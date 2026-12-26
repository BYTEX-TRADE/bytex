# ATR-band mean reversion with volatility gate

Long-only BTCUSDT mean reversion as a version 2 strategy document
(`strategy.json`). Original entry for the community strategy track.

## Idea

Price stretched far below its own trend mean tends to snap back — but only
in ordinary volatility. In a panic regime the stretch keeps stretching; in a
dead regime there is no snap to harvest. So the entry needs both:

1. **Stretch:** close < EMA(50) − 3 × ATR(14) on 1-minute bars.
2. **Volatility gate:** ATR(14) between 0.1% and 1.0% of price. Below the
   floor the market is asleep; above the ceiling it is trending/panicking
   and mean reversion is the wrong trade.

## Rules

- **Market / timeframe:** BTCUSDT (SIM venue in the sample config), 1-minute
  last-price bars.
- **Entry:** market buy when both conditions above hold at a bar close,
  only when flat (one position at a time, no averaging down).
- **Sizing:** 5% of free quote balance per trade.
- **Stop:** 2 × ATR(14) below the fill.
- **Target:** 1.5R — the distance back to the EMA at entry
  (3 ATR of stretch ÷ 2 ATR of stop), so the target is the mean itself,
  not an arbitrary percent.
- **Time stop:** 480 bars. If the snap has not happened by then,
  the thesis is stale; exit and wait for a fresh stretch.
- **Parameters** (`emaPeriod`, `atrPeriod`, `bandMultiple`, `stopMultiple`,
  `targetR`, `sizePercent`) are document parameters and can be swept with
  `parameterOverrides` in the backtest config.

## Reproduce

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
(22 Dec 2026), .NET SDK 10.0.405, Ubuntu 24.04 x86_64.

Validate the document (same validator as CI):

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/itsmesamayah-atr-band-reversion/strategy.json
```

Backtest: generate the sample catalog (20,000 synthetic 1-minute
SIM/BTCUSDT bars, the engine's own generator), then from this directory:

```sh
dotnet run --project ../../examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

```sh
dotnet run --project ../../src/Bytex.Cli -- backtest \
  --config ./backtest.json --output ./reports
```

`backtest.json` starts from 1,000,000 USDT + 10 BTC on the SIM cash venue,
no parameter overrides, document defaults as above. The engine writes
`reports/atr-band-reversion-sample/result.json`; the submitted
`result.json` is that file. Reviewer check figures from that run
(20,000 bars, 2025-01-01 to 2025-01-14): 60 orders, 20 positions
(9 winners / 11 losers, 45.0% win rate), final USDT balance
998,679.79 (pnl -1,320.21 USDT, -0.13%), max drawdown 1,527.27 USDT,
fees 2,000.41 USDT. A small loss on synthetic random-walk data —
reproducibility, not profit, is the claim. Generated/sample
data results say nothing about live performance; this is a mechanics
demonstration, not investment advice.

## Disclosure

Built with AI assistance (strategy design, document authoring and this
README); the document was validated and the backtest actually run by the
submitter before filing, per hackathon rules.
