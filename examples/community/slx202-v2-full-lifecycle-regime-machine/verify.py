"""Audit the published run and, optionally, compare fresh CLI result files byte for byte."""
import csv
import hashlib
import json
import re
import sys
from decimal import Decimal as D
from pathlib import Path

if not __debug__:
    raise RuntimeError("Run without -O so checks are enabled.")

HERE = Path(__file__).resolve().parent
DATA = Path(sys.argv[1])
SAVED = HERE / "result.json"
CLOCKS = re.compile(rb'(?m)^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n')


def replay_bytes(path):
    # Keep every other byte, including ordering, whitespace and decimal scale.
    stripped, count = CLOCKS.subn(b"", path.read_bytes())
    assert count == 3
    return stripped


reference = replay_bytes(SAVED)
print("Replay SHA-256", hashlib.sha256(reference).hexdigest())
previous = None
for path in map(Path, sys.argv[2:]):
    actual = replay_bytes(path)
    if previous is not None:
        assert actual == previous, f"Local replay bytes changed in {path}"
    previous = actual
    if actual != reference:
        # System.Text.Json indents with the host newline. Keep the local repeat check strict.
        assert actual.replace(b"\r\n", b"\n") == reference.replace(b"\r\n", b"\n"), path
        print(path, "host newline differs from published report")
    else:
        print(path, "all replay bytes match", "raw file identical:", path.read_bytes() == SAVED.read_bytes())

r = json.loads(SAVED.read_bytes(), parse_float=D)
assert not r["faultedStrategies"] and not r.get("faultedModules") and not r["liquidations"]
assert r["trades"]["openPositions"] == 0 and len(r["fills"]) >= 25
assert all(p["side"] == "flat" and D(p["quantity"]) == 0 for p in r["positions"])
usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
pnl = usdt["endingBalance"] - usdt["startingBalance"]
print("Fills", len(r["fills"]), "closed", r["trades"]["closedPositions"], "net USDT", pnl)


def rows(name):
    with (DATA / name).open(newline="", encoding="ascii") as f:
        yield from csv.DictReader(f)

from collections import Counter

# Independent execution ledger for the published graph. Use only the input tape
# and the documented parameter values to decide each order, then compare fills.
bars = list(rows("binance-spot-BTCUSDT-4h-2024-2025.csv"))
assert len(bars) == r["iterations"] == 4386
assert all(o["status"] in ("filled", "canceled") for o in r["orders"])
entries = {o["createdTime"]: o for o in r["orders"] if o["side"] == "buy"}
stops = {o["createdTime"]: o for o in r["orders"] if o["type"] == "stopMarket"}
assert entries.keys() == stops.keys()
grid = [int(x["timestamp"]) * 10**6 for x in bars]
op, high, low, close, volume = ([D(x[k]) for x in bars] for k in ("open", "high", "low", "close", "volume"))
lot, tick, cent8 = D("0.00001"), D("0.01"), D("0.00000001")
counts, transitions, phases = Counter(), [], []
cash = D(100000)
qty = fees = gross = avg_up = avg_down = atr = D(0)
stage, rest_until, streak, day = "scan", 0, 0, -1
realized = D(0)
actual = iter(r["fills"])


def fill(delta, px):
    global cash, qty, fees, gross, realized
    side = "buy" if delta > 0 else "sell"
    fee = (abs(delta) * px * D("0.001")).quantize(cent8)
    f = next(actual)
    observed = f["eventTime"], f["side"], D(f["lastQty"]), D(f["lastPx"]), D(f["commission"].split()[0])
    expected = t, side, abs(delta), px, fee
    assert observed == expected and f["liquiditySide"] == "taker", (i, stage, observed, expected)
    realized += max(0, -delta) * (px - entry) - fee
    fees += fee
    gross += abs(delta) * px
    cash -= delta * px + fee
    qty += delta
    assert cash >= 0 and qty >= 0


def move(new):
    global stage
    transitions.append((t, stage, new))
    counts[stage, new] += 1
    stage = new


for i, t in enumerate(grid):
    c = close[i]
    prev = close[i-1] if i else c
    tr = max(high[i], prev) - min(low[i], prev)
    k = min(i + 1, 14)
    atr = (atr * (k-1) + tr) / k
    change = c - prev
    avg_up = (avg_up * 8 / 9 if i > 9 else avg_up) + max(change, 0)
    avg_down = (avg_down * 8 / 9 if i > 9 else avg_down) + max(-change, 0)
    # RSI > 50 exactly when smoothed gains exceed losses. Equal/flat fails.
    firm = avg_up > avg_down
    if i < 42:
        phases.append((t, stage, D(0), True))
        assert r["equityCurves"]["USDT"][i]["equity"] == cash
        continue
    window = range(i-42, i+1)
    hi_at = max(window, key=lambda j: (high[j], j))
    lo_at = min(window, key=lambda j: (low[j], -j))
    midpoint = (max(high[i-42:i]) + min(low[i-42:i])) / 2
    regime = 100 * (hi_at - lo_at) > 25 * 42 and c > midpoint
    if day != t // (86400 * 10**9):
        day = t // (86400 * 10**9)
        baseline = realized
    frame_pnl, rested = realized - baseline, i >= rest_until
    eligible = rested and frame_pnl > -300

    if stage == "scan":
        if eligible and regime and c < prev and volume[i] < volume[i-6]:
            armed = i
            move("armed")
    elif stage == "armed":
        if eligible and regime and c > high[i-1] and firm and volume[i] > volume[i-6] and i + 1 < 4386:
            distance = D("1.8") * atr
            raw = cash * D("0.0035") / distance
            ceiling = min(20000, cash / 5) / c
            counts["capped"] += raw > ceiling
            size = (min(raw, ceiling) // lot) * lot
            assert t in entries and D(entries[t]["quantity"]) == size, (i, t, size)
            before, opened = cash, i
            entry = c + tick
            fill(size, entry)
            stop = (entry - distance).quantize(tick)
            risk = entry - stop
            trailing = False
            move("full")
        elif not regime or i - armed == 4:
            move("scan")
    elif stage in ("full", "reduced", "runner"):
        # A resting stop sees the new low before any decision based on this close.
        # A newly ratcheted stop is eligible only from the following bar.
        reason = None
        if low[i] <= stop:
            reason, exit_px = "stop", min(op[i], stop)
        elif i - opened == 18:
            reason, exit_px = "time", c - tick
        else:
            reward = (c - entry) / risk
            if trailing or reward >= 1:
                better = (c - D("1.7") * atr).quantize(tick)
                if better > stop:
                    trailing, stop = True, better
                    counts["ratchets"] += 1
            if stage == "full" and reward >= D("0.75"):
                fill(-((qty * D("0.40")) // lot) * lot, c - tick)
                move("reduced")
            elif stage == "reduced" and reward >= D("1.50"):
                fill(-((qty / 2) // lot) * lot, c - tick)
                move("runner")
            elif stage == "runner" and c < low[i-1]:
                reason, exit_px = "runner", c - tick
        if reason:
            protective = stops[grid[opened]]
            assert D(protective["quantity"]) == qty and D(protective["triggerPrice"]) == stop
            assert (protective["status"] == "filled") == (reason == "stop")
            fill(-qty, exit_px)
            counts[reason] += 1
            assert cash == 100000 + realized
            if cash < before:
                rest_until = i + 9
            if reason == "stop":
                frame_pnl, rested = realized - baseline, i >= rest_until
            move("review")
    elif stage == "review":
        streak = 0
        move("cooldown" if i < rest_until else "scan")
    elif stage == "cooldown":
        streak = streak + 1 if firm else 0
        if eligible and streak >= 2:
            move("scan")
    phases.append((t, stage, frame_pnl, rested))
    if frame_pnl <= -300:
        counts["daily gate closed"] += 1
        counts["overlap with loss cooldown"] += not rested
    assert abs(cash + qty*c - r["equityCurves"]["USDT"][i]["equity"]) <= D("0.0000001")

assert next(actual, None) is None and qty == 0 and cash == usdt["endingBalance"] and fees == usdt["totalCommissions"]
assert counts["review", "cooldown"] == r["trades"]["losers"]
print("Phase transitions", len(transitions), counts)
print("Traded USDT", gross, "fees", fees, "another 1 bp per fill", pnl - gross / 10000)

# Optional trace from the native document runtime, independent of the saved CLI report.
if (DATA / "frames.jsonl").exists():
    snapshots = [json.loads(x, parse_float=D) for x in (DATA / "frames.jsonl").read_text(encoding="utf-8").splitlines()]
    assert len(snapshots) == len(phases)
    for k, (point, frame) in enumerate(zip(snapshots, phases)):
        stamp, phase, today, allowed = frame
        assert point["count"] == k + 1 and point["phase"] == phase and point["time"] == stamp, (k, point, frame)
        assert point["ready"] == allowed and point["daily"] == (today > -300), (k, point, frame)
        assert abs(point["pnl"] - today) < D("0.0000001"), (k, point, frame)
    events = [json.loads(x) for x in (DATA / "frames.jsonl.events").read_text(encoding="utf-8").splitlines()]
    trace = [(x["time"], *x["message"].split()[1::2]) for x in events if x["kind"] == "transition"]
    assert trace == transitions
    assert sum(e["kind"] == "trail" for e in events) == counts["ratchets"]
    resizes = sum(e["message"].startswith("exit orders resized") for e in events)
    assert resizes == counts["full", "reduced"] + counts["reduced", "runner"]
    print(len(trace), "transitions match at exact timestamps,", resizes, "stop resizes,", len(phases), "frames match")
