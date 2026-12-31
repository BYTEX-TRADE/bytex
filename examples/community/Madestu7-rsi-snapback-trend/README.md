# RSI snapback with trend filter

Mean-reversion long strategy for BYTEX strategy documents (schema 2.0).

## Idea

Buy short-term oversold dips, but only while the larger trend is up:

- Entry: RSI(14) crosses back above the oversold level (default 30) on a bar close, and the close is above the slow EMA trend filter (default EMA 100). The cross waits for momentum to actually turn; the trend filter keeps the strategy out of falling knives in a downtrend.
- Exit / risk: stop under the recent range low (20-bar lookback) buffered by 0.5 x ATR(14); target 2R; stop trails to breakeven after +1R.
- Sizing: risk-percent sizing, default 0.5% of equity per trade; one position at a time (onlyWhenFlat).
- Market / timeframe: SIM BTCUSDT, 1-minute bars.

This differs from the shipped examples: ema-cross is pure trend following, breakout-retest buys range breakouts with an RSI cap, and support-bounce buys holds above range support. This one buys momentum snapbacks inside an uptrend.

## Parameters

- rsiPeriod: 14 (RSI lookback)
- oversold: 30 (RSI level crossed back above)
- trendPeriod: 100 (trend EMA period)
- lookback: 20 (range lookback for the stop anchor)
- atrMult: 0.5 (ATR buffer under the range low)
- riskPct: 0.5 (percent of equity risked per trade)

## Run it

From the repository root:

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Madestu7-rsi-snapback-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Madestu7-rsi-snapback-trend/backtest.json --output ./reports

## Validation and backtest (real run, 2026-12-31)

Environment: Ubuntu 24.04.5 LTS, .NET SDK 10.0.405.
documents validate: initially failed with "BLOCK INPUT_REQUIRED [snapback]: Node 'snapback' (Cross) needs its 'reference' input connected". Fixed by materializing the oversold parameter as a level.pinned node (price = {"$param":"oversold"}) wired into snapback:reference. After the fix: valid (0 warnings).
Backtest: sample catalog, 5,000 synthetic SIM BTCUSDT minute bars (write-sample-catalog), period 2025-01-01T00:01Z to 2025-01-04T11:20Z, orders 3, positions 1 (closed), win rate 0%, USDT PnL -1,447.45 (-0.14%), fees 1,992.12, max drawdown 2,767.55 (0.28%), Sharpe -7.94. Full result.json from the run is included in this folder. Numbers are negative on synthetic data; reported as-is for reproducibility.

Prepared with AI assistance; all numbers above are from real runs.
