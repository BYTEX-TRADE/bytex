"""Reproduce the UTC repair study from the repository root (Python 3.10+, .NET 10)."""
import argparse
import csv
import hashlib
import io
import json
import subprocess
import urllib.request
import zipfile
from calendar import timegm
from datetime import date
from decimal import Decimal as D, ROUND_DOWN
from pathlib import Path

ENTRY = Path(__file__).resolve().parent
URL = "https://data.binance.vision/data/spot/monthly/klines/{symbol}/1m/"
MINUTE = 60_000
DAY = 1440 * MINUTE
CASES = ("base", "one-close", "fixed-size", "double-fee", "one-tick")


def require(condition, context):
    if not condition:
        raise ValueError(context)


def cli(*args):
    subprocess.run(["dotnet", "run", "-c", "Release", "--no-build",
                    "--project", "src/Bytex.Cli", "--", *args], check=True)


def download(cache, name, expected):
    path = cache / name
    if path.exists():
        data = path.read_bytes()
    else:
        with urllib.request.urlopen(URL.format(symbol=name.split("-")[0]) + name, timeout=120) as response:
            data = response.read()
    require(hashlib.sha256(data).hexdigest() == expected, f"Checksum mismatch: {name}")
    if not path.exists():
        path.write_bytes(data)
    return zipfile.ZipFile(io.BytesIO(data))


def history(year, cache, asset="BTC"):
    manifest = {name: digest for digest, name in
                (s.split() for s in (ENTRY / "archives.sha256").read_text().splitlines())}
    expected = timegm(date(year, 1, 1).timetuple()) * 1000
    scale = 1000 if year >= 2025 else 1
    # Missing minutes invalidate the session. Never synthesize prices.
    omitted = {timegm((2023, 3, 24, 0, 0, 0)) * 1000}
    if asset == "SOL":
        omitted.add(timegm((2023, 2, 14, 0, 0, 0)) * 1000)
    for month in range(1, 12 if year == 2026 else 13):
        name = f"{asset}USDT-1m-{year}-{month:02}.zip"
        with download(cache, name, manifest[name]) as archive:
            with archive.open(name[:-3] + "csv") as binary:
                for row in csv.reader(io.TextIOWrapper(binary, encoding="ascii")):
                    start, end = int(row[0]), int(row[6])
                    if start // scale // DAY * DAY in omitted:
                        continue
                    if expected in omitted:
                        expected += DAY
                    require(start == expected * scale and end == start + MINUTE * scale - 1,
                            f"Missing, repeated or malformed candle at {expected} in {name}")
                    o, h, low, c, v = map(D, row[1:6])
                    require(0 < low <= min(o, c) <= max(o, c) <= h and v >= 0, row)
                    # Bytex 1.0.1 expects the exclusive right edge of a completed candle.
                    yield (end + 1) // scale, o, h, low, c, v
                    expected += MINUTE
    end = date(2026, 12, 1) if year == 2026 else date(year + 1, 1, 1)
    require(expected == timegm(end.timetuple()) * 1000, "Incomplete period")


def fixture():
    start = timegm((2025, 1, 1, 0, 0, 0))
    for i in range(7 * 1440):
        day, m = divmod(i, 1440)
        above = (m >= 1438, m < 5 or m == 1439, m < 5 or m >= 1438,
                 m == 0 or 2 <= m <= 4, m < 5, 957 <= m <= 959, 958 <= m <= 960)[day]
        yield (start + (i + 1) * 60) * 1000, D(50000), D(50110), D(50000 if m else 49800), D(50100 if above else 50000), D(10)


def prepare(rows, work):
    # Independent entry oracle. Preserve both confirmation lengths for the paired comparison.
    work.mkdir(parents=True)
    signals = {1: {}, 3: {}}
    previous = None
    source = work / "minutes.csv"
    with source.open("w", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow("timestamp open high low close volume".split())
        for count, row in enumerate(rows, 1):
            writer.writerow(row)
            stamp, o, _, low, close, _ = row
            day = (stamp - 1) // DAY
            if day != previous:
                opening, minimum, streak, bar = o, low, 0, 0
                previous = day
            minimum = min(minimum, low)
            streak = streak + 1 if minimum <= opening * D("0.997") and close > opening else 0
            bar += 1
            if bar <= 960 and streak in signals:
                signals[streak].setdefault(day, (stamp * 1_000_000, close))
    catalog = work / "catalog"
    cli("catalog", "add-instrument", "--path", catalog, "--file", ENTRY / "spot.instrument")
    cli("catalog", "import-csv", "--kind", "bars", "--path", catalog, "--file", source,
        "--instrument", "bx-market:v2/SIM/BTCUSDT", "--timestamp-format", "unix_ms",
        "--candle-series", "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider")
    cli("catalog", "check", "--path", catalog)
    cli("documents", "validate", "--document", ENTRY / "baseline.json", "--catalog", catalog)
    return count, signals


def replay(work, case, balance=100000):
    cfg = json.loads((ENTRY / "backtest.json").read_text())
    cfg["data"][0]["catalogPath"] = str(work / "catalog")
    cfg["strategies"][0]["payload"]["documentPath"] = str(ENTRY / "baseline.json")
    venue = cfg["venues"][0]
    venue["startingBalances"] = [f"{balance} USDT"]
    if case == "double-fee":
        venue["feeModel"] = {"kind": "percent", "rate": 0.002}
    if case == "one-tick":
        venue["probSlippage"] = 1
    if case in ("one-close", "fixed-size"):
        doc = json.loads((ENTRY / "baseline.json").read_text())
        if case == "one-close":
            next(p for p in doc["parameters"] if p["name"] == "confirmBars")["value"] = "1"
        else:
            order = next(n for n in doc["nodes"] if n["id"] == "enter")
            order["params"]["sizing"] = {"mode": "fixed", "value": "0.05"}
        document = work / f"{case}-strategy.json"
        document.write_text(json.dumps(doc))
        cfg["strategies"][0]["payload"]["documentPath"] = str(document)
        cli("documents", "validate", "--document", document, "--catalog", work / "catalog")
    config = work / f"{case}.json"
    config.write_text(json.dumps(cfg, indent=2))
    cli("backtest", "--config", config, "--output", work / case)
    return work / case / "session-repair" / "result.json"


def audit(path, count, signals, case, balance=100000):
    """Check the actual order stream, including split fills, against the input candles."""
    r = json.loads(path.read_bytes(), parse_float=D)
    require(not r["faultedStrategies"] and r["iterations"] == count, "Replay incomplete")
    buys = [o for o in r["orders"] if o["side"] == "buy"]
    expected = dict(signals[1 if case == "one-close" else 3].values())
    require([o["createdTime"] for o in buys] == list(expected), "Signal mismatch")
    require(len(buys) == len(r["positions"]) and all(p["side"] == "flat" for p in r["positions"]),
            "Unexpected open position or trade count")
    orders = {o["clientOrderId"]: o for o in r["orders"]}
    require(all(o["status"] in ("filled", "canceled") for o in orders.values()), "Order failure")
    rate = D("0.002" if case == "double-fee" else "0.001")
    cash, fees, btc, turnover = D(balance), D(0), D(0), D(0)
    executed = {}
    capped = 0
    largest = D(0)
    for fill in r["fills"]:
        oid = fill["clientOrderId"]
        order = orders[oid]
        buy = fill["side"] == "buy"
        qty = D(fill["lastQty"])
        if buy and oid not in executed:
            close = D(expected[order["createdTime"]])
            limit = D("0.05")
            if case != "fixed-size":
                limit = min(limit, cash * D("0.05") / close, D(5000) / close)
            want = limit.quantize(D("0.000001"), rounding=ROUND_DOWN)
            require(btc == 0 and D(order["quantity"]) == want, (oid, want, order["quantity"]))
            require(D(order["sizingReferencePrice"]) == close, "Unexpected sizing reference")
            largest = max(largest, want * close)
            capped += want < D("0.05")
        executed[oid] = executed.get(oid, 0) + qty
        value = qty * D(fill["lastPx"])
        amount, unit = fill["commission"].split()
        require(unit == "USDT" and abs(D(amount) - rate * value) <= D("1e-8"), fill)
        cash += (-value if buy else value) - D(amount)
        btc += qty if buy else -qty
        turnover += value
        fees += D(amount)
        require(cash >= 0 and 0 <= btc <= D("0.05"), "Cash or inventory outside limits")
    for oid, order in orders.items():
        require(executed.get(oid, 0) == D(order["filledQuantity"]), oid)
    usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
    require(btc == 0 and cash == usdt["endingBalance"] and fees == usdt["totalCommissions"],
            (cash, fees, usdt))
    peak, drawdown = D(balance), D(0)
    for point in r["equityCurves"]["USDT"]:
        peak = max(peak, point["equity"])
        drawdown = max(drawdown, peak - point["equity"])
    require(drawdown == usdt["maxDrawdown"], "Drawdown mismatch")
    gross = cash - balance + fees
    return dict(bars=count, trades=len(buys), fills=len(r["fills"]), capped=capped,
                max_signal_usdt=f"{largest:.2f}", gross=f"{gross:.2f}", fees=f"{fees:.2f}",
                net=f"{cash - balance:.2f}", max_dd=f"{drawdown:.2f}",
                net_extra_5bp=f"{cash - balance - turnover * D('0.0005'):.2f}",
                breakeven_bps=f"{gross * 10000 / turnover:.2f}",
                fills_sha256=hashlib.sha256(json.dumps(r["fills"], sort_keys=True, default=str).encode()).hexdigest())


def boundary(work):
    count, signals = prepare(fixture(), work)
    times = [(t // 60_000_000_000) % 1440 for t, _ in signals[3].values()]
    require(times == [3, 3, 5, 3, 960], times)
    for balance in (50000, 100000):
        case = f"cash-{balance}"
        path = replay(work, case, balance)
        result = audit(path, count, signals, case, balance)
        require(result["capped"] == (5 if balance == 50000 else 0), result)
    # A high price and excess cash isolate the 5,000 USDT absolute ceiling.
    high = work / "high"
    rows = ((t, 3*o, 3*h, 3*low, 3*c, v) for t, o, h, low, c, v in fixture())
    count, signals = prepare(rows, high)
    result = audit(replay(high, "cash-200000", 200000), count, signals, "cash-200000", 200000)
    require(result["capped"] == 5 and D(result["max_signal_usdt"]) <= 5000, result)
    print("UTC rollover, interruption, cutoff and all three sizing limits passed.")


def plot(out):
    """Month-end cumulative cash P&L. All positions must be flat at each cutoff."""
    parts = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 940 342" font-family="sans-serif" font-size="13" fill="#334155">',
             '<title>Monthly cumulative P&amp;L in USDT before and after commissions</title>',
             '<rect width="940" height="342" fill="#f8fafc"/>',
             '<text x="26" y="30" font-size="17" font-weight="bold">Session repair  /  Cumulative P&amp;L in USDT</text>',
             '<text x="642" y="30" fill="#087660">Before fees</text>',
             '<text x="781" y="30" fill="#b3401e">After fees (10 bp)</text>']
    for year, left, label in [(2024, 83, "Reference"), (2025, 536, "Holdout")]:
        gross = fees = inventory = D(0)
        months = {0: (0, 0)}
        with (out / str(year) / "base/session-repair/fills.csv").open() as stream:
            for f in csv.DictReader(stream):
                m = int(f["EventTime"][5:7])
                require(m in months or inventory == 0, "Position crosses month end")
                signed = D(f["LastQty"]) * (1 if f["Side"] == "Buy" else -1)
                inventory += signed
                gross -= signed * D(f["LastPx"])
                fees += D(f["Commission"].split()[0])
                months[m] = (gross, gross - fees)
        require(inventory == 0 and len(months) == 13, "Incomplete chart period")
        parts.append(f'<text x="{left}" y="65" font-size="16" font-weight="bold">{year} · {label}</text>')
        for tick in (-1000, 0, 1000):
            y = 190 - tick * 0.075
            color = "#94a3b8" if tick == 0 else "#dce3ed"
            parts.append(f'<path d="M{left} {y}h336" stroke="{color}"/>')
            parts.append(f'<text x="{left-9}" y="{y+4}" text-anchor="end">{tick:,}</text>')
        for i, color in enumerate(("#087660", "#b3401e")):
            coords = [(left+28*m, 190-float(months[m][i])*0.075) for m in range(13)]
            points = " ".join(f"{x},{y:.2f}" for x, y in coords)
            parts.append(f'<polyline points="{points}" fill="none" stroke="{color}" stroke-width="3"/>')
            x, y = coords[-1]
            parts.append(f'<text x="{x+6}" y="{y+4:.2f}" fill="{color}">{months[12][i]:+,.0f}</text>')
        for m, name in enumerate(("Start", "Mar", "Jun", "Sep", "Dec")):
            parts.append(f'<text x="{left+84*m}" y="316" text-anchor="middle">{name}</text>')
    (out / "monthly.svg").write_text("\n".join(parts + ["</svg>", ""]), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=Path("archive-cache"))
    parser.add_argument("--out", type=Path, required=True, help="New output directory")
    parser.add_argument("--boundary", action="store_true", help="Only run offline regression fixtures")
    args = parser.parse_args()
    if args.boundary:
        boundary(args.out)
        return
    args.cache.mkdir(exist_ok=True, parents=True)
    rows = []
    for year in (2024, 2025):
        work = args.out / str(year)
        count, signals = prepare(history(year, args.cache), work)
        for case in CASES:
            result = audit(replay(work, case), count, signals, case)
            rows.append(dict(year=year, case=case, **result))
            print(rows[-1], flush=True)
    with (args.out / "results.csv").open("w", newline="") as out:
        writer = csv.DictWriter(out, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)
    plot(args.out)
    require((args.out / "monthly.svg").read_bytes().replace(b"\r\n", b"\n") ==
            (ENTRY / "monthly.svg").read_bytes().replace(b"\r\n", b"\n"), "Month-end chart changed")
    require((args.out / "results.csv").read_text() == (ENTRY / "results.csv").read_text(),
            "Results differ from the pinned run. Compare the two results.csv files.")
    print("Both years and all controls match, including every fill digest.")


if __name__ == "__main__":
    main()
