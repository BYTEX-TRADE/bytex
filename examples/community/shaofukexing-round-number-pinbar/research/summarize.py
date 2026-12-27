#!/usr/bin/env python3
"""Averages result rows per data family and variant. Usage: summarize.py <results.csv>..."""
import csv
import sys
from collections import defaultdict

groups = defaultdict(list)
for path in sys.argv[1:]:
    with open(path) as f:
        for row in csv.DictReader(f):
            family = row.get("set") or row["data"].split(":")[0]
            groups[family, row["variant"]].append(row)
print(f"{'data':16}{'variant':14}{'runs':>5}{'return%':>9}{'positive':>9}{'worstDD%':>9}{'fees%':>7}{'trades':>8}{'win%':>6}{'hold%':>7}")
for (family, variant), rows in groups.items():
    total = lambda key: sum(float(r[key]) for r in rows)
    n = len(rows)
    print(f"{family:16}{variant:14}{n:5}{total('return_pct') / n:9.2f}{sum(float(r['return_pct']) > 0 for r in rows):9}"
          f"{max(float(r['max_dd_pct']) for r in rows):9.2f}{total('fees') / n / 1e4:7.2f}{total('closed') / n:8.1f}"
          f"{100 * total('winners') / max(1, total('closed')):6.0f}{total('matched_hold_pct') / n:7.2f}")
