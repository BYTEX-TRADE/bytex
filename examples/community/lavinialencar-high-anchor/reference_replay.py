"""Independent replay of the rules in plain Python, from the same CSV the catalog was
built from. It shares no code with the engine: it exists to check that the engine
did what the document says.
Model: decision and size at the bar close, 95% of free USDT, 0.1% fee per fill,
quantity rounded down to 0.00001 BTC. The high-anchor replay fills as engine 1.0.1
does (halfway from the close toward the bar's high for a buy, its low for a sell);
pass "close" as the fourth argument for the 0.11.0 rule (fill at the close).
The EMA replay (round 1) fills at the close."""
import csv, json, sys
from decimal import Decimal as D, ROUND_DOWN, ROUND_HALF_EVEN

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

def fill_price(row, side, fill):
    """Engine 1.0.1 fills a candle-close market order halfway from the close toward
    the high (buy) or the low (sell), on the 0.01 tick. fill="close" gives the
    pre-1.0.1 rule (fill at the close)."""
    c = D(row["close"])
    if fill == "close":
        return c
    edge = D(row["high"]) if side == "buy" else D(row["low"])
    return ((c + edge) / 2).quantize(D("0.01"), rounding=ROUND_HALF_EVEN)

def replay_high_anchor(path, N=2190, enter_at=D("0.7"), exit_at=D("0.6"), fee=D("0.001"), share=D("0.95"), lot=D("0.00001"), fill="half"):
    """Family D: H = highest high of the previous N bars (current bar excluded).
    The decision and the size use the close; the fill price follows fill_price."""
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
                px = fill_price(row, "buy", fill)
                usdt -= qty * px + qty * px * fee
                btc = qty
                trades.append(("buy", int(row["timestamp"]), str(px), str(qty)))
            elif btc > 0 and c < exit_at * h:
                px = fill_price(row, "sell", fill)
                usdt += btc * px - btc * px * fee
                trades.append(("sell", int(row["timestamp"]), str(px), str(btc)))
                btc = D(0)
        highs.append(D(row["high"]))
        equity.append(float(usdt + btc * c))
    return trades, equity

if __name__ == "__main__":
    if sys.argv[2] == "high-anchor":
        fill = sys.argv[4] if len(sys.argv) > 4 else "half"
        trades, equity = replay_high_anchor(sys.argv[1], fill=fill)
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
