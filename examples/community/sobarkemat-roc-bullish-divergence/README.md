# ROC bullish divergence while momentum is still negative

A long-only reversal entry written as a strategy document. It buys
the bar that closes lower than every close of the previous 20 bars,
when ROC(10) on that bar is not at its own 20-bar low and is still
below zero.

The two halves of that rule disagree on purpose. A new 20-bar low
says sellers are still in charge of the level. ROC refusing to make
a new low at the same time says the speed of the fall is easing:
price is lower than it was, but it got there more slowly than the
last push down. That is the whole bet — the move is running out of
push before it runs out of room, so the entry does not wait for
price itself to turn up.

The below-zero check is what keeps the entry early instead of late.
Once ROC has crossed back above zero, momentum has already turned
and the divergence is old news; below zero, the turn is still ahead
of the trade if it comes at all. The cost of entering this early is
plain: some of these bars are only a pause in a fall that then
continues, and the stop is what pays for those.

ROC period 10 and lookback 20 are the ordinary settings for the two
nodes, not fitted to the sample below. The risk numbers match my
other community entries so the runs stay comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Bullish divergence over 20 bars between the close and ROC(10)
    (`cond.pattern.divergence`): close below every close of the
    previous 20 bars, ROC above its lowest value of those bars.
  - ROC(10) still below zero on that bar (`cond.compare`).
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
  --document examples/community/sobarkemat-roc-bullish-divergence/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-roc-bullish-divergence/backtest.json \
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

- 43 orders, 14 positions (14 closed, none open at the end)
- Win rate 28.6% (4 winners, 10 losers)
- Total PnL -275.34 USDT (-0.03%), all of it realized
- Commissions paid 373.28 USDT
- Max drawdown 410.83 USDT (0.04%), profit factor 0.53

A loss, and commissions are bigger than the loss itself: 373.28
USDT of fees against -275.34 USDT of PnL, so the trades before fees
were close to flat and the 14 round trips did the damage. Four
divergences travelled and ten were pauses that kept falling. Fourteen
trades is still a small sample, and nothing in it says a shorter
lookback or a different ROC period would fix the fee drag, so the
settings stay as they ran.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
