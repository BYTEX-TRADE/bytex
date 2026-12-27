# Daily trend regime with RSI hysteresis and kill-switch gates

Long-only daily trend following on BTCUSDT spot, expressed as a Bytex
version 2 strategy document (`strategy.json`). The point of this entry is
not a claimed edge — it is a risk discipline made executable: every entry
must pass a trend regime, an RSI hysteresis band, and three in-graph
kill-switch gates, and the position size is capped at 40% of the free
balance with no leverage and no shorting.

## Provenance (why these numbers)

The rules are ported, unchanged, from a paper-only ETF trend bot I run on
SPY/QQQ/GLD daily bars (SMA20/50 + RSI14, enter below RSI 70, exit above
RSI 80 or on a trend break, 40% per-asset cap, long-only, no leverage,
signals at close *t* executed at *t+1*, 0.10% fee + 0.05% slippage).
That bot's honest backtest (2016-12-27 → 2026-12-23, 2,511 trading days)
**underperformed** an equal-weight buy-and-hold benchmark:

| | Strategy | Buy-and-hold |
| --- | ---: | ---: |
| Total return | +136.25% | +310.57% |
| CAGR | 9.02% | 15.23% |
| Sharpe | 0.87 | 1.00 |
| Max drawdown | −19.86% | −23.50% |
| Out-of-sample (last 30%) return | +40.82% | +70.83% |

Trend timing bought a smaller drawdown and paid for it in return. The same
trade-off shows up on BTC below. Parameters were fixed before these runs;
the strategy family itself was chosen with hindsight, so treat all figures
as weak evidence, not a forecast.

## Rules

**Market / timeframe:** `bx-market:v2/BINANCE/BTCUSDT`, 1-day candles,
evaluated at the bar close. Spot, long-only.

**Entry regime** (all three, held for 3 consecutive closes via
`cond.holdFor` — a one-day spike above the slow average is not a regime):

- SMA(20) > SMA(50)
- close > SMA(50)
- RSI(14) < 70

**Kill-switch gates** (all must be `ok`, wired into the same `cond.all`
as the regime, so a closed gate vetoes the entry and the entry fires on
the bar the last gate reopens):

- `risk.maxPositions` — fewer than 1 open position on the instrument
  (plus `onlyWhenFlat` on the order node);
- `risk.dailyLoss` — the day's realised loss under 2% of the free balance;
- `risk.cooldown` — no entry for 5 bars after a losing close.

On daily bars the cooldown is the binding gate; the daily-loss gate is
there so the same document keeps its halt rule if it is retargeted to an
intraday series. After a stop-out inside a still-valid regime, the
cooldown is what stands between the strategy and an immediate re-entry.

**Sizing:** market buy, `percentOfBalance` 40, with
`maxPercentOfBalance` 40 as a hard ceiling. The other 60% stays in cash —
that is the position cap from the ETF bot, not an oversight.

**Exits** (whichever comes first):

- trend break: SMA(20) < SMA(50) → `act.close`;
- RSI(14) > 80 → `act.close` (the 70/80 band is hysteresis: after an
  RSI exit the strategy cannot re-enter until RSI falls back under 70,
  even if the trend never broke);
- protective stop: `risk.exit`, 2.5 × ATR(14) below the fill, no target,
  no trailing. A trend strategy's profit exit is the trend exit; the stop
  exists for the gap the daily close cannot see.

## Evidence

### Independent reference simulation (not an engine run)

`reference-simulation.py` re-implements the same rules in plain Python
(stdlib only) on Binance public daily klines, 2021-01-01 → 2026-12-23
(2,183 bars, current UTC day excluded), 100,000 USDT start, 40% sizing,
0.10% fee + 0.05% slippage per side, signal at close *t* executed at
close *t+1*, ATR stop filled at the stop price when the day's low touches
it. Full output: `reference-result.json`.

| | Reference simulation |
| --- | ---: |
| Final equity | 106,663.09 USDT (+6.66%) |
| Buy-and-hold BTC, same window | +60.47% |
| Max drawdown | −31.59% |
| Sharpe (daily, annualised ×√365) | 0.15 |
| Closed trades | 29 (16 trend/RSI exits, 13 ATR stops) |
| Win rate / profit factor | 37.9% / 1.12 |
| Out-of-sample last 30% (from 2025-03-09) | +6.38% vs buy-and-hold −41.70% |

Read that table the way it deserves: over the full window this loses
badly to doing nothing, mostly by sitting in 60% cash through a bull
market and by paying 13 stop-outs. Its one defensible property is the
out-of-sample window, where the regime filter kept it out of a −41.7%
drawdown. That is insurance-like behaviour with an insurance-like cost,
and the README of a strategy that hides the first half of that sentence
is marketing, not evidence.

Differences from the engine run to expect: the engine evaluates at the
bar close and fills through its simulated venue (bar-path execution,
instrument fee model), while the reference simulation executes at the
next close with flat costs and fills stops exactly at the stop price.
Figures will differ; the trade count and exit mix are the cross-check.

### Engine result (actual run, 2026-12-26)

`result.json` in this directory is the engine output from the run below
(commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64). `documents validate` passed with 0 warnings.
`catalog fetch-instruments` was refused from the run location (Binance
SSL/geo block on `GET /api/v3/exchangeInfo`), so the catalog used a
locally defined instrument (`instrument-btcusdt.json`, maker/taker fee
0.001) plus the same 2,183 daily bars; `catalog check` reported nothing.

| | Engine backtest |
| --- | ---: |
| Period / iterations | 2021-01-01 → 2026-12-23, 2,183 bars |
| Orders / positions | 74 / 29 closed, 0 open |
| Win rate | 34.5% (10 winners, 19 losers) |
| Final equity | 83,417.15 USDT (−16.58%) |
| Fees | 2,066.51 USDT |
| Max drawdown | 34.71% |
| Sharpe / profit factor | −0.16 / 0.70 |

The engine result is worse than the reference simulation (+6.66%):
same 29 closed trades, but bar-path stop fills and same-bar entries
cost more than next-close execution with flat costs. That gap is the
honest headline — the rules as documented lose money on this window
under engine fills, and no parameter was retuned after seeing it.

## Reproduce

Engine: BYTEX 1.0.1, commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8` (2026-12-22) or later `main`;
record the exact commit you run. .NET 10 SDK. No API keys, no venue
account, no live orders — backtest and public data only.

```sh
# 1. Daily BTCUSDT bars as CSV (public market-data mirror, no key).
#    Writes btcusdt-1d.csv and reference-result.json in this directory.
python3 examples/community/lintao92-daily-trend-rsi-gates/reference-simulation.py \
  --write-csv btcusdt-1d.csv
#    Expected for the 2021-01-01..2026-12-23 window:
#    sha256(btcusdt-1d.csv) =
#    8e4e472fba845cd1fb82798bf35b6e8c3feed6e5c14d4e15a83c27bde7737fc3
#    (a later run appends newer days and the checksum changes; the
#     reference-result.json data window says what was actually used)

# 2. Catalog: instrument definition + bars.
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --quote USDT
#    If fetch is refused (geo/SSL), use the locally defined instrument:
#    dotnet run --project src/Bytex.Cli -- catalog add-instrument \
#      --path ./catalog --file examples/community/lintao92-daily-trend-rsi-gates/instrument-btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-1d.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog

# 3. Validate the document (add --catalog ./catalog for instrument checks).
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/lintao92-daily-trend-rsi-gates/strategy.json \
  --catalog ./catalog

# 4. Backtest. Writes reports/lintao92-daily-trend-rsi-gates/result.json;
#    copy it over this directory's result.json placeholder.
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/lintao92-daily-trend-rsi-gates/backtest.json \
  --output ./reports
```

`backtest.json`: 100,000 USDT starting balance, cash account, instrument
fee model (no fee override), no parameter overrides — the document's
defaults are the run. If `fetch-instruments` is refused from your
location (Binance geo-blocks some egress addresses with HTTP 451), that
is a venue-access fact to report, not something to route around with an
account; the CSV above plus a locally defined instrument is the fallback
a reviewer can use.

## Risk notes / known weaknesses

- **Cash drag is structural.** 40% sizing in a rising market guarantees
  lagging buy-and-hold. Raising the cap after seeing the backtest would
  be fitting; the cap is the risk rule, so it stays.
- **Stops whipsaw.** 13 of 29 reference trades exited on the ATR stop.
  On daily BTC, 2.5 × ATR is inside normal noise in volatile regimes.
- **Daily bars hide the path.** A stop and a recovery inside one day are
  invisible to the close-based exits; the engine's bar-path execution
  models an assumption here, not the truth.
- **One instrument, one regime family.** Nothing here diversifies; the
  ETF version at least spread across SPY/QQQ/GLD.
- **No live claim.** This document has never traded real money. Venue
  eligibility, KYC, tax and funding-source checks come before any live
  step, and the kill-switch gates in the graph are a complement to —
  not a substitute for — account-level loss limits and a human halt.

## AI disclosure

Drafted with AI assistance (strategy document, reference simulation and
this README), following the hackathon rule that AI tools are fine as
long as the result is run and checked. The reference-simulation figures
above are from an actual run on 2026-12-24; the engine validation and
backtest were run on 2026-12-26 and are reported above.
