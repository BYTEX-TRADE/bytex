# Second-Wind RSI Reclaim — ride the uptrend's second wind, not its first headline

![Dashboard](dashboard.png)

**Bytex Trading Engine Hackathon — Community Strategy track** (DoraHacks, deadline 6 Jan 2027 23:59 UTC).
Long-only trend-pullback strategy for BTC/USDT 1H, written as a C# Bytex strategy
(`SecondWindRsiReclaim.cs`) with a rule-identical
Python mirror (`backtest.py`) so every number below can be reproduced without an API key.

## The idea

Headline breakouts are crowded; the second wind is not. This strategy waits for an
established uptrend to pull back hard enough to reset momentum, then buys the turn:

| Rule | Detail |
|---|---|
| Trend filter | EMA(50) above EMA(200) on 1H bars |
| Entry | RSI(14) crosses **up through 40** (pullback reset reclaiming) |
| Stop | 24-bar range low − 1.0 × ATR(14) |
| Target | 3R, stop trails to breakeven after +1R |
| Other exits | RSI(14) above 75, or 168 bars (1 week) time stop |
| Sizing | Risk 1% of equity to the stop, capped at 95% notional |
| Costs in mirror | 0.10% fee + 2bp slippage per side, stop checked before target intrabar |

## Results (official Bytex engine, `result.json`)

Same 8,999 OKX hourly bars through the Engine's SIM venue (ohlcPath bar
execution, 0.10% taker fee): **54 positions (21 winners / 33 losers, 38.9%
win rate), 108 orders, ending balance 96,189.59 USDT from 100,000
(−3.81%), max drawdown 14,435.82 USDT (13.15%), profit factor 0.90,
commissions 7,604.58 USDT.** The Engine fills exits intrabar along the
bar path, which is stricter than the mirror's close-based exits below —
that difference, not a rule change, explains the gap. Buy & hold over the
window was −42.99%, so the strategy lost far less than holding, but on
Engine fills it did not make money in this window. That is the honest
headline; the mirror is kept for rule-level reproduction.

## Results (Python mirror, OKX public BTC-USDT 1H, no API key)

8,999 hourly bars, 2025-12-17 → 2026-12-27 UTC; strategy window starts after EMA200 warm-up.
Starting equity 100,000 USDT.

| Metric | Strategy | Buy & hold |
|---|---:|---:|
| Return | **+10.08%** | −42.99% |
| Final equity | 110,079 USDT | 57,010 USDT |
| Max drawdown | −6.79% | — |
| Sharpe (annualized, hourly) | 1.04 | — |
| Trades / win rate | 54 / 37.0% | — |
| Profit factor / avg R | 1.42 / +0.36R | — |

Honest split: walk-forward thirds returned +11.78% / −3.74% / −1.56% — the edge was
concentrated in the first third; later thirds lost small while buy & hold fell hard.
Neighbouring parameters (EMA fast 35/50/65 × RSI entry 35/40/45) ranged −8.35%…+14.07%,
so the RSI-40 reclaim level matters and is not a plateau. Full figures, trades and
robustness grid: `result-python-mirror.json`. Demo: `demo.mp4`.

## Reproduce

```bash
python3 backtest.py        # fetches OKX public history-candles (no key), prints metrics
python3 make_media.py      # dashboard.png + demo.mp4
python3 -c "import test_strategy as t; [getattr(t,n)() or print(n,'PASS') for n in sorted(dir(t)) if n.startswith('test_')]"
```

Engine run (official Bytex engine, from repository root):

```bash
dotnet build examples/community/jesky1-second-wind-rsi-reclaim/SecondWindRsiReclaim.csproj -c Release -o plugins/second-wind
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 10
# convert btc_usdt_1h_okx.csv timestamps to unix_ms as bars.csv (see workflow), then:
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file bars.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest --config examples/community/jesky1-second-wind-rsi-reclaim/backtest.json --output ./reports
```

Data: OKX public BTC-USDT 1H history candles, 8,999 bars, 2025-12-17 to
2026-12-27 UTC, no API key, redistributed as `btc_usdt_1h_okx.csv`.
Starting balance 100,000 USDT, SIM cash account, instrument maker/taker fee
0.10% (sample instrument definition). `result.json` is the Engine's own
output from exactly this configuration; figures to check there are fills,
final account value and maximum drawdown (USDT).

## Status / UNVERIFIED

- ✅ Python mirror backtest, walk-forward, robustness, 5/5 unit tests, dashboard, demo video.
- ✅ Run-report track already submitted separately: BYTEX-TRADE/bytex issue #3845.
- ✅ C# plugin built and official engine backtest run; `result.json` in this directory.
- Paper trading only. No API key, no deposit, no live orders anywhere in this package.
  Past backtest performance does not guarantee future results.
