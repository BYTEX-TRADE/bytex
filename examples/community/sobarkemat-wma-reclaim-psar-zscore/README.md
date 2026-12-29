# WMA reclaim with Parabolic SAR up and z-score room

A long-only entry written as a strategy document. It buys on the bar
where the close crosses back above the weighted moving average (21),
only while Parabolic SAR (0.02, 0.2) is in its up direction, and only
while the z-score of the close over 50 bars sits between -0.5 and 1.

A WMA weights the newest bars most and drops the oldest ones
outright, so reclaiming it means the last few bars have already
turned up — it is not an old average finally catching up. On its own
that still fires on every bounce, including the ones inside a fall.
Parabolic SAR is the regime check: its dots sit below price and
accelerate toward it while the trend keeps making new highs, so an
up direction means the reclaim is happening with the prevailing
swing, not against a falling one. The z-score band is the stretch
check, in standard-deviation units rather than percent. Above -0.5
means the close is no longer deep below its own 50-bar mean, so the
entry is not catching a washout that is still falling. Below 1 means
it has not already run a full standard deviation above that mean,
where a fresh entry is mostly chasing a move that already happened.

The settings are the ordinary ones — WMA 21, SAR 0.02/0.2, z-score
over 50 bars — not fitted to the sample below. The risk numbers
match my other community entries so the runs stay comparable.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above WMA(21) on the bar close.
  - Parabolic SAR(0.02, 0.2) direction is up.
  - Z-score of the close over 50 bars is above -0.5 and below 1.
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
  --document examples/community/sobarkemat-wma-reclaim-psar-zscore/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-wma-reclaim-psar-zscore/backtest.json \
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

- 45 orders, 15 positions (15 closed, 0 still open at the end)
- Win rate 40.0% (6 winners, 9 losers)
- Total PnL -78.78 USDT (-0.01%), realized -78.78 USDT
- Commissions paid 398.38 USDT
- Max drawdown 294.34 USDT (0.03%), profit factor 0.83

Still a losing run, just a smaller loss than most of my one-minute
entries manage. The winners were bigger than the losers on average
(65.17 against 52.20 USDT), which is the part the SAR and z-score
filters were supposed to buy, but 398.38 USDT of fees on 45 orders
took it back. I am leaving the settings as they ran; changing them
after seeing this sample would just be fitting it.

The sample is synthetic one-minute data, so the numbers only show
the document validates, trades by its own rules, and accounts for
itself. They say nothing about live profitability, and this is not
investment advice. AI assistance was used to write and test this
entry; the run above is the one I reproduced locally before
submitting.
