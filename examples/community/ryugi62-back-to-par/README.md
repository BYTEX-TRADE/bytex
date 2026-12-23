# Back to par

Buys USDC with USDT when it trades well under one dollar's worth, in three steps of fixed size, and sells when it is back at par. Spot, long only, no leverage, no indicator.

**Market** Binance spot USDC/USDT, 1-hour candles, January 2020 to November 2026.
**Result** 5 trades in almost seven years, +1,335.38 USDT on 100,000 (+1.34%), largest drawdown 573.64 USDT (0.57%). **One trade, the March 2023 depeg, made 1,274.84 of it.** Five trades prove nothing about the next one; what this entry offers is a rule that waits, and a loss that is bounded in advance.

## Idea

USDC can be redeemed for a dollar, so a discount to USDT usually closes. Usually: a discount is also what the start of a failure looks like. The strategy therefore never decides how much to risk from how good the price looks. The size of each step and the number of steps are fixed before the first order.

## Rules

| | |
|---|---|
| First buy | hourly close at or below 0.995 |
| Second buy | first filled, close at or below 0.985 |
| Third buy | second filled, close at or below 0.97 |
| Size | 5% of the free USDT balance each, market order |
| Sell all | close at or above 0.9995, or 336 hours (14 days) held |
| After a sale | no new buy until a close at or above 0.9995 |

The last rule matters most. After a sale on time with the price still low, the strategy does not buy the same fall again.

**What it can lose.** Three steps of 5% are 14.26% of the balance. If USDC went to zero while all three were held, that is the loss. There is no stop order, on purpose: in a depeg a stop sells the bottom, and it does not lower the worst case, which is a gap.

**Where the numbers come from.** A round trip costs 0.2% at the 0.1% fee used here. The first step is two and a half times that, so a trade that returns to par makes about 0.25% after costs. The numbers were set from that before the first backtest and not changed after it.

## Reproduce

Engine commit `0cc833d`, .NET SDK 10.0.100. From the repository root:

```sh
EX=examples/community/ryugi62-back-to-par
python3 $EX/prepare_data.py back-to-par-data
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path back-to-par-data/catalog --file back-to-par-data/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path back-to-par-data/catalog --file back-to-par-data/usdcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/USDCUSDT --candle-series bx-candle:v2/BINANCE/USDCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document $EX/strategy.json --catalog back-to-par-data/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $EX/backtest.json --output ./reports
```

`prepare_data.py` uses only the Python standard library. It downloads the monthly files from `data.binance.vision`, checks each against the SHA-256 Binance publishes beside it, and writes 56,598 rows with SHA-256 `d6bf91aeb72c399edb8aad5799586d833bf1ae19aade9f60d8d55d2abb28c74a`. No account or key is needed.

The archive has no candles from 26 September 2022 03:00 to 11 March 2023 15:00 UTC, when Binance did not list the pair. The gap is left as it is.

## Check

| `result.json` | |
|---|---|
| `totalOrders`, `totalPositions` | 12 (7 buys, 5 sells), 5 |
| ending balance | 101,335.3806096 USDT |
| commissions | 69.9498304 USDT |
| largest drawdown | 573.6384 USDT |
| `backtestStart`, `backtestEnd` | 2020-01-01 01:00, 2026-12-01 00:00 UTC |

Two runs gave the same file except for `runStarted`, `runFinished` and `elapsedSeconds`.

Fees are 0.1% on both sides. Market orders fill at the candle close plus one tick (`probSlippage` 1). The largest order was 15,588 USDC; the hour the first March 2023 order was sent traded 109 million.

## When the numbers are changed

These runs were made after the result above, to see what it depends on. None was used to choose anything.

| Change | Trades | Profit, USDT |
|---|---|---|
| none | 5 | 1,335.38 |
| first step 0.996 | 9 | 1,373.21 |
| first step 0.993 | 2 | 1,304.19 |
| first step 0.990 | 2 | 1,318.53 |
| second and third step 0.98, 0.95 | 5 | 1,335.38 |
| par 0.999 | 5 | 1,329.80 |
| par 1.000 | 4 | 1,323.20 |
| at most 168 hours | 5 | 1,299.56 |
| at most 720 hours | 5 | 1,343.17 |

By year: 2020 made 47.54 from 3 trades, 2021 made 12.99 from 1, 2023 made 1,274.10 from 1. 2022, 2024, 2025 and 2026 had no trade.

## Where it fails

- A stablecoin that does not come back. The bound above is then the loss.
- March 2023 was a good outcome, not a safe one. The pair was relisted already below all three steps, so the three buys went in within three hours (0.91291, 0.91281, 0.92091) instead of on the way down. It did not close at 0.9995 again in the next 336 hourly candles, so the time limit sold it, at 0.99909. Nobody knew on the day that it would get even that far.
- USDT is the yardstick. If USDT is the one that falls, USDC reads as expensive and the strategy does nothing.
- On an account with a zero-fee USDC pair the first step could sit closer to par. That was not tested.

Research and backtesting only, not advice. Written with the help of an AI coding assistant; every figure comes from the runs above.
