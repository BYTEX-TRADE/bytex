# Ichimoku Fibonacci Pullback (IFP)

## Overview

IFP is a Bytex C# community strategy prototype for BTCUSDT linear perpetuals. It looks for pullbacks within a confirmed directional impulse, using Ichimoku for trend context and Fibonacci retracement levels for location. The strategy is intended as a reproducible engineering example, not an investment recommendation.

## Market and timeframe

- Market: BTCUSDT linear, USDT-settled perpetual
- Bars: H1 Last-price candles

## Entry rules

Only completed, non-revision candles are processed. Long entries require close above the Ichimoku cloud (9/26/52), a valid bullish impulse from confirmed 5-left/5-right fractals, a close within its 0.618–0.786 retracement zone, RSI(14) above 50, and a close above the previous completed candle’s high. Shorts use the mirrored conditions below the cloud, RSI below 50, and a close below the previous candle’s low. Impulses are invalidated when a later confirmed opposing swing breaks the origin.

## Exits and risk

The structural stop sits beyond the relevant confirmed swing with a configurable ATR(14) buffer (default 0.5 ATR). The initial target is 2R. RiskSizer plans at most 1% of calculated equity, sizes for entry-to-stop distance, instrument constraints, and estimated entry/exit fees. Bytex bracket orders manage contingent exits; planned risk is not a guarantee of realized loss. Slippage, gaps, and fees can increase losses beyond 1%.

## Architecture and files

`IfpStrategy` coordinates completed bars, indicators, confirmed fractals, Fibonacci impulse tracking, signal evaluation, risk sizing, and bracket orders. The components are separated into `ConfirmedFractalDetector.cs`, `FibonacciImpulse.cs`, `IfpSignalEvaluator.cs`, and `RiskSizer.cs`.

- `IFP.csproj`: loadable strategy plugin
- `backtest.json`: deterministic synthetic backtest configuration
- `result.json` and `reports/ifp-synthetic-h1-v1/`: checked-in engine result and exports
- `SyntheticData/`: deterministic fixture generator
- `execution-sensitivity.md` and `ExecutionSensitivity/`: stress scenario report and runner
- `tests/Bytex.IFP.Tests/`: component and integration tests

## Build, tests, and backtest

From the repository root, the reproduction commands are:

```sh
dotnet build examples/community/danny-ichimoku-fibonacci-pullback/IFP.csproj
dotnet test tests/Bytex.IFP.Tests/Bytex.IFP.Tests.csproj
dotnet run --project examples/community/danny-ichimoku-fibonacci-pullback/SyntheticData/IfpSyntheticData.csproj
dotnet run --project src/Bytex.Cli -- --plugins examples/community/danny-ichimoku-fibonacci-pullback/bin/Debug/net10.0 backtest --config examples/community/danny-ichimoku-fibonacci-pullback/backtest.json
```

The generator creates the fixture catalog. The CLI writes engine reports under `reports/ifp-synthetic-h1-v1/`; `result.json` is the preserved submission result. These commands document reproduction; current restore restrictions mean successful build/test status is not claimed here.

## Synthetic backtest result

**The input is deterministic synthetic data, not historical BTCUSDT data. The result does not demonstrate a profitable real-market trading edge.** The fixture has 166 authored H1 OHLC candles from 2024-01-01 01:00 UTC through 2024-01-07 22:00 UTC. Seed `20260317` affects generated volume only.

The checked-in engine result reports 2 closed positions, 4 fills, ending balance 100,975.41281779 USDT, commissions 4.55548221 USDT, and maximum drawdown 1,019.89370325 USDT. The baseline assumes same-signal-close market fills, zero configured slippage and latency, taker fees for market/stop fills, maker fees for resting targets, and the documented OHLC path. Neither trade touches both stop and target in the same candle. These figures describe only this synthetic fixture.

## Execution sensitivity

`execution-sensitivity.md` compares baseline with one-tick entry slippage, a 0.10% taker fee, one-tick-worse stop fills, and a combined case, holding bars and strategy parameters fixed. Four stress cases exceed the planned 1% short risk by 0.35–3.58 USDT. The report documents modeled fill prices and assumptions. The engine’s JSON configuration does not model a multi-tick stop gap; live fills can be worse.

## Limitations and risks

- No historical market-data validation or out-of-sample performance test has been performed.
- Synthetic results are not evidence of profitability.
- Funding costs are not represented in the backtest.
- OHLC candles do not reveal the true intrabar path; the engine uses its configured path assumption.
- Signal-close sizing cannot account for live spread, slippage, gaps, latency, or changing fees. Realized losses can exceed planned risk.
- Tests and build commands are listed for reproduction, but no unverified pass result is claimed.
