# Band reclaim mean reversion (community strategy)

A JSON strategy document for the Bytex engine. It buys the *reclaim*, not
the dip: most mean-reversion entries catch a falling knife by buying the
first close below the lower Bollinger band. This one waits until price
closes back **above** the lower band, and only enters while the move is
still washed out — RSI below the cap and price still below the band
middle, so there is room left to revert.

## Market and timeframe

- Instrument in the submitted config: `SIM/BTCUSDT`, 1-minute bars
  (the engine's seeded sample catalog). The document itself only names
  the instrument once, so retargeting is a one-line edit.
- Because 1-minute bars are noisy, the band is slow: period 60, k = 2.5.
  An earlier 20 / 2.0 version traded 92 times on the same data and paid
  2,423.87 USDT of fees; the slower band trades far less (see Result).

## Entry and exit

Entry (all must hold on a bar close, only when flat):

1. Close crosses back above the lower Bollinger band (`cond.cross`).
2. RSI(14) is still below `rsiCap` (default 40).
3. Close is still below the band middle (`roomToMiddle`).
4. No loss cooldown is active (`risk.cooldown`, default 60 bars).

Exit (`risk.exit`, placed when the position opens):

- Stop 2 ATR below the entry price.
- Target at the band middle (level target, re-priced as the band moves).
- After +1R the stop trails to breakeven.
- Time stop after 240 bars.

## Position sizing and risk rules

- Fixed size, default 0.1 BTC, one position at a time (`onlyWhenFlat`).
- Worst case per trade is bounded by the 2-ATR stop; after a losing
  trade the strategy sits out 60 bars instead of revenge-trading the
  same dip.

## Reproduce the run

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
(.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64). Data is the engine's own
seeded synthetic catalog — generated locally, no download, no keys:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/toyeerq-glitch-band-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/toyeerq-glitch-band-reclaim/backtest.json --output ./reports
```

`documents validate` output: `Band reclaim mean reversion: valid (0 warnings)`.
The backtest writes `reports/band-reclaim-sample/result.json`; the copy
submitted here is that file, unedited.

## Result (synthetic data — plumbing evidence, not an edge)

5,000 seeded 1-minute bars, starting balances 1,000,000 USDT + 10 BTC:

| Figure | Value |
|---|---:|
| Orders / positions | 48 / 16 (15 closed, 1 open at the end) |
| Win rate (closed) | 73.3% (11 winners, 4 losers) |
| Fees | 162.20 USDT |
| Realized PnL | −25.72 USDT |
| Max drawdown | 44.65 USDT (0.0045%) |
| Ending USDT balance | 994,232.46 (cash is lower because 0.1 BTC is still held) |

Honest read: on a seeded random walk this loses a little, almost all of
it fees — which is the expected result for any strategy on data with no
edge, and exactly why the parameters favour trading rarely. AI tools
were used to draft the document; it was validated and backtested
locally with the commands above before submission.
