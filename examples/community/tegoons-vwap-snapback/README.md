# VWAP band snapback (range regime only)

A long-only mean-reversion strategy document. It buys a snapback into the
daily VWAP band, but only while the market is ranging — the exact condition
under which fading a stretch is sensible, and the opposite of the shipped
breakout example, which buys strength in a trend.

## The idea

Price stretched below the lower VWAP band (daily VWAP minus 1.5 sigma over a
50-bar deviation window) tends to snap back toward VWAP when there is no
trend behind the move. The entry therefore needs three things at the same
bar close:

1. **Snapback** — the close crosses back above the lower VWAP band
   (`cond.cross`, confirmed at bar close, so an intra-bar wick does not count).
2. **Range regime** — ADX(14) below 25. In a trending market a close under
   the lower band is continuation, not exhaustion, so the strategy stands
   aside.
3. **Washed-out flow** — MFI(14) below 35, so volume-weighted flow has
   actually capitulated rather than merely drifted.

The target is the VWAP itself (`risk.exit` target anchored to the VWAP
level), because the thesis is "back to fair value", not "new highs". The
stop sits 0.75 ATR below the lower band: if price accepts below the band
again, the snapback failed. A 240-bar time stop exits a position that goes
nowhere, and a 30-bar cooldown after a losing close prevents re-entering
the same slide bar after bar.

## Market and inputs

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere; the document names the instrument once, under `primary`).
- Input: 1-minute last-price candles, evaluated at bar close only.
- Long only, one position at a time (`onlyWhenFlat`), market orders.

## Position sizing and risk

- `riskPercent` sizing: a stop-out costs 0.5% of the balance
  (`riskPct`), with a hard ceiling of 10% of the free balance per position
  (`maxPercentOfBalance`), so a near stop cannot stake the account.
- Stop: lower VWAP band minus 0.75 ATR(14) (`stopAtr`).
- Target: the daily VWAP level at entry.
- Time stop: 240 bars. Cooldown: 30 bars after a losing close
  (`cooldownBars`).

Parameters (`bandK`, `adxCap`, `mfiCap`, `stopAtr`, `riskPct`,
`cooldownBars`) are document parameters, so a sweep can vary them without
editing the graph.

## Reproduce the reported run

The reported figures come from the Engine's synthetic sample catalog — a
seeded random walk, **not real market data** — so anyone can reproduce them
exactly and nobody should read them as evidence the strategy makes money.
The generator is `TestData.RandomWalkBars` in `examples/Bytex.Examples`
(seed 7, start price 50,000), written by the examples project:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tegoons-vwap-snapback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tegoons-vwap-snapback/backtest.json --output ./reports
```

`backtest.json` pins the run: SIM cash account starting with
1,000,000 USDT and 10 BTC, 5,000 synthetic 1-minute bars, the parameter
values above, and the Engine's default simulated fill/fee assumptions for
the SIM venue. The Engine writes `reports/<run-id>/result.json`; the copy
submitted here as `result.json` is that file, unedited.

Figures a reviewer can check in `result.json` (currency: USDT):
5,000 iterations, 10 orders, 3 closed long positions (0 winners),
ending balance 999,848.42 USDT from 1,000,000 USDT, realized PnL
-151.58 USDT, commissions 600.61 USDT, maximum drawdown 507.72 USDT.
In other words the snapbacks themselves were roughly break-even-to-positive
before costs and the SIM commissions ate them — exactly the fee-sensitivity
limit noted below, shown rather than hidden.

## Honest limits

- Synthetic random-walk bars have no intraday seasonality, so the daily
  VWAP reset is exercised mechanically, not economically. Re-run on a real
  catalog before drawing any conclusion.
- Mean reversion into VWAP loses in persistent downtrends; the ADX gate
  reduces that, it does not remove it.
- One-minute bars with market orders are fee-sensitive; the SIM fee model
  is not a venue quote.
