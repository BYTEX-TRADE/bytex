# VWAP reclaim after MFI washout

Long-only community strategy for the DoraHacks Bytex Trading Engine hackathon, **Community strategy** track. Author: awhyuen. This README, `strategy.json` and the run report were drafted with AI assistance; every number below is real output from my machine, checked against the logs.

## Idea

A close that reclaims the daily VWAP from below says buyers took the average price back. On its own that fires constantly in a chop. This strategy also requires the money flow index (MFI, 14 bars) to still be washed out below 30 at the reclaim bar, so the entry needs both a price reclaim and evidence that volume-weighted selling pressure already spent itself. If MFI has already recovered, the move is late and the strategy does nothing.

- **Market / input:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`) from the deterministic sample catalog.
- **Entry:** close crosses above daily VWAP (bar-close confirmation) **and** MFI(14) < 30. Market buy, only when flat.
- **Sizing:** 2% of balance per entry (`percentOfBalance`), one position at a time.
- **Exit:** 2.5 × ATR(14) stop, 2R target, trail to breakeven after 1R, 240-bar time stop, 60-bar cooldown node.

## Reproduce

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`, .NET SDK 10.0.405, Ubuntu 24.04.5 LTS.

```sh
dotnet build -c Release
dotnet run --project examples/Bytex.Examples --no-build -c Release -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli --no-build -c Release -- documents validate \
  --document examples/community/awhyuen-vwap-mfi-reclaim/strategy.json --catalog ./catalog
# VWAP reclaim after MFI washout: valid (0 warnings)
dotnet run --project src/Bytex.Cli --no-build -c Release -- backtest \
  --config examples/community/awhyuen-vwap-mfi-reclaim/backtest.json --output ./reports
```

Data: the generated sample catalog above (20,000 synthetic minute bars, 2025-01-01T00:01Z → 2025-01-14T21:20Z), no seed parameter exposed by the generator command. Starting balances 1,000,000 USDT + 10 BTC, engine default simulated fills/fees.

## Result (real run, `result.json` in this directory)

```text
Backtest awhyuen-vwap-mfi-reclaim (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-14T21:20:00.0000000Z
  Iterations:  20000
  Orders:      42   Positions: 14 (closed 14, open 0)
  Win rate:    42.9 %   Winners: 6   Losers: 8   Avg duration: 01:26:08
  [USDT] start 1,000,000.00  end 999,998.13  pnl -1.87 (0.00%)  fees 560.74
           max drawdown 259.02 (0.03%)  profit factor 1.00  expectancy -0.13
```

Honest read: on this synthetic sample the strategy is breakeven after fees (profit factor 1.00, PnL −1.87 USDT on 1,000,000). Neighbour checks I ran: MFI cap 35 / ATR 2.5 → PnL −15.44 (20 positions); cap 45 / ATR 2.5 → −51.55 (40 positions); tighter 1.0 ATR stops were much worse at every cap (−739 to −2,464), because 1-minute noise stopped positions out before the reclaim could work. The wide stop is doing the work; the edge, if any, is thin and unproven on real data. Do not trade this live on this evidence.

## Files

- `strategy.json` — version 2 strategy document (validates, 0 warnings).
- `backtest.json` — runnable backtest configuration.
- `result.json` — engine JSON result from the run above.
