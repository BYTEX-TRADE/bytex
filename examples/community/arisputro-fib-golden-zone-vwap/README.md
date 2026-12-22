# Fib golden zone + VWAP pullback

Original long-only pullback strategy by arisputro, based on a discretionary
Fibonacci golden-zone method used with VWAP/EMA/RSI confirmation. Submitted
as an Engine version 2 strategy document (`strategy.json`); no C# or plugin
is needed to run it. It is not a parameter tweak of an existing example.

## Idea

In an EMA20 > EMA50 uptrend, wait for price to retrace into the Fibonacci
golden zone (50%-61.8% of the last 100-bar swing, current bar included)
while holding at or above the daily VWAP and RSI(14) is recovering
(40-65, not overbought). Enter long 0.1 BTC at market, only when flat.

Exits, whichever comes first:

- take-profit at +3% from the fill (`risk.exit` target, percent),
- stop-loss at -1.5% from the fill (`risk.exit` stop, percent anchor),
- RSI(14) >= 75 (`act.close`, evaluated at bar close).

The stop and target are resting orders placed when the position opens, so
they can fill inside a bar; the RSI exit is a bar-close decision. One
position at a time; no pyramiding, no shorting, no trailing stop.

## Market / timeframe

BTCUSDT spot on the SIM venue, 1-minute bars. The logic is
timeframe-agnostic; every parameter (swing lookback 100, EMA 20/50,
RSI 14, size 0.1 BTC, stop 1.5%, target 3%) is a named document parameter
in `strategy.json`.

## Data (synthetic, stated openly)

The reported run uses the example host's deterministic synthetic data, not
real market data: `TestData.RandomWalkBars`, seed 7, start price
50,000 USDT, 20,000 one-minute bars from 2025-01-01T00:01Z to
2025-01-14T21:20Z. The sample instrument in that catalog charges
0.1% maker and 0.1% taker fees. Starting balances: 1,000,000 USDT + 10 BTC.
Fill assumption: `ohlcPath` bar execution (see `backtest.json`), positions
closed at the end of the run (`closePositionsAtEnd`).

This proves the strategy runs deterministically in the Engine and shows its
fee/drawdown behaviour; it is not evidence of live-market edge.

## Reproduce

Requires the .NET 10 SDK. From the repository root, with this directory at
`examples/community/arisputro-fib-golden-zone-vwap/`:

```sh
# 1. Validate the strategy document
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/arisputro-fib-golden-zone-vwap/strategy.json

# 2. Generate the synthetic catalog (seed 7, 20,000 bars) the config points at
dotnet run --project examples/Bytex.Examples -- write-sample-catalog examples/community/arisputro-fib-golden-zone-vwap/catalog 20000

# 3. Run the backtest configuration
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/arisputro-fib-golden-zone-vwap/backtest.json --output ./reports
```

The Engine writes `reports/arisputro-fib-golden-zone-vwap/result.json`.
The submitted `result.json` in this directory is that file from the run
below (Engine 1.0.1, commit 9a6856b11a0cf7aad80eb03e0866953200437563).
Rerunning reproduces every figure; only the run timestamps and elapsed
time in the file differ.

## Result (synthetic data, honest)

20,000 synthetic BTCUSDT 1m bars, 2025-01-01 to 2025-01-14, size 0.1 BTC,
starting 1,000,000 USDT + 10 BTC. Figures a reviewer can check in
`result.json` (currency USDT unless stated):

- orders 169, fills 86, positions 43 (all closed, all long)
- win rate 83.7% (36 winners, 7 losers)
- final USDT balance 1,001,174.59; PnL +1,174.59 USDT (+0.12%)
- fees 601.37 USDT — about a third of gross gains, so trade frequency
  matters more than the headline win rate
- max drawdown 326.70 USDT (0.03%), profit factor 4.91

Synthetic random-walk data only; not a claim of live-market performance.
