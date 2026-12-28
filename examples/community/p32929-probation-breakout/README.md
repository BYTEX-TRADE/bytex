# Probation breakout (ETHUSDT, 4 hours)

A breakout is most uncertain on its first day. This strategy buys it with **half the risk** and puts the trade on
probation: 18 candles (three days) later the trade must be ahead by half of its initial risk. If it is, the second
half is bought. If it is not, nothing is sold; the first half simply stays the whole position.

Long only, Binance spot, one position at a time.

## Rules

Everything is decided at the close of a 4-hour candle.

| Step | Rule |
| --- | --- |
| Enter | The close crosses above the high of the previous 120 candles (20 days) and is above the 300-candle EMA. Buy at market, only when flat. |
| Stop | 3 x ATR(28) below the entry candle's close, resting at the venue. It never moves. |
| Probation | Exactly 18 candles after entry, if the open profit is at least 0.5R (R is the distance from entry to stop), buy the second half. This is asked once per trade. |
| Exit | The close is below the low of the previous 60 candles (10 days): sell everything. Otherwise the stop does. There is no profit target. |

## Risk

- Each half is sized so that a stop-out costs **0.5% of the balance** (`riskPercent`), about 1% for both. A gap or
  slippage through the stop can cost more.
- The second half uses the same stop, which is further away by then, so it buys fewer coins.
- Each buy may use at most 40% of the free USDT. No leverage and no shorts.
- The largest loss in the run below was 955 USDT on a 100,000 USDT account.

## Reproduce

Engine 1.0.1 (`0cc833d`). No account or key is needed. From the repository root:

```sh
S=examples/community/p32929-probation-breakout
python3 $S/fetch-data.py ETHUSDT ethusdt-4h.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ethusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document $S/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config $S/backtest.json --output ./reports
```

The CSV holds 19,520 candles, sha256
`c8e0db15268204c0e5df1ef1ce1a6b929b3368130993163af636bc28d6fa98a2`. Each row is stamped with the candle's close time.
Binance has no candle for 16 four-hour slots since 2018; they are left out, not filled in.

Assumptions: 100,000 USDT cash account, the instrument's own taker fee (0.1%) and the default fill model. That model
fills a market order halfway between the close and the candle's high (buy) or low (sell), which is a harsh price for a
4-hour candle. No latency. Any open position is closed at the end. No random seed is used by these settings.

## Result

`result.json` is the engine's file for **1 January 2023 to 30 November 2026**, the years that were not looked at while
the rules were written. Two runs gave the same file apart from the clock times.

| Figure | Value |
| --- | ---: |
| Orders / fills | 79 / 67 |
| Positions (closed) | 29 (29) |
| Second half bought | 9 of 29 |
| Final balance | 109,922.47 USDT (+9.92%) |
| Fees | 779.13 USDT |
| Max drawdown | 6,499.62 USDT (5.66%) |
| Win rate / profit factor | 27.6% / 1.85 |

## Does probation help?

A little, and not everywhere. "Full at once" risks the whole 1% at entry; "half only" never adds.

| Period | Market | Full at once | Half only | Probation |
| --- | --- | ---: | ---: | ---: |
| 2018-2022, used while building | ETHUSDT | +80.5%, dd 14.6% | +36.5%, dd 8.9% | +51.3%, dd 12.1% |
| | BTCUSDT | +94.8%, dd 10.5% | +43.2%, dd 5.9% | +53.0%, dd 6.9% |
| 2023-2026, run once at the end | ETHUSDT | +19.4%, dd 9.7% | +9.7%, dd 5.0% | +9.9%, dd 5.7% |
| | BTCUSDT | +24.8%, dd 12.1% | +12.3%, dd 6.3% | +14.0%, dd 7.0% |
| | SOLUSDT | +48.4%, dd 27.2% | +25.3%, dd 17.3% | +29.2%, dd 21.2% |

`dd` is the largest fall from a peak, measured at candle closes. In these runs the extra return came with about as
much extra drawdown, so probation is a way to hold less in unproven trades, not a source of extra profit.

## What else I tried, and limits

- **The first version was worse and was dropped.** It sold trades that failed probation. On 2018-2022 ETHUSDT all 12
  settings earned less than never selling early (+5.8% to +79.8% against +80.4%), because slow starters included
  later winners. That is why a failed probation now sells nothing.
- **The defaults were not tuned.** 18 candles and 0.5R were written down before the first run and kept. For the
  current rules, 12 settings (6, 12, 18 or 30 candles; 0, 0.5 or 1R) ended 2018-2022 between +34.5% and +56.0% on
  ETHUSDT and between +49.7% and +61.8% on BTCUSDT.
- **It earns far less than holding in a bull market.** From 2023 to 2026, holding returned +39% on ETH and +260% on
  BTC, with drawdowns of 68% and 55%.
- **29 trades is a small sample.** Nine of them got the second half, and fill prices matter: with one tick of slippage
  (`probSlippage: 1`) in place of the harsh default, the same ETHUSDT run ended at +12.5% instead of +9.9%.

Built and tested with an AI assistant. This is an example, not investment advice.
