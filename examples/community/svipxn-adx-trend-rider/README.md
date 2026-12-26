# ADX-gated dual-EMA trend rider — BTC/USDT 4h (JSON strategy document)

A long-only, document-only (`schemaVersion` 2.0) trend-following strategy for the
Bytex **Community strategy** track. It is not a parameter tweak of a shipped
example: the entry needs three independent gates (a dual-EMA cross, a
long-term trend filter and an ADX trend-strength floor), risk is sized from a
share of the balance to an ATR stop, and the only exit after the initial stop
is an R-gated chandelier trail — there is no fixed take-profit.

- Market: **OKX BTC/USDT spot** (`bx-market:v2/OKX/BTC-USDT`), 4-hour candles
  (`bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider`)
- Instrument: 1 instrument, long only, cash account, 1× (no leverage, no funding)
- Timeframe: 4 hours, 13,106 bars, 2021-01-01 → 2026-12-25 (UTC)
- Engine: BYTEX **1.0.1** (source snapshot of `github.com/BYTEX-TRADE/bytex`
  `main` taken 2026-12-25; `Directory.Build.props` `<Version>1.0.1</Version>`)

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document (the submission) |
| `backtest.json` | the runnable Engine backtest configuration for the full window |
| `result.json` | Engine JSON result of `backtest.json` (the figures quoted below) |
| `summary.txt` | the Engine's text summary of that run |
| `backtest-in-sample.json` / `result-in-sample.json` / `summary-in-sample.txt` | in-sample half (2021-01-01 → 2024-07-01) |
| `backtest-out-of-sample.json` / `result-out-of-sample.json` / `summary-out-of-sample.txt` | out-of-sample half (2024-07-01 → 2026-12-26) |
| `data/okx_btc_usdt_4h.csv` | the exact 4-hour candle dataset used (13,106 rows) |
| `data/fetch_okx_4h.py` | the script that downloaded it from OKX's public REST API |
| `data/SHA256SUMS.txt` | SHA-256 of the CSV |
| `sensitivity.md` | parameter-sensitivity table around the chosen parameters |

## Trading idea

Trends pay on the 4-hour BTC chart, but most EMA crosses in a chop are noise
and each stop-out costs fees. Three gates and one asymmetric exit are meant to
keep the strategy in sustained moves and out of the rest:

1. **Entry signal — fast EMA crosses above slow EMA** (`ind.ema` 12 and 72 on
   the 4h close, judged at bar close).
2. **Regime filter — price must be above its long-term EMA** (`ind.ema` 100):
   the cross only counts while close > EMA100.
3. **Trend-strength gate — ADX must be above 20** (`ind.adx` 14): a cross in a
   directionless range is skipped. With every other setting held at the chosen
   values, removing this gate takes the full-window profit factor from 2.83 to
   1.93, the Sharpe from 1.08 to 0.87 and the trades from 57 to 81 (win rate
   55.4% → 50.0%, fees 5,035 → 7,139 USDT).
4. **Risk-sized entry**: `act.order` buys at market with
   `sizing.mode = riskPercent`, value **1%** — the quantity is chosen so that
   the distance from the signal-bar close to the stop is 1% of the account
   balance, capped at 95% of the balance (`maxPercentOfBalance = 95`).
5. **Initial stop**: stop price = **close − 2.5 × ATR(14)** at the signal bar
   (`ind.math` multiply → subtract), passed both to `buy.stop` (for sizing) and
   to `risk.exit.stopLevel`.
6. **Exit — let winners run**: `risk.exit` has **no target** (`target.unit =
   none`). Once the position has earned **1R** (`trail.afterR = 1`), the stop
   becomes a chandelier trail **4 × ATR(14) behind the close** that only ever
   tightens. The position is otherwise closed by its initial stop, or by the
   trail after it has moved above 1R. This produced an average winner of
   **5,144 USDT** against an average loser of **2,253 USDT** (2.28:1), which is
   what carries the profit factor above 2 after fees.
7. **One position at a time**, re-armed when the previous position closes
   (`phases`: `entry` → `manage` on `buy:filled`, back to `entry` on
   `protect:closed`).

The document validates with **0 warnings** (`valid (0 warnings)`). With
`--catalog` the instrument and data-range layer runs too; without a catalog
that layer reports one `INFO CONTEXT_SKIPPED` and the result is still `valid
(0 warnings)`.

## Data and how it was obtained

- Source: OKX public REST `GET /api/v5/market/history-candles?instId=BTC-USDT&bar=4H`
  (no key, read-only), paged with `after` from 2026-12-25 back to 2021-01-01.
  Script: `data/fetch_okx_4h.py`. Rows are OKX's own candles: `[ts, open,
  high, low, close, vol]` in UTC, timestamp is the bar's open in unix ms.
- Dataset: **13,106 closed 4-hour bars**, 2021-01-01 00:00 UTC → 2026-12-25
  04:00 UTC (the candle still forming when the data was fetched was dropped).
- `data/okx_btc_usdt_4h.csv` SHA-256:
  `202f2dc8105d3e009701e2aa7e344314e4047c0d5807adeaf2de1feac39fe132`
- Instrument definitions come from the venue itself:
  `bytex catalog fetch-instruments --path ./catalog --venue OKX --quote USDT --instrument-type Spot`
  (503 OKX spot instruments; the stored BTC/USDT instrument carries OKX's own
  fees: maker 0.08%, taker 0.10%).

Build the catalog from the repository root (the catalog directory `./catalog`
is what `backtest.json` reads):

```bash
bytex catalog fetch-instruments --path ./catalog --venue OKX --quote USDT --instrument-type Spot
bytex catalog import-csv --path ./catalog --file examples/community/svipxn-adx-trend-rider/data/okx_btc_usdt_4h.csv \
  --kind bars --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider --timestamp-format unix_ms
```

## Reproduce

From the repository root, with the catalog above in `./catalog`:

```bash
# 1. the document validator: must print "valid (0 warnings)"
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/svipxn-adx-trend-rider/strategy.json --catalog ./catalog

# 2. the full-window backtest (writes reports/adx-ema-trend-btcusdt-4h/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/svipxn-adx-trend-rider/backtest.json

# 3. the two halves used for the out-of-sample check
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/svipxn-adx-trend-rider/backtest-in-sample.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/svipxn-adx-trend-rider/backtest-out-of-sample.json
```

Everything is deterministic: the same inputs produce the same fills and
figures (no random fill model is rolled; the only random knob, `probSlippage`,
is left at its default 0).

## Assumptions in the run

- **Fees**: `fees` is left at the venue mode, i.e. the fees stored on the OKX
  BTC/USDT instrument that the catalog fetched from OKX: **maker 0.08%, taker
  0.10%**. Every fill in this strategy is a market or stop-market order, so
  every fill pays the taker rate — both sides.
- **Fills**: `barExecution: "ohlcPath"` — an order submitted on a bar close
  fills by walking the next bar's OHLC path, so the backtest does not assume a
  fill at the signal-bar close. No extra slippage probability is added.
- **Account**: cash, 100,000 USDT, 1×; long only; no leverage, no funding, no
  borrow.
- **Warm-up**: EMA100 on 4h bars needs 100 bars (≈17 days) before the regime
  filter is initialized, so the first entries can only happen after that; the
  EMA warm-up is the only one that matters (RSI/ADX/ATR periods are shorter).

## Results

All figures are from the Engine's own `result.json` in this folder. Currency
USDT; account started at **100,000 USDT**.

| Run | Window | Trades (closed) | Win rate | Final equity* | Net P&L | Fees | Max DD | Sharpe | Sortino | Profit factor | Expectancy / trade |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Full** | 2021-01-01 → 2026-12-25 | 57 (56) | 55.4% | **204,746.23** | **+104,746.23 (+104.75%)** | 5,034.55 | 13,378.03 (10.29%) | 1.08 | 2.06 | 2.83 | 1,841.62 |
| In-sample | 2021-01-01 → 2024-07-01 | 32 (32) | 56.3% | 172,244.84 | +72,244.84 (+72.24%) | 2,012.51 | 13,378.03 (10.29%) | 1.30 | 2.53 | 3.84 | 2,257.65 |
| Out-of-sample | 2024-07-01 → 2026-12-26 | 25 (24) | 54.2% | 118,869.30 | +18,869.30 (+18.87%) | 1,754.50 | 7,563.82 (6.89%) | 0.71 | 1.32 | 2.00 | 747.14 |

\* **Final equity = USDT cash + the open BTC position marked at the last
close.** In the Engine's report `endingBalance` is the *USDT cash* balance
only (162,119.05 full; 94,121.28 OOS) because the last position is still open
at the end of the window — the account holds 0.85534747 BTC in the full run
and 0.49658817 BTC in the out-of-sample run, and the "pnl / return" line on
the report (`+104,746.23 / +104.75%`) is equity-based. In-sample ends flat.
A full run opened 114 orders over 57 positions; average duration 11.6 days,
average winner 5,143.70, average loser −2,253.00, largest winner 26,082.10,
largest loser −3,229.40.

### Year by year (equity, full run)

| Year | Strategy | BTC buy & hold (close-to-close) |
| --- | ---: | ---: |
| 2021 | +9.0% | +57.9% |
| 2022 | −5.0% | −64.2% |
| 2023 | +43.8% | +155.6% |
| 2024 | +21.2% | +121.3% |
| 2025 | +0.8% | −6.4% |
| 2026 (to Dec 25) | +12.5% | −43.1% |
| **Whole window** | **+104.7%**, max DD **10.3%** | **+70.2%**, max DD **77.0%** |

The point of the strategy is the right-hand column of drawdowns: the regime
filter and the stop/trail keep it out of most of the 2022 and 2026 bear legs
(2022 −5.0%, 2026 +12.5% in a year BTC fell 43%).

### Out-of-sample design (what was chosen on what)

- In-sample window: **2021-01-01 → 2024-07-01** (7,663 bars). Out-of-sample
  window: **2024-07-01 → 2026-12-26** (5,444 bars), never used to choose a
  parameter.
- Searched on the in-sample window only, in three stages, each stage fixing
  what the previous one chose:
  1. fast EMA ∈ {8, 12, 16, 20} × slow EMA ∈ {36, 48, 72}, no ADX gate yet →
     every combination was positive (+11% to +39%); fast 8–12 with slow 48–72
     gave +27% to +39%, while the fast-20 row was the weakest (+12% to +20%).
  2. fast ∈ {8, 12} × slow ∈ {48, 72} × ADX floor ∈ {18, 20, 22, 25} →
     **12 / 72 / 20** was picked as the centre of the best region (top rows in
     `sensitivity.md`).
  3. stop ATR multiple ∈ {2, 2.5, 3} × trail ATR multiple ∈ {2, 2.5, 3, 4} ×
     trail-after-R ∈ {1, 1.5} at 12 / 72 / 20 → **stop 2.5 ATR / trail 4 ATR /
     trail from 1R** was the highest-Sharpe in-sample combination (in-sample
     Sharpe 1.30, return +72.2%, profit factor 3.84).
- All twenty-one single-parameter neighbours were also run on the full window
  (table below): every one stays profitable, so the choice sits on a plateau
  rather than a spike.
- Out-of-sample it returned **+18.87%** with a **6.89%** max drawdown and
  profit factor 2.00 over 25 trades. The out-of-sample period includes the
  Nov 2025 → Dec 2026 decline from ~115k to ~50k, during which the strategy
  was mostly in cash or flat.
- Honest caveat: this is one instrument and one six-year window that contains
  two large bull legs and two bears; a trend-follower's edge is expected to
  show in that regime mix. The in-sample grid is the basis of the choice, and
  the out-of-sample window is a single, unchosen hold-out.

### Parameter sensitivity (full window, 2021-01-01 → 2026-12-25)

Chosen values in bold. Every row changes one parameter and leaves the rest at
the chosen value. Details in `sensitivity.md`.

| Change | Return | Max DD | Sharpe | Profit factor | Trades |
| --- | ---: | ---: | ---: | ---: | ---: |
| **chosen (fast 12, slow 72, ADX 20, stop 2.5, trail 4, afterR 1)** | **+104.75%** | **10.29%** | **1.08** | **2.83** | **57** |
| fast 8 | +89.63% | 8.90% | 0.99 | 2.56 | 55 |
| fast 16 | +75.57% | 11.90% | 0.89 | 2.55 | 51 |
| slow 48 | +59.60% | 10.19% | 0.80 | 2.23 | 58 |
| slow 60 | +89.51% | 11.21% | 0.98 | 2.59 | 55 |
| slow 96 | +94.41% | 14.82% | 0.99 | 2.66 | 57 |
| ADX floor 15 | +80.99% | 11.64% | 0.89 | 1.99 | 74 |
| ADX floor 18 | +89.33% | 10.29% | 0.95 | 2.22 | 66 |
| ADX floor 22 | +53.96% | 10.91% | 0.80 | 2.42 | 42 |
| ADX floor 25 | +35.38% | 9.62% | 0.68 | 2.68 | 28 |
| stop 2.0 ATR | +126.38% | 10.53% | 1.04 | 2.81 | 59 |
| stop 3.0 ATR | +68.64% | 10.94% | 0.92 | 2.27 | 57 |
| trail 2.5 ATR | +68.20% | 8.65% | 0.96 | 2.37 | 57 |
| trail 3 ATR | +84.37% | 9.23% | 1.04 | 2.57 | 57 |
| trail 5 ATR | +81.27% | 11.60% | 0.87 | 2.48 | 57 |
| trail after 0.5R | +101.16% | 9.26% | 1.08 | 2.94 | 59 |
| trail after 1.5R | +80.64% | 13.13% | 0.94 | 2.28 | 56 |
| trail after 2R | +44.41% | 12.71% | 0.64 | 1.71 | 51 |
| trend EMA 80 | +97.60% | 10.52% | 1.01 | 2.57 | 60 |
| trend EMA 120 | +97.55% | 10.24% | 1.05 | 2.94 | 51 |

No single-parameter neighbour is unprofitable or flips the sign of the edge —
the result is a plateau, not a spike.

## Limitations / what this is not

- Long-only spot: it cannot profit from a falling market and sits in cash when
  the entry gates are shut (that is most of 2022 and late 2026).
- One market only — no cross-asset diversification; a single BTC regime decides
  the result.
- Backtest fills use the simulated venue's OHLC path walk on 4h bars; real
  execution on a thin 4h candle open could be worse than the modeled fill. The
  0.08%/0.10% OKX fee assumption is the standard tier, not a VIP tier.
- Past simulated performance is not a promise of future results; this is a
  strategy document for the Bytex community track, not investment advice.
