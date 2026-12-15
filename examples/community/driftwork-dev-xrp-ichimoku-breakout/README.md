# Ichimoku Donchian Breakout (`OKX` `XRP-USDT`, 4h) — Compiled C# Strategy

Long-only compiled C# strategy plugin (`Driftwork.Strategies.IchimokuDonchianBreakout`) for spot `OKX` `XRP-USDT` on 4-hour bars, using pure `decimal` arithmetic and zero `double`/`float` price or balance calculations.

## Trading idea

Large trend expansions on liquid crypto pairs frequently follow consolidations beneath a rising Kumo cloud. Entering on raw Donchian breakouts alone suffers from whipsaws inside bearish or flat clouds, while waiting on lagging moving-average crosses misses early impulse legs. This strategy combines Ichimoku Cloud regime filtering with Donchian channel breakouts and Chandelier ATR trailing stops:

1. **Bullish Ichimoku cloud & ADX regime:** Requires `close > Ichimoku(9, 26, 52).CloudTop`, `ConversionLine > BaseLine`, `SpanAAhead > SpanBAhead`, `ADX(14) >= 18`, and `+DI > -DI`.
2. **Donchian breakout entry:** Enters a long market order when `close > DonchianChannel(20, excludeCurrent: true).Upper` after a 3-bar post-loss cooldown (`CooldownBars = 3`).
3. **Volatility-normalized sizing:** Risks **1.5%** of free quote balance to a `3.0 × ATR(14)` initial stop distance, capped at **65%** of free quote balance (`0.2%` fee headroom).
4. **Chandelier ATR trailing & cloud breakdown exit:** Trails at `highestHigh - 2.8 × ATR(14)`, steps stop to breakeven at `+1.5 R`, and exits if `close` drops below the trailing stop or breaks beneath `CloudBottom` with `ConversionLine < BaseLine`.

## Specification

| Parameter | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/XRP-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/XRP-USDT/hour/4/last/provider` (4-hour bars) |
| Window | `2024-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (4,386 bars) |
| Direction | Long only |
| Starting balance | `10,000 USDT` |
| Fill & fee model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`, flat `0.10%` fee (`percent`, `0.001`) |
| Engine commit | `a0e400c3438e29dd0839bca6b081491c097606b2` (`main`) |

## Reproduce the run

All commands below are run from the repository root. No API keys or exchange account are required.

### 1. Download the 2024–2025 OKX `XRP-USDT` 4-hour bars

```bash
node - << 'SCRIPT'
import fs from 'node:fs';
import crypto from 'node:crypto';

const startMs = Date.UTC(2024, 0, 1, 0, 0, 0);
const endMs   = Date.UTC(2026, 0, 1, 0, 0, 0);
const rows = new Map();
let cursor = endMs;

while (cursor > startMs) {
  const url = `https://www.okx.com/api/v5/market/history-candles?instId=XRP-USDT&bar=4H&after=${cursor}&limit=100`;
  const res = await fetch(url, { headers: { 'User-Agent': 'bytex-community-strategy/1.0' } });
  const data = await res.json();
  if (data.code !== '0') throw new Error(`OKX API error: ${JSON.stringify(data)}`);
  const batch = data.data || [];
  if (!batch.length) break;
  let oldest = Infinity;
  for (const c of batch) {
    const ts = Number(c[0]);
    if (ts >= startMs && ts < endMs) rows.set(ts, [ts, c[1], c[2], c[3], c[4], c[5]]);
    if (ts < oldest) oldest = ts;
  }
  if (!Number.isFinite(oldest) || oldest >= cursor) break;
  cursor = oldest;
  await new Promise(r => setTimeout(r, 70));
}

const sorted = [...rows.keys()].sort((a, b) => a - b);
const csv = ['timestamp,open,high,low,close,volume', ...sorted.map(ts => rows.get(ts).join(','))].join('\n') + '\n';
fs.writeFileSync('./okx_xrpusdt_4h_2024_2025.csv', csv);
console.log('Bars:', sorted.length, 'SHA256:', crypto.createHash('sha256').update(csv).digest('hex'));
SCRIPT
```

Expected dataset verification:

- **Bars:** `4,386` (`2024-01-01T00:00:00.000Z` → `2025-12-31T20:00:00.000Z`)
- **CSV SHA-256:** `830f9851ae1cf838b67a8820dd6c73efd8e035e06e0331a21dee3e1c9a06e58b`

### 2. Build the local catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx_xrpusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/XRP-USDT \
  --candle-series bx-candle:v2/OKX/XRP-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Build the C# strategy plugin and run the backtest

```bash
dotnet build examples/community/driftwork-dev-xrp-ichimoku-breakout/DriftworkIchimokuBreakout.csproj -c Release -o ./plugins/xrp-ichimoku
dotnet run --project src/Bytex.Cli -- --plugins ./plugins/xrp-ichimoku backtest \
  --config examples/community/driftwork-dev-xrp-ichimoku-breakout/backtest.json \
  --output ./reports
```

The engine writes `./reports/driftwork-dev-xrp-ichimoku-breakout/result.json`, matching the submitted `result.json`.

## Reported figures (`result.json`)

All currency amounts are in **USDT**.

| Metric | Value |
| --- | --- |
| Bars processed (`iterations`) | `4,386` |
| Total orders / positions | `94` orders / `47` closed positions (`21` winners, `26` losers) |
| Win rate | `44.68%` |
| Starting balance | `10,000.00 USDT` |
| Ending balance | `10,822.51 USDT` |
| Net realized PnL | `+822.51 USDT` (`+8.23%`) |
| Total commissions | `228.79 USDT` |
| Profit factor | `1.34` |
| Expectancy | `+17.50 USDT` per closed position |
| Maximum drawdown | `1,061.96 USDT` (`10.55%`) |
| Sharpe / Sortino ratio | `0.47` / `0.83` |

## Limitations & caveats

- **Execution assumptions:** Backtested on 4-hour OHLC path execution with `0.10%` flat fees and zero simulated slippage.
- **Long-only bias:** Because it trades a spot cash account, the strategy stays flat when price trades beneath the Ichimoku cloud.
