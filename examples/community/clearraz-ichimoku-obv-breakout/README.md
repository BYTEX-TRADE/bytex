# Ichimoku cloud breakout with OBV slope confirmation (BTCUSDT 4h, long only)

Trend entries only when price is above the Ichimoku cloud AND volume flow
agrees. The cloud (Senkou spans as they apply to the current bar) defines the
regime; a conversion/base (Tenkan/Kijun) cross above the cloud is the trigger;
the slope of On-Balance Volume over the last 20 bars must be positive, so
breakouts without volume participation are skipped. This differs from the
existing community entries (z-score snap-back, regression pullback,
Keltner/ROC, Bollinger-MFI, EMA trend guard, range midpoint): the regime
filter is the cloud, the trigger is the Tenkan/Kijun cross, and confirmation
is volume-based, not price-based.

## Market and timeframe
Binance BTCUSDT spot, 4-hour candles, long only, one position at a time
(`onlyWhenFlat`).

## Entry (all must hold on the bar close)
- Close above `ind.ichimoku` `cloudTop` (price above the cloud).
- Conversion line (9) crosses above base line (26).
- `ind.slope` of `ind.obv` over 20 bars > 0.
- `risk.cooldown` ok: 12 bars since the last losing close.

## Exit, sizing and risk
- Stop: below the cloud bottom (the invalidation level) with a 0.5 × ATR(14)
  buffer (`risk.exit`, anchor `level`, offset `atr` 0.5).
- Target: 3R; stop trails to breakeven after 1R; 180-bar time stop.
- Sizing: `riskPercent` 0.75% of balance to the stop, capped at 20% of
  balance notional (`maxPercentOfBalance`).

## Data
Binance public archive monthly klines, BTCUSDT 4h, 2023-01 through 2026-11:
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip`
(47 files). Merged CSV (timestamp,open,high,low,close,volume; unix_ms):
8,580 bars, 2023-01-01T00:00Z to 2026-11-30T20:00Z,
SHA-256 `c58f1472c340d4e75255d9db449127867813fd9734958e0f9233568bdd70d31a`.
Note: archive files from 2025 onward carry microsecond timestamps; divide by
1000 when merging. Data is not redistributed in this submission.
Instrument definition used for the catalog: CurrencyPair
`bx-market:v2/BINANCE/BTCUSDT`, price increment 0.01, size increment
0.00001, maker/taker fee 0.001.

## Reproduce
Engine commit `1aa9c57` (Engine 1.0.1), .NET SDK 10.0.405, Ubuntu 24.04.5 LTS.
From the repository root, with this directory at
`examples/community/clearraz-ichimoku-obv-breakout/` and the merged CSV
saved as `btcusdt-4h.csv` in the working directory:

```sh
dotnet build
dotnet run --no-build --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --no-build --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --no-build --project src/Bytex.Cli -- documents validate --document examples/community/clearraz-ichimoku-obv-breakout/strategy.json --catalog ./catalog
dotnet run --no-build --project src/Bytex.Cli -- backtest --config examples/community/clearraz-ichimoku-obv-breakout/backtest.json --output ./reports
```

`backtest.json` sets `payload.documentPath` to
`./examples/community/clearraz-ichimoku-obv-breakout/strategy.json`; directory name already includes the submitter handle (clearraz).
directory name to your handle when submitting. Starting balance 100,000 USDT,
cash account, venue BINANCE (simulated fills against the archived bars; no
account, no orders). The engine writes `reports/ichimoku-obv-breakout/result.json`;
the submitted `result.json` is that file from the run below.

## Results (real run, 2026-12-21)
Validation: `valid (0 warnings)`, with and without `--catalog`.
Backtest over 8,580 bars (2023-01-01 to 2026-11-30), 100,000 USDT start:

| Metric | Value |
| --- | ---: |
| Orders | 108 |
| Positions (closed) | 34 (34) |
| Win rate | 26.5% (9 winners, 25 losers) |
| Ending balance | 93,808.38 USDT |
| Realized PnL | -6,191.62 USDT (-6.19%) |
| Fees | 1,041.12 USDT |
| Max drawdown | 7,155.56 USDT (7.15%) |
| Profit factor | 0.61 |
| Sharpe | -0.47 |

Honest read: as configured this loses money over 2023–2026. The 3R target
with a breakeven trail cuts winners early (26.5% win rate is too low for the
payoff actually realised), and fees are about a sixth of the loss. It is
submitted as a reproducible, original document strategy, not as a profitable
system; parameter sweeps (target, trail, OBV lookback) are the obvious next
step and were deliberately not tuned on this window.

AI disclosure: designed and run with AI assistance (the account owner's AI
assistant executed the build, validation and backtest and drafted this
README); the account owner reviewed and submitted it. All figures are from
the real engine run recorded in `result.json`.
