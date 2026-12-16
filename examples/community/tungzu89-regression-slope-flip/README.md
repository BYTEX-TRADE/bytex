# Regression slope flip

A trend-following entry keyed on the *sign change* of a regression channel's
slope, not on a price breakout. The strategy stays flat while the 100-bar
linear-regression channel (`level.channel`, ±2 standard deviations) slopes
down, and buys the bar where the slope flips from negative to positive —
provided price has already reclaimed the channel midline, has not yet
reached the upper band (so the entry is not chasing the top of the channel),
and RSI is not overbought. The flip-plus-position-in-channel combination is
what separates this from Donchian/EMA-cross breakout entries.

## Market and timeframe

- Instrument: `bx-market:v2/KUCOIN/ETH-USDT` (KuCoin spot, retarget the
  single instrument ref to run it on another market).
- Candles: 1-hour bars (`step: 1, aggregation: hour`), evaluated on bar
  close. The 168-bar time stop is 7 days.

## Entry conditions (all must hold)

1. Slope flip: `cond.cross` (direction above, bar-close confirm) of
   `channel:slope` over a zero reference series (the slope multiplied by 0
   via `ind.math`, since the cross node compares two series).
2. Close above the channel midline (`channel:mid`).
3. Close below the channel upper band (`channel:upper`).
4. RSI(14) below `rsiCap` (default 65).
5. Risk gates: 12-bar cooldown after a losing close (`risk.cooldown`),
   1% daily realised-loss limit (`risk.dailyLoss`, percent of balance),
   at most 1 open position (`risk.maxPositions`).

## Exit and risk rules

- Market buy, `onlyWhenFlat`, sized by `riskPercent` (`riskPct`, default
  0.5% of balance risked to the stop) with a `maxPercentOfBalance` ceiling
  of 20%.
- Stop (`risk.exit`): under the channel lower band, offset by `bufferAtr`
  (default 0.5 × ATR(14)).
- Target: 2R. Trail: stop moves to breakeven after +1R.
- Time stop: 168 bars (7 days).

## Reproduce the reported figures

Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.
Data: real KuCoin public spot candles, ETH-USDT 1-hour, 4,320 bars,
2026-06-17T00:00Z → 2026-12-13T23:00Z, no gaps. Fetched without an API key
from `GET https://api.kucoin.com/api/v1/market/candles`; `fetch_data.py` in
this directory downloads exactly that window (re-fetching it reproduced the
same checksum). The CSV used for the reported run has SHA-256
`33563d2f6c6535918b6164b666b004a523a69a27861bec75bb58c688f83a2f31`
(columns `timestamp,open,high,low,close,volume`, timestamp in unix ms).

```sh
python3 examples/community/tungzu89-regression-slope-flip/fetch_data.py ./kucoin-eth-usdt-1h.csv
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-real --venue KUCOIN --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-real --file ./kucoin-eth-usdt-1h.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/ETH-USDT \
  --candle-series bx-candle:v2/KUCOIN/ETH-USDT/hour/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tungzu89-regression-slope-flip/strategy.json \
  --catalog ./catalog-real
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tungzu89-regression-slope-flip/backtest.json \
  --output ./reports
```

`backtest.json` starts a KUCOIN cash account with 100,000 USDT, no parameter
overrides, engine default fill model, and the instrument's own fee schedule
from the fetched KuCoin definition (0.10% maker / 0.10% taker). The submitted
`result.json` is the engine output of exactly that run; rerunning it
reproduced every figure below exactly (orders, positions, ending balances,
PnL, drawdown — only the elapsed-time fields differ).

## Reported result (real data)

4,320 one-hour bars, 2026-06-17T00:00Z → 2026-12-13T23:00Z. Over the same
window ETH fell from 1,793.49 to 1,470.34 USDT (buy-and-hold −18.0%, with a
run up to 2,806.81 in between):

- Orders: 41; positions: 13 (12 closed, 1 open at the end); fills: 25 rows
  in `fills.csv`.
- USDT: start 100,000.00 → cash end 93,635.62 plus 3.438784 ETH still held;
  total PnL −1,308.20 USDT (−1.31%, realised −1,388.19, unrealised +79.99);
  fees 362.44 USDT.
- Max drawdown: 4,615.47 USDT (4.48%). Win rate 16.7% of closed positions
  (2/12), profit factor 0.61, expectancy −115.27 USDT per closed position.

Reported as-is: in a market that mostly fell, slope flips kept firing into
relief rallies that failed, and only 2 of 12 closed trades won. The loss is
small next to the market's −18% because the strategy is flat most of the
time (13 positions in 180 days), but on this window there is no evidence of
an edge — the contribution is the entry construction and a fully
reproducible real-data run, not a profitability claim. Parameters were not
tuned against this window.

An earlier wiring check on the engine's synthetic sample catalog
(`write-sample-catalog ./catalog 20000`, seed 7, SIM/BTCUSDT 1-minute)
showed +3.96% on a synthetic series with upward drift; that figure is
deliberately not the headline here, because it says nothing about a real
market.
