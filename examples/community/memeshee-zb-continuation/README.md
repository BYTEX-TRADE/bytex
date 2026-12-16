# Z-band continuation

Author: [@memeshee](https://github.com/memeshee) · Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`

## Idea

A move that is *stretched* relative to its own recent distribution tends to keep
going for a while, so trade with the stretch and get out when the z-score falls
back to the mean. The signal is a rolling z-score of the close — how many
standard deviations the last bar sits from its own average — not a moving-average
cross: the entry level adapts to the instrument's recent volatility, and the exit
is a reversion of the statistic, not a cross in the other direction.

## Market and data

- Instrument: `SIM/BTCUSDT` (the repository's synthetic market, `bx-market:v2/SIM/BTCUSDT`).
- Bars: 20,000 one-minute bars, 2025-01-01 00:01 UTC → 2025-01-15 00:00 UTC.
- Generated locally with the repo's deterministic sample catalog generator:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
```

No seed is passed; the same command produces the same 20,000 bars on every machine.

## Entry

- `z = (close - SMA(close, 240)) / STD(close, 240)` (`ind.zscore`, period 240).
- **Long** when `z > +2.0` — the close is more than two standard deviations above
  its 240-bar mean.
- **Short** when `z < -2.0`.
- `onlyWhenFlat` on both orders: at most one position at a time.

## Exit

- **Signal exit:** long closes when `z < +0.3`; short closes when `z > -0.3`
  (the z-score has reverted to the mean).
- **Stop:** `risk.exit` anchored to entry, 4 × ATR(14).
- **Time stop:** 240 bars (4 hours) after entry.

## Sizing and risk rules

- Fixed 0.25 BTC per order, one position at a time, no pyramiding, no adds.
- No leverage in the SIM cash account; starting balances are the example's
  `1,000,000 USDT` and `10 BTC`.
- Maximum loss per trade is the 4-ATR stop (or the time stop), not a fixed
  percentage of equity; there is no trailing stop and no target multiple.

## Reproduce

From the repository root:

```sh
# 1. sample catalog (20,000 bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. validate the document (same check as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/memeshee-zb-continuation/strategy.json

# 3. run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/memeshee-zb-continuation/backtest.json --output ./reports

# 4. result
cat reports/memeshee-zb-continuation/result.json
```

`backtest.json` uses `providerId: "bytex.document"` with
`payload.documentPath` pointing at `strategy.json`, no parameter overrides, and
the default SIM fees. The submitted `result.json` is the file produced by step 3.

## Figures to check (result.json, run `memeshee-zb-continuation`)

| Metric | Value |
|---|---|
| Iterations | 20,000 bars |
| Orders | 256 |
| Positions | 86 (86 closed, 0 open) |
| Win rate | 46.5% (40 winners / 46 losers) |
| Avg hold | 2 h 20 m |
| USDT PnL | **+2,698.95 (+0.27%)** |
| Fees | 2,954.29 USDT |
| Max drawdown | 675.28 USDT (0.07%) |
| Profit factor | 1.83 |
| Sharpe | 8.81 |
| BTC PnL | 0.00 (the strategy trades the USDT leg only) |

## What I checked while designing it

- The mirrored version (fade the stretch: buy `z < -2.0`, sell `z > +2.0`) on the
  same 20,000 bars loses: 86 orders, 27.8% win rate, −2,887.28 USDT, profit
  factor 0.10. The sample catalog has positive short-horizon autocorrelation, so
  continuation is the side that carries the mechanism; the fade is the control.
- Raising `entryZ` to 3.0 keeps it profitable (88 orders, +1,119.33, PF 1.98) at
  a third of the trade count; 4.0 produces almost no trades (9 orders).
- The result is sensitive to the 4-ATR stop: 1.5 ATR turns the same entries
  negative (stop inside the noise band).
