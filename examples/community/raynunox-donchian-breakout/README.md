# Donchian Breakout — BTCUSDT 4h (long-only spot)

A trend-following Donchian breakout example for the Bytex community examples.
Author: raynunox. Discord: **hailsantaniro**

## Idea

Donchian breakout systems try to participate in sustained moves rather than predict turning points: buy strength when price closes beyond its recent range, stay in while the trend persists, and leave when price closes back through a shorter opposite range. This is a classic trend-following shape, not a claim of edge. Breakouts frequently fail in range-bound markets, producing repeated small losses (whipsaw); the hope — not a promise — is that occasional large trends compensate.

## Rules (`strategy.json`, schema version 2.0)

- Market: Binance BTCUSDT, 4h, spot, long-only.
- Entry (all must hold, evaluated on bar close):
  - Close above the prior 20-bar high — `level.range` with `lookback: 20`, `excludeCurrent: true`, so the current bar never contributes to its own breakout level.
  - Close above EMA(50) (`ind.ema`).
  - EMA(50) slope over 5 bars greater than 0 (`ind.slope`, compared with `cond.compare`).
  - Conditions are combined with `cond.all`; `risk.maxPositions` caps open positions at 1.
- Order: market buy sized at 25% of balance (`act.order`, `onlyWhenFlat: true`).
- Exit:
  - Close below the prior 10-bar low (`level.range`, `lookback: 10`, `excludeCurrent: true`), via `cond.any` and `act.close`; or
  - A protective stop 2×ATR(14) below entry (`risk.exit`, no profit target, no time stop).

All parameters (20/10 lookbacks, EMA50, 5-bar slope, 2×ATR, 25% sizing) were fixed before the recorded backtest below was run and were not tuned after seeing its result.

## Backtest result (recorded, verbatim)

One run on the same pinned real data as `raynunox-ibs-trend-dip`: Binance spot BTCUSDT 4h monthly klines for 2025 from data.binance.vision (2,190 candles), SHA256-verified against the pinned checksums in `data-checksums.txt`, imported into a throwaway catalog. Starting balance 100,000 USDT. The full machine-readable output is in `result.json`; the CLI summary is in `backtest-summary.txt` and is reproduced verbatim here:

```text
Backtest donchian-breakout-btcusdt-4h-2025 (bytex)
Period: 2025-01-01T00:00:00.0000000Z -> 2025-12-31T20:00:00.0000000Z
Iterations: 2190 in 0.398s
Orders: 71  Positions: 30 (closed 30, open 0)
Win rate: 26.7 %  Winners: 8  Losers: 22  Avg duration: 2.22:24:00
[USDT] start 100,000.00  end 94,955.30681649  pnl -5,044.69318351 (-5.04%)  realized -5,044.69318351  unrealized 0.00  fees 1,469.10896881
       max drawdown 6,737.82331916 (6.63%)  sharpe -0.83  sortino -1.20  profit factor 0.59  expectancy -168.16
[BTC] start 0.00  end 0.00  pnl 0.00 (0.00%)  realized 0.00  unrealized 0.00  fees 0.00
       max drawdown 0.00 (0.00%)  sharpe 0.00  sortino 0.00  profit factor 0.00  expectancy 0.00
```

Yes — it lost money in 2025 (-5.04%). That is the honest recorded result; the parameters were left exactly as fixed beforehand rather than adjusted to make the number look better.

## Risk and limitations

- Educational example, not financial advice. Do not trade this with real money on the basis of this page.
- One symbol, one timeframe, one year is a tiny sample. A single year says almost nothing about whether a trend-following rule has any edge.
- Past performance does not predict future results, and this recorded past performance was negative anyway.
- Long-only spot cannot profit from downtrends and sits in cash or holds through declines between exits.
- The ATR protective stop is evaluated by the engine's bar execution model; in live trading, gaps and fast moves can fill well through a stop level.
- 25% position sizing limits per-trade exposure but does not make the strategy safe; repeated whipsaw losses still compound, as the result above shows.
- Fees matter: 1,469.11 USDT of the loss was fees across 71 orders. Real fees, spread, and slippage may differ from the backtest model.

## Reproduce

From the repository root, with the pinned 2025 BTCUSDT 4h data downloaded from data.binance.vision, verified against `data-checksums.txt`, converted to CSV, and imported into `./catalog` (the fork workflow `.github/workflows/cuy-bytex-strategy-validate.yml` does exactly this in CI):

```bash
dotnet build src/Bytex.Cli -c Release
CLI=src/Bytex.Cli/bin/Release/net10.0/bytex.dll
dotnet "$CLI" documents validate --document examples/community/raynunox-donchian-breakout/strategy.json --catalog ./catalog
dotnet "$CLI" backtest --config examples/community/raynunox-donchian-breakout/backtest.json
```

`backtest.json` points at `./catalog`, the strategy document, a 100,000 USDT starting balance, and the output directory `examples/community/raynunox-donchian-breakout/backtest-output`.

## AI disclosure

This example (strategy document, backtest config, and this README) was drafted with AI assistance (Muse) under human direction. The backtest result above is the Bytex CLI's own output, recorded as-is, including the negative return.
