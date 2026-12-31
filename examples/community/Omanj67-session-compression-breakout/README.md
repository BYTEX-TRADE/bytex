# Session Compression Breakout (BTC, 1h)

A long-only hourly BTC strategy document. It buys only a **retest** of a broken
48-hour range high, and only when three gates agree: the range was compressed
relative to volatility, the longer trend is up, and the break happened inside
the London session window.

## Idea

Most hourly breakouts fail because the "range" they break was already wide —
price had travelled, and the break is late. This strategy requires the opposite
setup: a two-day range narrower than 5x ATR(14), i.e. two days of movement
compressed into less than five typical hours. When a close finally breaks that
range during the liquid 07:00–15:00 UTC window with price above its 200-hour
EMA, the move has room. Even then it does not chase: entry is a limit order
resting at the broken range high for up to 12 bars, so it only buys if price
comes back to prove the level holds as support. No retest, no trade.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT`, hourly bars
  (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- Data: Coinbase Exchange public BTC-USD hourly candles (no API key),
  2023-01-01T00:00Z to 2026-12-29T00:00Z, 34,983 bars. USD spot prices are
  replayed against the SIM BTCUSDT instrument; the instrument definition is the
  engine's sample instrument, so tick/lot rules are the sample's, not Coinbase's.
- CSV snapshot SHA-256:
  `06b44874bd04be6f137d9f824a87d8b6855dc1f8605f1a0000ab2cf6b9038eca`
  (four missing hours in the source series: exchange gaps, kept as-is).

## Rules

Entry (all must hold on the bar close):

1. Close crosses above the high of the previous 48 bars (current bar excluded).
2. Compression: (48-bar high − low) / ATR(14) < 5.
3. Trend: close above EMA(200).
4. Session: bar time inside 07:00–15:00 UTC, every day.
5. Cooldown: at least 24 bars since the last losing close.
6. Flat only (`onlyWhenFlat`).

Order: limit buy at the broken range high, cancelled after 12 bars if unfilled.

Exit (`risk.exit`): stop 2x ATR(14) below entry, target 3R, time stop 96 bars.

Sizing: risk 0.5% of balance to the stop, capped at 25% of balance notional.

Parameters (`rangeLookback`, `compressionMax`, `trendPeriod`, `riskPct`,
`stopAtr`, `targetR`) are document parameters and can be overridden per run.

## Result (committed `result.json`)

Backtest 2023-01-01 → 2026-12-29, start 100,000 USDT, fee model 0.1% of
notional per fill, `ohlcPath` bar execution, engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`:

| Metric | Value |
|---|---|
| Positions | 26 closed, 0 open (92 orders incl. expired retest limits) |
| Win rate | 26.9% (7 winners / 19 losers) |
| Net PnL | +1,792.38 USDT (+1.79%) |
| Fees paid | 1,334.10 USDT |
| Max drawdown | 3,322.91 USDT (3.19%) |
| Profit factor | 1.36 |
| Sharpe / Sortino | 0.23 / 0.40 |
| Expectancy | +68.94 USDT per position |
| Avg duration | 1d 11h 18m |

Honest caveats: 26 trades over four years is a thin sample, and the parameters
were picked from a small sweep on this same data, so treat the result as
"survived its own data with controlled drawdown", not as evidence of edge.
Neighbouring parameters mostly stayed positive, which is the part worth
trusting more than the headline:

| Variation | Return | Profit factor | Max DD |
|---|---|---|---|
| Base (48 / 5 / stop 2 / target 3) | +1.79% | 1.36 | 3.19% |
| Lookback 36 | −1.79% | 0.88 | 3.75% |
| Lookback 60 | +3.85% | 2.47 | 1.66% |
| Compression < 4.5 | +1.18% | 1.34 | 3.09% |
| Compression < 5.5 | +0.81% | 1.10 | 4.39% |
| Stop 1.5x ATR | +3.60% | 1.94 | 2.26% |
| Stop 2.5x ATR | +1.34% | 1.23 | 3.61% |
| Target 4R | +2.85% | 1.57 | 3.19% |
| Fees 0.05% / 0.2% | +2.46% / +0.48% | 1.54 / 1.08 | 3.03% / 3.50% |

A market-order version of the same setup lost 11.83% (173 trades): chasing the
breakout close pays the engine's adverse fill and far more fees. The retest
limit is the strategy, not a detail.

## Reproduce

From the repository root, with the .NET SDK from `global.json`:

```bash
# 1. Fetch the data (public API, no key). Writes btc-usd-1h-coinbase.csv
#    next to the script; check its SHA-256 against the value above.
python3 examples/community/Omanj67-session-compression-breakout/fetch-data.py

# 2. Build the sample catalog (SIM/BTCUSDT instrument), then import the bars.
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog \
  examples/community/Omanj67-session-compression-breakout/catalog 10
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  --path examples/community/Omanj67-session-compression-breakout/catalog \
  --file examples/community/Omanj67-session-compression-breakout/btc-usd-1h-coinbase.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_s

# 3. Validate and backtest (paths in backtest.json are relative to this folder).
dotnet run --project src/Bytex.Cli -c Release -- documents validate \
  --document examples/community/Omanj67-session-compression-breakout/strategy.json \
  --catalog examples/community/Omanj67-session-compression-breakout/catalog
cd examples/community/Omanj67-session-compression-breakout
dotnet run --project ../../../src/Bytex.Cli -c Release -- backtest --config backtest.json
```

Validation result on the committed document: `valid (0 warnings)`.

## AI use

This strategy, its document, data fetch script and this README were produced
with an AI agent (Muse) working for the submitter; every number above is from
an actual engine run on 2026-12-29 at the commit named above, including the
losing market-order variant and the parameter sweep.
