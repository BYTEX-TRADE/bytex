# Quiet hours breakout

Original community strategy document for the Bytex hackathon. Paper/backtest only. This is not financial advice and no live account or funds are used.

## Idea
Most EMA-cross examples trade every wiggle. This one uses a much slower trend line (EMA 48 on 1-minute bars) so entries only happen when short-term momentum (EMA 12) crosses up through an established slow trend, then it protects every entry the same way: 1% stop, 2% target, 240-bar time stop, one position at a time (`onlyWhenFlat`), fixed 0.01 BTC size. The point being tested is whether fewer, slower-filtered entries pay less in fees than the shipped fast EMA-cross example, not whether the backtest profit is high.

## Market and timeframe
SIM BTCUSDT, 1-minute bars, synthetic catalog generated with the repo's own example: `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000` (5000 bars, RandomWalkBars seed 7, start price 50000, start 2025-01-01T00:01:00Z). Synthetic data only, not real market history.

## Entry, exit, risk
- Entry: EMA12 crosses above EMA48 at bar close, market buy 0.01 BTC, only when flat.
- Exit: stop 1% below fill, target 2% above entry, or 240 bars held, whichever first.
- Sizing: fixed base units, no leverage, no averaging down, no re-entry while a position is open.

## Reproduce
From the repository root (Engine commit 0cc833dadc17d5e616a2109f1c7f184541184ab8, .NET SDK 10.0.405):
```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/alamsyahjuned-quiet-hours-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/alamsyahjuned-quiet-hours-breakout/backtest.json --output ./reports
```

## Result (run 30 Dec 2026, result.json next to this README)
Validate: `Quiet hours breakout: valid (0 warnings)`, also valid with `--catalog ./catalog`.
Backtest period 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, 5000 iterations, starting 1,000,000 USDT + 10 BTC.
Orders 64, positions 17 (16 closed, 1 open), winners 11, losers 5, win rate 68.8%.
USDT total PnL +35.6046454 (realized +36.7979454, unrealized -1.1933), commissions 17.5272546 USDT, max drawdown 12.0650926 USDT, ending USDT balance 999,460.3635454 (one 0.01 BTC position still open, BTC balance 10.01).
A second run reproduced identical figures (excluding run timestamps). Synthetic seeded data, so these figures prove the document runs end to end, not real-market performance. AI assistance was used to draft the document; figures above are the Engine's own output.
