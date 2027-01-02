# Fear reversion — arm on panic, enter on recovery

A contrarian mean-reversion strategy document (JSON, schema 2.0) for BTCUSDT
4-hour bars. It does not buy the panic itself. A latch arms when fear is
extreme, and the strategy buys only once fear starts receding while price is
still statistically stretched — defined risk, few trades, fees kept small
relative to the moves it targets.

## Idea

Most "buy the dip" rules enter while RSI is still falling, which pays the
spread and fees to catch a knife. This strategy splits the signal in two:

1. **Arm** — RSI(14) closes below 25. A `flow.latch` remembers the fear
   extreme. The latch disarms if RSI recovers above 45 without an entry
   (the setup went stale) or when the entry phase is re-entered.
2. **Enter** — all of these on a 4h close:
   - latch is armed,
   - RSI(14) back above 28 (fear receding, not still accelerating),
   - z-score of close over 50 bars below −0.5 (price still stretched below
     its rolling mean, so the reversion has room),
   - close above 85% of EMA(200) (structural-break guard: a collapse far
     below the long trend is not a pullback),
   - cooldown satisfied (no entry for 6 bars after a losing close).
3. **Size** — 25% of the free USDT balance per position, one position at a
   time (`onlyWhenFlat`, capped at 25% of balance).
4. **Exit** — whichever comes first:
   - RSI(14) above 62 (reversion done) via `act.close`,
   - stop 2×ATR(14) below entry (`risk.exit`, resting at the venue),
   - target at 3R,
   - stop trailed to breakeven after +1R,
   - 42-bar (7-day) time stop.

Market: BTCUSDT spot, 4h candles, long only. All thresholds are document
parameters (`fearRsi`, `recoverRsi`, `staleRsi`, `zMax`, `guardPct`,
`sizePct`, `stopAtr`, `targetR`, `exitRsi`, `cooldownBars`, `timeStopBars`),
so a sweep can vary them without editing the graph.

## Data

Real public market data, not synthetic: Binance spot BTCUSDT 1h klines,
2024-01-01 00:00 UTC to 2025-12-31 23:00 UTC (17,544 bars), aggregated to
4h (4,386 bars). No account or API key needed; the public data endpoint is
`https://data-api.binance.vision/api/v3/klines`.

Download and aggregate (Python 3, standard library only):

```python
import subprocess, json, csv, datetime
start = int(datetime.datetime(2024,1,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
end   = int(datetime.datetime(2026,1,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
rows, t = [], start
while t < end:
    url = (f"https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT"
           f"&interval=1h&startTime={t}&endTime={end-1}&limit=1000")
    batch = json.loads(subprocess.check_output(["curl","-sf",url]))
    if not batch: break
    rows += batch; t = batch[-1][0] + 3600000
with open("btcusdt-4h-2024-2025.csv","w",newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"])
    for i in range(0, len(rows)-3, 4):
        g = rows[i:i+4]
        w.writerow([g[0][0], g[0][1], max(float(r[2]) for r in g),
                    min(float(r[3]) for r in g), g[-1][4],
                    sum(float(r[5]) for r in g)])
```

Checksums of the files used for the submitted result:

- 1h CSV (17,544 rows): sha256 `c54c5a203b91848e026d96f5ce5f71de7e056d9272249e38cfe078016706ab41`
- 4h CSV (4,386 rows): sha256 `8baa487c87c7bc456ca5edb2b28e6e4bbcfeeef733f73f179ab84348171d7be4`

First 4h close 42,475.23 USDT (2024-01-01), last 87,648.22 USDT
(2025-12-31) — BTC roughly doubled over the window, so this long-only,
mostly-flat strategy is not competing with buy-and-hold on return; it is a
defined-risk way to trade fear extremes with limited time in the market.

## Reproduce the run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (main,
2026-12-22), .NET SDK 10.0.405. From the repository root, with this
directory at `examples/community/aaron11998-fear-reversion/`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/aaron11998-fear-reversion/strategy.json

dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path examples/community/aaron11998-fear-reversion/catalog \
  --file examples/community/aaron11998-fear-reversion/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path examples/community/aaron11998-fear-reversion/catalog \
  --file btcusdt-4h-2024-2025.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/aaron11998-fear-reversion/backtest.json \
  --output ./reports
```

Assumptions in `backtest.json` / `instrument.json`: SIM venue, cash account,
starting balance 100,000 USDT (no BTC), maker/taker fee 0.1% each (Binance
spot base rate), price increment 0.01, size increment 0.000001. The engine
writes `reports/aaron11998-fear-reversion/result.json`; the submitted
`result.json` is that file. Rerunning reproduces every figure except the
run timestamps and elapsed seconds.

## Result (submitted parameters)

| Figure | Value |
|---|---:|
| Period | 2024-01-01 → 2025-12-31 (4,386 × 4h bars) |
| Orders / positions (closed) | 73 / 21 (21) |
| Win rate | 42.9% (9 winners, 12 losers) |
| Average position duration | 2 days 18 hours |
| Starting → ending balance | 100,000.00 → 99,219.28 USDT |
| Realized P&L | −780.72 USDT (−0.78%) |
| Commissions | 1,030.61 USDT |
| Max drawdown | 6,407.16 USDT (6.37%) |
| Profit factor / expectancy | 0.92 / −37.18 USDT |
| Sharpe / Sortino | −0.06 / −0.10 |

Honest read: on this window the strategy roughly breaks even before fees
and loses 0.78% after them, with about 6% of the time in the market. It
does not beat holding BTC over 2024–2025. The first parameter set tried
(recover RSI 30, exit RSI 55, stop 2.5 ATR) lost 5.63% (19 positions,
fees 914.22 USDT, max drawdown 7.33%); one revision — enter earlier in the
recovery (28), let the reversion run further (exit 62), tighter stop
(2 ATR) — produced the submitted figures. That revision was chosen on the
same window it is reported on, so treat the improvement as in-sample, not
as evidence of edge. What the entry demonstrates is the arm/confirm latch
pattern, the structural-break guard, and a fully reproducible document +
data + result package.

## AI assistance disclosure

This strategy, its backtest configuration, data pipeline and this README
were prepared with AI assistance (Dash, an AI agent) at the author's
direction. The engine was actually built and run, the document validated
with the engine's validator, and every figure above is copied from the
engine's own `result.json` for the stated commit and dataset.
