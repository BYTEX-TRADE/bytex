# Volatility expansion trend rider

Original community strategy by **ayoklahcok** for the BYTEX DoraHacks hackathon
(community strategy track). AI assistance was used to draft this strategy
document and README; the idea, parameters and final submission are reviewed by
the author before submitting.

> Status: **validated and backtested 2027-01-02** (.NET SDK 10.0.405) — see "Results" below.
> `result.json` is the Engine-written output from the reported run.

## Idea

Most trend entries fire in quiet, sideways markets and get chopped up. This
strategy stays flat until volatility itself expands: short-term ATR must be
well above long-term ATR, the trend must already be up, and price must reclaim
the fast EMA. It is long-only and trend-following — it does not buy dips or
fade moves (no mean reversion).

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue, spot, cash account)
- Input: 1-minute last-price bars
  (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated at bar close

## Entry conditions (all must hold on the same bar close)

1. **Trend up** — EMA(21) > EMA(55).
2. **Volatility expansion** — ATR(7) is more than **15%** above ATR(28),
   measured with `ind.distance` in percent between the two ATR values.
3. **Not overheated** — RSI(14) < 75.
4. **Reclaim trigger** — the close crosses above EMA(21) on this bar
   (`cond.cross`, `confirm: barClose`).

Entry is a market buy, only when flat (`onlyWhenFlat: true`), one position at
a time (entry phase → manage phase on `buy:filled`, back on `protect:closed`).

## Position sizing and risk rules

- Sizing mode `riskPercent`: risk **0.5%** of balance to the stop per trade.
- Hard cap: estimated notional at most **10%** of free quote balance
  (`maxPercentOfBalance: 10`), whichever ceiling is smaller applies.
- Stop: 20-bar range low (excluding current bar) minus **0.5 × ATR(14)**
  (`risk.exit`, anchor `level`, offset in ATR).
- Target: **2.5R**. Trail: move stop to breakeven after **+1R**.
- Time stop: exit after **240 bars** (4 hours of 1-minute bars) if neither
  stop nor target has hit.
- No shorting, no averaging down, no re-entry while a position is open.

Parameters (`fastEma`, `slowEma`, `volExpandPct`, `rsiCap`, `riskPct`,
`stopBufferAtr`) are declared in `strategy.json` with ranges, so a reviewer
can sweep them; the reported run uses the defaults, no overrides.

## Data used for the reported run

The Engine's own deterministic sample catalog, so anyone can reproduce the
exact same bars with no download and no account:

- Generator: `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`
- That writes SIM BTCUSDT and 5,000 synthetic 1-minute bars from
  `TestData.RandomWalkBars` (seed **7**, start price **50,000 USDT**,
  start 2025-01-01T00:00:00Z, drift `(rand-0.48) * price * 0.002`).
- Instrument fees in that sample definition: maker 0.001, taker 0.001 (0.1%).
- Starting balances (in `backtest.json`): 1,000,000 USDT + 10 BTC, cash account.
- Engine commit for this pack: `3019939dab7045b6fc9102ba1a93f1e6407f760e`
  (Engine 1.0.3, .NET 10, `global.json` SDK 10.0.100 / latestFeature).

This is synthetic random-walk data: the backtest checks that the document
runs, sizes, stops and reports correctly. It is **not** evidence the strategy
makes money on a real market, and no such claim is made.

## Reproduce

From the repository root of a clean checkout at the commit above, with the
.NET 10 SDK installed:

```bash
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ayoklahcok-volatility-expansion-trend/strategy.json

# 2. Write the deterministic sample catalog (5,000 bars, seed 7)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 3. Optional: validate against the catalog's instruments/coverage
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ayoklahcok-volatility-expansion-trend/strategy.json \
  --catalog ./catalog

# 4. Run the backtest; Engine writes reports/ayoklahcok-volatility-expansion-trend/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ayoklahcok-volatility-expansion-trend/backtest.json \
  --output ./reports
```

`backtest.json` sets `payload.documentPath` to the submitted `strategy.json`
and `catalogPath` to `./catalog`, both relative to the repository root, which
is the documented working directory for these commands.

## Results

Run 2027-01-02, .NET SDK 10.0.405, commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`.
Validate (with and without catalog): `Volatility expansion trend rider: valid (0 warnings)`, exit 0.

```text
Backtest ayoklahcok-volatility-expansion-trend (BACKTESTER-001)
  Period:      2025-01-01T00:01:00.0000000Z -> 2025-01-04T11:20:00.0000000Z
  Iterations:  5000 in 1.603s
  Orders:      3   Positions: 1 (closed 1, open 0)
  Win rate:    0.0 %   Winners: 0   Losers: 1   Avg duration: 03:55:00
  [USDT] start 1,000,000.00  end 999,827.35225846  pnl -172.64774154 (-0.02%)  realized -172.64774154  unrealized 0.00  fees 200.05442711
           max drawdown 786.22183207 (0.08%)  sharpe -7.94  sortino -7.94  profit factor 0.00  expectancy -172.65
```

- Fills: 9 (6 buy fills, 3 sell fills; `fills.csv` in the Engine report)
- Closed positions: 1 (0 winners, 1 loser)
- Final account value / ending balance (USDT): 999,827.35225846
- Realized PnL (USDT): -172.64774154 (-0.02%)
- Commissions (USDT): 200.05442711
- Maximum drawdown (USDT): 786.22183207 (0.08%)

Honest read: on this synthetic seed the 15% ATR-expansion gate fired once,
late (2025-01-04), and the single trade lost after fees. No profitability
claim is made; the run shows the document validates, sizes, exits and reports.

## Files

| File | What it is |
|---|---|
| `strategy.json` | Engine version 2 strategy document (18 nodes, 27 edges) |
| `backtest.json` | Runnable Engine backtest configuration for the sample catalog |
| `result.json` | Engine JSON result from that configuration (real run, 2027-01-02) |
| `README.md` | This file |
