# CCI Trend Pullback (`OKX` `BNB-USDT`, 4h)

Three-phase trend-pullback strategy for spot `OKX` `BNB-USDT` on 4-hour bars, implemented as a BYTEX v2 strategy document (`strategy.json`).

## Trading idea

Strong uptrends on liquid large-cap altcoins routinely experience sharp short-term mean-reversion pullbacks without breaking their higher-timeframe structure. Buying raw oscillator dips indiscriminately catches structural downtrends, while buying breakouts chases stretched prices. This strategy separates trend-regime confirmation, pullback arming, and momentum reclaim:

1. **Phase 1 — `scan` (Scan Trend Pullback):** Waits for `EMA(34) > EMA(144)`, `ADX(14) >= 18`, and `CCI(20) <= -90` (confirming a deep short-term pullback inside an established trend). Transitions to `armed`.
2. **Phase 2 — `armed` (Armed For RSI Reclaim):** Stays armed for up to **10 bars** (`flow.timer`, 40 hours). Enters a long market position when:
   - `RSI(14)` crosses above **45** (`cond.cross` `above`) and remains above **40**,
   - Risk gates allow entry: 4-bar post-close cooldown (`risk.cooldown`) and a 3% daily loss circuit breaker (`risk.dailyLoss`).
3. **Phase 3 — `manage` (Manage Position):**
   - **Position sizing:** `riskPercent` at **1.5% of account equity** risked to an initial stop distance of `2.8 × ATR(14)`, capped at **50% of free quote balance** (`maxPercentOfBalance`).
   - **Protection & exit (`risk.exit` + `act.close`):** Initial stop at `2.8 × ATR(14)` below fill price, hard target at **3.0 R**, ATR trailing stop (`2.2 × ATR(14)`) activating after **1.0 R**, a 90-bar time stop, and an extreme-momentum profit exit if `CCI(20) >= 280`.

## Specification

| Parameter | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/BNB-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/BNB-USDT/hour/4/last/provider` (4-hour bars) |
| Window | `2024-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (4,386 bars) |
| Direction | Long only |
| Starting balance | `10,000 USDT` |
| Fill & fee model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`, flat `0.10%` fee (`percent`, `0.001`) |
| Engine commit | `a0e400c3438e29dd0839bca6b081491c097606b2` (`main`) |

## Reproduce the run

All commands below are run from the repository root. No API keys or exchange account are required (OKX's public `/api/v5/market/history-candles` endpoint is used).

### 1. Download the 2024–2025 OKX `BNB-USDT` 4-hour bars

```bash
node - << 'SCRIPT'
import fs from 'node:fs';
import crypto from 'node:crypto';

const startMs = Date.UTC(2024, 0, 1, 0, 0, 0);
const endMs   = Date.UTC(2026, 0, 1, 0, 0, 0);
const rows = new Map();
let cursor = endMs;

while (cursor > startMs) {
  const url = `https://www.okx.com/api/v5/market/history-candles?instId=BNB-USDT&bar=4H&after=${cursor}&limit=100`;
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
fs.writeFileSync('./okx_bnbusdt_4h_2024_2025.csv', csv);
console.log('Bars:', sorted.length, 'SHA256:', crypto.createHash('sha256').update(csv).digest('hex'));
SCRIPT
```

Expected dataset verification:

- **Bars:** `4,386` (`2024-01-01T00:00:00.000Z` → `2025-12-31T20:00:00.000Z`)
- **CSV SHA-256:** `a39554a4efa62a5f99032b27668f18cd0bc76afefd91ccb2c3c2a996b553e0bd`

### 2. Build the local catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx_bnbusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/BNB-USDT \
  --candle-series bx-candle:v2/OKX/BNB-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate the strategy document and run the backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/driftwork-dev-bnb-cci-pullback/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/driftwork-dev-bnb-cci-pullback/backtest.json \
  --output ./reports
```

The engine writes `./reports/driftwork-dev-bnb-cci-pullback/result.json`, matching the submitted `result.json` (deterministic across reruns, excluding wall-clock `runStarted` / `runFinished` / `elapsedSeconds`).

## Reported figures (`result.json`)

All currency amounts are in **USDT**.

| Metric | Value |
| --- | --- |
| Bars processed (`iterations`) | `4,386` |
| Total orders / positions | `119` orders / `37` closed positions (`21` winners, `16` losers) |
| Win rate | `56.76%` |
| Starting balance | `10,000.00 USDT` |
| Ending balance | `11,017.85 USDT` |
| Net realized PnL | `+1,017.85 USDT` (`+10.18%`) |
| Total commissions | `240.98 USDT` |
| Profit factor | `1.39` |
| Expectancy | `+27.51 USDT` per closed position |
| Maximum drawdown | `900.12 USDT` (`8.59%`) |
| Sharpe / Sortino ratio | `0.56` / `0.90` |

## Limitations & caveats

- **Execution assumptions:** Backtested on 4-hour OHLC path execution with `0.10%` flat fees and zero simulated slippage; live market orders on volatile bars may incur spread and slippage.
- **Long-only bias:** Because it trades a spot cash account, the strategy stays flat whenever `EMA(34) <= EMA(144)`.
