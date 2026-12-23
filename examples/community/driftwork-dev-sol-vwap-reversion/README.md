# BB-RSI Mean Reversion (`OKX` `SOL-USDT`, 4h)

Three-phase volatility-band mean-reversion strategy for spot `OKX` `SOL-USDT` on 4-hour bars, implemented as a BYTEX v2 strategy document (`strategy.json`).

## Trading idea

High-beta altcoin pullbacks inside a broader uptrend often pierce the lower Bollinger Band on elevated momentum before snapping back inside the volatility envelope. Buying raw oversold readings indiscriminately catches structural downtrends, while buying only after a full trend breakout misses the favorable mean-reversion price. This strategy separates macro regime filtering, oversold arming, and reclaim entry:

1. **Phase 1 — `scan` (Scan Oversold Dip):** Waits for `low <= BollingerBands(20, 1.8).lower`, `RSI(14) <= 42`, and `close > EMA(144)` (confirming the dip occurs inside a macro bullish regime). Transitions to `armed`.
2. **Phase 2 — `armed` (Armed For Band Reclaim):** Stays armed for up to **8 bars** (`flow.timer`, 32 hours). Enters a long market position when all conditions align:
   - `close` crosses back above `BollingerBands(20, 1.8).lower` (`cond.cross` `above`),
   - `close > VWAPBands(48, 1.5).lower` (avoiding extreme VWAP capitulation),
   - `RSI(14) > 35` (stabilizing momentum),
   - Risk gates allow entry: 4-bar post-close cooldown (`risk.cooldown`) and a 3% daily loss circuit breaker (`risk.dailyLoss`).
3. **Phase 3 — `manage` (Manage Position):**
   - **Position sizing:** `riskPercent` at **1.5% of account equity** risked to an initial stop distance of `2.2 × ATR(14)`, capped at **50% of free quote balance** (`maxPercentOfBalance`).
   - **Protection & exit (`risk.exit` + `act.close`):** Initial stop at `2.2 × ATR(14)` below fill price, hard target at **3.0 R**, ATR trailing stop (`2.0 × ATR(14)`) activating after **1.0 R**, a 60-bar time stop, and an upper-band profit exit when `close` crosses above `BollingerBands(20, 1.8).upper`.

## Specification

| Parameter | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/SOL-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/SOL-USDT/hour/4/last/provider` (4-hour bars) |
| Window | `2024-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (4,386 bars) |
| Direction | Long only |
| Starting balance | `10,000 USDT` |
| Fill & fee model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`, flat `0.10%` fee (`percent`, `0.001`) |
| Engine commit | `a0e400c3438e29dd0839bca6b081491c097606b2` (`main`) |

## Reproduce the run

All commands below are run from the repository root. No API keys or exchange account are required (OKX's public `/api/v5/market/history-candles` endpoint is used).

### 1. Download the 2024–2025 OKX `SOL-USDT` 4-hour bars

```bash
node - << 'SCRIPT'
import fs from 'node:fs';
import crypto from 'node:crypto';

const startMs = Date.UTC(2024, 0, 1, 0, 0, 0);
const endMs   = Date.UTC(2026, 0, 1, 0, 0, 0);
const rows = new Map();
let cursor = endMs;

while (cursor > startMs) {
  const url = `https://www.okx.com/api/v5/market/history-candles?instId=SOL-USDT&bar=4H&after=${cursor}&limit=100`;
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
fs.writeFileSync('./okx_solusdt_4h_2024_2025.csv', csv);
console.log('Bars:', sorted.length, 'SHA256:', crypto.createHash('sha256').update(csv).digest('hex'));
SCRIPT
```

Expected dataset verification:

- **Bars:** `4,386` (`2024-01-01T00:00:00.000Z` → `2025-12-31T20:00:00.000Z`)
- **CSV SHA-256:** `0fd5c07049b4d3f6ffd258afd56a496441805bc431714aae41405a49dd6db0af`

### 2. Build the local catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx_solusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/SOL-USDT \
  --candle-series bx-candle:v2/OKX/SOL-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate the strategy document and run the backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/driftwork-dev-sol-vwap-reversion/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/driftwork-dev-sol-vwap-reversion/backtest.json \
  --output ./reports
```

The engine writes `./reports/driftwork-dev-sol-vwap-reversion/result.json`, matching the submitted `result.json` (deterministic across reruns, excluding wall-clock `runStarted` / `runFinished` / `elapsedSeconds`).

## Reported figures (`result.json`)

All currency amounts are in **USDT**.

| Metric | Value |
| --- | --- |
| Bars processed (`iterations`) | `4,386` |
| Total orders / positions | `76` orders / `21` closed positions (`12` winners, `9` losers) |
| Win rate | `57.14%` |
| Starting balance | `10,000.00 USDT` |
| Ending balance | `10,149.58 USDT` (`10149.57809883`) |
| Net realized PnL | `+149.58 USDT` (`+1.50%`) |
| Total commissions | `106.37 USDT` (`106.36714833`) |
| Average winner / average loser | `+117.44 USDT` / `-139.96 USDT` |
| Largest winner / largest loser | `+295.92 USDT` / `-161.04 USDT` |
| Profit factor | `1.1187` |
| Expectancy | `+7.12 USDT` per closed position |
| Maximum drawdown | `710.23 USDT` (`6.90%`) |
| Sharpe / Sortino ratio | `0.15` / `0.21` |

## Limitations & caveats

- **Sample size:** `21` closed trades over 2 years is selective due to the macro `EMA(144)` filter combined with oversold lower-band entries; drawdowns stay modest (`6.90%`) but statistical confidence is bounded by sample size.
- **Execution assumptions:** Backtested on 4-hour OHLC path execution with `0.10%` flat taker/maker fees and zero simulated slippage; live market orders on fast band-reclaim bars will incur spread and slippage.
- **Long-only bias:** Because it trades a spot cash account, the strategy remains flat during prolonged macro downtrends below `EMA(144)`.
