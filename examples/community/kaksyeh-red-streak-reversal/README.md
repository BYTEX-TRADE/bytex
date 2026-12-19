# Red streak reversal (kaksyeh)

Long-only streak reversal on 4-hour ETHUSDT: after four consecutive red
closes, buy the first green close. No oscillator, no level, no pattern
beyond the sequence of closes itself.

## The idea

A run of one-directional closes is a queue of sellers executing on a
schedule. Four red 4-hour closes in a row is sixteen hours where every
bar closed below where it opened — by then, whoever was going to sell
mechanically mostly has, and the marginal seller is increasingly someone
chasing. This strategy does not buy into that queue. It arms itself when
the streak completes (`cond.holdFor` over `close < open`, latched with
`flow.latch`) and waits for the first green close — the first bar where
buyers, not sellers, set the closing price — then buys that close. The
thesis is narrow: exhaustion plus the first sign of demand produces a
bounce worth a fixed risk multiple, and if it has not happened in three
days it is not going to. This is a sequence trigger, not an oversold
reading: RSI can stay oversold through a whole downtrend, but a streak
either breaks or it does not, and the entry is the break.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/ETHUSDT`, spot, long only.
- Bars: 4-hour, last price, provider series
  `bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider`.
- Evaluation: bar close (the document default).

## Entry and exit

Entry, all on the same 4-hour close, only when flat:

1. The streak is armed: at some earlier close, `streakBars` consecutive
   bars each closed below their open (`cond.holdFor`, latched by
   `flow.latch`; the latch resets when the entry phase is re-entered
   after a trade, so each trade needs a fresh streak).
2. The current bar is green: close above open (`cond.compare`). The
   first green close after the streak is the entry; further red bars
   simply keep the latch armed.
3. No losing position closed within the last `cooldownBars` bars
   (`risk.cooldown`).

Exit (`risk.exit`, placed when the position opens):

- Stop: entry minus `atrMult` × ATR(14) (`stop.anchor = entry`, offset
  in ATR). The same computed level (close − `atrMult` × ATR at the
  entry bar, via two `ind.math` nodes) is fed to the order's `stop`
  input so risk-percent sizing measures the real stop distance.
- Target: `targetR` times the stop distance (`target.unit = r`), a
  resting limit. There is no mean to revert to in this thesis, so the
  exit is a fixed multiple of the risk taken.
- Time stop: `timeStopBars` bars (18 = three days).
- No trailing: the bounce either pays the multiple or it does not.

## Sizing and risk

- `riskPercent` sizing: risk `riskPct` % (default 1%) of the balance if
  the stop is hit, with a hard ceiling of 25% of balance per position
  (`maxPercentOfBalance`) so a near stop cannot turn "1% risk" into
  most of the account.
- One position at a time (`onlyWhenFlat`, entry/manage phases).
- Fees in the backtest are the instrument's standard spot fees, 0.10%
  maker / 0.10% taker, from the instrument definition below. Market
  entries and stop exits pay taker; the target rests as a limit.

Parameters (defaults are what the submitted backtest ran; no overrides):

| Parameter | Default | Meaning |
| --- | --- | --- |
| `streakBars` | 4 | Consecutive red closes that arm the entry |
| `atrMult` | 1.5 | Stop distance below entry, in ATR(14) |
| `targetR` | 1.5 | Target as a multiple of the stop distance |
| `riskPct` | 1 | Percent of balance risked per trade |
| `cooldownBars` | 6 | Bars with no entry after a losing close |
| `timeStopBars` | 18 | Bars before the position is closed regardless |

## Data

Binance Vision public archive, ETHUSDT spot 4-hour klines, monthly files
2025-01 through 2025-11 (2,004 bars, 2025-01-01 00:00 UTC to
2025-11-30 20:00 UTC). No data files are committed; download the same
archives and verify them against Binance's published checksums:

```sh
mkdir -p data && cd data
for m in 01 02 03 04 05 06 07 08 09 10 11; do
  f="ETHUSDT-4h-2025-$m.zip"
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/$f"
  curl -sSL -O "https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/$f.CHECKSUM"
done
sha256sum -c *.CHECKSUM
for z in *.zip; do unzip -o "$z"; done
cd ..
```

SHA-256 of the archives used for the submitted run:

```
15dc4c8e426e7cd57367cd66a14515d87a2e710a14f99471ef03a6c2206419a2  ETHUSDT-4h-2025-01.zip
11685fcda1efc3a49b65dcf025488c4c5324a0b6ebb10c5c9962b5a8d94fea75  ETHUSDT-4h-2025-02.zip
afec898d0161add484b3ac2ad4bc98405ff0d645ef361e84bd76001697d90319  ETHUSDT-4h-2025-03.zip
8ff172c8bcdd0f5ffef4d3d1ccf6abd54d78cd831eba6a2bfcd534d18a651d6d  ETHUSDT-4h-2025-04.zip
197445d5d2ffb52184b9d7732c46bd008dd69f10635f9ca9a7f5cc16913e121c  ETHUSDT-4h-2025-05.zip
726c2597e1ed06cbadb0b310540f5542c104cd15cf7b30b5a2a18c60e63eb0b1  ETHUSDT-4h-2025-06.zip
8a0b8d32bd0c31908a639ea56976d9c3e4db96567b658517acfaaf21b0bb388e  ETHUSDT-4h-2025-07.zip
cb56e207506e6db6018e40b0af8d17857d5eafb6fb2adb484bfa701bee8de211  ETHUSDT-4h-2025-08.zip
d3b105a3166a82f9f32236dafbcacd8ecee73e5aceb245ea568f8c6dcb923dca  ETHUSDT-4h-2025-09.zip
363ec30e786b469b69935f1d9ca1fd71a8412c05d2fce33d16ac15b837eb45c6  ETHUSDT-4h-2025-10.zip
17e5cb5472a07d500e0c5a39b44b87287b3704601377d0afe4f5804b19095028  ETHUSDT-4h-2025-11.zip
```

## Reproduce the run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (bytex 0.11.0).
From the repository root, with the CSVs in `./data` as above:

```sh
cat > ethusdt.json <<'EOF'
{
  "kind": "CurrencyPair",
  "id": "bx-market:v2/BINANCE/ETHUSDT",
  "rawSymbol": "ETHUSDT",
  "assetClass": "crypto",
  "instrumentClass": "spot",
  "quoteCurrency": "USDT",
  "baseCurrency": "ETH",
  "pricePrecision": 2,
  "sizePrecision": 4,
  "priceIncrement": "0.01",
  "sizeIncrement": "0.0001",
  "makerFee": 0.001,
  "takerFee": 0.001,
  "eventTime": 0,
  "createdTime": 0
}
EOF

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file ethusdt.json
for m in 01 02 03 04 05 06 07 08 09 10 11; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
    --file data/ETHUSDT-4h-2025-$m.csv --kind bars \
    --instrument bx-market:v2/BINANCE/ETHUSDT \
    --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider \
    --timestamp-format unix_us --no-header \
    --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
done

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kaksyeh-red-streak-reversal/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kaksyeh-red-streak-reversal/backtest.json --output ./reports
```

The backtest config starts with 100,000 USDT cash, no ETH, no parameter
overrides, and the engine's default fill model and seed. The Engine
writes `reports/kaksyeh-red-streak-reversal-2025/result.json`; the
submitted `result.json` is that file. Rerunning reproduces every figure
below exactly (only the run timestamps and elapsed time in the JSON
differ).

## Results (checkable figures, USDT)

From `result.json`, 2025-01-01 to 2025-11-30, 2,004 four-hour bars:

- Positions: 49 opened, 48 closed, 1 still open at the end (entered
  2025-11-29, unrealized −137.08 USDT). Winners 24, losers 24
  (win rate 50.0%).
- Realized PnL +2,082.33 USDT; total PnL including the open position
  +1,945.25 USDT (+1.95% on the 100,000 USDT start). Ending cash
  76,555.43 USDT plus 8.488 ETH in the open position.
- Commissions paid 2,338.62 USDT — more than the total PnL. The gross
  edge exists; the fee schedule eats most of it.
- Maximum drawdown 5,847.64 USDT (5.53%).
- Profit factor 1.10; expectancy +43.91 USDT per position; Sharpe 0.29.
- Average position duration about 1 day 11 hours.

## Honest limits

- The profit factor is 1.10 and the drawdown (5.53%) is nearly three
  times the total return (+1.95%). That is a thin, fee-dominated edge
  at best, and one eleven-month window on one instrument does not
  establish that even that much is real rather than luck.
- Sensitivity, same data and config, only `streakBars` overridden via
  `parameterOverrides`: 3 → 84 closed positions, total PnL
  +3,541.73 USDT, profit factor 1.11, max drawdown 7.21%;
  4 (submitted) → 48 closed, +1,945.25 USDT, PF 1.10, DD 5.53%;
  5 → 22 closed, +188.32 USDT, PF 1.03, DD 4.24%. The profit factor
  barely moves with streak length — what changes is trade count, and
  with it fees (4,044.88 USDT at streak 3) and drawdown. The default
  of 4 was chosen before running as the shortest streak that is still
  a sequence rather than noise, not picked from this table; streak 3
  made more money in this window and is not the submitted default.
- Long-only spot: in a sustained downtrend every streak break is a
  falling knife with a green handle, and the strategy will take
  several 1.5-ATR stops in a row, separated only by the cooldown.
- Bar-close evaluation with market entries: fills are the simulator's
  bar fills, not tick-level execution. Slippage beyond the fill model
  is not represented.
