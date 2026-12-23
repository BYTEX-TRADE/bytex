"""Independent close-to-close accounting. Input dates label completed bars."""
import csv
from datetime import date, timedelta
from decimal import Decimal as D
from pathlib import Path
from fetch import contracts

EX = Path(__file__).resolve().parent
DAY = timedelta(days=1)


def closes(symbol):
    with (EX / "obj" / (symbol + ".csv")).open() as file:
        return {date.fromisoformat(t): (D(c), D(v)) for t, o, h, l, c, v in csv.reader(file)}


def study(asset, early, fee=10, delay=1, screen=150, hedge_delay=0, omit=None):
    spot = closes(asset + "USDT")
    cost = D(fee) / 10000
    tick = D('0.1') if asset == 'BTC' else D('0.01')
    cash, margin = D(3000), D(7000)
    equity = peak = D(10000)
    drawdown = D(0)
    trades, curve = [], {}
    for expiry in contracts():
        if expiry == omit or (expiry.year < 2024) != early:
            continue
        name = asset + "USDT_" + expiry.strftime("%y%m%d")
        future = closes(name)
        signal = next((t for t, (price, volume) in future.items()
                       if t <= expiry - 28 * DAY and volume >= 100
                       and (price - spot[t][0]) * 10000 >= screen * spot[t][0]), None)
        if signal is None:
            continue
        entry = signal + delay * DAY
        hedge = entry + hedge_delay * DAY
        qty = (D(2000) / spot[signal][0]).quantize(D("0.001"), rounding="ROUND_DOWN")
        s0 = spot[entry][0]
        f0 = future[hedge][0]
        # Even if the hedge is delayed, size both orders with prices known at entry.
        safe = D('0.95') * min(cash / s0, margin / future[entry][0])
        qty = min(qty, safe.quantize(D("0.001"), rounding="ROUND_DOWN"))
        if qty * min(s0, f0) < 5:
            continue
        exit_at = expiry - 3 * DAY
        basis = f0 / spot[hedge][0]
        for t, (f, _) in future.items():
            if hedge <= t < exit_at and (spot[t][0] >= s0 * D("1.5") or f / spot[t][0] >= basis + D(".05")):
                exit_at = t + DAY
                break
        paid = (s0 + D(".01")) * (1 + cost)
        received = (f0 - tick) * (1 - cost)
        for t, (f, _) in future.items():
            if not entry <= t <= exit_at:
                continue
            s = spot[t][0]
            if t == exit_at:
                s = (s - D(".01")) * (1 - cost)
                f = (f + tick) * (1 + cost)
            pnl = qty * (s - paid + (received - f if t >= hedge else 0))
            curve[t] = equity + pnl
            peak = max(peak, curve[t])
            drawdown = max(drawdown, 1 - curve[t]/peak)
        cash += qty * (s - paid)
        margin += qty * (received - f)
        equity += pnl
        trades.append((name, entry, exit_at, qty, pnl))
    best = max((r[-1] for r in trades),default=D(0))
    return [len(trades),sum(t[-1]>0 for t in trades),round(equity/100-100,3),round(drawdown*100,3),round((equity-best)/100-100,3)],trades,curve


if __name__=='__main__':
    print('asset block | trades wins net% dailyDD% net_ex_best%')
    for asset in ('BTC','ETH'):
        for early in (True,False):
            print(asset, 'early' if early else 'later')
            for kw in ({},{'fee':20},{'fee':30},{'delay':2},{'screen':-10000},{'screen':100},{'screen':200},{'hedge_delay':1}):
                result,rows,_=study(asset,early,**kw)
                print(kw,*result)
                if not kw:
                    print(' '.join(f'{n[-6:]}={v:.1f}' for n, a, b, q, v in rows))
            # Recompute balances and subsequent sizing after each omission.
            for fee in (10, 20):
                returns = [study(asset, early, fee=fee, omit=d)[0][2]
                           for d in contracts() if (d.year < 2024) == early]
                print('Leave one quarter out', fee, 'bp, min/max %', min(returns), max(returns))
