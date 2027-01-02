# Aftershock clock

**Result: the entry FAILS. Three of its four pass marks are not met. It lost 2.21 % on BTC and 46.42 % on ETH over almost
nine years, with drawdowns of 74 % and 89 %. With market orders in place of limits it loses 95 % and 98 %, so the headline
figures depend on the limit fill assumption.** The strategy document and the marks were published in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-aftershock-clock)
before any market run of this rule. `strategy.json` has not changed since.

Market: `BTC/USDT` spot on Binance, long only, cash account. Candles: 1 hour. JSON strategy document, no plugin needed.

After a big earthquake smaller ones follow, and how often they come falls roughly as 1 divided by the time since the main
shock (Omori, Utsu). The same pattern has been reported in markets after large moves (Lillo and Mantegna). So instead of
a fixed cooldown, the strategy sells on a shock and buys back in four equal parts 3, 9, 27 and 81 hours later. If the rate
is K/t, the number of aftershocks expected between t and 3t is the same for every t, which is why the steps triple. A new
shock sells everything and restarts the clock. It makes no forecast of direction.

## Rules

| Part | Rule |
| --- | --- |
| Normal noise | ATR over 168 hours, current candle included |
| Shock | candle high minus low is at least 5 times that ATR, up or down |
| On a shock | sell the whole position, with a limit 1 % through the close, reduce-only |
| Clock | hours since the last shock and since the last exit of any kind. Both must have passed the step |
| Entry | at 3, 9, 27 and 81 hours: buy 20, 25, 33.3 and 50 % of the cash then free, limit 0.5 % through the close |
| Size | each part is about 20 % of the account, so the most held is about 80 % |
| Parts 2 to 4 | only while a position is open |
| Stop | resting sell stop 15 % below the average entry |
| Start | flat until the first shock in the data |

The limits are priced through the close on purpose. The Engine fills a plain market order halfway from the close to the
candle's high or low, and a shock candle is very wide. The stress run shows how much that matters.

## Results

100,000 USDT to start.

| Binance spot, January 2018 to November 2026, 0.1 % per fill | BTC return | BTC max drawdown | ETH return | ETH max drawdown |
| --- | ---: | ---: | ---: | ---: |
| **Steps at 3, 9, 27, 81 h (submitted)** | **-2.21 %** | **73.79 %** | -46.42 % | 89.17 % |
| Even steps at 12, 24, 36, 48 h | +2.15 % | 77.41 % | -35.36 % | 89.97 % |
| Constant holding of the same average size, no fees | +332.32 % | 67.68 % | +243.92 % | 85.70 % |
| Submitted rule with market orders (stress run) | -94.98 % | 95.26 % | -97.92 % | 98.21 % |

| Pass mark, written before any run | BTC | ETH | Met |
| --- | --- | --- | --- |
| 1. Shocks 3 to 9 hours after a shock at least 3 times the average rate | 6.55 times | 4.83 times | yes |
| 2. Excess shocks in the 3-9, 9-27 and 27-81 h windows each between half and twice their mean | 0.141, 0.275, 0.068 (allowed 0.081 to 0.323) | 0.092, 0.263, 0.103 (allowed 0.076 to 0.305) | **no** (BTC, third window) |
| 3. Maximum drawdown at least 15 % below the constant holding | 73.79 % against 67.68 % | 89.17 % against 85.70 % | **no** |
| 4. Return over drawdown above even steps | -0.030 against 0.028 | -0.521 against -0.393 | **no** |

**What it shows.** Shocks do cluster: in the hours just after one, the next is several times more likely. Using that to
time the way back in did not pay. It did worse than even steps on both coins, and fell further than simply holding the same
amount all the time.

**What it does not show.** The settings around the submitted one were run and are reported, not used to choose. They move
the BTC result a great deal, which is a warning about any single figure:

| Setting changed | BTC return | BTC drawdown | ETH return | ETH drawdown |
| --- | ---: | ---: | ---: | ---: |
| Shock size 4 ATR | -17.60 % | 69.41 % | -48.41 % | 85.62 % |
| Shock size 6 ATR | +160.65 % | 69.57 % | +14.08 % | 89.99 % |
| Step ratio 2 (3, 6, 12, 24 h) | +27.24 % | 72.86 % | -42.26 % | 90.50 % |
| Step ratio 4 (3, 12, 48, 192 h) | +14.50 % | 71.82 % | -26.28 % | 89.27 % |

Cost and exposure, submitted rule: fees 34,469 USDT on BTC and 27,413 on ETH, average share held 72.3 % and 72.6 %, 330
and 311 shocks. The saved `endingBalance` in `result.json` is cash only. Equity at the end, coin included, is 97,786 USDT.

## How the marks were computed

`tool marks` was written after the runs. The marks are as published, and these are the choices it makes where the text
leaves room:

- "3 to 9 hours after a shock" counts hours 4 to 9, and the next windows 10 to 27 and 28 to 81. Every later shock counts.
- The background is the share of all hours that are shocks, times the window length (6, 18 and 54 hours).
- Shocks for marks 1 and 2 are found from the candles. The ATR is seeded with the plain average of the first 168 hours, so
  it may differ slightly from the Engine's at the start.
- The constant holding is rebalanced every hour and pays no fee. Its weight is the strategy's own average share.
- A trade still open at the end is not counted as a closed trade.

The full output is in `evidence/results/marks.txt`. Independent replay of the submitted run (`check`):

```text
bars 78024, fills 1327, start equity 100000.00, replayed end equity 97786.30 USDT, average exposure 72.3 %
PASS equity curve: 78024 points compared, largest gap 0 USDT
PASS fills inside their candle: 1327 of 1327
PASS no borrowing: lowest cash 5930.12 USDT, lowest coin 0 BTC
```

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root:

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/sireadell-aftershock-clock/strategy.json

# the data: Binance's public archive, each file checked against the SHA-256 published beside it. No account needed.
# Import into an empty folder. Importing the same market twice into one catalog stores its candles twice.
dotnet run --project examples/community/sireadell-aftershock-clock/tool -c Release -- binance --symbol BTCUSDT --out ./data/aftershock-clock/binance --catalog ./data/aftershock-clock/catalog
dotnet run --project examples/community/sireadell-aftershock-clock/tool -c Release -- binance --symbol ETHUSDT --out ./data/aftershock-clock/binance --catalog ./data/aftershock-clock/catalog

# the submitted run and its replay
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-aftershock-clock/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-aftershock-clock/tool -c Release -- check --result reports/sireadell-aftershock-clock/result.json --catalog ./data/aftershock-clock/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider

# control, other settings and the market order stress run, then the marks
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-aftershock-clock/evidence/arms-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-aftershock-clock/evidence/arms-eth.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-aftershock-clock/evidence/market-btc.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-aftershock-clock/evidence/market-eth.json
dotnet run --project examples/community/sireadell-aftershock-clock/tool -c Release -- marks --reports ./data/aftershock-clock/reports --catalog ./data/aftershock-clock/catalog
```

Each coin should give 107 files, 78,024 candles and 28 gaps. Candle fingerprints: BTC `6a09d9a1ef3bc52d...`, ETH
`7e2075658384fe87...`.

## Files

| Path | What it is |
| --- | --- |
| `strategy.json` | the strategy document |
| `backtest.json`, `result.json` | the submitted run and the Engine's result of it (without indentation, to save space) |
| `evidence/arms-*.json` | submitted, even steps, shock size 4 and 6, step ratio 2 and 4 |
| `evidence/market-*.json` | the stress run with all five orders as market orders |
| `evidence/results/` | the output of `marks` and `check` |
| `tool/` | `binance` builds the catalog, `check` replays a result, `marks` judges the marks |

## Limits

- **One of nine.** Nine rules were frozen together in that commit before any market run, and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not, this one among them.
- **Not an unseen history for BTC.** BTCUSDT hourly candles of these years were used before in our entry #3844, though this
  rule was never run on them before the marks were published.
- **Selling after a sharp fall and buying back higher** is the likeliest way this loses.
- The first loss is already taken when the shock is seen. Only later ones can be avoided.
- The reduce-only sell sits beside the resting stop. A real spot venue may refuse it until the stop is cancelled, so the
  document is for backtests as written.

## References

- F. Omori (1894), "On the after-shocks of earthquakes".
- T. Utsu (1961), "A statistical study on the occurrence of aftershocks".
- F. Lillo and R. Mantegna (2003), "Power-law relaxation in a complex system: Omori law after a financial market crash",
  *Physical Review E* 68.

## Nearest entries

| Entry | What it does | How this differs |
| --- | --- | --- |
| #3604 | a shock arms a latch, waits for low ATR, buys one EMA reclaim | no signal to come back: four parts on a clock, restarted by a new shock |
| #474 | buys the first bounce after a large fall | sells on the shock and does not trade the bounce |
| #3765 | places stops outside recent shocks | uses shocks to time exposure, not to place a bracket |
| #388 (ours) | grid in quiet markets | no grid |
