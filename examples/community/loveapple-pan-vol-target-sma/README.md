# Volatility-tiered SMA 50/200 trend strategy

Long-only trend following with volatility-tiered entry sizing. No
leverage, one position, spot. Submitted for the DoraHacks hackathon
community strategy track by @loveapple-pan.

## Idea

A plain SMA trend rule holds full size through volatility spikes.
This strategy asks whether scaling exposure down when volatility is
high improves the risk profile. It is a drawdown-control study, not
a return-maximisation claim: in a long bull market the reference
backtest lags buy-and-hold on raw return.

The reference design sizes continuously,
`weight = min(1, 12% / realized_vol_20)`, with a 5% rebalance band.
The document format has no continuous weight or rebalance band, so
this entry adapts it honestly: entry size is tiered by ATR(20) as a
percent of price, which approximates the continuous weight and, like
the band, avoids constant resizing. The tiers are the adaptation,
not a claim of equivalence.

## Rules

- **Trend gate:** enter only when SMA(50) crosses above SMA(200) at
  bar close; exit to cash when SMA(50) crosses below SMA(200).
- **Volatility tiers at entry** (ATR(20) / close × 100):
  - calm (< 0.15%): buy 60% of balance
  - mid (0.15% – 0.30%): buy 35% of balance
  - turbulent (≥ 0.30%): buy 15% of balance
  Sizing never exceeds the tier cap (`maxPercentOfBalance`), so the
  overlay only de-risks, never levers.
- **Exit:** `act.close` on the downward cross. No trailing stop —
  tested in the reference backtest, unstable across assets,
  deliberately excluded.
- One position at a time (`onlyWhenFlat`).

## Files

- `strategy.json` — strategy document (version 2 format)
- `backtest.json` — engine backtest configuration
- `result.json` — the engine's own JSON result from that configuration
- `README.md` — this file

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`,
.NET SDK 10.0.405, Ubuntu 24.04.5 LTS x86_64 (VM), run 2026-12-19.

The backtest uses the engine's deterministic synthetic sample catalog
(no external data, nothing to redistribute):

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 30000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/loveapple-pan-vol-target-sma/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/loveapple-pan-vol-target-sma/backtest.json \
  --output ./reports
```

Market: SIM BTCUSDT, 1-minute bars, 30,000 bars
(2025-01-01T00:01Z → 2025-01-21T20:00Z in catalog time).
Starting balances 1,000,000 USDT + 10 BTC, cash account, engine
default fill/fee model. Parameters: fast 50, slow 200, ATR 20,
tier thresholds 0.15% / 0.30%.

## Engine results (real output)

- `documents validate`: **valid, 0 warnings** (with `--catalog`).
- Backtest (`result.json`, checkable figures): 134 orders,
  67 positions (66 closed, 1 open), win rate 68.2% (45/21),
  USDT total PnL +334,100.96 (+33.41%), fees 70,056.92,
  max drawdown 14,607.72 (1.29%), profit factor 7.38,
  ending USDT balance 866,096.20, ending BTC 13.21.

**Read those numbers with the data in mind:** the sample catalog is a
synthetic random walk that trends strongly upward over the window
(price roughly 57k → 145k), so absolute PnL, Sharpe and win rate say
almost nothing about live performance. They are included because the
track asks for the engine's result from the submitted configuration,
and rerunning the commands above reproduces them.

## Independent reference backtest (not engine output)

The logic was first evaluated in a zero-dependency Python reference
implementation on SPY/QQQ daily data (2016-12-19 → 2026-12-18,
out-of-sample 2023-12-15 → 2026-12-18, parameters fixed a priori,
signals effective next bar, 5bp turnover cost): SMA 50/200 with the
continuous volatility target cut max drawdown vs plain SMA
(SPY −18.76% → −13.04%, QQQ −22.77% → −14.29%) and raised Sharpe
(0.73 → 0.81; 0.58 → 0.70) at some CAGR cost. The 5% rebalance band
cut weight changes ~77–79% out of sample with no Sharpe loss.
Equity-ETF numbers do not transfer to crypto pairs; only the logic
does. Past backtest performance does not predict future results.

## AI disclosure

Yes — AI-assisted design, document drafting and report writing.
Everything reported above was compiled, validated and run locally by
the participant; engine figures are the engine's own output, and the
reference figures come from running the reference implementation.
