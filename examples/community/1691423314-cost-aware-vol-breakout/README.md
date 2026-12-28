# Cost-aware volatility-gated Donchian breakout

A long-only hourly breakout strategy document (Engine v2 JSON) that is
deliberately picky: it only trades when three gates agree, and it sizes and
exits so that a bad regime costs little. The design goal is few,
cost-justified trades — not frequent signals.

## Idea

Most breakout systems bleed fees on marginal breaks in trendless markets.
This one adds two filters and a cost band:

1. **Breakout with a cost margin** — the close must cross above the prior
   48-bar Donchian high (`excludeCurrent: true`, judged at bar close) *and*
   sit at least 0.10% above it. At the SIM venue's 0.10% taker fee, a
   round trip costs about 0.20% before slippage; a break that cannot clear
   even half of that is treated as noise, not signal (a no-trade band).
2. **Trend regime gate** — ADX(14) must be above 20. In a quiet,
   non-trending market the strategy does nothing, however clean the break
   looks.
3. **Direction gate** — price must be above the 200-bar EMA, so breakouts
   against the prevailing trend are skipped.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (spot, cash account)
- Bars: 1-hour (`minute/60` candle series), evaluated at bar close only
- One position at a time, long only, market orders, `onlyWhenFlat`

## Risk rules

- Position size: 10% of balance per entry (`percentOfBalance`)
- Initial stop: entry − 2.0 × ATR(14)
- Target: 2.5R
- Trail: after +1R, stop trails 1.5 × ATR behind price
- Time stop: 168 bars (one week) if neither stop nor target is hit
- Cooldown: no new entry for 24 bars after a losing position closes
- Daily-loss circuit breaker: no entries after −2% realised on the UTC day

All thresholds are document parameters (`channelPeriod`, `adxMin`,
`costMarginPct`, `stopAtr`, `sizePct`) so reviewers can sweep them.

## Backtest

Data: Coinbase public BTC-USD 1-hour candles, 2026-09-01 00:00 UTC to
2026-12-28 00:00 UTC, 2,832 bars, imported as SIM BTCUSDT bars
(`btc-usd-1h.csv`, SHA-256
`b1a21bc8be216a3598479d36618e17c369eb813993fa5a004d1331c38c15bb42`;
instrument definition in `btcusdt-sim.json`, maker/taker fee 0.10%).
Starting balance 100,000 USDT. Engine commit
`0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.

Honest headline: BTC fell from about 78,600 to about 49,200 over this
window (−37%). This long-only strategy lost 0.65% with a 1.03% maximum
drawdown, because the gates kept it out of most of the decline. That is a
defensive result, not a profit claim; in a strong uptrend the same gates
would participate more, and raw backtest profit is not the point of the
submission — reproducibility and risk behaviour are.

| Figure | Value |
| --- | --- |
| Period | 2026-09-01 → 2026-12-28 (2,832 hourly bars) |
| Orders / positions | 36 / 12 (all closed) |
| Win rate | 33.3% (4 winners, 8 losers) |
| Final balance | 99,347.43 USDT |
| Net PnL | −652.57 USDT (−0.65%) |
| Fees paid | 240.18 USDT |
| Max drawdown | 1,031.96 USDT (1.03%) |
| Profit factor | 0.55 |

### Sensitivity (same data, one parameter changed at a time)

Parameters were chosen from round, defensible defaults before looking at
results; the table below is reported to show the outcome is not a knife-edge
artifact of one setting. Every variant loses a similar small amount in this
downtrend — no variant was cherry-picked.

| Variant | Positions | PnL (USDT) | Max DD (USDT) |
| --- | --- | --- | --- |
| Base (48 / ADX 20 / 0.10% / 2.0 ATR) | 12 | −652.57 | 1,031.96 |
| Channel 72 | 10 | −930.55 | 1,309.94 |
| Channel 96 | 9 | −704.56 | 1,083.95 |
| ADX min 25 | 9 | −576.47 | 1,167.26 |
| Cost margin 0.15% | 11 | −802.49 | 1,181.88 |
| Stop 2.5 ATR | 12 | −1,061.16 | 1,474.15 |
| Channel 72 + ADX 25 | 8 | −680.61 | 1,166.04 |

## Reproduce

From the repository root, with this directory copied to
`examples/community/1691423314-cost-aware-vol-breakout/`:

```sh
cd examples/community/1691423314-cost-aware-vol-breakout
dotnet run --project ../../../src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-sim.json
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file btc-usd-1h.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -- documents validate --document ./strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

Expected: `documents validate` reports valid with 0 warnings; the backtest
reproduces the figures above (`reports/cost-aware-vol-breakout/result.json`
matches the submitted `result.json` on fills, final balance and drawdown).

AI assistance was used to design, validate and backtest this submission;
the commands and numbers above were run and checked locally.
