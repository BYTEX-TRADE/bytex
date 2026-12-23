# Accumulation flow turn

Original community strategy by Dirga Rahman (@affiliatedirga-tcs).
AI use: yes — AI assistance was used to draft and test this submission; all
reported figures below come from a real local run of the commands shown.

## Idea (falsifiable)
Money-flow turning up alone is noisy. This strategy only goes long when three
independent confirmations agree on the same bar close:
1. MFI(14) crosses above 45 (flow turning from weak to neutral-positive),
2. OBV slope over 8 bars is already positive (accumulation preceded price),
3. close is above the previous bar's high (price confirms).
If accumulation does not precede profitable continuation, the backtest below
should show it — fees included.

## Market / timeframe
SIM BTCUSDT, 1-minute bars, long only, flat-only entries.

## Entry / exit / sizing / risk
- Entry: market buy on the triple-confirmation bar close.
- Sizing: risk 0.5% of balance against the previous bar low, capped at
  10% of balance notional.
- Exit: ATR(14) x1.6 stop, 1.8R target, trail to breakeven after 1R,
  240-bar time stop.

## Reproduce
Engine commit: a0e400c3438e29dd0839bca6b081491c097606b2
Data: synthetic sample catalog, 5000 bars:
`dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`
Validate:
`dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/affiliatedirga-tcs-accumulation-flow-turn/strategy.json --catalog ./catalog`
Result: valid (0 warnings).
Backtest:
`dotnet run --project src/Bytex.Cli -- backtest --config examples/community/affiliatedirga-tcs-accumulation-flow-turn/backtest.json --output ./reports`

## Honest result (synthetic data, USDT)
Period 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5000 bars.
Orders 99; positions 30 (29 closed, 1 open); win rate 69.0% (20W/9L).
PnL +965.72 USDT (+0.10%), realized +975.64, unrealized -9.92,
fees 5,988.27 USDT, max drawdown 1,879.10 USDT (0.19%),
profit factor 1.39. Starting balances 1,000,000 USDT + 10 BTC;
ending USDT balance 982,424.15 (BTC holdings rose to 10.32).
Caveat: synthetic random-walk data proves the document runs and the
accounting is honest; it is not evidence of live profitability.
Full engine output: result.json.
