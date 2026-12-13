# Squeeze Momentum Breakout (`OKX` `BTC-USDT`, 4h)

Three-phase volatility-compression breakout strategy for spot `OKX` `BTC-USDT` on 4-hour bars, implemented as a BYTEX v2 strategy document (`strategy.json`).

## Trading idea

Crypto spot markets alternate between tight range compression and sharp directional expansions. Entering raw channel breakouts during already-extended volatility tends to get chopped up by mean-reverting wicks. This strategy waits for volatility to compress first, then requires both trend alignment and statistically clean directional momentum before buying the breakout:

1. **Phase 1 — `compression` (Scan Volatility Squeeze):** Requires the 20-bar Bollinger Bands (`k = 2.0`) to sit completely inside the 20-bar Keltner Channel (`1.5 × ATR(14)`) for at least **3 consecutive 4-hour bars** (`cond.holdFor`). When that compression holds, the strategy transitions to `armed`.
2. **Phase 2 — `armed` (Armed For Expansion):** Stays armed for up to **12 bars** (`flow.timer`, 48 hours) unless price breaks down below the lower Keltner band, in which case it immediately disarms back to `compression`. While armed, a long market entry fires only when all gates agree:
   - Close breaks above the upper Keltner band (`close > kc.upper`),
   - Close is above the 50-bar Hull Moving Average (`ind.hma`),
   - 14-bar Linear Regression (`ind.linreg`) has positive slope (`slope > 0`) and clean linear fit (`rSquared >= 0.35`),
   - Risk gates allow entry: 6-bar post-close cooldown (`risk.cooldown`) and a 3% daily loss circuit breaker (`risk.dailyLoss`).
3. **Phase 3 — `manage` (Manage Position):**
   - **Position sizing:** `riskPercent` at **1.5% of account equity** risked to an initial stop distance of `2.0 × ATR(14)`, capped at **50% of free quote balance** (`maxPercentOfBalance`).
   - **Protection & exit (`risk.exit`):** Initial stop at `2.0 × ATR(14)` below fill price, hard profit target at **4.0 R**, ATR trailing stop (`2.5 × ATR(14)`) activating after **1.2 R**, and a 90-bar (15-day) time stop.
   - **Partial profit taking:** Once unrealized gain reaches **1.5 R**, `act.scaleOut` closes **40%** of the position once per trade (`cond.once`), locking in gains while letting the remaining 60% ride the ATR trail.

## Specification

| Parameter | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/BTC-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider` (4-hour bars) |
| Window | `2024-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (4,386 bars) |
| Direction | Long only |
| Starting balance | `10,000 USDT` |
| Fill & fee model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`, flat `0.10%` fee (`percent`, `0.001`) |
| Engine commit | `a0e400c3438e29dd0839bca6b081491c097606b2` (`main`) |

## Reproduce the run

All commands below are run from the repository root. No API keys or exchange account are required (OKX's public `/api/v5/market/history-candles` endpoint is used).

### 1. Download the 2024–2025 OKX `BTC-USDT` 4-hour bars

```bash
node - << 'EOF'
import fs from 'node:fs';
import crypto from 'node:crypto';

const startMs = Date.UTC(2024, 0, 1, 0, 0, 0);
const endMs   = Date.UTC(2026, 0, 1, 0, 0, 0);
const rows = new Map();
let cursor = endMs;

while (cursor > startMs) {
  const url = `[https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H&after=$](https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H&after=$){cursor}&limit=100`;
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
fs.writeFileSync('./okx_btcusdt_4h_2024_2025.csv', csv);
console.log('Bars:', sorted.length, 'SHA256:', crypto.createHash('sha256').update(csv).digest('hex'));
EOF
```

Expected dataset verification:

- **Bars:** `4,386` (`2024-01-01T00:00:00.000Z` → `2025-12-31T20:00:00.000Z`)
- **CSV SHA-256:** `a2bc818bc72b5778ae650dc8b90d1af2a91caa7b6baf24305875a6634bdc71fd`

### 2. Build the local catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx_btcusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate the strategy document and run the backtest

```bash
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/driftwork-dev-squeeze-momentum-breakout/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/driftwork-dev-squeeze-momentum-breakout/backtest.json \
  --output ./reports
```

The engine writes `./reports/driftwork-dev-squeeze-momentum-breakout/result.json`, which matches the submitted `result.json` (deterministic across reruns, excluding wall-clock `runStarted` / `runFinished` / `elapsedSeconds`).

## Reported figures (`result.json`)

All currency amounts are in **USDT**.

| Metric | Value |
| --- | --- |
| Bars processed (`iterations`) | `4,386` |
| Total orders / fills | `88` orders / `62` fills (including `10` partial 1.5 R scale-outs) |
| Positions | `26` closed, `0` open (`13` winners, `13` losers) |
| Win rate | `50.00%` |
| Starting balance | `10,000.00 USDT` |
| Ending balance | `11,050.92 USDT` (`11050.92487976`) |
| Net realized PnL | `+1,050.92 USDT` (`+10.51%`) |
| Total commissions | `277.44 USDT` (`277.44092268`) |
| Average winner / average loser | `+207.19 USDT` / `-126.35 USDT` |
| Largest winner / largest loser | `+477.59 USDT` / `-180.14 USDT` |
| Profit factor | `1.64` (`1.6398`) |
| Expectancy | `+40.42 USDT` per closed position |
| Maximum drawdown | `724.38 USDT` (`6.60%`) |
| Sharpe / Sortino ratio | `0.64` / `1.12` |

### Annual breakdown (by position open year)

| Year | Closed positions | Win rate | Net realized PnL (USDT) |
| --- | --- | --- | --- |
| 2024 | 12 (7W / 5L) | 58.3% | `+825.39` |
| 2025 | 14 (6W / 8L) | 42.9% | `+225.54` |

## Limitations & caveats

- **Sample size:** 26 trades over 2 years is selective by design (only sustained BB-inside-KC squeezes followed by linear-regression-confirmed upside expansion), which keeps drawdown low (`6.60%`) and commissions modest (`277.44 USDT`) but limits statistical confidence.
- **Execution assumptions:** Backtested with zero simulated slippage and `0.10%` flat fees on 4-hour OHLC path execution; live execution on market breakouts will experience spread and slippage during fast expansion bars.
- **Long-only bias:** Because it runs on a spot cash account, it sits flat during sustained downtrends rather than shorting downward squeeze releases.
