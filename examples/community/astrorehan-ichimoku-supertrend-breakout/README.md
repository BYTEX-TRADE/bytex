# Ichimoku Supertrend Breakout (`ETHUSDT` 1h)

Long-only spot trend-continuation strategy for `BINANCE` `ETHUSDT` on 1-hour bars. It combines a crypto-scaled Ichimoku Cloud (`20/60/120`), Supertrend (`20 x 4.0`), and ADX directional filter (`ADX >= 20`, `+DI > -DI`) with a 96-hour Donchian channel breakout trigger, ATR risk-based sizing, an uncapped ATR trailing stop, and a Supertrend trend-reversal exit.

## Trading idea

Hourly spot crypto trends spend long stretches in bear markets or sideways chop punctuated by multi-day directional expansions. Rather than fading short-term moves or capping winners at a fixed target, this strategy stays flat until multi-day trend structure aligns across three independent lenses (Ichimoku Cloud, Supertrend, and ADX), enters on a confirmed 4-day breakout, sizes every trade by ATR stop distance with an allocation ceiling, and lets winners run until either the ATR trailing stop or a Supertrend reversal ends the trend.

## Market and timeframe

- **Venue and instrument:** `BINANCE` spot `ETHUSDT` (`bx-market:v2/BINANCE/ETHUSDT`)
- **Candle series:** 1-hour last-trade bars (`bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider`)
- **Test window:** `2025-01-01T00:00:00Z` to `2025-12-31T23:00:00Z` (`8,760` bars, full year 2025)
- **Account and execution assumptions:** `10,000.00 USDT` starting balance, cash spot account, netting OMS, flat `0.10%` (`0.001`) fee per fill (`feeModel: percent`), `barExecution: ohlcPath`, `fillModelSeed: 42`

## Strategy logic

The v2 strategy document (`strategy.json`) runs as a two-phase state machine evaluated at each 1-hour bar close:

### Phase 1: `scan` (Regime alignment and breakout entry)

All of the following must hold on the same bar close to submit a market buy (`onlyWhenFlat: true`):

1. **Breakout trigger:** `bars:close > donchian(96, excludeCurrent=true):upper` (4-day high breakout).
2. **Ichimoku Cloud regime (`20/60/120`):** `bars:close > ichimoku:cloudTop` and bullish future cloud (`ichimoku:spanAAhead > ichimoku:spanBAhead`).
3. **Supertrend filter (`20 x 4.0`):** `supertrend:direction > 0`.
4. **Directional trend strength (`ADX 14`):** `adx:value >= 20` and `adx:plusDi > adx:minusDi`.
5. **Risk guards clear:** `risk.cooldown` (`12` hours after any losing position closes) and `risk.dailyLoss` (UTC daily realized loss under `4.0%` of free quote balance) both report `ok`.

When `buy:filled` fires, the strategy transitions from `scan` to `manage`.

### Phase 2: `manage` (Protection, trailing, and trend-reversal exit)

1. **Initial stop:** `risk.exit` places a reduce-only stop-market order `4.5 x ATR(20)` below the entry fill price.
2. **No fixed take-profit target:** `target.unit` is `none`, leaving upside uncapped and avoiding simultaneous resting stop/target intra-bar ordering ambiguity.
3. **ATR trailing stop:** Once unrealized profit reaches `+1.5R`, `risk.exit` trails the stop at `4.5 x ATR(20)` behind bar closes, only tightening.
4. **Structural reversal exit:** If `supertrend:direction < 0` on a bar close, `act.close` flattens the position immediately and `risk.exit` cancels the resting stop.

When `protect:closed` fires, the strategy transitions back to `scan`.

## Position sizing and risk rules

- **Sizing mode:** `riskPercent` risking `2.0%` of free quote balance across the dynamic stop distance (`bars:close - 4.5 x ATR(20)` computed via `ind.math`), capped at `maxPercentOfBalance: 80%`.
- **Post-loss cooldown:** `12` hours (`risk.cooldown`, `afterAnyClose: false`).
- **Daily loss circuit breaker:** `4.0%` of free quote balance per UTC day (`risk.dailyLoss`, `unit: percentOfBalance`).
- **Spot long-only:** No leverage and no short entries.

## Reproduce the run

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Working directory:** repository root

### 1. Download archived Binance Vision klines (ETHUSDT 1h, full year 2025)

```sh
mkdir -p ./data/ethusdt-1h-2025
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  curl -fsSL -o "./data/ethusdt-1h-2025/ETHUSDT-1h-2025-${m}.zip" \
    "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/1h/ETHUSDT-1h-2025-${m}.zip"
  unzip -qo "./data/ethusdt-1h-2025/ETHUSDT-1h-2025-${m}.zip" -d ./data/ethusdt-1h-2025
done
cat ./data/ethusdt-1h-2025/ETHUSDT-1h-2025-*.csv > ./data/ethusdt-1h-2025/ethusdt-1h-2025.csv
```

Verify archive and combined CSV checksums (`sha256sum ./data/ethusdt-1h-2025/ETHUSDT-1h-2025-*.zip ./data/ethusdt-1h-2025/ethusdt-1h-2025.csv`):

| File | SHA-256 |
| --- | --- |
| `ETHUSDT-1h-2025-01.zip` | `f7350a6f3b51de466a0db52ba890cf296d4faeb6e84811b9606f87ad39ccf3ec` |
| `ETHUSDT-1h-2025-02.zip` | `40c2f73850422d47ca7d044959cecc39ff3416f6e3c88f30636da4a01a0b6e31` |
| `ETHUSDT-1h-2025-03.zip` | `dc32ecad498d19f8663633196ec84cbd480595c89aa1ae6062c0fa0b8d9bd11d` |
| `ETHUSDT-1h-2025-04.zip` | `73f39799fae1ba4ef291c6785b934a6c817426ef8ef60e1bdf42078efd27893d` |
| `ETHUSDT-1h-2025-05.zip` | `720a319face496acff79d8e6279b9b03f31495097d555c74daa076cd66421bee` |
| `ETHUSDT-1h-2025-06.zip` | `780788805b48a094886590d939ef45372db2ee053aa5d464f8e135121df2b8eb` |
| `ETHUSDT-1h-2025-07.zip` | `d5c4c2482004a49b479ff5bfbdb885b25035ace24e5f95edd8057507718df366` |
| `ETHUSDT-1h-2025-08.zip` | `1ebdd24f8e1df5369518b721fdb0bfaaca9892ae71499b82783194573f804cad` |
| `ETHUSDT-1h-2025-09.zip` | `f83ffff284b408574a4571e83fabc5c641e20edc71818912541cc38ec7e1be43` |
| `ETHUSDT-1h-2025-10.zip` | `f3668059619d772ae8f7167d82666dcc6e2f88f17e6fd66a4a8098c9cd8ba042` |
| `ETHUSDT-1h-2025-11.zip` | `3c0171cdd5eef1ece36c818ace3a07cc48e331cb9d991488a8db917bc496b78d` |
| `ETHUSDT-1h-2025-12.zip` | `7a7a35ce7b9be9bafa0a00c47370acc57a48329a3289c21cb19f1185f6430fdb` |
| `ethusdt-1h-2025.csv` (concatenated) | `9b58bf42ca3bd9919c69906580f040eb81544998e308bb64c41a0c1f175e9f2b` |

### 2. Build the local catalog

Write the spot instrument definition (`./data/ethusdt-binance.json`):

```sh
cat << 'EOF' > ./data/ethusdt-binance.json
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/ETHUSDT",
  "rawSymbol": "ETHUSDT",
  "assetClass": "Crypto",
  "instrumentClass": "Spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "ETH",
  "settlementCurrency": "USDT",
  "isInverse": false,
  "pricePrecision": 2,
  "sizePrecision": 4,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.0001",
  "multiplier": "1",
  "lotSize": "0.0001",
  "minQuantity": "0.0001",
  "minNotional": "5.00 USDT",
  "marginInit": 0,
  "marginMaint": 0,
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
EOF
```

Add the instrument, import the 8,760 hourly bars (Binance Vision 2025 klines use microsecond timestamps), and verify catalog integrity:

```sh
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog \
  --file ./data/ethusdt-binance.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./data/ethusdt-1h-2025/ethusdt-1h-2025.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider \
  --timestamp-format unix_us \
  --no-header \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

dotnet run --project src/Bytex.Cli -- catalog check --path ./catalog
```

### 3. Validate the strategy document

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/astrorehan-ichimoku-supertrend-breakout/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/astrorehan-ichimoku-supertrend-breakout/strategy.json \
  --catalog ./catalog
```

Both commands exit `0` with `0` errors and `0` warnings.

### 4. Run the backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/astrorehan-ichimoku-supertrend-breakout/backtest.json \
  --output ./reports
```

This writes `./reports/astrorehan-ichimoku-supertrend-breakout/result.json`.

## Summary figures

All figures below match `result.json` exactly (`runId`: `astrorehan-ichimoku-supertrend-breakout`):

| Metric | Value | Units / Currency |
| --- | --- | --- |
| Bars processed (`iterations`) | `8,760` | 1h bars |
| Total orders (`totalOrders`) | `80` | orders |
| Total fills (`fills.csv`) | `60` | fills (30 entries + 30 exits) |
| Positions (`totalPositions` / `closedPositions` / `openPositions`) | `30` / `30` / `0` | long positions |
| Starting balance | `10,000.00` | USDT |
| Final account value (`endingBalance`) | `11,785.16263805` (`11,785.16`) | USDT |
| Final ETH balance | `0.0000` | ETH |
| Net realized PnL (`realizedPnl` / `totalPnl`) | `+1,785.16263805` (`+1,785.16`) | USDT |
| Unrealized PnL (`unrealizedPnl`) | `0.00` | USDT |
| Total return (`returnPercent`) | `+17.851626%` (`+17.85%`) | % |
| Total commissions (`totalCommissions`) | `310.14378595` (`310.14`) | USDT |
| Maximum drawdown (`maxDrawdown` / `maxDrawdownPercent`) | `1,412.51425101` (`13.988431%`) | USDT / % |
| Sharpe ratio (`sharpeRatio`) | `0.853976` (`0.85`) | annualized |
| Sortino ratio (`sortinoRatio`) | `1.724595` (`1.72`) | annualized |
| Profit factor (`profitFactor`) | `1.661250` (`1.66`) | ratio |
| Expectancy (`expectancy`) | `+59.505421` (`+59.51`) | USDT / trade |
| Win rate (`winRate`) | `30.0%` (`9` winners / `21` losers) | % |
| Average winner / loser | `+498.32` / `-128.56` | USDT |
| Largest winner / loser | `+1,266.68` / `-206.55` | USDT |
| Average trade duration | `234,720` s (`65.20` h / `2.72` d) | seconds / hours / days |

### Determinism and bar-order invariance

- Rerunning the configuration produces bit-for-bit identical `result.json` output (excluding wall-clock `runStarted`, `runFinished`, and `elapsedSeconds`).
- Running with `barExecution` set to `ohlcPath`, `highFirst`, and `lowFirst` produces identical balances, trades, fees, drawdown, Sharpe, Sortino, and equity curves (`endingBalance = 11785.16263805 USDT` in all three modes), confirming zero intra-bar OHLC ordering sensitivity.
