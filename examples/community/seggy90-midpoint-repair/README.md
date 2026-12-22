# Midpoint repair · BTC/USDT spot · 1 hour

Can a second, incomplete recovery after a sharp down bar leave room for a long trade? The strategy waits for a higher low and a close back inside the upper half of the original range. A close at or above the original high is too late.

## Entry and risk

Read three consecutive completed bars A, B, C, oldest first. The midpoint M is (A.high + A.low) / 2.

1. A closes below its open. Its high minus low is at least 1% of its low.
2. B trades below A.low and closes strictly between A.close and M.
3. C.low exceeds B.low. C closes strictly between M and A.high.
4. When flat, buy at market on the C close event. Size at 10% of free USDT using C.close, rounded down to 0.00001 BTC. Execution can move the final notional above that budget. No shorting or leverage.
5. Place a stop 1.25% below the entry fill and a target at twice that distance above entry. Exit any remainder after 24 hourly bars. No trailing stop. Fees, adverse prices and gaps can increase losses.

For example, on 2025-01-21 at 03:00 UTC, A ranged from 101,086.12 to 102,672.00. B undercut A and closed at 101,498.24, below M of 101,879.06. C closed at 102,545.56. The simulator bought 0.09751 BTC at 102,654.44. This first trade lost 145.02 USDT after fees (rounded).

## Reproduce

Use [engine 1aa9c579](https://github.com/BYTEX-TRADE/bytex/commit/1aa9c579c9d94f5d4a79498b785a7e7b9a20720d) plus this directory. Tested with .NET SDK 10.0.100 on Linux. Python 3.9+ uses the standard library. From the repository root run

```sh
dotnet build -c Release
dotnet run --project src/Bytex.Cli -c Release --no-build -- documents validate --document examples/community/seggy90-midpoint-repair/strategy.json
python3 examples/community/seggy90-midpoint-repair/reproduce.py --comparisons
```

On Windows use `py -3` in place of `python3`. Omit `--comparisons` for the main run and replay alone. The script prints a fresh working directory under `out/`, copies the inputs there at the same relative paths, creates the instrument, imports the bars, and validates against the catalog. It runs the equivalent of the following command from that directory with the built CLI

```sh
bytex backtest --config examples/community/seggy90-midpoint-repair/backtest.json --output first
```

Compare `first/midpoint-repair/result.json` with the submitted file. The script compares every JSON field across both runs and the saved report except wall-clock metadata (`runStarted`, `runFinished`, `elapsedSeconds`). Six tests check the entry graph against an independent formula, threshold boundaries, entry timestamps, execution prices, sizing, time exits and the cash ledger.

## Data and assumptions

- Public [Binance monthly spot archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/BTCUSDT/1h/) for BTCUSDT 1h. The script fetches the files named in `archives.sha256` and, with comparisons, `prior.sha256`. For offline data supply `--cache PATH` pointing at those ZIPs. No exchange credentials needed.
- Main input covers January 2025 through November 2026 inclusive, 16,776 bars. The earlier check covers 8,784 bars in 2024. The loader verifies archive hashes, OHLCV, continuity and normalized CSV hashes. It converts 2024 milliseconds and later microseconds to Unix milliseconds at the right boundary of each hour. The main event timestamps run from 2025-01-01 01:00 to 2026-12-01 00:00 UTC.
- Each simulation starts with 100,000 USDT and 0 BTC. Both fee rates are 0.10% per fill. Tick size is 0.01 USDT. Seed 42, zero latency, limit fill probability 1, extra one-tick slippage probability 0. The engine walks the nearer extreme first under OhlcPath. [Market fills at the close](../../../docs/concepts/backtesting.md) move halfway toward the high for buys and the low for sells, rounded to a tick. Hourly bars cannot establish the actual trade sequence or available liquidity.

## Results after costs

| Run | Closed positions | Fills | Fees (USDT) | Final USDT | Return | Max drawdown |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Main, default 1% | 29 | 58 | 586.90 | 101,422.26 | +1.42% | 0.43% |
| Same dates, minRange set to 0 | 166 | 332 | 3,264.60 | 96,219.64 | −3.78% | 4.10% |
| 2024, default 1% | 38 | 76 | 754.40 | 98,977.29 | −1.02% | 1.47% |

The main run closed 16 winners and 13 losers, with no faults or open positions. Maximum drawdown was 442.15 USDT. Forcing high-first and low-first paths in separate runs left the main ending balance unchanged.

The 1% filter was added after seeing the unfiltered loss. The main comparison is exploratory. The earlier year lost money with the same filter, and 29 trades offer limited evidence about future performance.
