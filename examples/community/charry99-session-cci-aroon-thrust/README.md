# Session CCI thrust with Aroon freshness

Community strategy entry for the Bytex DoraHacks hackathon (JSON document, no C#).
Participant: charry99.

## Idea

Most oscillator entries buy weakness. This one buys confirmed thrust, only when
three independent facts agree and the market is liquid:

1. **Thrust** — CCI(20) above +100: price is far above its mean in mean-deviation
   terms, i.e. buyers are pushing, not drifting.
2. **Freshness** — Aroon up (25) at or above 70 and Aroon down at or below 30:
   the recent high is fresh and the recent low is stale, so the thrust is part
   of an ongoing move, not a one-bar spike inside a range.
3. **Session context** — close above the UTC session open, and the bar time is
   inside 07:00–20:00 UTC, when BTC spot liquidity is deepest.

After a losing close, a 12-bar cooldown blocks re-entry, so a failed thrust is
not chased bar after bar.

## Market and input

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (spot, long only, cash account)
- Candles: 1-hour, last price, provider source
- One position at a time (`onlyWhenFlat`), no pyramiding, no shorting

## Entry (all must hold, evaluated at bar close)

| Condition | Node |
| --- | --- |
| CCI(20) > 100 | `ind.cci` → `cond.compare gt` |
| Aroon up(25) ≥ 70 | `ind.aroon:up` → `cond.compare gte` |
| Aroon down(25) ≤ 30 | `ind.aroon:down` → `cond.compare lte` |
| Close > UTC session open | `data.bars:close` vs `level.session:open` |
| 07:00 ≤ bar time < 20:00 UTC | `cond.time.window` |
| Not in post-loss cooldown | `risk.cooldown` (12 bars) |

Order: market buy, sized at 20% of free balance (`percentOfBalance`).

## Exit and risk (`risk.exit`)

- Stop: entry price minus 1.5 × ATR(14)
- Target: 1.8R
- Trail: stop moves to breakeven after +1R, never loosens
- Time stop: 72 bars (3 days on 1h candles)
- Phases: Entry → In position on `buy:filled`, back on `protect:closed`

Parameters exposed for sweeps: `cciPeriod`, `cciThrust`, `aroonPeriod`,
`aroonUpMin`, `atrMult` (defaults are the values above).

## Results (real engine run, 2026-12-18)

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (main, 2026-12-12),
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64. `result.json` next to this
README is the engine's own output file, copied unchanged from
`reports/charry99-session-cci-aroon-thrust/result.json`. A second run of the
same command reproduced every figure below exactly.

| Figure (check against `result.json`) | Value |
| --- | --- |
| Period (bar close times, UTC) | 2026-01-01 01:00 → 2026-12-01 00:00, 8,016 bars |
| Orders / fills | 342 orders, 228 fills |
| Positions | 114 closed, 0 open (37 winners, 77 losers, win rate 32.5%) |
| Starting balance | 100,000 USDT |
| Final account value | **96,584.50 USDT** |
| PnL | −3,415.50 USDT (−3.42%) |
| Fees paid | 4,466.18 USDT |
| Maximum drawdown | **4,736.11 USDT** (4.71%) |
| Sharpe / profit factor / expectancy | −1.13 / 0.76 / −29.96 USDT |

This is a losing result and it is reported as-is. Two facts explain most of
it: BTC fell from 87,648 to 59,613 USDT over the window (−32.0%) while the
strategy is long-only, and 114 round trips at 20% sizing paid 4,466 USDT in
fees — more than the −3,415 USDT net loss, so the gross trading result was
positive but did not cover Binance spot fees (0.1% maker/taker in the
instrument definition). Average winner 285.56 USDT, average loser
−181.58 USDT, average duration 10h40m.

Parameter tuning disclosure: after the first run, two variants were tried
once each via `parameterOverrides` and neither improved expectancy, so the
original defaults above were kept: (a) stricter thrust
`cciThrust=150, aroonUpMin=85` → 84 positions, −2,915.29 USDT, expectancy
−34.71; (b) wider stop `atrMult=2.5` → 89 positions, −3,414.58 USDT,
expectancy −38.37. No other parameter sets were run.

## Data

- Source: Binance public archive, spot monthly klines, free download:
  `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2026-MM.zip`
  for MM = 01…11 (Jan–Nov 2026, the 11 most recent complete months when run).
  Each zip was verified against Binance's published `.CHECKSUM` file
  (`sha256sum -c`, all OK; e.g. Jan
  `a40e86beb4f1e6d4b19ca022c87b8b2f0e4e40874d349a5a75b27baa9634c858`,
  Nov `685950d060b6a819c8831d4f3064c7517237901d1e9190940031319c1228f9cc`).
- The monthly CSVs were merged into one file
  `btcusdt-1h-2026-01_2026-11.csv` (8,016 rows, no gaps or duplicates;
  SHA-256 `8b082be13e451139dbcd42eefa0f577ef3c54e08c4090ae134f9282bb3815424`)
  with columns `timestamp,open,high,low,close,volume`, where `timestamp` is
  the bar **close** time in unix milliseconds (Binance `close_time` + 1 ms),
  matching how the Binance adapter stamps closed klines
  (`UnixNanos.FromMilliseconds(k.Long("T") + 1)`).
- Instrument: `catalog add-instrument` from a JSON definition built from
  Binance's public `exchangeInfo` for BTCUSDT
  (`https://data-api.binance.vision/api/v3/exchangeInfo?symbol=BTCUSDT`):
  tick 0.01, step 0.00001, min qty 0.00001, min notional 5 USDT,
  maker/taker fee 0.001 — the same values the Binance adapter derives.
- Catalog import, from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file btcusdt-1h-2026-01_2026-11.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
# Imported 8016 bars for bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
```

## Reproduce

From the repository root, with `./catalog` prepared as above:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/charry99-session-cci-aroon-thrust/strategy.json
# Session CCI thrust with Aroon freshness: valid (0 warnings)
# (also valid with --catalog ./catalog, 0 warnings)

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/charry99-session-cci-aroon-thrust/backtest.json \
  --output ./reports
```

`backtest.json` starts a BINANCE cash account with 100,000 USDT, no parameter
overrides, no seed (document graph is deterministic). Fee assumption is the
instrument's 0.1% maker/taker; fill assumption is the engine's default bar
execution for a cash venue.

> Note: community `result.json` files currently trip `ShippedExampleTests`
> (issue #2114); if CI fails on that file alone, that is the known issue, not
> this strategy document.

## Honest limits

- CCI thrust entries pay up for confirmation; in a choppy range the Aroon and
  session filters reduce, but do not remove, whipsaw entries.
- The 07:00–20:00 UTC window is a liquidity assumption, not a fitted optimum.
- Fees decide whether 1.8R targets survive on 1h bars: on this window they
  did not (4,466 USDT fees vs −3,415 USDT net). Fewer, larger-conviction
  entries or a lower fee tier would be needed; the two tuning variants tried
  did not fix expectancy.
- One 11-month window in a falling market is not evidence the idea works in
  other regimes; it is one honest sample, not a fitted optimum.
- Backtest/synthetic evidence only. No exchange keys, no live trading.
  Nothing here is financial advice.

## AI disclosure

An AI assistant helped design the strategy, write the JSON document and this
README, and run the validation and backtest reported above on
2026-12-18. The figures come from the engine's `result.json`, not from the
assistant.
