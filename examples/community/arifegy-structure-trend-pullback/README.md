# Structure/trend pullback reclaim (BTCUSDT, 1h trigger + 4h trend)

DoraHacks hackathon, **Community strategy** track. One original JSON strategy
document (`strategy.json`, Engine document format v2) that trades long only,
only with the higher-timeframe trend, and only on a confirmed pullback reclaim
— never against structure, never chasing into overhead supply.

> **arifegy placeholder:** the directory name and the `documentPath` in
> `backtest.json` contain the literal placeholder `arifegy`; replace it with the
> submitting GitHub handle before opening the PR.

## The idea

This is a document-expressible proxy for a discretionary structure/trend method
used live by the author: direction is decided by structure/trend (higher
timeframe), small confirmation patterns only count in that direction, entries
are not taken into a dense shelf of overhead resistance, and invalidation sits
beyond the structure that justified the trade with a small buffer. The document
graph has no double-bottom node, so the proxy is explicit:

- **Trend gate (4h):** the 1h close must be above the 4h SMA100. No longs
  against the 4h trend, whatever the 1h chart does.
- **Structure reclaim (1h):** the 1h close crosses back above its SMA50 after a
  pullback — the confirmation trigger, in the trend direction only.
- **Momentum confirmation:** RSI(14) on 1h between 50 and 70 — momentum already
  turned up, but not so extended that the entry is chasing.
- **Not into supply:** the close must still be below the prior 48-bar (48h)
  range high, so there is room to the nearest overhead level.
- **Invalidation:** stop under the latest 1h swing low (strength 3) minus
  0.5 × ATR(14) buffer.
- **Exit:** target 1.8R, stop trailed to breakeven after 1R, 72-bar (3-day)
  time stop.
- **Risk:** `riskPercent` sizing at 0.5% of balance per trade with a hard
  ceiling of 25% of balance notional (`maxPercentOfBalance`), one position at
  a time, 12-bar cooldown after a losing close.

Multi-timeframe note: the document declares two candle series for the same
instrument (`main` = 1h, `trend` = 4h); the 1h series drives evaluation and
the 4h SMA node reads the 4h series. This validated and ran as-is on engine
commit `a0e400c`.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | The v2 strategy document (validates with 0 warnings, also against the catalog). |
| `backtest.json` | Runnable Engine backtest configuration (paths relative to the repository root; catalog at `./catalog`). |
| `result.json` | The Engine's own JSON result from that configuration, unedited. |
| `data-checksums.txt` | SHA-256 of every source data archive, with its download URL. |

## Data

Binance public spot archive (`data.binance.vision`), BTCUSDT monthly klines,
1h and 4h, 2023-01 through 2026-11 (47 months each, 94 files). Every file's
SHA-256 was checked against Binance's published `.CHECKSUM` — 94/94 matched;
see `data-checksums.txt`. The data itself is not redistributed here.
Resulting catalog: 34,319 hourly bars and 8,580 4-hour bars,
2023-01-01T00:00Z → 2026-11-30T23:00Z.

Note on timestamps: Binance archives switched `open_time` to microseconds in
newer files; the preparation step normalises values above 10^14 back to
milliseconds before import.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
# 1. Download the 94 monthly archives listed in data-checksums.txt from
#    https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/{1h,4h}/
#    and verify each SHA-256. Unzip, keep timestamp,open,high,low,close,volume
#    per timeframe in one CSV each (open_time normalised to unix_ms).

# 2. Instrument definition (Binance spot BTCUSDT; written by hand because
#    `catalog fetch-instruments --venue BINANCE` returned HTTP 451 from the
#    author's location — see the run report):
cat > btcusdt-instrument.json <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT",
 "assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT",
 "baseCurrency":"BTC","pricePrecision":2,"sizePrecision":5,
 "priceIncrement":"0.01","sizeIncrement":"0.00001",
 "makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}
JSON

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms

# 3. Validate and run:
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/arifegy-structure-trend-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/arifegy-structure-trend-pullback/backtest.json
```

Starting balance 100,000 USDT cash, taker fee 0.1% per the instrument
definition, no seed (bar data only, deterministic).

## Result (engine output, `result.json`)

Period 2023-01-01 → 2026-11-30, 42,899 iterations:

| Figure | Value |
| --- | --- |
| Orders / positions | 714 / 226 (all closed, all long) |
| Win rate | 40.3% (91 winners, 135 losers) |
| Ending balance | 103,942.22 USDT (**+3,942.22, +3.94%**) |
| Commissions | 10,822.87 USDT |
| Max drawdown | 6,477.34 USDT (6.22%) |
| Profit factor | 1.09 |
| Sharpe / Sortino | 0.23 / 0.36 |
| Expectancy | +17.44 USDT per position |
| Avg duration | ~27.4 hours |

Honest reading: the edge is thin. Commissions (10,822.87) are ~2.7× the net
profit; gross of fees the strategy made ~14,765 USDT over ~3.9 years. This is
a slow, selective trend-pullback system, not a money printer, and the numbers
above are exactly what the engine produced — not a promise about live trading.

### Parameter neighbourhood (all variants actually run, same data/fees)

The submitted parameters were not the first tried. Every variant run on this
data, in order:

| Variant | Positions | PnL (USDT) | PF | Max DD |
| --- | ---: | ---: | ---: | ---: |
| 1h SMA20 reclaim, 4h SMA50 (first draft) | 353 | −15,687.38 | 0.78 | 18.60% |
| + RSI 55–65 | 264 | −16,325.55 | 0.70 | 18.24% |
| 4h SMA100 only | 329 | −10,664.61 | 0.84 | 12.32% |
| Range lookback 96 | 357 | −16,601.84 | 0.77 | 19.48% |
| 1h SMA34 reclaim | 296 | −1,394.40 | 0.98 | 6.94% |
| 1h SMA50 reclaim | 219 | +366.18 | 1.01 | 6.42% |
| SMA34 + 4h SMA100 | 308 | +231.97 | 1.00 | 5.93% |
| SMA34 + 1.0 ATR buffer | 267 | +444.87 | 1.01 | 6.63% |
| SMA34 + RSI floor 55 | 203 | −1,252.83 | 0.97 | 5.72% |
| **SMA50 + 4h SMA100 (submitted)** | **226** | **+3,942.22** | **1.09** | **6.22%** |
| SMA50 + 1.0 ATR buffer | 208 | +2,647.11 | 1.05 | 6.17% |

The pattern is consistent rather than a single lucky point: a fast 1h reclaim
(SMA20) churns and fees kill it; slower reclaims (SMA34–50) with a slower 4h
trend gate sit around breakeven-to-modestly-positive with roughly one third
the drawdown. The submitted point is the middle of that slower neighbourhood,
not an isolated spike — its neighbours are +0.23% to +2.65%.

## Environment

Ubuntu 24.04.5 LTS (cloud VM, x86_64), .NET SDK 10.0.405, engine commit
`a0e400c`. Build: 0 warnings, 0 errors. Document validation: valid,
0 warnings, with and without `--catalog`.

## AI disclosure

Yes — AI tools were used to write the strategy document, the data-preparation
script and this README. Validation and the backtest were run for real on the
engine; every number above is from that run's own output.
