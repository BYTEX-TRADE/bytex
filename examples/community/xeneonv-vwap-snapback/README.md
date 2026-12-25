# VWAP snap-back with trend guard

Community strategy for the Bytex DoraHacks hackathon (Community strategy track), by GitHub user `xeneonv`.

## Idea

Mean reversion fails most often when the "stretch" is actually the start of a trend. This strategy buys a stretch below the rolling VWAP lower band only when three independent checks agree the move is exhaustion, not momentum:

1. **Stretch** — close below the lower VWAP band (`level.vwapBands`, 120 bars, k = 1.5 sigma).
2. **Washed out** — RSI(14) below 35.
3. **No strong trend** — ADX(14) below 30, so a hard downtrend does not get faded.

A 30-bar cooldown after a losing close (`risk.cooldown`) blocks immediate revenge re-entries while price is still stretched.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` in `strategy.json` for another symbol).
- Input: 1-minute bars, last price, evaluated at bar close.

## Entry, exit, sizing, risk

- Entry: market buy, fixed 0.25 BTC, only when flat. One position at a time (entry/manage phases).
- Target: the VWAP itself (`risk.exit` target level = bands `vwap` output) — the snap-back destination.
- Stop: 0.5 ATR below the lower band level.
- Time stop: 240 bars, so a position that never snaps back does not sit forever.
- All thresholds are document parameters (`bandPeriod`, `bandK`, `rsiMax`, `adxMax`, `stopAtr`, `size`) and can be swept without editing the graph.

## Reproduce

Engine commit: `1aa9c579c9d94f5d4a79498b785a7e7b9a20720d`. Data: the repository's deterministic synthetic sample catalog, 20,000 one-minute bars.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xeneonv-vwap-snapback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xeneonv-vwap-snapback/backtest.json --output ./reports
```

Starting balances: 1,000,000 USDT and 10 BTC on the SIM cash venue; fees and fills are the simulated venue defaults. The submitted `result.json` is the engine output of exactly this run.

## Result (honest)

Period 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars:

- Orders 70, positions 23 (all closed), win rate 21.7% (5 winners, 18 losers), average duration about 19 minutes.
- USDT: 1,000,000.00 to 999,146.38, PnL -853.62 USDT (-0.09%), of which fees are 752.95 USDT.
- Max drawdown 872.73 USDT.

The sample catalog is a synthetic random walk, so there is no real mean reversion to harvest and fees dominate; the shipped EMA-cross example loses on the same data for the same reason. The point of the entry is the guarded structure (stretch + RSI + ADX trend guard + cooldown + VWAP target), which is what should be re-run on real archived bars before any live use. Tightening `bandK` to 2.0 and `adxMax` to 25 cut the loss to -232 USDT with 5 positions on the same data, at the cost of far fewer trades.

## Parameters

| Parameter | Submitted value | Role |
|---|---|---|
| `bandPeriod` | 120 bars | Rolling VWAP band window |
| `bandK` | 1.5 sigma | How far below VWAP counts as a stretch |
| `rsiMax` | 35 | Washed-out confirmation (RSI 14) |
| `adxMax` | 30 | Trend guard: no fading a strong trend (ADX 14) |
| `stopAtr` | 0.5 ATR | Stop distance below the lower band |
| `size` | 0.25 BTC | Fixed entry size, one position at a time |

Fixed in the graph: 30-bar post-loss cooldown, 240-bar time stop, target at
the VWAP itself.

## Limitations — what this result does not show

- The only backtest here is the deterministic synthetic sample catalog (a
  random walk). It validates that the document runs, validates with
  0 warnings, and behaves as designed; it says nothing about profitability
  on real BTCUSDT data, where mean reversion may or may not exist at the
  1-minute scale after fees.
- The tighter variant mentioned above (`bandK` 2.0, `adxMax` 25, loss cut to
  about -232 USDT on 5 positions) was an exploratory sensitivity check on
  the same synthetic data, not a second submitted result, and picking
  parameters on the evaluation sample would be overfitting. It is reported
  only to show the guards bind in the expected direction: stricter stretch
  plus stricter trend guard means fewer, less-bad trades.
- Fixed 0.25 BTC sizing ignores volatility and account equity; a production
  version should size from ATR and a risk budget, and should be re-run on
  real archived bars with the venue's actual fee schedule before any live
  use. Nothing here is financial advice.

This strategy document was prepared with AI assistance (Muse) and verified by running the validator and backtest above; every figure here is from that actual run.
