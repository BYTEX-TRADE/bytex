# Every variant tried while designing the rule

From a research notebook in Python, before the code here was written. Daily candles to 31 December 2023 and nothing later. Costs of
0.15 % per fill unless stated. "dd" is the maximum drawdown. The figures of the Engine are in the README; for the rule from 2020 the notebook
gave +518.5 % and the Engine +520.5 %.

| # | Variant | Result | Kept? |
| --- | --- | --- | --- |
| 1 | Flat diversity weighting p=0.5 over USDT (half) + top 10, trade when gross harvest >= 4x cost | 2020 start +554 %, dd 67 %; untouched +675 %, 78 % | no: drawdown |
| 2 | same, k = 1, 2, 10, 20 | +554 to +555 % : fees are so small against daily moves that the fee trade-off never binds. The seed idea "band from fees v harvest" is dead on daily candles | no |
| 3 | same, every 7 / 30 days | +586 % / +687 %; slower is better | no |
| 4 | same, constant mix p=0 | +416 %, dd 49 % | no |
| 5 | no cash (coins only), p=0.5 | +1312 %, dd 77 %; untouched +1348 %, 81 % : no gain, big drawdown | no |
| 6 | "Ripe" timing: wait while the harvest grows, take it after it falls back by half, k=4/20/50; also p=0 | beats untouched in 54-75 % of random windows; mixed against a monthly calendar; extra parameter | no |
| 7 | quarterly calendar | about equal to monthly | control only |
| 8 | **Half USDT always, coins by square root of price, trade when 1 % net can be banked** (`nest1`) | 2020 start +518.5 %, dd 49.9 % | **yes** |
| 9 | threshold 0.5 / 2 / 3 / 5 % | +511 / 523 / 543 / 607 %, dd 47-49 % | 1 % kept: first value tried, not the best |
| 10 | flat version with 1 / 2 % threshold | +608 / 669 %, dd 66 % | no |
| 11 | inner power p = 0 / 0.25 / 0.75 | +449 / 454 / 526 %, dd 48-51 % | 0.5 kept: has a meaning, not the best |
| 12 | cash 1/3, 2/3 | +783 % dd 61 % ; +272 % dd 36 % : a risk dial, ratio unchanged | 1/2 kept |
| 13 | outer rule only (cash against an untouched coin basket) | +537 %, dd 53 % | control |
| 14 | same rule every day / every 30 days | +466 % / +545 % | control |
| 15 | placebo: days shuffled (200 orders, same final prices) | median +469 %; the real order ranks 95th percentile | control |
| 16 | 5 / 15 / 20 coins, costs 0.10-1.00 %, best coin removed, 10 of top 40 at random, 1/2/3 years and to the end, random trade days, matched holding | not better, or worse, in a way that would change the choice: five coins +368 %, twenty +420 %; cost 1 % per fill +489 % | robustness |
| 17 | LUNA and FTT forced into the basket | the death of LUNA from January 2022 cost the rule 10.0 % of the account, equal shares 17.4 %, the untouched basket 6.7 %; FTT 12.3, 12.1 and 7.1 % | robustness |

Number 8 was chosen after numbers 1 to 7 had been seen, mainly for its smaller drawdown. Its three numbers (half in dollars, the square root,
1 %) were the first ones tried.
