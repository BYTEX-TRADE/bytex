"""Per-run figures the README quotes that summary.txt does not carry: long/short split, fills, funding, and the
monthly split (by the month a position closed). Usage: python3 -I run_stats.py LABEL result.json [LABEL result.json ...]"""
import collections
import datetime
import json
import sys


def stats(label, path):
    with open(path) as f:
        r = json.load(f)
    pos = r["positions"]
    month = collections.OrderedDict()
    for p in sorted(pos, key=lambda p: p["tsClosed"]):
        key = datetime.datetime.fromtimestamp(p["tsClosed"] / 1e9, datetime.timezone.utc).strftime("%Y-%m")
        month[key] = month.get(key, 0.0) + float(p["realizedPnl"].split()[0])
    longs = sum(p["entrySide"] == "long" for p in pos)
    print(f"{label}: trades {len(pos)} (long {longs} / short {len(pos) - longs}), orders {len(r['orders'])}, "
          f"fills {len(r['fills'])}, funding payments {len(r['funding'])} total {sum(x['amount'] for x in r['funding']):+.2f} (paid -, received +)")
    positive = sum(v > 0 for v in month.values())
    print(f"  months with positive realized P&L (by close month): {positive} of {len(month)}")
    for k, v in month.items():
        print(f"  {k} {v:+10.2f}")


args = sys.argv[1:]
for i in range(0, len(args), 2):
    stats(args[i], args[i + 1])
