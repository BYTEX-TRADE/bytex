# DepthWedge: depth-weighted order book signal on OKX BTC-USDT-SWAP

**What it does.** Every 30 s it reads 25 book levels per side. It enters in the direction shared by a two-hour depth-weighted price wedge and a two-hour order flow imbalance, only when recent price moves are large. It rests a post-only order, holds at most two hours, and is flat every night.

**Result: it does not make money out of sample.** On the 36 pre-registered days of 2024-2026 it lost **268.97 USDT (-2.69 %)**: 164 round trips, profit factor 0.93, max drawdown 878 USDT, daily t -0.44. The gross edge fell from 24 to 5 bps per trade, below the 7 bps cost. We do not recommend trading it. Results are in section 8.

**The in-sample evidence was already weak.** In sample (12 days of 2023) it made +573.59 USDT on 10 000 USDT after fees and funding (36 round trips, profit factor 2.54, daily t 2.13). The point was selected from 144 trials; its Deflated Sharpe Ratio is **0.066**. It also breaks one of the project's own search rules: two neighbouring parameter values lose money (section 5). Buy and hold did better over the same days (+9.74 % against +5.74 %, both compounded over those 12 days only, not the 2023 return).

Sections 1 to 7 were committed before the out-of-sample run (freeze commit `a185ac6`). Strategy source, `backtest.json` and `configs/` have not changed since.

This work was AI-assisted.

| Item | Value |
| --- | --- |
| Market | OKX BTC-USDT-SWAP, linear perpetual |
| Input | Trades, 25-level book snapshots and funding, on a 30 s grid |
| Engine | BYTEX, engine source unmodified from commit `0cc833d` |
| Strategy | C# plugin, `src/DepthWedge` |
| Account | 10 000 USDT, leverage 1, netting; maker 2 bps, taker 5 bps; latency 1 s |

## 1. Idea and literature

A book with more size on the bid than on the ask places a size-weighted price above the mid. Changes in resting size and price add up to an order flow imbalance. The hypothesis, written before the first profit-and-loss run, was **continuation**: when both stay one-sided for two hours, price keeps going that way. Round trips cost about 7 bps, so the strategy stays out unless recent moves are large.

| Reference | What it is used for here |
| --- | --- |
| Cont, Kukanov & Stoikov (2014), *The price impact of order book events*, Journal of Financial Econometrics 12(1), 47-88 | Definition of order flow imbalance (OFI) |
| Xu, Gould & Howison, *Multi-level order-flow imbalance in a limit order book*, Market Microstructure and Liquidity 4(3-4), 1950011 (online 2020; arXiv 1907.06230, 2019) | OFI on several levels |
| Stoikov (2018), *The micro-price*, Quantitative Finance 18(12), 1959-1966 | Inspiration for the wedge. The wedge is **not** Stoikov's estimator |
| Cartea, Donnelly & Jaimungal (2018), *Enhancing trading strategies with order book signals*, Applied Mathematical Finance 25(1), 1-35 | Book imbalance as a trading signal |
| Constantinides (1986), *Capital market equilibrium with transaction costs*, Journal of Political Economy 94(4), 842-862 | Costs call for trading rarely: the move-size gate and the cooldown |
| Moallemi & Yuan, *A model for queue position valuation in a limit order book*, working paper, Columbia Business School | Queue position has value: the resting order tracks size ahead |
| Lehalle & Mounjid (2017), *Limit order strategic placement with adverse selection risk and the role of latency*, Market Microstructure and Liquidity 3(1), 1-34 | Cancelling a passive order when the book turns against it (QueueShield) |
| Easley, López de Prado & O'Hara (2012), *Flow toxicity and liquidity in a high-frequency world*, Review of Financial Studies 25(5), 1457-1493 | Toxic-flow concept. QueueShield uses a simple aggressor imbalance, not their VPIN |
| Bailey & López de Prado (2014), *The deflated Sharpe ratio*, Journal of Portfolio Management 40(5), 94-107 | Correction for selection among many trials |
| Kyle (1985), *Continuous auctions and insider trading*, Econometrica 53(6) | Price impact and depth: motivated a rejected variant (family A) |
| Næs & Skjeltorp (2006), *Order book characteristics and the volume-volatility relation*, Journal of Financial Markets 9(4), 408-432 | Book shape: motivated the same rejected variant |
| Frey & Sandås (2017), *The impact of iceberg orders in limit order books*, Quarterly Journal of Finance 7(3) (CFR Working Paper 09-06, 2009) | Hidden liquidity: background for a rejected variant (family B) |

## 2. Data and grid

Tardis.dev publishes the first day of each month for download without an API key. The in-sample (IS) set is the 12 such days of 2023. The OOS set is the 36 such days of 2024-01 to 2026-12. Funding comes from OKX public files. Raw data is not redistributed; `DATA_MANIFEST.json` records URLs, sizes and SHA-256 hashes.

- Grid point `T` covers `(T-30s, T]` on the exchange timestamp.
- Book: the last 25-level snapshot of the interval. Trades: one record per aggressor side and exact price per interval. Nothing is forward-filled.
- **The book is thin in price.** In 2023, 25 levels reach a median of about 1.6 bps from the touch. This is "depth" in levels, not in price.
- In 44 % of 30 s steps the previous touch is no longer in the visible ladder.
- The raw tape misses volume in bursts: 11 % of the day on 2023-10-01, 0 to 3.4 % on the other IS days.

## 3. Signal

All sums are computed from the book at `T`. Level `L = 0..24` has weight $w_L = 1/(1+L)$. A level counts when it exists on both sides; for OFI it must also exist on both books.

**Wedge** (depth-weighted imbalance price minus mid), with bid $(b_L, q^b_L)$, ask $(a_L, q^a_L)$ and mid $m$:

$$W_T=\frac{\sum_L w_L\,(a_L q^b_L + b_L q^a_L)}{\sum_L w_L\,(q^b_L+q^a_L)} - m_T$$

**Multi-level OFI**, level by level between consecutive books (primes mark the previous book):

$$e_L=\mathbb{1}[b_L\ge b'_L]\,q^b_L-\mathbb{1}[b_L\le b'_L]\,q'^b_L-\mathbb{1}[a_L\le a'_L]\,q^a_L+\mathbb{1}[a_L\ge a'_L]\,q'^a_L,\qquad F_T=\sum_L w_L e_L$$

**Persistence** over the last 240 books (120 min), full window required:

$$WP_T=\frac{\sum W}{\sum |W|},\qquad OP_T=\frac{\sum F}{\sum |F|}$$

The threshold is zero, so only the signs of $WP$ and $OP$ matter.

**Move gate**: the mean, over the last 120 books with at least 30 valid, of the absolute 60-minute mid move:

$$A_T=\text{mean}\left(10^4\,\frac{|m_T-m_{T-60\text{min}}|}{m_T}\right)$$

The gate opens when $A_T \ge 28$ bps (4 times the 7 bps fee). $A$ has no sign: it is a volatility filter, not a forecast.

$$s_T=\begin{cases}+1 & WP_T>0,\ OP_T>0,\ A_T\ge 28\\ -1 & WP_T<0,\ OP_T<0,\ A_T\ge 28\\ 0 & \text{otherwise}\end{cases}$$

The model forgets everything on a new UTC day or after a gap above 120 s. Because the window needs 240 books, no signal is possible before about 02:00 UTC.

## 4. Trading rules

### Position state

```
FLAT --signal--> PENDING (post-only at own best) --fill--> IN POSITION --exit rule--> EXITING --filled--> FLAT + cooldown
                   | signal reversed, 5 min elapsed, or toxic -> cancelled -> FLAT   (toxic also starts the cooldown)
                   | price left the 25 visible levels -> cancel, re-post at the new touch
```

One position and one working entry at a time.

### Clock (UTC)

| Rule | Value |
| --- | --- |
| Entries allowed | 00:15 to 23:30 |
| Cancel and flatten | from 23:50 |
| Data gap above 120 s | timer flattens the position and cancels the entry |

### Entry and sizing

- Conditions: flat, no pending order, `s != 0`, cooldown over, fewer than 6 filled entries today.
- Order: post-only, good-till-cancel limit at the own best price.
- Size: 0.9 × account balance ÷ price, rounded down.
- A pending order is cancelled when the signal reverses or after 5 minutes. A partial fill cancels the rest.

### QueueShield

A pending order is cancelled when **all three** hold:

1. Size ahead of us is below half its value when we joined.
2. The last interval's aggressor imbalance is against us by at least 0.2.
3. Own-side top-5 depth is below its value when we joined.

If the order price leaves the visible ladder, the engine reads a queue of zero, which is false. The strategy treats the queue as unknown, cancels and re-posts.

### Exits (market, reduce-only, first that applies)

| Exit | Rule |
| --- | --- |
| Stop | mid moved 80 bps against the average entry price |
| Take | mid moved 80 bps in favour |
| Time | 120 minutes held |
| Opposite | opposite signal |

A 60-minute cooldown starts at the exit decision.

### Execution and engine choices

| Choice | Reason |
| --- | --- |
| Decide on the book at `T`; the order reaches the venue at `T+1 s` | Fixed latency. The order meets the `T` book |
| Book subscription interval of 3650 days (the 1 s snapshot timer is off) | The timer re-matches a refilled book and invents fills |
| No resting venue stops | A print-triggered stop would fill on a book up to 30 s old, which is optimistic |
| `probFillOnLimit: 1` | Queue-bound fills: a print at our price fills only what remains after the queue ahead. With 0 the queue would not matter |
| Data order funding, trades, book | Equal timestamps follow this order: prints are processed before the decision book |
| `closePositionsAtEnd` not used | It is unreliable with latency; the 23:50 flatten replaces it |

## 5. How the strategy was chosen (IS 2023)

The rules were fixed before the results: three families, at most 60 parameter sets each, one execution layer, then this gate and ranking.

- **Gate:** net profit above 0; profit factor above 1.20; 30 to 100 round trips and at most 6 a day; drawdown below 10 %; the 25-level version beats its own top-of-book (L1) version.
- **Ranking:** daily t-statistic of net profit over the 12 days (days without trades count as 0).

| Family (25 levels) | Net USDT | t | Trips | PF | Max DD | L1 net (t) | Gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| A: asymmetric sweep cost ("hollow book") | +551 | 0.82 | 54 | 1.49 | 455 | -3 (-0.01) | pass, one trade is 84 % of net |
| B: absorbed aggressor flow, faded | +160 | 0.90 | 33 | 1.55 | 150 | +268 (1.56) | **fail**: L1 is better |
| C: wedge and OFI (**chosen**) | +574 | 2.13 | 36 | 2.54 | 160 | -246 (-0.73) | pass, but the neighbour rule is not fully met (below) |

Family A has one trade worth +461 of its +551, from a single snapshot spike. The research code for families A and B is not part of this folder. `configs/trial-ledger.json` summarises all trials.

**Trial count: 144** ledger rows: A 43 (4 of them feature statistics without a trading run), B 53 (one a logged repeat), C 40, then 6 diagnostics and 2 ablations on the chosen point. The diagnostics could not change its parameters.

### Weaknesses of the selection

- **The neighbour rule is not fully met.** The search required neighbours of the same sign. A signal threshold of 0.1 gives -68 USDT, and a 30-minute window gives -276. If that rule is read as an eligibility condition, family C drops out and family A remains, resting on one trade.
- The 80 bps take-profit was chosen after the main grid. The best grid point before it had t = 1.22, and most of that grid was at or below zero.
- The expected best daily t among this many trials with no edge is about 1.5 to 3.2, depending on where the null is centred (computed on the 142 rows before the two ablations). The observed 2.13 is inside that range.

### Diagnostics on the chosen point

| Direction used (same gate and exits) | Trips | Net USDT | Gross bps per trade | t |
| --- | ---: | ---: | ---: | ---: |
| Wedge and OFI (chosen) | 36 | +574 | 23.8 | 2.13 |
| Wedge only | 48 | +32 | 7.4 | 0.12 |
| OFI only | 48 | +164 | 11.2 | 0.59 |
| Past-return momentum, past 120 books | 47 | -427 | -3.4 | -2.01 |
| Momentum, its own warm-up | 48 | -406 | -2.6 | -2.05 |
| Always long | 47 | -58 | 5.9 | -0.14 |
| Always short | 46 | -475 | -5.0 | -0.98 |

**Shift null.** The direction series was shifted circularly within each day, 600 times, keeping gate and exits. Net mean was -346, 95th percentile +154, maximum +490. p = 0.002, the smallest value 600 shifts allow. **This ignores that the point was selected.**

### Concentration

- 10 take-profit trades make +753 USDT; the other 26 trades make -179. All five best trades are take-profits.
- Without the best 1, 3 or 5 trades the net is 483, 318 or 164. Without the best 1, 2 or 3 days it is 339, 192 or 84.
- The best day (2023-09-01, +234) is 41 % of net.
- Exits: 18 time, 10 take, 6 opposite, 1 stop, 1 clock. Long trades made +442 (18 trips), short trades +131 (18).
- Daily net USDT, January to December: 0, 21, 147, 22, 15, 23, 0, -46, 234, 4, 108, 45.

### Targets that are not met

The project aimed at 40 to 150 bps gross per trade, with costs below 15 % of gross. The result is **about 24 bps gross per trade** (23.8) and **fees equal to 29 % of gross** (228.6 of 799.2 USDT).

Before the OOS run, an internal review put the chance of a positive OOS net at about 40 %. This is a judgement, not a computation.

## 6. IS ablations (C# engine, 2023)

Daily t is the daily Sharpe ratio of USDT profit times √12. Max DD is in USDT.

| Run | Change | Trips | Net USDT | PF | Max DD | Daily t |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 01 baseline | none | 36 | +573.59 | 2.54 | 160 | 2.13 |
| 02 L1 only | `depthLevels: 1` | 40 | -245.73 | 0.70 | 431 | -0.73 |
| 03 no QueueShield | `queueShield: false` | 37 | +563.58 | 2.48 | 160 | 2.06 |
| 04 taker | `entryMode: market` | 38 | +467.58 | 2.08 | 172 | 1.92 |
| 05 inverted signal | `invertSignal: true` | 38 | -1014.96 | 0.18 | 1060 | -3.53 |
| 06 fee stress | maker 3, taker 7 bps | 36 | +473.14 | 2.16 | 171 | 1.82 |

- At the chosen point, gross price profit falls from about 799 USDT at 25 levels to under 3 USDT at one level. Beating L1 was a selection condition, so this is not independent evidence, and family B showed the opposite.
- **QueueShield changes almost nothing.** It fired once.
- Baseline fills: 52 orders sent, of which 15 were re-posts, so 37 entry attempts; 36 filled (97 %).

**Deflated Sharpe Ratio of the baseline:** primary **0.066** (trial variance taken from the ledger, N = 144); secondary 0.181 (null variance 1/(T-1)). The usual bar is 0.95.

## 7. Pre-registered OOS protocol

**Status: frozen in commit `a185ac6`, then run once.** What was done with the OOS data before that commit: the files were downloaded, hashed, aggregated to the 30 s grid and built into the engine catalog, and the funding rates were rewritten in plain decimal notation. Only counts, gaps, hashes and volume ratios were looked at: no price, return, signal or backtest.

- **Structure:** 36 days, 2 880 books each, no gap, 108 funding events.
- **Tape coverage and unit:** daily tape volume times 0.01 BTC, divided by OKX's own daily candle volume, is 0.999 or more on 33 of 36 days. The others are 2024-04-01 (0.959), 2026-09-01 (0.993), 2024-08-01 (0.998) and none is dropped.

**Disclosure.** The author had already backtested a different strategy on 2024-2026 15-minute bars of this instrument. No order book feature was examined there, but the price path of the period is not unseen.

- **Data:** the 36 first-of-month days from 2024-01 to 2026-12.
- **Parameters:** frozen at this commit. No change after it. Every OOS number is published unedited.
- **Failure policy.** After this commit only faults in infrastructure or in the auditor may be fixed. Strategy source, `backtest.json` and `configs/` stay as they are, and any fix is disclosed.
- **Expected structural change.** 25 levels at a 0.1 USDT tick are a roughly fixed width in USDT, so they cover fewer bps when BTC trades above its 2023 price. More off-ladder cancels and re-posts, and possibly fewer fills, are expected.
- **Runs:** the six of section 6, as written in `configs/falsification-runs.json`. Each differs from the baseline only in the named field. In run 02 only the signal reads one level; matching and QueueShield are unchanged. Run 05 negates the signal; it does not build a mirrored book.
- **Metrics, per year and total:** sampled days, round trips, net PnL, return, buy and hold, profit factor, max drawdown, Sharpe annualised by √252 and √365. Annualised Sharpe on non-consecutive days is reported by convention and is **not** a tradable annual figure.
- **Deflated Sharpe, primary:** N = 144 and the variance of daily Sharpe across the ledger (0.120967). The benchmark Sharpe is then 0.924 per day. Reaching 0.95 on 36 days needs a daily Sharpe near 1.10 with the IS skew and kurtosis, or near 1.30 with normal returns. This is a harsh test.
- **Deflated Sharpe, secondary:** variance 1/(T-1). Reported beside the primary value, never instead of it.

## 8. Out-of-sample results (2024-2026)

One execution of the declared protocol, unedited. The baseline ran twice: every CSV and the canonical `result.json` are identical (SHA-256 `1326987f...`). The auditor reports `PASS: 189 passed, 0 failed`.

| Run | Trips | Net USDT | Return | PF | Max DD | Daily t | Baseline minus run (paired t) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 01 baseline, 25 levels | 164 | **-268.97** | -2.69 % | 0.93 | 878 | -0.44 | |
| 02 L1 only | 167 | -881.69 | -8.82 % | 0.77 | 1291 | -1.36 | +613 (0.97) |
| 03 no QueueShield | 167 | -429.69 | -4.30 % | 0.89 | 1059 | -0.68 | +161 (0.84) |
| 04 taker | 166 | -602.81 | -6.03 % | 0.85 | 1160 | -1.01 | +334 (1.62) |
| 05 inverted signal | 167 | -1844.74 | -18.45 % | 0.57 | 1930 | -3.33 | +1576 (1.39) |
| 06 fee stress 3/7 bps | 164 | -690.42 | -6.90 % | 0.83 | 1191 | -1.15 | +421 (cost only) |

| Baseline | 2024 | 2025 | 2026 | Total |
| --- | ---: | ---: | ---: | ---: |
| Round trips | 58 | 50 | 56 | 164 |
| Net USDT | +269.56 | +182.02 | -720.55 | -268.97 |
| Return | +2.70 % | +1.77 % | -6.89 % | -2.69 % |
| Buy and hold, same days | -4.47 % | +5.28 % | -0.09 % | +0.48 % |
| Profit factor | 1.19 | 1.20 | 0.52 | 0.93 |
| Max drawdown USDT | 384 | 237 | 860 | 878 |
| Sharpe, √252 / √365 (not tradable annual figures) | 4.21 / 5.07 | 2.59 / 3.12 | -8.54 / -10.28 | -1.12 / -1.35 |

**Deflated Sharpe Ratio:** primary 8e-10, secondary 0.0008. There is no evidence of a positive Sharpe ratio.

### What the runs say

- **Costs exceed the edge.** Price profit is +770.04 USDT, or 5.2 bps per trade. Fees are 1045.92 USDT, or 7.0 bps. Funding is +6.92.
- **25 levels against one.** The deeper signal loses 613 USDT less, in the direction seen in sample, but the paired t is 0.97: not significant.
- **QueueShield.** It cancelled 4 of 220 orders. The run without it is 161 USDT worse with a paired t of 0.84. This is not a measured benefit: four cancellations also shift later trades. On a 30 s grid the guard is almost inactive.
- **Maker against taker.** Resting saves 334 USDT, paired t 1.62. Fees explain more than that (428 USDT); the taker run had slightly higher price profit.
- **Inverted signal.** It is the worst run (t -3.33), partly because it pays the same costs. The baseline is better by 1576 USDT, paired t 1.39, so the direction of the signal is not established either.
- **2026.** The first eight sampled days of 2026 all lost money. We have no tested explanation and offer none.
- **Exits.** 36 take-profits made +2675 USDT; 21 stops lost 1748, 34 opposite-signal exits 707 and 70 time exits 409. Long trades made -276 (81 trips), short trades 0 (83).
- **Fills.** 220 orders, 52 of them re-posts: 168 entry attempts, 164 filled.

Net USDT per sampled day, 2024-01 to 2026-12: 22, 77, 168, 0, 114, 0, -9, -71, -156, 89, 55, -22, 54, 1, -150, 78, 83, 32, -176, 46, 46, 2, -1, 166, -48, -292, -21, -117, -83, -60, -178, -4, 116, -110, -4, 83.

**Conclusion.** The in-sample result was mostly selection. The frozen rules fail the project's own gate out of sample on net profit and profit factor. The paired tests and the breakdowns by exit and side were computed after the run and are descriptive only.

## 9. Limitations

1. A 30 s grid with coalesced prints is not exchange matching. Order of events inside an interval is lost.
2. First-of-month sampling gives 12 IS and 36 OOS days. They are not a continuous track record.
3. An entry can never be rejected because the touch moved: it meets the same book it was priced on.
4. Taker entries and exits fill on the `T` snapshot. There is no price drift during the 1 s latency.
5. Stop and take are checked on the grid only. Moves between two books are not seen.
6. The queue reads zero outside the 25-level ladder. The strategy works around this, but does not know the true queue.
7. Cancellations ahead of us in the queue are not observed.
8. Entry attempts almost always fill (97 % IS, 98 % OOS). Live passive orders may not.
9. The position is small against depth: 0.9 of 10 000 USDT. Results say nothing about larger size.
10. Receipt lag is not modelled. In 6 721 of 34 552 IS books the snapshot's local receipt time is after `T`.
11. Save and restore is unit-tested within one process. A live restart in a new process is not tested.

## 10. Reproduce

Needs the .NET SDK 10 (see `global.json`) and Python 3.10+ (standard library only). Run everything from the repository root.

**Tardis limits free downloads, and does not document the limit.** During preparation, the 7.2 GB unauthenticated download hit a limit of about 4.2 GB per address on IPv6 (HTTP 429, reset in about 30 days), and the remaining files were retrieved over IPv4, past that limit, before any automatic IP-family fallback was removed from `fetch_data.py`. With `TARDIS_API_KEY` set in the environment, `fetch_data.py` authenticates automatically, which should allow the entire IS + OOS set to download in one session without the free-tier cap (not tested with a real key).

Without a key, the full set may take more than one session. The script stops with a message in that case and keeps finished files. The IS set alone (1.70 GB) is enough to check sections 5 and 6.

**Disk and download:** IS raw data is 1.70 GB, its aggregates 17 MB and its catalog 38 MB. OOS raw data is a further 5.53 GB.

The committed configs point to the OOS catalog. The IS steps therefore write copies with the IS catalog path. CatalogBuilder refuses a catalog directory that is not empty.

Funding for 2026-12 has no monthly OKX archive in the manifest. The script then uses the OKX REST history, which reaches back only about three months. An archive published later has no committed hash.

### bash

```sh
EX=examples/community/gianni04-depth-wedge
OUT=out/gianni04-depth-wedge

# Data (IS)
python $EX/scripts/fetch_data.py --vault is
dotnet run -c Release --project $EX/tools/CatalogBuilder -- --agg data/l2/agg/is --instrument $EX/instrument.json \
  --funding data/l2/funding_is.csv --catalog data/l2/catalog_is_2023 --from 2023-01-01 --to 2023-12-01

# Build and test (keep default output paths: some tests locate the sources from them)
dotnet test $EX/tests/DepthWedge.Tests/DepthWedge.Tests.csproj -c Release     # 496 tests
dotnet build $EX/src/DepthWedge/DepthWedge.csproj -c Release -o $OUT/plugin

# IS copies of the configs
mkdir -p $OUT/is
for f in backtest.json configs/falsification-runs.json; do
  sed 's#catalog_oos_2024_2026#catalog_is_2023#g' $EX/$f > $OUT/is/$(basename $f)
done

# Baseline, a second identical run, then the six runs
cli() { dotnet run -c Release --project src/Bytex.Cli -- --plugins $OUT/plugin backtest "$@"; }
cli --config $OUT/is/backtest.json --output $OUT/reports > $OUT/baseline.log
cli --config $OUT/is/backtest.json --output $OUT/second > $OUT/second.log
cli --config $OUT/is/falsification-runs.json --output $OUT/runs > $OUT/runs.log

# Independent audit
python $EX/scripts/verify_backtest.py $OUT/reports/depth-wedge-baseline/result.json --vault is \
  --second $OUT/second/depth-wedge-baseline --runs $OUT/runs --log $OUT/baseline.log --ledger
```

### PowerShell

```powershell
$EX = "examples/community/gianni04-depth-wedge"
$OUT = "out/gianni04-depth-wedge"

python $EX/scripts/fetch_data.py --vault is
dotnet run -c Release --project $EX/tools/CatalogBuilder -- --agg data/l2/agg/is --instrument $EX/instrument.json `
  --funding data/l2/funding_is.csv --catalog data/l2/catalog_is_2023 --from 2023-01-01 --to 2023-12-01

dotnet test $EX/tests/DepthWedge.Tests/DepthWedge.Tests.csproj -c Release
dotnet build $EX/src/DepthWedge/DepthWedge.csproj -c Release -o $OUT/plugin

New-Item -ItemType Directory -Force $OUT/is | Out-Null
foreach ($f in "backtest.json", "configs/falsification-runs.json") {
  (Get-Content -Raw $EX/$f) -replace "catalog_oos_2024_2026", "catalog_is_2023" |
    Set-Content -Encoding ascii "$OUT/is/$(Split-Path -Leaf $f)"
}

$cli = "run", "-c", "Release", "--project", "src/Bytex.Cli", "--", "--plugins", "$OUT/plugin", "backtest"
dotnet @cli --config $OUT/is/backtest.json --output $OUT/reports > $OUT/baseline.log
dotnet @cli --config $OUT/is/backtest.json --output $OUT/second > $OUT/second.log
dotnet @cli --config $OUT/is/falsification-runs.json --output $OUT/runs > $OUT/runs.log

python $EX/scripts/verify_backtest.py $OUT/reports/depth-wedge-baseline/result.json --vault is `
  --second $OUT/second/depth-wedge-baseline --runs $OUT/runs --log $OUT/baseline.log --ledger
```

**Figures to check:** 36 round trips, final balance 10 573.59 USDT, maximum drawdown 160.48 USDT, Deflated Sharpe 0.066. The audit ends with `PASS: 189 passed, 0 failed`.

### OOS

Use the committed configs unchanged, after the build step above. `$OUT/oos` must not exist yet. The commands below work in both shells once `EX` and `OUT` are set.

```sh
python $EX/scripts/fetch_data.py --vault oos
dotnet run -c Release --project $EX/tools/CatalogBuilder -- --agg data/l2/agg/oos --instrument $EX/instrument.json --funding data/l2/funding_oos.csv --catalog data/l2/catalog_oos_2024_2026 --from 2024-01-01 --to 2026-12-01
dotnet run -c Release --project src/Bytex.Cli -- --plugins $OUT/plugin backtest --config $EX/backtest.json --output $OUT/oos/reports > $OUT/oos-baseline.log
dotnet run -c Release --project src/Bytex.Cli -- --plugins $OUT/plugin backtest --config $EX/backtest.json --output $OUT/oos/second > $OUT/oos-second.log
dotnet run -c Release --project src/Bytex.Cli -- --plugins $OUT/plugin backtest --config $EX/configs/falsification-runs.json --output $OUT/oos/runs > $OUT/oos-runs.log
python $EX/scripts/verify_backtest.py $OUT/oos/reports/depth-wedge-baseline/result.json --second $OUT/oos/second/depth-wedge-baseline --runs $OUT/oos/runs --log $OUT/oos-baseline.log --ledger
```

## 11. File map

| Path | Content |
| --- | --- |
| `src/DepthWedge/DepthWedgeModel.cs` | Signal |
| `src/DepthWedge/DepthWedgeStrategy*.cs` | Decisions, orders, timers, save and restore |
| `src/DepthWedge/DepthWedgeConfig.cs` | Parameters; defaults are the frozen values |
| `tests/DepthWedge.Tests/` | xUnit tests of model and execution |
| `tools/CatalogBuilder/` | Builds the engine catalog from the aggregates and reads it back |
| `scripts/fetch_data.py` (`aggregate.py`, `funding.py`) | Download, hash check, 30 s aggregation, funding |
| `scripts/verify_backtest.py` (`audit_checks.py`, `audit_stats.py`) | Independent audit and statistics |
| `scripts/test_verify_backtest.py` | Tests of the auditor |
| `backtest.json` | Baseline configuration (OOS catalog) |
| `result.json` | Engine result of that configuration, OOS 2024-2026 |
| `configs/falsification-runs.json` | The six declared runs |
| `configs/trial-ledger.json` | Summary of the 144 trials |
| `instrument.json` | Contract definition and fees |
| `DATA_MANIFEST.json` | Data sources, sizes and hashes |
