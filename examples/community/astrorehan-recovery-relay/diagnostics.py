"""Paired window comparisons and sensitivity to individual round trips."""
import csv
from decimal import Decimal as D
from statistics import median
from reference import EX, STEPS, ATOM, bars, stamp

obj = EX / "obj"


def read(name):
    with (obj / (name + ".csv")).open() as f:
        return list(csv.DictReader(f))


rows = read("rolling")
assert len(rows) == 2016
with (obj / "matched.csv").open("w", newline="") as out:
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(["lag", "window", "budget", "n", "lower_dd", "higher_cash", "both",
                     "ties_dd", "median_dd", "median_cash", "over_cap"])
    for lag in ("1", "6"):
        for window in ("84", "112", "140"):
            for budget in ("depth", "0.5", "1", "1.5"):
                group = [r for r in rows if (r["lag"], r["window"], r["budget"]) == (lag, window, budget)]
                dd = {r["start"]: D(r["max_dd_pct"]) for r in group}
                cash = {r["start"]: D(r["end_usdt"]) for r in group}
                assert len(dd) == len(cash) == 84
                if budget == "depth":
                    control_dd, control_cash = dd, cash
                safer = {k for k in dd if dd[k] < control_dd[k]}
                richer = {k for k in cash if cash[k] > control_cash[k]}
                writer.writerow([lag, window, budget, len(group), len(safer), len(richer), len(safer & richer),
                                 sum(dd[k] == control_dd[k] for k in dd), median(dd.values()), median(cash.values()),
                                 sum(int(r["over_cap"]) for r in group)])
                if (lag, window, budget) == ("1", "112", "1"):
                    pairs = [(k, cash[k], control_cash[k], dd[k], control_dd[k]) for k in sorted(dd)]

# Skip exactly one complete round trip while holding the other event dates fixed.
# Recompute subsequent quantities, rounding and fees as capital changes.
with (obj / "omissions.csv").open("w", newline="") as out:
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(["case", "omitted_entry", "asset", "ending_usdt"])
    for case in ("full", "later"):
        trades = read(case + "-trades")
        for skip in range(-1, len(trades)):
            equity = D(100000)
            for i, trade in enumerate(trades):
                if i == skip:
                    continue
                asset = trade["asset"]
                step = STEPS[asset]
                price = bars(asset)[stamp(trade["entry_utc"])][2]
                size = (D(".60") * equity / price // step) * step
                for field, direction in (("entry_px", -1), ("exit_px", 1)):
                    value = size * D(trade[field])
                    equity += direction * value - (value / 1000).quantize(ATOM)
            if skip < 0:
                assert equity == D(next(row["end_usdt"] for row in read("engine") if row["case"] == case))
            else:
                writer.writerow([case, trades[skip]["entry_utc"], trades[skip]["asset"], equity])

# Two strips share the same monthly starts. Each column is a fresh two-year run.
svg = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 964 264" font-family="sans-serif">',
       '<title>Matched 24-month windows versus depth-only exits, by start month</title>',
       '<rect width="964" height="264" fill="#f8fafc"/>']


def label(x, y, value, size=14, color="#21354b"):
    svg.append(f'<text x="{x}" y="{y}" fill="{color}" font-size="{size}">{value}</text>')


label(20, 30, "What changed when the exit clock was enabled?", 20)
label(20, 54, "84 overlapping two-year BTC / ETH windows, grouped by start month", 14)
for row, title in enumerate(("Final cash", "Max drawdown")):
    label(20, 122 + row * 48, title)
for i, (start, cash, base, draw, control) in enumerate(pairs):
    x = 144 + i * 9 + i // 12 * 6
    if i % 12 == 0:
        label(x, 88, start[:4])
    for j, difference in enumerate((cash - base, control - draw)):
        color = "#077567" if difference > 0 else "#b44829" if difference < 0 else "#8e9cad"
        y = 99 + j * 48
        tip = f"{start} | {cash-base:+.2f} USDT | {draw-control:+.2f} pp drawdown"
        svg.append(f'<rect x="{x}" y="{y}" width="8" height="36" fill="{color}"><title>{tip}</title></rect>')
for i, (color, text) in enumerate((("#077567", "Improved"), ("#b44829", "Worsened"), ("#8e9cad", "Unchanged"))):
    x = 144 + 120 * i
    svg.append(f'<rect x="{x}" y="202" width="12" height="12" fill="{color}"/>')
    label(x+18, 214, text, 13)
label(20, 245, "Same entry rules and costs. Each cell compares the two accounts from the same start.", 13)
(obj / "paired.svg").write_text("\n".join(svg) + "\n</svg>\n")
