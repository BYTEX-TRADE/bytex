# Cloud reclaim pin-bar (community strategy)

Original long-only BTC strategy document (Engine v2 JSON, no C#), submitted for
the Bytex hackathon **Community strategy** track.

> **Honest headline:** the backtest below runs on the Engine's deterministic
> **synthetic** sample catalog, not real market data. It shows the document
> validates, trades and reproduces; it is not a profit claim and says nothing
> about live performance.

## Rules (1-minute bars, SIM BTCUSDT)

- **Regime:** close above the Ichimoku cloud top (9/26/52, cloud as it applies
  to the current bar).
- **Trigger:** a bullish pin bar (body ≤ 30% of range, lower wick ≥ 66% of
  range) — lower prices rejected while the regime is up.
- **Trend filter:** ADX(14) > 18, so the pin bar is not traded in chop.
- **Guards:** no entry for 60 bars after a losing close (`risk.cooldown`), and
  no new entries once the day's realised loss reaches 2% of free balance
  (`risk.dailyLoss`, UTC day).
- **Sizing:** risk 0.5% of balance per trade, capped at 25% of balance
  notional; one position at a time.
- **Exit:** stop below the cloud bottom minus 0.5×ATR(14), target 2R, stop
  trails to breakeven after 1R, 240-bar time stop.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/marijuana8041-lab-cloud-reclaim-pinbar/strategy.json --catalog ./catalog
# -> Cloud reclaim pin-bar: valid (0 warnings)
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  --config examples/community/marijuana8041-lab-cloud-reclaim-pinbar/backtest.json --output ./reports
```

Data: the generated sample catalog (20,000 synthetic 1-minute bars,
2025-01-01T00:01Z → 2025-01-14T21:20Z), starting balances 100,000 USDT + 1 BTC,
SIM instrument fees 0.10% maker/taker, `ohlcPath` bar execution. No seed or
parameter overrides: `backtest.json` is the exact configuration.

## Engine result (synthetic data)

From `result.json` (rerun reproduced identical figures):

| Figure | Value |
| --- | --- |
| Orders / positions | 306 / 95 (94 closed, 1 open) |
| Win rate | 53.2% (50W / 44L) |
| Total P&L | +3,031.35 USDT (+3.03% of starting USDT) |
| Realised / unrealised | +2,999.82 / +31.53 USDT |
| Fees | 4,808.46 USDT |
| Max drawdown | 1,113.95 USDT (1.09%) |
| Profit factor | 1.46 |

Ending USDT cash is 77,242.36 because the open/long inventory sits in BTC
(1 → 1.272436 BTC); total P&L above is the Engine's combined figure.

## Independent cross-check

`python_mirror.py` re-implements the same rules in plain Python over the same
sample bars (exported CSV; fill model differs: signal-bar close entry, stop
checked before target, 0.10% fee per side). It found 95 closed trades,
49.5% win rate, net +2,965.89 USDT — same direction and magnitude as the
Engine, not an exact match, as expected from the different fill model.
See `python-mirror-result.json`.

## AI disclosure

AI assistance was used to design, write and verify this submission. Every
number above is real output from runs executed and checked before submitting,
on synthetic sample data as stated.
