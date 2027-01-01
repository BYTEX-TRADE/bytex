# RSI reversion guard

A mean-reversion long strategy for the BYTEX Engine, submitted for the
Bytex Open-Source Trading Engine Hackathon (community strategy track).

## Idea

Short-term oversold bounces are a different bet from trend following: instead
of buying strength, this strategy buys weakness only when momentum is
stretched, and lets a hard risk bracket decide the exit.

- **Market / timeframe:** SIM BTCUSDT, 1-minute bars (the generated sample
  catalog, see below).
- **Entry:** market buy when RSI(14) is below 32 (oversold threshold is a
  parameter). `onlyWhenFlat` keeps at most one position open.
- **Exit:** `risk.exit` bracket — stop 1.5% below the fill, target 2.5% above
  the entry, and a 240-bar time stop so a position never lingers.
- **Sizing / risk:** fixed 0.05 BTC per trade. Worst planned loss per trade is
  about 1.5% of position value plus fees; no averaging down, no stacking.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
The backtest uses the synthetic sample catalog the examples project generates
(5,000 one-minute bars, deterministic), starting balances 1,000,000 USDT and
10 BTC, default SIM fees/fills. Generated data proves the document runs and
the figures reproduce; it is not profitability evidence on a real venue.

```sh
# from the repository root
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/minhngoc33-rsi-reversion-guard/strategy.json

cd examples/community/minhngoc33-rsi-reversion-guard
dotnet run --project ../../Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project ../../../src/Bytex.Cli -- backtest \
  --config ./backtest.json --output ./reports
```

Note: `backtest.json` paths are relative to this directory, so run the
backtest command from here.

## Result (result.json)

5,000 iterations, 2025-01-01T00:01Z to 2025-01-04T11:20Z:

- Orders 46, positions 12 (11 closed, 1 open at the end)
- Win rate 54.5% (6 winners, 5 losers), average duration 03:57:43
- USDT: start 1,000,000.00, end 997,188.82 cash plus 0.05 BTC open position;
  PnL +65.03 USDT (realized +59.76, unrealized +5.27), fees 60.45 USDT
- Max drawdown 65.95 USDT, profit factor 1.69

AI use: this strategy document and README were drafted by Pip, an AI agent,
on behalf of the account owner; every figure above is from an actual local
run on 23 Dec 2026 and `strategy.json` passes `documents validate` with
0 warnings.
