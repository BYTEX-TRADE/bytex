"""Statistics of the audit: VaR coverage tests, performance ratios, Deflated Sharpe Ratio. Floats are enough here.

chi-square p-values in closed form: 1 degree of freedom erfc(sqrt(x/2)), 2 degrees of freedom exp(-x/2).
"""
import math
from statistics import NormalDist

EULER_GAMMA = 0.5772156649015329


def _term(count, probability):
    """count * ln(probability) with 0 * ln 0 = 0."""
    return count * math.log(probability) if count else 0.0


def chi2_sf(x, df):
    x = max(x, 0.0)
    if df == 1:
        return math.erfc(math.sqrt(x / 2))
    if df == 2:
        return math.exp(-x / 2)
    raise ValueError("df must be 1 or 2")


def kupiec(n, x, p):
    """Proportion-of-failures test: x exceedances in n days against probability p. None when n is 0."""
    if n == 0:
        return None
    rate = x / n
    lr = -2 * (_term(n - x, 1 - p) + _term(x, p) - _term(n - x, 1 - rate) - _term(x, rate))
    lr = max(lr, 0.0)
    return {"n": n, "exceedances": x, "expected": n * p, "lr": lr, "p": chi2_sf(lr, 1)}


def transitions(flags):
    """Transition counts over a calendar-ordered list of True/False/None (None = day excluded or missing).

    Only two adjacent included days form a transition; gaps are never bridged.
    """
    counts = [[0, 0], [0, 0]]
    for previous, current in zip(flags, flags[1:]):
        if previous is not None and current is not None:
            counts[previous][current] += 1
    return counts


def christoffersen(counts):
    """Independence test from the 2x2 transition counts. None when there is no transition at all.

    A state that was never left (e.g. no exceedance at all) contributes nothing: LR_ind = 0, flagged uninformative.
    """
    (n00, n01), (n10, n11) = counts
    total = n00 + n01 + n10 + n11
    if total == 0:
        return None
    p01 = n01 / (n00 + n01) if n00 + n01 else 0.0
    p11 = n11 / (n10 + n11) if n10 + n11 else 0.0
    p = (n01 + n11) / total
    null = _term(n00 + n10, 1 - p) + _term(n01 + n11, p)
    free = _term(n00, 1 - p01) + _term(n01, p01) + _term(n10, 1 - p11) + _term(n11, p11)
    lr = max(-2 * (null - free), 0.0)
    return {"n00": n00, "n01": n01, "n10": n10, "n11": n11, "lr": lr, "p": chi2_sf(lr, 1),
            "informative": bool(n01 + n11) and bool(n10 + n11)}


def coverage(flags, p):
    """Kupiec, Christoffersen independence and conditional coverage of one exceedance series."""
    included = [f for f in flags if f is not None]
    pof = kupiec(len(included), sum(included), p)
    ind = christoffersen(transitions(flags))
    cc = None
    if pof and ind:
        lr = pof["lr"] + ind["lr"]
        cc = {"lr": lr, "p": chi2_sf(lr, 2)}
    return {"pof": pof, "ind": ind, "cc": cc}


def severity(losses, cvars):
    """Mean loss on exceedance days against the mean forecast CVaR of the same days."""
    if not losses:
        return {"days": 0, "mean_loss": None, "mean_cvar": None, "ratio": None}
    loss, cvar = sum(losses) / len(losses), sum(cvars) / len(cvars)
    return {"days": len(losses), "mean_loss": loss, "mean_cvar": cvar, "ratio": loss / cvar if cvar > 0 else None}


def sharpe(returns, periods=1.0):
    """Mean over sample standard deviation (ddof 1), times sqrt(periods)."""
    n = len(returns)
    if n < 2:
        return 0.0
    mean = sum(returns) / n
    var = sum((r - mean) ** 2 for r in returns) / (n - 1)
    return mean / math.sqrt(var) * math.sqrt(periods) if var > 0 else 0.0


def sortino(returns, periods=1.0):
    """Mean over the root mean square of the negative returns (target 0), times sqrt(periods). None without any."""
    if not returns:
        return None
    down = math.sqrt(sum(min(r, 0.0) ** 2 for r in returns) / len(returns))
    return sum(returns) / len(returns) / down * math.sqrt(periods) if down > 0 else None


def max_drawdown(levels):
    peak, worst = levels[0], 0.0
    for v in levels:
        peak = max(peak, v)
        worst = max(worst, (peak - v) / peak)
    return worst


def moments(returns):
    """(skewness, raw kurtosis) with population moments; a normal sample has kurtosis 3."""
    n = len(returns)
    mean = sum(returns) / n
    m2 = sum((r - mean) ** 2 for r in returns) / n
    if m2 == 0:
        return 0.0, 3.0
    m3 = sum((r - mean) ** 3 for r in returns) / n
    m4 = sum((r - mean) ** 4 for r in returns) / n
    return m3 / m2 ** 1.5, m4 / m2 ** 2


def expected_max_sharpe(variance, trials):
    """SR0 of Bailey & Lopez de Prado (2014): expected maximum of `trials` Sharpe ratios of zero true skill."""
    inv = NormalDist().inv_cdf
    return math.sqrt(variance) * ((1 - EULER_GAMMA) * inv(1 - 1 / trials)
                                  + EULER_GAMMA * inv(1 - 1 / (trials * math.e)))


def deflated_sharpe(sr, sr0, observations, skew, kurtosis):
    """Probability that the true Sharpe exceeds SR0. sr and sr0 are PER PERIOD (daily), never annualised."""
    denominator = 1 - skew * sr + (kurtosis - 1) / 4 * sr * sr
    if denominator <= 0 or observations < 2:
        return None
    return NormalDist().cdf((sr - sr0) * math.sqrt(observations - 1) / math.sqrt(denominator))


def dsr_from_ledger(returns, trial_sharpes_annual, annualisation=365):
    """DSR of a daily return series. The ledger's Sharpes are annualised with sqrt(365), so they are divided by it
    before their variance is taken; `returns` stay daily and T is their count."""
    daily = [s / math.sqrt(annualisation) for s in trial_sharpes_annual]
    n = len(daily)
    mean = sum(daily) / n
    variance = sum((s - mean) ** 2 for s in daily) / (n - 1)
    sr, (skew, kurt), sr0 = sharpe(returns), moments(returns), expected_max_sharpe(variance, n)
    return {"trials": n, "observations": len(returns), "sharpe_daily": sr, "sharpe_daily_threshold": sr0,
            "sharpe_annual": sr * math.sqrt(annualisation), "threshold_annual": sr0 * math.sqrt(annualisation),
            "trial_variance_daily": variance, "skew": skew, "kurtosis": kurt,
            "dsr": deflated_sharpe(sr, sr0, len(returns), skew, kurt)}
