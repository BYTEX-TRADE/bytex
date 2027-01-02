# Squeeze-gated Donchian breakout (BTC, 1h)

Long-only JSON strategy document. The idea: most Donchian breakouts fail because
they fire in already-expanded volatility. This one only buys a breakout that
starts from compression, and only with the longer trend.

## Rules

- **Market / timeframe:** BTCUSDT spot, 1-hour bars, evaluated at bar close.
- **Entry (all three, while flat):**
  1. Close crosses above the highest high of the prior 24 bars
     (`ind.donchian` period 24, `excludeCurrent: true`).
  2. Bollinger width is compressed: `ind.bbands` period 48, k=2, and
     `width = (upper - lower) / middle < 0.025`.
  3. Close is above the 200-bar SMA (`ind.sma`), so breakouts against the
     prevailing trend are skipped.
- **Exit (first of):**
  - Close crosses below the lowest low of the prior 12 bars
    (`ind.donchian` period 12, `excludeCurrent: true`) -> `act.close`.
  - Resting protective stop 2 x ATR(14) below the fill (`risk.exit`,
    entry anchor, ATR offset). No profit target; winners run to the
    channel exit.
  - Time stop after 336 bars (14 days).
- **Sizing / risk:** 25% of free quote balance per trade
  (`percentOfBalance`), one position at a time (`onlyWhenFlat`), no
  averaging down, no leverage. Worst single-trade loss is bounded by the
  2xATR stop on a quarter of the balance.

Parameters exposed in the document: `squeezeWidth` (0.025), `atrMult` (2),
`sizePct` (25).

## Data

`btcusd-1h.csv` in this directory: 4,320 hourly BTC-USD candles from the
Coinbase Exchange public candles API, 2026-07-01T00:00Z to
2026-12-28T00:00Z, columns `timestamp` (unix ms), `open, high, low, close,
volume`. SHA-256:
`5c22e66e570e18bf957c1a90574e07c2aa259bf0bf8e529c8870f2e71cef7a15`.
BTC fell about 15.9% buy-and-hold over this window, so the backtest is a
down-market test for a long-only strategy, not a bull-market showcase.
The CSV is imported into a SIM catalog (the sample instrument, 0.1%
maker/taker fees) so the run needs no venue account or API keys.

## Reproduce

From the repository root (.NET 10 SDK):

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/kalidefi420-lang-squeeze-breakout/btcusd-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kalidefi420-lang-squeeze-breakout/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kalidefi420-lang-squeeze-breakout/backtest.json \
  --output ./reports
```

`documents validate` reports: valid, 0 warnings.

## Result (result.json, engine run twice, figures identical)

- Period 2026-07-01 -> 2026-12-28, 4,320 bars, start 100,000 USDT.
- End **100,904.20 USDT (+0.90%)**, realized PnL +904.20 USDT.
- 24 positions (all closed), 58 orders, win rate 25.0% (6W / 18L),
  average duration about 20.7 hours.
- Fees paid 1,221.69 USDT (0.1% taker on the SIM instrument) - included
  in the PnL above, not added back.
- Max drawdown 3,684.02 USDT (3.52%), profit factor 1.21,
  Sharpe 0.34, Sortino 0.79, expectancy +37.68 USDT per position.

Honest notes: the edge is thin and regime-dependent. In an offline
ablation on the same candles, removing the squeeze gate (plain
trend-filtered Donchian breakout) lost money, and the first half of the
window carried the result while the second half was roughly flat. This
is a risk-controlled breakout filter, not a money printer; treat the
numbers as one down-market sample, not a promise.

## Out-of-sample checks (parameters frozen, same document, same sizing)

After the headline run above, the identical document was run unchanged on
two windows it was not tuned on (Coinbase public hourly candles, same
import/backtest commands, only the CSV and catalog differ):

| Window | Positions | Result | Profit factor | Max drawdown | Buy-and-hold |
| --- | ---: | ---: | ---: | ---: | ---: |
| BTC 2026-07-01 -> 2026-12-28 (headline) | 24 | +0.90% | 1.21 | 3.52% | -15.9% |
| ETH 2026-07-01 -> 2026-12-28 | 15 | +3.06% | 2.00 | 3.46% | +0.2% |
| BTC 2025-07-01 -> 2025-12-28 | 27 | -4.79% | 0.13 | 5.12% | -18.3% |

The 2025 BTC window loses: win rate 11.1%, expectancy -177 USDT. That is
the honest shape of this strategy - a compression filter that helped in
the 2026 down-market and on ETH, and bled slowly in 2025 chop. The risk
rules (25% sizing, 2xATR stop, channel exit) kept the worst window's
drawdown near 5% instead of compounding the bleed. Do not run it
unattended on the strength of the headline window alone.
