#!/usr/bin/env python3
"""
Download and verify real Binance USD-M Futures 4-hour OHLCV klines and 8-hour
realized funding-rate settlements from https://data.binance.vision for four
liquid perpetual contracts: BTCUSDT, ETHUSDT, SOLUSDT, BNBUSDT (2024-01..2026-11).

Zero third-party dependencies (Python 3.9+ standard library only).
Every monthly archive is verified against its official Binance Vision .CHECKSUM
(SHA-256) file before extraction, aligned onto the exact intersection of closed
4h bar timestamps, and written as deterministic LF-terminated CSV files.
"""

from __future__ import annotations

import csv
import hashlib
import io
import os
import sys
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

BASE_URL = "https://data.binance.vision/data/futures/um/monthly"
SYMBOLS = ("BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT")
INTERVAL = "4h"
START_YM = (2024, 1)
END_YM = (2026, 11)
USER_AGENT = "BytexCommunityStrategy/1.0 (+https://github.com/BYTEX-TRADE/bytex)"


def iter_months(start_ym: tuple[int, int], end_ym: tuple[int, int]) -> list[str]:
    y, m = start_ym
    ey, em = end_ym
    out: list[str] = []
    while (y, m) <= (ey, em):
        out.append(f"{y:04d}-{m:02d}")
        m += 1
        if m > 12:
            m = 1
            y += 1
    return out


def fetch_bytes(url: str) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=60) as resp:
        return resp.read()


def fetch_verified_zip(url: str) -> bytes:
    payload = fetch_bytes(url)
    checksum_text = fetch_bytes(url + ".CHECKSUM").decode("utf-8").strip()
    expected = checksum_text.split()[0].lower()
    actual = hashlib.sha256(payload).hexdigest().lower()
    if actual != expected:
        raise ValueError(f"SHA-256 mismatch for {url}: expected {expected}, got {actual}")
    return payload


def normalize_ms(raw: str) -> int:
    ts = int(raw.strip())
    if ts >= 10**14:  # microseconds -> milliseconds
        ts //= 1000
    return ts


def download_klines(symbol: str, months: list[str]) -> dict[int, tuple[str, str, str, str, str]]:
    rows: dict[int, tuple[str, str, str, str, str]] = {}
    for ym in months:
        url = f"{BASE_URL}/klines/{symbol}/{INTERVAL}/{symbol}-{INTERVAL}-{ym}.zip"
        blob = fetch_verified_zip(url)
        with zipfile.ZipFile(io.BytesIO(blob)) as zf:
            csv_name = next(n for n in zf.namelist() if n.endswith(".csv"))
            with zf.open(csv_name) as fh:
                reader = csv.reader(io.TextIOWrapper(fh, encoding="utf-8"))
                for row in reader:
                    if not row or not row[0].strip().isdigit():
                        continue
                    # Binance kline columns: 0=open_time, 1=open, 2=high, 3=low, 4=close, 5=volume, 6=close_time
                    close_time = normalize_ms(row[6])
                    # Normalize 23:59:59.999 close_time to exact boundary ms (+1 ms when ending in 999)
                    if close_time % 1000 == 999:
                        close_time += 1
                    rows[close_time] = (
                        row[1].strip(),
                        row[2].strip(),
                        row[3].strip(),
                        row[4].strip(),
                        row[5].strip(),
                    )
    return rows


def download_funding(symbol: str, months: list[str]) -> dict[int, str]:
    rows: dict[int, str] = {}
    for ym in months:
        url = f"{BASE_URL}/fundingRate/{symbol}/{symbol}-fundingRate-{ym}.zip"
        blob = fetch_verified_zip(url)
        with zipfile.ZipFile(io.BytesIO(blob)) as zf:
            csv_name = next(n for n in zf.namelist() if n.endswith(".csv"))
            with zf.open(csv_name) as fh:
                reader = csv.reader(io.TextIOWrapper(fh, encoding="utf-8"))
                for row in reader:
                    if not row or not row[0].strip().isdigit():
                        continue
                    # Binance fundingRate columns: 0=calc_time, 1=funding_interval_hours, 2=last_funding_rate
                    calc_ms = normalize_ms(row[0])
                    # Snap millisecond jitter (e.g. +1..+50 ms) to exact 8h settlement boundary
                    snap_ms = round(calc_ms / 1000) * 1000
                    rows[snap_ms] = row[2].strip()
    return rows


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    out_dir = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("./data")
    out_dir.mkdir(parents=True, exist_ok=True)
    months = iter_months(START_YM, END_YM)

    all_klines: dict[str, dict[int, tuple[str, str, str, str, str]]] = {}
    all_funding: dict[str, dict[int, str]] = {}

    for sym in SYMBOLS:
        print(f"Fetching {sym} USD-M perp 4h klines + 8h funding ({months[0]}..{months[-1]})...", flush=True)
        all_klines[sym] = download_klines(sym, months)
        all_funding[sym] = download_funding(sym, months)

    common_bar_ts = sorted(set.intersection(*(set(m.keys()) for m in all_klines.values())))
    common_fund_ts = sorted(set.intersection(*(set(m.keys()) for m in all_funding.values())))

    for sym in SYMBOLS:
        kline_path = out_dir / f"{sym.lower()}_perp_4h.csv"
        with kline_path.open("w", encoding="utf-8", newline="\n") as fh:
            fh.write("timestamp,open,high,low,close,volume\n")
            sym_bars = all_klines[sym]
            for ts in common_bar_ts:
                o, h, l, c, v = sym_bars[ts]
                fh.write(f"{ts},{o},{h},{l},{c},{v}\n")

        fund_path = out_dir / f"{sym.lower()}_perp_funding.csv"
        with fund_path.open("w", encoding="utf-8", newline="\n") as fh:
            fh.write("timestamp,rate\n")
            sym_fund = all_funding[sym]
            for ts in common_fund_ts:
                fh.write(f"{ts},{sym_fund[ts]}\n")

        print(
            f"  {sym}: {len(common_bar_ts)} 4h bars ({sha256_file(kline_path)[:16]}...) | "
            f"{len(common_fund_ts)} 8h funding settlements ({sha256_file(fund_path)[:16]}...)"
        )

    print(
        f"Aligned bar window: {common_bar_ts[0]}..{common_bar_ts[-1]} ms "
        f"({len(common_bar_ts)} bars/symbol, {len(common_fund_ts)} funding settlements/symbol)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
