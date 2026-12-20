# MACD zero-line trend

Takes the MACD cross only when the trend agrees, and lets the losing half of
those crosses be cut by a stop rather than by hope.

- **Market:** `SIM` `BTCUSDT` spot, one-minute bars from the seeded random walk
  the repository's examples use.
- **Entry:** the MACD line (12/26/9) crosses above its signal on a bar close,
  the MACD line is above zero, the close is above EMA(200), and the cooldown has
  expired. A market buy is submitted only while flat.
- **Exit:** the opposite MACD cross, the ATR stop, or the 4R target. The stop is
  2.5 × ATR(14) below the fill and moves to breakeven once the trade reaches 1R.
- **Sizing:** 1 % of equity risked against the stop distance, capped at 50 % of
  balance as notional.
- **Cooldown:** 10 bars after any close.

## Why these pieces

A bare MACD cross is the textbook whipsaw: on one-minute bars it fires both ways
inside the same hour. The EMA(200) filter drops every cross below the long trend,
and the zero-line condition drops the crosses that happen while the fast/slow
pair is still negative, which is most of the noise after a drop. What is left is
fewer, longer trades.

The first version had neither filter and 27 positions with a 34.6 % win rate and
−2.19 % net. Adding them cut the trade count to 18 and the loss to −0.27 %,
which is the honest size of the improvement: the filters helped, they did not
turn it into a winner.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `fast` | 12 | MACD fast EMA |
| `slow` | 26 | MACD slow EMA |
| `signalPeriod` | 9 | MACD signal EMA |
| `emaPeriod` | 200 | Trend filter EMA |
| `atrMult` | 2.5 | Stop distance in ATR |
| `trailAfterR` | 1 | Trail the stop to breakeven at this R |
| `cooldownBars` | 10 | Bars with no entry after a close |
| `riskPct` | 1 | Equity risked per trade, in percent |

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/StarryuB-macd-zero-line-trend/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/StarryuB-macd-zero-line-trend/backtest.json
```

## Figures to check

From `reports/macd-zero-line-trend/result.json` (the copy in this directory):

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 (2025-01-01 00:01 to 2025-01-04 11:20 UTC) |
| Orders | 83 |
| Positions | 18 (17 closed, 1 open at the end) |
| Win rate | 41.2 % (7 of 17) |
| Net PnL | −2,667.14 USDT (−0.27 %) |
| Realized PnL | −3,250.88 USDT |
| Commission paid | 17,886.53 USDT |
| Maximum drawdown | 4,959.13 USDT (0.50 %) |
| Starting balances | 1,000,000 USDT and 10 BTC |

## What these numbers do not say

- **It loses money on this data, and the fees are the reason it is not closer.**
  Gross before commission was about 14,635.65 USDT (realized plus fees)
  against 17,886.53 USDT paid to the venue. A strategy with this turnover needs a bigger edge per trade than a
  one-minute MACD cross gives.
- **Seventeen closed trades**, 41 % of them winners. That is a coin flip with a
  fee attached, and the sample is too small to claim otherwise.
- **The data is synthetic:** a seeded random walk with a drift. No gaps, no
  funding, no venue behaviour.
- **Nothing here has run against live or archived market data.**
