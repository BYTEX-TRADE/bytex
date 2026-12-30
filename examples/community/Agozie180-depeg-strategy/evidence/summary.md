# Supplementary close-price simulation

The 160 rows in `records.csv` reuse 20 monthly windows. Each window has
four timeframes at the base thresholds and four additional 1m threshold
pairs. The 13 scenarios in `sensitivity.csv` vary one setting at a time.

The model starts with 10,000 units, sells up to 5,000 below 0.995 and
the rest below 0.990. After a partial or full sale it waits 24 hours
and requires closes of at least 0.999 for one hour, rounded to whole
bars with a minimum of one bar. It buys with 99% of USDT, rounds units
down to hundredths and charges fees separately (default 0.1%).
It uses decimal arithmetic. Times label the final minute of each bar.

The model omits tick triggers, higher-timeframe filters, engine sizing
limits, retry delays and partial fills. It fills at the close. USD1 in
November ended at 9,907.46 USDT here and 9,899.45 in the engine replay.
The engine sold its second tier at 0.98722 versus 0.98883 here.

## Reproduce

From this directory, download the 20 Binance archives and run Python 3.
The script checks each archive against `checksums.txt` before computing.

```sh
mkdir -p data output
while read -r hash file; do
  curl -fsS "https://data.binance.vision/data/spot/monthly/klines/${file%%-*}/1m/$file" -o "data/$file" || exit 1
done < checksums.txt
python3 simulate.py data output/records.csv
cmp records.csv output/records.csv && cmp sensitivity.csv output/sensitivity.csv
```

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
five-event median below.

## Findings (base tiers 0.995/0.990, 1m, 10,000 start)

Event windows, guard end vs hold-to-window-end (USDT):

| Event | Min low | Guard | Hold end | Guard − hold | Hold trough |
| --- | ---: | ---: | ---: | ---: | ---: |
| UST May 2022 | 0.225 | 9,907.08 | 2,457.79 | **+7,449.29** | 2,250 |
| TUSD Jan 2024 | 0.9551 | 9,914.08 | 9,879.00 | +35.08 | 9,551 |
| USD1 Nov 2026 | 0.94 | 9,907.46 | 9,999.90 | −92.44 | 9,400 |
| FDUSD Apr 2025 | 0.8726 | 9,847.02 | 9,984.00 | −136.98 | 8,726 |
| USDe Oct 2025 | 0.65 | 9,681.67 | 9,993.00 | −311.33 | 6,500 |
| USDC Mar 2023* | 0.882 | 9,108.28 | 9,997.00 | −888.72 | 8,820 |
| USDP Mar 2023* | 0.9402 | 9,679.55 | 9,998.00 | −318.45 | 9,402 |

The median difference for UST, TUSD, USD1, FDUSD and USDe was
−92.44 USDT. Excluding UST from that set gives −114.71 USDT.
Two of nine windows labelled normal triggered sales. TUSD in December
2023 and USDe in September 2025 ended 34.16 and 64.82 USDT behind holding.

The sum across 20 independent starting balances was +5,601.66 USDT,
or −1,847.63 excluding the UST collapse. These windows overlap in time.
The sum does not represent a continuous account return. The column
`guard_end_minus_hold_trough` compares two different times and cannot
measure a drawdown reduction.

## Sources for event history

- USD1: reports of 28 Nov 2026 fall to $0.94 on Binance, OCC review
 . https://www.thestablecoinbanker.com/the-stablecoin-banker-december-15/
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
