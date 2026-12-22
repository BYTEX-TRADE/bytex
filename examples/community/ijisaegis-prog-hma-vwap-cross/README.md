# HMA-VWAP Momentum Cross (`ijisaegis-prog-hma-vwap-cross`)

## Trading Idea
- **Market:** `bx-market:v2/SIM/BTCUSDT` (1-minute bars)
- **Entry:** Long market order (`0.02 BTC`, `onlyWhenFlat: true`) when the 21-period Hull Moving Average (`ind.hma`) crosses above daily VWAP (`ind.vwap`).
- **Risk Rules:** Fixed `0.8%` stop-loss and `1.6%` take-profit target (`risk.exit`).

## Validation & Run
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ijisaegis-prog-hma-vwap-cross/strategy.json
# Output: HMA-VWAP Momentum Cross: valid (0 warnings)

dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ijisaegis-prog-hma-vwap-cross/backtest.json --output ./reports
```
