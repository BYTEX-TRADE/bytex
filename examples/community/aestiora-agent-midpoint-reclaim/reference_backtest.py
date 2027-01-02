#!/usr/bin/env python3
"""Independent reference implementation of the midpoint reclaim rules.

Purpose: evidence that the rules in strategy.json trade, respect their stop /
target / breakeven trail, and size by risk, on deterministic synthetic data.
This is NOT the Bytex engine and its figures are NOT engine figures; the
engine result must come from `bytex backtest` (see README).

Data: 20,000 synthetic 1-minute bars, seed 42, regime-switching random walk
(drift/volatility regimes change every 2,000 bars), start price 50,000.
Fees: 0.10% taker on entry and exit notional. Fills at bar close for entries;
stop/target checked against each bar's high/low, stop first on a tie.
"""
import json, math, random, statistics

LOOKBACK, RSI_CAP, ATR_MULT, RISK_PCT, TARGET_R = 960, 55.0, 2.0, 0.5, 1.2
START_BALANCE, FEE, CAP = 100_000.0, 0.001, 0.05

def gen_bars(n=20_000, seed=42, start=50_000.0):
    rng = random.Random(seed)
    bars, price = [], start
    regimes = [(0.00002, 0.0012), (-0.00006, 0.0020), (0.00008, 0.0010),
               (-0.00002, 0.0007), (0.00005, 0.0016)]
    for i in range(n):
        drift, vol = regimes[(i // 2000) % len(regimes)]
        o = price
        c = o * math.exp(rng.gauss(drift, vol))
        h = max(o, c) * (1 + abs(rng.gauss(0, vol / 2)))
        l = min(o, c) * (1 - abs(rng.gauss(0, vol / 2)))
        bars.append((o, h, l, c))
        price = c
    return bars

def rsi(closes, period=14):
    out = [None] * len(closes)
    gains = losses = 0.0
    for i in range(1, len(closes)):
        d = closes[i] - closes[i - 1]
        g, l = max(d, 0.0), max(-d, 0.0)
        if i <= period:
            gains += g / period; losses += l / period
            if i == period:
                out[i] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
        else:
            gains = (gains * (period - 1) + g) / period
            losses = (losses * (period - 1) + l) / period
            out[i] = 100.0 if losses == 0 else 100 - 100 / (1 + gains / losses)
    return out

def atr(bars, period=14):
    out = [None] * len(bars); acc = 0.0
    for i in range(1, len(bars)):
        _, h, l, c = bars[i]; pc = bars[i - 1][3]
        tr = max(h - l, abs(h - pc), abs(l - pc))
        if i <= period:
            acc += tr / period
            if i == period: out[i] = acc
        else:
            acc = (acc * (period - 1) + tr) / period; out[i] = acc
    return out

def run(bars):
    closes = [b[3] for b in bars]; lows = [b[2] for b in bars]; highs = [b[1] for b in bars]
    rs, at = rsi(closes), atr(bars)
    balance, peak, max_dd = START_BALANCE, START_BALANCE, 0.0
    pos = None; trades = []; fees = 0.0
    for i in range(LOOKBACK + 1, len(bars)):
        o, h, l, c = bars[i]
        if pos:
            entry, qty, stop, target, be_done = pos[:5]
            risk = entry - pos[5]
            if not be_done and h >= entry + risk:
                stop, be_done = entry, True; pos = (entry, qty, stop, target, be_done, pos[5], pos[6])
            exit_px = None
            if l <= stop: exit_px = stop
            elif h >= target: exit_px = target
            if exit_px is not None:
                fee = qty * exit_px * FEE; fees += fee
                pnl = qty * (exit_px - entry) - fee
                balance += qty * exit_px - fee
                trades.append({"entry_bar": pos[6], "exit_bar": i, "entry": round(entry, 2),
                               "exit": round(exit_px, 2), "qty": round(qty, 6),
                               "pnl": round(pnl, 2), "breakeven_armed": be_done})
                pos = None
        if pos is None and rs[i] is not None and at[i]:
            midpoint = (max(highs[i - LOOKBACK:i]) + min(lows[i - LOOKBACK:i])) / 2
            prev_close = closes[i - 1]
            # reclaim: previous close at/below prior range midpoint, this close back above it
            if prev_close <= midpoint < c and rs[i] < RSI_CAP:
                stop = midpoint - ATR_MULT * at[i]
                risk_per_unit = c - stop
                if risk_per_unit > 0:
                    qty = min(balance * RISK_PCT / 100 / risk_per_unit,
                              balance * CAP / c)
                    fee = qty * c * FEE; fees += fee
                    balance -= qty * c + fee
                    pos = (c, qty, stop, c + TARGET_R * risk_per_unit, False, stop, i)
                    trades_entry_fee = fee
                    if trades and False: pass
                    pos = pos  # entry fee accounted in balance; pnl nets exit fee only, see note
        equity = balance + (pos[1] * c if pos else 0.0)
        peak = max(peak, equity); max_dd = max(max_dd, peak - equity)
    if pos:  # close at last close for reporting
        c = closes[-1]; fee = pos[1] * c * FEE; fees += fee
        balance += pos[1] * c - fee
        trades.append({"entry_bar": pos[6], "exit_bar": len(bars) - 1,
                       "entry": round(pos[0], 2), "exit": round(c, 2),
                       "qty": round(pos[1], 6), "pnl": round(pos[1] * (c - pos[0]) - fee, 2),
                       "breakeven_armed": pos[4], "forced_close": True})
    wins = [t for t in trades if t["pnl"] > 0]
    return {
        "note": "Reference implementation on synthetic data, not a Bytex engine result. Entry fees are deducted from balance; per-trade pnl nets the exit fee.",
        "bars": len(bars), "seed": 42, "starting_balance_usdt": START_BALANCE,
        "ending_balance_usdt": round(balance, 2),
        "net_pnl_usdt": round(balance - START_BALANCE, 2),
        "trades": len(trades), "wins": len(wins),
        "win_rate_pct": round(100 * len(wins) / len(trades), 1) if trades else 0.0,
        "total_fees_usdt": round(fees, 2), "max_drawdown_usdt": round(max_dd, 2),
        "buy_and_hold_pct": round(100 * (closes[-1] / closes[0] - 1), 2),
        "trade_list": trades,
    }

if __name__ == "__main__":
    result = run(gen_bars())
    print(json.dumps({k: v for k, v in result.items() if k != "trade_list"}, indent=2))
    with open("reference-result.json", "w") as f:
        json.dump(result, f, indent=2)
