"""Replay the BTC grid and optional cross-market controls with Bytex 1.0.1."""
import argparse
import csv
import json
import itertools
import subprocess
from concurrent.futures import ThreadPoolExecutor
from datetime import date, datetime, timezone
from decimal import Decimal as D
from pathlib import Path

from study import ENTRY, history, require

ASSETS = ("BTC", "ETH", "SOL")
YEARS = range(2022, 2027)
GRID = tuple(itertools.product(range(2, 6), range(1, 6), (4, 6, 8)))
BASE, FIRST = (3, 3, 6), (3, 1, 6)
VARIANTS = ("plain", "veto", "atr")


def count(asset, y):
    end = date(y, 12, 1) if y == 2026 else date(y+1, 1, 1)
    return ((end-date(y, 1, 1)).days - int(y == 2023)*(1+(asset == "SOL")))*1440


def pick(scores, year):
    def rank(k):
        previous = [scores[y, k] for y in (year-2, year-1)]
        return -sum(x for x, _ in previous), max(dd for _, dd in previous), k
    return min(GRID, key=rank)


def strategy(asset, key, variant="plain"):
    depth, closes, stop = key
    doc = json.loads((ENTRY/"baseline.json").read_text().replace("BTCUSDT", asset+"USDT"))
    params = {p["name"]: p for p in doc["parameters"]}
    params["excursion"]["value"] = str(-D(depth)/10)
    params["confirmBars"]["value"] = str(closes)
    nodes = {p["id"]: p["params"] for p in doc["nodes"] if "params" in p}
    nodes["enter"]["sizing"]["value"] = {"BTC": "0.05", "ETH": "1", "SOL": "20", "BNB": "10", "LTC": "20",
                                         "XRP": "2000", "ADA": "2000"}[asset]
    nodes["protect"]["stop"]["offset"]["value"] = str(D(stop)/10)
    nodes["protect"]["target"]["value"] = str(D(stop)/5)
    if variant != "plain":
        guard(doc, nodes["protect"], variant)
    return doc


def run(*args):
    p = subprocess.run(["dotnet", "src/Bytex.Cli/bin/Release/net10.0/bytex.dll", *args],
                       stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
    require(p.returncode == 0, (args, p.stdout[-1500:]))


def prepare(work, cache, asset, year):
    folder = work/asset/str(year)
    folder.mkdir(parents=True)
    source = folder/"minutes.csv"
    with source.open("w", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow("timestamp open high low close volume".split())
        for i, row in enumerate(history(year, cache, asset), 1):
            writer.writerow(row)
    require(i == count(asset, year), (asset, year, i))
    import_market(folder, asset)


def import_market(folder, asset, precision=None, step=1):
    source = folder/"minutes.csv"
    market = json.loads((ENTRY/"spot.instrument").read_text().replace("BTC", asset))
    if asset == "SOL":
        market.update(pricePrecision=4, priceIncrement="0.0001")
    if precision is not None:
        market.update(pricePrecision=precision, priceIncrement=str(D(1).scaleb(-precision)))
    instrument = folder/"market.instrument"
    instrument.write_text(json.dumps(market))
    catalog = folder/"catalog"
    run("catalog", "add-instrument", "--path", catalog, "--file", instrument)
    run("catalog", "import-csv", "--kind", "bars", "--path", catalog, "--file", source,
        "--instrument", market["id"], "--timestamp-format", "unix_ms", "--candle-series",
        f"bx-candle:v2/SIM/{asset}USDT/minute/{step}/last/provider")
    run("catalog", "check", "--path", catalog)
    print(asset, folder.name, "catalog OK", flush=True)


def tag(key, variant):
    return variant + "-" + "".join(map(str, key))


def result(work, asset, year, key=BASE, variant="plain"):
    return work/asset/str(year)/tag(key, variant)/"session-repair"


def trial(work, asset, year, key, variant="plain"):
    folder = work/asset/str(year)
    name = tag(key, variant)
    doc, config = folder/(name+".json"), folder/(name+"-config.json")
    doc.write_text(json.dumps(strategy(asset, key, variant)))
    cfg = json.loads((ENTRY/"backtest.json").read_text().replace("BTCUSDT", asset+"USDT"))
    cfg["data"][0]["catalogPath"] = str(folder/"catalog")
    cfg["strategies"][0]["payload"]["documentPath"] = str(doc)
    config.write_text(json.dumps(cfg))
    run("backtest", "--config", config, "--output", folder/name)
    print(asset, year, name, flush=True)


def read(path):
    with path.open() as f:
        return list(csv.DictReader(f))


def save(path, rows):
    with path.open("w", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(rows[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def daily(positions):
    out = {}
    for p in positions:
        day = p["TsOpened"][:10]
        require(p["Side"] == "Flat" and p["TsClosed"][:10] == day and day not in out, p)
        out[day] = D(p["RealizedPnl"].split()[0])
    return out


def reconcile(acct, net, cash):
    # Portfolio rounds positions, venue rounds the accumulated balance.
    require(net == acct["totalPnl"], ("positions", net, acct["totalPnl"]))
    require((cash+100000).quantize(D("1e-8")) == acct["endingBalance"], ("fills", cash, acct))


def summary(path, year, asset="BTC", expected_bars=None):
    with (path/"result.json").open() as f:
        prefix = f.read(65536)
    require('"equityCurves":' in prefix, path)
    data = json.loads(prefix.split('"equityCurves":')[0].rstrip().removesuffix(",")+"}", parse_float=D)
    require(not data["faultedStrategies"] and data["iterations"] == (expected_bars or count(asset, year)), path)
    acct = next(a for a in data["currencies"] if a["currency"] == "USDT")
    trades = daily(read(path/"positions.csv"))
    fees = cash = inventory = D(0)
    for fill in read(path/"fills.csv"):
        qty = D(fill["LastQty"])*(1 if fill["Side"] == "Buy" else -1)
        fee = D(fill["Commission"].split()[0])
        inventory += qty
        fees += fee
        cash -= qty * D(fill["LastPx"]) + fee
        require(inventory >= 0, fill)
    require(not inventory and fees == acct["totalCommissions"] and len(trades) == data["totalPositions"], path)
    net = sum(trades.values())
    reconcile(acct, net, cash)
    return dict(trades=len(trades), net=net, fees=fees, drawdown=acct["maxDrawdown"])


def paired(one, three):
    require(three.keys() <= one.keys(), "Unmatched third close")
    skipped = one.keys()-three.keys()
    return (len(skipped), sum(one[d] < 0 for d in skipped), -sum(one[d] for d in skipped),
            sum(three[d]-one[d] for d in three))


def longest(opening, bars):
    best = streak = 0
    dipped = False
    for low, close in bars:
        dipped |= low <= opening*D("0.997")
        streak = streak+1 if dipped and close > opening else 0
        best = max(best, streak)
    return best


def attribution(work, y):
    first = read(result(work, "BTC", y, FIRST)/"positions.csv")
    a = daily(first)
    b = daily(read(result(work, "BTC", y)/"positions.csv"))
    skipped, losses, avoided, shared = paired(a, b)
    require(avoided+shared == sum(b.values())-sum(a.values()), "Pairing mismatch")
    wanted = {(date.fromisoformat(d)-date(1970, 1, 1)).days: d for d in a.keys()-b.keys()}
    samples = {d: [] for d in wanted.values()}
    with (work/"BTC"/str(y)/"minutes.csv").open() as stream:
        next(stream)
        for line in stream:
            day = wanted.get((int(line.partition(",")[0])-1)//86400000)
            if day:
                samples[day].append(line.split(","))
    details = []
    for p in first:
        d = p["TsOpened"][:10]
        if d not in samples:
            continue
        rows = samples[d]
        opening = D(rows[0][1])
        bars = [(D(row[3]), D(row[4])) for row in rows]
        best = longest(opening, bars[:960])
        require(len(rows) == 1440 and 1 <= best < 3, d)
        details.append(dict(day=d, first_utc=p["TsOpened"][11:19], first_net=a[d], exit=p["ExitReason"],
                            best_to_cutoff=best, best_full_day=longest(opening, bars)))
    return dict(year=y, shared=len(b), skipped=skipped, losses=losses, avoided=avoided,
                shared_delta=shared, net_delta=avoided+shared), details


def signals(rows):
    """Independently reconstruct all 20 entry paths in one pass."""
    hits = {(d, c): [] for d in range(2, 6) for c in range(1, 6)}
    previous = None
    for stamp, o, low, close in rows:
        day, elapsed = divmod(stamp-1, 86400000)
        if day != previous:
            previous, opening = day, o
            thresholds = {d: opening*D(1000-d)/1000 for d in range(2, 6)}
            streaks = dict.fromkeys(thresholds, 0)
            seen = set()
        if elapsed >= 960*60000:
            continue
        for depth, level in thresholds.items():
            if low <= level:
                seen.add(depth)
            streaks[depth] = streaks[depth]+1 if depth in seen and close > opening else 0
            k = depth, streaks[depth]
            if k in hits and (not hits[k] or (hits[k][-1]-1)//86400000 != day):
                hits[k].append(stamp)
    return hits


def buys(path):
    return [int(datetime.fromisoformat(o["CreatedTime"][:19]).replace(tzinfo=timezone.utc).timestamp())*1000
            for o in read(path/"orders.csv") if o["Side"] == "Buy"]


def signal_check(work, year, keys):
    with (work/"BTC"/str(year)/"minutes.csv").open() as stream:
        next(stream)
        hits = signals((int(t), D(o), D(low), D(c)) for t, o, _, low, c, _ in csv.reader(stream))
    for k in keys:
        require(buys(result(work, "BTC", year, k)) == hits[k[:2]], (year, k, "Signal mismatch"))
    print("Verified entry times", year, len(keys), flush=True)


def grid_report(work):
    scores, rows = {}, []
    for year in YEARS[:-1]:
        signal_check(work, year, GRID)
        for k in GRID:
            metrics = summary(result(work, "BTC", year, k), year)
            scores[year, k] = metrics["net"], metrics["drawdown"]
            rows.append(dict(year=year, drop_pct=D(k[0])/10, closes=k[1], stop_pct=D(k[2])/10, **metrics))
    save(work/"grid.csv", rows)
    return {y: pick(scores, y) for y in (2024, 2025, 2026)}


def folds(work, picks):
    signal_check(work, 2026, sorted({BASE, FIRST, picks[2026]}))
    results, pairs, details = [], [], []
    for y in YEARS:
        pair, dates = attribution(work, y)
        pairs.append(pair)
        details.extend(dates)
        keys = {"one": FIRST, "fixed": BASE}
        if y in picks:
            keys["rolling"] = picks[y]
        for role, k in keys.items():
            row = summary(result(work, "BTC", y, k), y)
            results.append(dict(year=y, role=role, train=f"{y-2}-{y-1}" if role == "rolling" else "",
                                drop_pct=D(k[0])/10, closes=k[1], stop_pct=D(k[2])/10, **row))
    save(work/"folds.csv", results)
    save(work/"pairs.csv", pairs)
    save(work/"skipped.csv", details)


def guard(doc, protect, variant):
    """Consume the first opportunity before applying the veto."""
    require(variant in ("atr", "veto"), variant)
    if variant == "atr":
        protect.update(stop={"anchor": "entry", "offset": {"unit": "atr", "value": "4"}},
                       target={"unit": "r", "value": "2"})
        doc["edges"].append({"from": "atr:value", "to": "protect:atr"})
    doc["nodes"].extend([
        {"id": "atr", "type": "ind.atr", "params": {"period": 14}},
        {"id": "fraction", "type": "ind.math", "params": {"op": "divide"}},
        {"id": "quiet", "type": "cond.compare", "params": {"op": "lte", "value": "0.0015"}},
        {"id": "positive", "type": "cond.compare", "params": {"op": "gt", "value": "0"}},
        {"id": "safe", "type": "cond.all"}])
    doc["edges"].remove({"from": "first:out", "to": "enter:trigger"})
    doc["edges"].extend({"from": a, "to": b} for a, b in [
        ("bars:bars", "atr:bars"), ("atr:value", "fraction:a"), ("bars:close", "fraction:b"),
        ("fraction:value", "quiet:a"), ("atr:value", "positive:a"),
        ("first:out", "safe:a"), ("quiet:out", "safe:b"),
        ("positive:out", "safe:c"), ("safe:out", "enter:trigger")])


def atr_signals(rows):
    """Wilder ATR continues across sessions. A vetoed day has no second attempt."""
    previous = prev_close = None
    atr = D(0)
    hits = []
    for i, (stamp, o, high, low, close) in enumerate(rows, 1):
        day, elapsed = divmod(stamp-1, 86400000)
        if day != previous:
            opening, minimum, streak, used = o, low, 0, False
            previous = day
        tr = high-low if prev_close is None else max(high, prev_close)-min(low, prev_close)
        atr += (tr-atr)/min(i, 14)
        prev_close = close
        minimum = min(low, minimum)
        streak = streak+1 if minimum <= opening*D("0.997") and close > opening else 0
        if not used and streak == 3 and elapsed < 960*60000:
            used = True
            if i >= 14 and 0 < atr <= close*D("0.0015"):
                hits.append(stamp)
    return hits


def overlay(pnl):
    """Closed-trade stress scenario, without rematching or recomputing fills."""
    equity = peak = D(100000)
    worst = D(0)
    streak = resume = halved = paused = blocked = 0
    for day in sorted(pnl):
        ordinal = date.fromisoformat(day).toordinal()
        if equity <= peak*D("0.99"):
            blocked += 1
            continue
        if ordinal < resume:
            paused += 1
            continue
        half = equity <= peak*D("0.995")
        halved += int(half)
        change = pnl[day]/(2 if half else 1)
        equity += change
        peak = max(peak, equity)
        worst = max(worst, peak-equity)
        streak = streak+1 if change < 0 else 0
        if streak == 3:
            resume = ordinal+3
            streak = 0
    return dict(paused=paused, halved=halved, blocked=blocked, net=equity-100000, closed_dd=worst)


def control(base, filtered):
    return D(filtered["net"])-D(base["net"])*filtered["trades"]/base["trades"]


def risk_summary(work):
    results, scenarios = [], []
    for asset, year in itertools.product(ASSETS, YEARS):
        with (work/asset/str(year)/"minutes.csv").open() as stream:
            next(stream)
            wanted = atr_signals((int(t), D(o), D(h), D(low), D(c))
                                 for t, o, h, low, c, _ in csv.reader(stream))
        for variant in VARIANTS:
            path = result(work, asset, year, BASE, variant)
            metrics = summary(path, year, asset)
            if variant == "plain":
                original = metrics
            else:
                require(buys(path) == wanted, (asset, year, variant, "ATR mismatch"))
            delta = "" if variant == "plain" else f"{control(original, metrics):.2f}"
            results.append(dict(asset=asset, year=year, variant=variant, **metrics, vs_equal_count=delta))
            if variant == "veto":
                pnl = daily(read(path/"positions.csv"))
                scenarios.append(dict(asset=asset, year=year, source_net=metrics["net"], **overlay(pnl)))
        print("Verified", asset, year, flush=True)
    save(work/"markets.csv", results)
    save(work/"overlay.csv", scenarios)


def figures(work):
    import charts
    (work/"heatmap.svg").write_text(charts.heatmap(read(work/"grid.csv")), encoding="utf-8")
    paths = {y: result(work, "BTC", y)/"equity_USDT.csv" for y in YEARS}
    (work/"history.svg").write_text(charts.curves(paths), encoding="utf-8")
    rows = read(work/"pairs.csv")
    columns = [(label, color, [r[key] for r in rows]) for key, label, color in [
        ("avoided", "Dates skipped by waiting", "#087660"),
        ("shared_delta", "Dates traded by both rules", "#9f4228"),
        ("net_delta", "Total change", "#264e86")]]
    (work/"attribution.svg").write_text(charts.bars(
        "BTC  /  Three closes minus one, net USDT",
        "Positive means waiting helped. Both runs start flat each year. 2026 ends in November.",
        list(YEARS), columns), encoding="utf-8")
    names = [f"{asset} {y}" for asset in ASSETS for y in YEARS]
    rows = read(work/"markets.csv")
    columns = [(label, color, [r["drawdown"] for r in rows if r["variant"] == variant])
               for variant, label, color in [("plain", "Original", "#344964"),
                                             ("veto", "Veto only", "#087660"),
                                             ("atr", "Veto and ATR exit", "#a34e2e")]]
    (work/"risk.svg").write_text(charts.bars(
        "Engine drawdown  /  USDT from the running peak",
        "Smaller is better. Compare within a market and year. 2026 covers eleven months.", names, columns),
        encoding="utf-8")


def example(out, variant):
    out.mkdir(parents=True)
    doc = out/"strategy.json"
    doc.write_text(json.dumps(strategy("BTC", BASE, variant), indent=2)+"\n")
    cfg = json.loads((ENTRY/"backtest.json").read_text())
    cfg["strategies"][0]["payload"]["documentPath"] = str(doc)
    (out/"backtest.json").write_text(json.dumps(cfg, indent=2)+"\n")
    run("documents", "validate", "--document", doc, "--catalog", "./session-catalog")
    run("backtest", "--config", out/"backtest.json", "--output", out/"sample")
    print("Wrote and ran", variant, "in", out)


def markets(work, cache, jobs):
    with ThreadPoolExecutor(jobs) as pool:
        list(pool.map(lambda x: prepare(work, cache, *x), itertools.product(("ETH", "SOL"), YEARS)))
        tasks = [(a, y, BASE, v) for a, y, v in itertools.product(ASSETS, YEARS, VARIANTS)
                 if (a, v) != ("BTC", "plain")]
        list(pool.map(lambda args: trial(work, *args), tasks))
    risk_summary(work)


def verify(work):
    for name in ("grid.csv", "folds.csv", "pairs.csv", "skipped.csv", "markets.csv", "overlay.csv",
                 "heatmap.svg", "history.svg", "attribution.svg", "risk.svg"):
        require((work/name).read_text(encoding="utf-8") == (ENTRY/name).read_text(encoding="utf-8"),
                "Output changed: "+name)
    print("All six tables and four charts match.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--cache", type=Path, default=Path("archive-cache"))
    parser.add_argument("--jobs", type=int, default=1)
    parser.add_argument("--example", choices=("veto", "atr"))
    args = parser.parse_args()
    if args.example:
        example(args.out, args.example)
        return
    require(args.jobs > 0, "Positive job count required")
    work = args.out
    work.mkdir(parents=True)
    args.cache.mkdir(parents=True, exist_ok=True)
    for year in YEARS:
        prepare(work, args.cache, "BTC", year)
    with ThreadPoolExecutor(args.jobs) as pool:
        list(pool.map(lambda x: trial(work, "BTC", *x), itertools.product(YEARS[:-1], GRID)))
    picks = grid_report(work)
    for key in sorted({BASE, FIRST, picks[2026]}):
        trial(work, "BTC", 2026, key)
    folds(work, picks)
    markets(work, args.cache, args.jobs)
    figures(work)
    verify(work)


if __name__ == "__main__":
    main()
