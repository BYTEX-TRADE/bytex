# Wide-bar second close (dzatm)

HackDzatai entry for the DoraHacks **Community strategy** track. Team: Aa plus AI agents (truthful disclosure — AI tools drafted the document and this README; validation and the backtest below were run for real on engine commit `a0e400c`, .NET SDK 10.0.405, Linux x86_64).

## Idea

Most expansion-bar strategies buy the wide bar itself, paying the worst price of the move. This one refuses to chase: a wide bar only *arms* the setup, and the entry needs a **second close** confirming follow-through.

- **Arm (previous bar):** range ≥ 1.6 × ATR(14) **and** close in the top quartile of its range (close location ≥ 0.75).
- **Confirm (current bar):** close above the wide bar's close, above DEMA(50) (trend), and CMO(14) < 65 (momentum not already exhausted).
- **Entry:** market buy, long only, one position at a time, 10% of balance.
- **Risk:** stop 1.0 ATR below entry, target 1.6R, breakeven trail after 1R, 72-bar time stop, 24-bar cooldown after a losing close.
- **Market/timeframe:** OKX BTC-USDT spot, 1-hour bars. JSON strategy document only — no C#.

Parameters (`wideAtr`, `closeLoc`, `cmoCap`, `sizePct`) are document parameters and can be swept with `parameterOverrides`.

## Data

Real public data, no credentials: OKX `GET /api/v5/market/history-candles?instId=BTC-USDT&bar=1H`, paginated with `after`, confirmed candles only (`confirm=1`), 2025-06-01T00:00Z → 2026-12-19T06:00Z, **13,591 bars**. The CSV itself is not redistributed; its SHA-256 is in `data-checksums.txt`. Note the window is mostly a downtrend for BTC, which is exactly why the result below is reported as-is rather than window-shopped.

## Reproduce

From the repository root:

```sh
# 1. instruments (public, no keys)
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT

# 2. import the OKX 1H CSV (columns timestamp,open,high,low,close,volume; unix_ms)
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file okx-btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms

# 3. validate, then backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/dzatm-wide-bar-second-close/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/dzatm-wide-bar-second-close/backtest.json --output ./reports
```

Validation result: `Wide-bar second close: valid (0 warnings)` (also valid without `--catalog`).

## Result (engine output, `result.json`)

100,000 USDT cash start, engine default fees/fills:

| Figure | Value |
| --- | --- |
| Period | 2025-06-01 → 2026-12-19 (13,591 bars) |
| Orders / positions | 405 / 135 (all closed) |
| Win rate | 43.7% (59 W / 76 L) |
| Ending balance | 98,240.90 USDT (**−1.76%**) |
| Fees | 2,558.85 USDT |
| Max drawdown | 1,957.40 USDT (1.96%) |
| Profit factor | 0.72 |
| Expectancy | −13.03 USDT/trade |

Honest read: gross of fees the rule is roughly breakeven (+~800 USDT before commissions); at 1H frequency the fee drag is what kills it. Neighbourhood checks (same engine/data): `wideAtr=2.0` → −1.77% (68 positions), `wideAtr=2.0, closeLoc=0.85, cmoCap=50` → −1.17% (33 positions), `wideAtr=1.8, closeLoc=0.8` → −1.86% (79 positions). No parameter set tried turns it profitable on this window, and none is claimed to. This is a reproducible research entry, not a recommendation to trade it live.

## Files

- `strategy.json` — version 2 strategy document
- `backtest.json` — runnable backtest configuration (paths relative to repo root)
- `result.json` — engine result from the run above
- `data-checksums.txt` — SHA-256 of the input CSV
