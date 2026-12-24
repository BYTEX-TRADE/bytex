"""Convert the pinned Binance spot archive to the ByteX bar CSV format."""
import csv
import hashlib
import io
import sys
import zipfile
from pathlib import Path

ARCHIVE_SHA256 = "1fa85817e358f73e0dd9509f6f31c79bf9b23d9470971a882c8f814871a3fccf"
ARCHIVE_MEMBER = "BTCUSDT-1h-2026-08.csv"
FIRST_OPEN_MS = 1785542400000
HOUR_MS = 3_600_000
EXPECTED_ROWS = 31 * 24


def main(archive: Path, output: Path) -> None:
    if hashlib.sha256(archive.read_bytes()).hexdigest() != ARCHIVE_SHA256:
        raise ValueError("The archive SHA-256 does not match the pinned data.")

    converted = []
    with zipfile.ZipFile(archive) as source:
        with source.open(ARCHIVE_MEMBER) as member:
            for index, row in enumerate(csv.reader(io.TextIOWrapper(member, encoding="utf-8"))):
                open_ms, remainder_us = divmod(int(row[0]), 1000)
                if remainder_us or open_ms != FIRST_OPEN_MS + index * HOUR_MS:
                    raise ValueError(f"Unexpected opening timestamp on row {index + 1}.")
                converted.append((open_ms + HOUR_MS, *row[1:6]))

    if len(converted) != EXPECTED_ROWS:
        raise ValueError(f"Expected {EXPECTED_ROWS} hourly rows, got {len(converted)}.")

    with output.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(("timestamp", "open", "high", "low", "close", "volume"))
        writer.writerows(converted)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit("Usage: python3 prepare-bars.py ARCHIVE.zip OUTPUT.csv")
    main(Path(sys.argv[1]), Path(sys.argv[2]))
