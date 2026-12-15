#!/usr/bin/env python3
"""Fetch and verify a pinned Bitstamp BTC/USD minute-data snapshot."""

import csv
import hashlib
import os
import shutil
import tempfile
from pathlib import Path
from urllib.request import urlopen


SOURCE_URL = (
    "https://raw.githubusercontent.com/ff137/bitstamp-btcusd-minute-data/"
    "95c8e969f43879ab555fb9cea70f0be252b19f88/"
    "data/updates/btcusd_bitstamp_1min_latest.csv"
)
SOURCE_SHA256 = "d3a20645ae9d23a6fe41ad4864ce7a4088f1c713affa12b4c4bb8958b88900c9"
START_TIMESTAMP = 1738368000
END_TIMESTAMP = 1740787200
EXPECTED_ROWS = (END_TIMESTAMP - START_TIMESTAMP) // 60


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def main() -> None:
    output = Path(__file__).resolve().parent / "data" / "bitstamp-btcusd-1m-2025-02.csv"
    output.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(prefix="bytex-bitstamp-") as temp_dir:
        source = Path(temp_dir) / "bitstamp-btcusd-1min-latest.csv"
        with urlopen(SOURCE_URL, timeout=120) as response, source.open("wb") as target:
            shutil.copyfileobj(response, target)

        actual_sha256 = sha256(source)
        if actual_sha256 != SOURCE_SHA256:
            raise RuntimeError(
                f"Bitstamp source checksum mismatch: expected {SOURCE_SHA256}, got {actual_sha256}"
            )

        temporary_output = output.with_suffix(".csv.tmp")
        try:
            with source.open("r", encoding="utf-8", newline="") as source_file:
                reader = csv.DictReader(source_file)
                with temporary_output.open("w", encoding="utf-8", newline="") as output_file:
                    writer = csv.writer(output_file)
                    writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
                    previous_timestamp = None
                    rows = 0
                    for row in reader:
                        timestamp = int(row["timestamp"])
                        if not START_TIMESTAMP <= timestamp < END_TIMESTAMP:
                            continue
                        if previous_timestamp is not None and timestamp != previous_timestamp + 60:
                            raise RuntimeError(f"Non-contiguous minute data at Unix timestamp {timestamp}")
                        writer.writerow(
                            [
                                timestamp,
                                row["open"],
                                row["high"],
                                row["low"],
                                row["close"],
                                row["volume"],
                            ]
                        )
                        previous_timestamp = timestamp
                        rows += 1

            if rows != EXPECTED_ROWS:
                raise RuntimeError(f"Expected {EXPECTED_ROWS} minute bars, found {rows}")
            os.replace(temporary_output, output)
        finally:
            if temporary_output.exists():
                temporary_output.unlink()

    print(f"Wrote {EXPECTED_ROWS} verified bars to {output}")


if __name__ == "__main__":
    main()
