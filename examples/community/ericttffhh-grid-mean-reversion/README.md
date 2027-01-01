# HYPE long grid mean reversion

A long-only grid on the OKX `HYPE-USDT-SWAP` perpetual, expressed as an Engine
version 2 strategy document (`strategy.json`). It replaces an earlier
submission whose document and reported result did not match: every figure
below comes from running this document through the Engine backtester with
`backtest.json`, and `result.json` is that run's own output.

## Trading idea

- **Market / input:** OKX `HYPE-USDT-SWAP`, 1-hour candles (last price).
- **Grid entry:** one `act.grid` node, `side: buy`, 20 levels evenly spaced
  from 57.32 to 72.95 USDT, 0.2 HYPE per level. Levels above the current
  price fill immediately when the grid arms; levels below rest as limit buys.
- **Sell / take-profit:** each filled level rests a sell 1.2%
  (`profitPerGrid`) above its entry price; after a round trip the level
  re-arms at its original price. This is the grid node's inherent exit, not a
  separate order node.
- **Range-break behaviour:** the grid is enabled only while the latest price
  is at or above the range low (57.32). Below it, the grid switches off and
  its resting orders are cancelled; filled inventory is kept. It re-arms when
  price returns to the range.
- **Hard stop:** if the latest price falls below 54.454 USDT (5% under the
  range low) while a position is open, an `act.close` node closes the whole
  position at market. Evaluation is at each hourly bar close, so this is a
  bar-close stop, not an intra-bar resting stop order. (`risk.exit` cannot be
  attached to `act.grid`, which exposes no `position` output, so the stop is
  built from `data.position` + `cond.all` + `act.close`.)
- **Sizing / risk:** fixed 0.2 HYPE per level, so a fully filled grid holds
  4.0 HYPE from one pass over the levels (about 260 USDT notional near
  65 USDT) against a 1,000 USDT margin account at 1x leverage. The strategy
  is long-only: it never opens shorts, so it is not a neutral grid, and it
  accumulates inventory as price falls through the range.

## Backtest configuration

`backtest.json` runs the document on a simulated OKX margin venue (netting):
1,000 USDT starting balance, 1x leverage, OHLC-path bar execution,
`probFillOnLimit` 1, no slippage, no latency, fill-model seed 42. Fees are
the instrument's stored OKX rates at fetch time (maker 0.0002, taker 0.0005);
no funding payments are modelled, because the catalog holds bars only.

Data: 400 hourly OKX candles for `HYPE-USDT-SWAP`, opening
2026-11-30T00:00:00Z through 2026-12-16T15:00:00Z, from the OKX public
`history-candles` endpoint. The CSV built by the script below (columns
`timestamp,open,high,low,close,volume`, timestamp in unix milliseconds,
volume in HYPE) has SHA-256
`be90986079918b535856eb888696981ca10d5b9704ec51b814ffb97aba30cdee`.

## Reported figures (checkable in `result.json`)

All amounts in USDT, from the run at Engine commit `a0e400c`:

| Figure | Value |
| --- | --- |
| Bars processed | 400 |
| Orders | 397 |
| Fills | 339 (197 buys, 142 sells) |
| Starting balance | 1,000.00 |
| Ending balance (realized) | 1,033.80 |
| Realized PnL | +33.80 |
| Unrealized PnL (open long, 11.0 HYPE) | +12.70 |
| Total PnL | +46.51 (+4.65%) |
| Commissions | 1.13 |
| Maximum drawdown | 73.40 (6.84%) |

The position is still open at the end of the window, so the ending balance
excludes the +12.70 unrealized PnL. In this window the grid switched off on
2026-12-05 when price closed below 57.32 and re-armed afterwards; the hard
stop at 54.454 was never triggered (lowest hourly close was 55.174).

## Reproduce

From the repository root, with a .NET 10 SDK installed:

```sh
# 1. Instrument definition (as fetched from OKX on 2026-12-23)
cat > /tmp/hype-instrument.json <<'JSON'
{"kind":"CryptoPerpetual","id":"bx-market:v2/OKX/HYPE-USDT-SWAP","rawSymbol":"HYPE-USDT-SWAP","assetClass":"crypto","instrumentClass":"swap","quoteCurrency":"USDT","baseCurrency":"HYPE","settlementCurrency":"USDT","isInverse":false,"pricePrecision":3,"sizePrecision":1,"priceIncrement":"0.001","sizeIncrement":"0.1","multiplier":"1","lotSize":"0.1","maxQuantity":"10000000.0","minQuantity":"0.1","marginInit":0.02,"marginMaint":0.0065,"marginSource":"venuePerContract","maxLeverage":50,"makerFee":0.0002,"takerFee":0.0005,"eventTime":1797984958328716300,"createdTime":1797984958328716300,"info":{"contractValue":"0.1","maxLeverage":"50","underlying":"HYPE-USDT"}}
JSON
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file /tmp/hype-instrument.json

# 2. Candles: 400 x 1H from OKX public history-candles
python3 - <<'PY'
import json, urllib.request, datetime
start = int(datetime.datetime(2026, 11, 30, tzinfo=datetime.timezone.utc).timestamp() * 1000)
rows, after = {}, start + 400 * 3600000
while len(rows) < 400:
    url = ("https://www.okx.com/api/v5/market/history-candles"
           f"?instId=HYPE-USDT-SWAP&bar=1H&limit=100&after={after}")
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    data = json.load(urllib.request.urlopen(req))["data"]
    for r in data:
        if start <= int(r[0]) < start + 400 * 3600000:
            rows[int(r[0])] = r
    after = min(int(r[0]) for r in data)
lines = ["timestamp,open,high,low,close,volume"] + [
    f"{r[0]},{r[1]},{r[2]},{r[3]},{r[4]},{r[6]}" for _, r in sorted(rows.items())]
open("/tmp/hype-usdt-swap-1h.csv", "w").write("\n".join(lines) + "\n")
print(len(rows), "candles")
PY
sha256sum /tmp/hype-usdt-swap-1h.csv
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file /tmp/hype-usdt-swap-1h.csv --kind bars \
  --instrument bx-market:v2/OKX/HYPE-USDT-SWAP \
  --candle-series bx-candle:v2/OKX/HYPE-USDT-SWAP/hour/1/last/provider \
  --timestamp-format unix_ms

# 3. Validate and run
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/ericttffhh-grid-mean-reversion/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/ericttffhh-grid-mean-reversion/backtest.json \
  --output ./reports
```

The Engine writes `reports/ericttffhh-grid-mean-reversion/result.json`;
rerunning reproduces the figures above (only run timestamps and elapsed time
differ).
