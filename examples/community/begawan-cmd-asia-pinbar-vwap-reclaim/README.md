# Asia pin-bar VWAP reclaim

Long-only mean reversion for the quiet Asia session. The idea: in a ranging
market, a bullish pin bar printed **below** the session VWAP is a rejection of
lower prices by buyers who only show up when the book is thin. The strategy
buys that rejection, but only while the regime agrees it is a range, and only
inside the Asia window. In a trend, or outside 00:00–08:00 UTC, it does
nothing at all.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere; nothing else in the document names the symbol)
- Input: 1-minute last-price bars, evaluated on bar close

## Entry (all must hold on the same bar)

1. Bullish pin bar (`cond.pattern.pinBar`, wick ratio ≥ 0.66, body ≤ 0.30 of
   the bar range)
2. Bar close inside the Asia window, 00:00–08:00 UTC (`cond.time.window`)
3. Close below the session VWAP (`ind.vwap`)
4. ADX(14) below 25 — ranging regime, not a trend (`adxCap` parameter)
5. RSI(14) below 45 — washed out, not chasing (`rsiCap` parameter)

## Exit and risk

- Market buy, sized at 10% of balance (`riskPct` parameter), one position at
  a time (`onlyWhenFlat`)
- Stop 1.5 × ATR(14) from entry (`atrMult` parameter)
- Target 1.5R, no trailing
- Time stop after 240 bars (four hours): a reclaim that has not happened by
  then is not coming, and the position must not drift into the London open

## Reproduce the reported figures

Engine commit `1aa9c57` (Release BYTEX Engine 1.0.1). The backtest uses the
repository's own seeded sample catalog, so no market data download is needed
and a reviewer gets the identical bars:

```sh
# from the repository root
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/begawan-cmd-asia-pinbar-vwap-reclaim/catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/begawan-cmd-asia-pinbar-vwap-reclaim/strategy.json
cd examples/community/begawan-cmd-asia-pinbar-vwap-reclaim
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json
```

`backtest.json` starts with 100,000 USDT and 0 BTC on the SIM cash venue,
taker fees as simulated by the engine. `backtest.json` in this directory is the
engine's own output from that run. Figures a reviewer can check in it:
57 orders, 15 positions (all closed), ending balance 100,384.4780705 USDT,
realized PnL +384.4780705 USDT (+0.38%), fees 300.68754908 USDT, maximum
drawdown 335.12550235 USDT (0.34%), win rate 66.7%, profit factor 1.86.

Honest caveat: the sample catalog is synthetic seeded data, not real BTCUSDT
history. These figures prove the document runs, trades only inside its stated
regime, and is reproducible — they are not evidence the idea is profitable on
a live venue. Fees ate most of the gross edge even here, which is exactly the
failure mode to watch if this is retargeted to real data.

This strategy, its document and this README were drafted with AI assistance;
the validation and backtest above were run locally and the numbers are the
engine's real output.
