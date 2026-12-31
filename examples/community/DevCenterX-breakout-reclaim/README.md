# 55-day breakout with exit-price reclaim re-entry

Long-only BTCUSDT spot strategy document (Engine version 2 JSON) for the
community strategy track. Market: BTCUSDT spot, daily bars, imported as
`SIM` bars for the backtest. No C# and no plugin nodes: only built-in
document nodes.

## Idea

A plain breakout rule has an awkward moment right after it exits: the base
signal is often still true, so a naive document immediately re-enters at
whatever price it just left, paying fees to undo its own stop. This
strategy makes re-entry a separate, position-aware decision instead.

It is a three-phase state machine (`seek` → `manage` → `watch`):

1. **Seek** — a first entry needs a fresh breakout: the daily close crosses
   above the highest high of the prior 55 bars (`level.range`,
   `excludeCurrent`) while price is above EMA(200).
2. **Manage** — the position is protected (below). No new entries.
3. **Watch** — after any exit, the base breakout signal is disabled for
   5 bars. The only way back in is **one reclaim entry**: price must first
   fall below the exact price this strategy last exited at
   (`data.position:lastExitPrice`) and then close back above it, with the
   EMA(200) trend gate still on and `lastExitBarsAgo ≤ 5`. If 5 bars pass
   without a reclaim, the strategy returns to `seek` and waits for a fresh
   breakout.

The reclaim rule is the point of the submission: it treats a stop-out that
price immediately takes back as a shakeout worth one more attempt, and a
stop-out that price does not take back as information to stand aside —
instead of re-firing the same signal that just failed. The ablation below
measures what that rule cost on this window rather than asserting it helps.

## Risk rules (every entry, first or reclaim)

- Sizing: `riskPercent` 0.5% of balance to the stop, notional capped at
  25% of the free balance (`maxPercentOfBalance`). One position at a time
  (`onlyWhenFlat`).
- Stop: 2 × ATR(14) below the fill (`risk.exit`, anchor `entry`).
- No fixed target. After +1R the stop trails 2 × ATR behind the close and
  never loosens.
- Time stop: 90 bars.
- Circuit breaker: no new entry once the UTC day's realised loss reaches
  2% of the free balance (`risk.dailyLoss`).

Daily bars are deliberate: at this timeframe a 2 ATR stop is several
percent, so the 0.1% fee is small next to the risk unit. The same style of
rule on 1h/4h bars trades far more often for a much smaller ATR and fees
dominate; that is why this document is daily.

## Data

Public Binance spot BTCUSDT 1d monthly archives, 2023-01 through 2025-12
(1,096 daily bars, 2023-01-01 to 2025-12-31 UTC), from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/`.
`fetch-data.sh` downloads the 36 zips, verifies each against the SHA-256
Binance publishes beside it, and writes `btcusdt-1d.csv`
(`timestamp,open,high,low,close,volume`, unix milliseconds).
`data-checksums.txt` holds the SHA-256 of the 36 zips used here; the
generated CSV hashes to
`bc1c15a67dfb9696cc1e5eaffbc95c3fc62038c26ee49a0b2ebc2a782a9ec30d`.
The data itself is not redistributed in this folder.
`btcusdt-sim.json` is the SIM instrument definition (price precision 2,
size precision 6, maker/taker fee 0.1% each).

Backtest assumptions in `backtest.json`: cash account, 100,000 USDT start,
no BTC, `ohlcPath` bar execution, instrument fees 0.1% maker/taker, no
slippage model beyond the simulated venue's bar fills. Fees are therefore
modelled; spread and slippage on a real venue are not.

## Reproduce

From the repository root, with the .NET 10 SDK:

```sh
bash examples/community/DevCenterX-breakout-reclaim/fetch-data.sh ./market-data-devcenterx-breakout-reclaim
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog-devcenterx-breakout-reclaim --file examples/community/DevCenterX-breakout-reclaim/btcusdt-sim.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-devcenterx-breakout-reclaim --file ./market-data-devcenterx-breakout-reclaim/btcusdt-1d.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/DevCenterX-breakout-reclaim/strategy.json --catalog ./catalog-devcenterx-breakout-reclaim
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/DevCenterX-breakout-reclaim/backtest.json --output ./reports
```

Run on engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` with
.NET SDK 10.0.100. Validation output:

```
55-day breakout with exit-price reclaim re-entry: valid (0 warnings)
```

The backtest was run twice; both runs produced identical figures (only the
elapsed time differed). The engine writes
`reports/devcenterx-breakout-reclaim/result.json`; the copy from that run
is committed here as `result.json`.

## Result (2023-01-01 → 2025-12-31, 1,096 daily bars)

| Figure | Value |
| --- | ---: |
| Orders / fills | 28 / 28 |
| Positions (closed / open) | 14 (14 / 0) |
| Win rate | 50.0% (7 winners, 7 losers) |
| Start → end (USDT) | 100,000.00 → 103,230.99909869 |
| Net P&L | +3,230.99909869 USDT (+3.23%) |
| Fees | 216.23793192 USDT |
| Max drawdown | 2,119.11414529 USDT (2.02%) |
| Profit factor | 2.02 |
| Expectancy | +230.79 USDT per position |
| Average duration | ~16.3 days |

All 14 positions exited on the (trailing) stop; none hit the time stop and
none was open at the end. A reviewer can check the ending balance, fees and
drawdown directly in `result.json` (`currencies[0]`).

Honest context: BTC rose from about 16,530 to about 87,648 USDT over this
window, so buy-and-hold made far more. This strategy risks 0.5% per trade
with a 25% notional cap and is flat most of the time; the claim is a
reproducible, risk-controlled document, not outperformance. 14 positions
is a small sample and one market regime (mostly a bull market).

## Ablation and parameter neighbourhood

Same data, fees and sizing; only the named change differs. These runs are
reported so the defaults can be judged, not cherry-picked — the submitted
defaults (55 / 2 ATR / 5 bars) are the conventional values, not the best
cell.

| Variant | Positions | Net P&L (USDT) | Fees (USDT) |
| --- | ---: | ---: | ---: |
| Submitted (with reclaim) | 14 | +3,231.00 | 216.24 |
| Ablation: no reclaim (exit → seek) | 11 | +3,361.57 | 175.73 |
| Lookback 40 | 18 | +3,320.10 | 287.51 |
| Lookback 70 | 14 | +2,635.88 | 216.43 |
| Stop 1.5 ATR | 14 | +4,128.82 | 307.42 |
| Stop 2.5 ATR | 16 | +1,088.70 | 185.14 |
| Reclaim window 3 bars | 11 | +4,310.00 | 174.81 |
| Reclaim window 10 bars | 13 | +4,389.38 | 204.96 |
| No EMA(200) trend gate | 16 | +3,014.65 | 239.17 |

Reading: every neighbour stayed positive on this window, which says the
result is not a knife-edge parameter artefact. The reclaim rule itself
added 3 re-entry positions and cost about 131 USDT net versus the
ablation here — on this window the shakeouts it bought back did not pay
for themselves. It is kept because bounding re-entry to one reclaim
attempt is the risk discipline being proposed, and its cost is now
measured instead of hidden; a longer or bear-market window is where it
would need to prove itself.

## Files

| File | Purpose |
| --- | --- |
| `strategy.json` | Engine v2 strategy document (the strategy) |
| `backtest.json` | Runnable backtest configuration |
| `result.json` | Engine result from the configuration above |
| `fetch-data.sh` | Downloads and verifies the exact dataset, writes the CSV |
| `data-checksums.txt` | SHA-256 of the 36 monthly archives used |
| `btcusdt-sim.json` | SIM BTCUSDT instrument definition for the catalog |

## Disclosure

AI assistance was used to design the document, write this README and run
the validation and backtests. Every number above is from an actual engine
run on the stated commit and dataset, reproduced twice. No exchange
account, API keys or live trading were used; this is not investment advice.
