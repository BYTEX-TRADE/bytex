# Volatility-filtered mean reversion

Long-only mean reversion for BTCUSDT on 1-minute bars, written as a Bytex
version 2 strategy document (`strategy.json`). Hand-written with AI assistance
(disclosed, per hackathon rules); not a copy of the shipped examples — the
entry logic, volatility gate and risk stack are original.

## Idea

Most dip-buying rules fail when the dip is the start of a volatility event.
This strategy only buys a stretched dip while the market is calm:

- **Stretched**: close z-score over 50 bars below `-2.5` (`ind.zscore`).
- **Oversold**: RSI(14) below `28`.
- **Calm volatility**: Bollinger(20, 2) band width below `0.03` (3% of price).
  In a volatility expansion the width blows out and entries are refused —
  this is the filter that separates a range dip from a crash leg.

## Exit and risk rules

- Position sized by **risk percent**: a stop-out costs 0.25% of balance,
  capped at 25% of free balance notional (`riskPercent` sizing, stop
  reference = lower Bollinger band).
- **Stop**: 2 × ATR(14) below entry (`risk.exit`, entry anchor).
- **Target**: the Bollinger middle band (the mean the price is reverting to).
- **Trail**: stop moves to breakeven after +1R.
- **Time stop**: 96 bars — a mean reversion that has not
  reverted in an hour and a half is wrong, not early.
- **Daily loss limit**: no new entries after 2% realised loss in a UTC day.
- **Cooldown**: 48 bars with no entry after a losing close.
- One position at a time (`onlyWhenFlat`), long only, spot-safe.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` in the submitted document (retarget
  the one `marketKey` to a live venue for sandbox/live).
- Candles: 1-minute, last price, provider source.
- Warm-up: 50 bars (z-score period) before the first possible entry.

## Reproduce

From the repository root, with this directory copied to
`examples/community/opq12329-volatility-mean-reversion/`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/opq12329-volatility-mean-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/opq12329-volatility-mean-reversion/backtest.json \
  --output ./reports
```

`backtest.json` expects a local catalog at `./catalog` (relative to this
directory) holding 1-minute SIM BTCUSDT bars, starting balance 100,000 USDT,
cash account.

## Backtest result (actual run, 2026-12-26)

`documents validate`: valid, 0 warnings. Backtest over the 5,000-bar sample
catalog (2025-01-01 to 2025-01-04): 33 orders, 11 positions, win rate 81.8%,
100,000 -> 99,948.88 USDT (**-0.051%**), fees 551.21 USDT, max drawdown
0.225%. Full machine-readable output in `result.json` / `reports/`.

Honest note: an earlier looser parameter set (z<-1.8, RSI<35, width<0.04,
12-bar cooldown, 1.5 ATR stop, 0.5% risk) lost -2.57% with fees dominating
(120 orders). The shipped parameters above are the stricter set chosen after
comparing five variants on the same sample; this is a small 3.5-day sample,
so the near-flat result should not be read as expected live performance.
