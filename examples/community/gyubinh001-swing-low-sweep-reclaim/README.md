# Swing-low sweep reclaim

Long-only reversion after a liquidity sweep of the last confirmed swing low, on
1-hour OKX BTC-USDT spot bars.

## Idea

Stop orders cluster under obvious swing lows, and a bar that trades below one
and closes back above it has taken that liquidity and found buyers. The rule
buys that reclaim — but only when the bar rejected the low with a long lower
wick, only while price is above its 200-hour EMA (a pullback in an uptrend),
and only when no losing trade is still in its cooldown.

- **Market / timeframe:** OKX `BTC-USDT` spot
  (`bx-market:v2/OKX/BTC-USDT`), 1-hour bars
  (`bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`), one evaluation at each bar
  close.
- **Swing low:** `level.swing` (strength 3) holds the last confirmed pivot low —
  a bar whose low is lower than the three bars on each side of it.
- **Entry (all on the closed bar):**
  - *sweep*: the bar's low trades below the swing low (`bars.low < swing.low`);
  - *reclaim*: the bar's close is back above the swing low (`bars.close > swing.low`);
  - *pin bar*: bullish pin bar — lower wick at least 0.5 of the bar's range, body at most 0.35 of it;
  - *trend*: close is above EMA(200);
  - *cooldown*: not within 24 bars of a losing close (`risk.cooldown`, losses only).
  When all hold, a market buy is sent (`onlyWhenFlat`, one position at a time).
- **Exit (`risk.exit`):** stop at the swept swing low minus 0.25 × ATR(14);
  target 2R; after +1R the stop moves to breakeven; a 48-bar time stop closes
  anything still open.
- **Sizing / risk:** `riskPercent` 0.5% of the balance at the stop distance,
  capped at 20% of the balance notional per entry. One position at a time.

All eleven parameters are document parameters and can be swept without editing
the graph: `swingStrength` 3, `wickRatio` 0.5, `bodyMax` 0.35, `trendPeriod`
200, `atrPeriod` 14, `stopBufferAtr` 0.25, `targetR` 2, `timeStopBars` 48,
`cooldownBars` 24, `riskPct` 0.5, `maxPctOfBalance` 20.

## Data

Real market data, not a synthetic sample:

- **Source:** OKX public REST, `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after=<ms>&limit=100`
  (no key; pages of 100, `confirm == 1` bars only). The loop is in the appendix.
- **Period:** 2024-01-01T00:00:00Z → 2026-12-24T15:00:00Z, **26,128** one-hour bars.
- **File:** `okx_btcusdt_1h.csv`, columns `timestamp,open,high,low,close,volume`
  (timestamp `unix_ms`, volume in BTC), SHA-256
  `894dc061b7b8f0111d051c2a22f4232475b81003ddc4edf4765fbf6e63596b29`.
- **Instrument:** `bx-market:v2/OKX/BTC-USDT` — spot, tick 0.1, lot 0.00000001,
  min size 0.00001 BTC, maker fee 0.0008 / taker fee 0.001 (OKX tier-1 defaults
  taken from the adapter, `docs/integrations/okx.md`).
- **Engine:** commit `0cc833d`, Engine 1.0.1.

## Reproduce

From the repository root, with the CSV and instrument JSON above:

```sh
# 1. build the catalog
bytex catalog add-instrument --path ./catalog --file okx_btcusdt_instrument.json
bytex catalog import-csv --path ./catalog --file okx_btcusdt_1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms

# 2. validate the document
bytex documents validate \
  --document examples/community/gyubinh001-swing-low-sweep-reclaim/strategy.json \
  --catalog ./catalog

# 3. run the backtest
bytex backtest \
  --config examples/community/gyubinh001-swing-low-sweep-reclaim/backtest.json \
  --output ./reports
```

The validator prints `Swing-low sweep reclaim: valid (0 warnings)`. The run
writes `reports/gyubinh001-swing-low-sweep-reclaim/result.json`; the
`result.json` beside this README is that file. Running the same configuration
again reproduced every figure below exactly (same balance, PnL, commissions,
drawdown, trades and positions).

The instrument JSON used for the catalog is:

```json
{"kind":"CurrencyPair","id":"bx-market:v2/OKX/BTC-USDT","rawSymbol":"BTC-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":1,"sizePrecision":8,"priceIncrement":"0.1","sizeIncrement":"0.00000001","multiplier":"1","lotSize":"0.00000001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.0008,"takerFee":0.001,"eventTime":0,"createdTime":0}
```

## Reported figures (check these in `result.json`)

Starting balance 100,000 USDT; 2024-01-01T00:00Z → 2026-12-24T15:00Z; 26,128
bars.

| Figure | Value |
| --- | --- |
| Orders | 351 |
| Positions | 116 (116 closed, 0 open) |
| Win rate | 22.4% (26 winners, 90 losers) |
| Average winner / loser | +157.59 / −117.37 USDT |
| Largest winner / loser | +653.56 / −343.37 USDT |
| Total PnL | **−6,466.16 USDT (−6.47%)** |
| Commissions | 4,393.90 USDT |
| PnL before commissions | −2,072.26 USDT (−2.07%) |
| Max drawdown | 6,494.65 USDT (6.49%) |
| Ending balance | 93,533.83900198 USDT |
| Sharpe / Sortino | −1.76 / −2.29 |
| Profit factor | 0.39 |
| Expectancy per trade | −55.74 USDT |
| Avg duration | 5h 21m |
| Exits | 88 stop, 25 target (2R), 3 time stop |

By calendar year (from the opened positions in `result.json`):

| Year | Trades | Win rate | PnL |
| --- | ---: | ---: | ---: |
| 2024 | 45 | 22.2% | −2,805.28 USDT |
| 2025 | 45 | 22.2% | −1,784.75 USDT |
| 2026 | 26 | 23.1% | −1,876.13 USDT |

## Honest read

**On this data the setup has no edge, and the result is reported as it came
out.** Before commissions the rule loses 2.07%; with 0.1% taker commission on
each side it loses 6.47%. The 22.4% win rate is below the 33% that a 2R target
needs to break even, and the average winner (+157.59) is only 1.34× the average
loser (−117.37), not 2×, because many winners take the breakeven trail or the
time stop.

One-factor variants were run **after** the baseline was seen, so they are
exploratory and not a pre-registered grid. None turned the result positive, gross
or net:

| Variant | Trades | Win rate | Net PnL | Commissions | Before commissions |
| --- | ---: | ---: | ---: | ---: | ---: |
| baseline | 116 | 22.4% | −6,466 USDT | 4,394 | −2,072 USDT |
| `trendPeriod` 50 | 81 | 24.7% | −3,973 USDT | 3,094 | −879 USDT |
| `swingStrength` 5 | 83 | 24.1% | −4,734 USDT | 3,175 | −1,558 USDT |
| `swingStrength` 8 | 67 | 25.4% | −4,623 USDT | 2,548 | −2,076 USDT |
| `targetR` 1.5 | 118 | 28.8% | −5,909 USDT | 4,456 | −1,453 USDT |
| `targetR` 3 | 113 | 18.6% | −5,844 USDT | 4,305 | −1,540 USDT |
| `stopBufferAtr` 0.5 | 114 | 26.3% | −6,498 USDT | 4,282 | −2,216 USDT |
| `stopBufferAtr` 0 | 116 | 16.4% | −6,843 USDT | 4,379 | −2,465 USDT |
| `timeStopBars` 24 | 117 | 23.1% | −6,236 USDT | 4,432 | −1,804 USDT |
| `timeStopBars` 96 | 116 | 21.6% | −6,831 USDT | 4,374 | −2,457 USDT |
| `wickRatio` 0.3 / `bodyMax` 0.6 (pin bar nearly off) | 183 | 20.2% | −12,407 USDT | 6,752 | −5,656 USDT |
| `cooldownBars` 1 | 140 | 21.4% | −8,792 USDT | 5,228 | −3,564 USDT |
| `trendPeriod` 500 | 134 | 25.4% | −6,641 USDT | 5,078 | −1,563 USDT |

What this does and does not say: the stop is at the swept low, a level every
other participant can see, and on 1-hour BTC bars the reclaim is not a reliable
turn — 88 of 116 trades stopped there. Removing the pin-bar filter makes it
worse, so the filter is not the problem; the setup itself does not pay at these
fees. A strategy with a similar shape would need a slower timeframe or a
cheaper fill to have a chance.

## Appendix — data acquisition

```python
import json, subprocess, time, datetime
start = int(datetime.datetime(2024, 1, 1, tzinfo=datetime.timezone.utc).timestamp() * 1000)
end   = int(datetime.datetime(2026, 12, 25, tzinfo=datetime.timezone.utc).timestamp() * 1000)
after, rows = end, {}
while True:
    url = f"https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=1H&after={after}&limit=100"
    d = json.loads(subprocess.run(["curl", "-s", "-m", "30", url], capture_output=True, text=True).stdout)
    data = d["data"]
    if not data:
        break
    for x in data:
        ts = int(x[0])
        if x[8] == "1" and start <= ts <= end:
            rows[ts] = (ts, x[1], x[2], x[3], x[4], x[5])
    after = int(data[-1][0])
    if after <= start:
        break
    time.sleep(0.12)
with open("okx_btcusdt_1h.csv", "w") as f:
    f.write("timestamp,open,high,low,close,volume\n")
    for ts in sorted(rows):
        f.write(",".join(str(v) for v in rows[ts]) + "\n")
```

This script was re-run on 2026-12-24 UTC and reproduced the same file (same
SHA-256, 26,128 rows).
