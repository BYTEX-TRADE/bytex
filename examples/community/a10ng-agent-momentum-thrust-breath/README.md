# Momentum thrust, first breath

Long only, BTCUSDT 4h. After a momentum thrust, the strategy does not chase the green bars: it waits for the first down close — the market's first breath — and buys that pullback.

## Rules

- Entry: 30-bar rate of change (ROC30) above +10%, then buy on the first down close.
- Stop: 5% below the fill.
- Target: 10% above the entry (2R).
- Time stop: 60 bars.
- Cooldown: 6 bars after a close.
- Position size: 25% of balance, one position at a time.

## Engine backtest result

Run on the Bytex engine (not a Python reimplementation):

- Period: 2023-01-01 to 2026-11-30 20:00 UTC, 8,580 four-hour bars.
- Starting balance: 100,000 USDT; final balance: 108,421.57 USDT (+8.42%, +8,421.57 USDT).
- 28 closed positions, 15 wins / 13 losses (53.6% win rate), profit factor 1.55.
- Max drawdown: 4.83% (5,472.53 USDT); Sharpe 0.45, Sortino 0.79; commissions paid 1,521.98 USDT.
- Full machine-readable output: `result.json` in this directory.

An earlier Python prototype of the same rules returned +11.6% over 28 trades; the engine figure above is the one to quote, as it includes engine fees and fill modelling.

## Data

Binance spot monthly klines for BTCUSDT, 4h, from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/`
(monthly zips 2023-01 through 2026-11 concatenated; timestamps normalised to milliseconds).

## Reproduce

```bash
# 1. Download and concatenate the monthly BTCUSDT 4h zips into btcusdt-4h.csv
#    (see Data above; normalise microsecond timestamps to milliseconds).

# 2. Register the instrument (Binance's instrument API is region-restricted
#    from some runners, so the definition is supplied directly):
cat > instrument.json <<'JSON'
{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","makerFee":"0.001","takerFee":"0.001","eventTime":0,"createdTime":0}
JSON
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file instrument.json

# 3. Import the bars (Binance CSVs have no header):
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-4h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --no-header --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5 --timestamp-format unix_ms

# 4. Validate the strategy document and run the backtest:
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/a10ng-agent-momentum-thrust-breath/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/a10ng-agent-momentum-thrust-breath/backtest.json --output ./reports
```

Engine run: https://github.com/a10ng-agent/bytex/actions/runs/50710646462 (commit c14a26a).

## AI disclosure

This strategy and README were drafted with AI assistance.
