# VWAP reclaim with ADX trend filter

A long-only JSON strategy document for BTC/USDT spot on 1-minute bars. The idea: a
close that reclaims VWAP from below shows buyers taking the session average back,
but that signal is noise in a ranging market, so it only trades when ADX(14) is
above 20 (trending) and RSI(14) is below 65 (not already stretched).

## Rules

- **Entry:** close crosses above VWAP on a bar close, ADX(14) > 20, RSI(14) < 65,
  and the strategy is flat. Market buy.
- **Sizing:** risk 0.5% of the balance against the stop distance, with a hard
  ceiling of 5% of the free quote balance per position (`maxPercentOfBalance`).
- **Stop:** 1.2 ATR(14) below VWAP (the level that was reclaimed).
- **Target:** 1.8R. After +1R the stop trails to breakeven.
- **Time stop:** 240 bars.

Parameters (`adxPeriod`, `adxMin`, `rsiCap`, `atrMult`, `riskPct`) are declared
in `strategy.json` and can be swept or overridden from the backtest config.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Data is the engine's
deterministic synthetic sample: `write-sample-catalog` writes the SIM BTCUSDT
instrument and 5,000 one-minute random-walk bars (seed 7, start price 50,000,
from 2025-01-01T00:00Z). Starting balances 1,000,000 USDT and 10 BTC; maker and
taker fees 0.1% from the sample instrument. No seed is used by the strategy
itself.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/erwinajja677-vwap-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/erwinajja677-vwap-reclaim/backtest.json --output ./reports
```

## Result on the sample data

From `result.json` (USDT): 34 orders, 11 positions (11 closed), ending balance
999,413.18 USDT, realized PnL −586.82 USDT, commissions 1,100.06 USDT, maximum
drawdown 931.35 USDT (0.09%). Win rate 45.5% (5 winners, 6 losers).

Honest note: this loses on the synthetic random-walk sample, mostly to the 0.1%
taker fee on every fill — gross of fees it is roughly flat. The sample is a
random walk, so a trend filter has no edge to find in it; the entry is submitted
as a runnable, reproducible example of a VWAP/ADX/RSI document with risk-percent
sizing and a balance ceiling, not as a profitable system. Anyone evaluating it
should run it on real archived bars before drawing conclusions.
