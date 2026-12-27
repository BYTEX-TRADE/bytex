# RSI capitulation re-entry

A mean-reversion long strategy for BTC/USDT 1-minute bars, submitted as an
Engine version 2 strategy document (`strategy.json`). No C# required.

## Trading idea

Most oversold bounces are bought on the first extreme print, which is often
just the middle of a liquidation cascade. This strategy waits for evidence
that the selling is exhausted instead:

- **Entry (all must hold for 3 consecutive bars):** RSI(7) below 28 *and*
  close below the lower Bollinger band (20, 2σ). The three-bar hold is the
  confirmation filter; a single capitulation bar does not trigger a trade.
- **Position sizing:** fixed 0.1 BTC, one position at a time
  (`onlyWhenFlat`), with a 240-bar cooldown after any close so the strategy
  cannot immediately re-enter the same cascade.
- **Exit / risk:** protective stop 1.5 ATR(14) below entry, target at 2R,
  stop trailed to breakeven after +1R, and a 240-bar time stop so a dead
  bounce cannot sit open indefinitely.

Parameters (`rsiPeriod`, `rsiCeiling`, `bbPeriod`, `holdBars`, `size`) are
document parameters and can be overridden from the backtest configuration.

## Reproduce the reported run

Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563`.
Data: the repository's deterministic synthetic sample catalog — 20,000
1-minute SIM BTC/USDT bars, random walk seed 7, start price 50,000
(`TestData.RandomWalkBars`). This is generated data, not market data; the
run is a reproducibility and risk-behaviour check, **not** evidence of
profitability. Starting balances 1,000,000 USDT + 10 BTC, instrument fees
0.1% maker/taker as defined by the sample instrument.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog examples/community/aimthejarwo-rsi-capitulation-reentry/catalog 20000
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/aimthejarwo-rsi-capitulation-reentry/strategy.json
dotnet run --project src/Bytex.Cli -c Release -- backtest --config examples/community/aimthejarwo-rsi-capitulation-reentry/backtest.json --output examples/community/aimthejarwo-rsi-capitulation-reentry/reports
```

## Reported figures (checkable in `result.json`)

Period 2025-01-01T00:01Z → 2025-01-14T21:20Z, 20,000 iterations:

- Orders 144, positions 48 (all closed, none open at the end)
- Win rate 27.1% (13 winners / 35 losers), average duration ~18m54s
- USDT: 1,000,000.00 → 999,256.44, PnL −743.56 USDT (−0.07%),
  commissions 678.71 USDT, max drawdown 783.31 USDT (0.08%)
- BTC balance unchanged at 10.00 (every position closed)

Honest read: on a driftless synthetic random walk the strategy loses roughly
its fees, which is the expected outcome — there is no mean reversion in the
generated series to harvest. What the run does verify is the behaviour a
reviewer can check: entries only after a sustained capitulation stretch,
every position protected by the ATR stop / 2R target / time stop, no
position left open, and drawdown contained to 0.08% of the account. A
reviewer with real ranging-market data can point `backtest.json` at that
catalog unchanged.

## AI use

Written and run with AI assistance (Muse) on behalf of the account
owner; every figure above comes from the actual Engine run recorded in
`result.json`, rerun and reproduced locally before submission.
