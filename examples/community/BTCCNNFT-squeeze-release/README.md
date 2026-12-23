# Squeeze release

A volatility-compression breakout strategy as a version 2 strategy document.
It only buys when three things line up on the same bar close:

1. **Compression** — Bollinger bandwidth (`(upper - lower) / middle`, period 20,
   k = 2) is under `squeezeMax` (default 0.003), i.e. the market has been quiet.
2. **Release** — the close crosses above the Donchian upper band of the prior
   `donchianPeriod` bars (default 30, current bar excluded), so the quiet range
   actually breaks instead of merely drifting.
3. **Direction** — ADX(14) is above `adxMin` (default 22) and +DI is above -DI,
   so the break has directional strength behind it rather than being noise in a
   sideways tape.

Market: BTCUSDT spot on the SIM venue, 1-minute bars (`last` price).
Entry is a market buy of a fixed 0.25 BTC, only when flat.

## Risk rules

- Stop under the Donchian midline, buffered by `atrMult` × ATR(14)
  (default 0.5 × ATR).
- Target at 2R.
- Stop trails to breakeven after 1R.
- Time stop after 240 bars.
- One position at a time; the document returns to the entry phase only after
  the protective exit closes the position.

## Reproduce the reported run

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2` (.NET 10 SDK).
Data is the repository's own seeded synthetic series — no external dataset:
`write-sample-catalog` writes the SIM BTCUSDT instrument and 20,000
deterministic random-walk minute bars (seed 7, start price 50,000, from
2025-01-01 UTC) into `./catalog`. Starting balances 1,000,000 USDT + 10 BTC,
cash account, instrument maker/taker fees 0.1% as defined in
`examples/Bytex.Examples/TestData.cs`. No parameter overrides, no extra seed.

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/BTCCNNFT-squeeze-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/BTCCNNFT-squeeze-release/backtest.json --output ./reports
```

## Reported figures (USDT)

From `result.json` in this directory, produced by the commands above and
verified identical on a second run:

- Iterations: 20,000 bars, 2025-01-01T00:01Z to 2025-01-14T21:20Z
- Orders: 60; positions: 20 (20 closed, 0 open); win rate 45.0% (9 / 11)
- Ending balance: 1,000,093.43 USDT; realized PnL +93.43 USDT
- Commissions: 692.95 USDT; max drawdown 461.75 USDT (0.05%)
- Profit factor 1.13; expectancy +4.67 USDT per position

Honest caveat: the input is a seeded random walk, which has no exploitable
structure by construction, and fees (692.95 USDT) are several times the gross
edge. These numbers demonstrate that the document runs deterministically and
that the squeeze + breakout + ADX gating keeps turnover low (20 trades in
20,000 bars); they are not evidence of profitability on real market data.
Looser defaults (bandwidth 0.004, Donchian 20, ADX 18) trade 102 times and
lose 1,736 USDT to fees on the same series, which is why the shipped defaults
are the stricter set.

AI disclosure: this strategy document and README were drafted with AI
assistance; the backtest above was run by me on the engine commit named here
and the figures are the engine's own output.
