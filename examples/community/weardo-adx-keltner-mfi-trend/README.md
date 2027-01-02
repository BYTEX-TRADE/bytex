# ADX-Gated Keltner Breakout with MFI Accumulation Filter

An original version 2.0 BYTEX strategy document that combines four built-in engine indicators (`ind.keltner`, `ind.adx`, `ind.mfi`, `ind.atr`) to filter channel breakouts by trend strength and volume-weighted money flow, paired with dynamic ATR stop placement, 1R breakeven trailing, a 2.5R profit target, and a 180-bar time stop.

## Trading Idea

Standard channel breakouts generate whipsaws in low-directional chop and late entries at volume exhaustion. This strategy requires three independent conditions to align on a confirmed bar close before entering long:

1. **Breakout trigger (`ind.keltner`, `cond.cross`)**: Bar close crosses above the Keltner Channel upper band (`period = 20`, `k = 1.5`, `atrPeriod = 14`).
2. **Directional regime filter (`ind.adx`, `cond.compare`)**: `ADX(14) > 18`, filtering out flat, non-trending ranges.
3. **Volume-weighted flow window (`ind.mfi`, `cond.compare`)**: `50 < MFI(14) < 82`, requiring positive buying pressure while rejecting late blow-off exhaustion.

## Position Sizing and Risk Management

- **Market & timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Position sizing (`act.order`)**: Long market entry, flat-only (`onlyWhenFlat: true`), `riskPercent = 1%` of equity per trade sized against the Keltner lower-band stop distance.
- **Protective exit (`risk.exit`)**:
  - Stop anchored to `kc:lower` with an additional `0.5 * ATR(14)` buffer.
  - Take-profit target at `2.5R`.
  - Trailing stop moves to breakeven (`0R`) once unrealized profit reaches `1R`.
  - Time stop closes stagnant positions after `180` bars (3 hours).

## Reproducing the Reported Figures

Tested on engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e` (BYTEX `1.0.3`, .NET 10 SDK) using the repository's deterministic synthetic bar generator (`Bytex.Examples` `write-sample-catalog`, default seed `42`, starting price `50000`, `10000` 1-minute `SIM/BTCUSDT` bars). No external or licensed dataset is required.

From the repository root:

```sh
# 1. Generate the deterministic 10,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10000

# 2. Validate the strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/weardo-adx-keltner-mfi-trend/strategy.json \
  --catalog ./catalog

# 3. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/weardo-adx-keltner-mfi-trend/backtest.json \
  --output ./reports
```

The Engine writes `reports/weardo-adx-keltner-mfi-trend/result.json`. Running step 3 twice produces identical fills, balances, fees, and drawdown (only wall-clock run timestamps differ).

## Reported Figures (`result.json`)

- **Period**: `2025-01-01T00:01:00Z` to `2025-01-07T22:40:00Z` (`10,000` bars)
- **Starting balances**: `1,000,000.00 USDT`, `10.00 BTC` (cash account, `SIM` venue)
- **Total orders**: `123`
- **Positions**: `34` (`34` closed, `0` open; `26` winners, `8` losers; win rate `76.5%`)
- **Final USDT balance**: `1,145,855.09313487 USDT`
- **Final BTC balance**: `10.00 BTC`
- **Realized PnL**: `+145,855.09313487 USDT` (`+14.59%`, net of `70,396.45397395 USDT` commissions)
- **Max drawdown**: `19,636.15785416 USDT` (`1.93%`)
- **Profit factor**: `4.82`
- **Expectancy**: `4,289.86 USDT` per closed position

*Note: Figures above are from synthetic random-walk sample bars (`TestData.RandomWalkBars`) to ensure zero-dependency deterministic reproducibility, and are not a claim of live trading profitability.*
