# Perpetual Funding-Regime Carry & Exhaustion Strategy (`xh1994-funding-regime-carry`)

## Trading Idea

Perpetual swap funding rates measure derivatives leverage crowding relative to spot. When 8-hour funding stays persistently elevated in one direction while price momentum stalls across its short-term exponential moving average near macro equilibrium, crowded leveraged positions face both ongoing 8-hour funding bleed and deleveraging mean reversion — though crowded trends can also stage brief bull-flag or bear-flag shakeouts before extending into blow-off or cascade continuations.

This bidirectional C# perpetual strategy trades `bx-market:v2/SIM/BTCUSDT-PERP` on an `AccountType.Margin` venue (`defaultLeverage: 2.0`, `OmsType.Netting`, `probSlippage: 0.20`). It subscribes simultaneously to 1-hour `Bar`s (`SubscribeBars`) and 8-hour `FundingRateUpdate`s (`SubscribeFundingRates`), entering via native `OrderFactory.BracketOrder` (`StopMarket` protective stop + post-only `Limit` target evaluated along intrabar OHLC paths) and ratcheting a Chandelier ATR trailing stop via `ModifyOrder` so surviving positions **collect net positive funding carry** while capturing crowding unwinds.

## Market & Input Data

- **Instrument**: `bx-market:v2/SIM/BTCUSDT-PERP` (`CryptoPerpetual` / `InstrumentClass.Swap`, linear `USDT`-settled, tick size `0.1 USDT`, lot step `0.001 BTC`, minimum order quantity `0.005 BTC`, `MarginInit = 0.05`, `MarginMaint = 0.025`, maker fee `0.02%` / `0.0002`, taker fee `0.05%` / `0.0005`).
- **Evaluation Window**: `2025-01-01T01:00:00Z` to `2025-03-02T00:00:00.0000010Z` (60 UTC days).
- **Input Streams**:
  - `bars`: `1,440` 1-hour last-price bars (`bx-candle:v2/SIM/BTCUSDT-PERP/hour/1/last/provider`).
  - `funding`: `180` 8-hourly `FundingRateUpdate` settlements (`08:00`, `16:00`, `00:00 UTC`, `1,620` total dispatched elements).
- **Venue Configuration**: `SIM` (`AccountType.Margin`, `baseCurrency: "USDT"`, `defaultLeverage: 2.0`, `liquidate: true`, `barExecution: "ohlcPath"`, `probFillOnLimit: 1.0`, `probSlippage: 0.20`, `fillModelSeed: 42`, starting balance `50,000.00 USDT`).

## Entry, Exit, Sizing & Risk Rules

1. **Bidirectional Crowding, Macro Equilibrium & Trend-Regime Entry**:
   - **Short Carry (`SHORT_FUNDING_CARRY`)**: Latest 8h funding rate `>= +0.00042` (`+4.2 bps / 8h`), rolling 6-settlement (`48h`) mean funding `>= +0.00030`, `Close < EMA(12)`, `EMA(12) >= EMA(48) - 1.2 * ATR(14)` (`macroEquilibriumBufferAtr: 1.2`), and either `ADX(14) <= 40.0` or `-DI >= +DI` (avoids fading runaway breakouts against directional momentum). Shorts receive positive funding settlements from longs.
   - **Long Carry (`LONG_FUNDING_CARRY`)**: Latest 8h funding rate `<= -0.00035` (`-3.5 bps / 8h`), rolling 6-settlement mean funding `<= -0.00024`, `Close > EMA(12)`, `EMA(12) <= EMA(48) + 1.2 * ATR(14)`, and either `ADX(14) <= 40.0` or `+DI >= -DI`. Longs receive negative-rate funding settlements from shorts.
2. **ATR Volatility-Targeted Position Sizing**:
   - Risks `1.0%` (`riskPerTradeFraction: 0.010`) of current margin account equity (`cashBalance + unrealizedPnl`) across an initial stop distance of `2.2 * ATR(14)`:
     `qty = floor(min(equity * 0.010 / (2.2 * ATR), equity * 1.25 / entryPrice) / 0.001) * 0.001`.
   - Capping notional exposure at `1.25x` equity (`maxNotionalLeverage: 1.25`) keeps margin utilization well inside the `2.0x` venue leverage and `2.5%` maintenance margin (`0` liquidations).
3. **Native OCO Bracket Execution, Chandelier `ModifyOrder` Trail & Risk Controls**:
   - **Bracket Entry & Intrabar Protection**: Submits `OrderFactory.BracketOrder` (`SubmitOrderList`) pairing the market entry with linked `reduceOnly` `StopMarket` (`2.2 * ATR`, `CARRY_ATR_STOP`) and post-only `Limit` take-profit (`3.8 * ATR`, `CARRY_MAKER_TP`) legs (`0` rejected orders across the run).
   - **Chandelier Trailing Stop**: Once favorable intrabar excursion reaches `1.5 * ATR` (`trailActivateAtr`), arms a Chandelier stop trailing `1.8 * ATR` (`trailDistanceAtr`) behind the best intrabar extreme and updates the resting `StopMarket` trigger price on the simulated exchange via `ModifyOrder`.
   - **Carry Reversal & Time Exit**: Cancels linked orders and flattens if funding flips against the carry side (`<= -0.5 bps` with `Close > EMA(12)` for shorts; `>= +2.0 bps` with `Close < EMA(12)` for longs) or after `72` 1-hour bars (`3` days).
   - **Loss Cooldown & Portfolio Drawdown Guard**: Enforces a `6`-bar cooldown via `OnPositionClosed` whenever realized PnL is negative (`e.RealizedPnl.Amount < 0m`) and permanently halts/flattens if account equity draws down `12%` from peak (`maxDrawdownFraction: 0.12`).

## Reproduce the Run

Tested against Bytex Engine `v1.0.1` (commit `0cc833d`). Run all commands from the **repository root**:

### 1. Build the strategy plugin assembly

```sh
dotnet build examples/community/xh1994-funding-regime-carry/Xh1994.FundingRegimeCarry.csproj -c Release -o ./plugins/xh1994-funding-regime-carry
```

### 2. Generate the deterministic 60-day perpetual bars & funding catalog

`Program.cs` uses a platform-independent integer SplitMix64 9-state Markov regime generator (`seed = 20261224`, `bars = 1440`) including bull-flag/bear-flag shakeout traps and blow-off/cascade continuations, validating the archive with `MarketArchive.Check()`:

```sh
dotnet run --project examples/community/xh1994-funding-regime-carry/Xh1994.FundingRegimeCarry.csproj -c Release -- write-catalog ./catalog-funding-carry 1440 20261224
```

### 3. Run the backtest via `Bytex.Cli`

```sh
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/xh1994-funding-regime-carry/backtest.json --output ./reports
```

The engine writes `./reports/xh1994-funding-regime-carry/result.json`, matching the checked-in `result.json` (excluding wall-clock `runStarted`/`runFinished`/`elapsedSeconds` metadata).

## Key Figures to Verify (`result.json`)

| Metric | Value | Unit / Notes |
| --- | --- | --- |
| Dispatched iterations | `1,620` | `1,440` 1h bars + `180` 8h funding updates |
| Simulation capabilities applied | `funding` | `34` funding settlements applied, `0` liquidations |
| Net funding carry collected | `+554.41960521` | `USDT` across `34` active funding intervals |
| Total orders / fills | `67` orders / `44` fills | `44` filled (`9` Maker TP, `35` Taker), `23` OCO-canceled, `0` rejected |
| Closed positions | `22` (`0` open) | `17` short, `5` long; `11` winners, `11` losers (`50.0%` win rate); exits: `12` stop, `9` limit, `1` market |
| Starting balance | `50,000.00` | `USDT` |
| Final account balance | `53,907.96774487` | `USDT` |
| Net realized PnL | `+3,907.96774487` (`+7.8159%`) | `USDT` (including funding carry, after fees & slippage) |
| Total commissions paid | `740.28026034` | `USDT` |
| Maximum drawdown | `1,639.39144755` (`3.0989%`) | `USDT` |
| Sharpe / Sortino / Profit factor | `2.83` / `5.85` / `1.6861` | Expectancy `+152.4340 USDT` per position |
