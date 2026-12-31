# Depeg strategy — expanded evidence (160 records)

Generated 2026-12-30. Local only; nothing submitted.

## Method, stated plainly

- **Engine record (1):** the Bytex engine backtest in `../result.json`
  (USD1/USDT, Oct–Nov 2026, all six timeframes). Re-validated and re-run
  twice on 2026-12-30: identical figures, only timing fields differ
  (3 orders, 11 fills, ending 9,810.31 USD1 + 89.23630686 USDT, fees 19.71205164 USDT).
- **Simulation records (160):** `simulate.py` replicates the tiers on Binance
  archive 1m klines (start 10,000 base; sell half below tier1, rest below
  tier2; re-enter after 60 consecutive 1m closes >= 0.999, scaled by
  timeframe, and at least 1,440 minutes after the full exit (24h
  cooldown, scaled); 99% of USDT; 0.1% fee; fill at candle close). The
  engine document's higher-timeframe regime conditions and tick
  evaluation are not replicated, so these
  are labelled simulation, not engine output.
- **Cross-check:** simulation on USD1 Nov 2026 gives guard end 9,907.45 USDT,
  fees 19.73, exits 28 Nov 06:30 @0.99488 and 06:41 @0.98883. Engine gives
  9,899.45 USDT valued, fees 19.71, exits 06:30:59 @0.99488 and 06:41:59
  @0.98722 (bar-path fill vs close fill) and re-entry 29 Nov after the
  cooldown. Difference 8.00 USDT (0.08%) — close enough to trust the simulation's direction, not
  its last digits.
- Records = 20 windows x (4 timeframes at base tiers 0.995/0.990 + 4 extra
  threshold variants at 1m). Full table: `records.csv`. Archive SHA-256:
  `checksums.txt` (every download verified against Binance `.CHECKSUM`).
  Data itself is not redistributed; download from
  `https://data.binance.vision/data/spot/monthly/klines/<PAIR>/1m/`.

## Stablecoins tested (Binance pair vs USDT, archive data exists)

| Coin | Windows | Event |
| --- | --- | --- |
| USD1 | 2026-10 normal, 2026-11 event | 28 Nov 2026 low 0.94 on Binance, recovered same day |
| USDC | 2023-03 event*, 2023-04 normal | SVB, low ~0.87–0.88 |
| TUSD | 2023-06, 2023-11, 2023-12, 2024-01 event | Jan 2024 low ~0.97 |
| FDUSD | 2025-03 normal, 2025-04 event | 2 Apr 2025 low ~0.87 vs USDT |
| UST | 2022-04 normal, 2022-05 event | Terra collapse, never recovered |
| USDe | 2025-09 normal, 2025-10 event | 10 Oct 2025 Binance-only print ~0.65 |
| BUSD | 2022-11, 2023-01, 2023-02 | Wind-down; no major depeg (control) |
| USDP | 2023-03*, 2023-04 normal | SVB contagion window |
| RLUSD | 2026-06 normal | Control, no depeg |

\* USDCUSDT and USDPUSDT archive data **starts 11 Mar 2023 14:00 UTC,
mid-depeg** (pair listed then; first bar close 0.9121 / 0.9695). Those two
records start already depegged, so the guard exits at the first bar. They
measure gap/listing risk, not early exit, and are excluded from the
headline median below.

## Excluded, with reasons (checked 2026-12-30, Binance archive HEAD requests)

- **DAI, FRAX (legacy), USDD, MIM, LUSD, sUSD, GUSD, PYUSD, crvUSD, DOLA,
  USR (Resolv), USDR (StablR), hyUSD:** no `<COIN>USDT` monthly kline archive
  on Binance for their event months (404). Their depegs are real (DAI ~0.886
  and FRAX ~0.877 Mar 2023; USDD ~0.93 Jun 2022; MIM ~0.49 Jun 2026, wind-down
  ~0.04 Sep 2026; USR/USDR/hyUSD 2026), but there is no Binance pair data to
  measure honestly. Not simulated from invented prices.
- **FRAX 2026 pair:** exists, but FRAX ticker is now the Frax governance/gas
  token (frxUSD is the stablecoin); price ~0.23–0.73 is not a peg. Excluded
  after inspection — including it would have flattered the guard.
- **USDT itself:** cannot be measured against USDT. Its depegs (~0.95 May
  2022, ~0.997 Jun 2023) are the risk the guard converts *into*; stated as a
  limitation, not hidden.

## Findings (base tiers 0.995/0.990, 1m, 10,000 start)

Event windows, guard end vs hold-to-window-end (USDT):

| Event | Min low | Guard | Hold end | Guard − hold | Hold trough |
| --- | ---: | ---: | ---: | ---: | ---: |
| UST May 2022 | 0.225 | 9,907.08 | 2,457.79 | **+7,449.29** | 2,250 |
| TUSD Jan 2024 | 0.9551 | 9,914.08 | 9,879.00 | +35.08 | 9,551 |
| USD1 Nov 2026 | 0.94 | 9,907.45 | 9,999.90 | −92.45 | 9,400 |
| FDUSD Apr 2025 | 0.8726 | 9,847.03 | 9,984.00 | −136.97 | 8,726 |
| USDe Oct 2025 | 0.65 | 9,681.67 | 9,993.00 | −311.33 | 6,500 |
| USDC Mar 2023* | 0.882 | 9,108.27 | 9,997.00 | −888.73 | 8,820 |
| USDP Mar 2023* | 0.9402 | 9,679.55 | 9,998.00 | −318.45 | 9,402 |

- Median guard−hold across the 5 clean event windows: **−92.45 USDT**
  (values +7,449.29, +35.08, −92.45, −136.97, −311.33).
  In V-shaped depegs that recover, the guard costs money versus holding.
- In the one non-recovery (UST), the guard ended **7,449 USDT** ahead of holding, of 10,000 start:
  exits 7 May 21:08 @0.9935 and 22:38 @0.9899, before the collapse.
- USDe shows gap risk: first 1m close below 0.995 was **0.9700** (previous
  close 0.9993). Both tiers filled at 0.97. Tiers do not help when price
  gaps through them in one minute.
- Normal windows: 9 tested, **2 false exits** (TUSD Dec 2023 cost 14.97;
  USDe Sep 2025, a 0.99 print, cost 58.95). False-exit rate 2/9 windows at
  base tiers. BUSD/RLUSD/USDC/USD1/FDUSD/UST normal windows: zero exits.
- Timeframes (base tiers, sum guard−hold over 20 windows): 1m +5,637.55,
  15m +5,014.57, 1h +4,793.99, 1d +5,604.88 (1d figure is flattered by UST
  timing; slower triggers exit later in fast events). 1m remains the trigger.

## Threshold sensitivity (1m, 20 windows, guard−hold sum)

| Tiers | Sum incl. UST | Sum excl. UST | Total fees | Exits |
| --- | ---: | ---: | ---: | ---: |
| 0.998/0.995 | +5,611.85 | −1,877.40 | 215.05 | 28 |
| 0.997/0.993 | +5,621.89 | −1,858.37 | 160.44 | 21 |
| **0.995/0.990 (current)** | **+5,637.55** | **−1,811.74** | **130.81** | **17** |
| 0.993/0.985 | +5,496.40 | −1,923.42 | 120.57 | 15 |
| 0.990/0.980 | +5,393.53 | −1,980.34 | 115.39 | 14 |

Tighter tiers exit nearer par in recovering depegs but pay more fees and
false-exit more; looser tiers do the opposite. No variant dominates.
**Recommendation: keep 0.995/0.990.** Evidence is not overwhelming for a
change to the tiers. (Strategy later changed for tick evaluation,
cooldown and `tierQuantity` parameter; tiers unchanged.)

## Sensitivity (slippage, fees, confirmation)

Full table: `sensitivity.csv` (13 rows, 1m, base tiers, 20 windows).

- Adverse exit slippage 0/10/25/50/100 bps: 20-window guard−hold sum
  +5,637.54 / +5,554.61 / +5,430.22 / +5,222.89 / +4,808.25 USDT;
  excl.-UST sum −1,811.76 / −1,884.78 / −1,994.31 / −2,176.86 /
  −2,541.97. Slippage makes recovering depegs worse and does not change
  the collapse conclusion in this sample.
- Fees 0.05% / 0.1% / 0.2%: sum +5,702.95 / +5,637.54 / +5,506.78 USDT.
- Tier-1 confirmation 1/2/3/5/10 bars (tier 2 always immediate): false
  exits 2/9, 1/9, 0/9, 0/9, 0/9 normal windows, but excl.-UST sum
  worsens −1,811.76 → −1,833.26 at 3 bars because real exits are
  delayed (USD1 −92.45 → −117.43, FDUSD −136.97 → −209.28).
  Confirmation was **not adopted**.

## Limits

Close-price fills in simulation; slippage measured only as a sensitivity,
spread/outage/withdrawal halt not modelled; one venue; converting into
USDT swaps peg risk; higher-timeframe regime and tick evaluation not
replicated in simulation; two windows start mid-depeg; several real
depegged coins have no Binance data and are excluded above. No profit
or capital guarantee; exit at par is not guaranteed, and in most
recovering depegs measured here the guard cost more than holding.

## Sources for event history

- USD1: reports of 28 Nov 2026 fall to $0.94 on Binance, OCC review
  (see README). https://www.thestablecoinbanker.com/the-stablecoin-banker-december-15/
- USDC/DAI/FRAX Mar 2023: https://www.bankless.com/silvergate-silicon-valley-bank-stablecoin-depeg
- TUSD Jan 2024: https://www.theblock.co/news/markets/2024-01-18-trueusd-continues-to-depeg-hits-low-point-of-0-97-273263
- FDUSD Apr 2025: https://pharos.watch/learn/case-studies/fdusd-sun-fdt-2025/
- UST May 2022: https://pharos.watch/learn/case-studies/terra-ust-2022/
- USDe Oct 2025: https://pharos.watch/learn/case-studies/usde-oracle-2025/
- BUSD wind-down: https://pharos.watch/learn/case-studies/busd-paxos-2023/
- USDD Jun 2022: https://decrypt.co/103338/trons-usdd-stablecoin-still-hasnt-recovered-its-dollar-peg
- MIM 2026: https://cryptobriefing.com/abracadabra-mim-wind-down-proposal/
- USDT deviations: https://chainhandbook.com/learn/stablecoin-depeg-history/
- FRAX ticker change: https://www.coindesk.com/price/frax
