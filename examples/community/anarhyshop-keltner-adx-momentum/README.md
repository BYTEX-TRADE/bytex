# ADX-Filtered Keltner Channel Momentum Breakout

An original JSON v2 strategy document combining volatility breakout (`ind.keltner`), trend-strength regime filtering (`ind.adx`), bounded momentum confirmation (`ind.rsi`), and post-exit cooldown (`risk.cooldown`).

## Trading Idea

Breakout strategies on 1-minute crypto bars suffer heavily from whipsaw fees during sideways ranges. This strategy addresses that with four explicit gates:

1. **Market & timeframe:** `bx-market:v2/SIM/BTCUSDT` on 1-minute last-price candles (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`), evaluated on bar close.
2. **Entry conditions (all must hold while flat):**
   - Close crosses above the Keltner Channel upper band (`kcPeriod = 20`, `kcMultiplier = 1.5`, `atrPeriod = 10`).
   - Trend strength is active: `ADX(14) > 20` (`adxMin`).
   - Momentum is bullish without chasing parabolic exhaustion: `52 < RSI(14) < 80` (`rsiLow` / `rsiHigh`).
   - Post-close cooldown has elapsed: at least `15` bars since the previous position closed (`cooldownBars`).
3. **Exit condition (while open):**
   - Close crosses below the Keltner Channel middle line (`kc:middle`), closing the open position at market (`act.close`).
4. **Position sizing & risk rules:**
   - Fixed `0.25 BTC` market order (`act.order`) per entry.
   - Single-position discipline enforced via `data.position` + `cond.not` (`isFlat`) and `risk.cooldown` (`afterAnyClose: true`).

## Reproduce the Run

Tested on **BYTEX** (`main` checkout, .NET SDK `10.0.405`, Windows 11 Pro).

1. **Generate the deterministic 5,000-bar synthetic catalog** using the repository's built-in sample generator (`TestData.RandomWalkBars`, 5,000 minute bars from `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

2. **Validate the strategy document** against the engine schema and local catalog:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/anarhyshop-keltner-adx-momentum/strategy.json --catalog ./catalog
```

Expected output:

```text
ADX-Filtered Keltner Channel Momentum Breakout: valid (0 warnings)
```

3. **Run the backtest:**

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/anarhyshop-keltner-adx-momentum/backtest.json --output ./reports
```

The Engine writes `reports/anarhyshop-keltner-adx-momentum/result.json`, which matches `result.json` in this directory.

## Verified Backtest Figures

Starting balances: `1,000,000.00 USDT` and `10.00 BTC` (`SIM`, cash netting account, default simulated taker fees).

| Metric | Value | Units |
| --- | ---: | --- |
| Bars processed | `5,000` | 1m candles |
| Total orders | `76` | orders |
| Positions opened / closed | `38` / `38` (`0` open) | positions |
| Win rate | `18.4` | % (`7` winners / `31` losers) |
| Final USDT balance | `999,147.38565584` | USDT |
| Realized PnL | `-852.61434416` (`-0.09%`) | USDT |
| Total commissions | `1,021.4475423` | USDT |
| Maximum drawdown | `904.01501297` (`0.09%`) | USDT |
| Final BTC balance | `10.00` | BTC |

Compared to the unfiltered `backtest-ema-cross` baseline on the same 5,000-bar dataset (`178` orders, `4,544.11 USDT` fees, `3,103.48 USDT` max drawdown), the ADX + RSI + cooldown filters reduce trading fees by ~77.5% and maximum drawdown by ~70.9% while preserving full determinism.
