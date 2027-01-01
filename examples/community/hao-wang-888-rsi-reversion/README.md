# RSI reversion with trend filter

Long-only mean reversion on BTCUSDT 1-minute bars (SIM venue in the shipped config).

- **Entry**: RSI(14) below 32 (oversold) **and** close above EMA(100) — buys pullbacks inside an uptrend, refuses falling knives below the trend line. Fixed size 0.25 BTC, only when flat.
- **Exit**: RSI(14) recovers above 55.
- **Parameters**: rsiPeriod 14, entryRsi 32, exitRsi 55, trendPeriod 100, size 0.25 — all exposed in `strategy.json`.

## Reproduce

Engine commit: see `result.json` run metadata / PR description. Data: the repository's synthetic sample catalog (seeded, redistributable):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/hao-wang-888-rsi-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/hao-wang-888-rsi-reversion/backtest.json --output ./reports
```

Starting balances 1,000,000 USDT + 10 BTC, SIM cash account, engine default fees/fills.
Checkable figures (fills, ending balance, max drawdown) are in `result.json` from that run;
rerunning the commands above reproduces them (deterministic engine, seeded catalog).

Note: synthetic-data results demonstrate the mechanics only — not a profitability claim.
