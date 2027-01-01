#!/usr/bin/env python3
"""Hand-derived cases for the ex-post risk review. Run: python -B -m unittest test_audit_cro (in scripts/)."""
import contextlib, io, math, random, sys, unittest
from types import SimpleNamespace
from unittest import mock

sys.dont_write_bytecode = True

import audit_cro_basel as basel
import audit_cro_corr as corr
import audit_cro_factors as factors
import audit_cro_stress as stress
import audit_cro_window as cw
import verify_backtest as verify
from audit_cro_bridge import fee_scenarios
from audit_cro_ols import ols, wald_zero
from audit_io import DAY, secs

Z99, ES99 = 2.32635, 2.66521  # standard normal VaR99 and expected shortfall beyond it


class Euler(unittest.TestCase):
    def test_components_add_up_with_a_fractional_weight(self):
        # n = 150: k = 149, weight .5 on x(149), tail mass 1.5. A = i, B = 2 i: A takes (149 + .5 * 148) / 1.5
        joint, parts = corr.euler([[float(i) for i in range(150)], [2.0 * i for i in range(150)]])
        self.assertAlmostEqual(joint, 446.0, places=9)
        self.assertAlmostEqual(parts[0], 223 / 1.5, places=9)
        self.assertAlmostEqual(parts[1], 446 / 1.5, places=9)
        self.assertAlmostEqual(sum(parts), joint, places=9)

    def test_days_tied_at_the_quantile_share_the_weight(self):
        # 97 flat days and three days of total 10 split (10,0), (4,6), (0,10); tail mass 1 is shared by three
        a = [0.0] * 97 + [10.0, 4.0, 0.0]
        b = [0.0] * 97 + [0.0, 6.0, 10.0]
        joint, parts = corr.euler([a, b])
        self.assertAlmostEqual(joint, 10.0, places=9)
        self.assertAlmostEqual(parts[0], 14 / 3, places=9)
        self.assertAlmostEqual(parts[1], 16 / 3, places=9)

    def test_var_and_shortfall_of_a_ladder(self):
        self.assertEqual(cw.rank(150, 99), 149)
        var, cvar = cw.var_cvar([float(i) for i in range(150)])
        self.assertEqual(var, 148.0)
        self.assertAlmostEqual(cvar, (149 + 0.5 * 148) / 1.5, places=9)


class Gaussian(unittest.TestCase):
    def test_standard_normal_values(self):
        var, cvar = cw.gaussian([0.0, 0.0], [[1.0, 0.0], [0.0, 1.0]], [1.0, 0.0], 0.99)
        self.assertAlmostEqual(var, Z99, places=5)
        self.assertAlmostEqual(cvar, ES99, places=5)

    def test_perfect_correlation_adds_and_perfect_anticorrelation_cancels(self):
        var, cvar = cw.gaussian([0.0, 0.0], [[1.0, 1.0], [1.0, 1.0]], [1.0, 1.0], 0.99)
        self.assertAlmostEqual(var, 2 * Z99, places=4)
        self.assertAlmostEqual(cvar, 2 * ES99, places=4)
        self.assertEqual(cw.gaussian([0.0, 0.0], [[1.0, -1.0], [-1.0, 1.0]], [1.0, 1.0], 0.99), (0.0, 0.0))

    def test_a_positive_mean_return_lowers_the_loss(self):
        var, _ = cw.gaussian([0.1, 0.0], [[1.0, 0.0], [0.0, 1.0]], [2.0, 0.0], 0.99)
        self.assertAlmostEqual(var, -0.2 + 2 * Z99, places=4)


    def test_covariance_uses_n_minus_one(self):
        mu, cov = cw.mean_cov([(0.0, 0.0), (2.0, 4.0)])
        self.assertEqual((mu, cov), ([1.0, 2.0], [[2.0, 4.0], [4.0, 8.0]]))


class Dependence(unittest.TestCase):
    X = [float(i) for i in range(1, 101)]

    def test_comonotone_and_countermonotone_tails(self):
        same = corr.tail_dependence(self.X, self.X, 90)
        self.assertEqual((same["n_x"], same["joint"], same["lambda"]), (10, 10, 1.0))
        opposite = corr.tail_dependence(self.X, [-v for v in self.X], 90)
        self.assertEqual((opposite["n_x"], opposite["joint"], opposite["lambda"]), (10, 0, 0.0))

    def test_independent_by_construction(self):
        # the full 10 x 10 grid: one of the ten x exceedances is also a y exceedance, lambda = 1 - q
        x = [float(i) for i in range(10) for _ in range(10)]
        y = [float(j) for _ in range(10) for j in range(10)]
        cell = corr.tail_dependence(x, y, 90)
        self.assertEqual((cell["n_x"], cell["n_y"], cell["joint"]), (10, 10, 1))
        self.assertAlmostEqual(cell["lambda"], 0.1)

    def test_fewer_than_five_points_is_not_estimable(self):
        cell = corr.tail_dependence(self.X[:40], self.X[:40], 90)
        self.assertEqual((cell["n_x"], cell["lambda"]), (4, None))

    def test_spearman_with_ties(self):
        x, y = corr.average_ranks([1, 2, 2, 3]), corr.average_ranks([1, 2, 3, 4])
        self.assertEqual(x, [1.0, 2.5, 2.5, 4.0])
        self.assertAlmostEqual(corr.pearson(x, y), math.sqrt(0.9))  # 4.5 / sqrt(4.5 * 5)


class Regression(unittest.TestCase):
    def test_white_and_newey_west_on_a_constant(self):
        # residuals -1.75 -.75 .25 2.25: sum of squares 8.75, first cross sum 1.6875, weight .5 at one lag
        y = [1.0, 2.0, 3.0, 5.0]
        white, hac = ols(y, [], 0), ols(y, [], 1)
        self.assertAlmostEqual(white["coef"][0], 2.75)
        self.assertAlmostEqual(white["cov"][0][0], 0.546875)
        self.assertAlmostEqual(hac["cov"][0][0], 0.65234375)
        self.assertAlmostEqual(ols(y, [], 0, small_sample=True)["cov"][0][0], 0.546875 * 4 / 3)

    def test_slope_and_wald_by_hand(self):
        # y = 7/6 + 1.5 x, residuals -1/6 1/3 -1/6, White variance of the slope 1/72
        fit = ols([1.0, 3.0, 4.0], [[0.0, 1.0, 2.0]])
        self.assertAlmostEqual(fit["coef"][0], 7 / 6)
        self.assertAlmostEqual(fit["coef"][1], 1.5)
        self.assertAlmostEqual(fit["cov"][1][1], 1 / 72)
        self.assertAlmostEqual(wald_zero(fit, [1]), 162.0)

    def test_bartlett_and_lo_factors_of_an_ar1(self):
        rho = [0.5, 0.25]
        self.assertAlmostEqual(factors.bartlett_factor(rho, 2), 11 / 6)  # 1 + 2 (2/3 .5 + 1/3 .25)
        self.assertAlmostEqual(factors.eta_cio(rho, 2), math.sqrt(365 * 6 / 11))
        self.assertAlmostEqual(factors.eta_lo(rho, 3), 3 / math.sqrt(5.5))  # 3 + 2 (2 .5 + 1 .25)

    def test_autocorrelations_of_an_alternating_series(self):
        rho = factors.autocorrelations([1.0, -1.0, 1.0, -1.0], 2)
        self.assertAlmostEqual(rho[0], -0.75)
        self.assertAlmostEqual(rho[1], 0.5)

    def test_tail_day_count_and_cash_forward_fill(self):
        self.assertEqual((factors.tail_count(1035), factors.tail_count(1093)), (52, 55))
        self.assertEqual(factors.cash_rates({DAY: 0.1, 4 * DAY: 0.2}, [DAY, 2 * DAY, 4 * DAY]), [0.1, 0.1, 0.2])


class Basel(unittest.TestCase):
    def test_zone_boundaries(self):
        self.assertEqual([basel.zone(n) for n in (0, 4, 5, 9, 10)], ["Green", "Green", "Yellow", "Yellow", "Red"])

    def test_rolling_counts(self):
        self.assertEqual(basel.rolling_counts([1, 1, 0, 0, 1], 2), [2, 1, 0, 1])
        self.assertEqual(basel.rolling_counts([1, 0], 3), [])

    def test_acerbi_szekely_statistics_by_hand(self):
        # 200 days, VaR 1, CVaR 2: exceedance losses 2 2 2 4 4 give ratios summing to 7, 2 expected
        obs = [(v, 1.0, 2.0) for v in (2.0, 2.0, 2.0, 4.0, 4.0)] + [(0.0, 1.0, 2.0)] * 195
        s = basel.statistics_of(obs)
        self.assertAlmostEqual(s["z2"], 1 - 7 / 2)
        self.assertAlmostEqual(s["z1"], 1 - 7 / 5)
        self.assertAlmostEqual(s["ratio_of_means"], 14 / 10)
        four = basel.statistics_of(obs[1:5] + obs[5:] + [(0.0, 1.0, 2.0)])
        self.assertIsNone(four["z1"])  # four exceedances
        self.assertAlmostEqual(four["z2"], 1 - 6 / 2)

    def test_severity_statistic_without_the_largest_day(self):
        # ratios 1 1 1 1 2 5: without the 5 the mean is 6 / 5; five exceedances leave four, not estimable
        obs = [(v, 1.0, 2.0) for v in (2.0, 2.0, 2.0, 2.0, 4.0, 10.0)]
        self.assertAlmostEqual(basel.statistics_of(obs)["z1_without_largest"], 1 - 6 / 5)
        self.assertAlmostEqual(basel.statistics_of(obs)["z1"], 1 - 11 / 6)
        self.assertIsNone(basel.statistics_of(obs[1:])["z1_without_largest"])

    def test_engine_var_and_shortfall_keep_the_fractional_weight(self):
        var, cvar, weight, _ = basel.var_es([float(i) for i in range(150)])
        self.assertEqual((var, weight), (148.0, 0.5))
        self.assertAlmostEqual(cvar, 223 / 1.5)

    def test_simulation_is_exact_on_certain_days_and_reproducible(self):
        self.assertEqual(basel.simulate_days([(1.0, 1, [0.5])] * 4, random.Random(1), 3), [(2.0, 4)] * 3)
        days = [(0.3, 2, [1.0, 2.0])] * 20
        first = basel.simulate_days(days, random.Random(basel.SEED), 100)
        self.assertEqual(first, basel.simulate_days(days, random.Random(basel.SEED), 100))

    def test_one_sided_p_value_counts_the_observation_itself(self):
        self.assertAlmostEqual(basel.p_value([-1.0, 0.0, 1.0], 0.0), 0.75)


class Cash(unittest.TestCase):
    def test_compounded_cash_share_of_days_and_years(self):
        # 2 days of 2023 at .0001 a day, 2 days of 2024 at .0003; yields .0365 and .1095 against a CAGR of .05
        start = secs("2023-12-30T00:00:00")
        days = [(start + i * DAY, e) for i, e in enumerate((100.0, 101.0, 102.0, 103.0, 104.04))]
        out = factors.cash_comparison(days, 0.05, {start: 0.0001, start + 2 * DAY: 0.0003})
        growth = 1.0001 ** 2 * 1.0003 ** 2
        self.assertEqual(out["days"], 4)
        self.assertAlmostEqual(out["compounded_return"], growth - 1, places=12)
        self.assertAlmostEqual(out["annual_rate"], growth ** (365.25 / 4) - 1, places=12)
        self.assertEqual(out["share_days_yield_above_cagr"], 0.5)
        self.assertAlmostEqual(out["by_year"]["2023"]["cash"], 1.0001 ** 2 - 1, places=12)
        self.assertAlmostEqual(out["by_year"]["2023"]["strategy"], 0.02)  # 100 to 102 on 1 January
        self.assertAlmostEqual(out["by_year"]["2024"]["strategy"], 0.02)  # 102 to 104.04


class Stress(unittest.TestCase):
    def test_fee_repricing_and_break_even(self):
        out = fee_scenarios([{"t": 1, "notional": 100000.0}, {"t": 2, "notional": 50000.0}], 1000.0, 2500.0, rates=(0.01, 0.02))
        self.assertAlmostEqual(out["breakeven_rate"], 0.01)  # 1500 over 150000
        self.assertAlmostEqual(out["scenarios"][0]["gap_02_minus_01"], 0.0)
        self.assertAlmostEqual(out["scenarios"][1]["net_02"], -500.0)

    def test_reverse_stress_jump_leaves_the_wallet_at_maintenance(self):
        j = stress.jump(10000.0, 50000.0)
        self.assertAlmostEqual(j, 0.1952191, places=7)  # 9800 / 50200
        self.assertAlmostEqual(10000.0 - 50000.0 * j, 0.004 * 50000.0 * (1 + j), places=8)

    def test_depeg_identities(self):
        # equity 1000, spot 600, short 500 entered at 450
        d = stress.depeg(1000.0, 600.0, 500.0, 450.0)
        self.assertAlmostEqual(d["unchanged"]["total"], -0.05 * 1000)
        self.assertAlmostEqual(d["adjusting"]["total"], -0.05 * (1000 - 600 + 500))
        self.assertAlmostEqual(d["wallets_only"], -0.05 * 400)
        self.assertEqual(d["adjusting"]["spot_coins"], 0.0)

    def test_default_break_even(self):
        custody = {"haircut_bps_per_year_at_identical_notional": 45.0, "segregated": {"average_notional": 50000.0},
                   "unified": {"average_notional": 100000.0}}
        cagr = iter([{"cagr": 0.04}, {"cagr": 0.07}])
        with mock.patch.object(stress.an, "custody", lambda *a: custody), \
                mock.patch.object(stress.an, "daily_points", lambda run: ([], [])), \
                mock.patch.object(stress.an, "stats_of", lambda *a: next(cagr)):
            run = SimpleNamespace(start_total=100000)
            out = stress.default_probability(run, run, 0.4)["p_star"]
        self.assertAlmostEqual(out["recovery 0%"]["cagr_books_as_run"], 0.05)  # .03 / .6
        self.assertAlmostEqual(out["recovery 20%"]["cagr_books_as_run"], 0.0625)  # .03 / .48
        self.assertAlmostEqual(out["recovery 0%"]["equal_notional_01"], 0.00375)  # .0045 * .5 / .6
        self.assertAlmostEqual(out["recovery 0%"]["equal_notional_03"], 0.0075)


class Missing(unittest.TestCase):
    def test_missing_cash_runs_and_data_get_a_reason(self):
        run = SimpleNamespace(run_id="01-baseline")
        missing = verify.cro_missing([run], [], None)
        self.assertEqual(sorted(missing), ["cash", "price data", "run 02", "run 03"])
        self.assertTrue(all(v.startswith("not computed") for v in missing.values()))
        other = [SimpleNamespace(run_id=f"0{i}-x") for i in (1, 2, 3)]
        gone = verify.cro_missing(other, ["data"], "no/such/DGS3MO.csv")
        self.assertEqual(list(gone), ["cash"])
        self.assertIn("DGS3MO.csv not found", gone["cash"])

    def test_notice_names_failed_and_missing_parts(self):
        ran = {name: {"computed": True} for name in verify.CRO_MODULES}
        self.assertEqual(verify.cro_notice({"not_computed": {}, **ran}), "")
        broken = {**ran, "stress": {"computed": False, "reason": "not computed: KeyError: 'x'"},
                  "factors": {"factors": "not computed"}}
        notice = verify.cro_notice({"not_computed": {"cash": "not computed: no --cash file"}, **broken})
        self.assertTrue(notice.startswith("CRO not computed: cash (not computed: no --cash file)"))
        self.assertIn("stress (not computed: KeyError: 'x')", notice)
        self.assertIn("factors (factor regressions not computed", notice)
        script = (verify.ROOT / "scripts" / "run_all.sh").read_text(encoding="utf-8")
        self.assertIn("grep -o 'CRO not computed.*'", script)
        self.assertIn('ALL CHECKS PASSED: $OUT/verification.md${NOTICE:+ ($NOTICE)}', script)

    def test_without_cash_there_is_no_excess_sharpe(self):
        start = secs("2021-01-01T00:00:00")
        equity = [(start + i * DAY, 100.0 + i + i % 3) for i in range(40)]
        run = SimpleNamespace(run_id="01-x", risk=[{"time": "2021-01-01T00:00:00"}], equity=equity)
        out = factors.analyse({"01": run}, None, None)
        self.assertEqual((out["cash"], out["factors"]), ("not computed", "not computed"))
        self.assertNotIn("sharpe_excess", out["runs"]["01"])
        self.assertEqual(sorted(out["runs"]["01"]["dsr"]), ["rf0_q14", "rf0_q5"])

    def test_a_module_without_run_01_or_with_a_broken_folder_does_not_raise(self):
        self.assertEqual(verify.cro_group(["basel"], [], [], None)["basel"]["reason"], "not computed: run 01 missing")
        with contextlib.redirect_stderr(io.StringIO()):
            out = verify.cro_group(["basel"], ["no/such/run"], [], None)
        self.assertTrue(out["basel"]["reason"].startswith("not computed: FileNotFoundError"))

    def test_dependence_module_without_data(self):
        self.assertEqual(corr.analyse({}, None), {"computed": False, "reason": "not computed: no price data"})


if __name__ == "__main__":
    unittest.main()
