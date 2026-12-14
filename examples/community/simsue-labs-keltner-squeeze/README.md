# Bollinger-inside-Keltner squeeze breakout

A volatility squeeze, armed by one channel and triggered by the other: trade the first close above the upper
Bollinger band after the Bollinger band has been sitting inside the Keltner channel.

- **Market**: `SIM` BTCUSDT, 1-minute bars from the engine's sample catalog.
- **Squeeze**: `Bollinger(bbandPeriod, bbandK)` upper below `Keltner(keltnerPeriod, keltnerK, keltnerAtrPeriod)`
  upper **and** the Bollinger lower above the Keltner lower — the two bands have crossed over, so realised
  range is narrower than the recent average range that Keltner measures.
- **Arming**: a latch is set while the squeeze holds. It is cleared when the strategy goes back to looking for
  an entry, so a squeeze that already produced a trade cannot arm the next one.
- **Entry**: the first bar that closes above the upper Bollinger band while the latch is set.
- **Exit**: stop `stopAtr` × ATR(14) below the fill, target `targetR` × the risk, the stop trails `trailAtr` × ATR
  behind the close once the trade is `trailFromR` R in profit, and a `timeStopBars` time stop.
- **Cooldown**: `cooldownBars` bars after any closed position before the next entry can be taken.
- **Sizing**: fixed `size` BTC per trade, one position at a time.

## The idea

A squeeze is not a signal; it is a statement about the past — the last `bbandPeriod` bars moved less than the
average range over `keltnerAtrPeriod` bars, which is exactly what "Bollinger inside Keltner" means. What it
buys is a *state*: after a quiet stretch, the first close that leaves the band is more likely to be the start of
something than a random poke, because the poke is expensive relative to what the market has been doing.

That is also why the entry is one-sided here. A squeeze says the range will expand, not which way; the close
above the upper band picks the direction and pays for it with a worse entry than the lower-band one would have
been if it had gone down instead. The target at 3 R is the compensation for those wrong-way entries.

The latch matters more than it looks. Without it, every bar that closes above the band after any squeeze in the
past would be an entry, and the document would be a band breakout with extra steps. With it, a squeeze arms
exactly one entry, and the next one has to be earned by a new squeeze.

## Reproduce it

From the repository root:

```
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-keltner-squeeze/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-keltner-squeeze/backtest.json --output ./reports
```

The run that produced `result.json` here is
[this workflow run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49390879718), on
`BYTEX-TRADE/bytex` at the commit this pull request is based on, catalog generated with
`write-sample-catalog ./catalog 5000` (the engine's own generator, 5,000 bars, default seed).

`documents validate` answers:

```
Bollinger-inside-Keltner squeeze breakout: valid (0 warnings)
```

## The figures

From `result.json` (USDT account, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` fills, SIM venue):

```
Orders:      141   Positions: 47 (closed 47, open 0)
Win rate:    42.6 %   Winners: 20   Losers: 27   Avg duration: 00:52:25
[USDT] start 1,000,000.00  end 999,951.23  pnl -48.77 (0.00%)  fees 247.69
       max drawdown 160.80 (0.02%)  sharpe -1.99  sortino -2.55  profit factor 0.86  expectancy -1.04
```

The BTC row of the same result is untouched, because the strategy only trades the USDT leg.

## What this shows, and what it does not

It shows the document is structurally valid, that the graph runs, that `flow.latch` does what it claims (one
entry per squeeze, not one per bar), and that the risk node covers every position: 47 round trips, no open
position at the end, no faulted strategy.

It does **not** show an edge:

- The data is 5,000 generated bars, not a market. How often one band sits inside the other is a property of how
  the generator draws its range, so the 47 trades here are the generator's schedule as much as the strategy's.
- **The fees are five times the loss.** Gross of commissions the run is about +199 USDT and net of them it is
  -48.77: at this trade frequency on a 1-minute series, the strategy is fighting the cost of being right often
  enough, which is the honest lesson of the run rather than a footnote to it. On a venue with a real fee model
  and a slower timeframe the same rule would be a different experiment.
- One sample, one seed, and both the 3 R target and the trail were picked by looking at this run's output.

What would make it real: archived exchange bars over several months, a walk-forward across `bbandK` and
`keltnerK` (the two numbers that decide whether a squeeze is rare or constant), and a fee model of the venue it
would actually run on.
