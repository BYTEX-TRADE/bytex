# FVG mitigation in an uptrend (OKX BTC-USDT, 4-hour)

A long-only community strategy submitted as a version 2 Bytex strategy document. It waits for a bullish fair value gap (FVG) in an established uptrend, rests a limit order at the gap midpoint, and manages the trade with a 2 ATR stop, a 2R target and an 18-bar time stop.

## Files

| File | Purpose |
| --- | --- |
| `strategy.json` | The Bytex strategy document (schema 2.0), with parameters, nodes and edges. |
| `backtest.json` | Runnable Engine backtest configuration used for the reported result. |
| `result.json` | The Engine's JSON result from that configuration. |
| `fetch_okx_4h.py` | Small public-API helper that rebuilds the exact input CSV and checksum described below. |

## Idea

A three-candle bullish fair value gap exists when the current bar's low is above the high from two bars earlier: `low[t] > high[t-2]`. The untraded range is treated as an imbalance that price may revisit. Only gaps that open in a confirmed uptrend are considered:

- `close > EMA(50)` and `EMA(50) > EMA(200)`;
- the gap bar is bullish (`close > open`) and closes above the previous bar's high;
- the gap is at least `0.15 × ATR(14)`.

When those conditions are true at a bar close, the strategy places a GTC **buy limit** at the gap midpoint, `high[t-2] + 0.5 × (low[t] - high[t-2])`. The order is only sent while flat and expires after **4 bars** (`cancelAfterBars`). A resting order blocks another entry until it fills, expires or is skipped; after an exit the next signal can be evaluated on a later bar.

On a fill, `risk.exit` places the protective **stop 2.0 ATR below the fill** and the **target 2.0R above it** (where 1R is the entry-to-stop distance, so the target is 4 ATR above the fill). Positions are also closed at the close of the 18th bar in the trade. There is no trailing stop, no averaging and no pyramiding. The target is a maker limit order; the stop and the time stop leave as market orders.

Entry sizing risks **1% of account equity** per trade using the entry-to-stop distance, capped at 100% of balance (cash spot, no leverage). At entry the sizing stop input is `entryPrice − 2 × ATR(14)`; `risk.exit` re-derives its own stop and target from the actual fill.

### Parameters

| Name | Value | Meaning |
| --- | ---: | --- |
| `gapAtr` | 0.15 | Minimum gap size as a multiple of ATR(14) |
| `stopAtr` | 2.0 | Initial stop distance below the fill, in ATR(14) |
| `targetR` | 2.0 | Target distance in multiples of risk (R) |
| `validBars` | 4 | Bars the resting limit entry stays alive |
| `timeStopBars` | 18 | Bars after entry before a market close |
| `riskPct` | 1.0 | Percent of account equity risked per trade |

The 4-bar expiry is deliberate: the idea is the first mitigation of a fresh gap by the following bars, not an order that waits indefinitely for a stale gap to be revisited. The expiry, stop, target and time-stop values were checked for sensitivity locally before submission. They were not pre-registered against an untouched holdout: 2023-2025 was also inspected during development, so the figures below are an in-sample backtest rather than a clean out-of-sample test.

## Market, data and assumptions

- **Instrument, venue:** `bx-market:v2/OKX/BTC-USDT`, OKX spot, quote currency USDT. From the OKX instrument catalog: tick `0.1`, quantity increment `0.00000001`, minimum quantity `0.00001`, **maker fee 0.08%**, **taker fee 0.10%**. Cash account, no leverage, no funding.
- **Candle series:** `bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider`, 4-hour bars aligned to 00:00, 04:00, ..., 20:00 UTC.
- **Window:** bars timestamped **2018-01-11 08:00 UTC through 2025-12-31 20:00 UTC**, 17,470 bars. Timestamps are bar open times; the final bar closes at 2026-01-01 00:00 UTC. Trading starts after the 200-EMA/ATR warm-up on the available history.
- **Source:** OKX public market-data API, `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H&limit=100&after=<ms>`, fetched through the helper on 2026-12-24 UTC. Only public candle data is used; the CSV is not committed. `fetch_okx_4h.py` iterates backwards from 2026-01-01 UTC and writes the six columns `timestamp,open,high,low,close,volume` with millisecond Unix timestamps.
- **Input CSV:** 17,470 rows plus header, 1,014,757 bytes, SHA-256 `0f9c70fdc7c456095492d3c2873a40bd7e5e81239aeb8b2f4fbffd6a78870208`. The helper downloads the same public candles; OKX may revise recent bars over time, so compare the checksum before rerunning.
- **Starting balance:** 10,000 USDT.
- **Simulation:** Bytex's built-in bar backtester at Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, run ID `vanmuse-fvg-mitigation-okx-4h-2018-2025`. Signals are evaluated at bar close; orders work from the next bar. Entries and targets that trade through the resting limit fill at the limit as maker; the stop and time stop are market orders and pay the taker fee. No live trading or order-book replay is claimed. Fee and fill behavior are the Engine's documented simulation rules, not a custom fill model.

## Reported result

From `result.json` (all values USDT unless stated):

| Figure | Value |
| --- | ---: |
| Starting / ending balance | 10,000.00 / 12,144.66081118 |
| Total PnL | +2,144.66081119 (+21.4466%) |
| Closed trades | 61 (33 winners, 28 losers), 0 open |
| Win rate | 54.10% |
| Profit factor | 1.7069 |
| Expectancy per trade | +35.16 |
| Average winner / average loser | +156.93 / −108.35 |
| Total commissions | 405.39013695 |
| Maximum drawdown | 914.42147463 (7.5539%) |
| Sharpe / Sortino | 0.5853 / 0.9417 |
| Exits | 17 target, 22 stop, 22 time stop |
| Average trade duration | about 44.85 hours |
| Orders / fills | 346 orders / 122 fills (61 long entries, 61 exits) |

All 61 entries filled as maker limit orders. Of the 61 exits, 17 targets filled as maker limit orders; the 22 per-trade stops and 22 time stops filled as taker market orders.

## Reproduce

Run from the repository root. The configuration expects the catalog at `./catalog` and writes to `./reports`; both paths are relative to the working directory.

```sh
mkdir -p catalog
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
python3 examples/community/vanmuse-fvg-mitigation/fetch_okx_4h.py ./okx-btc-usdt-4h-2018-2025.csv
sha256sum ./okx-btc-usdt-4h-2018-2025.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx-btc-usdt-4h-2018-2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document ./examples/community/vanmuse-fvg-mitigation/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config ./examples/community/vanmuse-fvg-mitigation/backtest.json \
  --output ./reports
```

The Engine writes `./reports/vanmuse-fvg-mitigation-okx-4h-2018-2025/result.json`. A second run in the same environment reproduced the same currencies, trades, orders, fills, positions and equity curve; only wall-clock fields such as `runStarted`, `runFinished` and `elapsedSeconds` differ.

## Limitations

This is a single-market, single-timeframe, long-only spot backtest with 61 closed trades over eight years, which is a small sample. It does not test other symbols, leverage, funding, live execution latency or order-book queue position. The result is historical simulation, not investment advice or evidence of future returns. The strategy was written from scratch for this contribution and is provided under the repository's Apache-2.0 license.
