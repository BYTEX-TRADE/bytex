# RSI dip reclaim with trend filter

Buys a dip only inside an uptrend on BTCUSDT 1-minute bars: price above its
100-period SMA (trend filter) while RSI(14) is below 35 (oversold dip).
Fixed 0.1 BTC, only when flat. Exit: 1.5×ATR stop, 2% target, breakeven
trail after 1R. All values are document parameters.

Validate:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/sheidarl-rsi-dip-reclaim/strategy.json
```
Verified locally on commit a0e400c: `valid (0 warnings)`.

Backtest: `backtest.json` in this folder (SIM venue, 1,000,000 USDT + 10 BTC,
document path set to this strategy). Prepare a catalog with BTCUSDT 1-minute
bars first (see docs/concepts/data.md), then:
```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/sheidarl-rsi-dip-reclaim/backtest.json --output ./reports
```
Result figures to check in result.json: fills, ending USDT balance, max drawdown.
