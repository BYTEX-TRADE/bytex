# Funding-aware trend (BTCUSDT perpetual, 4h, long and short)

A breakout trend follower on the Binance USD-M BTCUSDT perpetual that trades both directions, charged the funding
the perpetual really paid. It stays out of a trend the crowd is already paying a premium to hold.

## The idea

Time-series momentum - a market that has broken out of its recent range tends to keep going - is one of the most
persistent effects found in futures markets, and a perpetual lets it be traded short as well as long. The
twist is the funding rate: when longs pay shorts more than 0.03 % per settlement, the long side is crowded, and
joining it means both paying to hold and buying from the most leveraged traders in the market. So a breakout up
is not taken while funding is above that ceiling, and a breakout down is not taken while funding is below the
mirror floor.

**Measured honestly, the filter is a small guard, not the source of the return.** In sample it left the run with 39
trades instead of 41, both of them fewer losers; out of sample it blocked nothing, because funding never reached
the ceiling at an entry. The trend rules are what make the money. The filter is kept as cheap insurance for
crowded spells such as March 2024, when settlements above 0.05 % were seen, and a tighter 0.02 % ceiling made
results worse (see the neighbours below).

## Rules

| | |
|---|---|
| Market | `bx-market:v2/BINANCE/BTCUSDT-PERP`, Binance USD-M perpetual, margin account |
| Bars | 4-hour, last price, from Binance's archive, stamped at their close |
| Long entry | the close crosses above the highest high of the previous 120 bars (20 days), and the last funding rate is at or below 0.03 % |
| Short entry | the close crosses below the lowest low of the previous 120 bars, and the last funding rate is at or above −0.03 % |
| Orders | market, one position at a time, never reversing while a position is open |
| Size | 1 % of the balance at risk between the entry and the initial stop |
| Initial stop | 2 × ATR(14) from the fill |
| Trailing stop | once the trade is 0.5 R in profit, 3 × ATR(14) behind the close, never loosened |
| Target | none: the trend is left to run until the trailing stop |
| Leverage | 3× allowed; the 1 % risk sizing never used it: the largest position was 79,291 USDT, under 1× the balance |
| Costs | 0.02 % maker, 0.05 % taker (Binance regular tier), and every funding settlement in the period |

All six numbers are parameters of the document (`lookback`, `fundingCeiling`, `fundingFloor`, `stopAtr`,
`trailAtr`, `riskPct`). The values above were fixed before the first run and not changed afterwards.

## Results

`backtest.json` runs 2023-01-01 to 2026-12-01 on 100,000 USDT. The figures below are from `result.json`, in USDT.

| Figure | Value |
|---|---|
| Ending balance | **126,044.78** (+26.04 %), after fees and funding |
| Closed positions | 85 (52 long, 33 short), 28 winners, 57 losers (32.9 %) |
| Commissions | 3,814.82 |
| Funding paid | 2,092.73 (1,062 settlements while a position was open) |
| Max drawdown | 16,006.20 (12.48 %) |
| Profit factor | 1.46 |
| Sharpe / Sortino | 0.60 / 1.07 |

**Read the balance, not `totalPnl`.** The engine's `totalPnl` and `returnPercent` (28,137.51, 28.14 %) leave
funding out - a known gap, reported as issue #64 - so they overstate this run by the 2,092.73 it paid. The ending
balance is what the account held: 100,000 + 28,137.51 − 2,092.73 = 126,044.78.

### In sample and out of sample

The rules were run once on 2023–2024 and then, unchanged, once on 2025 to November 2026. Returns are from the
ending balance.

| Period | Return | Profit factor | Max drawdown | Trades | BTC buy and hold |
|---|---|---|---|---|---|
| 2023–2024 (in sample) | +21.92 % | 2.01 | 6.41 % | 39 | +465.7 % |
| 2025–Nov 2026 (out of sample) | +6.43 % | 1.23 | 11.69 % | 43 | −36.3 % |
| Same, without the funding filter | +19.63 % / +6.43 % | 1.86 / 1.23 | 7.02 % / 11.69 % | 41 / 43 | |

It earned far less than holding bitcoin through the 2023–2024 rally and lost nothing in the 2025–2026 fall that
took 36 % off a holder. Out of sample the edge is thinner: a profit factor of 1.23 over 43 trades is evidence,
not proof.

### Neighbouring parameters (2023 – Nov 2026)

Each line changes one setting. None of them was used to choose the published values.

| Change | Return | Profit factor | Max drawdown | Trades |
|---|---|---|---|---|
| none (published) | +26.0 % | 1.46 | 12.5 % | 85 |
| lookback 60 | +52.3 % | 1.53 | 11.7 % | 126 |
| lookback 90 | +23.0 % | 1.35 | 11.2 % | 101 |
| lookback 150 | +29.6 % | 1.64 | 8.4 % | 71 |
| lookback 180 | +23.0 % | 1.53 | 9.6 % | 67 |
| initial stop 1.5 ATR | +40.4 % | 1.55 | 12.3 % | 91 |
| initial stop 2.5 ATR | +16.9 % | 1.37 | 10.0 % | 81 |
| trail 2.5 ATR | +31.2 % | 1.55 | 12.3 % | 89 |
| trail 3.5 ATR | +19.8 % | 1.35 | 16.6 % | 84 |
| funding ceiling ±0.02 % | +19.1 % | 1.36 | 11.6 % | 83 |
| funding ceiling ±0.05 % | +25.0 % | 1.45 | 12.5 % | 86 |

Every neighbour is profitable, which says the result is not one lucky setting. Some neighbours did better than
the published values; picking the best of them now would be fitting to this sample, so the published values stay.

### What came before

This is the second idea tried for this entry. The first - fading sweeps of the Asian session's range at the
London open on 15-minute bars, and then of the previous day's range on 1-hour bars - was tested on the same
data with the same split and had no edge (−0.12 R and −0.01 R per trade before costs). It was dropped and is not
submitted.

## Reproduce

From the repository root, with the .NET SDK the repository asks for. Nothing here needs an API key.

```sh
# 1. Download the 47 months of 4h klines and funding rates from https://data.binance.vision. Every zip is checked
#    against the checksum Binance publishes beside it, and then against data-checksums.txt, which lists the exact
#    files this result was computed from.
examples/community/vincentofweb3-funding-aware-trend/fetch-data.sh ./data

# 2. Build the catalog: the instrument, the 4h bars stamped at their close, and the funding rates. The CLI's
#    import-csv has no funding kind, so this is a file-based C# program (dotnet run <file>.cs, .NET 10).
dotnet run examples/community/vincentofweb3-funding-aware-trend/prepare-catalog.cs -- ./data ./catalog

# 3. Check the document against that catalog, then run the backtest.
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vincentofweb3-funding-aware-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/vincentofweb3-funding-aware-trend/backtest.json --output ./reports
```

The run is deterministic: from a clean download it reproduces `result.json` byte for byte apart from
`runStarted`, `runFinished` and `elapsedSeconds`. Expect `end 126,044.78` in the summary.

**The instrument.** Binance refuses its own REST API from some regions (HTTP 451), so the instrument is written
by `prepare-catalog.cs` from Binance's published BTCUSDT contract figures rather than fetched: tick 0.1, step
0.001, minimum 0.001 BTC and 100 USDT notional, 0.02 % / 0.05 % fees, and the 5 % / 2.5 % venue-wide default
margin the engine's own Binance adapter falls back to.

## Limits

- One market, about four years. A trend follower is only as good as the trends it was given, and BTC had large ones.
- An entry fills at the close of the bar that signalled it, which nobody can quite trade at, and a stop fills at
  its price: there is no slippage beyond what the 4h bar path gives, which flatters a stop in a fast market.
- Funding is charged at each settlement's rate on the position held at that time; Binance's real funding also
  depends on the mark price, which this data does not carry.
- `result.json` sits in this folder because the hackathon asks for it. `ShippedExampleTests` currently reads every
  JSON file under `examples/` as a configuration or document, so a result file fails it; that is tracked in #2114
  and addressed by #2118.
