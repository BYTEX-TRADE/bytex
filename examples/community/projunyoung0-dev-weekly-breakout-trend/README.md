# Weekly breakout in an established uptrend

**Track:** Community strategy (JSON strategy document, Engine 1.0.1)
**Market:** OKX spot `BTC-USDT` · **Timeframe:** 1-hour bars · **Direction:** long only (spot)
**Files:** `strategy.json` (V2 document) · `backtest.json` · `result.json` · `sweep.json` · `periods.json` · `fetch_okx_btcusdt_1h.py`

## Idea

A trend pays only when it is allowed to run, and most breakouts fail because they happen
inside chop. This strategy does two things: it buys a **seven-day high** only when price is
above its **30-day EMA** (the long-term trend is up), and it holds the position until the
**seven-day EMA** breaks or a **3 × ATR(24) stop** is hit. There is no fixed profit target —
the exit is the trend break, so the winners pay for the many small stops.

| Rule | Value | Why |
|---|---|---|
| Regime gate | close > EMA(720) | Only trade with the 30-day trend. 720 hourly bars = 30 days. |
| Entry trigger | close crosses above the highest high of the previous 168 bars | 168 hours = 7 days. Donchian upper band with `excludeCurrent: true`, so the bar that breaks the range is not part of the range. |
| Entry order | market, at the close of the signal bar | One position at a time (`onlyWhenFlat`). |
| Protective stop | entry − 3 × ATR(24) | Wilder ATR(24); placed when the position opens (`risk.exit`). |
| Trend exit | close < EMA(168) | Exit at market on the close that breaks the 7-day EMA. |
| Sizing | risk 1% of the balance to the stop, ceiling 90% of balance | `riskPercent` sizing: quantity = 1% of equity / (entry − stop). A wider ATR buys a smaller position. |
| Daily loss guard | stop taking new entries for the rest of the UTC day after 5% of the balance is lost | `risk.dailyLoss`, percentOfBalance. |
| Cooldown | no new entry for 24 bars after a losing close | `risk.cooldown`. |
| Time stop | none | The EMA exit is the time discipline. |

The document is deliberately small (16 nodes, 8 parameters). Every parameter is exposed in
`parameters` and can be swept (`sweep.json`).

## Data

Public OKX candles, downloaded from the unrestricted public endpoint
`GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&limit=100`
(paginated with `after`, only bars whose `confirm` flag is `1`).

| | |
|---|---|
| Source | OKX spot REST, `BTC-USDT`, `1H` |
| Window | 2024-01-01 00:00 UTC → 2026-12-29 05:00 UTC |
| Bars | 26,238 (hourly, open time in Unix milliseconds) |
| CSV columns | `timestamp,open,high,low,close,volume` (volume = base BTC) |
| SHA-256 of the CSV used | `49a0472b42149471f40318925135069113436427f28ef77ccbfdf07fd347be5c` |

The data file itself is **not** committed (exchange data is not ours to redistribute). The
script `fetch_okx_btcusdt_1h.py` in this directory reproduces it. Its end is open-ended (it
stops at the newest confirmed bar), so a later download adds newer bars; the submitted
`result.json` is the run over the window above, ending at timestamp `1798520400000`.

### Build the catalog (from the repository root)

```bash
python3 examples/community/projunyoung0-dev-weekly-breakout-trend/fetch_okx_btcusdt_1h.py \
    btc-usdt-1h-2024-01-01.csv

bytex catalog fetch-instruments --path ./catalog --venue OKX --quote USDT

bytex catalog import-csv --path ./catalog --file btc-usdt-1h-2024-01-01.csv --kind bars \
    --instrument bx-market:v2/OKX/BTC-USDT \
    --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
    --timestamp-format unix_ms
```

(`fetch-instruments` stores the venue's own instrument record, so the maker/taker fees of
0.08% / 0.10% and the 0.1 price tick come from OKX, not from this repository.)

## Run and reproduce

```bash
# 1. validate the document (structure + against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
    --document examples/community/projunyoung0-dev-weekly-breakout-trend/strategy.json \
    --catalog ./catalog
# -> Weekly breakout in an established uptrend: valid (0 warnings)

# 2. the backtest that produced result.json
dotnet run --project src/Bytex.Cli -- backtest \
    --config examples/community/projunyoung0-dev-weekly-breakout-trend/backtest.json
# -> reports/weekly-breakout-trend/result.json and summary.txt

# 3. optional: the 27-point parameter grid and the per-year runs
dotnet run --project src/Bytex.Cli -- backtest \
    --config examples/community/projunyoung0-dev-weekly-breakout-trend/sweep.json
dotnet run --project src/Bytex.Cli -- backtest \
    --config examples/community/projunyoung0-dev-weekly-breakout-trend/periods.json
```

The run is deterministic: two runs of `backtest.json` produced byte-identical `result.json`
except for `runStarted`, `runFinished` and `elapsedSeconds`. Engine 1.0.1, commit `0cc833d`.

## Result (the submitted run)

Starting balance 10,000 USDT + 0 BTC on a simulated **OKX** spot venue, `barExecution: ohlcPath`,
fees from the OKX instrument record (maker 0.08%, taker 0.10%), no other assumptions.

| Figure | Value |
|---|---:|
| Period | 2024-01-01 → 2026-12-29 (26,238 hourly bars) |
| Orders / fills | 163 / 132 |
| Positions closed | 66 (16 winners, 50 losers — 24.2% win rate) |
| Final equity | **10,874.67 USDT** (+874.67, **+8.75%**) |
| Max drawdown | 2,641.89 USDT (**19.90%**) |
| Sharpe / Sortino | 0.23 / 0.36 |
| Profit factor / expectancy | 1.16 / 13.25 USDT per trade |
| Commissions paid | 929.19 USDT |
| Avg win / avg loss | +396.09 / −109.26 USDT (best +1,172.31, worst −146.05) |
| Exit reason | stop 35, EMA break 31 |
| Time in market | 21.5% of the bars (5,631 of 26,238 hours) |
| Median / longest hold | 54.5 h / 468 h |
| Max consecutive losses | 18 |

**Per year (default parameters, `periods.json`)** — each run restarts the warm-up, so the
first ~30 days of each year have no signals:

| Year | Trades | Return | Max DD | Sharpe | Profit factor |
|---|---:|---:|---:|---:|---:|
| 2024 | 22 | +25.27% | 13.57% | 1.17 | 2.70 |
| 2025 | 20 | −0.03% | 7.29% | 0.04 | 1.00 |
| 2026 | 19 | −11.19% | 14.05% | −1.29 | 0.30 |

**For comparison, buying and holding BTC over the same window:** +15.5% with a −67.2% max
drawdown (April 2026 high 126,012 → December 2026 49,041). The strategy is in the market
about a fifth of the time and kept its drawdown under 20%, but its return is lower and two of
the three years are flat or negative. It is not a replacement for holding.

## Robustness: the parameter grid

`sweep.json` runs the default document over 3 × 3 × 3 = 27 neighbours of the shipped
defaults (lookback 120 / 168 / 336, exit EMA 120 / 168 / 240, stop 2.5 / 3 / 4 ATR) on the
same data. Every one of the 27 is profitable:

| | range over the 27 runs |
|---|---|
| Return | +6.9% … +39.1% |
| Max drawdown | 14.1% … 28.3% |
| Sharpe | 0.19 … 0.62 |
| Profit factor | 1.11 … 1.58 |
| Trades | 48 … 77 |

The strongest cell by profit factor and Sharpe is lookback 120 / exit 240 / stop 3
(+35.7%, DD 17.5%, PF 1.58); the highest return is the same cell with a 2.5 ATR stop
(+39.1%, DD 19.7%, PF 1.56). It is **not** the shipped default: picking the top cell of a grid evaluated on the same data would be
in-sample selection. The platform is smooth (no negative neighbour), which is the useful
part of the table.

## What the result says (honest notes)

- **The edge is fee-limited.** Commissions (929 USDT) exceed the entire net profit (875 USDT):
  the strategy is right about direction but pays a lot of taker fees (0.10% in, 0.10% out — or
  0.10% for the stop). A maker/limit entry or a longer hold is where the next improvement lies.
- **The profit is concentrated in 2024** (+25.3%). 2025 is flat and 2026 is −11.2% while BTC
  fell 44%. A long-only spot strategy cannot be expected to earn in a bear market, but the
  regime gate (`close > EMA(720)`) did not keep it out of every 2026 entry either — 2026
  had 19 trades.
- **18 consecutive losing positions** at the worst point: with 1% risk per trade this is a
  ~20% drawdown, which is what the report shows. Position size accordingly.
- No look-ahead: the breakout uses `excludeCurrent: true` (the 168 completed bars before the
  signal bar), all indicators are causal, and orders fill at the close of the signal bar or
  later.
- The document runs unchanged in backtest, paper and live; it only uses spot long orders.

## Document map

```
bars ──> donch(168, excl. current) ──> donchBreak (close crosses above upper) ─┐
     ├─> emaRegime(720) ──> regimeOk (close > EMA720) ──────────────────────────┤
     ├─> atr(24) ──> atrStopDist (x3) ──> stopPrice (close - 3 ATR) ──> buy.stop│──> entry (all of)
     │                                                                           │       │
     │   cooldown.ok ─────────────────────────────────────────────────────────────┤       v
     │   dailyLoss.ok ────────────────────────────────────────────────────────────┘   buy (market, risk 1%)
     │                                                                                     │ position
     ├─> emaExit(168) ──> emaBreak (close < EMA168) ──> exitNow (close)                 v
     └─────────────────────────────────────────────────────────────────────────── protect (stop 3 ATR)

phases: scan (donchBreak, regimeOk, entry) ──buy:filled──> hold (emaBreak, exitNow)
        hold ──protect:closed──> scan        hold ──exitNow:done──> scan
```
