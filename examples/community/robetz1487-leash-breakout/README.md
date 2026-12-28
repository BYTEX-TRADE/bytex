# Leash Breakout (robetz1487)

Long-only BTCUSDT, 1-hour bars. The idea is a human-set leash, not a profit
claim: only take a breakout when volatility has contracted and trend agrees,
and cap every loss path in advance.

## Rules
- Entry (bar close, no look-ahead): close crosses above the prior 24-bar high
  (`level.range`, `excludeCurrent: true`) AND close > EMA(100) AND
  ATR(14) 100-bar z-score < -0.5 (volatility contraction).
- Sizing: 0.5% risk per trade, hard-capped at 12% of balance notional,
  one position at a time (`onlyWhenFlat`).
- Exit: stop 1.5 x ATR(14) below entry, target 2R, 72-bar time stop.
- Leash caps: 24-bar cooldown after a losing close, 1% daily loss limit.
  No trailing stop, no pyramiding, no shorting.

## Reference backtest (honest, negative)
`backtest.py` mirrors these rules (signal at close, entry next open, stop
checked before target inside a bar, 0.1% fee each side, no slippage).
Data: Coinbase public BTC-USD 1h candles used as a BTCUSDT proxy — Binance
returned HTTP 451 from this VM — 4,000 bars, 2026-07-15 to 2026-12-28 UTC,
CSV SHA-256 in `result-reference.json`. Starting 100,000 USDT:
final 99,212.17 USDT (-0.79%), 24 trades, 33.3% win rate, profit factor
0.60, fees 573.50 USDT, max drawdown 973.79 USDT, while buy-and-hold over
the traded window was -23.81%. It lost money after fees; the submission is
the capped, reproducible rule set, not a profitability claim.

Reproduce: `python3 backtest.py` (refetches public candles; figures move as
the window rolls — the committed CSV + hash pin the reported run).

## Engine run
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/robetz1487-leash-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/robetz1487-leash-breakout/backtest.json --output ./reports
```
Engine run completed 2026-12-29: validate passed (0 warnings) with the
catalog; catalog import of `btc-usd-1h.csv` (4,000 bars, unix_s) then
backtest produced `result.json`: 22 closed positions, 27.3% win rate,
100,000 -> 99,238.98 USDT (-0.76%), fees 525.91 USDT, max drawdown
1,254.81 USDT, profit factor 0.58. Honest negative, in line with the
Python reference.

AI disclosure: an AI assistant (Muse) helped design the document, write
the reference backtest and this README. All figures are from actual runs.
