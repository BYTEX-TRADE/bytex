import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from datetime import datetime
from lib import *

SLUG = "near-miss-low"
arms, change = {}, {}
for coin in ("btc", "eth"):
    rows = candles("data/" + SLUG + "/binance", coin.upper() + "USDT")
    at = {r[0]: i for i, r in enumerate(rows)}
    from datetime import timedelta
    for arm in ("base", "touched", "further"):
        run = f"{SLUG}-{arm}-{coin}"
        s = summary(run)
        moves = []
        for t in trades(run):
            i = at.get(t["open"] - timedelta(hours=1))  # the signal candle opens one hour before its close
            if i is not None and i + 24 < len(rows):
                moves.append(rows[i + 24][4] / rows[i][4] - 1)
        s["move24"] = mean(moves) * 100
        for label, lo, hi in (("h1", 2020, 2022), ("h2", 2023, 2025)):
            part = [t for t in trades(run) if lo <= t["open"].year <= hi]
            s[label + "_r"] = mean([t["r"] for t in part])
        arms[arm, coin] = s
        line(f"{coin.upper()} {arm}", s)
        print(f"{'':28} 24-bar change {s['move24']:+.3f}%  R 2020-22 {s['h1_r']:+.3f}  R 2023-25 {s['h2_r']:+.3f}  fees {s['fees']:.0f}  faulted {s['faulted']}")
    bh = buy_and_hold(rows)
    print(f"{coin.upper()} buy and hold: return {bh['return']:+.1f}%  maxdd {bh['maxdd']:.1f}%")

# 24-bar change by half, for mark 4
halves = {}
for coin in ("btc",):
    rows = candles("data/" + SLUG + "/binance", "BTCUSDT")
    at = {r[0]: i for i, r in enumerate(rows)}
    for arm in ("base", "touched", "further"):
        for label, lo, hi in (("h1", 2020, 2022), ("h2", 2023, 2025)):
            moves = []
            for t in trades(f"{SLUG}-{arm}-{coin}"):
                i = at.get(t["open"] - timedelta(hours=1))
                if lo <= t["open"].year <= hi and i is not None and i + 24 < len(rows):
                    moves.append(rows[i + 24][4] / rows[i][4] - 1)
            halves[arm, label] = mean(moves) * 100

b, t, f = (arms[a, "btc"] for a in ("base", "touched", "further"))
beats = lambda x, y, z: x > y and x > z
m3 = beats(b["r"], t["r"], f["r"]) and beats(b["move24"], t["move24"], f["move24"])
m4 = all(b[h + "_r"] > 0 and beats(b[h + "_r"], t[h + "_r"], f[h + "_r"]) and beats(halves["base", h], halves["touched", h], halves["further", h]) for h in ("h1", "h2"))
eb, et, ef = (arms[a, "eth"] for a in ("base", "touched", "further"))
m6 = m3 == (beats(eb["r"], et["r"], ef["r"]) and beats(eb["move24"], et["move24"], ef["move24"]))
print()
verdict([
    ("1 at least 40 trades in each arm (BTC)", min(x["trades"] for x in (b, t, f)) >= 40, f"{b['trades']}/{t['trades']}/{f['trades']}"),
    ("2 base average trade above zero in R", b["r"] > 0, f"{b['r']:+.3f}"),
    ("3 base beats both neighbours on R and 24-bar change", m3, f"R {b['r']:+.3f} vs {t['r']:+.3f}, {f['r']:+.3f}; change {b['move24']:+.3f}% vs {t['move24']:+.3f}%, {f['move24']:+.3f}%"),
    ("4 marks 2 and 3 in both halves", m4, f"R {b['h1_r']:+.3f} and {b['h2_r']:+.3f}"),
    ("5 largest fall in equity under 15%", b["maxdd"] < 15, f"{b['maxdd']:.2f}%"),
    ("6 sign of mark 3 the same on ETH", m6, "same" if m6 else "differs"),
])
