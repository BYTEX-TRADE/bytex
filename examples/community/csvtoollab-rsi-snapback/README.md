# RSI snapback with trend guard

Long-only mean reversion on BTCUSDT, 60-minute bars. The idea: oversold
readings are only worth buying when the larger trend is still up, so the
strategy combines an RSI trigger with an EMA trend guard instead of buying
every dip in a downtrend.

## Rules

- Entry (flat only): RSI(14) below 30 **and** close above EMA(200).
- Stop: 20-bar range low (excluding current bar) minus 0.5 x ATR(14).
- Target: 3R. No trailing stop (a breakeven trail cut winners in testing).
- Time stop: 120 bars.
- Sizing: risk 0.5% of balance per trade, notional capped at 10% of balance.
- One position at a time (entry/manage phases).

All values are document parameters (`rsiPeriod`, `rsiEntry`, `trendPeriod`,
`lookback`, `bufferAtr`, `riskPct`) and can be swept without editing nodes.

## Validate and run

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/csvtoollab-rsi-snapback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/csvtoollab-rsi-snapback/backtest.json --output ./reports
```

`backtest.json` expects a local catalog at `./catalog-real` with SIM BTCUSDT
60-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider`) and
100,000 USDT starting balance.

## Engine result (submitted result.json)

Data: real BTCUSDT 1h klines from Binance public data API
(data-api.binance.vision), 8,760 bars, 2025-12-28T18:00Z to
2026-12-28T17:00Z, imported into a SIM catalog. CSV sha256:
cab3ef2df19445f83ca0095af40d679449be07cbadacebfcf909191eeec86b5d.
BTC fell from about 87,600 to about 48,600 USDT over the window, so this
is a down-market test for a long-only strategy.

Engine run (validate: valid, 0 warnings): 25 orders, 8 positions
(7 closed, 1 open), win rate 57.1% (4W/3L), PnL -327.75 USDT (-0.33%)
on 100,000 USDT, fees 150.39 USDT, max drawdown 702.55 USDT (0.70%).
Figures a reviewer can check in result.json: fills, final balances and
maximum drawdown. The strategy lost a little in a -45% market while
staying mostly flat; that capital-preservation behaviour is the point,
not a profit claim.

## Independent logic check (not an engine result)

`independent_backtest.py` re-implements the rules above in plain Python and
runs them on seeded synthetic data (seed 42, 6,000 hourly bars, regime
switching drift, 0.1% fee per side) so the logic can be checked without the
engine:

```sh
python3 independent_backtest.py
```

Result (`independent_result.json`): 7 trades, 1 win (14.3%), net
-336.97 USDT on 100,000 USDT, max drawdown 483.90 USDT, exits 6 stop /
1 target / 0 time. The synthetic series has no real mean-reversion edge, so
a small loss is the honest outcome; the point of the check is that entries,
stops, targets and sizing behave as documented. Do not treat these figures
as expected live performance.

## Notes

- AI assistance was used to write the document and the Python check; the
  rules and parameters were reviewed and the check was run before
  submission.
- Long only, spot-safe: no shorting, no leverage.
