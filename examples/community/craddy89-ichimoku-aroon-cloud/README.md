# Ichimoku Cloud Breakout with Aroon Filter

A long-only spot trend-following strategy in BYTEX strategy document format v2 for `BINANCE` `BTCUSDT` 4h candles. It combines textbook Ichimoku Kumo breakouts (`9 / 26 / 52`) with an Aroon oscillator regime filter (`25`), post-loss cooldown, and an ATR-based initial stop and trailing exit (`14`).

## Trading idea

Standard cloud breakouts frequently whip in ranging or choppy downturns. This strategy requires three independent conditions to align before entering on bar close:

1. **Structural breakout:** `close` crosses above the Ichimoku cloud top (`cloudTop`).
2. **Short-term momentum alignment:** Tenkan-sen (`conversion`, 9) is above Kijun-sen (`base`, 26).
3. **Directional regime filter:** Aroon oscillator (`up - down`, period 25) is strictly greater than `20`.

After a losing trade, `risk.cooldown` blocks new entries for `6` bars (24 hours on 4h). All exits are managed by `risk.exit`:

- **Initial stop:** `2.5 × ATR(14)` below the entry fill price.
- **Target:** none (`unit: none`) so sustained trends can run.
- **Trailing stop:** enabled after `1.0 × R` in profit, trailing `3.0 × ATR(14)` behind the bar close (never loosens).
- **Position sizing:** `50%` of available USDT balance per trade, `onlyWhenFlat: true`.
- **Phases:** `entry` transitions to `manage` on `buy:filled` and back to `entry` on `protect:closed`.

No parameters were tuned or optimized on this dataset; all indicator periods are standard textbook defaults.

## Market data

- **Engine commit:** `9a6856b11a0cf7aad80eb03e0866953200437563`
- **Primary dataset:** Binance public Spot klines, `BTCUSDT`, `4h`, `2025-01-01T00:00:00Z` to `2026-11-30T20:00:00Z` (`4,194` candles)
- **Primary CSV SHA-256:** `8b6dc14c8a24b10eb6a12d48b9af9c00bbaea3a2e2c9b0c6191f3a7c178468ff`
- **Cross-asset check (zero parameter changes):** Binance public Spot klines, `ETHUSDT`, `4h`, same window (`4,194` candles)
- **ETHUSDT CSV SHA-256:** `a3adfa6f3bc07dcf42b72fecc5e76fd27cbe3d1b08f4c97ed150520df18132e8`

### Fetch data

```bash
python3 - <<'EOF'
import csv, json, time, urllib.request
from datetime import datetime, timezone

def fetch(symbol, out_path):
    start_ms = int(datetime(2025, 1, 1, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
    end_ms = int(datetime(2026, 12, 1, 0, 0, tzinfo=timezone.utc).timestamp() * 1000)
    rows, cur = [], start_ms
    while cur < end_ms:
        url = f"https://api.binance.com/api/v3/klines?symbol={symbol}&interval=4h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
        data = json.loads(urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"}), timeout=20).read().decode("utf-8"))
        if not data:
            break
        for k in data:
            ts_iso = datetime.fromtimestamp(int(k[0]) / 1000.0, tz=timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
            rows.append([ts_iso, k[1], k[2], k[3], k[4], k[5]])
        cur = int(data[-1][0]) + 4 * 3600 * 1000
        time.sleep(0.15)
    with open(out_path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)

fetch("BTCUSDT", "./btcusdt_4h_2025_2026.csv")
fetch("ETHUSDT", "./ethusdt_4h_2025_2026.csv")
EOF
```

### Build catalog, validate, and reproduce

From the repository root:

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file ./btcusdt_4h_2025_2026.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format iso

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/craddy89-ichimoku-aroon-cloud/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/craddy89-ichimoku-aroon-cloud/backtest.json \
  --output ./reports
```

## Results

Both assets experienced severe drawdowns across Jan 2025 to Nov 2026. The strategy stayed positive net of Binance spot commissions on both without changing a single parameter.

| Market (4h, Jan 2025 - Nov 2026) | Buy & Hold | Ending USDT (from 100,000) | Net Return | Commissions (USDT) | Max Drawdown | Orders / Closed Positions | Win Rate | Sharpe | Profit Factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT** (`result.json`) | `-36.47%` | `100,797.75474124` | `+0.80%` | `3,649.73856616` | `15,038.30082760` (`13.95%`) | `74 / 37` | `43.2%` (16W / 21L) | `0.08` | `1.02` |
| **ETHUSDT** (unseen, identical params) | `-50.36%` | `109,069.17582176` | `+9.07%` | `4,054.87874624` | `22,053.64351946` (`22.05%`) | `80 / 40` | `30.0%` (12W / 28L) | `0.28` | `1.15` |

Key BTCUSDT trade statistics from `result.json`:

- Average winner: `+2,116.95 USDT` vs. average loser: `-1,574.93 USDT`
- Largest winner: `+8,866.93 USDT` vs. largest loser: `-2,992.14 USDT`
- Average holding duration: `4d 23h 40m` (`430,832.4s`)
- Faulted strategies: `0`

## Parameters

| Parameter | Default | Description |
| --- | ---: | --- |
| `conversion` | `9` | Ichimoku Tenkan-sen period |
| `base` | `26` | Ichimoku Kijun-sen period |
| `spanB` | `52` | Ichimoku Senkou Span B period |
| `aroonPeriod` | `25` | Aroon oscillator lookback period |
| `atrPeriod` | `14` | ATR period for stop and trailing distance |
| `stopAtr` | `2.5` | Initial stop distance in ATR multiples |
| `trailAtr` | `3.0` | Trailing stop distance in ATR multiples (activates at `1.0R`) |
| `sizePct` | `50` | Percentage of available USDT balance per entry |

## Determinism check

Running the backtest twice produced identical `totalOrders` (`74`), `totalPositions` (`37`), `endingBalance` (`100797.75474124`), `realizedPnl` (`797.75474124`), `totalCommissions` (`3649.73856616`), and `maxDrawdown` (`15038.30082760`).
