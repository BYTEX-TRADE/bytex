# Round-level rejection in an uptrend

A long-only strategy document (Engine version 2 JSON) built around one
observation: round numbers attract resting orders, so a pullback that reaches
a round level and is visibly rejected there, inside an established uptrend, is
a different event from an ordinary dip. The entry needs all three facts on the
same bar close; any one of them alone does nothing.

## Idea

1. **Trend filter** — Supertrend(10, 3.0) direction must be positive. No
   counter-trend dip buying, however clean the rejection looks.
2. **Location** — the close must sit above the nearest round level below it
   (step 1,000 USDT by default) and within 0.2% of it. The trade is taken at
   the level, not after price has already run away from it.
3. **Rejection** — the bar itself must be a bullish pin bar (long lower wick,
   small body): sellers pushed into the level and were refused within the
   same bar.

This is not a parameter tweak of the shipped examples: `ema-cross` follows a
cross, `breakout-retest` buys strength through a range, and `support-bounce`
waits for a range low to hold for several bars. Here the level is a round
number rather than a computed range, and confirmation is a single-bar
rejection pattern rather than a hold count.

## Market and timeframe

- Instrument: `bx-market:v2/SIM/BTCUSDT` (retarget the one `marketKey` to run
  it elsewhere).
- Input: 1-minute bars, last price, evaluated on bar close.
- Long only, one position at a time (`onlyWhenFlat`).

## Entry and exit

- **Entry**: market buy when Supertrend direction > 0, close is above and
  within `nearPercent` of the round level below, the bar is a bullish pin
  bar, and the post-loss cooldown is not active.
- **Stop**: 0.6% below the fill (`risk.exit`, percent anchor).
- **Target**: 1.0% above the entry (about 1.67x the stop distance).
- **Time stop**: 180 bars (3 hours of 1-minute bars).
- **Cooldown**: no new entry for 60 bars after a losing position closes.

## Position sizing and risk

Fixed 0.1 BTC per trade. At the sample catalog's ~50,000 USDT price that is
roughly 5,000 USDT notional, so a stop-out costs about 30 USDT before fees —
0.003% of the 1,000,000 USDT starting balance in the supplied configuration.
Size is a parameter; nothing in the document scales it up after losses.

## Parameters

| Parameter | Default | Meaning |
| --- | --- | --- |
| `roundStep` | 1000 | Round-level spacing in USDT |
| `nearPercent` | 0.2 | Max distance above the round level, % |
| `supertrendPeriod` | 10 | Supertrend ATR period |
| `supertrendMultiplier` | 3 | Supertrend band multiplier |
| `size` | 0.1 | Trade size in BTC |
| `stopPercent` | 0.6 | Stop distance, % below the fill |
| `targetPercent` | 1.0 | Target distance, % above the entry |
| `timeStopBars` | 180 | Close after this many bars |
| `cooldownBars` | 60 | No entry for this many bars after a losing close |

## Reproduce the run

Engine commit this was prepared against:
`a0e400c3438e29dd0839bca6b081491c097606b2`. Requires the .NET 10 SDK
(`global.json` pins 10.0.100, roll-forward latest feature).

Data: the deterministic sample catalog the examples ship, generated with
`TestData.RandomWalkBars`, seed 7, start price 50,000 USDT, from
2025-01-01T00:00:00Z — every machine produces the same 20,000 one-minute bars,
so no data files need redistributing. Fees come from the sample instrument
(maker/taker 0.001). Starting balances: 1,000,000 USDT and 10 BTC, cash
account on the SIM venue.

From the repository root:

```sh
# 1. Validate the document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/djhoesaputera-roundlevel-rejection/strategy.json

# 2. Write the deterministic sample catalog (20,000 one-minute bars)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Run the backtest; the Engine writes reports/<run-id>/result.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/djhoesaputera-roundlevel-rejection/backtest.json \
  --output ./reports
```

## Results

Run for real on 2026-12-18 (Linux x86_64 cloud VM, .NET SDK 10.0.405, engine
commit above):

- `documents validate`: **valid (0 warnings)**.
- Backtest over the 20,000-bar deterministic sample catalog
  (2025-01-01T00:01Z to 2025-01-14T21:20Z), 2.93 s of engine time.
- **Orders 169, positions 53 (53 closed, 0 open), win rate 64.2%
  (34 winners / 19 losers), average duration 1 h 56 m.**
- **USDT: start 1,000,000.00, end 1,000,593.27, PnL +593.27 (+0.06%),
  fees 776.72, maximum drawdown 250.53 USDT (0.03%), profit factor 1.55,
  expectancy +11.19 USDT per position.** BTC balance unchanged at 10.
- The Engine's `result.json` from this run is included in this directory.

The synthetic random walk has a slight upward drift by construction, and a
trend-filtered long strategy is exactly the shape that flatters it; profit on
this catalog says nothing about live markets, where round levels on a real
venue may behave differently. The point of the run is that the document
validates, trades only at the stated location, and respects its
stop/target/time-stop/cooldown rules. No real-money trading was done.

Disclosure: AI assistance was used to draft the document and this README;
every command above was run and every figure verified on the author's
machine before submission. Participant: djhoesaputera (DoraHacks hackathon,
Community strategy track).
