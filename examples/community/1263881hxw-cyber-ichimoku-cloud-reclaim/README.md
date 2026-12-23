# Ichimoku cloud reclaim

DoraHacks hackathon, **Community strategy** track. One original JSON strategy
document (`strategy.json`, schema version 2.0), a runnable backtest
configuration (`backtest.json`) and the Engine result of that exact run
(`result.json`).

## Idea

Most cloud-breakout rules trigger on price closing above the Ichimoku cloud.
A single wide bar can do that and immediately fail. This strategy instead
requires the short trend itself — EMA(13) — to cross above the cloud top
(Ichimoku 9/26/52, cloud as it applies to the current bar). The reclaim has
to be sustained enough to drag a 13-bar average through the whole equilibrium
zone, which filters one-bar pokes at the cost of a later entry.

It is not a parameter change of a shipped example: the trigger family
(EMA crossing the Ichimoku cloud top) differs from the EMA-cross example
(two EMAs) and from Donchian/Keltner channel breakouts (price vs a band).

## Rules

- Market: SIM BTCUSDT spot, hourly (60-minute) bars, long only.
- Entry: EMA(13) crosses above Ichimoku cloud top at a bar close.
- Sizing: fixed 0.25 BTC per position, one position at a time
  (`onlyWhenFlat`), no pyramiding, no shorting — runs on a cash spot account.
- Exits (first to hit): 1.5% stop below the fill, 4.5% target above the
  entry (3R), or a 120-bar (5-day) time stop.

Parameter rationale: EMA 13 is about half a day of hourly bars — fast enough
to confirm a reclaim within a session, slow enough that one bar cannot move
it through the cloud. The 3R target reflects that cloud reclaims fail often;
at a ~35% win rate the payoff multiple has to clear fees, which 2R does not
reliably do. The time stop caps a stale reclaim thesis.

## Data

Deterministic synthetic hourly bars, generated locally — no subscription and
no third-party data. Generator (Python 3, seed 7): start price 94,000 USDT at
2025-01-01T00:00:00Z, 8,760 hourly bars through 2025-12-31T23:00:00Z (UTC).
Each bar: `drift = (random() - 0.495) * price * 0.006`,
`close = max(1, open + drift)`,
`high = max(open, close) + random() * price * 0.002`,
`low = min(open, close) - random() * price * 0.002`,
`volume = 1 + random() * 10`, prices rounded to 2 decimals, volume to 6.
The generated CSV (`timestamp,open,high,low,close,volume`, unix-ms
timestamps) has SHA-256
`d0f4b1eb972cf9352c80e72a2305cface6752253e1a981e52efe02131d2c5bb0`.
Synthetic data proves the document runs end to end; it says nothing about
live-market performance.

## Backtest configuration

`backtest.json` in full:

```json
{
  "data": [
    {
      "candleSeries": "bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider",
      "catalogPath": "./catalog",
      "dataKind": "bars"
    }
  ],
  "engine": {
    "runId": "ichimoku-cloud-reclaim",
    "tradingRuntime": {
      "moduleHostId": "BACKTESTER-001"
    }
  },
  "outputDirectory": "./reports",
  "strategies": [
    {
      "name": "Ichimoku cloud reclaim (document)",
      "payload": {
        "documentPath": "examples/community/1263881hxw-cyber-ichimoku-cloud-reclaim/strategy.json",
        "strategyId": "IchimokuCloudReclaim-001"
      },
      "providerId": "bytex.document"
    }
  ],
  "venues": [
    {
      "accountType": "cash",
      "startingBalances": [
        "100000 USDT"
      ],
      "venue": "SIM"
    }
  ]
}
```

- Window: 2025-01-01T00:00:00Z to 2025-12-31T23:00:00Z (UTC), 8,760 bars.
- Starting balance: 100,000 USDT, cash spot account, no parameter overrides,
  no seed in the configuration (the only randomness is the seeded data
  generator above; the fill model runs on its venue defaults).
- Fees: venue default `MakerTakerFeeModel` at the SIM BTCUSDT instrument
  rates, maker 0.1% and taker 0.1% (the instrument written by
  `write-sample-catalog`, see below). Market entries fill as taker.
- Fill/slippage: venue defaults — market orders fill at the opposite best
  price (plus one tick when the seeded fill model slips them), fills bounded
  by the size on offer (`AvailableSize`), bars replayed on the default
  `OhlcPath`. Nothing in `backtest.json` overrides these.
- Engine: repository commit `a0e400c3438e29dd0839bca6b081491c097606b2`,
  .NET SDK 10.0.405.

## Reproduce

From the repository root. First create the catalog: the examples project
writes the SIM BTCUSDT instrument, then import the generated hourly CSV
(generator above) as the 60-minute series.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/1263881hxw-cyber-ichimoku-cloud-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/1263881hxw-cyber-ichimoku-cloud-reclaim/backtest.json \
  --output ./reports
```

Expected: `documents validate` prints
`Ichimoku cloud reclaim: valid (0 warnings)`. The backtest writes
`reports/ichimoku-cloud-reclaim/result.json`, submitted here as `result.json`.
Figures to check (USDT): 8,760 iterations, 202 orders, 55 positions
(54 closed, 1 open), win rate 48.1% (26 winners / 28 losers), total PnL
+554.84 USDT (+0.55% on 100,000), realized +499.04, unrealized +55.80,
commissions 2,861.80, maximum drawdown 3,493.72 USDT (3.42%), ending
balances 70,177.73 USDT + 0.25 BTC (open position). Rerunning the commands
above reproduces these figures.

AI disclosure: an AI assistant helped design this strategy and write the
document and README. Backtest/sandbox only, no exchange keys, no live
trading.
