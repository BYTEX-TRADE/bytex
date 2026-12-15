# Red streak fade

A long-only BTCUSDT pullback buyer on one-hour bars. In an uptrend it waits for
several lower closes in a row, and buys only when the last of them happens on
**below-average volume**. A falling streak on thin volume usually means sellers
are running out, not that a real breakdown has started. Without the volume
condition the same streak rule loses money after fees (see [Controls](#controls)).

## The idea

- **Trend:** the bar closes above EMA(`trendPeriod` = 200).
- **Streak:** the close has been below the previous bar's close for
  `streakBars` (= 3) bars in a row (`cond.compare` close < previous close, fed
  into `cond.holdFor`).
- **Quiet selling:** the volume of the signal bar has a z-score of at most
  `volZMax` (= 0) over the last `volPeriod` (= 48) bars, so it is at or
  below its two-day average.
- **Risk gate:** `risk.dailyLoss` blocks new entries once the UTC day's loss
  reaches `dailyLossPct` (= 2) % of the balance.
- **Entry:** all four conditions are true at a bar close, and the strategy is
  flat (`onlyWhenFlat`). It sends a market buy.
- **Exit:** `risk.exit` places the exit orders at the venue when the position
  opens:
  - a stop `stopAtr` (= 1.5) × ATR(14) below the entry;
  - a target `targetR` (= 2) R above the entry;
  - once the trade is 1 R in profit, the stop moves to breakeven;
  - a time stop closes whatever is left after `timeStopBars` (= 36) bars.
- **Sizing:** a fixed notional of `notional` (= 10,000) USDT per trade,
  one position at a time, spot cash account, no leverage, no shorting.

Market: Binance spot `BTCUSDT`, 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`),
evaluated at each bar close.

## The document

| Node | Type | Role |
| --- | --- | --- |
| `bars` | `data.bars` | the 1-hour series |
| `trend` | `ind.ema` (`trendPeriod`) | trend filter |
| `atr` | `ind.atr` (14) | stop distance |
| `prev` | `level.prevBar` (back 1) | previous close |
| `lowerClose` | `cond.compare` (lt) | close < previous close |
| `streak` | `cond.holdFor` (`streakBars`) | the streak |
| `volZ` | `ind.zscore` (`volPeriod`) on `bars:volume` | relative volume |
| `quiet` | `cond.compare` (lte `volZMax`) | volume at or below average |
| `uptrend` | `cond.compare` (gt) | close > EMA |
| `dayOk` | `risk.dailyLoss` (% of balance) | daily loss limit |
| `entry` | `cond.all` | all four |
| `buy` | `act.order` (market buy, notional, only when flat) | entry |
| `protect` | `risk.exit` | ATR stop, R target, breakeven trail, time stop |

## Data

- **Source:** Binance public market data, https://data.binance.vision.
  This is the spot monthly klines archive
  `data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip` for 2023-01 to
  2024-12 (24 files). It is free and needs no account or API key.
- **Integrity:** [`fetch-data.sh`](fetch-data.sh) checks every archive with
  `sha256sum -c` against the `.CHECKSUM` file Binance publishes beside it.
- **Close-time stamps:** Binance stamps a bar with its open time, but Bytex
  stamps time bars on their close by default. The script therefore writes
  `open_time + 1h` as the timestamp before it imports the bars.
- **Normalised file:** 17,543 bars, stamped from 2023-01-01 01:00 to
  2025-01-01 00:00 UTC. Binance's archive is missing one hour. The SHA-256 of
  the normalised `bars.csv` is
  `32c08c23ae3ddf268505c5838e085f257eb5db067931edc1cb9fb222e27d6bd9`.
- **Instrument:** the script gets the instrument definition (tick size, lot
  size) from Binance's public exchange info with
  `bytex catalog fetch-instruments --venue BINANCE --quote USDT --instrument-type Spot`.
- **Not committed:** the data itself is not in this pull request. The script
  downloads it to `./.red-streak-fade-data` and imports it into
  `./catalog-red-streak-fade`.

## Reproduce

Run from the repository root. Engine commit: `a0e400c`, .NET SDK 10.0.405,
Debian 13 x86_64.

```sh
# 1. validate the document (the same check CI runs)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/memekt511-a11y-red-streak-fade/strategy.json

# 2. download, verify and import the data (about 1 MB of zips)
./examples/community/memekt511-a11y-red-streak-fade/fetch-data.sh

# 3. optional: validate against the catalog as well
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/memekt511-a11y-red-streak-fade/strategy.json --catalog ./catalog-red-streak-fade

# 4. run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/memekt511-a11y-red-streak-fade/backtest.json --output ./reports
```

The run writes `reports/red-streak-fade-btcusdt-1h-2023-2024/result.json`. I ran
the same configuration twice, and the two `result.json` files were identical
except for the wall-clock fields `runStarted`, `runFinished` and
`elapsedSeconds`.

### Backtest assumptions ([`backtest.json`](backtest.json))

| Setting | Value |
| --- | --- |
| Window | every bar in the catalog: 2023-01-01 01:00 to 2025-01-01 00:00 UTC |
| Starting balance | 100,000 USDT, spot cash account, netting |
| Fees | custom 0.10% maker / 0.10% taker (Binance spot base tier, no BNB discount) |
| Fills | `barExecution: ohlcPath`, `probSlippage: 0.5`, `fillModelSeed: 42` |
| Parameters | the document defaults; no overrides |

## Result

Figures from [`result.json`](result.json) (`currencies[0]`, USDT). All money
figures are in USDT and are net of fees.

| Figure | Value |
| --- | --- |
| Orders / fills | 660 / 424 |
| Closed positions | 212 (77 winners, 135 losers, win rate 36.3%) |
| Final balance | **101,066.56 USDT** (+1,066.56, +1.07%) |
| Fees paid | 4,245.20 USDT |
| Max drawdown | **1,369.80 USDT (1.34%)** |
| Sharpe / Sortino | 0.30 / 0.52 |
| Profit factor | 1.08 |
| Expectancy | 5.03 USDT per position |

This is a small edge, not a money machine. The fees are four times the net
profit, and the edge comes from filtering, not from leverage: each trade puts
only 10% of the balance at work.

### Controls

These runs use the same data, fees and fill seed. Each one is the configuration
above with one change, set through `parameterOverrides` or the run's
`start`/`end`.

| Run | Change | Positions | Net PnL (USDT) | Max DD | Profit factor |
| --- | --- | ---: | ---: | ---: | ---: |
| **Submitted** | none | 212 | **+1,066.56** | 1.34% | 1.08 |
| No volume gate | `volZMax: 100` (gate always open) | 316 | -697.57 | 2.96% | 0.97 |
| Short trend filter | `trendPeriod: 50` | 197 | -2,150.46 | 3.06% | 0.83 |
| 2023 only | `start 2023-01-01`, `end 2024-01-01` | 99 | +920.19 | 1.01% | 1.17 |
| 2024 only | `start 2024-01-01`, `end 2025-01-01` | 110 | +209.74 | 1.35% | 1.03 |

The volume condition is what turns the streak rule from a loser into a winner
after fees. Both calendar years end positive, but 2024 is much weaker than
2023, so treat the edge as fragile. I did not search the parameters to find
these values: the defaults are round numbers and were not tuned to the window.

## Limitations

- Long only, one instrument, a single two-year window that was mostly a bull
  market for BTC. A long bear market would keep the EMA filter closed most of
  the time.
- Fills are simulated on 1-hour OHLC paths. A stop and a target inside the
  same bar are resolved by the simulated path, not by real tick order.
- `fetch-instruments` reads today's Binance definition. If Binance changes
  BTCUSDT's tick or lot size, position sizes can round differently.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the version 2 strategy document |
| `backtest.json` | the backtest configuration that produced `result.json` |
| `result.json` | the engine's JSON result from that run, unmodified |
| `fetch-data.sh` | download, checksum and import of the input data |
