# Volatility-targeted breakout with drawdown brake

Long-only BTCUSDT spot, 4h bars. The trigger is deliberately boring; the
contribution is the risk engine around it.

## Idea

Plain breakouts size the same in calm markets and in a volatility spike, and
keep re-entering through a losing streak. This strategy:

- **Trigger:** bar close crosses above the prior 55-bar range high
  (`level.range`, `excludeCurrent: true`) while close is above EMA(200).
- **Volatility band (entry gate):** ATR(14) as % of close, z-scored over
  180 bars. Entry only when −1 < z < 1.25 and ATR% < 4% — skipping both dead
  markets (no fuel, fees dominate) and volatility blow-offs (stop distance
  explodes).
- **Volatility-targeted sizing:** `riskPercent` 0.5 against a stop 2×ATR
  below entry, ceiling 20% of balance. Quantity scales inversely with ATR:
  the same 0.5%-of-balance loss budget buys less when volatility is high.
- **Exits:** stop entry − 2×ATR, target 3R, trail 2×ATR after 1.5R,
  90-bar (15-day) time stop.
- **Brake stack (all must pass):** daily realised-loss limit 1.5% of free
  balance, 18-bar cooldown after a losing close, one-position cap,
  25,000 USDT notional exposure cap (sized for the 100,000 USDT account).

## Honest limitations

- There is **no equity-drawdown halt node** in the document format today
  (no balance/equity data node), so the "drawdown brake" is a proxy stack:
  daily-loss limit + post-loss cooldown + exposure cap. It does not claim
  peak-to-trough halting. A `risk.drawdown` node would express the real
  thing.
- No ATR percentile/rolling-rank node exists; the band uses a z-score of
  ATR% (assumes a roughly symmetric volatility distribution).
- No continuous volatility scaling of size; binary band + inverse-ATR
  risk-percent sizing is the expressible form.
- Warm-up: EMA(200) + z-score(180) means ~200 bars before the first
  possible entry; the data window starts 2024-01-01 and the first fill was
  2024-02-09.

## Data and reproduction

- Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`
- Data: public Binance archive BTCUSDT 4h klines, monthly zips
  2024-01 … 2025-12 from
  `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`
  (4,386 bars, 2024-01-01 → 2025-12-31 20:00 UTC). Note: Binance switched
  archive timestamps to microseconds in 2025; the 2025 files were
  normalised to milliseconds before import (first 13 digits), otherwise
  `catalog import-csv --timestamp-format unix_ms` overflows.
  Normalised CSV SHA-256:
  `fcb6fd6059bdb0b438af33a4dbede0a4cfe42ebc0a575950a339fc89f3c12086`
- Instrument definition: `fetch-instruments` was geo-blocked (HTTP 451)
  from the author's VM, so the BTCUSDT definition was added from JSON
  (price precision 2, size precision 6, maker/taker fee 0.001 — the sample
  catalog's values). Fees in the result use that 0.1% assumption.
- Starting balance 100,000 USDT, cash account, no parameter overrides,
  no seed (deterministic engine; rerun reproduced every figure except
  elapsed time and run timestamps).

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/gepewe1-vol-brake-breakout/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/gepewe1-vol-brake-breakout/backtest.json \
  --output ./reports
```

Catalog preparation (after downloading the monthly zips and normalising
2025 timestamps to ms, columns timestamp,open,high,low,close,volume):

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-4h-normalized.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
```

## Results (USDT, from `result.json` / engine summary)

| Metric | Value |
|---|---|
| Period | 2024-01-01 → 2025-12-31 (4,386 bars) |
| Orders / positions | 96 / 32 (all closed) |
| Win rate | 40.6% (13 winners, 19 losers) |
| Final account value | 103,798.15 USDT (start 100,000) |
| PnL | +3,798.15 USDT (+3.80%) |
| Fees | 1,187.92 USDT |
| Max drawdown | 2,776.02 USDT (2.68%) |
| Sharpe / Sortino | 0.52 / 0.85 |
| Profit factor | 1.40 |

Parameter neighbours (one at a time, same data, real runs — the brake
stack and band are not knife-edge, but cooldown removal helps raw PnL,
which is the honest trade-off of the brake):

| Variant | Positions | PnL USDT | Max DD % | Sharpe |
|---|---|---|---|---|
| base | 32 | +3,798.15 | 2.68 | 0.52 |
| lookback 40 | 34 | +5,796.37 | 3.20 | 0.73 |
| lookback 70 | 31 | +4,192.36 | 2.44 | 0.59 |
| volZMax 1.0 | 33 | +3,094.61 | 2.68 | 0.42 |
| volZMax 1.5 | 33 | +3,982.37 | 2.68 | 0.54 |
| stop 1.5 ATR | 37 | +3,148.91 | 2.81 | 0.45 |
| stop 2.5 ATR | 28 | +4,711.79 | 2.80 | 0.68 |
| risk 0.25% | 32 | +2,056.95 | 1.37 | 0.52 |
| risk 1.0% | 32 | +4,068.36 | 3.51 | 0.46 |
| cooldown 0 | 33 | +4,525.25 | 2.67 | 0.60 |
| cooldown 36 | 31 | +4,415.66 | 2.64 | 0.61 |

Disclosure: document and README drafted with AI assistance; every number
is from the author's own run. Backtest on public data only — no exchange
keys, no live trading. Participant: gepewe1 (DoraHacks Bytex hackathon).
