# Keltner Compression Breakout

An original, long-only BTC/USDT strategy for one-minute provider candles. It waits for a narrow Keltner channel, then requires an upper-band cross and two independent momentum checks before entering.

## Signal and risk rules

The middle band is an EMA(20). ATR(14) uses Wilder smoothing. A compression means the full Keltner channel width, 3 x ATR(14), is at most 0.8% of the EMA(20). A valid compression remains eligible for a breakout for the next 20 closed candles.

An entry requires all three conditions on a completed candle:

- The close crosses from at or below the previous upper band to above the current upper band.
- Ten-candle ROC is at least 0.3%.
- Fourteen-candle CMO is at least 20.

The strategy exits when a completed candle closes at or below its ratcheting 2.5 ATR trailing stop, or closes below EMA(20) while CMO is non-positive. Orders are market orders and bar revisions are ignored.

Sizing is limited by both a 0.5% equity risk budget at the ATR stop distance (including estimated entry and exit fees) and 20% of marked equity in notional exposure. Actual fill commissions are used when denominated in the quote or base currency; base fees are converted at fill price. Other fee currencies use the configured 0.1% estimate. A peak-to-trough marked-equity drawdown of 8% halts new entries and requests a market exit. The strategy starts idle if a position already exists because it does not reconstruct an entry basis it did not observe.

These are bar-close checks followed by market orders. Gaps, delayed fills, and fees above the estimate can make realized losses exceed the thresholds.

## Dataset and assumptions

The reproducible dataset is created by the repository TestData generator: 5,000 one-minute SIM/BTCUSDT bars, a 50,000 USDT starting price, and seed 7 (the generator default). Its instrument specifies 0.1% maker and taker fees. The backtest starts with 10,000 USDT and uses the Engine ohlcPath fill mode. The catalog contains the full generated window; no additional date filter is applied.

## Build and run

Run these commands from the repository root:

    dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
    dotnet build examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/CommunityStrategy.csproj -c Release -o ./plugins/chunjiedewojueduibuwu-keltner-compression-breakout
    dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/chunjiedewojueduibuwu-keltner-compression-breakout/backtest.json

The Engine report is written to `reports/chunjiedewojueduibuwu-keltner-compression-breakout-001/result.json` and is copied into this directory unchanged as [`result.json`](result.json).

## Backtest results

Produced directly from the unedited engine output in [`result.json`](result.json) on BYTEX Engine `1.0.1` (`9a6856b`, `runId: chunjiedewojueduibuwu-keltner-compression-breakout-001`, `2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, 5,000 bars):

- Dataset: deterministic generated `SIM/BTCUSDT`, 5,000 one-minute bars, seed 7 (0.10% maker/taker fees).
- Orders / positions: 62 orders (62 fills), 31 closed positions (0 open), 6 winners / 25 losers (19.4% win rate), average duration 23m 35s.
- Starting / ending USDT balance: `10,000.00` USDT → `9,884.05242173` USDT.
- Total / realized P&L: `-115.94757827` USDT (`-1.16%`, `unrealized: 0.00`), total fees: `123.32637728` USDT.
- Maximum drawdown: `115.97938642` USDT (`1.16%`).
- Profit factor / expectancy: `0.25` / `-3.74` USDT (`sharpe: -22.57`, `sortino: -13.56`).

Note: On a 5,000-bar synthetic random walk with 0.10% taker fees per side, fees (`123.33` USDT) exceed the gross price edge (`+7.38` USDT before fees). This run is a reproducible end-to-end execution demonstration on synthetic data rather than evidence of live profitability.
