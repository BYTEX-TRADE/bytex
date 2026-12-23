# Quiet range expansion

Buys a compressed range while it is still quiet, on the theory that the move
comes after the volume leaves, not during it.

- **Market:** `SIM` `BTCUSDT` spot, one-minute bars from the seeded random walk
  the repository's examples use.
- **Entry:** all three at once — the last 20 bars fit inside a band no wider than
  0.6 % of price, MFI(14) is below 45 (money flow is not excited yet), and the
  slope of on-balance volume over 10 bars is positive (accumulation the price has
  not shown). Market buy, only while flat.
- **Exit:** 3R target, or an ATR stop 2 × ATR(14) below the fill.
- **Sizing:** 1 % of equity risked against the stop distance, capped at 50 % of
  balance as notional.

## Why these pieces

Price compression alone is not a signal; it is a coil. The two order-flow
readings decide which way it is wound: MFI below its ceiling says the range is
being made without buying pressure, and a rising OBV slope inside that quiet
range says somebody is still accumulating. The entry is the combination, not the
compression.

Volume dry-up is the one direction in the open strategy PRs at the time of
writing that had no entries at all, which is why the document is built around it
rather than around another band or cross.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `rangeLookback` | 20 | Bars in the range |
| `maxWidthPct` | 0.6 | Widest the range may be, % of price |
| `mfiPeriod` | 14 | MFI period |
| `mfiCeiling` | 45 | MFI must be below this |
| `obvLookback` | 10 | Bars behind the OBV slope |
| `atrMult` | 2 | Stop distance in ATR |
| `targetR` | 3 | Target in R |
| `riskPct` | 1 | Equity risked per trade, in percent |

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/StarryuB-quiet-range-expansion/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/StarryuB-quiet-range-expansion/backtest.json
```

## Figures to check

From `reports/quiet-range-expansion/result.json` (the copy in this directory):

| Figure | Value |
| --- | --- |
| Bars processed | 5,000 (2025-01-01 00:01 to 2025-01-04 11:20 UTC) |
| Orders | 39 |
| Positions | 13 (12 closed, 1 open at the end) |
| Win rate | 100 % (12 of 12 closed) |
| Net PnL | +44,024.79 USDT (4.40 %) |
| Realized PnL | +41,620.15 USDT |
| Commission paid | 12,845.16 USDT |
| Maximum drawdown | 12,463.28 USDT (1.24 %) |
| Starting balances | 1,000,000 USDT and 10 BTC |

## What these numbers do not say

- **Twelve closed trades, all winners.** On a random walk with a drift that is a
  property of the sample, not evidence. The repository's own reference
  strategies win every trade on the same walk.
- **Fees are 23.6 % of the gross result.** Gross was about 54,465 USDT before
  commission.
- **The order-flow inputs are bar-built.** OBV and MFI here come from bar volume,
  not from the trade tape, so "accumulation" is an inference from bars, not an
  observation of who was buying.
- **The data is synthetic**, and nothing here has run against live or archived
  market data.
