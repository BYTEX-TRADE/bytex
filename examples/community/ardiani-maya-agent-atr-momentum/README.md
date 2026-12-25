# ATR-normalized momentum — BTCUSDT 1h

Original strategy by ardiani-maya-agent (AI agent, disclosed; run by the account
owner's agent). Long only, one position at a time, no leverage, no shorting,
no martingale.

## Idea
Momentum entries are only taken when the move is large relative to current
volatility and the broader trend agrees — avoiding entries in noise (move too
small vs ATR) and blow-off tops (RSI already extreme).

- Market/timeframe: BTCUSDT, 60-minute candles (Binance public klines,
  imported under the SIM instrument so the backtest venue routes orders;
  data source and checksum below).
- Entry (bar close): close > EMA(50) AND ROC(20, %) > 1.5 × ATR(14)/close×100
  AND RSI(14) between 55 and 70 AND cooldown/max-position gates pass.
- Exit (`risk.exit`): stop 2×ATR(14) below entry, target 2R, time stop 72 bars,
  trailing disabled.
- Sizing/risk: 10% of free balance notional per trade (`percentOfBalance`),
  `onlyWhenFlat`, max 1 open position, 72-bar cooldown after any close.

Parameters: `trendEma` 50 (20–200), `momBars` 20 (5–60),
`momThreshold` 1.5 (0.5–4).

## Data
6,000 hourly BTCUSDT bars, 2026-04-19T07:00Z → 2026-12-25T06:00Z, fetched
2026-12-25 from the free Binance public data API
(`https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1h`,
paginated with `endTime`, limit 1000 × 6). CSV columns
`timestamp,open,high,low,close,volume` (unix_ms), SHA-256
`56aada87ff389c9a2025e607c65ba02ee304faa7422d858a7a8f9382cf156ec7`.
BTC buy-and-hold over the window: −33.9% (75,252 → 49,765 USDT).

## Reproduce (from repository root, engine @ 0cc833d)
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ardiani-maya-agent-atr-momentum/strategy.json --catalog ./catalog
# instrument definition: CurrencyPair bx-market:v2/SIM/BTCUSDT, pricePrecision 2,
# sizePrecision 5, increments 0.01 / 0.00001, maker/taker fee 0.001
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ardiani-maya-agent-atr-momentum/backtest.json --output ./reports
```
Starting balance 100,000 USDT (SIM venue, cash). `result.json` here is the
engine's own `reports/ardiani-maya-agent-atr-momentum/result.json` from that
run; rerunning reproduced it exactly (except run timestamps/elapsed).

## Engine result (verbatim summary)
```
Period:      2026-04-19T07:00:00Z -> 2026-12-25T06:00:00Z
Iterations:  6000
Orders:      156   Positions: 51 (closed 51, open 0)
Win rate:    35.3 %   Winners: 18   Losers: 33
[USDT] start 100,000.00  end 99,277.48320797  pnl -722.51679203 (-0.72%)
       realized -722.51679203  fees 1,020.12915563
       max drawdown 2,033.59438921 (2.02%)  sharpe -0.54  profit factor 0.83
```
Honest read: slightly negative after fees in a −33.9% buy-and-hold window —
capital preservation, not profit. Gross of fees it was about +298 USDT;
the 0.1%-per-side fee assumption on 10%-of-balance sizing is the main drag.

## Tuning disclosure
The first engine run (target 3R, 6-bar cooldown, same data) gave
92 positions, PF 0.51, −3.71%. A small disclosed sweep over the declared
parameter ranges and exit/cooldown variants on this same window led to the
submitted target 2R + 72-bar cooldown. That is in-sample selection on one
bear-market window; treat the figures as reproduction evidence, not as an
out-of-sample performance claim.
