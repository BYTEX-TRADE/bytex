# EMA trend pullback

Original community strategy for the Bytex hackathon, Community strategy
track. Drafted with AI assistance; every figure below is from an actual
run of this exact configuration on engine commit `a0e400c`.

## Idea
Long-only trend following on 1-minute BTC/USDT bars (SIM venue in
backtest): buy when the fast EMA(12) crosses above the slow EMA(48),
close the position when it crosses back below. Position size is capped
at 10% of balance per entry (`percentOfBalance` with
`maxPercentOfBalance: 10`), so a single signal can never commit the
whole account.

## Entry / exit
- Entry: `cond.cross` above, fast EMA(12) over slow EMA(48), market buy.
- Exit: `cond.cross` below, `act.close`.
- No leverage, no shorting, no live exchange keys; backtest/sandbox only.

## Data
Generated deterministic random-walk 1-minute bars, seed 7, 5,000 bars,
2025-01-01T00:01Z to 2025-01-04T11:20Z, start price 50,000 USDT.
Generator: `generate_data.py` in this directory (drift
`(rand-0.48)*price*0.002`, same shape as the engine example generator).
Instrument definition: `instrument.json` (maker fee 0.02%, taker 0.05%).
Starting balances: 1,000,000 USDT + 10 BTC, cash account, SIM venue.

## Reproduce
From the repository root:

```sh
python3 examples/community/sahrulwere3-ship-it-ema-trend-pullback/generate_data.py \
  > examples/community/sahrulwere3-ship-it-ema-trend-pullback/btcusdt-1m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog \
  --file examples/community/sahrulwere3-ship-it-ema-trend-pullback/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/sahrulwere3-ship-it-ema-trend-pullback/btcusdt-1m.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/sahrulwere3-ship-it-ema-trend-pullback/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/sahrulwere3-ship-it-ema-trend-pullback/backtest.json \
  --output ./reports
```

Validator result: `EMA trend pullback: valid (0 warnings)`.

## Result (result.json, USDT)
- Period: 2025-01-01T00:01Z -> 2025-01-04T11:20Z, 5,000 iterations
- Orders: 119; positions: 59 (58 closed, 1 open)
- Win rate: 36.2% (21 winners, 37 losers)
- USDT: start 1,000,000.00, end 906,790.46 (rest held as 1.648 BTC open),
  total PnL +8,100.28 (+0.81%), realized +7,548.97, unrealized +551.31,
  fees 5,883.45
- Max drawdown: 3,249.25 USDT (0.32%); profit factor 1.92;
  expectancy +131.02 USDT per closed position
- BTC: start 10.00, end 11.648

Note: this is generated random-walk data with a slight upward drift, so
the positive PnL says little about live markets; the entry is about a
runnable, risk-capped document strategy with reproducible evidence.
