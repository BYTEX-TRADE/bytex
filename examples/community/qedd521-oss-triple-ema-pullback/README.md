# Triple-EMA trend pullback (BTCUSDT 4h, long only)

DoraHacks hackathon, Community strategy track. Participant: qedd521-oss.

> Status: engine-validated and engine-backtested (commit
> a0e400c3438e29dd0839bca6b081491c097606b2, .NET SDK 10.0.405).
> `documents validate` reports valid with 0 warnings, with and without the
> catalog. `result.json` is the engine's own output; a rerun reproduced
> identical figures. Data is deterministic synthetic data (see below), so
> the figures prove the document runs end to end — they are not evidence of
> profitability on real markets.

## Idea

Most EMA-cross entries buy the first uptick of a noisy fast line. This
strategy only buys a *pullback inside an established uptrend*: the medium EMA
must already sit above the slow EMA (trend regime), and entry waits for the
fast EMA to cross back above the medium EMA after dipping below it — i.e. the
pullback ending, not the trend starting. One position at a time, long only,
spot, no pyramiding, no shorting.

## Rules

- Market / timeframe: BTCUSDT spot, 4-hour candles, evaluated on bar close.
- Indicators: EMA(12) fast, EMA(26) medium, EMA(50) slow.
- Entry (all true, flat only): EMA(26) > EMA(50), and EMA(12) crosses above
  EMA(26) on this bar close.
- Exit (first hit): EMA(12) crosses below EMA(26); or stop 2% below fill; or
  target 4% above fill; or 48 bars held (8 days) time stop.
- Sizing: 25% of free quote balance per position, capped at 25% notional.
  Risk per trade is therefore bounded near 0.5% of balance at the stop,
  before fees/slippage.
- Fees assumed in reference check: 0.1% taker on entry and exit.

## Why distinct

Shipped example is a two-EMA cross on 1-minute bars with fixed size and a
cross-back exit only. Open community entries seen 2026-12-18 use
Keltner/ROC, regression channel, Donchian+ADX and VWAP-band reclaim triggers.
This entry's trigger is a fast/medium re-cross gated by a medium/slow regime
filter, with percent-of-balance sizing and a stop/target/time-stop exit set —
a different decision rule, not a parameter tweak.

## Reference check (independent, reproducible)

`reference_backtest.py` implements exactly the rules above over 6,000
deterministic synthetic 4h bars (seeded regime-switching random walk, seed
20261218, start price 50,000). Synthetic data proves the logic runs and is
deterministic; it is **not** evidence of profitability on real markets.
Figures are in `reference-result.json`; rerunning the script reproduces them.

## Engine result (synthetic data)

Data: `synthetic-btcusdt-4h.csv` — 6,000 deterministic synthetic 4h bars,
2023-01-01 to 2025-09-26 UTC, regime-switching random walk, seed 20261218,
start price 50,000 (same generator as `reference_backtest.py`; OHLC derived
from closes, volume 100). SHA-256:
`d801557054ecbfc1de54b9176a9ddb14446632caacc4b7cf25d88dfa9a1bf2e4`.
Starting balance 100,000 USDT, SIM cash account, engine default fees/fills.

Engine figures from `result.json` (currency USDT):

- Orders 90, positions 26 (all closed), win rate 46.2% (12 winners / 14 losers)
- Ending balance 105,019.46 USDT, PnL +5,019.46 (+5.02%), fees 1,314.60
- Max drawdown 3,953.87 USDT (3.88%), Sharpe 0.74, profit factor 1.90

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/qedd521-oss-triple-ema-pullback/synthetic-btcusdt-4h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qedd521-oss-triple-ema-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/qedd521-oss-triple-ema-pullback/backtest.json --output ./reports
```

The engine writes `reports/qedd521-oss-triple-ema-pullback/result.json`;
its figures match the submitted `result.json` (timestamps/elapsed differ).

AI disclosure: an AI assistant helped design the strategy, write the JSON
draft and run the reference check. Public/synthetic data only, no exchange
keys, no live trading.
