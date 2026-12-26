# Rebound speed

Does it matter how quickly price climbs back out of a sharp fall? This strategy buys BTC/USDT when half of a fall is recovered at least as quickly as it was lost.

**It lost money on the data it was not tuned on.** From 2024 to November 2026 it returned -6.38%, while Bitcoin itself rose about 41%. The entry is here because the idea is simple to test and the answer can be checked trade by trade. Do not trade it.

## Rules

Market: Binance spot BTC/USDT, one-hour candles, long only, one position at a time. Every decision uses closed candles.

1. In the last 168 candles, find the highest high (the peak), then the lowest low since it (the trough). Of equal prices the latest counts.
2. The fall must be at least 5% deep and 3 candles long.
3. Wait for the first close at or above the midpoint between peak and trough. Each trough is used once.
4. **Speed rule:** buy at market only if the climb from the trough took no more candles than the fall.
5. Rest a stop at the trough. After 168 candles (one week), cancel it and sell at market.

### Risk

- Each position is sized so that a stop at its trigger price loses 1% of the balance, with 0.15% cost per side included. A gap or slippage can make the loss larger.
- A position uses at most 95% of the balance. There is no leverage and no adding to a position.
- The stop is reduce-only and is sent as soon as the entry has filled. If it is refused, the position is closed at once.

## Results

Starting balance 100,000 USDT. Fees are 0.15% per side: Binance's 0.10% plus 0.05% for spread and slippage. On top of that the engine moves every market fill against the order.

| Run | Trades | Final USDT | Return | Max drawdown | Profit factor | Fees USDT |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Speed rule, 2020-2023 (tuning) | 113 | 103,845.40 | +3.85% | 13.16% | 1.07 | 6,471.83 |
| **Speed rule, 2024-Nov 2026 (holdout)** | 74 | 93,618.15 | **-6.38%** | 12.19% | 0.82 | 4,505.59 |
| Any speed, 2020-2023 | 133 | 102,630.56 | +2.63% | 18.61% | 1.04 | 7,911.08 |
| Any speed, 2024-Nov 2026 | 85 | 92,861.08 | -7.14% | 14.30% | 0.83 | 5,175.35 |

What this says:

- The speed rule lowered the drawdown in both periods, from 18.61% to 13.16% and from 14.30% to 12.19%. It did so with fewer trades, and part of the effect may be just that.
- It did not make the trades good. The profit factor hardly changes, and both versions lose in the holdout.
- "Faster is better" is not supported either. While tuning, climbs in a quarter or half of the time of the fall did no better than the rule above.

### How the settings were chosen

I tried 36 combinations on 2020-2023 only: drop 3, 5 or 8%, speed limit 0.25, 0.5, 1 or none, holding time 24, 72 or 168 candles. I picked round values, wrote them down and then opened 2024-2026 once, in a small Python prototype. The settings have not changed since. The prototype used a simpler fill model than the engine and lost 3.2% there. The table shows the engine's stricter figures. The holdout data starts on 25 December 2023 to fill the 168-candle window.

## Reproduce

Engine 1.0.1, commit `0cc833d`, .NET SDK 10.0.405. Run from the repository root. Python 3.11+ needs no extra packages.

```sh
P=examples/community/kaanerennn-rebound-speed
S=bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider

dotnet build $P/ReboundSpeed.csproj -c Release
mkdir -p plugins && cp $P/bin/Release/net10.0/ReboundSpeed.dll plugins/

python $P/tools/prepare.py ./rebound-data ./btc-1h.csv ./btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./rebound-catalog --file ./btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./rebound-catalog --file ./btc-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series $S --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- --log-level Warning --plugins ./plugins backtest --config $P/backtest.json --output ./reports
```

`backtest.json` holds the four runs of the table. `result.json` is the engine's report of the holdout run, `rebound-speed-holdout-2024-2026`.

**Data:** 83 monthly archives from [data.binance.vision](https://data.binance.vision), January 2020 to November 2026, public and without a key. `prepare.py` checks each one against the SHA-256 Binance publishes. The CSV must have 60,593 candles and SHA-256 `776f9780c8ab31dbf7c8eb7f7a545406ca0e48d23e7e089eb1fbd402a7ebe86a`. Binance has 31 hours missing in 15 places, which are left as they are.

`prepare.py` also writes the instrument definition, with Binance's tick and lot sizes of 26 December 2026. No random numbers are used.

## Check it without the engine

```sh
python $P/tools/verify.py ./btc-1h.csv $P/backtest.json ./reports
dotnet test $P/tests
```

`verify.py` finds the trades again from the candles in plain Python and shares no code with the strategy. For all four runs, 405 trades, it gets the same entry candle, stop price, exit candle and kind of exit. It also adds up the cash from the fills, which matches the reported balance to 8 decimals, and checks that every fill lies inside its candle.

The 22 unit tests use small hand-made price series for the detector and hand-computed amounts for the position size.

## Limits

- One market and one venue. 74 trades in the holdout are too few for a precise answer.
- Hourly candles cannot show the order of prices inside the hour. The engine assumes a path.
- The stop fills near its price unless the market gaps. In a crash the real loss can be larger.

Built and tested with Claude Code (AI).
