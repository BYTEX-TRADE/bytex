"""Hand-computed tests (expected values derived independently of strategy.py)."""
import unittest
from strategy import Bar, Params, atr_series, ema_series, ibs, signals, simulate


class TestIndicators(unittest.TestCase):
    def test_ibs_hand_values(self):
        self.assertEqual(ibs(Bar(10, 12, 8, 8)), 0.0)      # close at low
        self.assertEqual(ibs(Bar(10, 12, 8, 12)), 1.0)     # close at high
        self.assertEqual(ibs(Bar(10, 12, 8, 10)), 0.5)     # midpoint
        self.assertEqual(ibs(Bar(10, 10, 10, 10)), 0.5)    # flat bar convention

    def test_ema_hand_values(self):
        # period 3 -> k=0.5; seed 10; 12*.5+10*.5=11; 14*.5+11*.5=12.5
        self.assertEqual(ema_series([10, 12, 14], 3), [10, 11.0, 12.5])

    def test_atr_hand_values(self):
        bars = [Bar(10, 11, 9, 10), Bar(10, 12, 10, 11), Bar(11, 13, 11, 12)]
        # TRs: 2, max(2,2,0)=2, max(2,2,0)=2 -> ATR(2) at i=1 is 2, Wilder stays 2
        self.assertEqual(atr_series(bars, 2), [None, 2.0, 2.0])

    def test_period_validation(self):
        with self.assertRaises(ValueError):
            ema_series([1], 0)
        with self.assertRaises(ValueError):
            atr_series([Bar(1, 1, 1, 1)], 0)


class TestSignalsAndSim(unittest.TestCase):
    def _uptrend_with_dip(self):
        bars = []
        price = 100.0
        for i in range(80):  # steady uptrend, closes near highs
            bars.append(Bar(price, price + 1, price - 0.2, price + 0.8))
            price += 0.8
        # dip bar: close near low but still above EMA50
        bars.append(Bar(price, price + 0.5, price - 2.0, price - 1.9))
        bars.append(Bar(price - 1.9, price + 1, price - 2.0, price + 0.9))  # strong close
        bars += [Bar(price + 0.9, price + 2, price, price + 1.8)] * 3
        return bars

    def test_entry_signal_on_dip_in_uptrend(self):
        bars = self._uptrend_with_dip()
        self.assertEqual(signals(bars)[80], "enter")

    def test_no_entry_in_downtrend(self):
        bars, price = [], 200.0
        for i in range(80):
            bars.append(Bar(price, price + 0.2, price - 1, price - 0.8))
            price -= 0.8
        self.assertNotIn("enter", signals(bars))

    def test_simulator_is_deterministic_and_fills_next_open(self):
        bars = self._uptrend_with_dip()
        r1, r2 = simulate(bars), simulate(bars)
        self.assertEqual(r1, r2)
        for t in r1["trades"]:
            self.assertGreater(t["entry_i"], 80)  # filled after signal bar, no lookahead

    def test_flat_market_no_trades(self):
        bars = [Bar(100, 100, 100, 100)] * 120
        r = simulate(bars)
        self.assertEqual(r["closed_trades"], 0)
        self.assertEqual(r["end_equity_marked"], 100_000.0)


if __name__ == "__main__":
    unittest.main()
