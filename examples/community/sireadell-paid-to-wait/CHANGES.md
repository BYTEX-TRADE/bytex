# Changes after the freeze

The rules, the strategy, the settings, the run files and the pass marks are those of the frozen commit
[fbafa7f](https://github.com/Sireadell/bytex/tree/fbafa7fafff4a16ca83ac3aed29a3eab3ab20b00/examples/community/sireadell-paid-to-wait).
`strategy/`, `backtest.json` and the run files in `evidence/` are the same byte for byte.

Changed in the tool on 27 December 2026, after the results were seen. None of it touches a mark or a figure of BTC and ETH.

1. **`gap` and `marks` also print where a lead comes from**: earned on the tickets, spot fees not paid, timing of fills. The totals are
   the same as before.
2. **A future that was still open at delivery is settled there at its last price.** This happened once, to a part of BCH's March 2025
   future, among the thin coins. The Engine keeps such a future open for ever, so the tool went on calling the coin hedged and valued
   that ticket at the last day of the run. BCH's lead is 23.38 % before and after. Its ticket reads -23 dollars now and read +1,503.
3. One phrase that could never be printed was removed from `check`.

One test was added: a future that nobody takes back before delivery does not stop the next sale.

On 2 January 2027:

4. **The importer stops at the December 2026 future.** Binance has put the March 2027 futures into its archive since the run. They are
   not in `backtest.json`, so the run did not change, but `check` saw them in the catalog and called two sales wrong that had no such
   choice. `--last-delivery` lets them in. The list of 388 files has the same fingerprint as on the day of the run.
5. **A run with the March 2027 futures was added**, `evidence/march.json`, with its output in `evidence/results/march.txt`. It is a little
   worse: +56.3 % against +57.4 %. The marks were judged on the run without them.
6. The judged run was repeated on `main` at `3019939` (version 1.0.3). `result.json` is the same except for the run times.
