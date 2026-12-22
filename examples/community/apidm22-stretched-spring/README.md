# Stretched spring — latched regression-stretch mean reversion (BTCUSDT 1h)

Long-only hourly BTC strategy document (Engine v2 JSON, no C#). It buys
statistical overshoot below a regression line only when the market is ranging
rather than trending down, and only after buyers actually show up.

## Idea

A plain "buy the dip below the trend line" rule keeps catching knives in a
clean downtrend, and requiring every condition on the same bar almost never
fires (my first version, all gates on one bar, produced **0 trades** in
4,499 bars). So the setup and the trigger are separated:

1. **Setup (latched).** Price is stretched below its 48-bar linear-regression
   line: the z-score (96-bar) of the percent distance from the line is below
   −1.5, **and** the regression R² is below 0.35 — the line explains little,
   so this is a range with an overshoot, not a clean downtrend. That latches
   the setup (`flow.latch`).
2. **Latch reset.** The setup expires if the stretch reverts above −0.5σ
   (the spring already sprang without us) or a clean trend forms
   (R² above 0.7).
3. **Trigger.** While latched, enter on rejection confirmation — a bullish
   engulfing bar or a bullish pin bar — with MFI(14) above 25 and rising
   (3-bar slope > 0). A weaker trigger (close reclaiming the previous bar's
   high) was tested as a negative control and lost money (−4.41% over the
   last 4,499 bars, 13 positions, 15.4% win rate), so it is not used.
4. **Risk.** Market buy, `riskPercent` sizing at 0.5% of balance measured
   against a stop under the 48-bar range low minus 0.5×ATR(14); 2R target;
   trail to breakeven after 1R; 72-bar (3-day) time stop; 12-bar cooldown
   after any close; one position at a time (`onlyWhenFlat`, entry/manage
   phases). All thresholds are document parameters — see `strategy.json`.

Market/timeframe: BTCUSDT spot, 1-hour bars, evaluated at bar close.

## Data

Real market data, not synthetic: OKX public `history-candles`, BTC-USDT, 1H,
confirmed candles only, 17,520 bars from 2024-12-22T13:00Z to
2026-12-22T12:00Z (BTC fell from 96,987.9 to 45,225.6 USDT over the window,
about −53% buy-and-hold). The bars are imported under the `SIM` venue so the
backtest uses the sample instrument's fees (0.1% maker/taker) and simulated
fills; no account, credentials or orders are involved.

`fetch-data.py` (Python 3, standard library only) reproduces the exact
window with no API key. The CSV used for the submitted result has
SHA-256 `97209af1ab0e45b7b80da09ce1ebc0c81c5b13a2e39ea7eafe854a7a04dc695e`.

## Reproduce

From the repository root (Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405):

```sh
python3 examples/community/apidm22-stretched-spring/fetch-data.py btcusdt-1h.csv
sha256sum btcusdt-1h.csv   # 97209af1...dc695e
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file ./btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/apidm22-stretched-spring/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/apidm22-stretched-spring/backtest.json --output ./reports
```

(The `write-sample-catalog` step only creates the `SIM` BTCUSDT instrument
definition; its 10 synthetic minute bars are a different candle series and
are not read by this backtest.)

## Result (`result.json`, starting balance 100,000 USDT)

| Figure | Value |
| --- | ---: |
| Period | 2024-12-22T13:00Z → 2026-12-22T12:00Z (17,520 bars) |
| Orders / positions | 54 / 18 closed, 0 open |
| Win rate | 61.1% (11 winners, 7 losers) |
| Final account value | 109,702.36 USDT (**+9.70%**) |
| Fees paid | 1,736.18 USDT |
| Max drawdown | 2,739.90 USDT (2.64%) |
| Sharpe / Sortino | 1.23 / 2.53 |
| Profit factor | 2.95 |
| Expectancy | +539.02 USDT per position |
| Avg winner / avg loser | +1,335.09 / −711.94 USDT |
| Exit reasons | 11 target, 7 stop |
| Avg duration | 22.1 hours |

Split by entry year: 2025 — 14 positions, +8,987.70 USDT, 9 wins;
2026 — 4 positions, +714.66 USDT, 2 wins. Most of the edge so far is in
2025; the 2026 sample is small.

## Sensitivity (parameter overrides, same data/config)

The defaults were not picked as the best row — `r2Cap 0.5` scores higher and
is reported, not adopted.

| Override | Positions | Win % | PnL % | Max DD % | Sharpe | PF |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| defaults | 18 | 61.1 | +9.70 | 2.64 | 1.23 | 2.95 |
| `zEntry −1.8` | 15 | 60.0 | +7.98 | 2.64 | 1.12 | 2.94 |
| `zEntry −1.2` | 24 | 58.3 | +9.89 | 3.51 | 1.17 | 2.47 |
| `r2Cap 0.25` | 17 | 58.8 | +8.56 | 2.64 | 1.12 | 2.72 |
| `r2Cap 0.5` | 21 | 61.9 | +11.72 | 2.64 | 1.43 | 3.30 |
| `zPeriod 48` | 17 | 47.1 | +3.34 | 2.64 | 0.50 | 1.51 |
| `zPeriod 144` | 18 | 55.6 | +7.00 | 2.64 | 0.92 | 2.19 |
| `linregPeriod 36` | 11 | 45.5 | +2.39 | 3.61 | 0.41 | 1.60 |
| `linregPeriod 72` | 29 | 34.5 | +0.09 | 4.91 | 0.02 | 1.01 |
| `riskPct 0.25` | 18 | 61.1 | +4.71 | 1.35 | 1.20 | 2.88 |
| `riskPct 1.0` | 18 | 61.1 | +18.92 | 5.19 | 1.31 | 3.14 |

Honest weak points: only 18 positions in two years, so every statistic has
wide error bars; the edge is sensitive to `linregPeriod` (72 bars ≈ flat);
fees are material (1,736 USDT against 9,702 USDT PnL); fills are simulated
on hourly bars, so intra-bar stop/target ordering follows the engine's bar
path model, not real ticks. This is a research entry, not investment advice.

AI assistance was used to write and test this submission; all figures above
are from the engine runs described here.
