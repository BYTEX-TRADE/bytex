# Widening volatility trend continuation

## Idea

Go long only when the close crosses above EMA(12), EMA(12) is above EMA(36), the percentage gap between those EMAs has widened over the last three bars, and ATR(14) is at least 0.08% of the close. The strategy sits flat whenever any entry gate is false.

Unlike `ema-cross`, this entry is a close crossing above EMA(12) with widening-gap and minimum-volatility gates; it is not an EMA(12)/EMA(36) crossover entry.

## Market

The catalog uses a BTCUSDT spot instrument keyed as `BINANCE/BTCUSDT`. Its instrument record is created locally by the repository's `TestData.BtcUsdt(new Venue("BINANCE"))` helper. The OHLCV bars are generated, not downloaded from Binance. The helper's instrument spec uses a 0.01 USDT price increment, 0.000001 BTC size increment, 0.00001 BTC minimum quantity, and 0.1% maker/taker fees.

From the repository root, generate the dataset with:

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project examples/Bytex.Examples --configuration Release -- write-sample-catalog ./catalog-hourly 5000 hour 7 50000 BINANCE
```

The generator parameters are 5,000 bars, one-hour candles, seed 7, and a starting price of 50,000 USDT. The random walk uses `drift = (NextDouble() - 0.48) * price * 0.002`, adds a random wick of up to 0.1% of price on each side, and generates volume from 1 to 11 BTC. Bars start from 2025-01-01T00:00:00Z and advance one interval before each bar is recorded. The data and backtest were run against Bytex commit `a0e400c3438e29dd0839bca6b081491c097606b2` with .NET SDK 10.0.100.

The complete reproduction and result-copy commands are:

```sh
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project src/Bytex.Cli --configuration Release -- documents validate --document examples/community/6aruch-widening-volatility/strategy.json --catalog ./catalog-hourly
dotnet run --project src/Bytex.Cli --configuration Release -- backtest --config examples/community/6aruch-widening-volatility/backtest.json
cp ./reports/6aruch-widening-volatility-hourly-seed7/result.json examples/community/6aruch-widening-volatility/result.json
```

The catalog-backed validation output was:

```text
Widening volatility trend continuation: valid (0 warnings)
```

The backtest uses a fixed custom 0.1% fee, 1,000,000 USDT and 10 BTC starting balances, OHLC-path fills, 10% bar-volume share, no slippage, full limit-fill probability, zero latency, and fill-model seed 7.

## Timeframe

The input is last-price BTCUSDT spot data at one-hour resolution. It contains 5,000 generated bars, from 2025-01-01T01:00:00Z through 2025-07-28T08:00:00Z. The reported backtest covers this full interval.

## Risk rules

The strategy is long-only and holds at most one position. Each entry is 0.05 BTC, capped at 5,000 USDT notional and 25% of free balance. The initial stop is 1.5 ATR below entry, the target is 2R, and the stop moves to breakeven after 1R. A bearish EMA(12)/EMA(36) cross closes the position.

The regenerated hourly run produced 58 fills and closed 29 positions. Ten positions won, for a 34.48% win rate. Fees totaled 152.034975 USDT. The final USDT account value was 999,887.85 USDT from 1,000,000.00 USDT, a net realized loss of 112.15 USDT (-0.01%). Maximum drawdown was 112.15 USDT (0.01%).
