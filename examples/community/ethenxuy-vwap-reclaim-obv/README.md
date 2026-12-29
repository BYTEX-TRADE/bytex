# VWAP reclaim with OBV confirmation (trend-gated, 15m)

Long-only JSON strategy document (Engine document format v2). No C#.

## Idea

VWAP is where the average participant of the day is positioned. Price
spending time below it and then **reclaiming** it — holding above it for
several bars, not just wicking through — is a regime change worth buying,
but only if volume, direction and the day-scale trend agree, and the move
is not already extended:

- **Reclaim, held**: close above the daily VWAP for `holdBars` (24)
  consecutive 15-minute bars — six hours, not a wick.
- **Volume agrees**: the slope of on-balance volume over `obvLookback`
  (60) bars is positive — accumulation, not a thin drift up.
- **Direction agrees**: ADX(14) at least `adxMin` (20) with +DI above −DI.
- **Trend gate**: close above the `trendEma` (96-bar, one day) EMA. A
  reclaim inside a day-scale downtrend is a bounce to sell, not a regime
  change; this gate is what stopped the strategy bleeding in the
  October–December downtrend (see "What changed and why" below).
- **Not extended**: close still below the VWAP + `bandK` (1) sigma band,
  so the entry is near value, not chasing the top of the band.
- **Invalidation is the thesis**: the stop sits `atrMult` (1.5) ATR below
  the VWAP itself. Losing VWAP again means the reclaim failed.

## Market and timeframe

BTC/USDT spot, 15-minute bars (`bx-market:v2/SIM/BTCUSDT` in the submitted
backtest; the bars themselves are real Binance data, see below). Nothing
in the graph is BTC-specific; retargeting is the one `marketKey` edit, and
the same document was run unchanged on ETHUSDT 15m as a cross-asset check
(−0.02%, 47 positions, profit factor 0.97 — see below).

## Entry and exit

| | Rule |
| --- | --- |
| Entry | All five conditions above true on a bar close, flat only, market buy |
| Stop | VWAP − 1.5 × ATR(14), placed by `risk.exit` as a resting order |
| Target | 1.5R (`targetR`) |
| Trail | Stop to breakeven after +1R |
| Time stop | 480 bars (5 days) |
| Cooldown | No new entry for 192 bars (2 days) after a losing close |
| Daily cap | No new entry once the UTC day's realised loss reaches 1% of balance |

## Position sizing and risk

`riskPercent` sizing at `riskPct` = 0.25% of balance risked against the
VWAP stop, with a hard ceiling of 2% of balance per order
(`maxPercentOfBalance`) — the ceiling matters because a reclaim entry can
sit very close to VWAP, which would otherwise make the risk-based size
very large. One position at a time (`onlyWhenFlat`, plus the entry phase
is inactive while a position is open). In the submitted run the ceiling
bound almost every order (~2,000 USDT notional on a 100,000 USDT account),
so realised risk per trade was well under 0.25%.

All thresholds are named parameters (`holdBars`, `bandK`, `obvLookback`,
`atrMult`, `targetR`, `riskPct`, `trendEma`, `adxMin`) so the document can
be swept without editing the graph.

## Data

Real market data, not the synthetic sample catalog. Binance public
market-data API (`data-api.binance.vision`, no key or subscription),
`GET /api/v3/klines?symbol=BTCUSDT&interval=15m`, bar open times
2026-07-02T10:45:00Z → 2026-12-29T10:15:00Z, 17,279 bars. BTC fell
61,264 → 48,585 USDT (−20.7%) over the window, so a long-only strategy is
fighting the tape for most of it. The CSV is not committed; fetch it
exactly (fixed window, checksum printed and verified):

- Script: `data/fetch-data.py` (stdlib-only Python 3)
- Expected SHA-256 of `data/btcusdt-15m.csv`:
  `5649b9fe0577c762a818c6961895635f43470007e8652e73a8b3740f1bf014c0`
- Instrument definition: `data/btcusdt.instrument.json.txt` (JSON content;
  `.txt` so the repo's example-JSON tests do not try to run it). It is the
  SIM BTCUSDT spot instrument: price increment 0.01, size increment
  0.000001, maker/taker fee 0.1% each — the standard Binance spot fee,
  charged on every fill in the backtest.

## Reproduce the submitted run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK
10.0.405, Ubuntu 24.04.5 LTS x86_64. From the repository root:

```sh
D=examples/community/ethenxuy-vwap-reclaim-obv
python3 $D/data/fetch-data.py
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file $D/data/btcusdt.instrument.json.txt
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file $D/data/btcusdt-15m.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_ms \
  --columns timestamp=open_time_ms,open=open,high=high,low=low,close=close,volume=volume
dotnet run --project src/Bytex.Cli -- documents validate \
  --document $D/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config $D/backtest.json --output ./reports
```

`backtest.json` is the runnable configuration: SIM venue, cash account,
starting balance 100,000 USDT, the catalog above, document default
parameters (no overrides, no seed — the data is archived market data).
`result.json` is the Engine's JSON output of that run
(`reports/vwap-reclaim-obv/result.json`).

## Result figures to check

From `result.json` (USDT unless stated), full six months:

- Orders 132, fills 88, positions 44 (44 closed, 0 open at the end)
- Win rate 38.6% (17 winners / 27 losers), average duration 10h46m
- Realised PnL −22.31 (−0.02%), fees 176.34, profit factor 0.96
- Final account value 99,977.69 USDT (start 100,000.00)
- Max drawdown 207.92 (0.21%)

Honest reading: **roughly breakeven after fees, no demonstrated edge.**
Gross of fees the strategy made +154 USDT; the 0.1%-per-fill fee took
176 USDT of it. What the numbers do show is capital preservation in a
−20.7% market (max drawdown 0.21%) with a ruleset whose behaviour is
stable across parameter neighbours and a second asset — not a money
printer. Anyone running it live should expect the fee drag, not the
gross figure, to be the binding constraint.

## What changed and why (v1 → v2)

The first version of this entry (1-minute bars, 5-bar hold, no trend
gate, 0.5 ATR stop, 2R target) was backtested on the synthetic sample
catalog. On real data it lost at every timeframe tested, and fees were
most of the loss:

| Real Binance BTCUSDT, original parameters | Bars | Positions | Win % | PnL % | Fees (USDT) |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1m, 2026-11-29 → 12-29 | 43,199 | 164 | 23.8 | −0.96 | 653 |
| 5m, 2026-09-30 → 12-29 | 25,919 | 170 | 25.3 | −1.03 | 677 |
| 15m, 2026-07-02 → 12-29 | 17,279 | 144 | 24.3 | −0.86 | 574 |
| 1h, 2025-12-29 → 2026-12-29 | 8,759 | 78 | 20.5 | −0.63 | 311 |

(100,000 USDT start, same 0.1% fees.) Diagnosis: the entry was a *state*,
not an event — it re-entered every time price sat above VWAP inside the
band, including all through a downtrend — and the tight stop made each
trade's R small next to the fixed 0.2% round-trip fee.

The v2 parameters were chosen on the **first 60%** of the 15m window
(2026-07-02 → 10-18, BTC +34%) and only then checked on the held-out
**last 40%** (2026-10-18 → 12-29, BTC −41%). Swept on the training part:
`atrMult` 0.5–2, `targetR` 1.5–5, `holdBars` 2–48, `bandK` 0.5–2,
`obvLookback` 5–120, cooldown 60–480, time stop 48–960, VWAP band period
24–192, trail on/off and trigger, plus the EMA/ADX trend gate. The
consistent direction was *fewer, wider trades*: longer hold, longer
cooldown, wider stop, gate on. The submitted set is a plateau choice, not
the training optimum (a 4R target scored better in training and 0% wins
out of sample; it was rejected for exactly that reason).

| 15m, submitted parameters | Positions | Win % | PnL % | Fees | PF | Max DD % |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Train (first 60%) | 28 | 42.9 | +0.00 | 112 | 1.01 | 0.15 |
| Test (held-out 40%) | 16 | 37.5 | +0.01 | 64 | 1.05 | 0.12 |
| Full window (submitted run) | 44 | 38.6 | −0.02 | 176 | 0.96 | 0.21 |
| ETHUSDT 15m, same window, unchanged | 47 | 38.3 | −0.02 | 189 | 0.97 | 0.25 |

Neighbouring parameters (one at a time: hold 12/36, OBV 30/120, cooldown
96/384, band 0.75/1.5, ATR 1.25/1.75, target 1.25/1.75, EMA 48/144/192)
mostly landed between −0.13% and +0.03% on each split — no cliff the
result depends on. The one tempting neighbour, `obvLookback` 120
(+0.16% on the test split), was negative in training and was not adopted.

## Disclosure

AI tools were used to draft the strategy document, the parameter sweep
and this README. The document was validated (`documents validate`, with
and without `--catalog`: valid, 0 warnings) and every figure above is
from an actual local Engine run on the data described; the fetch script
reproduces the dataset byte-for-byte (SHA-256 above).
