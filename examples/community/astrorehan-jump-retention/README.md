# Jump Retention

**Did a large daily gain survive long enough to matter?** A coin must spend ten days above a floor after its largest one-day rise. A breach disqualifies the original jump even if the price recovers. The replay earned +27.01% with the floor and +6.60% when the rule forgot prior breaches.

![Cumulative equity return with jump retention and without the floor check, above BTC and TRX holding periods](replay.png)

## Signal

1. Among the last 42 daily price changes, find the largest positive percentage move. Keep the earliest in a tie. Let the closes before and after the move be A and B. Wait for at least ten further daily closes, the whole number of days in a quarter-window rounded down.
2. No midnight close since the jump may be below **2AB / (A + B)**. This harmonic mean is the break-even sale price for equal cash amounts invested at A and B before fees. It sets a reference level only. The strategy makes no purchase on the jump itself.
3. Today's close must exceed B and the 42-day return must be positive. Buy the stronger qualifying 42-day return on a new signal. Exit at or below the mean of the last 42 closing prices or on the common trailing rule below. The jump floor only governs entry.

The first control keeps the wait and the test against B but forgets breaches. The plain momentum control drops the whole jump test. The same holding and exit rules apply to both.

**A decision to inspect.** BTC moved from 76,322.42 to 82,615.22 USDT on the day ending 10 April 2025. Its subsequent low at midnight was 79,607.30, just above the 79,344.24 floor. Eleven days later the close of 85,179.24 qualified. The trade earned 836.34 USDT. The same test on TRX on 7 October lost 178.67 USDT the next day.

Six of the nine completed positions were in TRX. Increasing the window to 49 days lowered the net return to 11.99% and raised drawdown to 13.62%.

## Orders and risk

Binance spot in configuration order, **BTCUSDT, TRXUSDT**. Use a dedicated cash account with 10,000 USDT and no other holdings. Read completed hourly bars from 23 September 2024 for warmup. Trade from 1 January 2025 through 30 November 2026 UTC. The scheduled final sale is at 00:00 UTC on 1 December 2026.

- Decide at 00:00 UTC after all markets close. Resolve equal positive scores in configuration order. Hold at most one asset. Never add to it, borrow, sell short or earn interest on cash. Only a new winner can trigger a buy. The previous decision must have selected a different market or none. Warmup and invested days count.
- Sell on the signal rule above or a decline of at least 12% from the highest midnight close since the entry decision. This test runs once a day. A gap or delayed execution can produce a larger loss.
- Commit 50% of available cash by the execution mark. The quantity stays fixed until exit. Size at the delayed close, round down to lots of 0.00001 BTC, 0.1 TRX and skip buys below 5 USDT. Simulated ticks are 0.00001 USDT for TRX and 0.01 USDT otherwise. Execution prices and fees can move actual cost above the nominal allocation.
- Wait one hour after each signal. A missed buy expires. An exit waits for an aligned liquid hour. A missing midnight resets signal history. The trailing check resumes at the next common midnight. Ignore provisional, stale and duplicate updates in the strategy.
- Market orders pay 10 basis points (0.10%) per fill. Use OHLC path, seed 42, zero probability of an extra tick, and a cap of 10% of hourly volume. A new buy pays halfway from close to high, a sale halfway to low. A remainder can fill at later opens. Cancel any unfinished purchase on an exit. A scheduled closing sale needs only the held market. Verify that the replay ends flat.

## What the replay shows

The [Engine report](result.json) ends flat at **12700.67541271 USDT**, after 106.69849609 USDT in commissions. 6 of 9 positions were profitable. Return is cumulative after costs. Drawdown is the largest percentage decline from any earlier peak of hourly marked equity.

| Change from the main run | Fills | Closed | Net return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Jump Retention | 18 | 9 | +27.01% | 7.58% |
| Forget the floor | 28 | 14 | +6.60% | 14.65% |
| Plain momentum | 46 | 23 | -9.69% | 17.00% |
| 30 bp per fill | 18 | 9 | +24.73% | 7.97% |
| Six-hour delay | 18 | 9 | +27.46% | 7.89% |
| 30 bp and six-hour delay | 18 | 9 | +25.18% | 8.27% |
| 1% participation | 19 | 9 | +27.02% | 7.57% |
| 35 days | 18 | 9 | +27.71% | 9.27% |
| 49 days | 20 | 10 | +11.99% | 13.62% |

[Trade ledger](trades.csv) · [Scenario results](runs.csv) · [One- and two-position omissions](omissions.csv)

Omitting each completed position in turn left at least **+16.92%**. Omitting every pair in turn left at least **+7.90%**. These 45 counterfactuals hold other trade dates fixed, then resize and charge fees again. They describe concentration, with no predictions about missing a signal in real trading.

**Selection matters.** The rule is one of five choices from a retrospective search. The initial grid had 3,120 configurations, followed by 2,460 focused rows and 160 regime variations. These overlap. Nearby settings and controls also informed selection. This period was visible during selection. The fixed universe includes surviving assets. No queues, order book depth, taxes or exchange outages are modeled. The C# plugin accepts backtests only.

## Reproduce from the BYTEX repository root

Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Use .NET 10, Python 3.11+ with the standard library, and a POSIX shell. Tested on Linux with SDK 10.0.116. No account, API keys or additional packages are necessary. Fetching the public candles requires internet access on the first run.

```sh
sh examples/community/astrorehan-jump-retention/verify.sh
```

The script builds the [plugin](JumpRetention.cs) and CLI, runs [synthetic checks](Checks.cs), verifies the inputs, prepares the catalog and runs 10 CLI scenarios. Add `--primary` to run just the submitted replay after the synthetic checks. The full script verifies the reversed feed order and every CSV above. The [decimal reference](audit.py) derives the [signal](Signal.cs) independently from the candles, checks every order, fill, commission and hourly equity point and requires zero open inventory. The main and reversed reports must equal the saved JSON after excluding only `runStarted`, `runFinished` and `elapsedSeconds`. The 107 assertions include 17 synthetic engine paths covering late or missing bars, partial orders, canceled remainders and exits at the end.

[fetch.py](fetch.py) fetches 54 monthly [Binance spot archives](https://github.com/binance/binance-public-data) at `1h`, September 2024 through November 2026. It verifies both the publisher's and the [pinned ZIP digests](months.sha256), converts millisecond and microsecond open times to the next hourly boundary and checks [normalized digests](hourly.sha256). Each market supplies 19,704 consecutive hours. The [configuration](backtest.json) uses 19,176, including warmup.

To build and load the primary configuration manually on a fresh checkout, run the following commands. Omit the catalog build if both catalogs already exist.

```sh
ex=examples/community/astrorehan-jump-retention
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/JumpRetention.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The CLI writes `$ex/obj/manual/jump-retention/result.json`. Compare its `currencies` entry for USDT, `trades`, `fills` and `equityCurves.USDT` with the submitted report.
