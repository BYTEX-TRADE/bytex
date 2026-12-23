# Quiet Trend, Loud Volume

A long-only Bytex document strategy by **wuge-xu** (Discord: `boserwuge`) for the Community Strategy track.

The idea is simple: only participate when the trend is already established, but do not chase. Wait for a quiet reset inside the uptrend, then require volume-backed momentum to return before buying.

## Entry: four gates, held for two bars

All four conditions must be true at the same time, and the combined setup must hold for **2 consecutive bars** (`cond.holdFor`) before a market buy is sent:

1. **Trend** — close is above EMA89 **and** EMA34 is above EMA89.
2. **Timing / reset** — RSI14 is inside a 42–62 mid band: reset from overbought, not yet broken down.
3. **Momentum repair** — CCI20 is back above 0.
4. **Volume confirmation** — MFI14 is above 55, so the move is backed by money flow, not just price.

## Position and exit

- Long only, entries only when flat (`onlyWhenFlat`).
- Sizing: `riskPercent` — risk **1% of equity** per trade.
- Stop level: the **20-bar swing low** (`level.range`, excluding the current bar). The same level feeds both the order's risk sizing (`buy:stop`) and the exit guard (`protect:stopLevel`), so the sized risk matches the actual stop.
- Target: **1.5R**.
- Trailing: after **+1R**, the stop moves to breakeven.
- Phases: `armed` → `inPosition` on `buy:filled`, back to `armed` on `protect:closed`.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `fastPeriod` | 34 | Fast EMA period |
| `slowPeriod` | 89 | Slow EMA period |
| `rsiPeriod` | 14 | RSI period |
| `rsiFloor` | 42 | RSI reset floor |
| `rsiCeiling` | 62 | RSI chase ceiling |
| `cciPeriod` | 20 | CCI period |
| `mfiPeriod` | 14 | MFI period |
| `mfiFloor` | 55 | MFI volume floor |
| `confirmBars` | 2 | Bars the setup must hold |
| `swingLookback` | 20 | Swing-low lookback for the stop |
| `riskPercent` | 1 | Risk per trade (% of equity) |

Instrument: `BTCUSDT` on Binance, 5-minute candles (`bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider`).

## Backtest evidence

Offline simulation only — no live orders were placed. The run was executed with the Bytex CLI on GitHub Actions (Ubuntu) against public Binance Vision spot klines.

- Data: BTCUSDT 5m, **2026-12-01 to 2026-12-22 UTC** (daily files from `data.binance.vision`; 6,048 bars)
- Starting balance: **10,000 USDT** (cash account)
- Config: [`backtest.json`](./backtest.json) · Full report: [`result.json`](./result.json)

| Metric | Value |
| --- | --- |
| Ending equity | 9,179.05 USDT |
| Total return | -8.21% |
| Trades | 40 |
| Win rate | 37.5% |
| Profit factor | 0.644 |
| Max drawdown | 9.58% |
| Sharpe (annualized) | -4.93 |
| Commissions paid | 653.39 USDT |
| Exposure | 28.7% |

Honest read: in this three-week window the strategy **lost money**. Gross trading was close to flat before costs, and commissions (653 USDT over 40 trades) were the largest single drag — a 5-minute system with a 1.5R target pays a lot of fees relative to its edge. The entry gates did keep drawdown contained (9.58% max) and exposure low, but that is risk control, not profitability. Treat this as a documented, reproducible community example of multi-gate trend participation — not as a profitable system, and not as investment advice.

## Reproduce

From the repository root (requires the .NET SDK pinned in `global.json`):

```bash
# 1. Download BTCUSDT 5m daily klines (2026-12-01 .. 2026-12-21) from Binance Vision
#    https://data.binance.vision/data/spot/daily/klines/BTCUSDT/5m/BTCUSDT-5m-YYYY-MM-DD.zip
#    and convert them to bars.csv with header: timestamp,open,high,low,close,volume
#    (timestamp = unix milliseconds)

CAT=examples/community/wuge-xu-quiet-trend-loud-volume/catalog

# 2. Register instruments and import the bars into a local catalog
#    (the Vision mirror avoids regional blocks on api.binance.com)
dotnet run --project src/Bytex.Cli -c Release -- catalog fetch-instruments \
  --path "$CAT" --venue BINANCE --quote USDT --base-url https://data-api.binance.vision

dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  --path "$CAT" --file bars.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider \
  --timestamp-format unix_ms

# 3. Run the offline backtest
dotnet run --project src/Bytex.Cli -c Release -- backtest \
  -c examples/community/wuge-xu-quiet-trend-loud-volume/backtest.json \
  -o /tmp/bytex-out
```

`backtest.json` follows the structure of `examples/configs/backtest-document.json`: `data` is an array with `catalogPath` inside each element, and the strategy `documentPath` lives under `strategies[].payload`.

## Files

- [`strategy.json`](./strategy.json) — the Bytex document strategy (schema 2.0)
- [`backtest.json`](./backtest.json) — backtest configuration used for the evidence run
- [`result.json`](./result.json) — full engine report from that run (metrics, trades, equity curve)
- `README.md` — this file

## Disclaimer

Original work by wuge-xu for the Bytex hackathon Community Strategy track. Backtest and paper use only. Past simulated performance does not predict future results. This is not investment advice, and no real trading was performed.
