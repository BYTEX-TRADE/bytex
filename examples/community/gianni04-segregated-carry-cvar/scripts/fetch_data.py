#!/usr/bin/env python3
"""Free, unauthenticated Binance data for the carry study (stdlib only).

  fetch  --window is|oos [--data DIR]   download archives, verify sha256 against .CHECKSUM (idempotent)
  csv    --window is|oos [--data DIR]   parse raw files into close-stamped CSVs, check them, write stats
  manifest [--data DIR]                 merge stats into DATA_MANIFEST.json

Firewall: nothing here prints or records a price, rate or return; errors name file and line only.

Window rules. Archives are OPEN-stamped; output bars are CLOSE-stamped (open + 1h). A bar belongs to a
window by its OPEN time, so the bar opening 2023-12-31T23:00 (stamped 2024-01-01T00:00) is IS. A funding
settlement belongs by its own time, so the 2024-01-01T00:00 settlement is OOS. Funding times are snapped
to the nearest hour (raw value kept). Gaps are listed, never filled.
"""
import argparse, csv, datetime as dt, hashlib, io, json, pathlib, sys, time, urllib.error, urllib.request, zipfile
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal

BASE = "https://data.binance.vision/data"
FAPI = "https://fapi.binance.com/fapi/v1/fundingRate"
UA = {"User-Agent": "bytex-data/1.0"}
COINS = ("BTC", "ETH", "SOL")
HOUR = 3_600_000_000  # microseconds
UTC = dt.timezone.utc
WINDOWS = {"is": (dt.date(2021, 1, 1), dt.date(2023, 12, 31)), "oos": (dt.date(2024, 1, 1), dt.date(2026, 12, 28))}
# The last month of the OOS window has no monthly archive yet: daily zips, funding from REST.
PARTIAL = (2026, 12)
TREE = {"spot": "spot", "perp": "futures/um"}
HERE = pathlib.Path(__file__).resolve().parent


def us(day):
    return int(dt.datetime(day.year, day.month, day.day, tzinfo=UTC).timestamp()) * 1_000_000


def iso(t):
    return dt.datetime.fromtimestamp(t // 1_000_000, UTC).strftime("%Y-%m-%dT%H:%M:%SZ")


def months(lo, hi):
    y, m = lo.year, lo.month
    while (y, m) <= (hi.year, hi.month):
        yield y, m
        y, m = (y + 1, 1) if m == 12 else (y, m + 1)


def days(lo, hi):
    while lo <= hi:
        yield lo
        lo += dt.timedelta(days=1)


def get(url):
    """Bytes, or None on 404. Backs off on rate limits; a geo block or ban is fatal, never worked around."""
    for attempt in range(5):
        try:
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=60) as r:
                return r.read()
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
            if e.code in (403, 418, 451):
                raise SystemExit(f"refused (HTTP {e.code}) by {url}; stopping")
            wait = int(e.headers.get("Retry-After") or 5 * (attempt + 1))
        except (urllib.error.URLError, TimeoutError):
            wait = 5 * (attempt + 1)
        time.sleep(wait)
    raise SystemExit(f"giving up on {url}")


def kline_urls(market, symbol, lo, hi):
    """(file name, url) pairs covering the window."""
    out = []
    for y, m in months(lo, hi):
        if (y, m) == PARTIAL:
            out += [daily(market, symbol, d) for d in days(dt.date(y, m, 1), hi)]
        else:
            name = f"{symbol}-1h-{y}-{m:02d}.zip"
            out.append((name, f"{BASE}/{TREE[market]}/monthly/klines/{symbol}/1h/{name}"))
    return out


def daily(market, symbol, d):
    name = f"{symbol}-1h-{d.isoformat()}.zip"
    return name, f"{BASE}/{TREE[market]}/daily/klines/{symbol}/1h/{name}"


def funding_urls(symbol, lo, hi):
    out = []
    for y, m in months(lo, hi):
        if (y, m) != PARTIAL:
            name = f"{symbol}-fundingRate-{y}-{m:02d}.zip"
            out.append((name, f"{BASE}/futures/um/monthly/fundingRate/{symbol}/{name}"))
    return out


def download(folder, name, url):
    """Verified archive in folder; returns its ledger entry, or None when the server has no such file."""
    path, check = folder / name, folder / (name + ".CHECKSUM")
    if not (path.exists() and check.exists()):
        sums, body = get(url + ".CHECKSUM"), get(url)
        if body is None and sums is None:
            return None
        if body is None or sums is None:
            raise SystemExit(f"file or checksum missing: {url}")
        check.write_bytes(sums)
        path.write_bytes(body)
    body = path.read_bytes()
    want = check.read_text(encoding="ascii").split()[0].lower()
    got = hashlib.sha256(body).hexdigest()
    if got != want:
        path.unlink()
        check.unlink()
        raise SystemExit(f"sha256 mismatch, removed: {name}")
    return {"file": name, "url": url, "bytes": len(body), "sha256": got, "checksum_verified": True}


def rest_funding(folder, symbol, lo, hi):
    """REST pages have no published checksum: the raw body is stored and hashed here."""
    name = f"{symbol}-fundingRate-rest-{PARTIAL[0]}-{PARTIAL[1]:02d}.json"
    start = us(dt.date(*PARTIAL, 1)) // 1000 - 60_000
    end = us(hi + dt.timedelta(days=1)) // 1000 - 1
    url = f"{FAPI}?symbol={symbol}&startTime={start}&endTime={end}&limit=1000"
    path = folder / name
    if not path.exists():
        body = get(url)
        if body is None or len(json.loads(body)) >= 1000:
            raise SystemExit(f"REST funding unusable: {symbol}")
        path.write_bytes(body)
    body = path.read_bytes()
    return {"file": name, "url": url, "bytes": len(body), "sha256": hashlib.sha256(body).hexdigest(),
            "checksum_verified": False}


def save_ledger(folder, entries):
    today = dt.datetime.now(UTC).date().isoformat()
    path = folder / "_downloads.json"
    old = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}
    for e in entries:
        e["retrieved"] = old.get(e["file"], {}).get("retrieved", today)
        old[e["file"]] = e
    path.write_text(json.dumps(old, indent=1, sort_keys=True), encoding="utf-8")


def fetch(window, data):
    lo, hi = WINDOWS[window]
    folder = data / "raw" / window
    folder.mkdir(parents=True, exist_ok=True)
    jobs = []
    for coin in COINS:
        symbol = coin + "USDT"
        for market in TREE:
            (folder / market).mkdir(exist_ok=True)
            jobs += [(folder / market, n, u) for n, u in kline_urls(market, symbol, lo, hi)]
        (folder / "funding").mkdir(exist_ok=True)
        jobs += [(folder / "funding", n, u) for n, u in funding_urls(symbol, lo, hi)]
    with ThreadPoolExecutor(4) as pool:
        results = list(pool.map(lambda j: (j, download(*j)), jobs))
    missing = [j[2] for j, r in results if r is None]
    for sub in ("spot", "perp", "funding"):
        entries = [r for j, r in results if r and j[0].name == sub]
        if sub == "funding" and (hi.year, hi.month) == PARTIAL:
            entries += [rest_funding(folder / sub, c + "USDT", lo, hi) for c in COINS]
        save_ledger(folder / sub, entries)
    print(f"{window}: {len(jobs) - len(missing)} archives verified, {len(missing)} missing on server")
    for url in missing:
        print("  MISSING", url)


def rows_of(path):
    """(line number, fields) of the single member of a zip, read in memory."""
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        if len(names) != 1:
            raise SystemExit(f"{path.name}: expected one member")
        text = io.TextIOWrapper(io.BytesIO(z.read(names[0])), encoding="utf-8", newline="")
    yield from enumerate(csv.reader(text), 1)


def decimals(text):
    return len(text.partition(".")[2].rstrip("0"))


class Series:
    def __init__(self):
        self.bars, self.files = {}, []
        self.dups = self.conflicts = self.outside = 0
        self.bad_close = set()  # distinct bars: a daily re-read must not count twice
        self.price_decimals = self.volume_decimals = 0

    def read(self, path, lo, hi, only_missing=False):
        info = {"file": path.name, "rows": 0, "header": False, "unit": None}
        added = 0
        for line, f in rows_of(path):
            where = f"{path.name}:{line}"
            if line == 1 and not f[0].isdigit():
                info["header"] = True
                continue
            if len(f) != 12:
                raise SystemExit(f"{where}: field count")
            opened, closed = int(f[0]), int(f[6])
            unit = "us" if opened >= 100_000_000_000_000 else "ms"
            if info["unit"] not in (None, unit):
                raise SystemExit(f"{where}: mixed time units")
            info["unit"] = unit
            scale = 1 if unit == "us" else 1000
            opened, end = opened * scale, closed * scale
            info["rows"] += 1
            if opened % HOUR:
                raise SystemExit(f"{where}: open time off the hour")
            if end != opened + HOUR - scale:
                self.bad_close.add(opened)
            if not lo <= opened < hi:
                self.outside += 1
                continue
            row = tuple(f[1:6])  # open, high, low, close, BASE volume (column 7 is quote volume)
            if opened in self.bars:
                if not only_missing:
                    self.dups += 1
                    self.conflicts += self.bars[opened] != row
                continue
            self.bars[opened] = row
            added += 1
        self.files.append(info)
        return added

    def stats(self, lo, hi):
        ohlc = zero = 0
        for o, h, l, c, v in self.bars.values():
            d = [Decimal(x) for x in (o, h, l, c)]
            ohlc += not (d[2] > 0 and d[2] <= min(d[0], d[3]) and d[1] >= max(d[0], d[3]))
            zero += Decimal(v) == 0
            self.price_decimals = max(self.price_decimals, *map(decimals, (o, h, l, c)))
            self.volume_decimals = max(self.volume_decimals, decimals(v))
        gaps = []
        for t in range(lo, hi, HOUR):
            if t not in self.bars:
                stamp = t + HOUR
                if gaps and gaps[-1]["_end"] == t:
                    gaps[-1].update(last=iso(stamp), bars=gaps[-1]["bars"] + 1, _end=stamp)
                else:
                    gaps.append({"first": iso(stamp), "last": iso(stamp), "bars": 1, "_end": stamp})
        for g in gaps:
            del g["_end"]
        keys = sorted(self.bars)
        return {"rows": len(keys), "expected": (hi - lo) // HOUR, "first": iso(keys[0] + HOUR),
                "last": iso(keys[-1] + HOUR), "gaps_close_stamped": gaps, "missing_bars": sum(g["bars"] for g in gaps),
                "duplicates": self.dups, "conflicting_duplicates": self.conflicts, "ohlc_violations": ohlc,
                "zero_volume_bars": zero, "rows_outside_window": self.outside, "close_time_mismatch": len(self.bad_close),
                "max_price_decimals": self.price_decimals, "max_volume_decimals": self.volume_decimals,
                "files": self.files}


def build_klines(data, window, coin, market):
    lo_day, hi_day = WINDOWS[window]
    lo, hi = us(lo_day), us(hi_day + dt.timedelta(days=1))
    symbol, folder = coin + "USDT", data / "raw" / window / market
    series = Series()
    for name, _ in kline_urls(market, symbol, lo_day, hi_day):
        if (folder / name).exists():
            series.read(folder / name, lo, hi)
    # A hole in a monthly archive may exist in the daily one: recover real venue rows only.
    missing_days = sorted({dt.datetime.fromtimestamp(t // 1_000_000, UTC).date()
                           for t in range(lo, hi, HOUR) if t not in series.bars})
    recovered, tried, extra = 0, 0, []
    for d in missing_days:
        name, url = daily(market, symbol, d)
        entry = download(folder, name, url)
        tried += 1
        if entry:
            extra.append(entry)
            recovered += series.read(folder / name, lo, hi, only_missing=True)
    if extra:
        save_ledger(folder, extra)
    stats = series.stats(lo, hi)
    stats.update(gap_days_tried_daily=tried, recovered_from_daily=recovered)
    out = data / f"csv_{window}" / f"{coin.lower()}_{market}_1h.csv"
    with out.open("w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow(("time", "open", "high", "low", "close", "base_volume"))
        w.writerows((iso(t + HOUR), *series.bars[t]) for t in sorted(series.bars))
    return out, stats


def funding_records(folder, symbol, lo_day, hi_day):
    for name, _ in funding_urls(symbol, lo_day, hi_day):
        path = folder / name
        if not path.exists():
            continue
        for line, f in rows_of(path):
            if line == 1 and not f[0].isdigit():
                if f != ["calc_time", "funding_interval_hours", "last_funding_rate"]:
                    raise SystemExit(f"{name}: unexpected header")
                continue
            yield f"{name}:{line}", int(f[0]), int(f[1]), f[2]
    rest = folder / f"{symbol}-fundingRate-rest-{PARTIAL[0]}-{PARTIAL[1]:02d}.json"
    if (hi_day.year, hi_day.month) == PARTIAL and rest.exists():
        for i, r in enumerate(json.loads(rest.read_text(encoding="utf-8")), 1):
            yield f"{rest.name}:{i}", int(r["fundingTime"]), None, r["fundingRate"]


def build_funding(data, window, coin):
    lo_day, hi_day = WINDOWS[window]
    lo, hi = us(lo_day), us(hi_day + dt.timedelta(days=1))
    rows, dups, conflicts, jitter, scale, outside = {}, 0, 0, 0, 0, 0
    for where, raw_ms, interval, rate in funding_records(data / "raw" / window / "funding", coin + "USDT", lo_day, hi_day):
        if raw_ms >= 100_000_000_000_000:
            raise SystemExit(f"{where}: funding time is not milliseconds")
        hour = (raw_ms + 1_800_000) // 3_600_000 * 3_600_000
        off = raw_ms - hour
        if abs(off) > 60_000:
            raise SystemExit(f"{where}: funding time more than 60 s off the hour")
        t = hour * 1000
        if not lo <= t < hi:
            outside += 1
            continue
        if t in rows:
            dups += 1
            conflicts += Decimal(rows[t][0]) != Decimal(rate)
            continue
        jitter = max(jitter, abs(off))
        scale = max(scale, decimals(rate))
        rows[t] = (rate, raw_ms, interval)
    keys = sorted(rows)
    if any(t % HOUR for t in keys):
        raise SystemExit(f"{coin} funding: a normalised time is not on the hour")
    spacing, mismatch, per_day = {}, [], {}
    for prev, t in zip([None] + keys, keys):
        per_day[t // (24 * HOUR)] = per_day.get(t // (24 * HOUR), 0) + 1
        if prev is None:
            continue
        step = (t - prev) // HOUR
        spacing[str(step)] = spacing.get(str(step), 0) + 1
        if step != (rows[t][2] or 8):
            mismatch.append({"at": iso(t), "spacing_hours": step, "interval_column": rows[t][2]})
    off_days = [iso(d * 24 * HOUR)[:10] + f"={per_day.get(d, 0)}"
                for d in range(lo // (24 * HOUR), hi // (24 * HOUR)) if per_day.get(d, 0) != 3]
    out = data / f"csv_{window}" / f"{coin.lower()}_funding.csv"
    with out.open("w", encoding="utf-8", newline="") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow(("time", "rate", "raw_time_ms", "interval_hours"))
        w.writerows((iso(t), rows[t][0], rows[t][1], "" if rows[t][2] is None else rows[t][2]) for t in keys)
    return out, {"rows": len(keys), "expected_at_3_per_day": (hi - lo) // (8 * HOUR), "first": iso(keys[0]),
                 "last": iso(keys[-1]), "duplicates": dups, "conflicting_duplicates": conflicts,
                 "rows_outside_window": outside, "max_jitter_ms": jitter, "max_rate_decimals": scale,
                 "spacing_hours_histogram": spacing, "spacing_vs_interval_mismatches": mismatch,
                 "days_without_3_settlements": off_days}


def build_csv(window, data):
    (data / f"csv_{window}").mkdir(parents=True, exist_ok=True)
    result = {}
    for coin in COINS:
        for market in TREE:
            out, stats = build_klines(data, window, coin, market)
            result[f"{coin}_{market}"] = dict(stats, csv=out.name, csv_sha256=hashlib.sha256(out.read_bytes()).hexdigest())
        out, stats = build_funding(data, window, coin)
        result[f"{coin}_funding"] = dict(stats, csv=out.name, csv_sha256=hashlib.sha256(out.read_bytes()).hexdigest())
    (data / f"stats_{window}.json").write_text(json.dumps(result, indent=1), encoding="utf-8")
    for key, s in result.items():
        brief = {k: s[k] for k in ("rows", "expected", "expected_at_3_per_day", "missing_bars", "duplicates",
                                   "ohlc_violations", "zero_volume_bars", "recovered_from_daily",
                                   "close_time_mismatch", "max_price_decimals", "max_volume_decimals",
                                   "max_jitter_ms", "spacing_hours_histogram") if k in s}
        print(window, key, json.dumps(brief))


def catalog_hash(root):
    """Hash of instruments and Parquet content by logical key. The archive names segments and commits with random
    GUIDs, so a byte-identical tree is impossible; the logical content is what a rebuild must reproduce."""
    items = []
    for path in root.rglob("*"):
        rel = path.relative_to(root).as_posix()
        if path.suffix == ".parquet":
            key = rel.rpartition("/segments/")[0]
        elif rel.startswith("instruments/"):
            key = rel
        else:
            continue
        items.append(f"{key} {hashlib.sha256(path.read_bytes()).hexdigest()}")
    return hashlib.sha256("\n".join(sorted(items)).encode()).hexdigest()


def manifest(data, target, extra):
    doc = {"generated": dt.datetime.now(UTC).strftime("%Y-%m-%dT%H:%M:%SZ"), "venue": "Binance (spot + USD-M perpetual)",
           "tools": {"python": sys.version.split()[0], "script_sha256": hashlib.sha256(pathlib.Path(__file__).read_bytes()).hexdigest()},
           "windows": {k: [v[0].isoformat(), v[1].isoformat()] for k, v in WINDOWS.items()}}
    if extra and extra.exists():
        doc.update(json.loads(extra.read_text(encoding="utf-8")))
    doc["series"], doc["downloads"] = {}, {}
    for window in WINDOWS:
        stats = data / f"stats_{window}.json"
        if stats.exists():
            doc["series"][window] = json.loads(stats.read_text(encoding="utf-8"))
        for ledger in sorted((data / "raw" / window).glob("*/_downloads.json")):
            entries = list(json.loads(ledger.read_text(encoding="utf-8")).values())
            for e in entries:
                path = ledger.parent / e["file"]
                if path.suffix == ".json":
                    e["rows"] = len(json.loads(path.read_text(encoding="utf-8")))
                else:
                    e["rows"] = sum(f[0].isdigit() for _, f in rows_of(path))
            doc["downloads"][f"{window}/{ledger.parent.name}"] = entries
    doc["catalog_content_sha256"] = {c.name: catalog_hash(c) for c in sorted(data.glob("catalog_*"))}
    target.write_text(json.dumps(doc, indent=1), encoding="utf-8")
    entries = [e for v in doc["downloads"].values() for e in v]
    print(f"manifest: {len(entries)} files, {sum(e['bytes'] for e in entries)} bytes, "
          f"{sum(not e['checksum_verified'] for e in entries)} without published checksum -> {target}")


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("command", choices=("fetch", "csv", "manifest"))
    p.add_argument("--window", choices=tuple(WINDOWS))
    p.add_argument("--data", type=pathlib.Path, default=pathlib.Path("data/carry"))
    p.add_argument("--manifest", type=pathlib.Path, default=HERE.parent / "DATA_MANIFEST.json")
    p.add_argument("--extra", type=pathlib.Path, default=HERE / "manifest_notes.json")
    a = p.parse_args()
    if a.command == "manifest":
        manifest(a.data, a.manifest, a.extra)
    elif not a.window:
        p.error("--window is required")
    elif a.command == "fetch":
        fetch(a.window, a.data)
    else:
        build_csv(a.window, a.data)


if __name__ == "__main__":
    main()
