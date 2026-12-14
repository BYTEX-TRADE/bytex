# Round-number bid

Market: `SIM/BTCUSDT` spot, 1-minute bars, last price. Long only.

## The idea

Traders and bots leave a lot of resting orders just around round prices, and bids tend to sit a little
*above* a round number rather than exactly on it (Osler, 2003, "Currency orders and exchange rate
dynamics", Journal of Finance). This strategy joins that queue: when the price drifts down close to the
round number under it, it rests a limit buy a few dollars above that number, and gives the bid only a
few bars to fill. Once filled it holds for a fixed take-profit or a fixed stop.

No other open entry uses `level.round` as its core, and it is the only one here that enters with a
resting limit order at a computed level rather than a market order on a signal.

## Rules

| Part | Rule |
| --- | --- |
| Round number | `level.round` on the close, step `step` (default 250 USDT) |
| Arm | close minus the round number under it is less than `arm` (60 USDT) |
| Entry | limit buy at that round number plus `front` (5 USDT), good till cancelled, only when flat |
| Unfilled bid | cancelled after `cancelBars` (15) bars |
| Stop | `stopPct` (0.25 %) under the fill price |
| Target | `targetPct` (0.45 %) over the fill price, which with the defaults ends a little before the next round number up |
| Size | `sizePct` (0.25 %) of the free USDT balance per trade, about 0.05 BTC |
| Trail | off (set explicitly; see the note below) |

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the version 2 strategy document |
| `backtest.json` | the run configuration below |
| `result.json` | `result.json` written by the Engine for exactly that run |

## Reproduce

Engine commit `a0e400c` (main, 12 Dec 2026). From the repository root:

```sh
# 1. check the document
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sireadell-round-number-bid/strategy.json

# 2. synthetic catalog: SIM/BTCUSDT, 5,000 one-minute bars, seed 7, start price 50,000
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. run it
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sireadell-round-number-bid/backtest.json --output ./reports
```

The Engine writes `reports/sireadell-round-number-bid/result.json`. Rerunning gives the same figures.

## Result (USDT)

Data: seed 7, 5,000 bars from 2025-01-01T00:01Z to 2025-01-04T11:20Z. Venue `SIM`, cash account,
1,000,000 USDT and 10 BTC to start, maker fee 0.02 %, taker fee 0.05 %.

| Figure | Value |
| --- | --- |
| Orders | 377 |
| Positions | 123 (122 closed, 1 still open at the end) |
| Winners / losers | 64 / 58 |
| Total PnL | -254.34 USDT (-0.03 %) |
| Commissions | 612.76 USDT |
| Max drawdown | 266.21 USDT (0.03 %) |
| Profit factor | 0.61 |

The ending USDT balance (997,245.49) is lower than start plus PnL because the last position is still
open and its cost sits in BTC.

**Read it honestly: this run loses money, and only because of fees.** Before commissions the trades
made about +357 USDT, then paid 613 USDT in fees. Two cautions: the synthetic series drifts upward,
which flatters any long-only rule, and a limit order on 1-minute bars is filled whenever the bar trades
through it, which is kinder than a real queue. On a longer run of the same generator (50,000 bars) the
picture is the same: 1,515 positions, -3,470.63 USDT after 7,563.44 USDT of fees.

## Notes from building it

- `risk.exit` trails the stop to breakeven after 1R even when the `trail` object is left out, so this
  document sets `"trail": { "enabled": false }` on purpose.
- With a much larger size (about 20 % of the balance), the protective stop filled only part of the
  position, the rest was left with no stop, and the strategy never traded again. The small default size
  avoids that.
