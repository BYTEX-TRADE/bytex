# Real historical-data preparation

The pipeline downloads official Binance Data Collection daily K-line archives, verifies
the archive checksum published alongside each file, converts K-lines to Bytex CSV form,
validates ordering/gaps/duplicates/OHLCV, creates a temporary instrument, imports the bars
into a temporary MarketArchive, and writes a source manifest.

See [DATA_LICENSE.md](../DATA_LICENSE.md) first. Redistribution is not cleared.

Dry run:

```sh
python3 tools/prepare_binance_data.py \
  --start 2025-01-01 --end 2025-01-01 \
  --raw-dir /tmp/entropy-gate/raw \
  --converted-dir /tmp/entropy-gate/converted \
  --catalog-dir /tmp/entropy-gate/catalog \
  --bytex-cli ../../../src/Bytex.Cli \
  --dry-run
```

Local permitted-research download:

```sh
python3 tools/prepare_binance_data.py \
  --start 2025-01-01 --end 2025-01-01 \
  --raw-dir /tmp/entropy-gate/raw \
  --converted-dir /tmp/entropy-gate/converted \
  --catalog-dir /tmp/entropy-gate/catalog \
  --bytex-cli ../../../src/Bytex.Cli \
  --allow-download --acknowledge-binance-terms
```

For dates from 2025-01-01 onward, Binance's documented K-line open-time unit is microseconds;
the pipeline normalizes older millisecond data to microseconds for the Bytex CSV loader.
The pipeline does not fabricate missing candles. It fails on duplicates or invalid OHLCV and
fails on missing hourly timestamps.

Keep raw archives and converted/catalog data outside the Git worktree. Do not commit large
datasets or data whose redistribution rights are unclear.
