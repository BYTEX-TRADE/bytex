# EMA200 regime breakout-or-retest (paper)

Original paper-trading strategy by Erick (@MikeSun88), adapted from his manual
paper rules. **Backtest/paper only — no live-trading claim, no performance claim.**

## Idea
Trade only in a fixed session window, only with the long-term trend, and only
on one of two clean triggers. Everything else is a pass.

- Market / input: SIM BTCUSDT, 15-minute bars (`strategy.json`).
- Entry window: Mon/Wed/Fri 12:00–14:00 UTC (= 21:00–23:00 JST), bar-close judged.
- Regime filter: close above EMA200. Momentum cap: RSI14 < 70.
- Setup A (breakout): close crosses above the prior 20-bar range high.
- Setup B (retest reclaim): close crosses back above EMA21 while EMA21 > EMA200.
- One position at a time (`onlyWhenFlat`, entry/manage phases).
- Sizing: risk 0.5% of balance per trade, notional capped at 25% of balance.
- Exit: stop below the 20-bar range low less 0.5×ATR14; target +2R;
  stop moved to breakeven after +1R (`risk.exit` trail).

This is not a parameter tweak of the shipped examples: it combines a session
window, an EMA200 regime gate, and two distinct triggers (range breakout OR
EMA21 reclaim) in one document.

## Reproduce (reviewer / owner, from repo root)
```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mikesun88-ema200-breakout-retest/strategy.json

# 2. Dataset used for the submitted result.json: Coinbase Exchange public
#    BTC-USD 15-minute candles, 2026-09-22T00:00Z to 2026-12-21T00:00Z,
#    8,634 bars, imported as SIM/BTCUSDT (USD prices treated as USDT in SIM).
#    CSV sha256: cfff2aa9871c88fdda2896b406bfdf9caa3f0927b84c5f5f30dfba9b35122730
#    bytex catalog import-csv --path ./catalog --file <btcusd-15m.csv> --kind bars \
#      --instrument bx-market:v2/SIM/BTCUSDT \
#      --candle-series bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider \
#      --timestamp-format unix_ms

# 3. Run the backtest; engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mikesun88-ema200-breakout-retest/backtest.json \
  --output ./reports
```
Starting balance in `backtest.json`: 25,000 USDT (paper account size).
Record the engine commit, dataset source/period/checksum, and copy the
engine `result.json` into this directory before submitting. Check figures a
reviewer can verify: fills, final account value (USDT), maximum drawdown.

## Engine verification (2026-12-22)
- Engine commit: `9a6856b11a0cf7aad80eb03e0866953200437563`, .NET SDK 10.0.100,
  Ubuntu 24.04.5 LTS x86_64.
- `documents validate` on strategy.json: **valid (0 warnings)**.
- Engine backtest over the dataset above (8,634 bars, start 25,000 USDT):
  15 orders, 5 closed positions (1 winner / 4 losers, 20.0% win rate),
  ending balance **24,900.66300949 USDT**, PnL **-99.33699051 USDT (-0.40%)**,
  fees 62.24030779 USDT, max drawdown 225.93048897 USDT (0.90%),
  profit factor 0.44. Full engine output in `result.json`.
  Honest read: small sample, negative on this window — execution proof,
  not a performance claim.

AI disclosure: AI (Muse) helped draft this document, config and text at the
account owner's direction; the owner reviews and submits personally.
