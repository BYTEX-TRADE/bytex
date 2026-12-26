# Inside-bar breakout with OBV slope filter

Original community strategy by h05meigames (JSON document, Engine strategy
document format 2.0).

## Idea

An inside bar (a bar whose high and low both sit inside the previous
"mother" bar) is a one-bar compression: the market paused inside the prior
range. This strategy trades the resolution of that compression, but only
upward and only when volume flow agrees:

- Entry (all on bar close): the previous bar was fully inside its mother
  bar (`prevBar back=1` high < `prevBar back=2` high and low > mother low),
  the close crosses above the inside bar's high, and on-balance volume
  (OBV) has a positive slope over the last 5 bars (`obvSlopeBars`).
- Exit: stop anchored at the inside bar's low with a 1.5 ATR offset
  (`atrMult`), target 2R, stop trailed to breakeven after +1R.
- Sizing/risk: fixed 0.1 BTC per trade, one position at a time
  (`onlyWhenFlat`), long only. Fixed sizing was chosen after a risk-percent
  variant produced oversized positions on the tight inside-bar stop and
  fee-dominated results; the fixed size keeps the example's risk readable.

Market: SIM BTCUSDT spot. Input: 1-minute last-price candles.

## Reproduce

Engine commit: 0cc833dadc17d5e616a2109f1c7f184541184ab8.
Data: the synthetic sample catalog shipped with the examples (deterministic
random walk, seed 7 in `TestData.RandomWalkBars`, start price 50,000),
5,000 one-minute bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z. No external
or subscription data; anyone can regenerate it.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/h05meigames-inside-bar-obv/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/h05meigames-inside-bar-obv/backtest.json --output ./reports
```

`backtest.json` starts with 1,000,000 USDT and 10 BTC on the SIM venue;
fees are the sample instrument's 0.1% maker/taker. The submitted
`result.json` is the Engine output of exactly this run
(`reports/h05meigames-inside-bar-obv/result.json`).

## Result (honest, synthetic data)

- Orders 180, positions 60 (all closed), win rate 38.3% (23 winners,
  37 losers), average duration about 53 minutes.
- USDT: start 1,000,000.00, end 999,731.20, PnL -268.80 (-0.03%),
  fees 634.57, max drawdown 383.76 (0.04%), profit factor 0.73.

The strategy loses slightly on this synthetic random walk after fees,
which is the expected outcome for a breakout rule with no real edge in
random data. The point of the entry is the compression-plus-volume-flow
logic and a fully reproducible run, not a profit claim. Reviewers can
check fills, final account value (999,731.20 USDT) and max drawdown
(383.76 USDT) in `result.json`.

AI assistance was used to write this entry; the backtest figures are the
Engine's own output, rerun locally before submission.
