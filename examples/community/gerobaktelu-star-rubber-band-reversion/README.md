# Rubber Band Reversion

A long-only mean-reversion strategy document for the Bytex engine. It buys
only when price is stretched like a rubber band — three independent
conditions must agree — and exits at the mean, at a volatility stop, or on a
time stop, whichever comes first. It is deliberately selective: most bars do
nothing.

## Idea

Short-term sell-offs in a ranging market often snap back toward the mean.
Instead of trusting one oversold signal, the entry requires all three:

1. **Stretched price** — close below the lower Bollinger band (20, 2σ).
2. **Oversold momentum** — RSI(14) below 25.
3. **Statistical extreme** — z-score of close over 50 bars below −2.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget by editing the one
  `instruments` entry; the graph itself is symbol-agnostic).
- Input: 1-minute bars, evaluated at bar close.

## Entry and exit

- **Entry:** market buy when all three conditions hold, only while flat.
  One position at a time (entry/manage phases).
- **Target:** the Bollinger middle band (the mean the price stretched from).
- **Stop:** lower band minus 2 × ATR(14), placed as a resting order.
- **Time stop:** 240 bars. A snap-back that has not happened in four hours
  is treated as a failed thesis, not averaged down.

## Position sizing and risk rules

- 5% of balance per trade, hard-capped at 10% of balance.
- No leverage, no shorting, no martingale, no adding to a loser.
- Every position carries a stop and a time stop from the moment it opens.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `bbPeriod` | 20 | Bollinger period (bars) |
| `bbK` | 2 | Bollinger width (sigma) |
| `rsiCap` | 25 | RSI must be below this |
| `zCap` | −2 | Z-score must be below this |
| `sizePct` | 5 | Position size (% of balance) |
| `stopAtr` | 2 | Stop buffer below lower band (ATR) |

## Reproduce the backtest

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8`
(.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64).

The data is the engine's own seeded synthetic catalog — no download, no
subscription, identical on every machine:

```sh
# from the repository root, with this directory copied to
# examples/community/<your-handle>-rubber-band-reversion/
cd examples/community/<your-handle>-rubber-band-reversion
dotnet run --project ../../../examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project ../../../src/Bytex.Cli -- documents validate --document ./strategy.json
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`backtest.json` starts with 100,000 USDT / 0 BTC on the SIM venue. Fees are
the SIM instrument's maker/taker 0.1%. The submitted `result.json` is the
engine output of exactly this run.

## Result (synthetic data — read the caveat)

20,000 one-minute bars, 2025-01-01 → 2025-01-14:

| Figure | Value |
| --- | --- |
| Positions (closed) | 24 (24) |
| Win rate | 50.0% (12 winners / 12 losers) |
| Ending balance | 99,739.37 USDT |
| Realized P&L | −260.63 USDT (−0.26%) |
| Fees paid | 239.85 USDT |
| Max drawdown | 298.44 USDT (0.30%) |
| Avg duration | 19m 05s |
| Avg winner / avg loser | +3.92 / −25.64 USDT |
| Exits | 12 by target, 12 by stop, 0 by time stop |

Honest reading: the sample catalog is a seeded random walk, so there is no
mean-reversion edge to harvest in it — gross P&L before fees is about
−21 USDT, and the 0.1% fee on 1-minute bars does the rest. What the run
does show is the risk shape the document promises: few trades, every exit
by target/stop/time-stop, drawdown held to 0.30% of a 100,000 USDT account
at 5% sizing. The payoff is asymmetric by construction — the target (band
middle) sits closer than the stop (lower band − 2×ATR), so winners are
small (+3.92 USDT average) against larger losers (−25.64 USDT average);
the strategy needs a high snap-back rate on real data to overcome that
and the fees, which this synthetic run does not demonstrate. On a real
ranging market the same document should be
re-backtested on archived bars before any live use; nothing here is a
profit claim.

AI tools were used to draft this document; it was validated and backtested
with the commands above and the numbers are the engine's own output.
