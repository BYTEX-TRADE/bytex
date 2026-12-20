# Supertrend ADX rider

Long-only hourly trend rider for BTCUSDT. It buys only when two independent
trend witnesses agree: price closes through the Supertrend line (the flip),
and ADX(14) is above 20 with +DI above -DI (a trend worth riding, in the
right direction). Everything else is loss control: risk-based sizing with a
hard ceiling, a stop under the Supertrend line, a 2.5R target, an ATR trail
after 1R, a 7-day time stop, a 24-bar cooldown after a losing close, and a
2%-of-balance daily realised-loss cap.

## Rules

- **Market / input:** BTCUSDT spot, 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`), evaluated on bar close.
- **Entry (all must hold, flat only):** close crosses above Supertrend(10, x2.5); ADX(14) > 20; +DI > -DI; cooldown inactive; daily loss cap not reached. Market buy.
- **Sizing:** `riskPercent` 0.5% of balance risked to the stop (the Supertrend line at entry), capped at 20% of balance notional (`maxPercentOfBalance`).
- **Exit:** stop at the Supertrend line minus 0.25xATR(14); target 2.5R; after 1R the stop trails 2xATR behind the close; time stop after 168 bars (7 days).
- **Stand-down:** no entry for 24 bars after a losing position closes; no entry once the UTC day's realised loss reaches 2% of balance.

Parameters (`stPeriod`, `stMult`, `adxMin`, `riskPct`) are document parameters
and can be swept with `parameterOverrides`. The shipped defaults
(`stMult` 2.5, `adxMin` 20) were picked from a 20-combination in-sample sweep
over the window below (multiplier 2-4 x ADX floor 15-30); the classic
Supertrend x3 / ADX 20 setting lost 1.97% on the same window. Treat the
figures as in-sample, not a promise.

## Data

Real public candles, no key required: Binance spot BTCUSDT 1h klines from
the public data mirror `data-api.binance.vision`, 2026-07-01T00:00Z to
2026-12-01T00:00Z exclusive - 3,672 bars. `fetch_candles.py` in this
directory fetches exactly that window and writes `btcusdt-1h.csv`
(timestamp,open,high,low,close,volume; unix_ms). The CSV used for the
submitted run has SHA-256
`8e5fd12cf0e48e7e2966bd882cd163b093ed300a56be610d441cf47799f40fdc`.
The candle file itself is not committed; fetch it with the script.

The instrument definition (`btcusdt-instrument.json`, tick 0.01, lot step
0.00001, maker/taker fee 0.1%) is included because `catalog fetch-instruments`
against `api.binance.com` returned HTTP 451 (restricted location) from the
machine this was run on; the values match Binance's published BTCUSDT spot
filters. If your location is not restricted you can fetch instruments instead.

## Reproduce

From the repository root (engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`):

```sh
dotnet build
python3 examples/community/nugrahailham242-dotcom-supertrend-adx-rider/fetch_candles.py btcusdt-1h.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/nugrahailham242-dotcom-supertrend-adx-rider/btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/nugrahailham242-dotcom-supertrend-adx-rider/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/nugrahailham242-dotcom-supertrend-adx-rider/backtest.json --output ./reports
```

`backtest.json`: cash account, 100,000 USDT starting balance, no parameter
overrides, no seed (real data, deterministic). Fees come from the instrument
definition (0.1% maker/taker); fills are the simulated venue's bar fills.

## Result (submitted `result.json`)

2026-07-01 to 2026-11-30, 3,672 hourly bars, USDT:

| Figure | Value |
| --- | --- |
| Orders | 58 |
| Positions | 19 (19 closed, 0 open) |
| Win rate | 52.6% (10 winners, 9 losers) |
| Starting balance | 100,000.00 USDT |
| Ending balance | 100,397.39 USDT |
| Total PnL | +397.39 USDT (+0.40%) |
| Commissions | 769.64 USDT |
| Max drawdown | 2,673.03 USDT (2.59%) |
| Profit factor | 1.10 |
| Sharpe | 0.27 |

Honest read: barely profitable after fees on this window, and the defaults
were chosen in-sample. The entry filter's value is mostly in what it avoids -
it sat out most of the chop (19 trades in five months) and the loss caps kept
the worst stretch near 2.6%.
