# Chande washout rebound

Long-only mean reversion on 1-minute BTC/USDT bars, built as a version 2
strategy document. It buys a washout only when momentum has started to
recover, price is still statistically stretched, and the market is not in a
strong trend. It is deliberately selective: on 1-minute bars, fees punish
frequent entries, so the defaults trade rarely and sit out after a loss.

## Rules

Entry, all on the same bar close, only while flat:

1. Chande momentum oscillator CMO(14) crosses up through -50. The washout
   has happened and momentum is recovering, rather than still falling.
2. Z-score of close over 50 bars is below -1.8. Price is still stretched
   below its rolling mean, so there is room to revert.
3. ADX(14) is below 25. A strong trend vetoes the trade: mean reversion
   against a trending market is how this idea loses.
4. At least 120 bars have passed since the last losing position closed.

Position and risk:

- Fixed size 0.25 BTC per trade (parameter `size`).
- Stop 1.5 ATR(14) below entry, target 2R, stop trails to breakeven after
  1R, time stop after 120 bars.
- One position at a time (`onlyWhenFlat`), phases keep entry nodes inactive
  while a position is being managed.

Parameters: `cmoPeriod`, `washout`, `zPeriod`, `zEntry`, `adxCap`, `size`,
`stopAtr`, `cooldownBars`. Changing only these values is not the idea; the
idea is the combination of a momentum-recovery trigger, a stretch filter, a
trend veto and a post-loss cooldown.

## Reproduce

Engine commit used for the reported run:
`a0e400c3438e29dd0839bca6b081491c097606b2`.

Data is the repository's seeded synthetic random walk, generated rather
than stored, so no data files are redistributed: 20,000 one-minute
SIM BTC/USDT bars, seed 7, start price 50,000 USDT, starting balances
1,000,000 USDT and 10 BTC, instrument fees 0.1% maker/taker as defined by
the example instrument. From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/saffattestnet-chande-washout/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/saffattestnet-chande-washout/backtest.json \
  --output ./reports
```

The validator answers `valid (0 warnings)`. The backtest writes
`reports/chande-washout/result.json`; the copy submitted here as
`result.json` is that file minified, with no values changed.

## Reported result

Synthetic data, 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars:

- 63 orders, 21 positions, all closed, win rate 28.6% (6 winners, 15 losers)
- USDT: 1,000,000.00 -> 999,166.90, PnL -833.10 (-0.08%), realized -833.10
- Fees 761.24 USDT, max drawdown 838.45 USDT (0.08%), profit factor 0.25
- BTC balance unchanged at 10.00

Honest reading: this loses money on the synthetic walk, and almost all of
the loss is fees (761.24 of the 833.10). A looser parameter set
(washout -40, zEntry -1.2, adxCap 30, cooldown 30) traded 74 times and lost
1,974.77 USDT with 2,527.25 in fees, which is why the defaults are strict.
The synthetic series has no real mean-reversion structure to harvest, so
this result says the risk controls bound the damage; it does not show an
edge. Do not trade this live on the strength of this backtest. A reviewer
can check the fills, final balance and drawdown above against `result.json`
and rerun the commands to reproduce them.

AI assistance disclosure: this strategy, document and README were prepared
with AI assistance and run by the author before submission.
