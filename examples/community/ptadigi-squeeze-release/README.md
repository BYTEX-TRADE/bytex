# Squeeze release with a trend gate

Most Donchian breakouts on 1-minute bars are noise. The channel breaks, price falls back inside, and the stop pays for the lesson. This strategy only buys the breakout when two other things are true at the same bar close.

First, volatility was compressed. The Bollinger width (20 bars, 2 sigma) sits below its own 50-bar rolling mean, measured as a z-score under 0. A breakout out of a squeeze has somewhere to go. A breakout after volatility already expanded is usually late.

Second, a trend is actually present. ADX(14) is above 20 and +DI is above -DI. Breakouts against a flat or falling directional index are the ones that die at the channel edge.

## Rules

- Market: BTCUSDT, 1-minute bars, long only.
- Entry, all at bar close: close crosses above the 20-bar Donchian upper band (current bar excluded, so the cross can happen), Bollinger width z-score below 0, ADX above 20, +DI above -DI.
- Sizing: risk 0.1% of balance per trade, stop distance measured from the channel low with a 1.5 ATR offset. One position at a time.
- Exit: stop under the channel low minus 1.5 ATR, target 2R, trail to breakeven after 1R. No time stop.

Parameters are in `strategy.json`: `channel`, `squeezeZ`, `adxFloor`, `atrMult`, `riskPct`.

## Reproduce the backtest

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data is the engine's synthetic sample catalog, 20,000 one-minute bars, generated locally. Nothing here is market data and the profit figure below says more about the sample generator's drift than about the strategy. What the run proves is that the document validates, the gates fire, orders fill, and the risk exit closes positions.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ptadigi-squeeze-release/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/ptadigi-squeeze-release/catalog 20000
cd examples/community/ptadigi-squeeze-release
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

`backtest.json` starts with 1,000,000 USDT and 10 BTC on the SIM venue. `result.json` is the engine's own output from that run. Figures a reviewer can check in it: fills, closed positions, final USDT balance, maximum drawdown, commissions paid.

## What I would check before trusting it

Run it on real archived bars, not the sample catalog. The squeeze gate is the part most likely to be wrong: on real data the width z-score and the breakout bar often disagree by one bar, and a one-bar delay changes which breakouts qualify. I would also sweep `squeezeZ` between -1 and 0.5 before touching anything else, because that single number decides how much compression counts as a squeeze.
