# Quiet-market z-score snap-back

A mean-reversion strategy document (Engine version 2 JSON) that only trades
when the market is quiet. It is deliberately the opposite shape from the
shipped examples: not a trend cross (`ema-cross`), not a range breakout
(`breakout-retest`), and not a support bounce (`support-bounce`). The entry
signal is statistical stretch plus a regime filter, and the trade is only
taken once the stretch starts to unwind.

## Idea

Most dip-buying loses money because the dip is a trend. This strategy refuses
to trade a trend at all:

1. **Regime filter** — ADX(14) must be below 20, i.e. no directional trend is
   in force. In a trending market the strategy does nothing, however stretched
   price looks.
2. **Stretch** — the z-score of the close over 120 bars must have fallen below
   −2 (more than two standard deviations under its rolling mean).
3. **Snap-back trigger** — the buy fires on the first bar where the z-score
   crosses back above −2. The strategy does not catch the fall; it waits for
   evidence that the stretch is already unwinding, then buys the recovery.

Implementation note: `cond.cross` compares two series, and `level.pinned`
cannot hold a negative price, so the document shifts the z-score up by
`stretch + 1` with two chained `ind.math` nodes (`z + 2 + 1`) and crosses it
against a pinned 1. Changing `stretch` moves the trigger level with it.
(Pinning at exactly 0 was tried first: the document validates, but the cross
never fires in a backtest — 0 orders over 20,000 bars — so the pin sits at 1.)

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (the simulated venue the examples use;
  retarget the one `marketKey` to trade it elsewhere).
- Input: 1-minute bars, last price, evaluated on bar close.
- Long only, one position at a time (`onlyWhenFlat`).

## Entry and exit

- **Entry**: market buy when all of these hold on the same bar close —
  z-score crosses above −2, ADX(14) < 20, and the post-loss cooldown is not
  active.
- **Stop**: 0.8% below the fill (`risk.exit`, percent anchor).
- **Target**: 1.2% above the entry (percent target, 1.5× the stop distance).
- **Time stop**: 240 bars (4 hours of 1-minute bars) — a snap-back that has
  not happened by then is not coming.
- **Cooldown**: no new entry for 60 bars after a losing position closes.

## Position sizing and risk

Fixed 0.1 BTC per trade, with a sizing ceiling of 10% of the free quote
balance (`maxPercentOfBalance`), so the fixed size can never stake more than a
tenth of the account if the balance shrinks. Worst case per trade at the
default size and a ~50,000 USDT price is roughly 0.8% of a 5,000 USDT
notional, about 40 USDT before fees and slippage.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `zPeriod` | 120 | Z-score lookback in bars |
| `stretch` | 2 | Standard deviations below the mean that count as stretched |
| `adxPeriod` | 14 | ADX period |
| `adxCap` | 20 | Trade only while ADX is below this |
| `size` | 0.1 | Trade size in BTC |
| `stopPercent` | 0.8 | Stop distance, % below the fill |
| `targetPercent` | 1.2 | Target distance, % above the entry |
| `timeStopBars` | 240 | Close after this many bars |
| `cooldownBars` | 60 | No entry for this many bars after a losing close |

## Reproduce the run

Engine commit this was prepared against:
`a0e400c3438e29dd0839bca6b081491c097606b2` (2026-12-12). Requires the .NET 10
SDK (`global.json` pins 10.0.100, roll-forward latest feature).

Data: the deterministic sample catalog the examples ship. It is generated, not
downloaded — `TestData.RandomWalkBars` with seed 7, start price 50,000 USDT,
from 2025-01-01T00:00:00Z — so every machine produces the same bars and no
data files need redistributing. Fees come from the sample instrument
(maker/taker 0.001). Starting balances: 1,000,000 USDT and 10 BTC, cash
account on the SIM venue.

From the repository root, with this directory copied to
`examples/community/jiangshendi-quiet-zscore-snapback/`:

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/jiangshendi-quiet-zscore-snapback/strategy.json

# 2. Write the deterministic sample catalog (20,000 one-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Run the backtest; the Engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/jiangshendi-quiet-zscore-snapback/backtest.json \
  --output ./reports
```

## Results

Run for real on 2026-12-18 (Ubuntu 24.04.5 LTS x86_64, .NET SDK 10.0.405,
engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`):

- `documents validate`: **valid (0 warnings)**.
- Backtest over the 20,000-bar deterministic sample catalog
  (2025-01-01T00:01Z → 2025-01-14T21:20Z), 2.42 s of engine time.
- **Orders 66, positions 20 (20 closed, 0 open), win rate 60.0%
  (12 winners / 8 losers), average duration 2 h 40 m.**
- **USDT: start 1,000,000.00 → end 1,000,436.33, PnL +436.33 (+0.04%),
  fees 276.81, maximum drawdown 127.73 USDT (0.01%), profit factor 2.19,
  expectancy +21.82 USDT per position.** BTC balance unchanged at 10.
- The Engine's `result.json` from this run is included in this directory.

The synthetic random walk has a slight upward drift by construction; profit
on it says nothing about live markets. The point of the run is that the
document validates, trades, and respects its stop/target/time-stop/cooldown
rules end to end.

## AI disclosure

This strategy document and README were drafted with AI assistance, checked
by hand against the node catalog, and backtested as described above in `src/Bytex.Documents/Catalog` and the
shipped example documents.
