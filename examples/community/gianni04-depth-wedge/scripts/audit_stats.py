"""Statistics, data loading and determinism helpers of verify_backtest.py (standard library only).

float is used only for Sharpe, moments and the Deflated Sharpe Ratio (Bailey and Lopez de Prado, 2014).
"""
import csv, datetime as dt, gzip, hashlib, json, math, pathlib, re
from decimal import Decimal
from statistics import NormalDist

from audit_checks import ZERO, day_of, drawdown

EULER_MASCHERONI = 0.5772156649015329
TIMING_FIELDS = ("runStarted", "runFinished", "elapsedSeconds")
BOOK_NAME = re.compile(r"book_(\d{4}-\d\d-\d\d)\.csv\.gz$")


def load_json(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f, parse_float=Decimal)


def load_funding(path):
    with open(path, encoding="utf-8") as f:
        return {int(r["timestamp"]) * 1_000_000: Decimal(r["rate"]) for r in csv.DictReader(f)}


def load_days(folder):
    """{date: (first mid, last mid)} from the 30 s book aggregates."""
    days = {}
    for path in sorted(pathlib.Path(folder).glob("book_*.csv.gz")):
        found = BOOK_NAME.search(path.name)
        if not found:
            continue
        first = last = None
        with gzip.open(path, "rt", encoding="ascii") as f:
            head = f.readline().rstrip("\n").split(",")
            ap, bp = head.index("ap0"), head.index("bp0")
            for line in f:
                row = line.split(",", bp + 2)
                if row[ap] and row[bp]:
                    last = (Decimal(row[ap]) + Decimal(row[bp])) / 2
                    first = last if first is None else first
        if first is not None:
            days[dt.date.fromisoformat(found[1])] = (first, last)
    return days


def mean_sd(values):
    mean = sum(values) / len(values)
    return mean, math.sqrt(sum((v - mean) ** 2 for v in values) / (len(values) - 1))


def sharpe(values):
    """Not annualised, ddof 1; 0 when it is not defined."""
    if len(values) < 2:
        return 0.0
    mean, sd = mean_sd(values)
    return mean / sd if sd > 1e-15 * max(1.0, abs(mean)) else 0.0


def deflated_sharpe(values, trials, variance):
    """Probability that the true Sharpe exceeds the maximum expected from `trials` skill-less attempts whose
    daily Sharpe ratios have the given variance. values: one number per sampled day, zero-trade days included."""
    observations, sr = len(values), sharpe(values)
    normal = NormalDist()
    expected_max = math.sqrt(variance) * ((1 - EULER_MASCHERONI) * normal.inv_cdf(1 - 1 / trials)
                                          + EULER_MASCHERONI * normal.inv_cdf(1 - 1 / (trials * math.e)))
    out = {"dailySharpe": sr, "expectedMaxSharpe": expected_max, "trials": trials, "observations": observations,
           "skew": None, "kurtosis": None, "deflatedSharpe": None}
    if observations < 2 or sr == 0.0:
        return out
    mean = sum(values) / observations
    moments = [sum((v - mean) ** k for v in values) / observations for k in (2, 3, 4)]
    skew, kurtosis = moments[1] / moments[0] ** 1.5, moments[2] / moments[0] ** 2
    spread = 1 - skew * sr + (kurtosis - 1) / 4 * sr * sr
    out.update(skew=skew, kurtosis=kurtosis)
    if spread > 0:
        out["deflatedSharpe"] = normal.cdf((sr - expected_max) * math.sqrt(observations - 1) / math.sqrt(spread))
    return out


def statistics(result, trips, days, start, ledger):
    """Per year and total. A sampled day without a trade counts as a zero-PnL day."""
    pnl = {d: ZERO for d in days}
    for trip in trips:
        if trip.closed is not None:
            pnl[day_of(trip.closed)] = pnl.get(day_of(trip.closed), ZERO) + trip.pnl
    equity, returns = start, {}
    for d in sorted(pnl):
        returns[d] = float(pnl[d] / equity)
        equity += pnl[d]
    curve = [(int(p["timestamp"]), Decimal(str(p["equity"]))) for p in result["equityCurves"]["USDT"]]
    groups = [(str(y), y) for y in sorted({d.year for d in pnl})] + [("total", None)]
    table = {}
    for label, year in groups:
        chosen = [d for d in sorted(pnl) if year is None or d.year == year]
        part = [t for t in trips if t.closed is not None and (year is None or day_of(t.closed).year == year)]
        wins = sum((t.pnl for t in part if t.pnl > 0), ZERO)
        losses = -sum((t.pnl for t in part if t.pnl < 0), ZERO)
        held = 1.0
        for d in chosen:
            if d in days:
                held *= float(days[d][1] / days[d][0])
        inside = [e for ns, e in curve if year is None or day_of(ns).year == year]
        opening = start + sum((pnl[d] for d in pnl if year is not None and d.year < year), ZERO)
        base = sum((pnl[d] for d in chosen), ZERO)
        daily = sharpe([returns[d] for d in chosen])
        table[label] = {
            "sampledDays": len(chosen), "roundTrips": len(part), "netPnl": str(base),
            "returnPercent": float(base / opening * 100), "buyAndHoldPercent": (held - 1) * 100,
            "sharpeSqrt252": daily * math.sqrt(252), "sharpeSqrt365": daily * math.sqrt(365),
            "profitFactor": float(wins / losses) if losses else None,
            "maxDrawdown": str(drawdown(inside, opening))}
    values = [float(pnl[d]) for d in sorted(pnl)]
    dsr = deflated_sharpe(values, int(ledger["trials"]), float(ledger["sharpeDailyVariance"])) if values else None
    # Declared before the out-of-sample run: the ledger variance is primary, the sampling variance 1/(T-1) secondary.
    second = deflated_sharpe(values, int(ledger["trials"]), 1 / (len(values) - 1)) if len(values) > 1 else None
    return {"years": table, "deflatedSharpe": dsr, "deflatedSharpeSamplingVariance": second and second["deflatedSharpe"]}


def canonical_hash(path, drop):
    """SHA-256 of result.json with sorted keys; numbers keep their written text and stay distinct from strings."""
    tag = lambda text: {"#number": text}
    with open(path, encoding="utf-8-sig") as f:
        data = json.load(f, parse_float=tag, parse_int=tag)
    for key in drop:
        data.pop(key, None)
    return hashlib.sha256(json.dumps(data, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def csv_hash(folder):
    """One SHA-256 over every CSV of a report folder (names and contents), and how many there are."""
    h, files = hashlib.sha256(), sorted(pathlib.Path(folder).glob("*.csv"))
    for path in files:
        h.update(path.name.encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    return h.hexdigest(), len(files)


def flatten(value, prefix=""):
    """A configuration as {dotted path: leaf}."""
    if isinstance(value, dict):
        items = value.items()
    elif isinstance(value, list):
        items = ((str(i), v) for i, v in enumerate(value))
    else:
        return {prefix: value}
    out = {}
    for key, item in items:
        out.update(flatten(item, f"{prefix}.{key}" if prefix else str(key)))
    return out


def differences(first, second):
    a, b = flatten(first), flatten(second)
    return {k: (a.get(k), b.get(k)) for k in sorted(set(a) | set(b)) if a.get(k) != b.get(k) or (k in a) != (k in b)}
