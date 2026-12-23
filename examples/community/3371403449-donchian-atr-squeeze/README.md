# Donchian expansion with ATR risk

## Idea

This document is an original long only breakout concept for `SIM:BTCUSDT` on one minute candles. It waits for a close above the previous 20 completed bars' high and requires ATR(14) to be at least 0.15% of the close. The channel excludes the current bar so the breakout threshold can actually be crossed. It buys a fixed 0.01 BTC and places a protective stop 2 ATR below the close. No leverage is assumed; the order quantity is deliberately small, and the stop is a risk control rather than a guarantee against gaps or fees.

The entry is a close above the prior Donchian upper band while the volatility condition is true. The stop exit is owned by `risk.exit`, which receives the ATR-derived stop price. This draft uses only built-in document node types. Confirm the risk node's exact catalog parameter and port contract with the target checkout's validator before claiming compatibility.

## Run and reproduce

From the upstream repository root, first prepare a catalog containing complete one minute BTCUSDT bars for the chosen date range. Record its source, exact files, date coverage, checksums and rights to share. Then run:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/3371403449-donchian-atr-squeeze/strategy.json --catalog <catalog-directory>
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/3371403449-donchian-atr-squeeze/backtest.json --output ./reports
```

The configuration currently points to `./catalog`, a placeholder that must be replaced by the prepared catalog. Keep the Engine revision, data identity, exact interval, fees, fill assumptions and output run ID with the eventual result. No result figures are claimed in this draft.

## Parameters and limits

- Donchian lookback: 20 bars, excluding current bar.
- Volatility gate: ATR(14) / close >= 0.0015.
- Entry: market buy, fixed 0.01 BTC.
- Stop: close - 2 × ATR(14), recalculated as the signal context allows.
- Scope: long only, one minute BTCUSDT, no pyramiding intended.

The document graph is a reviewable starting point. Validate its graph wiring and `risk.exit` behavior against the actual catalog before treating it as runnable.
