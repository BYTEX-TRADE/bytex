#!/usr/bin/env python3
"""Hand-computed cases for every statistic of the audit. Run: python -m unittest test_verify_backtest (in scripts/)."""
import math, sys, unittest
from decimal import Decimal

sys.dont_write_bytecode = True

import audit_stats as st
from audit_accounting import exposure
from audit_io import coin_of, money8
from resim_strategy import lattice, tail
from resim_venue import Exchange, Position, to_tick

D = Decimal


class Coverage(unittest.TestCase):
    def test_chi_square_critical_values(self):
        self.assertAlmostEqual(st.chi2_sf(3.841458820694124, 1), 0.05, places=12)
        self.assertAlmostEqual(st.chi2_sf(5.991464547107979, 2), 0.05, places=12)
        self.assertEqual(st.chi2_sf(0, 1), 1.0)

    def test_kupiec_five_exceedances_in_250_days_at_99(self):
        # -2 [245 ln .99 + 5 ln .01 - 245 ln .98 - 5 ln .02] = 1.956810
        r = st.kupiec(250, 5, 0.01)
        self.assertAlmostEqual(r["lr"], 1.956810, places=5)
        self.assertAlmostEqual(r["p"], math.erfc(math.sqrt(1.956810 / 2)), places=6)
        self.assertAlmostEqual(r["expected"], 2.5)

    def test_kupiec_without_any_exceedance(self):
        # -2 * 250 ln .99 = 5.025168
        r = st.kupiec(250, 0, 0.01)
        self.assertAlmostEqual(r["lr"], 5.025168, places=6)
        self.assertAlmostEqual(r["p"], 0.02498, places=4)

    def test_kupiec_all_exceedances_and_empty(self):
        self.assertAlmostEqual(st.kupiec(3, 3, 0.05)["lr"], -6 * math.log(0.05))
        self.assertIsNone(st.kupiec(0, 0, 0.05))

    def test_transitions_never_bridge_an_excluded_day(self):
        flags = [False, True, None, True, True, False]
        self.assertEqual(st.transitions(flags), [[0, 1], [1, 1]])

    def test_christoffersen_by_hand(self):
        # n00=6 n01=2 n10=2 n11=2: p01=.25, p11=.5, p=1/3
        r = st.christoffersen([[6, 2], [2, 2]])
        null = 8 * math.log(2 / 3) + 4 * math.log(1 / 3)
        free = 6 * math.log(0.75) + 2 * math.log(0.25) + 4 * math.log(0.5)
        self.assertAlmostEqual(r["lr"], -2 * (null - free))
        self.assertTrue(r["informative"])

    def test_christoffersen_undefined_rows(self):
        r = st.christoffersen([[10, 0], [0, 0]])
        self.assertEqual(r["lr"], 0.0)
        self.assertEqual(r["p"], 1.0)
        self.assertFalse(r["informative"])
        self.assertIsNone(st.christoffersen([[0, 0], [0, 0]]))

    def test_conditional_coverage_adds_the_two_statistics(self):
        flags = [False] * 20 + [True, True] + [False] * 20
        r = st.coverage(flags, 0.05)
        self.assertAlmostEqual(r["cc"]["lr"], r["pof"]["lr"] + r["ind"]["lr"])
        self.assertAlmostEqual(r["cc"]["p"], math.exp(-r["cc"]["lr"] / 2))

    def test_severity(self):
        r = st.severity([3.0, 5.0], [2.0, 2.0])
        self.assertEqual((r["days"], r["mean_loss"], r["ratio"]), (2, 4.0, 2.0))
        self.assertIsNone(st.severity([], [])["ratio"])


class Performance(unittest.TestCase):
    def test_sharpe(self):
        # mean .02, sample sd .01
        self.assertAlmostEqual(st.sharpe([0.01, 0.02, 0.03]), 2.0)
        self.assertAlmostEqual(st.sharpe([0.01, 0.02, 0.03], 252), 2.0 * math.sqrt(252))
        self.assertEqual(st.sharpe([0.0, 0.0]), 0.0)

    def test_sortino(self):
        # mean .01, downside rms sqrt(.01^2 / 2)
        self.assertAlmostEqual(st.sortino([0.03, -0.01]), 0.01 / math.sqrt(0.0001 / 2))
        self.assertIsNone(st.sortino([0.01, 0.02]))

    def test_max_drawdown(self):
        self.assertAlmostEqual(st.max_drawdown([100, 120, 90, 110, 130, 117]), 0.25)

    def test_moments(self):
        skew, kurtosis = st.moments([-1.0, 1.0, -1.0, 1.0])
        self.assertEqual((skew, kurtosis), (0.0, 1.0))
        skew, kurtosis = st.moments([0.0, 0.0, 0.0, 4.0])  # m2=3, m3=6, m4=21
        self.assertAlmostEqual(skew, 6 / 3 ** 1.5)
        self.assertAlmostEqual(kurtosis, 21 / 9)


class DeflatedSharpe(unittest.TestCase):
    def test_published_example(self):
        # Bailey & Lopez de Prado (2014), numerical example: annual SR 2.5 on 1250 days (250 a year), N = 100,
        # variance of annual trial Sharpes 1/2, skew -3, kurtosis 10: SR0 = 0.1132 daily, DSR = 0.9004.
        sr0 = st.expected_max_sharpe(0.5 / 250, 100)
        self.assertAlmostEqual(sr0, 0.1132, places=4)
        self.assertAlmostEqual(st.deflated_sharpe(2.5 / math.sqrt(250), sr0, 1250, -3, 10), 0.9004, places=4)

    def test_ledger_sharpes_are_deannualised(self):
        annual = [1.0, 2.0, 3.0]
        r = st.dsr_from_ledger([0.01, -0.005, 0.02, 0.0], annual)
        self.assertAlmostEqual(r["trial_variance_daily"], 1.0 / 365)
        self.assertEqual((r["trials"], r["observations"]), (3, 4))


class Accounting(unittest.TestCase):
    def test_money_rounds_ties_to_even(self):
        self.assertEqual(money8(D("0.000000005")), D("0E-8"))
        self.assertEqual(money8(D("0.000000015")), D("0.00000002"))
        self.assertEqual(to_tick(D("100.005"), D("0.01")), D("100.00"))

    def test_average_cost_position(self):
        p = Position()
        p.apply(D(1), D(100))
        p.apply(D(1), D(200))
        self.assertEqual(p.avg, D(150))
        self.assertEqual(p.apply(D(-1), D(180)), D(30))
        self.assertEqual(p.apply(D(-2), D(120)), D(-30))  # closes 1, opens a short of 1 at 120
        self.assertEqual((p.qty, p.avg), (D(-1), D(120)))
        self.assertEqual(p.apply(D(1), D(100)), D(20))

    def test_market_keys(self):
        self.assertEqual(coin_of("bx-market:v2/BINANCESPOT/BTCUSDT"), ("BTC", "spot"))
        self.assertEqual(coin_of("bx-market:v2/BINANCEPERP/ETHUSDT"), ("ETH", "perp"))
        self.assertEqual(coin_of("bx-market:v2/UNI/ETHUSDT-PERP"), ("ETH", "perp"))

    def test_unmatched_quantity_and_duration(self):
        fill = lambda t, market, side, qty: {"t": t, "market": market, "side": side, "qty": D(qty)}
        run = type("R", (), {"assets": ["BTC"], "equity": [(36000, D(1))], "result": {}, "orders": [],
                             "fills": [fill(0, "x/BINANCESPOT/BTCUSDT", "Buy", 2),
                                       fill(0, "x/BINANCEPERP/BTCUSDT", "Sell", 2),
                                       fill(3600, "x/BINANCEPERP/BTCUSDT", "Buy", 2),
                                       fill(10800, "x/BINANCESPOT/BTCUSDT", "Sell", 2)]})
        out = exposure(run)["per_asset"]["BTC"]
        self.assertEqual((out["max_unmatched_coins"], out["max_hours"]), (D(2), 2))


class Rules(unittest.TestCase):
    def test_expected_shortfall_with_a_fractional_quantile(self):
        losses = [D(i) for i in range(1, 151)]  # k = ceil(148.5) = 149: (0.5*149 + 150) / 1.5
        var, es = tail(losses)
        self.assertEqual(var, D(149))
        self.assertEqual(es, D("224.5") / D("1.5"))

    def test_lattice(self):
        self.assertEqual(lattice(D("1.2345"), D("0.001")), D("1.234"))
        self.assertEqual(lattice(D("1.2345"), D("0.001"), up=True), D("1.235"))


class ForcedClose(unittest.TestCase):
    """Two shorts on one margin venue, synthetic prices: BTC's bar high takes both down."""
    BTC, ETH = ("BTC", "perp"), ("ETH", "perp")

    def liquidate(self, eth_bar):
        ex = Exchange([("BTC", "S", "P"), ("ETH", "S", "P")], {"S": ("cash", D(0)), "P": ("margin", D(100))},
                      {"spot": D(0), "perp": D(0)}, D(20), True)
        ex.bar(0, self.BTC, (D(100), D(100), D(100), D(100), D(1)))
        ex.bar(0, self.ETH, eth_bar)
        for key in (self.BTC, self.ETH):
            ex.fill(0, key, D(-1), ex.price[key])
        ex.bar(3600, self.BTC, (D(100), D(300), D(99), D(150), D(1)))
        return {f[1]: f[5] for f in ex.fills[2:]}

    def test_walked_leg_at_the_point_reached_other_leg_between_close_and_high(self):
        prices = self.liquidate((D(100), D(110), D(90), D(104), D(1)))
        self.assertEqual(prices, {"BTC": D(300), "ETH": D(107)})

    def test_half_tick_rounds_to_even_like_the_engine(self):
        for close, high, want in (("104.00", "104.01", "104.00"), ("104.01", "104.02", "104.02")):
            prices = self.liquidate((D(100), D(high), D(90), D(close), D(1)))
            self.assertEqual(prices["ETH"], D(want))

    def test_a_long_is_sold_between_close_and_low(self):
        ex = Exchange([("ETH", "S", "P")], {"P": ("margin", D(100))}, {"spot": D(0), "perp": D(0)}, D(20), True)
        ex.bar(0, self.ETH, (D(100), D(110), D(90), D(104), D(1)))
        self.assertEqual(ex.forced_price(self.ETH, D(1)), D(97))


if __name__ == "__main__":
    unittest.main()
