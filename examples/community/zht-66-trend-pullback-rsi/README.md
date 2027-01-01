# Trend pullback RSI recovery

Long-only pullback strategy for BTCUSDT on 1-minute bars (SIM venue in the
submitted backtest config). It buys a dip inside an uptrend only after momentum
has started to recover, instead of catching the fall or chasing a breakout.

## Idea

Three conditions must line up on the same bar close:

1. **Trend filter** — the close is above EMA(120), so the pullback is against a
   rising medium-term trend, not a downtrend.
2. **RSI recovery band** — RSI(14) is between 32 and 45: it has been oversold
   recently and is back above 32 (the selling pressure is easing), but it is
   still cheap enough that the entry is a pullback, not a chase.
3. **Rejection candle** — a bullish pin bar on the entry bar, i.e. sellers
   pushed price down intrabar and buyers took it back.

This differs from the shipped examples: it is not an EMA cross (no fast/slow
cross), not a range breakout (it buys weakness, not strength), and not a
support bounce (no range level; the trigger is momentum recovery plus candle
rejection inside a trend).

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the single instrument ref to
  a live venue symbol to run it elsewhere).
- Input: 1-minute last-price bars, evaluated at bar close.

## Entry and exit

- **Entry:** market buy when all three conditions above hold, only while flat,
  and not during the post-loss cooldown (below).
- **Stop:** 1.8 × ATR(14) below the fill price.
- **Target:** 1.6R (1.6 × the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +0.8R.
- **Time stop:** position closes after 240 bars if neither stop nor target hit.

## Position sizing and risk rules

- Size is 10% of the free quote balance per entry (`percentOfBalance`), one
  position at a time (`onlyWhenFlat`), long only, no leverage (cash account).
- After a losing position closes, no new entry for 60 bars (`risk.cooldown`),
  which stops the strategy from repeatedly buying the same failing pullback.
- Worst case per trade is roughly the stop distance on a 10%-of-balance
  position; there is no averaging down and no adding to a position.

## Parameters

| Parameter | Default | Meaning |
| --- | ---: | --- |
| `trendEma` | 120 | Trend filter EMA period (bars) |
| `rsiLow` / `rsiHigh` | 32 / 45 | RSI recovery band |
| `atrMult` | 1.8 | Stop distance in ATR(14) multiples |
| `sizePct` | 10 | Position size, % of balance |
| `cooldownBars` | 60 | Bars with no entry after a losing close |

## Reproduce the run

From the repository root, with the strategy directory placed at
`examples/community/zht-66-trend-pullback-rsi/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 43200
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zht-66-trend-pullback-rsi/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zht-66-trend-pullback-rsi/backtest.json --output ./reports
```

Data is the engine's own generated sample catalog, not market data:
`write-sample-catalog` writes the SIM BTCUSDT instrument (maker/taker fee
0.001) and 43,200 synthetic 1-minute bars
(`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`) from
`TestData.RandomWalkBars` with its defaults — seed 7, start price 50,000,
starting 2025-01-01T00:01:00Z, so the run covers 2025-01-01 to 2025-01-31
(30 days). Anyone can regenerate the identical catalog with the command
above; no download or subscription is needed. Synthetic data only shows the
strategy runs and how it behaves under the engine's fill/fee model — it says
nothing about live profitability.

Starting balance is 100,000 USDT (cash account, SIM venue, no leverage). The
engine writes `reports/zht66-trend-pullback-rsi/result.json`; the submitted
`result.json` is that file from the run below.

## Reported run

Engine commit `861579d4de8e525087ecb58f7569b8584a2b1ac3`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. `documents validate` (with and without
`--catalog`): valid, 0 warnings. Backtest headline figures from
`result.json` (all money in USDT):

| Figure | Value |
| --- | ---: |
| Iterations (bars) | 43,200 |
| Orders | 318 |
| Closed positions | 106 (32 winners, 74 losers, 0 open) |
| Win rate | 30.2% |
| Ending balance | 98,044.53 USDT |
| Realised P&L | -1,955.47 USDT (-1.96%) |
| Commissions | 2,100.51 USDT |
| Max drawdown | 1,999.82 USDT (2.00%) |
| Profit factor | 0.27 |

The strategy lost money on this sample, and commissions alone exceed the
loss: at a 0.1% taker fee each way, 106 round trips on a 10%-of-balance
position cost about 2.1% of starting equity. That is the honest result of
the submitted configuration; the risk rules did bound the damage (worst
single position -50.62 USDT, max drawdown 2.00%). Rerunning the backtest
reproduced `result.json` exactly apart from the run timestamps and elapsed
time.

## Disclosure

The strategy document and this README were drafted with AI assistance and
checked against the engine's node catalog (`docs/concepts/documents.md`).
Validation and backtest figures above are from actually running the engine.
