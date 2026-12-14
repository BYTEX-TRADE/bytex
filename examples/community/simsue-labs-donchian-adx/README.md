# Channel breakout with an ADX gate

A Donchian breakout that only trades when ADX says the market is trending.

- **Market**: `SIM` BTCUSDT, 1-minute bars from the engine's sample catalog.
- **Entry**: a close above the Donchian high of the previous `channelPeriod` bars (`excludeCurrent` on, so
  the bar being tested can be the one that breaks the channel) **and** ADX(14) above `adxFloor`.
- **Exit**: a stop at `stopAtr` × ATR(14) below the fill, a target at `targetR` × the risk, and once the trade
  has made `trailFromR` R the stop trails `trailAtr` × ATR behind the bar close.
- **Sizing**: fixed `size` BTC per trade, one position at a time (`onlyWhenFlat`).

## The idea

A breakout system has one failure mode that costs more than any other: taking a break inside a range that is
already poking above its own high. The channel cannot tell those apart — the range top and the trend's next leg
look the same to a `close > highest(20)`. ADX can. Below the floor, directional movement is balanced and the break
is inside noise; above it, one side is actually winning. Putting the two together is the whole strategy: the
channel decides *where*, the ADX gate decides *whether*.

The exit side is the standard breakout asymmetry. Most breakouts fail, so the stop is wide enough to survive the
retest (2 × ATR) and the target is far enough to pay for the losers (3 R). The trail is a compromise: it only
starts at 2 R, so it cannot cut a trade that has not yet proven itself, and it follows 1.5 × ATR behind the close
after that.

## Reproduce it

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-donchian-adx/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-donchian-adx/backtest.json --output ./reports
```

The run that produced `result.json` here is
[this workflow run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49378395261), on
`Bytex.TRADE/bytex` at the commit this pull request is based on, catalog generated with
`write-sample-catalog ./catalog 5000` (the engine's own generator, 5,000 bars, default seed).

`documents validate` answers:

```
Channel breakout with an ADX gate: valid (0 warnings)
```

## The figures

From `result.json` (USDT account, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` fills, SIM venue):

```
Orders:      108   Positions: 36 (closed 36, open 0)
Win rate:    41.7 %   Winners: 15   Losers: 21   Avg duration: 00:50:21
[USDT] start 1,000,000.00  end 999,914.63  pnl -85.37 (-0.01%)  fees 193.11
       max drawdown 115.68 (0.01%)  sharpe -8.49  sortino -8.87  profit factor 0.70  expectancy -2.37
```

Every number is in USDT; the BTC row of the same result is untouched, because this strategy only trades the
USDT leg.

## What this shows, and what it does not

It shows the document is structurally valid, that the graph runs, and that the risk node does what it claims:
36 round trips, no open position at the end, no faulted strategy. It does **not** show an edge, and it should not
be read as one:

- The data is 5,000 generated bars, not a market. A breakout strategy's whole result is a function of how much
  the generated series trends, which is a property of the generator.
- The fees (193.11) are more than twice the loss (85.37): at this trade frequency, the strategy is roughly flat
  before costs and negative after them, which is what a 41.7% win rate at a 3 R target and a 1.5 → 2 R trail
  will do when the trend regime it needs does not arrive.
- One-third of the parameters were chosen by reading the same run's output. Even on real data that would need
  a walk-forward, not a single sample.

What would make it real: the same test on archived exchange bars over several months, a walk-forward of the two
thresholds (`adxFloor`, `channelPeriod`) instead of my hand-picked pair, and a fee model of the venue it would
actually run on.
