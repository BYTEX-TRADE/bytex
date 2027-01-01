# Uptrend RSI snap-back (BTCUSDT 1h)

Community strategy entry for the Bytex Open-Source Trading Engine Hackathon
(Community strategy track).

## Idea

Oversold dips inside an established uptrend tend to snap back; the same dip in
a downtrend tends to keep falling. This strategy only buys the dip when the
trend filter says the market is still going up, and it waits for momentum to
turn (RSI crossing back up) instead of catching the fall.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (spot)
- Bars: 60-minute candles, last price
- Direction: long only, one position at a time

## Rules

Entry (all must hold on the bar close):

1. Close is above EMA(200) — uptrend filter.
2. RSI(14) crosses back up through 32 — the oversold dip is unwinding.
3. The 24-bar post-loss cooldown has expired.

Exit and risk (`risk.exit`):

- Stop: 2 × ATR(14) below the fill.
- Target: 2R.
- Trail: stop moves to breakeven after +1R.
- Time stop: 96 bars (4 days).
- Sizing: 25% of balance per position (`percentOfBalance`), `onlyWhenFlat`.

Parameters (`rsiLevel`, `trendPeriod`, `stopAtr`, `targetR`, `sizePct`) are
document parameters and can be swept without editing the graph.

## Backtest

Real data, not synthetic: Binance spot BTCUSDT 1h klines for calendar 2025
(8,760 bars), from the public Binance archive
(`data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`). The monthly zip
checksums are in `../data-checksums.txt`; `../fetch-data.sh` re-downloads the
archives, rebuilds the CSV and the catalog.

Engine: Bytex `main` as of 2026-12-24, .NET SDK 10.0.405, Linux x86_64.
Account: 100,000 USDT cash, instrument fees 0.1% maker/taker.

```sh
# from the repository root, with this directory copied to
# examples/community/Bayue-2333-uptrend-rsi-snapback/
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Bayue-2333-uptrend-rsi-snapback/strategy.json
# prepare ./catalog with fetch-data.sh (see that script), then:
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Bayue-2333-uptrend-rsi-snapback/backtest.json \
  --output ./reports
```

Note: `backtest.json` paths (`./catalog`, document path) are relative to the
working directory the commands above run from; adjust if you run elsewhere.

### Result (2025, 100,000 USDT start)

From `result.json` (the engine's own output for this configuration):

| Metric | Value |
| --- | --- |
| Orders | 42 |
| Closed positions | 14 (7 winners / 7 losers, 50% win rate) |
| Ending balance | 102,945.08 USDT (+2.95%) |
| Fees paid | 720.97 USDT |
| Max drawdown | 1,849.63 USDT (1.78%) |
| Profit factor | 3.16 |
| Sharpe / Sortino | 1.22 / 3.01 |

Honest caveats: 14 trades is a small sample and 2025 was one market regime;
the parameters were chosen from a small neighbourhood check (RSI level
28–32, stop 1–2 ATR all stayed positive in a local simulator), not tuned to
the cent. Past backtest performance is not a promise of live results.

## AI disclosure

This strategy document and README were drafted with AI assistance. The
document was validated (`valid, 0 warnings`, including catalog checks) and
the backtest above was run for real with the engine; the numbers are the
engine's output, reproduced in `result.json`.
