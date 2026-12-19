# Trend pullback 4h (real data)

Long-only BTC trend-pullback strategy document (Engine version 2 JSON, no C#),
backtested on real OKX BTC-USDT 4-hour bars, 2020-01-01 to 2026-12-19
(15,265 bars).

## Idea

The shipped EMA-cross example churns fees on 1-minute bars. This entry trades
4-hour bars only when three trend gates agree, buys the pullback to the EMA
instead of chasing a cross, and then stays out for 30 bars after every exit.
Six candidate families (supertrend/ADX pullback, SMA50 pullback, Donchian
breakout, RSI dip in uptrend, and two syntheses) were validated on the same
real data with the same fees before choosing this synthesis; the RSI-dip and
breakout-synthesis variants lost money and were discarded on evidence.
A second review round tested a Donchian-20 breakout entry with EMA50/EMA200
trend gates and an ATR trailing stop on the same data: the breakout entry
alone was weaker (+10.3% offline, PF 1.35), but its EMA200 long-trend gate
and ATR trailing exit both improved the pullback entry, so the final version
synthesizes those two parts (offline: pullback + EMA200 gate +22.7%,
drawdown 5.4%, PF 1.86, both halves positive; EMA period 100-300 all
positive; 1.5x fees still +19.7%). Trail distance 2.5/3.0/3.5 ATR all
returned +43% to +60% in the Engine; 3.0 (the reviewed value, not the
maximum) is submitted.

## Entry (all must hold, evaluated on bar close)

1. Close above SMA(50) and above EMA(200) — long-term trend filters.
2. Supertrend (10, x3) direction is up.
3. ADX(14) > 25 — a trend worth paying fees for.
4. Close within +/-1% of EMA(20) — a pullback, not a chase.
5. Cooldown: 30 bars since the last position closed.

## Exit and risk

- Initial stop 1.5xATR(14) below entry; no fixed target — the stop trails
  3xATR behind price (never loosens) so trends can run; 240-bar time stop.
- Sizing: risk 1% of balance per trade, position capped at 25% of balance.
- Long only, one position at a time.

## Data

Real market data, no subscription: OKX public history-candles API,
`instId=BTC-USDT&bar=4H`, paginated with `after`, 15,265 bars from
2020-01-01T00:00Z to 2026-12-19T00:00Z. CSV sha256
`9f14a7cd68e367045c89e540689c1d6f3a183e85b58a0fd6e4cd44591f353ff3`
(columns timestamp,open,high,low,close,volume; unix_ms).
Instrument: `bx-market:v2/SIM/BTCUSDT` spot, price precision 2, size
precision 6, maker/taker fee 0.1% (same spec as
`examples/Bytex.Examples/TestData.cs`).

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.100, Ubuntu 24.04.

```sh
# fetch bars.csv from OKX history-candles (BTC-USDT, 4H) as above
dotnet run --project src/Bytex.Cli -- catalog add-instrument -p ./catalog -f instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f bars.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/954095677-trend-pullback-4h/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/954095677-trend-pullback-4h/backtest.json \
  --output ./reports
```

`backtest.json` paths (`./catalog`, `./strategy.json`) are relative to the
working directory holding them.

## Result (checkable figures, USDT)

From `result.json` (the Engine's own output):

- Orders 168, positions 84 (all closed), win rate 38.1% (32W / 52L)
- Starting 1,000,000 USDT -> ending 1,531,266.85 USDT (+53.13%)
- Realized PnL +531,266.85 USDT, commissions 60,391.15 USDT
- Max drawdown 89,315.26 USDT (5.53%), Sharpe 0.89, profit factor 2.39

Honest notes: most of the gain comes from strong trend years (2020-2021);
2022 and 2026 were losing periods in the offline cross-check. Fees remain
material (60.4k). The long 2020-2026 window includes strong BTC trend
years, so the headline return is not comparable to shorter-window entries. Past backtest performance is not a
promise of live results.
