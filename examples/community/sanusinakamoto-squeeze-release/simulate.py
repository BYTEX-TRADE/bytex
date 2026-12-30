#!/usr/bin/env python3
"""Independent simulator for the squeeze-release strategy document.

This is NOT the BYTEX engine and its output is not an engine result. It is a
small, dependency-free re-implementation of the same rules as strategy.json,
written so a reviewer can reproduce the figures in result.json without
trusting them, and can compare them with the engine run from backtest.json.

Data: a re-implementation of the formula in examples/Bytex.Examples/TestData.cs
(RandomWalkBars: seeded .NET Random, seed 7, start price 50000, 1-minute bars
from 2025-01-01T00:00Z, drift (u-0.48)*price*0.002, wicks u*price*0.001,
volume 1+u*10), i.e. the same series `write-sample-catalog ./catalog 20000`
writes. Prices are rounded to 2 decimals like the SIM instrument. Float
arithmetic here vs decimal arithmetic in the engine can differ in the last
cent on individual bars, and indicator warm-up/seeding conventions can differ
slightly, so engine fills may differ from these by small amounts.

Fill model (deliberately conservative, stated so it can be challenged):
- entry at the signal bar close, +2 bps slippage, 0.10% taker fee (the SIM
  instrument's taker fee in TestData.cs);
- stop/target checked intrabar on later bars; if both are touched in one bar
  the stop is assumed first; exits pay 2 bps slippage and 0.10% fee;
- breakeven trail arms when a bar's high reaches entry+1R and applies from
  the next bar; 240-bar time stop exits at that bar's close;
- sizing: riskPercent 0.5% of equity over (close - stop price), capped at
  10% of balance notional (maxPercentOfBalance), exactly as in strategy.json;
- 60-bar cooldown after a losing close (no entry on bars exit+1..exit+60).

Usage: python3 simulate.py [--write]   (default: print result.json to stdout)
"""
import hashlib
import json
import math
import statistics
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

BARS = 20_000
SEED = 7
START_PRICE = 50_000.0
START_CASH = 100_000.0
FEE = 0.001          # 0.10% taker, SIM instrument
SLIPPAGE = 0.0002    # 2 bps adverse, assumption
DEFAULTS = dict(band_period=20, bb_k=2.0, kc_k=1.5, squeeze_bars=5,
                adx_min=25.0, stop_atr=1.0, risk_pct=0.5,
                max_pct_balance=10.0, cooldown_bars=60, time_stop_bars=240,
                target_r=2.0)


class DotNetRandom:
    """Seeded System.Random (legacy subtractive algorithm), re-implemented
    from the published algorithm so the synthetic series matches the sample
    catalog generator. Check: seed 0, first Next() == 1559595546."""

    MBIG = 2_147_483_647
    MSEED = 161_803_398

    def __init__(self, seed):
        self.sa = [0] * 56
        mj = self.MSEED - abs(seed)
        self.sa[55] = mj
        mk = 1
        for i in range(1, 55):
            ii = (21 * i) % 55
            self.sa[ii] = mk
            mk = mj - mk
            if mk < 0:
                mk += self.MBIG
            mj = self.sa[ii]
        for _ in range(4):
            for i in range(1, 56):
                self.sa[i] -= self.sa[1 + (i + 30) % 55]
                if self.sa[i] < 0:
                    self.sa[i] += self.MBIG
        self.inext = 0
        self.inextp = 21

    def sample(self):
        self.inext = self.inext + 1 if self.inext + 1 < 56 else 1
        self.inextp = self.inextp + 1 if self.inextp + 1 < 56 else 1
        r = self.sa[self.inext] - self.sa[self.inextp]
        if r == self.MBIG:
            r -= 1
        if r < 0:
            r += self.MBIG
        self.sa[self.inext] = r
        return r * (1.0 / self.MBIG)


def make_bars(n=BARS, seed=SEED, start=START_PRICE):
    rnd = DotNetRandom(seed)
    price = start
    bars = []
    t0 = datetime(2025, 1, 1, tzinfo=timezone.utc)
    for i in range(n):
        drift = (rnd.sample() - 0.48) * price * 0.002
        o = price
        c = max(1.0, o + drift)
        h = max(o, c) + rnd.sample() * price * 0.001
        lo = min(o, c) - rnd.sample() * price * 0.001
        v = 1.0 + rnd.sample() * 10.0
        bars.append(dict(i=i, ts=(t0 + timedelta(minutes=i + 1)).isoformat(),
                         open=round(o, 2), high=round(h, 2), low=round(lo, 2),
                         close=round(c, 2), volume=v))
        price = c
    return bars


def ema_series(xs, p):
    k = 2.0 / (p + 1)
    out = [None] * len(xs)
    e = None
    for i, x in enumerate(xs):
        e = x if e is None else x * k + e * (1 - k)
        if i >= p - 1:
            out[i] = e
    return out


def atr_series(bars, p):
    trs = []
    for i, b in enumerate(bars):
        pc = bars[i - 1]["close"] if i else b["close"]
        trs.append(max(b["high"] - b["low"], abs(b["high"] - pc),
                       abs(b["low"] - pc)))
    out = [None] * len(bars)
    a = None
    for i, tr in enumerate(trs):
        if i < p - 1:
            continue
        a = sum(trs[:p]) / p if i == p - 1 else (a * (p - 1) + tr) / p
        out[i] = a
    return out


def adx_series(bars, p=14):
    n = len(bars)
    plus, minus, tr = [0.0] * n, [0.0] * n, [0.0] * n
    for i in range(1, n):
        up = bars[i]["high"] - bars[i - 1]["high"]
        dn = bars[i - 1]["low"] - bars[i]["low"]
        plus[i] = up if up > dn and up > 0 else 0.0
        minus[i] = dn if dn > up and dn > 0 else 0.0
        pc = bars[i - 1]["close"]
        tr[i] = max(bars[i]["high"] - bars[i]["low"],
                    abs(bars[i]["high"] - pc), abs(bars[i]["low"] - pc))
    out = [(None, None, None)] * n
    s_tr, s_p, s_m = sum(tr[1:p + 1]), sum(plus[1:p + 1]), sum(minus[1:p + 1])
    adx, dxs = None, []
    for i in range(p + 1, n):
        s_tr = s_tr - s_tr / p + tr[i]
        s_p = s_p - s_p / p + plus[i]
        s_m = s_m - s_m / p + minus[i]
        pdi = 100 * s_p / s_tr if s_tr else 0.0
        mdi = 100 * s_m / s_tr if s_tr else 0.0
        dx = 100 * abs(pdi - mdi) / (pdi + mdi) if pdi + mdi else 0.0
        dxs.append(dx)
        if len(dxs) == p:
            adx = sum(dxs) / p
        elif len(dxs) > p:
            adx = (adx * (p - 1) + dx) / p
        out[i] = (adx, pdi, mdi)
    return out


def run(bars, cfg):
    closes = [b["close"] for b in bars]
    p = cfg["band_period"]
    ema = ema_series(closes, p)
    atr10 = atr_series(bars, 10)
    atr14 = atr_series(bars, 14)
    adx = adx_series(bars, 14)
    cash, qty = START_CASH, 0.0
    entry = stop = target = r_dist = None
    entry_i = None
    cool_until = -1
    squeeze_count = 0
    prev_above_upper = None
    trades, equity = [], []
    fees = 0.0
    bars_in_position = 0
    for i, b in enumerate(bars):
        c = b["close"]
        if qty > 0:
            bars_in_position += 1
            if i > entry_i:
                exit_px = reason = None
                if b["low"] <= stop:
                    exit_px, reason = stop, "stop"
                elif b["high"] >= target:
                    exit_px, reason = target, "target"
                elif i - entry_i >= cfg["time_stop_bars"]:
                    exit_px, reason = c, "time"
                if exit_px is not None:
                    px = exit_px * (1 - SLIPPAGE)
                    proceeds = qty * px
                    fee = proceeds * FEE
                    fees += fee
                    cash += proceeds - fee
                    pnl = proceeds - fee - qty * entry * (1 + FEE)
                    trades.append(dict(
                        entry_bar=entry_i, entry_time=bars[entry_i]["ts"],
                        exit_bar=i, exit_time=b["ts"], entry_price=round(entry, 2),
                        exit_price=round(px, 2), quantity=round(qty, 6),
                        pnl_usdt=round(pnl, 2), exit_reason=reason))
                    if pnl < 0:
                        cool_until = i + cfg["cooldown_bars"]
                    qty, entry = 0.0, None
                elif b["high"] >= entry + r_dist:
                    stop = max(stop, entry)  # breakeven trail, next bar on
        equity.append(cash + qty * c)
        if i < p - 1 or ema[i] is None or atr10[i] is None or atr14[i] is None:
            continue
        window = closes[i - p + 1:i + 1]
        mid = sum(window) / p
        sd = statistics.pstdev(window)
        bb_u, bb_l = mid + cfg["bb_k"] * sd, mid - cfg["bb_k"] * sd
        kc_u = ema[i] + cfg["kc_k"] * atr10[i]
        kc_l = ema[i] - cfg["kc_k"] * atr10[i]
        squeeze_count = squeeze_count + 1 if (bb_u < kc_u and bb_l > kc_l) else 0
        cross_up = prev_above_upper is False and c > bb_u
        a, pdi, mdi = adx[i]
        if (qty == 0 and i > cool_until
                and squeeze_count >= cfg["squeeze_bars"] and cross_up
                and a is not None and a > cfg["adx_min"] and pdi > mdi):
            stop_px = mid - cfg["stop_atr"] * atr14[i]
            dist = c - stop_px
            if dist > 0:
                q = min((cfg["risk_pct"] / 100 * cash) / dist,
                        (cfg["max_pct_balance"] / 100 * cash) / c)
                px = c * (1 + SLIPPAGE)
                cost, fee = q * px, q * px * FEE
                if cost + fee <= cash:
                    cash -= cost + fee
                    fees += fee
                    qty, entry, entry_i = q, px, i
                    stop, r_dist = stop_px, px - stop_px
                    target = px + cfg["target_r"] * r_dist
        prev_above_upper = c > bb_u
    final = cash + qty * bars[-1]["close"]
    peak, mdd = -math.inf, 0.0
    for e in equity:
        peak = max(peak, e)
        mdd = max(mdd, peak - e)
    wins = [t for t in trades if t["pnl_usdt"] > 0]
    losses = [t for t in trades if t["pnl_usdt"] <= 0]
    gross_w = sum(t["pnl_usdt"] for t in wins)
    gross_l = -sum(t["pnl_usdt"] for t in losses)
    return dict(
        trades=trades, final_equity=final, fees=fees, max_drawdown=mdd,
        open_quantity=qty, bars_in_position=bars_in_position,
        closed=len(trades), wins=len(wins),
        win_rate_pct=round(100 * len(wins) / len(trades), 2) if trades else None,
        profit_factor=round(gross_w / gross_l, 3) if gross_l else None,
        avg_win=round(gross_w / len(wins), 2) if wins else None,
        avg_loss=round(-gross_l / len(losses), 2) if losses else None)


def main():
    bars = make_bars()
    digest = hashlib.sha256("\n".join(
        f'{b["ts"]},{b["open"]:.2f},{b["high"]:.2f},{b["low"]:.2f},'
        f'{b["close"]:.2f},{b["volume"]:.6f}' for b in bars).encode()).hexdigest()
    res = run(bars, DEFAULTS)
    neighbourhood = []
    for key, values in [("adx_min", [20, 25, 30]),
                        ("squeeze_bars", [3, 5, 8]),
                        ("stop_atr", [0.5, 1.0, 1.5])]:
        for v in values:
            cfg = dict(DEFAULTS, **{key: v})
            r = run(bars, cfg)
            neighbourhood.append(dict(
                parameter=key, value=v, closed_trades=r["closed"],
                final_equity_usdt=round(r["final_equity"], 2),
                return_pct=round(100 * (r["final_equity"] / START_CASH - 1), 3),
                max_drawdown_usdt=round(r["max_drawdown"], 2)))
    out = {
        "resultKind": "independent-simulator (simulate.py), NOT a BYTEX engine result",
        "strategy": "sanusinakamoto-squeeze-release",
        "market": "SIM BTCUSDT spot, 1-minute bars (bx-market:v2/SIM/BTCUSDT)",
        "currency": "USDT",
        "data": {
            "source": "synthetic random walk, re-implementation of "
                      "examples/Bytex.Examples/TestData.cs RandomWalkBars; "
                      "same series as: dotnet run --project "
                      "examples/Bytex.Examples -- write-sample-catalog ./catalog 20000",
            "bars": BARS, "seed": SEED, "startPrice": START_PRICE,
            "firstBarCloseUtc": bars[0]["ts"], "lastBarCloseUtc": bars[-1]["ts"],
            "firstClose": bars[0]["close"], "lastClose": bars[-1]["close"],
            "sha256OfGeneratedBarsCsv": digest,
        },
        "assumptions": {
            "startingBalanceUsdt": START_CASH,
            "feePerSidePct": FEE * 100, "slippageBpsPerSide": SLIPPAGE * 10_000,
            "fillModel": "entry at signal close; stop before target if both "
                         "touched in one bar; breakeven trail from next bar",
            "parameters": DEFAULTS,
        },
        "summary": {
            "closedTrades": res["closed"], "wins": res["wins"],
            "winRatePct": res["win_rate_pct"],
            "profitFactor": res["profit_factor"],
            "avgWinUsdt": res["avg_win"], "avgLossUsdt": res["avg_loss"],
            "finalEquityUsdt": round(res["final_equity"], 2),
            "returnPct": round(100 * (res["final_equity"] / START_CASH - 1), 3),
            "totalFeesUsdt": round(res["fees"], 2),
            "maxDrawdownUsdt": round(res["max_drawdown"], 2),
            "maxDrawdownPctOfStart": round(100 * res["max_drawdown"] / START_CASH, 3),
            "openQuantityBtcAtEnd": round(res["open_quantity"], 6),
            "barsInPosition": res["bars_in_position"],
            "buyAndHoldFinalUsdtNoFees": round(
                START_CASH * bars[-1]["close"] / bars[0]["close"], 2),
        },
        "parameterNeighbourhoodOneAtATime": neighbourhood,
        "trades": res["trades"],
    }
    text = json.dumps(out, indent=2) + "\n"
    if "--write" in sys.argv:
        here = Path(__file__).parent
        (here / "result.json").write_text(text)
        rows = ["entry_bar,entry_time_utc,exit_bar,exit_time_utc,entry_price,"
                "exit_price,quantity_btc,pnl_usdt,exit_reason"]
        rows += [f'{t["entry_bar"]},{t["entry_time"]},{t["exit_bar"]},'
                 f'{t["exit_time"]},{t["entry_price"]},{t["exit_price"]},'
                 f'{t["quantity"]},{t["pnl_usdt"]},{t["exit_reason"]}'
                 for t in res["trades"]]
        (here / "trades.csv").write_text("\n".join(rows) + "\n")
        print(json.dumps(out["summary"], indent=2))
    else:
        print(text, end="")


if __name__ == "__main__":
    main()
