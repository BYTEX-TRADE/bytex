"""Turns evidence/runs.csv into the study's tables, pass marks and chart. Called by study.py report."""
import csv
import math
from pathlib import Path

EVIDENCE = Path(__file__).resolve().parent.parent / "evidence"
UNSEEN = ["BNB", "XRP", "LTC", "ADA", "TRX"]


def rank(values):
    """1 for the best. values[0] is the real window."""
    return 1 + sum(v > values[0] for v in values[1:])


def chart(rows, path):
    """Two panels of 28 bars: the advantage over plain, real window in orange."""
    width, height, gap, left = 900, 250, 60, 70
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {2 * (height + gap) + 40}" font-family="sans-serif" font-size="13">',
           '<rect width="100%" height="100%" fill="#fff"/>']
    for p, (title, values) in enumerate(rows):
        top = 40 + p * (height + gap)
        hi, lo = max(0, *values), min(0, *values)
        y = lambda v: top + (hi - v) / (hi - lo) * (height - 20)
        out.append(f'<text x="{left}" y="{top - 14}" font-size="15" font-weight="bold" fill="#222">{title}</text>')
        for v in (hi, 0, lo):
            out.append(f'<text x="{left - 8}" y="{y(v) + 4:.1f}" text-anchor="end" fill="#555">{v:+.1f}</text>')
        out.append(f'<line x1="{left}" x2="{width - 20}" y1="{y(0):.1f}" y2="{y(0):.1f}" stroke="#888"/>')
        slot = (width - left - 20) / 28
        for shift, v in enumerate(values):
            x, a, b = left + shift * slot + 3, y(max(v, 0)), y(min(v, 0))
            out.append(f'<rect x="{x:.1f}" y="{a:.1f}" width="{slot - 6:.1f}" height="{max(b - a, 1):.1f}" fill="{"#d9601a" if shift == 0 else "#9db4c8"}"/>')
            if shift % 7 == 0:
                out.append(f'<text x="{x + slot / 2 - 3:.1f}" y="{top + height}" text-anchor="middle" fill="#555">{"expiry" if shift == 0 else f"{shift} days earlier"}</text>')
    path.write_text("\n".join([*out, "</svg>\n"]))


def main():
    runs = {r["run"]: r for r in csv.DictReader((EVIDENCE / "runs.csv").open())}
    end = lambda name: float(runs[name]["ending_usdt"])
    years = 95 / 12  # January 2019 to November 2026
    # Advantage over plain as a yearly rate, so that coins of very different growth can be averaged.
    edge = lambda coin, shift: 100 * math.log(end(f"{coin}-shift{shift:02d}") / end(f"{coin}-plain")) / years
    edges = {c: [edge(c, s) for s in range(28)] for c in ["BTC", "ETH", *UNSEEN]}
    mean = [sum(edges[c][s] for c in UNSEEN) / len(UNSEEN) for s in range(28)]
    out = ["| Coin | Plain, ending USDT | Expiry, ending USDT | Advantage a year | Rank of 28 | Drawdown plain | Drawdown expiry |",
           "| --- | ---: | ---: | ---: | ---: | ---: | ---: |"]
    for c, e in edges.items():
        a, b = runs[f"{c}-plain"], runs[f"{c}-shift00"]
        out.append(f"| {c} | {float(a['ending_usdt']):,.2f} | {float(b['ending_usdt']):,.2f} | {e[0]:+.2f} % | {rank(e)} | "
                   f"{float(a['max_drawdown_pct']):.1f} % | {float(b['max_drawdown_pct']):.1f} % |")
    out += [f"| Mean of the five unseen | | | {mean[0]:+.2f} % | {rank(mean)} | | |", "",
            "| BTC and ETH by half | Plain | Expiry |", "| --- | ---: | ---: |"]
    for c in ("BTC", "ETH"):
        for half, name in (("early", "2019-2022"), ("late", "2023-2026")):
            out.append(f"| {c} {name} | {end(f'{c}-{half}-plain'):,.2f} | {end(f'{c}-{half}-shift00'):,.2f} |")
    out += ["", "| Added afterwards: unseen coins by half | Plain | Expiry | Advantage |", "| --- | ---: | ---: | ---: |"]
    for half, name in (("early", "2019-2022"), ("late", "2023-2026")):
        for c in UNSEEN:
            a, b = end(f"{c}-{half}-plain"), end(f"{c}-{half}-shift00")
            out.append(f"| {c} {name} | {a:,.2f} | {b:,.2f} | {100 * (b / a - 1):+.1f} % |")
    out += ["", "| BTC sensitivity | Plain | Expiry |", "| --- | ---: | ---: |",
            f"| Trend 50 days | {end('BTC-trend50-plain'):,.2f} | {end('BTC-trend50-shift00'):,.2f} |",
            f"| Trend 200 days | {end('BTC-trend200-plain'):,.2f} | {end('BTC-trend200-shift00'):,.2f} |",
            f"| Window 24 hours | {end('BTC-plain'):,.2f} | {end('BTC-24h-shift00'):,.2f} |",
            f"| Window 72 hours | {end('BTC-plain'):,.2f} | {end('BTC-72h-shift00'):,.2f} |", ""]
    wins = sum(edges[c][0] > 0 for c in UNSEEN)
    marks = [
        ("BTC beats plain in both halves", all(end(f"BTC-{h}-shift00") > end(f"BTC-{h}-plain") for h in ("early", "late")), ""),
        ("BTC real window in the top 3 of 28", rank(edges["BTC"]) <= 3, f"rank {rank(edges['BTC'])}"),
        ("Unseen: beats plain on at least 4 of 5", wins >= 4, f"{wins} of 5"),
        ("Unseen: mean advantage in the top 3 of 28", rank(mean) <= 3, f"rank {rank(mean)}")]
    out += ["| Pass mark | Result |", "| --- | --- |", *[f"| {n} | {'pass' if ok else 'FAIL'}{', ' + d if d else ''} |" for n, ok, d in marks], "",
            "Advantage a year over plain, percent, by days the window is moved earlier:", "", "| Days | BTC | ETH | Unseen mean |", "| ---: | ---: | ---: | ---: |",
            *[f"| {s} | {edges['BTC'][s]:+.2f} | {edges['ETH'][s]:+.2f} | {mean[s]:+.2f} |" for s in range(28)], "",
            f"Volume-limited fills over all runs: {sum(int(r['volume_limited_fills']) for r in runs.values())}", ""]
    text = "\n".join(out)
    (EVIDENCE / "tables.md").write_text(text)
    chart([("BTC: advantage over plain, % a year (idea was found on this coin)", edges["BTC"]),
           ("Mean of five coins not looked at before: advantage over plain, % a year", mean)], EVIDENCE / "decoys.svg")
    print(text)
