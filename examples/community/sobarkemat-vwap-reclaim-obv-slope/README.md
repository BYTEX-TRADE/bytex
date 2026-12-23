# VWAP reclaim with OBV slope and ROC thrust

A long-only entry written as a strategy document. It buys on the bar
where the close crosses back above the daily VWAP, but only if
on-balance volume has been rising over the last 30 bars, the 10-bar
rate of change is already above +0.05%, and the close is above
EMA(200).

Price crosses VWAP all the time just by wobbling around the day's
average, so the cross alone tells me very little. The OBV slope is
the part I care about: it asks whether volume has actually been
accumulating over the last half hour of bars, instead of the cross
being one thin print. ROC adds a small thrust requirement, and the
EMA check keeps entries on the same side as the slower trend.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is). VWAP here is the engine's daily-resetting VWAP.
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above VWAP on the bar close.
  - OBV slope over 30 bars above 0.
  - ROC(10) above +0.05%.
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
  --document examples/community/sobarkemat-vwap-reclaim-obv-slope/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-vwap-reclaim-obv-slope/backtest.json \
  --output ./reports
```

The catalog is the engine's own synthetic sample data: 5,000
one-minute BTCUSDT bars from `write-sample-catalog`, starting
balances 1,000,000 USDT and 10 BTC, cash account on the SIM venue,
default simulated fees and fills. No account, key, or downloaded
data needed. Note the 5,000 bars span about three and a half days,
so the daily VWAP resets a few times inside the run.

## Result

`result.json` is the engine output from exactly that run (5,000
iterations). Figures a reviewer can check (USDT unless stated):

- 15 orders, 5 positions, all 5 closed
- Win rate 40.0% (2 winners, 3 losers)
- Realized and total PnL +49.55 USDT (0.00%)
- Commissions paid 134.56 USDT
- Max drawdown 138.21 USDT (0.01%), profit factor 1.44

The positive number is smaller than the fees paid to get it:
134.56 USDT of commissions against a +49.55 result, so the gross
edge on this sample was mostly spent on trading costs. The filters
kept the trade count down to five, which helps, but at 0.25 BTC a
trade on 1-minute bars the fee drag is still the main opponent.
Five trades on synthetic data prove nothing about the idea either
way; the run shows the document validates, trades by its own
rules, and accounts for itself. It says nothing about live
profitability, and this is not investment advice.
