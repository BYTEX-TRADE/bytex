# Prior-day low reclaim

A long-only strategy document for BTCUSDT spot. It trades the failed breakdown of
the previous UTC day's low: price trades below yesterday's low, buyers push it back
above, and the stops that were sitting under that low have already been taken.
The target is the middle of yesterday's range.

The strategy is tested on real Binance candles from 2024-01-01 to 2026-12-01, with
a 0.1% fee on every fill. **It loses 3.02% over the period.** Its small edge before
fees does not cover the fees. The result is submitted as it is, with the years split
out, because a reviewer can check every figure below against public data.

## Market and inputs

| | |
|---|---|
| Instrument | `bx-market:v2/BINANCE/BTCUSDT` (spot, cash account, long only) |
| Evaluation series | 1-hour bars (`hour/1/last/provider`) |
| Level series | 1-day bars (`day/1/last/provider`): the last closed daily bar is "yesterday" |
| Data | Binance public kline archive, 2024-01 to 2026-11, 25,560 hourly and 1,065 daily bars, no gaps |

## Rules

All rules are evaluated at the close of each hourly bar.

**Levels**
- `PDL`, `PDH`: low and high of the previous UTC day. `PDM = (PDH + PDL) / 2`.
- `SL`: the lowest low of the current UTC day so far (`level.session`).
- `ATR`: ATR(24) on hourly bars.

**Entry** (market buy, only when flat). All of the following must hold:
1. **Swept:** `SL < PDL`.
2. **Shallow:** `PDL − SL < 2 × ATR`. A deeper move is treated as a real breakdown, not a sweep.
3. **Reclaimed:** the hourly close is above `PDL`.
4. **Uptrend:** yesterday's daily close is above the 20-day EMA of daily closes.
5. **Reward vs. stop:** `PDM − close ≥ 1.5 × (close − stop)`.
6. **Reward vs. fees:** `PDM − close ≥ 1%` of the close. A round trip costs 0.2%, so fees take at most a fifth of the target.
7. **Daily loss limit:** the day's realised loss is under 2% of the balance (`risk.dailyLoss`).
8. **Cooldown:** at least 12 hourly bars have passed since the last losing trade (`risk.cooldown`).

**Exit** (`risk.exit`, whichever comes first)
- Stop at `SL − 0.25 × ATR`, placed at the venue when the position opens.
- Target at `PDM`.
- Time stop after 24 hourly bars.

**Sizing:** `riskPercent` at 1% of the balance per trade, capped at 50% of the
balance (`maxPercentOfBalance`). In practice the cap is nearly always binding:
the average position is worth $49,253. Each trade therefore risks less than 1%.

### A session boundary detail

Bytex stamps a bar with its close time, so the 23:00–24:00 bar is stamped 00:00
of the next day. With `level.session` at its default boundary of `00:00`, that
bar would count as the first bar of the next day. The document sets the boundary
to `00:01`, so each session holds exactly the 24 bars of one UTC day.

## Results

`backtest.json` runs one configuration from a 100,000 USDT balance on the
`BINANCE` simulated venue:
- Bars are filled along the open, nearer extreme, farther extreme, close path (`ohlcPath`).
- Every fill pays a 0.1% fee (`percent` fee model).
- Every market order slips one tick (`probSlippage: 1`, seed 42).

| Figure (USDT) | Value |
|---|---:|
| Final account value | 96,979.68 |
| Net P&L | −3,020.32 (−3.02%) |
| Commissions | 6,011.85 |
| Max drawdown | 4,209.47 (4.18%) |
| Positions | 61 (21 winners, 40 losers, 34.4% win rate) |
| Fills | 122 |
| Average winner / loser | +671.97 / −428.29 |
| Profit factor | 0.82 |

**By year.** Net figures are summed from `positions.csv`. Gross is net plus the
fees on each round trip (0.2% of the entry value), so it is an approximation.

| Year | Positions | Net (USDT) | Gross before fees (approx.) |
|---|---:|---:|---:|
| 2024 | 23 | −2,702.73 | −426 |
| 2025 | 15 | +1,624.15 | +3,111 |
| 2026 (Jan–Nov) | 23 | −1,941.75 | +304 |

**By exit:**
- 39 stops: −17,054.68
- 18 targets: +13,167.85
- 4 time stops: +866.51

### How the rules were chosen

The rules were decided in three steps, and each version was run once:

1. **The plain sweep and reclaim** (rules 1–3, 5, 7, 8): 222 trades, −17.51%.
   Before fees it made money in 2024 and 2025 and lost in 2026. Fees were
   21,048.62, more than the whole loss.
2. **The fee rule (6)** was fixed at 1% from the fee arithmetic before it was
   run. It gave 169 trades and −14.31%. Other thresholds were run only to see how
   sensitive the result is (0.5%: −16.73%, 1.5%: −8.99%, 2%: −6.44%); none of
   them was profitable.
3. **The uptrend rule (4)** was fixed at a 20-day EMA before it was run. This is
   the version submitted.

2024–2025 served as the period for judging the rules and 2026 as the check. The
submitted version loses in both periods after fees.

The conclusion is that a reclaim of the prior-day low on BTCUSDT hourly bars has
an edge too small to pay taker fees of 0.1% per side. The idea might hold with
maker entries or a lower fee tier; that is not tested here.

### A trade to check by hand

The first position opens at **2024-02-01 01:00 UTC**, on the bar from 00:00 to 01:00.
- The previous day (2024-01-31) had `PDL` 42,276.84 and `PDH` 43,745.11, so `PDM` is 43,010.97.
- The entry bar's low of 42,220.85 is below `PDL`, which is the sweep.
- The bar closes at 42,474.95, back above `PDL`, which is the reclaim.
- `fills.csv` shows a buy of 1.17716 BTC at 42,474.96 (the close plus one tick of slippage).
- The stop fills the next hour at 42,139.41.

## Reproduce the run

The run uses the engine at commit `a0e400c`. From the repository root:

```sh
./examples/community/ebendttl-prior-day-reclaim/prepare-data.sh
```

The script:
1. Downloads the 70 monthly BTCUSDT `1h` and `1d` kline archives from
   `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/`.
2. Verifies each archive against Binance's published `.CHECKSUM` file.
3. Converts the archives to close-stamped CSV with `binance_to_csv.py`. Binance
   stamps a kline with its open time and writes 2025+ spot files in
   microseconds; the converter writes open time + interval, in milliseconds.
4. Checks the two CSVs against `data.sha256`.
5. Builds `./catalog` with the Binance instrument definitions and both bar series.

The data is public, so nothing needs a subscription, and no data is committed.

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ebendttl-prior-day-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ebendttl-prior-day-reclaim/backtest.json --output ./reports
```

The backtest writes `reports/ebendttl-prior-day-reclaim/result.json`, which is the
submitted `result.json`. Two runs, one of them from a freshly downloaded catalog,
produced byte-identical `fills.csv`, `positions.csv` and `equity_USDT.csv`.

Drafted with AI assistance (Claude Code). Every rule, parameter and figure above
was checked by running the commands in this section.
