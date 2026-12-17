"""Independent replay of the selected rule (close above EMA(n), long only) in plain
Python, from the same CSV the catalog was built from. It shares no code with the
engine: it exists to check that the engine did what the document says.
Model: decision and fill at the bar close, 95% of free USDT, 0.1% fee per fill,
quantity rounded down to 0.00001 BTC."""
import csv, json, sys
from decimal import Decimal as D, ROUND_DOWN

def replay(path, n=150, fee=D("0.001"), share=D("0.95"), lot=D("0.00001")):
    alpha = D(2) / (n + 1)
    ema, count = None, 0
    usdt, btc = D(100000), D(0)
    trades, equity = [], []
    for row in csv.DictReader(open(path)):
        c = D(row["close"])
        ema = c if ema is None else alpha * c + (1 - alpha) * ema
        count += 1
        if count >= n:
            if btc == 0 and c > ema:
                qty = (usdt * share / c).quantize(lot, rounding=ROUND_DOWN)
                usdt -= qty * c + qty * c * fee
                btc = qty
                trades.append(("buy", int(row["timestamp"]), str(c), str(qty)))
            elif btc > 0 and c < ema:
                usdt += btc * c - btc * c * fee
                trades.append(("sell", int(row["timestamp"]), str(c), str(btc)))
                btc = D(0)
        equity.append(float(usdt + btc * c))
    return trades, equity

def replay_high_anchor(path, N=2190, enter_at=D("0.7"), exit_at=D("0.6"), fee=D("0.001"), share=D("0.95"), lot=D("0.00001")):
    """Family D: H = highest high of the previous N bars (current bar excluded)."""
    from collections import deque
    highs = deque(maxlen=N)
    usdt, btc = D(100000), D(0)
    trades, equity = [], []
    for row in csv.DictReader(open(path)):
        c = D(row["close"])
        if len(highs) == N:
            h = max(highs)
            if btc == 0 and c >= enter_at * h:
                qty = (usdt * share / c).quantize(lot, rounding=ROUND_DOWN)
                usdt -= qty * c + qty * c * fee
                btc = qty
                trades.append(("buy", int(row["timestamp"]), str(c), str(qty)))
            elif btc > 0 and c < exit_at * h:
                usdt += btc * c - btc * c * fee
                trades.append(("sell", int(row["timestamp"]), str(c), str(btc)))
                btc = D(0)
        highs.append(D(row["high"]))
        equity.append(float(usdt + btc * c))
    return trades, equity

if __name__ == "__main__":
    if sys.argv[2] == "high-anchor":
        trades, equity = replay_high_anchor(sys.argv[1])
    else:
        trades, equity = replay(sys.argv[1], int(sys.argv[2]))
    res = json.load(open(sys.argv[3]))
    eng = [(f["side"], f["eventTime"] // 1_000_000, f["lastPx"], f["lastQty"]) for f in res["fills"]]
    same = sum(1 for a, b in zip(trades, eng) if a[0] == b[0] and a[1] == b[1] and abs(float(a[2]) - float(b[2])) < 1e-6)
    print(f"reference fills {len(trades)}  engine fills {len(eng)}  identical side/time/price {same}")
    first_diff = next(((i, a, b) for i, (a, b) in enumerate(zip(trades, eng)) if (a[0], a[1]) != (b[0], b[1])), None)
    print("first difference:", first_diff)
    end_eng = next(c["endingBalance"] for c in res["currencies"] if c["currency"] == "USDT")
    print(f"ending equity reference {equity[-1]:,.2f}  engine {end_eng:,.2f}")
