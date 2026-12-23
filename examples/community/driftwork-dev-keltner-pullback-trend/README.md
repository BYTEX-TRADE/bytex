# Keltner Pullback Trend (`OKX` `ETH-USDT`, 4h)

Long-only, regime-gated pullback trend strategy for spot `OKX` `ETH-USDT` on 4-hour bars, implemented as a standalone compiled C# plugin (`IPlugin` + `Strategy<KeltnerPullbackTrendConfig>`) using pure `decimal` arithmetic throughout.

## Trading idea

Chasing breakouts after extended candles increases stop-out risk, whereas buying pullbacks indiscriminately catches falling knives. `KeltnerPullbackTrend` separates macro trend regime identification from pullback-and-reclaim timing:

1. **Macro trend regime gate:** Requires all four directional conditions to agree before arming a pullback:
   - `EMA(21) > EMA(89)` and `close > EMA(89)`,
   - `Supertrend(10, 3.0)` direction is bullish (`Direction == 1`),
   - `ADX(14) >= 18` with `+DI > -DI`.
2. **Pullback arming & reclaim trigger:**
   - Arms (`_pullbackArmed = true`) when the bar touches or dips to the `KeltnerChannel(20, 1.5, ATR 14)` middle band or `RSI(14) <= 50` while the macro uptrend remains intact.
   - Enters long on bar close when price reclaims above both the Keltner middle band and the previous bar high (`close > kc.Middle && close > prevHigh`), with `50 <= RSI(14) <= 72` (avoiding exhausted spikes), `MFI(14) >= 42` volume-weighted flow confirmation, and the 3-bar post-loss cooldown clear.
3. **Volatility-targeted sizing (`decimal`):**
   - Risks `1.5%` of free `USDT` balance across an initial stop distance of `2.5 × ATR(14)`,
   - Capped at `65%` of free `USDT` balance (with a `0.2%` fee reserve), floored to `Instrument.SizeIncrement`, and checked against `MinQuantity` / `MinNotional`.
4. **Two-stage trailing stop & structural trend exit:**
   - Hard initial stop at `entryPrice - 2.5 × ATR(14)` (also checked intrabar against `bar.Low`),
   - Once unrealized gain reaches `+1.2 R`, trails `highestCloseSinceEntry - 2.2 × ATR(14)`, tightening to `1.5 × ATR(14)` above `+2.5 R`,
   - Exits immediately if `Supertrend(10, 3.0)` flips bearish or `EMA(21)` crosses below `EMA(89)`.

## Specification

| Parameter | Value |
| --- | --- |
| Market | `bx-market:v2/OKX/ETH-USDT` (spot) |
| Candle series | `bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider` (4-hour bars) |
| Window | `2024-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (4,386 bars) |
| Direction | Long only |
| Starting balance | `10,000 USDT` |
| Fill & fee model | `barExecution: ohlcPath`, `probFillOnLimit: 1.0`, `probSlippage: 0.0`, `fillModelSeed: 42`, flat `0.10%` fee (`percent`, `0.001`) |
| Engine commit | `a0e400c3438e29dd0839bca6b081491c097606b2` (`main`) |

## Reproduce the run

All commands below are run from the repository root. No API keys or exchange account are required (OKX's public `/api/v5/market/history-candles` endpoint is used).

### 1. Download the 2024–2025 OKX `ETH-USDT` 4-hour bars

```bash
node - << 'SCRIPT'
import fs from 'node:fs';
import crypto from 'node:crypto';

const startMs = Date.UTC(2024, 0, 1, 0, 0, 0);
const endMs   = Date.UTC(2026, 0, 1, 0, 0, 0);
const rows = new Map();
let cursor = endMs;

while (cursor > startMs) {
  const url = `https://www.okx.com/api/v5/market/history-candles?instId=ETH-USDT&bar=4H&after=${cursor}&limit=100`;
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
fs.writeFileSync('./okx_ethusdt_4h_2024_2025.csv', csv);
console.log('Bars:', sorted.length, 'SHA256:', crypto.createHash('sha256').update(csv).digest('hex'));
SCRIPT
```

Expected dataset verification:

- **Bars:** `4,386` (`2024-01-01T00:00:00.000Z` → `2025-12-31T20:00:00.000Z`)
- **CSV SHA-256:** `70ae7b1f7d759fdf5983ae74df39966c39098c4444e63ebcbc60f0a55153f78f`

### 2. Build the local catalog

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./okx_ethusdt_4h_2024_2025.csv \
  --kind bars \
  --instrument bx-market:v2/OKX/ETH-USDT \
  --candle-series bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Build the C# strategy plugin and run the backtest

```bash
dotnet build examples/community/driftwork-dev-keltner-pullback-trend/DriftworkKeltnerPullbackTrend.csproj -c Release -o ./plugins/driftwork-keltner
dotnet run --project src/Bytex.Cli -c Release -- \
  --plugins ./plugins/driftwork-keltner \
  backtest \
  --config examples/community/driftwork-dev-keltner-pullback-trend/backtest.json \
  --output ./reports
```

The engine writes `./reports/driftwork-dev-keltner-pullback-trend/result.json`, which matches the submitted `result.json` (deterministic across reruns, excluding wall-clock `runStarted` / `runFinished` / `elapsedSeconds`).

## Reported figures (`result.json`)

All currency amounts are in **USDT**.

| Metric | Value |
| --- | --- |
| Bars processed (`iterations`) | `4,386` |
| Total orders / fills | `42` orders / `42` fills |
| Positions | `21` closed, `0` open (`10` winners, `11` losers) |
| Win rate | `47.62%` |
| Starting balance | `10,000.00 USDT` |
| Ending balance | `14,255.29 USDT` (`14255.28958682`) |
| Net realized PnL | `+4,255.29 USDT` (`+42.55%`) |
| Total commissions | `170.76 USDT` (`170.76468062`) |
| Average winner / average loser | `+583.02 USDT` / `-143.17 USDT` |
| Largest winner / largest loser | `+1,382.49 USDT` / `-217.63 USDT` |
| Profit factor | `3.70` (`3.7020`) |
| Expectancy | `+202.63 USDT` per closed position |
| Maximum drawdown | `1,048.59 USDT` (`8.71%`) |
| Sharpe / Sortino ratio | `1.39` / `3.99` |

### Annual breakdown (by position open year)

| Year | Closed positions | Win rate | Net realized PnL (USDT) |
| --- | --- | --- | --- |
| 2024 | 11 (6W / 5L) | 54.5% | `+1,426.97` |
| 2025 | 10 (4W / 6L) | 40.0% | `+2,828.31` |

## Limitations & caveats

- **Sample size:** 21 closed trades over 2 years is selective because all four regime gates must align before a pullback arms; this keeps drawdown at `8.71%` and turnover low (`170.76 USDT` fees), though out-of-sample variance on a 21-trade sample remains meaningful.
- **Execution assumptions:** Backtested with zero simulated slippage and `0.10%` flat fees on 4-hour OHLC path execution; live market orders on bar close can incur spread and slippage during volatile moves.
- **Long-only exposure:** Running on a spot cash account avoids shorting costs and keeps the strategy flat during sustained ETH downtrends, missing downside moves.
