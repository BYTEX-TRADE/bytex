# Supertrend flip rider

A slow, low-frequency trend follower for a market that only has to make up its
mind once every few hours. It does not try to catch the turn: it waits until the
SuperTrend has already turned up, checks that price is on the right side of a
200-bar EMA, and then holds the position until the SuperTrend turns back down.

## The idea

- **Entry.** `ind.supertrend` direction is up *and* the close is above the
  200-bar EMA. `onlyWhenFlat` keeps it to one position at a time; a direction
  that stays up through the exit does not re-enter, because the exit and the
  re-entry use the same direction.
- **Exit.** The SuperTrend turns down (`act.close` on the flip); that is what
  closed all 26 positions in this run. The `risk.exit` node also places a
  +100% limit target at the venue (2× the entry fill). It is a far-out order
  that leaves the flip as the exit in practice, and it never filled in this
  run: all 26 target limit orders were canceled when the flip exit closed their
  position. The +385 USDT came from the flip exits, not from the target.
- **Protection.** A wide worst-case stop at `stopATR` × ATR(14) below the fill,
  placed at the venue by `risk.exit`. It is there for the bar where the market
  gaps through the flip, not for the ordinary pullback; a tight stop and a
  SuperTrend exit fight each other, and the tight one wins by taking the position
  off before the trend has had a chance. No stop was hit in this run: all 26
  stop-market orders were canceled together with the targets when the flip
  closed the position.
- **Sizing.** A fixed 0.2 BTC. Positions here last about 1 h 54 m on average, so
  the 10 bp fee is a small part of each trade rather than the whole of it -
  which is the reason this strategy is built the way it is.

Why the EMA at all? The SuperTrend alone flips up in a downtrend on any bounce
that lasts longer than its multiplier, and each of those flips is a losing trade.
The slow EMA is not a second signal; it is a veto that says "the bounce is a
bounce".

## The document

`strategy.json` is an engine strategy document (schema 2.0): one file that
backtests, paper trades and trades live unchanged.

| Node | Type | Role |
| ---- | ---- | ---- |
| `bars` | `data.bars` | the primary minute series |
| `st` | `ind.supertrend` (`atrPeriod`, `multiplier`) | the trend state and the flip |
| `trend` | `ind.ema` (`trendPeriod`) | the veto |
| `flipUp` | `cond.compare` (direction > 0) | the SuperTrend is up |
| `aboveTrend` | `cond.compare` (close > EMA) | price is on the right side |
| `entryOk` | `cond.all` | both |
| `buy` | `act.order` (market, buy) | entry |
| `flipDown` | `cond.compare` (direction < 0) | the SuperTrend turned down |
| `exit` | `act.close` | leave on the flip |
| `atr` | `ind.atr` (14) | stop distance |
| `protect` | `risk.exit` | wide ATR stop and +100% limit target (never filled) |

## Parameters

| Name | Default | Meaning |
| ---- | ------- | ------- |
| `atrPeriod` | 14 | ATR period inside the SuperTrend |
| `multiplier` | 3 | SuperTrend band width in ATR |
| `trendPeriod` | 200 | EMA that vetoes entries in a downtrend |
| `stopATR` | 4 | worst-case stop, in ATR multiples below the fill |
| `size` | 0.2 | fixed trade size in BTC |

## Reproduce the run

Engine: BYTEX `0.11.0` (source at commit `a0e400c3438e29dd0839bca6b081491c097606b2`).
Run from the repository root.

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yuzubox7-supertrend-rider/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yuzubox7-supertrend-rider/backtest.json --output ./reports
```

`result.json` here is the `reports/supertrend-rider-sample/result.json` that run
writes, copied unchanged. The catalog is the engine's own generator: seed 7,
5000 one-minute bars from `2025-01-01T00:01:00Z`, starting price 50 000, so the
data is identical on every machine and the run is deterministic.

## What the run produced

Configuration: `SIM` cash account, `1 000 000 USDT` and `10 BTC` to start, 10 bp
maker and taker on the simulated spot instrument, `barExecution: ohlcPath`.

| Figure | Value |
| ------ | ----- |
| Bars processed | 5 000 (`2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) |
| Orders / positions | 104 orders, 26 closed positions, 0 open |
| Win rate | 46.2 % (12 winners, 14 losers) |
| Average duration | 01:53:43 per position |
| Net P&L (USDT) | +385.31442 USDT, of which 556.38158 USDT of commissions |
| Max drawdown | 268.647804 USDT (0.0269 %) |
| Sharpe / Sortino | 4.585 / 14.47 |
| Profit factor | 1.6905 |
| Expectancy | +14.8198 USDT per trade |

Order flow behind those numbers: 104 orders in all - 26 market buy entries
(0.2 BTC), 26 market sell exits on the flip, and for every position a 0.2 BTC
stop-market order and a 0.2 BTC +100% limit target resting until the flip exit
canceled both (52 canceled orders, 0 filled). For example the first entry
filled at 50154.07 (V-1) and placed the stop at 49876.84 (V-2) and the target
at 100308.14 (V-3); both were canceled when the flip exit filled at 50025.89
(V-4).

Every one of those figures is in `result.json`: `totalOrders` is 104,
`totalPositions` is 26, and `currencies[0]` carries `endingBalance`,
`totalCommissions`, `maxDrawdown`, `sharpeRatio`, `profitFactor` and
`expectancy`. `runStarted`, `runFinished` and `elapsedSeconds` change on every
run; nothing else does, because the data is generated and the engine is
deterministic.

## Honest notes

- The sample catalog is a seeded random walk: it has no trend for a trend
  follower to find. The +385 USDT above is what 26 coin flips paid by 10 bp each
  happened to produce on this seed, not evidence of an edge. What the run
  demonstrates is the behaviour: 26 positions over 5 000 minutes, held for about
  two hours on average, entered only above the slow EMA, exited on the flip, and
  with the +100% targets never reached (all 26 canceled).
- The strategy is long-only. A short leg is the mirror of the same graph with
  `side: sell` and the comparisons reversed; it was left out so that the wide
  stop and the exit stay easy to read.
- `stopATR` is deliberately far. Pull it in below the SuperTrend's own multiplier
  and the stop starts closing positions the SuperTrend would have held.
