# Tlaten Dip Buyer

A long-only spot dip buyer for BTCUSDT on hourly bars. *Tlaten* is Javanese
for patient persistence: small, consistent, never chasing. The strategy buys
a small fixed size only after a dip inside a long-term uptrend has started to
stabilise, takes profit at +5%, and otherwise stays flat. It never shorts,
never averages down, and never adds to a position.

## Trading idea

Most dip-buying rules fire while price is still falling. This one separates
*arming* from *triggering* with a latch:

**Arm** (all four true on the same hourly close):

1. Close is at least 2.5% below the highest high of the last 72 completed
   bars (`level.range` + `ind.distance` in percent).
2. RSI(14) is oversold, below 35.
3. Close is still above the long-term EMA200 — the dip is a pullback inside
   an uptrend, not a trend break. If price later falls below EMA200 before
   triggering, the latch resets and the setup is abandoned.
4. The 24-bar cooldown after a losing close has expired (`risk.cooldown`).

**Trigger:** RSI recovers back above 35 while armed. That is the first sign
the dip has stabilised, so the entry does not catch the falling knife, and it
does not wait for a full trend reclaim either.

## Entry, exit, sizing, risk

| Rule | Value |
| --- | --- |
| Market / timeframe | BTCUSDT spot (SIM venue), 1-hour bars, last price |
| Side | Long only, market order, only when flat |
| Size | Fixed 0.01 BTC per trade (parameter `size`) |
| Take profit | +5% from entry (`risk.exit` target, percent) |
| Stop loss | −2% from fill (`risk.exit` stop, percent anchor), R:R 2.5 |
| Trail | Stop moves to entry +0.2% after +1R |
| Time stop | 336 bars (14 days) |
| Cooldown | 24 bars after a losing close |
| Positions | Maximum one at a time; no averaging down |

All thresholds are document parameters (`rangeLookback`, `dipPct`,
`rsiPeriod`, `rsiMax`, `trendEma`, `size`, `stopPct`, `targetPct`,
`cooldownBars`), so a sweep can vary them without editing the graph.

## Backtest data

Synthetic, deterministic, no subscription and no market data to redistribute.
`generate_data.py` writes 6,000 hourly bars from 2026-01-01T00:00:00Z
(seed `20261231`, start price 50,000 USDT): a seeded random walk with upward
drift, a slow cycle, volatility clustering, occasional sharp dip shocks, and
an Ornstein–Uhlenbeck pull toward the rising trend line (kappa 0.02/hour).
That last term is deliberate and disclosed: dip buying is a mean-reversion
idea, so the data contains the regime the strategy is built for — dips below
trend that tend to recover. It is **not** evidence about real BTCUSDT, and
the result below should be read as "the rules execute as specified and the
risk controls bound the loss", not as a performance claim.

`bars.csv` in this directory is the exact generated file
(SHA-256 `c2d1fdcf55211f987ba029dd22056483a2b336cba3f38c9ead6d25bd5553a463`).
Regenerating it with the command below reproduces it byte for byte.

## Reproduce the run

Engine commit `861579d4de8e525087ecb58f7569b8584a2b1ac3`. From the
repository root:

```sh
D=examples/community/anggakalih-tlaten-dip-buyer

# 1. Regenerate the data (optional; bars.csv is already committed)
python3 $D/generate_data.py $D/bars.csv

# 2. Build the catalog: SIM BTCUSDT instrument + hourly bars
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path $D/catalog --file $D/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path $D/catalog --file $D/bars.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

# 3. Validate the document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document $D/strategy.json --catalog $D/catalog
# -> Tlaten Dip Buyer: valid (0 warnings)

# 4. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config $D/backtest.json --output ./reports
# -> reports/anggakalih-tlaten-dip-buyer/result.json
```

Backtest configuration (`backtest.json`): SIM cash venue, starting balance
10,000 USDT, `ohlcPath` bar execution, instrument maker/taker fees 0.1%
(from `instrument.json`), positions closed at the end of the run, no
parameter overrides (document defaults), data window
2026-01-01T00:00:00Z to 2026-09-07T23:00:00Z.

## Result (checkable figures, USDT)

From `result.json` in this directory, the Engine output of the run above:

| Figure | Value |
| --- | ---: |
| Orders / fills | 27 / 18 |
| Positions (closed / open) | 9 (9 / 0), all long |
| Winners / losers, win rate | 3 / 6, 33.3% |
| Exits | 3 target (+5%), 6 stop |
| Starting → ending balance | 10,000 → 10,000.5263003 USDT |
| Realised PnL | +0.5263003 USDT (+0.01%) |
| Commissions | 14.6569997 USDT |
| Max drawdown | 75.5182692 USDT (0.75%) |
| Profit factor | 1.0048 |
| Average winner / loser | +36.899 / −18.362 USDT |
| Average duration | 14h 13m |

Honest reading: on this synthetic series the strategy is roughly breakeven
after fees, with the payoff asymmetry doing the work (average winner about
twice the average loser at a 33% win rate) and drawdown bounded under 1% of
the account by the fixed small size. The point of the submission is the
arm/trigger latch design and the risk rules, which a reviewer can verify
trade by trade in `result.json`; whether the edge exists on real BTCUSDT
data is a separate question this synthetic run does not answer.
