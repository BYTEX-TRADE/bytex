# OBV ADX drift

Long-only trend-drift entry for 1-minute BTCUSDT bars. The idea is to only
join a move when four independent families agree at the same bar close, so no
single indicator can put the strategy in a trade on its own:

1. **Trend strength** — ADX(14) above 40, so the market is actually trending.
2. **Directional dominance** — +DI above -DI, so buyers, not sellers, drive it.
3. **Volume accumulation** — OBV slope over the last 20 bars is positive, so
   volume is flowing in rather than out.
4. **Price location** — close above the 100-bar SMA, so the drift is with the
   slow trend, not against it.

## Risk rules

- Fixed size 0.25 BTC, one position at a time (`onlyWhenFlat`).
- Stop 2xATR(14) below the fill price.
- Target 2R (twice the entry-to-stop distance).
- Trail to breakeven after +1R.
- Time stop after 240 bars if neither stop nor target is reached.

## Reproduce

Engine commit `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d` (release 1.0.1),
.NET SDK 10.0.100, Ubuntu 24.04. Data is the repository's seeded synthetic
sample catalog (no external data, nothing to redistribute):

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/Bytex.Examples -c Release
dotnet examples/Bytex.Examples/bin/Release/net10.0/Bytex.Examples.dll write-sample-catalog ./catalog 20000
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll documents validate --document examples/community/kace2122-obv-adx-drift/strategy.json
dotnet src/Bytex.Cli/bin/Release/net10.0/bytex.dll backtest --config examples/community/kace2122-obv-adx-drift/backtest.json --output ./reports
```

`backtest.json` starts the SIM cash account at 1,000,000 USDT + 10 BTC and
uses the engine's simulated venue fills and commissions. `result.json` is the
unmodified engine output of that run.

## Result (synthetic data — not a performance claim)

20,000 one-minute bars, 2025-01-01 to 2025-01-14:

| Figure | Value |
| --- | ---: |
| Orders | 234 |
| Positions (closed) | 78 (78) |
| Win rate | 32.1% |
| Ending balance | 998,450.41735812 USDT |
| Realized P&L | -1,549.58264188 USDT |
| Commissions | 2,661.28193189 USDT |
| Max drawdown | 1,630.54610542 USDT |

The sample catalog is a seeded random walk, so a negative result dominated by
commissions is the honest expected outcome; the entry is the four-family
confirmation structure and its reproducibility, not a profit claim. A first
run with looser defaults (ADX floor 25, SMA 50, OBV lookback 10) traded 229
positions and lost 5,070.96 USDT to 8,063.96 USDT of fees, which is why the
submitted defaults are stricter.

AI disclosure: this strategy document and README were drafted with AI
assistance, then validated and backtested locally with the commands above;
the figures are from that real engine run.
