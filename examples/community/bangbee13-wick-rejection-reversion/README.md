# Wick rejection reversion

Long-only mean reversion on 1-minute bars. The idea: a bullish pin bar is
sellers pushing price down and failing to hold it there. That rejection only
counts as a trade when price is already stretched below its recent trend and
momentum confirms the stretch, so the strategy waits for all three at once
instead of buying every long lower wick.

## Rules

Market: `SIM/BTCUSDT` spot, 1-minute `last` bars, evaluated at bar close.

Entry (all must hold on the same bar, only when flat):

- Bullish pin bar (`cond.pattern.pinBar`, default wick/body ratios): long
  lower wick, small body.
- Close below the mid line of a 60-bar regression channel
  (`level.channel`, bands at ±2σ).
- CCI(20) below −100.
- Cooldown clear: no entry for 12 bars after a losing position closes
  (`risk.cooldown`).

Exit (`risk.exit`, placed when the position opens):

- Stop 0.5 × ATR(14) below the channel lower band.
- Target at the channel mid line.
- No trailing stop, no time stop.

Position sizing: fixed 0.25 BTC per trade, market order. One position at a
time; the document repeats after each close.

Parameters live in `strategy.json` (`channelLookback`, `cciPeriod`,
`cciFloor`, `stopBufferAtr`, `cooldownBars`, `size`) and can be overridden
from the backtest config. The submitted run uses the defaults, no overrides.

## Data and reproduction

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

Data is the repository's deterministic synthetic catalog: 5,000 one-minute
random-walk bars for `SIM/BTCUSDT` from `TestData.RandomWalkBars`
(start price 50,000 USDT, seed 7, first bar 2025-01-01T00:01:00Z, last bar
2025-01-04T11:20:00Z). Maker and taker fees are both 0.1% in the sample
instrument. Starting balances: 1,000,000 USDT and 10 BTC, cash account.
This is generated data, not market data; the run proves the document runs
and reproduces, not that the idea makes money on a real venue.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/bangbee13-wick-rejection-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/bangbee13-wick-rejection-reversion/backtest.json --output ./reports
```

The backtest writes `reports/bangbee13-wick-rejection-reversion/result.json`.
The `result.json` in this directory is that file from the run above;
rerunning the same commands reproduces the figures below exactly
(`runStarted`/`runFinished`/`elapsedSeconds` differ, nothing else).

## Reported figures (from `result.json`, USDT unless stated)

- Iterations: 5,000 bars; orders 69; positions 23 (22 closed, 1 still open
  at the end of the data).
- Closed trades: 3 winners, 19 losers, win rate 13.6%.
- Realized PnL: −495.98 USDT. Unrealized PnL on the open position:
  +561.59 USDT. Total PnL: +65.62 USDT (+0.01% on the starting balance).
- Fees paid: 572.76 USDT.
- Max drawdown: 499.95 USDT (0.05%).
- Ending balances: 993,484.40 USDT and 10.114408 BTC (the open long).

Read honestly: on this synthetic series the closed trades lost money and
fees were the largest single cost; the small positive total comes entirely
from the position still open when the data ended. The entry filter is
selective (23 entries in 5,000 bars) but the mid-line target is close
relative to the stop below the lower band, so winners are small
(average +8.03 USDT) against losers (average −26.40 USDT).
