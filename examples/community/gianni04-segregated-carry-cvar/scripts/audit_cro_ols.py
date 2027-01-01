"""Small stdlib linear algebra: OLS with White (HC0, HC1) and Newey-West (Bartlett) covariances, and a Wald test.

Ex-post, read-only diagnostic, designed after the out-of-sample window was seen. Nothing here is tuned.
"""
import math


def inverse(matrix):
    """Gauss-Jordan inverse with partial pivoting; ValueError on a singular matrix."""
    n = len(matrix)
    work = [[float(v) for v in row] + [float(i == j) for j in range(n)] for i, row in enumerate(matrix)]
    scale = max(abs(v) for row in matrix for v in row)
    for col in range(n):
        pivot = max(range(col, n), key=lambda r: abs(work[r][col]))
        if abs(work[pivot][col]) <= 1e-14 * scale:
            raise ValueError("singular matrix")
        work[col], work[pivot] = work[pivot], work[col]
        head = work[col][col]
        work[col] = [v / head for v in work[col]]
        for r in range(n):
            if r != col and work[r][col]:
                factor = work[r][col]
                work[r] = [a - factor * b for a, b in zip(work[r], work[col])]
    return [row[n:] for row in work]


def matmul(a, b):
    return [[sum(x * y for x, y in zip(row, col)) for col in zip(*b)] for row in a]


def ols(y, regressors, lags=0, small_sample=False):
    """y on a constant and the regressors (list of columns). Sandwich covariance with Bartlett weights 1 - l/(L+1).

    lags = 0 is White (HC0). small_sample multiplies the covariance by n/(n-k) (HC1 when lags = 0).
    Returns None when there are not more observations than coefficients or the design is singular.
    """
    n, k = len(y), len(regressors) + 1
    if n <= k:
        return None
    x = [[1.0, *(column[i] for column in regressors)] for i in range(n)]
    xx = [[sum(row[i] * row[j] for row in x) for j in range(k)] for i in range(k)]
    try:
        bread = inverse(xx)
    except ValueError:
        return None
    xy = [sum(row[i] * v for row, v in zip(x, y)) for i in range(k)]
    coef = [sum(bread[i][j] * xy[j] for j in range(k)) for i in range(k)]
    resid = [v - sum(c * a for c, a in zip(coef, row)) for v, row in zip(y, x)]
    scores = [[u * a for a in row] for u, row in zip(resid, x)]
    meat = [[sum(s[i] * s[j] for s in scores) for j in range(k)] for i in range(k)]
    for lag in range(1, min(lags, n - 1) + 1):
        weight = 1 - lag / (lags + 1)
        gamma = [[sum(scores[t][i] * scores[t - lag][j] for t in range(lag, n)) for j in range(k)] for i in range(k)]
        for i in range(k):
            for j in range(k):
                meat[i][j] += weight * (gamma[i][j] + gamma[j][i])
    cov = matmul(matmul(bread, meat), bread)
    if small_sample:
        cov = [[v * n / (n - k) for v in row] for row in cov]
    mean = sum(y) / n
    total = sum((v - mean) ** 2 for v in y)
    se = [math.sqrt(max(cov[i][i], 0.0)) for i in range(k)]
    t_stats = [c / s if s > 0 else None for c, s in zip(coef, se)]
    return {"n": n, "k": k, "coef": coef, "cov": cov, "se": se, "t": t_stats,
            "r2": 1 - sum(u * u for u in resid) / total if total > 0 else None}


def wald_zero(fit, indices):
    """Wald statistic that the listed coefficients are jointly zero (chi-square, len(indices) degrees of freedom)."""
    b = [fit["coef"][i] for i in indices]
    v = inverse([[fit["cov"][i][j] for j in indices] for i in indices])
    return sum(b[i] * v[i][j] * b[j] for i in range(len(b)) for j in range(len(b)))
