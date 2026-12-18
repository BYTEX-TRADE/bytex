# RSI trend dip (Qihaono7)

Community strategy for the Bytex Open-Source Trading Engine Hackathon (Community strategy track).

## Idea
Buy short-term RSI dips only inside an uptrend: close above the 100-bar EMA **and** RSI(14) below 42. Long only, one position at a time (`onlyWhenFlat`). This is a trend-filtered mean-reversion entry, not a breakout or EMA-cross: the EMA never triggers a trade, it only vetoes dips in a downtrend.

- Market / input: BTCUSDT, 1-minute bars (`SIM` venue in the submitted config; retarget the instrument marketKey for a live venue).
- Entry: market buy when both conditions hold at bar close.
- Sizing: `riskPercent` 0.1% of balance, measured against the 40-bar range low wired into the order stop input.
- Exit: ATR(14) stop at 3×ATR from entry, 2R target, trail to breakeven after 1R, 240-bar time stop.

## Reproduce
Engine commit `a0e400c`. Data: the repository's seeded synthetic sample catalog (deterministic random walk), 20,000 one-minute bars, 2025-01-01 to 2025-01-14. No external data is redistributed.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Qihaono7-rsi-trend-dip/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Qihaono7-rsi-trend-dip/backtest.json --output ./reports
```

Validator: `RSI trend dip: valid (0 warnings)`.

## Result (result.json, engine output)
Starting balance 100,000 USDT, no starting BTC.

- Orders 263; positions 81 (80 closed, 1 open at end)
- Win rate 60.0% (48 winners / 32 losers)
- PnL +6,332.43 USDT (+6.33%), realized +5,951.53, fees 8,853.81 USDT
- Max drawdown 2,335.46 USDT (2.16%), profit factor 1.64

Honest caveats: synthetic seeded data, not real market data; fees are large relative to PnL because 1-minute bars churn — a higher timeframe or wider dip threshold should be tested before any live use. Past/synthetic performance does not predict future results. Not financial advice.
