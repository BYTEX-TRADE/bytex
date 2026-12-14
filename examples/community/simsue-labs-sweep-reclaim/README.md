# Swing-low sweep and reclaim

A pivot low that gets swept and then reclaimed, taken only when the sweeping bar is a bullish pin bar and price is above its trend EMA.

- **Market**: `SIM` BTCUSDT, 1-minute bars from the engine's sample catalog.
- **Pivot**: `level.swing` with `swingStrength` bars on each side; it publishes the last *confirmed* pivot high and low, so the level is one that already has `swingStrength` bars to its right.
- **Entry**, all four on the same bar:
  1. `low < pivot low` — the bar trades through the last pivot low, which is where stop orders sit;
  2. `close > pivot low` — it closes back above the level, so the break did not hold;
  3. a bullish pin bar (`wickRatio` wick, at most `bodyMax` body) — the selling was absorbed inside the same bar;
  4. `close > EMA(trendPeriod)` — the sweep is a pullback inside an up market, not a knife in a downtrend.
- **Exit**: stop `stopAtr` × ATR(14) below the fill, target `targetR` × the risk, and a `timeStopBars` time stop, because a reclaim that stops moving is a reclaim that failed quietly.
- **Sizing**: fixed `size` BTC per trade, one position at a time.

## The idea

A stop run and a breakdown look identical to a level test: price goes under the pivot either way. What separates them is what happens in the bars around it, so the strategy asks for three separate pieces of evidence instead of one: the sweep (the low took the level), the reclaim (the close refused it), and the pin (the same bar shows the rejection rather than a slow drift back up). The trend EMA is there because a sweep-and-reclaim in a falling market is a dead-cat bounce with extra steps — the same shape, a much worse payoff.

The exit side is deliberately not clever. The thesis is that the level held, so the trade is wrong as soon as price is back under the level with room to run; two ATR is far enough to survive a second test of the level and near enough that the 2 R target is reachable inside the same session. The time stop exists because the failure mode of a reversion entry is not a loss, it is a position that sits still while the next setup goes by.

## Reproduce it

From the repository root:

```
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-sweep-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-sweep-reclaim/backtest.json --output ./reports
```

The run that produced `result.json` here is
[this workflow run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49390352571), on
`BYTEX-TRADE/bytex` at the commit this pull request is based on, catalog generated with
`write-sample-catalog ./catalog 5000` (the engine's own generator, 5,000 bars, default seed).

`documents validate` answers:

```
Swing-low sweep and reclaim: valid (0 warnings)
```

## The figures

From `result.json` (USDT account, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` fills, SIM venue):

```
Orders:      39   Positions: 13 (closed 13, open 0)
Win rate:    38.5 %   Winners: 5   Losers: 8   Avg duration: 00:26:32
[USDT] start 1,000,000.00  end 999,947.81  pnl -52.19 (-0.01%)  fees 69.91
       max drawdown 54.35 (0.01%)  sharpe -9.28  sortino -9.69  profit factor 0.51  expectancy -4.01
```

The BTC row of the same result is untouched, because the strategy only trades the USDT leg.

## What the one parameter that matters does

The trend filter decides how many sweeps are even considered. The same document, with
`trendPeriod` 100 instead of 50 and a stricter pin (`wickRatio` 0.66, `bodyMax` 0.35, `swingStrength` 3),
ran on the same catalog as
[run 49389658025](https://github.com/simsue-labs/ext-f-audit/actions/runs/49389658025):

```
Orders:      27   Positions: 9 (closed 9, open 0)
Win rate:    33.3 %   Winners: 3   Losers: 6
[USDT] pnl -43.96   fees 48.06   profit factor 0.44
```

Fewer trades, the same shape. The looser setting is the default here because nine round trips is too
few to read for anything, and the honest statement of this document is its structure, not its result.

## What this shows, and what it does not

It shows the document is structurally valid, that the graph runs, that `level.swing` publishes a level
the rest of the graph can compare against, and that the risk node does what it claims: 13 round trips,
no open position at the end, no faulted strategy.

It does **not** show an edge:

- The data is 5,000 generated bars, not a market. A pivot is a property of the series, so how often
  `level.swing` publishes one — and how often the price comes back to it — is the generator's choice as
  much as the strategy's.
- Fees (69.91) are larger than the loss (52.19). Before costs the strategy is roughly flat on this
  sample, which is what a 38.5% win rate at 2 R with a time stop will do when the reclaims do not follow
  through.
- 13 trades is a sample, not a result. The two settings above are close enough that the difference
  between them is noise, and neither was chosen by anything but the same run's output.

What would make it real: archived exchange bars over several months, the same rule walked forward across
`swingStrength` and `trendPeriod` instead of two hand-picked pairs, and a fee model of the venue it would
actually run on.
