# ATR contraction breakout above EMA(20)

A long-only entry written as a strategy document. It buys on the bar
where the close crosses above EMA(20), but only while short-term
volatility is still contracted — ATR(5) divided by ATR(50) below
0.85 — the EMA(20) itself is sloping up over 5 bars, and the close
sits above EMA(200).

The ratio is the part I care about. A close crossing EMA(20) after
several loud bars is usually a chase: the move already happened and
the stop has to sit far away. Dividing a 5-bar ATR by a 50-bar ATR
asks a narrower question — were the last few bars quiet compared
with the last fifty? Below 0.85, the cross is the first push out of
a calm patch, and the 2 x ATR(14) stop is priced off calmer bars.
This is not a band squeeze: there is no Bollinger or Keltner band
anywhere in the document, only two ATR windows divided by each
other through `ind.math`. The EMA slope check keeps the fast average
pointing the same way as the trade, and EMA(200) keeps entries on
the trend side.

One honest note on the 0.85: my first ceiling was 0.75, and on the
5,000-bar sample below that produced no trades at all — on 1-minute
bars the 5-bar ATR rarely sits a full quarter below the 50-bar ATR
at the exact bar of a cross. 0.85 still requires the short window
to be at least 15% calmer than the long one, and it is the value
the reported run used.

## Rules

- Market: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`strategy.json`
  is written against the sample instrument so anyone can run it
  as-is).
- Entry, all at once, only while flat, and only after a 240-bar
  cooldown since the last close:
  - Close crosses above EMA(20) on the bar close.
  - ATR(5) / ATR(50) below 0.85.
  - EMA(20) slope over 5 bars above 0.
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
  --document examples/community/sobarkemat-atr-contraction-breakout/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sobarkemat-atr-contraction-breakout/backtest.json \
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

- 16 orders, 5 positions, all 5 closed
- Win rate 0.0% (0 winners, 5 losers)
- Realized and total PnL -251.05 USDT (-0.03%)
- Commissions paid 129.96 USDT
- Max drawdown 251.05 USDT (0.03%), profit factor 0.00

That is a losing run and I am reporting it as it came out. All five
entries were stopped or timed out below entry, and more than half
the loss is fees: 129.96 USDT of commissions against a -251.05
result at 0.25 BTC a trade on 1-minute bars. The contraction filter
did keep the trade count at five, but on this sample the quiet-bar
crosses simply did not follow through — the calm patch kept
resolving downward often enough that the breakeven trail never got
a chance to help. Five trades on synthetic data prove nothing about
the idea either way; the run shows the document validates, trades
by its own rules, and accounts for itself. It says nothing about
live profitability, and this is not investment advice.
