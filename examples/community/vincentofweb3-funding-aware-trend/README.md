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

**Measured honestly, the filter is a small guard, not the source of the return.** In sample it left the run with 42
trades instead of 44 and the return at +13.49 % instead of +11.03 %; out of sample it blocked nothing, because
funding never reached the ceiling at an entry. The trend rules are what make the money. The filter is kept as cheap insurance for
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
| Leverage | 3× allowed; the 1 % risk sizing never used it: the largest position was 72,543 USDT, under 1× the balance |
| Costs | 0.02 % maker, 0.05 % taker (Binance regular tier), every funding settlement in the period, and Engine 1.0.1's fill rule for a market order at the candle close: halfway from the close toward the bar's high for a buy, its low for a sell |

All six numbers are parameters of the document (`lookback`, `fundingCeiling`, `fundingFloor`, `stopAtr`,
`trailAtr`, `riskPct`). The values above were fixed before the first run and not changed afterwards.

## Results

`backtest.json` runs 2023-01-01 to 2026-12-01 on 100,000 USDT with **Bytex Engine 1.0.1** (main at `0cc833d`).
The figures below are from `result.json`, in USDT.

| Figure | Value |
|---|---|
| Ending balance | **109,484.03** (+9.48 %), after fees, funding and modelled entry slippage |
| Closed positions | 90 (55 long, 35 short), 25 winners, 65 losers (27.8 %) |
| Average winner / loser | 3,065.38 / −1,002.91 (largest loss 1,190.10, the 1 % risk plus costs) |
| Commissions | 3,761.22 |
| Funding paid | 1,961.23 (1,003 settlements while a position was open) |
| Modelled entry slippage | about 10,028 (the halfway-to-the-extreme fill on 90 market entries) |
| Max drawdown | 17,781.09 (15.02 %) |
| Longest losing run | 9 positions in a row |
| Profit factor | 1.18 |
| Sharpe / Sortino | 0.25 / 0.43 |

In 1.0.1 `totalPnl` includes funding, so `totalPnl` and the ending balance agree.

**Why these figures are lower than the first version of this entry.** The entry was first run on the 0.11.0
candidate (`a0e400c`), which filled a market order at the bar's close: +26.04 %, profit factor 1.46. Engine
1.0.1 fills it halfway toward the bar's adverse extreme, and a breakout bar is by definition a wide one: each
entry now pays 0.29 % of the price on average (median 0.19 %, at most 1.53 %). The rules, data and parameters are
unchanged; only the engine is. The 1.0.1 figures are the ones to check, and its fill is the more conservative.

### In sample and out of sample

The rules were run once on 2023–2024 and then, unchanged, once on 2025 to November 2026.

| Period | Return | Profit factor | Max drawdown | Trades | BTC buy and hold |
|---|---|---|---|---|---|
| 2023–2024 (in sample) | +13.49 % | 1.56 | 8.83 % | 42 | +465.7 % |
| 2025–Nov 2026 (out of sample) | −0.64 % | 0.98 | 13.07 % | 45 | −36.3 % |
| Same, without the funding filter | +11.03 % / −0.64 % | 1.44 / 0.98 | 9.83 % / 13.07 % | 44 / 45 | |

It earned far less than holding bitcoin through the 2023–2024 rally, and in the 2025–2026 fall that took 36 % off
a holder it finished flat. **Out of sample there is no edge after costs**: a profit factor of 0.98 over 45 trades.
What the strategy showed there is control of risk, not profit: a drawdown of 13 % in a market that fell 36 %.

### Neighbouring parameters (2023 – Nov 2026)

Each line changes one setting. None of them was used to choose the published values.

| Change | Return | Profit factor | Max drawdown | Trades |
|---|---|---|---|---|
| none (published) | +9.5 % | 1.18 | 15.0 % | 90 |
| lookback 60 | +29.7 % ¹ | 1.26 | 20.0 % | 97 |
| lookback 90 | +4.2 % | 1.08 | 19.5 % | 107 |
| lookback 150 | +12.8 % | 1.27 | 12.8 % | 76 |
| lookback 180 | +11.5 % | 1.27 | 11.2 % | 70 |
| initial stop 1.5 ATR | +14.9 % | 1.21 | 21.4 % | 98 |
| initial stop 2.5 ATR | +9.7 % | 1.21 | 13.2 % | 82 |
| trail 2.5 ATR | +11.9 % | 1.21 | 15.0 % | 94 |
| trail 3.5 ATR | +5.5 % | 1.12 | 21.0 % | 89 |
| funding ceiling ±0.02 % | +3.5 % | 1.08 | 13.5 % | 88 |
| funding ceiling ±0.05 % | +8.3 % | 1.16 | 16.0 % | 91 |

¹ Includes 10,408.85 unrealized on a position still open on 2026-12-01; the cash balance ended at +19.3 %.

Every neighbour is profitable over the full period, which says the result is not one lucky setting; none is
strongly so. Some neighbours did better than the published values; picking the best of them now would be fitting to this sample, so the published values stay.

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

The run is deterministic: on Engine 1.0.1, from a clean download, it reproduces `result.json` byte for byte apart
from `runStarted`, `runFinished` and `elapsedSeconds`. Expect `end 109,484.03` in the summary. Earlier engine
builds fill market orders differently and give different figures (see Results).

**The instrument.** Binance refuses its own REST API from some regions (HTTP 451), so the instrument is written
by `prepare-catalog.cs` from Binance's published BTCUSDT contract figures rather than fetched: tick 0.1, step
0.001, minimum 0.001 BTC and 100 USDT notional, 0.02 % / 0.05 % fees, and the 5 % / 2.5 % venue-wide default
margin the engine's own Binance adapter falls back to.

## Limits

- One market, about four years. A trend follower is only as good as the trends it was given, and BTC had large ones.
- An entry is a market order on the close of the bar that signalled it, filled by the engine's rule halfway toward
  the bar's extreme. A stop fills at its price, with no slippage beyond what the 4h bar path gives, which flatters
  a stop in a fast market.
- Funding is charged at each settlement's rate on the position held at that time; Binance's real funding also
  depends on the mark price, which this data does not carry.
- `result.json` sits in this folder because the hackathon asks for it. `ShippedExampleTests` currently reads every
  JSON file under `examples/` as a configuration or document, so a result file fails it; that is tracked in #2114
  and addressed by #2118.
