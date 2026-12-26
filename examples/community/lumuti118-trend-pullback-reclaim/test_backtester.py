import copy, json, os, tempfile, unittest
from backtester import (Bar, Params, atr_series, backtest, contiguous_quarters,
                        ema_series, load_csv, multi_seed, position_size,
                        rsi_series, synthetic_bars)
from validate_local import check as validate_check, load as load_json

class TestIndicators(unittest.TestCase):
    def test_ema_warmup_and_value(self):
        e = ema_series([10.0]*30, 10)
        self.assertIsNone(e[8]); self.assertAlmostEqual(e[-1], 10.0)
    def test_rsi_bounds(self):
        up = rsi_series([float(i) for i in range(50)], 14)
        self.assertEqual(up[-1], 100.0)
        flat = rsi_series([5.0]*50, 14)
        self.assertTrue(all(v is None or 0 <= v <= 100 for v in flat))
    def test_atr_positive(self):
        a = atr_series(synthetic_bars(500, seed=1), 14)
        self.assertTrue(all(v is None or v > 0 for v in a))

class TestRiskGuard(unittest.TestCase):
    def test_notional_cap_binds_on_tight_stop(self):
        p = Params()
        qty = position_size(100_000, entry=100.0, stop=99.99, p=p)
        self.assertLessEqual(qty * 100.0, 25_000.0 + 1e-9)
    def test_invalid_stop_zero_size(self):
        self.assertEqual(position_size(100_000, 100.0, 100.0, Params()), 0.0)
        self.assertEqual(position_size(0, 100.0, 90.0, Params()), 0.0)
    def test_risk_amount(self):
        qty = position_size(100_000, entry=100.0, stop=90.0, p=Params())
        self.assertAlmostEqual(qty * 10.0, 500.0)  # 0.5% of 100k

class TestBacktest(unittest.TestCase):
    def test_deterministic(self):
        bars = synthetic_bars(5000, seed=42)
        self.assertEqual(backtest(bars)["end_equity"], backtest(bars)["end_equity"])
    def test_fees_charged_and_accounting(self):
        r = backtest(synthetic_bars(20000, seed=20261226))
        self.assertGreater(r["trades"], 0)
        self.assertGreater(r["total_fees"], 0)
        self.assertAlmostEqual(r["start_equity"] + sum(t["pnl"] for t in r["trade_log"]),
                               r["end_equity"], delta=1.0)
    def test_no_lookahead_range_excludes_current(self):
        # A crash bar must not lower its own stop reference: entries only use prior lows.
        bars = synthetic_bars(3000, seed=7)
        r = backtest(bars)
        for t in r["trade_log"]:
            prior_low = min(b.low for b in bars[t["signal_i"]-20:t["signal_i"]])
            self.assertLess(t["stop_initial"], prior_low)
    def test_one_position_at_a_time(self):
        r = backtest(synthetic_bars(20000, seed=20261226))
        spans = sorted((t["entry_i"], t["exit_i"]) for t in r["trade_log"])
        for (_, x1), (e2, _) in zip(spans, spans[1:]):
            self.assertLessEqual(x1, e2)

def crafted_bars(mutate=None):
    """Uptrend -> pullback below EMA20 -> reclaim: exactly one entry
    (signal bar 141, fill bar 142, stop ~112.44, target ~124.84)."""
    closes = [100 + 0.15 * i for i in range(130)]
    for _ in range(8): closes.append(closes[-1] - 0.8)
    for _ in range(5): closes.append(closes[-1] + 0.9)
    base = closes[-1]
    closes += [base + 0.05 * i for i in range(30)]
    bars = []
    for i, c in enumerate(closes):
        o = closes[i - 1] if i else c
        bars.append(Bar(1700000000 + i * 3600, o, max(o, c) * 1.001, min(o, c) * 0.999, c, 10))
    if mutate: mutate(bars)
    return bars

class TestExecutionModel(unittest.TestCase):
    def test_fill_is_next_bar_open_not_signal_close(self):
        bars = synthetic_bars(20000, seed=20261226)
        for t in backtest(bars)["trade_log"]:
            self.assertEqual(t["entry_i"], t["signal_i"] + 1)
            self.assertAlmostEqual(t["entry"], bars[t["entry_i"]].open * 1.0002, places=6)
    def test_no_same_bar_reentry(self):
        tl = backtest(synthetic_bars(20000, seed=20261226))["trade_log"]
        for a, b in zip(tl, tl[1:]):
            self.assertGreater(b["signal_i"], a["exit_i"])
    def test_crafted_single_entry(self):
        r = backtest(crafted_bars())
        self.assertEqual(r["trades"], 1)
        self.assertEqual(r["trade_log"][0]["signal_i"], 141)
    def test_gap_through_stop_fills_at_open_worse_than_1r(self):
        def gap(bars): bars[145] = Bar(bars[145].ts, 100.0, 101.0, 99.0, 100.5, 10)
        t = backtest(crafted_bars(gap))["trade_log"][0]
        self.assertEqual((t["exit_i"], t["reason"]), (145, "stop"))
        self.assertAlmostEqual(t["exit"], 100.0 * 0.9998, places=2)
        self.assertLess(t["r_multiple"], -1.0)
    def test_gap_through_target_takes_no_windfall(self):
        def gap(bars): bars[145] = Bar(bars[145].ts, 130.0, 131.0, 129.0, 130.5, 10)
        t = backtest(crafted_bars(gap))["trade_log"][0]
        self.assertEqual(t["reason"], "target")
        self.assertAlmostEqual(t["exit"], t["target"] * 0.9998, places=2)
    def test_stop_checked_before_target_same_bar(self):
        def both(bars):
            b = bars[145]; bars[145] = Bar(b.ts, b.open, 200.0, 50.0, b.close, 10)
        t = backtest(crafted_bars(both))["trade_log"][0]
        self.assertEqual(t["reason"], "stop")
    def test_pending_order_invalidated_by_gap_below_stop(self):
        def gap(bars): bars[142] = Bar(bars[142].ts, 110.0, 111.0, 109.0, 110.5, 10)
        tl = backtest(crafted_bars(gap))["trade_log"]
        self.assertTrue(all(t["entry_i"] != 142 for t in tl))
    def test_breakeven_exits_near_entry(self):
        tl = backtest(synthetic_bars(20000, seed=20261226))["trade_log"]
        be = [t for t in tl if t["reason"] == "breakeven"]
        self.assertGreater(len(be), 0)
        for t in be: self.assertAlmostEqual(t["exit"], t["entry"] * 0.9998, places=2)

class TestMetricsAndCsv(unittest.TestCase):
    def test_quarters_sum_to_total_pnl(self):
        bars = synthetic_bars(20000, seed=20261226); r = backtest(bars)
        q = contiguous_quarters(bars, r["trade_log"])
        self.assertAlmostEqual(sum(x["pnl"] for x in q),
                               sum(t["pnl"] for t in r["trade_log"]), delta=0.1)
        self.assertEqual(sum(x["trades"] for x in q), r["trades"])
    def test_multi_seed_shape(self):
        m = multi_seed(5000, seeds=range(3))
        self.assertEqual(len(m["per_seed"]), 3)
        self.assertLessEqual(m["pnl_pct"]["min"], m["pnl_pct"]["median"])
    def _csv(self, rows):
        fd, path = tempfile.mkstemp(suffix=".csv"); os.close(fd)
        with open(path, "w") as f: f.write(rows)
        self.addCleanup(os.unlink, path); return path
    def test_csv_rejects_unsorted_and_bad_ohlc(self):
        head = "ts,open,high,low,close,volume\n"
        good = "".join(f"{1700000000+i*3600},100,101,99,100,1\n" for i in range(210))
        self.assertEqual(len(load_csv(self._csv(head + good))), 210)
        with self.assertRaises(ValueError): load_csv(self._csv(head + good.replace("1700003600", "1700000000", 1)))
        with self.assertRaises(ValueError): load_csv(self._csv(head + good.replace(",101,99,", ",98,99,", 1)))
        with self.assertRaises(ValueError): load_csv(self._csv("ts,open\n1,2\n"))

class TestLocalValidator(unittest.TestCase):
    def setUp(self):
        self.strategy, self.backtest_cfg = load_json("strategy.json"), load_json("backtest.json")
    def test_shipped_files_pass(self):
        self.assertEqual(validate_check(self.strategy, self.backtest_cfg), [])
    def test_broken_edge_caught(self):
        s = copy.deepcopy(self.strategy); s["edges"][0]["to"] = "nope:bars"
        self.assertTrue(any("unknown node" in e for e in validate_check(s, self.backtest_cfg)))
    def test_mirror_drift_caught(self):
        s = copy.deepcopy(self.strategy)
        for p in s["parameters"]:
            if p["name"] == "emaFast": p["value"] = "21"
        self.assertTrue(any("mirror drift" in e for e in validate_check(s, self.backtest_cfg)))
    def test_backtest_series_mismatch_caught(self):
        b = copy.deepcopy(self.backtest_cfg)
        b["data"][0]["candleSeries"] = "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider"
        self.assertTrue(validate_check(self.strategy, b))
    def test_out_of_range_param_caught(self):
        s = copy.deepcopy(self.strategy)
        for p in s["parameters"]:
            if p["name"] == "riskPct": p["value"] = "9"
        self.assertTrue(validate_check(s, self.backtest_cfg))

if __name__ == "__main__":
    unittest.main()
