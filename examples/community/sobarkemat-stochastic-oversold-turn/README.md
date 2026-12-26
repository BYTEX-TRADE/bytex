# Stochastic oversold turn in an uptrend

A long-only entry written as a strategy document. It buys on the bar
where stochastic %K (14/3) crosses above %D while %K is still under
30, and only when the close sits above EMA(200).

"Oversold" by itself tells you almost nothing — in a real downtrend
the stochastic can sit under 30 for days while price keeps falling,
and buying every bar of that is just catching the move on the way
down. Two things have to change before the reading means anything to
me. First, %K has to turn: the cross back above %D is the earliest
sign that the selling is actually easing, rather than still
accelerating. Second, the longer trend has to agree, which is what
EMA(200) is for. With the close above it, an oversold stochastic
reads as a dip inside an uptrend. Without it, the same reading is
just a downtrend being a downtrend.

I deliberately did not wait for %K to climb back out of the oversold
zone. By the time it crosses 30 the bounce this is trying to catch is
usually half over, and what is left rarely pays the fees on 1-minute
bars. The entry is the turn itself, taken early, with the stop doing
the work when the turn turns out to be a pause instead.

Settings are the textbook 14/3 and the usual 30 line. Nothing was
tuned against the sample below; the risk numbers (stop, target,
cooldown) match my other community entries so the runs stay
comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - %K crosses above %D on the bar close.
  - %K still below 30 at that bar.
  - Close above EMA(200).
- Size: fixed 0.25 BTC per trade.
- Exit, managed by `risk.exit` from the fill:
  - Stop 2 x ATR(14) below entry.
  - Target at 2.5R.
  - Once the trade is 1R in profit, the stop moves to breakeven.
  - Time stop after 480 bars.

## Reproduce the backtest

From the repository root, at commit `a0e400c`:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sobarkemat-stochastic-oversold-turn/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-stochastic-oversold-turn/backtest.json \
  --output ./reports
```

The catalog is the engine's own synthetic sample data: 5,000
one-minute BTCUSDT bars from `write-sample-catalog`, starting
balances 1,000,000 USDT and 10 BTC, cash account on the SIM venue,
default simulated fees and fills. No account, key, or downloaded
data needed.

## Result

`result.json` is the engine output from exactly that run (5,000
iterations). Figures a reviewer can check (USDT unless stated):

- 34 orders, 11 positions, all 11 closed
- Win rate 54.5% (6 winners, 5 losers)
- Realized and total PnL +252.64 USDT (0.03%)
- Commissions paid 295.14 USDT
- Max drawdown 151.20 USDT (0.02%), profit factor 2.16

Better than my last few entries on this sample, which I would not
read much into — eleven trades on synthetic 1-minute bars can flatter
almost any dip-buying rule, and the fee line (295.14 USDT to net
252.64) shows how much of the gross move the churn eats at this size
and timeframe. The run shows the document validates, trades by its
own rules, and accounts for itself. It says nothing about live
profitability, and this is not investment advice.
