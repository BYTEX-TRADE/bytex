# ETHUSDT volume-confirmed Keltner breakout

A short rebound during a decline can push ETH above its usual trading range. This long-only Binance spot strategy buys a 4-hour breakout only when the two-week trend is rising and ETH volume is unusually high.

## Trading rules

The [v2 document](strategy.json) uses completed Binance ETHUSDT candles. Each rolling window includes the signal bar. All indicators warm up on 2025 data.

1. **Breakout.** Let `M` be the 18-bar EMA of `(high + low + close) / 3`. The close must cross above `M + 2 × ATR(18)`. Remaining above the band does not generate another signal.
2. **Confirmation.** ETH volume must be at least one population standard deviation above its 42-bar mean. The least-squares slope of the last 84 closes must be positive.
3. **Entry and size.** When flat, submit one market buy with a stop-market sell at `M` and a limit sell at `close + 3 × (close − M)`. Size for a loss of 0.8% of free USDT from the signal close to the tick-rounded initial stop. Cap estimated entry value at 25% of free USDT and round quantity down to 0.0001 ETH. Fees, gaps and execution prices can increase the actual loss.
4. **Exit.** While long, raise the stop to `close − 3 × ATR(18)` whenever that is higher, including on the entry close. Filling either exit cancels the other. After a loss, block entry for six bars. There is no pyramiding, shorting, leverage or forced year-end sale.

## Data and execution

[Binance Vision spot klines](https://data.binance.vision/?prefix=data/spot/monthly/klines/ETHUSDT/4h/) cover January through December 2025 UTC. [SHA256SUMS](SHA256SUMS) pins the 12 monthly ZIPs against Binance's published [checksum files](https://github.com/binance/binance-public-data#checksum). [prepare.py](prepare.py) checks each digest before opening the archive and verifies monthly counts, four-hour continuity and OHLCV. It uses the inclusive **close time** from column 7 in Unix microseconds. The first and last bars end at `2025-01-01T03:59:59.999999Z` and `2025-12-31T23:59:59.999999Z`.

The script writes `bars.csv` and a fixed spot instrument under `data/eth-breakout-2025/`. It keeps eight decimal places for volume, a 0.01 USDT price tick, a 0.0001 ETH order step and a 5 USDT minimum notional. The CSV's SHA-256 is `80c62236546e3395edfc4df11c54e4268bb57183a85f2a10c81c8acb100b83fb`.

[backtest.json](backtest.json) starts with 10,000 USDT and zero ETH. It charges 0.10% per fill on both sides. The venue visits the open, the nearer extreme, the other extreme and the close (`ohlcPath`). Participation is capped at 1% of bar volume. Limit orders fill on touch. Latency and random slippage are zero, the fill seed is 2025 and there are no parameter overrides.

**Check the first fill.** On 24 March the strategy sized 1.1391 ETH using the 2,069.16 USDT signal close. The bar high was 2,079.58. The [engine's market buy model](../../../src/Bytex.Backtest/OrderMatchingEngine.cs) filled at their tick-rounded midpoint of 2,074.37. The stop filled at 1,998.93 on 26 March. Including both fees, the loss was 90.57360003 USDT on an initial risk budget of 80 USDT.

## Reproduce

Verified against BYTEX `0cc833dadc17d5e616a2109f1c7f184541184ab8` with .NET SDK `10.0.405` and Python 3.12 (standard library only). Run in Bash from the repository root with this entry present and a fresh `data/eth-breakout-2025/` directory. On Windows with the Python launcher, define `python3() { py -3.12 "$@"; }` first.

```bash
set -eu
entry=examples/community/kifahiwul531-crypto-eth-breakout
work=data/eth-breakout-2025
catalog="$work/catalog"
bytex() { dotnet run --project src/Bytex.Cli -c Release --no-build -- "$@"; }

dotnet --version
dotnet build src/Bytex.Cli -c Release
bytex documents validate --document "$entry/strategy.json"

python3 "$entry/prepare.py"
bytex catalog add-instrument --path "$catalog" --file "$work/instrument.json"
bytex catalog import-csv --path "$catalog" --file "$work/bars.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider \
  --timestamp-format unix_us
bytex catalog info --path "$catalog"
bytex catalog check --path "$catalog"
bytex documents validate --document "$entry/strategy.json" --catalog "$catalog"

bytex backtest --config "$entry/backtest.json"
bytex backtest --config "$entry/backtest.json" --output "$work/replay"
python3 "$entry/verify.py" "$work/reports/eth-breakout-2025" "$work/replay/eth-breakout-2025"
```

For an offline import, put the 12 ZIPs named in the manifest in `./monthly-files/` and pass `--archives ./monthly-files` to `prepare.py`. Both validation commands should report `valid (0 warnings)`. The second also checks the instrument and history.

## Verified 2025 results

| Measure | [Engine result](result.json) |
| --- | ---: |
| Four-hour bars | 2,190 |
| Orders / fills | 39 / 26 |
| Closed / still open | 13 / 0 |
| Winners / losers | 5 / 8 (38.46% wins) |
| Fees paid | 43.86783787 USDT |
| Net P&L | +195.26009313 USDT |
| Final balance | 10,195.26009313 USDT |
| Return | +1.9526% |
| Maximum drawdown | 340.12513577 USDT (3.3422%) |

Three trades reached the target and ten exited via the stop. Two stop exits locked in a profit. The 13 cancelled orders were the unused exit legs. Drawdown uses the USDT equity curve at candle closes. The sample covers only 13 trades in one year.

[verify.py](verify.py) compares all six CSVs byte for byte and checks both reports against the submitted result. It excludes only the top-level host timing fields `runStarted`, `runFinished` and `elapsedSeconds`. All simulated timestamps remain part of the comparison.
