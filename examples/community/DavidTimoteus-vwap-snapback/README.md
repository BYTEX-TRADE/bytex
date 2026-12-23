# VWAP Snapback, Regime-Gated

Long-only mean reversion to VWAP on 1-minute bars, as an Engine version 2
strategy document (`strategy.json`, schemaVersion `2.0`, built-in nodes only).

The idea: when price stretches below its daily VWAP and then snaps back, the
stretch — not the trend — is the trade, but only while the market is actually
ranging. So the entry needs the snapback *and* a regime gate that keeps the
strategy out of trending tape, where fading VWAP is how accounts bleed.

## Market and input

- Instrument: `SIM/BTCUSDT` (simulated venue), long only, cash account.
- Input: 1-minute last-price bars, evaluated on bar close.

## Entry (all four, same bar)

1. **Snapback** — the close crosses back above the lower VWAP band
   (`level.vwapBands`, k = 2.0σ, deviation window 50 bars), confirmed on
   bar close (`cond.cross`, direction `above`, confirm `barClose`).
2. **Regime gate** — ADX(14) < 25 (`ind.adx` + `cond.compare`): ranging
   market only, no fading a trend.
3. **Session window** — bar time inside 08:00–20:00 UTC, every day
   (`cond.time.window`).
4. **Cooldown** — no entry for 30 bars after a losing position closes
   (`risk.cooldown`, the node's default: winners do not trigger it).

Entries only fire while flat (`onlyWhenFlat`). The document runs an
`entry` → `manage` phase pair: entry conditions are live in `entry`, the
fill (`buy:filled`) moves to `manage`, and the protective exit closing the
position (`protect:closed`) returns to `entry`, repeating.

## Exit (`risk.exit`, levels as of entry)

- **Target:** the VWAP level itself (`target.unit = level`, wired to
  `bands:vwap`) — the mean the trade is fading toward.
- **Stop:** the lower band minus 0.5 × ATR(14) (`stop.anchor = level`,
  offset 0.5 ATR) — if the snapback fails and price re-breaks the band with
  room to spare, the idea is wrong.
- **Time stop:** 180 bars. A mean reversion that has not reverted in three
  hours is not one.
- No trailing stop.

## Sizing and risk

`act.order` market buy, `riskPercent` sizing: risk 0.5% of the balance
measured to the lower band (the `buy:stop` input), with a hard ceiling of
25% of the free balance (`maxPercentOfBalance`) so a near band cannot stake
the account. Note the protective stop sits a further 0.5 ATR below the band,
so a full stop-out costs slightly more than the 0.5% sizing figure.

Parameters (`bandK`, `bandPeriod`, `adxCap`, `stopAtr`, `riskPct`) are
document parameters with the values above; the backtest uses them as-is,
with no overrides.

The shipped values (`bandK` 2.0, `adxCap` 25, time stop 180 bars,
`riskPct` 0.5) were picked from a small sweep on this same synthetic
sample — `bandK` 1.25/1.5/2.0 × `adxCap` 20/25/30, then time stops of
60/90/120/180/240 bars on the leading candidates. Every configuration
tested lost money after fees; this one is simply the least bad of those
with at least 10 trades, chosen because a wider band makes the reversion
target large relative to the fixed round-trip fee and a shorter time stop
cut trades before they reverted. Selecting on the same 13 trades that are
then reported is selection bias, not evidence of an edge.

## Data and assumptions — read this before the numbers

The reported run uses **synthetic data only**: the repository's built-in
sample generator (seeded random walk, seed 7, starting price 50,000), not
market history. It proves the document runs end to end and the rules behave
as written; it says nothing about an edge on a real market, and the result
below is in fact negative — fees alone exceed the gross move captured.
Do not read it as evidence the strategy makes money anywhere.

- 50,000 one-minute bars, 2025-01-01 00:01 UTC to 2025-02-04 17:20 UTC.
- Starting balances: 1,000,000 USDT and 10 BTC (the BTC is never touched;
  all PnL is USDT).
- SIM instrument fees: 0.1% maker and 0.1% taker.
- Fill simulation as reported in `result.json`: `partialFills` applied
  (book-depth/participation modelling, fills bounded to 10% of bar volume),
  so market entries fill in pieces — 146 fills across 49 orders.

## Reproduce

From the repository root (Engine commit
`a0e400c3438e29dd0839bca6b081491c097606b2`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/DavidTimoteus-vwap-snapback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/DavidTimoteus-vwap-snapback/backtest.json --output ./reports
```

The generator's seed is fixed at 7 in the example code, so the catalog is
identical on every run. Validation reports `valid (0 warnings)`. The
backtest writes `reports/vwap-snapback-community/result.json`; the
`result.json` in this directory is that file, copied unchanged. Rerunning
reproduces the figures below exactly (orders, fills, trades and currency
totals identical; only wall-clock run timestamps differ).

## Reported result (`result.json`)

| Figure | Value |
| --- | --- |
| Orders / fills | 49 / 146 |
| Positions (closed / open) | 13 (13 / 0), all long |
| Winners / losers, win rate | 5 / 8, 38.5% |
| Final account value (USDT) | 997,640.20 USDT (from 1,000,000.00) |
| Total PnL (USDT) | −2,359.80 USDT (−0.24%), all realized |
| Commissions paid | 6,497.11 USDT |
| Max drawdown (USDT) | 3,030.82 USDT (0.30%) |
| Profit factor / expectancy | 0.29 / −181.52 USDT per position |
| Average position duration | 58 m 14 s |

In `result.json` these are `totalOrders`, `fills` (146 entries), `trades`,
and the USDT entry of `currencies` (`endingBalance`, `totalPnl`,
`totalCommissions`, `maxDrawdown`). The BTC balance ends where it started,
at 10 BTC.
