import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lib import *

SLUG = "first-high-in-a-week"
a = {}
for coin in ("btc", "eth"):
    for arm in ("main", "control"):
        s = summary(f"{SLUG}-{arm}-{coin}")
        t = trades(f"{SLUG}-{arm}-{coin}")
        for h, lo, hi in (("h1", 2020, 2022), ("h2", 2023, 2025)):
            s[h] = mean([x["net"] for x in t if lo <= x["open"].year <= hi]) * 100
        a[arm, coin] = s
        line(f"{coin.upper()} {arm}", s)
        print(f"{'':28} avg net 2020-22 {s['h1']:+.3f}%  2023-25 {s['h2']:+.3f}%  fees {s['fees']:.0f}  faulted {s['faulted']}")
    bh = buy_and_hold(candles("data/" + SLUG + "/binance", coin.upper() + "USDT"))
    print(f"{coin.upper()} buy and hold: return {bh['return']:+.1f}%  maxdd {bh['maxdd']:.1f}%")

m, c, em, ec = a["main", "btc"], a["control", "btc"], a["main", "eth"], a["control", "eth"]
print()
verdict([
    ("1 at least 30 BTC trades in rule and control", min(m["trades"], c["trades"]) >= 30, f"{m['trades']} and {c['trades']}"),
    ("2 BTC average trade above zero", m["net_pct"] > 0, f"{m['net_pct']:+.3f}%"),
    ("3 beats the control by 0.25 points", m["net_pct"] - c["net_pct"] >= 0.25, f"{m['net_pct'] - c['net_pct']:+.3f}"),
    ("4 ETH average above zero and above control", em["net_pct"] > 0 and em["net_pct"] > ec["net_pct"], f"{em['net_pct']:+.3f}% vs {ec['net_pct']:+.3f}%"),
    ("5 beats the control in both halves", m["h1"] > c["h1"] and m["h2"] > c["h2"], f"{m['h1']:+.3f} vs {c['h1']:+.3f}; {m['h2']:+.3f} vs {c['h2']:+.3f}"),
    ("6 drawdown 15% or less on both coins", max(m["maxdd"], em["maxdd"]) <= 15, f"{m['maxdd']:.2f}% and {em['maxdd']:.2f}%"),
])
