# Quiet CCI recovery

The fear this strategy is built around is buying a bounce in a tape that is still falling apart. A recovery signal on its own fires hardest exactly when volatility is worst, so this document adds a guardrail first and a signal second: no new entry while ATR is large relative to price, whatever CCI is doing.

## Idea

Long only, on one minute bars. A fast CCI with period 5 crosses above a slow CCI with period 20 while the slow CCI is still below minus 50, which is the early shape of a recovery from oversold rather than a trend already underway. That entry is only allowed while ATR with period 14 stays under 0.35 percent of the close. Size is fixed at 0.25 BTC and only one position can be open. The exit is a stop 1.5 ATR from entry, a target at 2R, a trail to breakeven after 1R, and a time stop after 240 bars so a position that goes nowhere does not sit open.

## Market and timeframe

SIM BTCUSDT spot, one minute last price bars, generated data. The backtest uses the sample catalog from the examples project, which is a deterministic random walk with seed 7 starting at 50,000 USDT on 2025-01-01. It is synthetic data, so the numbers below say the document runs and the guardrail binds, not that the idea makes money on a real venue. On this run it lost money, and that is reported as run.

## Risk

Fixed size, one position at a time, ATR stop, 2R target, breakeven trail, 240 bar time stop, and the volatility cap on entry. The cap is the risk control that matters most here: in a wild tape the strategy stands aside instead of averaging into a move it does not understand.

## Result

Run on 5,000 one minute bars, 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, starting balances 1,000,000 USDT and 10 BTC, instrument maker and taker fees 0.1 percent from the sample instrument. Orders 273, positions 90 with 89 closed and 1 open, winners 37, losers 52, win rate 41.6 percent. USDT ended at 996,156.86, PnL minus 1,252.08 USDT, minus 0.13 percent, fees 2,384.22 USDT, maximum drawdown 1,260.56 USDT, profit factor 0.50, expectancy minus 13.43 USDT per closed position. Fees were larger than the gross loss, which is the honest headline: at one minute bars with this fee level, trading this often costs more than the signal earns. The full engine result is in result.json, and a second run reproduced every figure except run timestamps and elapsed time.

## Reproduce

From the repository root:

```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tydavid5-quiet-cci-recovery/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tydavid5-quiet-cci-recovery/backtest.json --output ./reports
```

The generator command, seed 7 in the examples TestData, bar count, starting balances, and fee assumptions are all in backtest.json and the sample instrument definition. The result lands in reports/tydavid5-quiet-cci-recovery/result.json.
