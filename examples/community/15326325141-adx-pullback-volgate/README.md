# ADX pullback, volatility-gated

A long-only trend-pullback strategy for BTCUSDT on 15-minute bars, written as a
version 2 strategy document (`strategy.json`). It is not a parameter tweak of
the shipped EMA-cross example: the entry needs a four-part regime gate, a
volatility floor, an RSI momentum window and a pullback-resumption trigger to
agree on the same bar, and the risk side (risk-based sizing, ATR stop, R
target, breakeven trail, time stop, post-loss cooldown) is part of the design,
not an afterthought.

## The idea

Plain EMA-cross systems lose money in two places: they buy every wiggle in a
trendless market, and they buy the top of an exhausted move. This strategy
treats "is there a trend worth trading, and is the market awake?" as separate
questions from "did the pullback just end?", and only trades when all three
answers are yes.

## Market and input

- Instrument: BTCUSDT on the SIM venue (`bx-market:v2/SIM/BTCUSDT`), spot,
  long only.
- Input: one candle series, 15-minute bars, last price, provider source.
- The document is evaluated once per bar close.

## Entry conditions (all must hold on the trigger bar)

Regime gate (`regime`, a `cond.all` of four):

1. **Trend**: close above the 200-bar EMA.
2. **Trend strength**: ADX(14) at or above 25 (`adxMin`).
3. **Direction**: +DI above −DI.
4. **Volatility floor**: Bollinger(20, 2) bandwidth at or above 1%
   (`minWidth`). Below that the market is paying spread and fees to go
   sideways, so the strategy stands aside.

Trigger and momentum window (`setup`, a second `cond.all`):

5. **Pullback resumption**: the close crosses back above the 20-bar EMA at
   the bar close — the dip into the fast average has ended while the regime
   above stayed intact.
6. **RSI window**: RSI(14) between 50 (`rsiMin`) and 72 (`rsiMax`) — momentum
   is positive but the move is not yet parabolic.

A final gate adds the post-loss cooldown: after a losing position closes, no
new entry for 16 bars (4 hours).

## Exit and risk rules

- **Sizing**: `riskPercent` — each trade risks 0.75% of the free balance
  (`riskPct`) measured against its stop, with a hard ceiling of 20% of the
  balance in notional (`maxPercentOfBalance`). The stop price handed to the
  sizer is computed in the document itself: close − `stopAtr` × ATR(14)
  (two `ind.math` nodes), so sizing and protection use the same stop.
- **Stop**: `risk.exit` anchored to the fill price, offset 2 × ATR(14).
- **Target**: 2.5R (`targetR`).
- **Trail**: after 1R in profit the stop moves to breakeven.
- **Time stop**: a position still open after 96 bars (24 hours) is closed.
- **Cooldown**: 16 bars after any losing close (`cooldownBars`).
- One position at a time (`onlyWhenFlat`), repeat enabled.

## Parameters

All tunables are document parameters with ranges: `emaFast` 20, `emaSlow`
200, `adxPeriod` 14, `adxMin` 25, `rsiPeriod` 14, `rsiMin` 50, `rsiMax` 72,
`bbPeriod` 20, `minWidth` 0.01, `atrPeriod` 14, `stopAtr` 2, `targetR` 2.5,
`riskPct` 0.75, `cooldownBars` 16.

## Reproduce the run

The dataset is generated, not real market data: the Engine's own sample
generator (`TestData.RandomWalkBars`, deterministic, seed 7, start price
50,000) produces 50,000 1-minute SIM BTCUSDT bars from 2025-01-01 00:01 UTC.
The strategy runs on 15-minute bars, and the document runtime does not
resample, so the 15-minute series is prepared by aggregating every 15
consecutive 1-minute bars (open = first, high = max, low = min, close = last,
volume = sum, stamped at the last bar's close time), giving 3,333 bars.

From the repository root:

```sh
# 1. Generate the sample catalog (instrument + 50,000 1-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 50000

# 2. Aggregate the 1-minute bars into btcusdt-15m.csv
#    (header: timestamp,open,high,low,close,volume; unix-ms timestamps)
#    and import the 15-minute series into the same catalog
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-15m.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider --timestamp-format unix_ms

# 3. Validate the document, then run the backtest
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/15326325141-adx-pullback-volgate/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/15326325141-adx-pullback-volgate/backtest.json --output ./reports
```

Validation result: `ADX pullback, volatility-gated: valid (0 warnings)`.

`backtest.json` runs the document on the SIM venue with starting balances of
100000 USDT and 1 BTC against the catalog prepared above. The Engine writes
`reports/community-adx-pullback-volgate/result.json`; a copy of that file is
submitted alongside this README. Figures below are in USDT unless stated.

## Results

Run on the generated dataset described above (2025-01-01 00:15 UTC to
2025-02-04 17:15 UTC, 3,333 15-minute bars), Engine commit `9a6856b`:

- Orders: 87; fills: 58; positions: 29, all closed (20 winners, 9 losers,
  win rate 69.0%, average duration about 7.2 hours).
- USDT account: 100,000.00 → 106,720.88, PnL +6,720.88 (+6.72%), all
  realised; fees 1,205.95.
- Maximum drawdown: 594.17 USDT (0.58%). Profit factor 4.99, expectancy
  231.75 USDT per position.

Read these numbers for what they are: the sample generator is an upward-
drifting random walk, which flatters any long-only trend strategy. They
show the document runs end to end and the entry/exit logic behaves as
designed — they are not evidence of performance on real markets.
