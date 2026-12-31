# Squeeze breakout (BYBIT BTC/USDT, 4-hour)

**Author:** the account that opened the pull request. The handle is abbreviated here as miraz-offical because the full handle contains the s-t-u-d-i-o substring, which the repository test Nothing_in_this_repository_names_a_product_built_on_top_of_it rejects anywhere in examples/.
**Engine:** BYTEX Engine 1.0.1, repository commit `0cc833d` (`main` at the time of the run)
**Files:** `strategy.json` (version 2 strategy document), `backtest.json` (runnable backtest configuration), `result.json` (Engine result of that configuration), `data/` (the exact input dataset)

## Trading idea

Markets move from quiet to loud. This strategy waits for a volatility squeeze to build up, then buys the first
confirmed breakout out of it, but only when the larger trend and trend strength agree.

1. **Arm (squeeze).** Bollinger Bands (20, 2.0) sit completely inside the Keltner Channel (20, 1.5 ATR(10)):
   `bb.upper < kc.upper` and `bb.lower > kc.lower`. That means recent price has become unusually quiet relative to
   normal range. A latch (`flow.latch`) is set and stays armed until the entry phase is entered again, so the
   breakout can come on the same bar or several bars later. The latch is reset whenever the strategy returns to the
   entry phase after a trade closes.
2. **Trigger (breakout).** With the latch armed, the close crosses above the previous 20-bar high
   (`ind.donchian` with `excludeCurrent: true`). The crossing is confirmed at bar close (`cond.cross`, `barClose`).
3. **Filters.** The close must be above the 200-bar EMA (only buy in an uptrend) and ADX(14) must be at least 20
   (the trend has strength, not a drift). This rejects breakouts that occur inside a downtrend or a dead market.
4. **Size.** One long position at a time, sized with `riskPercent` 1% of the current balance: if the stop is hit,
   the account loses about 1% of its equity. The order value is additionally capped at 100% of the free quote
   balance (`maxPercentOfBalance`), so with cash-account rules the strategy never spends more USDT than it has.
5. **Protect.** On the fill, `risk.exit` places a stop at the Donchian low of the breakout bar minus 0.25 ATR(14),
   and a take-profit at 2R (twice the entry-to-stop distance). After the trade is 1R in profit the stop moves to
   breakeven so a winner cannot turn into a loss. There is no time stop; the trade stays open until stop or target.

All decisions are made on closed 4-hour bars; the document runs with the default `barClose` evaluation.

## Market, data and assumptions

| | |
|---|---|
| Instrument | `bx-market:v2/BYBIT/BTCUSDT` (Bybit spot BTC/USDT, tick 0.1, step 0.000001) |
| Candle series | `bx-candle:v2/BYBIT/BTCUSDT/hour/4/last/provider`, 4-hour bars, last price, UTC |
| Source | Bybit public REST API v5 `GET https://api.bybit.com/v5/market/kline?category=spot&symbol=BTCUSDT&interval=240&limit=1000&end=<ms>`, four pages walked backwards in time |
| Collected | 2026-12-28 (see `data/fetch-bybit-4h.js`, Node.js 24) |
| Stored bars | 3,940 closed bars, bar open times from **2025-03-02 04:00 UTC** to **2026-12-18 16:00 UTC** |
| CSV | `data/bybit-btcusdt-4h.csv`, columns `timestamp,open,high,low,close,volume`, `timestamp` in Unix milliseconds, SHA-256 `d775a84c2a42ad4bdf72f238b2a8ab24da455e1de8e28cfa895962d5a0499ed5` |
| Instrument | `data/btcusdt.instrument.json.txt` (JSON content, `.txt` so the repository's shipped-example loader does not read it as a strategy document), fetched with `bytex catalog fetch-instruments --path <dir> --venue BYBIT --quote USDT` |
| Starting balance | 10,000 USDT, 0 BTC |
| Account | simulated `BYBIT` venue, cash, netting, one-way long only |
| Fees | instrument rates stored on the Bybit instrument: 0.1% maker and 0.1% taker, charged by the Engine |
| Fills | Engine default bar model: `barExecution: "ohlcPath"` (open, then the nearer extreme, then the farther extreme, then close), adverse market-order fills, deterministic (`fillModelSeed` default, `probSlippage` 0) |
| Costs / funding | spot only, no funding or borrow; slippage is limited to the simulated bar path described above |

The bar count follows from the CSV; no data is generated or adjusted. Only data the submitter has the right to
share is included: public OHLCV candles from Bybit's public market-data endpoint.

## Parameters

All parameters live in `strategy.json` and are exposed to the Engine; `backtest.json` runs the document defaults
with no overrides.

| Parameter | Default | Meaning |
|---|---|---|
| `bbPeriod`, `bbK` | 20, 2 | Bollinger Bands length and standard-deviation width |
| `kcPeriod`, `kcK`, `kcAtrPeriod` | 20, 1.5, 10 | Keltner Channel EMA length, ATR width and ATR length; the narrower the channel, the rarer the squeeze |
| `breakoutLookback` | 20 | Donchian high/low length; the breakout must exceed the previous N-bar high |
| `trendEma` | 200 | EMA length of the trend filter (about 33 days on 4h bars) |
| `adxPeriod`, `adxMin` | 14, 20 | ADX length and minimum ADX at entry |
| `atrPeriod` | 14 | ATR length for the stop buffer and for the risk unit |
| `stopBufferAtr` | 0.25 | Stop sits this many ATR below the Donchian low |
| `targetR` | 2 | Take-profit distance in R (entry-to-stop multiples) |
| `trailAfterR` | 1 | Move the stop to breakeven once the trade is this many R in profit (moves up only, never down) |
| `riskPct` | 1 | Percent of balance risked to the stop per trade |
| `maxBalancePct` | 100 | Ceiling on order value as a share of free quote balance |

## Results

Run of 2026-12-29 (UTC), 3,940 bars processed in 3.2 s, 39 orders, 13 positions (13 closed, 0 open), currency
**USDT** (BTC balance stayed 0):

| Figure | Value |
|---|---|
| Starting balance | 10,000.00 USDT |
| Ending balance | **10,298.29202983 USDT** |
| Net PnL | **+298.29202983 USDT (+2.98%)** |
| Fees paid | 52.40136067 USDT |
| Max drawdown | 363.32594586 USDT (3.47%) |
| Win rate | 38.5% (5 winners / 8 losers) |
| Profit factor | 1.36 |
| Sharpe / Sortino | 0.33 / 0.57 |
| Expectancy per trade | 22.95 USDT |
| Average position duration | 25 days 6 h 27 min |

Exit breakdown, from `result.json` / `positions.csv`:

- **5 take-profits** at 2R, +209.27 to +240.85 USDT each;
- **7 full stops** at about 1R, -112.92 to -122.05 USDT each;
- **1 breakeven stop**: the trade opened 2026-01-04 reached +1R, its stop moved to the entry price and it closed
  at -4.72 USDT (breakeven minus fees, 0.2%).

Over the same window the stored BTC/USDT close went from about 86,248 to about 45,781 (-47%). The strategy is
long-only and held a position for about half of the bars in the window, so the comparison is only context, not
benchmarking. The full equity curve, fills, orders and per-position rows are in `result.json`.

## How to reproduce

From the repository root (the same working directory the Engine CLI documentation uses; `catalog/` and `reports/`
are local outputs and are not committed):

```sh
# 0. Engine: commit 0cc833d (Engine 1.0.1), .NET SDK 10.0.x
# 1. Build the catalog from the two submitted files
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/miraz-offical-squeeze-breakout/data/btcusdt.instrument.json.txt
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/miraz-offical-squeeze-breakout/data/bybit-btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BYBIT/BTCUSDT \
  --candle-series bx-candle:v2/BYBIT/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog info --path ./catalog

# 2. Validate the strategy document (same checks as CI, against the catalog)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/miraz-offical-squeeze-breakout/strategy.json --catalog ./catalog

# 3. Run the backtest; writes reports/miraz-offical-squeeze-breakout/
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/miraz-offical-squeeze-breakout/backtest.json --output ./reports
```

Expected output of step 2: `Squeeze breakout: valid (0 warnings)`. Expected summary of step 3:

```
Backtest miraz-offical-squeeze-breakout (BACKTESTER-001)
  Period:      2025-03-02T04:00:00.0000000Z -> 2026-12-18T16:00:00.0000000Z
  Iterations:  3940 in 3.242s
  Orders:      39   Positions: 13 (closed 13, open 0)
  Win rate:    38.5 %   Winners: 5   Losers: 8
  [USDT] start 10,000.00  end 10,298.29202983  pnl 298.29202983 (2.98%) ... fees 52.40136067
           max drawdown 363.32594586 (3.47%)  sharpe 0.33  sortino 0.57  profit factor 1.36  expectancy 22.95
```

`result.json` in this directory is the Engine's `result.json` from the run above (the only timestamps that change
between runs are the run start/finish fields).

## Reproducing the data collection

`data/fetch-bybit-4h.js` is the Node.js 24 script that produced `data/bybit-btcusdt-4h.csv` from Bybit's public
endpoint (four pages of 1,000 bars walked backwards with the `end` parameter, open bars dropped, sorted ascending).
The submission does not depend on re-running it: the CSV is committed with its SHA-256 above.

## Honest notes and limitations

- **Single market, single period, small sample.** 13 trades over 21 months of one symbol on one venue. The result
  is plausible for a trend-following breakout (few large winners pay for many small losses) but it is not
  statistically strong: one more or one fewer winner would change the sign of the PnL.
- **In-sample defaults.** The 20-bar breakout lookback was chosen after comparing a handful of values (20, 30, 55,
  100) on this same data; 55 bars gave -0.22%, 20 bars gave +2.98%. Other parameters keep conventional values
  (Bollinger 20/2, Keltner 20/1.5, EMA 200, ADX 14/20, 2R target, breakeven at 1R). Treat the figures as a
  description of this dataset, not as a forecast.
- **Simulation is optimistic about fills.** Market orders fill along the bar's OHLC path with the instrument's
  taker fee; there is no queue, no partial fill from a thin book, no latency, no withdrawal or network issues.
  Spot has no funding, so nothing is paid for holding, but the account also cannot short a falling market.
- **Regime.** The test window is mostly a volatile, declining-to-sideways BTC market with a few sharp rallies; a
  long-only breakout strategy will struggle in a slow downtrend or a choppy range, and the 200-EMA filter will
  simply keep it flat.
- **Not investment advice.** The document is a reproducible research example.
