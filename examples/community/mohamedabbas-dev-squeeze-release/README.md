# Squeeze release with volume confirmation

An original long-only BYTEX strategy document. It does not trade every
volatility expansion: it first requires a sustained Bollinger/Keltner
contraction, then asks for trend, momentum, and volume confirmation before
buying the release.

## Market and timeframe

- Instrument in the submitted configuration: `SIM/BTCUSDT`
- Input: one-minute, last-price bars
- Evaluation: bar close
- Direction: long only, one position at a time

The same document can be retargeted by changing the instrument and candle
series, but the figures below belong only to the submitted synthetic run.

## Entry rules

All of the following must be true on the entry bar:

1. The 40-bar Bollinger Bands (2 standard deviations) sit inside the 40-bar
   Keltner Channel (1.5 ATR), and that contraction has held for at least
   15 consecutive bars.
2. The close crosses above the upper Bollinger Band.
3. The 150-bar EMA has a positive 10-bar percentage slope.
4. RSI(14) is between 55 and 68 inclusive.
5. On-balance volume has a positive 10-bar slope.
6. The 180-bar cooldown after the previous close has expired.

## Exit and risk rules

- Position size targets 0.25% of balance at risk, with estimated notional
  capped at 1% of the free balance.
- Initial stop: 1.5 × ATR(14) below entry.
- Target: 2.2R.
- After price reaches 1R, the stop trails to breakeven.
- Time stop: 240 bars.
- Cooldown: 180 bars after any closed position.
- New entries are blocked while a position is open.

The notional ceiling matters on one-minute bars: without it, a very small
ATR stop can make risk-percent sizing buy a much larger position than the
strategy intends.

## Reproduce the submitted result

Engine commit used for this run:

```text
0cc833dadc17d5e616a2109f1c7f184541184ab8
```

From the repository root, generate the deterministic synthetic catalog. The
examples project uses seed 7 and a 50,000 USDT starting price.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/<github-handle>-squeeze-release/strategy.json \
  --catalog ./catalog
cd examples/community/<github-handle>-squeeze-release
dotnet run --project ../../../src/Bytex.Cli -- backtest \
  --config ./backtest.json --output ../reports
```

The submitted `backtest.json` expects the catalog at `../catalog` relative to
this directory and writes reports to `../reports`. It starts with
100,000 USDT and 0 BTC, uses the simulated venue's OHLC-path bar execution,
and applies the engine's simulated fills and commissions. No parameter
overrides are used; the defaults in `strategy.json` are the tested values.

## Submitted result

The run covers 20,000 synthetic one-minute bars from
2025-01-01T00:01:00Z to 2025-01-14T21:20:00Z.

| Figure | Result |
| --- | ---: |
| Orders | 105 |
| Closed positions | 35 |
| Winners / losers | 10 / 25 |
| Win rate | 28.6% |
| Starting balance | 100,000.00 USDT |
| Ending balance | 99,941.92241971 USDT |
| Net PnL | -58.07758029 USDT (-0.0581%) |
| Commissions | 70.00442802 USDT |
| Maximum drawdown | 67.30967726 USDT (0.0673%) |
| Profit factor | 0.3435 |

`result.json` is the engine result from this configuration. The synthetic
random-walk data is a reproducibility and risk-control check, not evidence
that the strategy is profitable on a live market. In this run commissions
exceeded the gross trading result, which is precisely why the strategy uses
a long cooldown and a hard notional ceiling.
