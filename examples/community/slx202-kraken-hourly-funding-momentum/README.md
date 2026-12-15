# Kraken hourly funding momentum

This compiled strategy follows breakouts in Kraken Futures `PF_XBTUSD`, a linear BTC perpetual settled in USD. Its hypothesis is that a breakout has a better chance of continuing when hourly funding starts to move with price while the cost of holding the trade is still modest. A rising price can qualify even when funding is negative, provided funding is rising relative to its own history. A high absolute funding rate blocks a new trade.

## What happened in the backtest

The account grew from **100,000.00 to 102,127.17 USD** over 348 days. Trading after fees contributed 2,113.39 USD and hourly funding added 13.78 USD. All positions were closed at the end. [The raw CLI report](result.json) includes the fills, account history, hourly equity and funding ledger.

| Direction | Trades | Wins / losses | Gross price P&L | Fees paid | Net price P&L | Funding rows | Net funding | Account change |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Long | 9 | 4 / 5 | −1,414.23 | 167.54 | −1,581.77 | 408 | +8.89 | −1,572.88 |
| Short | 8 | 4 / 4 | +3,804.70 | 109.54 | +3,695.16 | 220 | +4.89 | +3,700.05 |
| Total | 17 | 8 / 9 | +2,390.47 | 277.08 | +2,113.39 | 628 | +13.78 | **+2,127.17** |

Amounts are USD. The unrounded gross from signed fills was 2,390.4704 USD. There were 387 funding credits worth 40.24 USD, 227 debits worth 26.46 USD and 14 settlements that rounded to zero cents. The 38 orders produced 34 taker fills. Thirteen stops filled and four were canceled after a market exit. There were no faults, liquidations or volume-limited fills.

| Measure | Result |
| --- | ---: |
| Account return including funding | 2.12717% |
| Maximum drawdown on hourly equity plus cumulative funding | 1,983.70 USD (1.982848%) |
| Bytex position return after fees | 2.11339% |
| Bytex maximum drawdown | 1,995.76 USD (1.994897%) |
| Sharpe / Sortino on Bytex daily returns | 0.697562 / 1.633059 |
| Profit factor / expectancy | 1.668059 / 124.317059 USD |
| Win rate / mean holding time | 47.058824% / 37 h 42 min 21 s |
| Largest winner / loser after fees | +3,079.37 / −505.78 USD |

At this engine revision, `currencies[0].endingBalance` includes funding. The position statistics and `equityCurves.USD` include commissions and exclude funding. The verifier reconstructs each hourly equity point from trades and adds all funding through that hour to measure the account drawdown.

**The result depends heavily on one trade.** The June 1–4 short made 3,079.37 USD after fees and paid 7.87 USD in funding. The other 16 trades together lost 944.33 USD including funding. Long positions lost money in aggregate. This is one historical sample with no holdout. It provides little evidence about performance in a different market.

## Trading rules

1. **Price and volatility.** Build complete four-hour UTC blocks from hourly last-trade candles. At a four-hour boundary compare the close with the prior 18 blocks' highest high and lowest low. A long requires a close above the high and a seven-day rise of at least two ATRs. Reverse both tests for shorts. ATR is the simple average of the prior 14 four-hour true ranges and must measure 0.3% to 3.5% of the close. The signal block is excluded from the channel and ATR.
2. **Funding direction.** Let `D`, `W` and `R` be mean realized hourly relative rates over 24, 168 and six hours. Velocity is `R` minus the mean over the preceding six hours. A long requires positive `D − W`, `R − W` and velocity. A short requires all three negative. Block either side when the latest rate or `R` reaches 0.000025 in absolute value (0.25 basis points per hour).
3. **Size and protection.** Hold one net position. Size an IOC market entry against the lesser of free USD and marked equity. Budget 0.5% for a 2.5 ATR stop, two taker fees and two ticks of slippage, cap notional at 50% of the budget base and round down to 0.0001 BTC. Place a reduce-only stop on fill. Gaps, funding and execution can exceed the budget.
4. **Manage each hour.** Trail the best close since entry, seeded by the fill, by 3.5 ATRs. Switch permanently for that trade to 1.25 ATRs on the heat condition above or when velocity or `R − W` moves against the position by at least 0.000010. Twelve trades switched. A stop only tightens. Exit at market if the proposed stop is already crossed or protection fails. Wait at least four hours after closing before entering again.
5. **Guard the account.** Flatten and halt at an 8% drawdown from peak marked equity, measured on synchronized hourly updates. The configured `flatAt` ends trading at the last close. A missing candle resets price history. A missing rate prevents a decision at that hour, and the next update resets the 168-hour warm-up and closes any remaining position. The resting stop stays active during a gap. More than two hours without funding triggers a stale-data exit on a bar.

## Inputs and execution

The run covers **2025-12-31 00:00 through 2026-12-14 00:00 UTC**, inclusive by event time. Bytex revision `a0e400c3438e29dd0839bca6b081491c097606b2` loaded 8,353 hourly bars and 8,349 funding updates for `bx-market:v2/KRAKEN/PF_XBTUSD`. There were 16,702 dispatches. The four absent funding timestamps in 2026 were February 4 at 12:00, February 13 at 18:00, May 9 at 06:00 and October 30 at 03:00 UTC. No rate was filled forward or invented.

- On December 15, 2026, the verifier used the public Bytex Kraken Futures adapter to load the [contract and margin levels](https://futures.kraken.com/derivatives/api/v3/instruments), hourly trade candles and [v4 historical funding](https://futures.kraken.com/derivatives/api/v4/historicalfundingrates?symbol=PF_XBTUSD). It uses `relativeFundingRate`. The [Kraken contract specifications](https://support.kraken.com/articles/4844359082772-linear-multi-collateral-derivatives-contract-specifications) explain the distinction between relative and absolute rates.
- [The configuration](backtest.json) uses all eight published USD notional tiers. The first starts at 1% initial and 0.5% maintenance. The account's 2× leverage imposes a 50% initial margin floor. Positions stayed in tier one. The adapter's 0.02% maker and 0.05% taker rates match the zero-volume tier of the [linear multi-collateral rebate schedule](https://futures.kraken.com/derivatives/api/v3/feeschedules). These terms are a fixed snapshot throughout the run.
- The venue walks each hourly OHLC path with a 5% volume cap, one adverse tick on market fills, seed 10 and zero latency. Resting stops match before funding. `SimulatedExchange.ProcessFundingRate` books `−signed BTC × hourly close × relative rate` in USD, rounded to cents with ties to even. The strategy acts after both events. The simulator uses the last trade price and same-close execution. Live index pricing, funding accrual, spread, latency and intrabar order can change the outcome.

## Reproduce and verify

Use the .NET 10 SDK (tested with 10.0.405) and a checkout that contains this directory. Start PowerShell at the repository root. No API key is required. The example creates a fresh directory outside the checkout, and the verifier resolves `./catalog` there. Keep that directory for offline replay. Kraken serves a rolling funding history, so once the first date drops out, reproducing this exact window requires a saved copy of the original catalog.

```powershell
$project = (Resolve-Path 'examples/community/slx202-kraken-hourly-funding-momentum').Path
$config = Join-Path $project 'backtest.json'
$work = Join-Path ([IO.Path]::GetTempPath()) ('kraken-' + [guid]::NewGuid().ToString('N'))
$out = Join-Path $work 'artifacts'
$flags = @('-c', 'Release', '-m:1', '-p:UseSharedCompilation=false', '-nr:false', '--artifacts-path', $out)
dotnet build src/Bytex.Cli/Bytex.Cli.csproj @flags
dotnet build "$project/verify/Verify.csproj" @flags
$cli = "$out/bin/Bytex.Cli/release/bytex.dll"
$plugins = "$out/bin/Slx202KrakenHourlyFunding/release"
$verify = "$out/bin/Verify/release/Verify.dll"
dotnet $verify fetch $config $work
dotnet $verify check $config $work $cli $plugins
```

Building the verifier builds its plugin project reference. For a single CLI run against that catalog, use the same variables and working directory.

```powershell
Push-Location $work
try {
    dotnet $cli --plugins $plugins backtest --config $config --output ./reports
} finally {
    Pop-Location
}
```

The single run writes `$work/reports/slx202-kraken-hourly-funding-momentum/result.json`. For an offline check, point `$work` at the saved catalog's parent and repeat only the `check` command with the built paths.

### Data identity and replay checks

The verifier hashes UTF-8 rows with LF endings, first the bars in close-time order (`nanoseconds,open,high,low,close,volume`), then the rates (`nanoseconds,rate` with invariant `G29` formatting). It refuses changed timestamps, OHLC values or rates, and compares the full data before and after Parquet storage. A second fetch differed in 39 candle volumes by one 0.0001 BTC step apiece. Kraken can return slightly different decimal representations and the adapter rounds volume down. The verifier reports a different volume checksum, keeps the actual volumes, and requires the full trading output to match the submitted run.

| SHA-256 input | Digest |
| --- | --- |
| Original hourly OHLCV and rates | `0d230fd2f8525657ff59180906ff8f70f5708caef34de4d4d7bbc1dfd546b09f` |
| Hourly OHLC and rates, omitting volume | `ae56c1aec9f91aa96e694d9346f68f8780cf7de67cde5dff1c1577e3397ef9d2` |
| Trading report bytes on Windows | `3646fdb329815237211d8bd9dbdb9ef13210d368956d40972b569268c7d8a270` |
| Final strategy history | `4a8427124366fce19eb48ad360c71ec5af9b4c83077226f1b27eac3be72761e1` |

`check` launches two independent CLI processes and compares the six raw CSV files byte for byte. The engine writes fresh `runStarted`, `runFinished` and `elapsedSeconds` values, so the full JSON files differ. For the trading digest the verifier replaces only those three numeric tokens with zero in memory. The checked-in JSON is the unedited CLI output. Comparison to the checked-in file also accommodates Git line endings.

The verifier then replays the same data in process. It checks every USD payment against the published rate, live quantity, price and account event, and independently rebuilds the equity curve. A separate run saves, detaches, replaces and reloads the strategy seven times while the exchange and cache stay alive. The checkpoints cover a partial candle, both sides of a funding gap, a short, a flat account and two points during long exposure. Every saved state, final state and trading report must match. With funding removed the strategy placed zero orders. Lowering the drawdown limit to 0.51% halted it after one trade.

**AI disclosure.** OpenAI Codex assisted with the strategy design, C# implementation, verification and documentation. The public Kraken adapter supplied the observations and the Bytex CLI generated the report.
