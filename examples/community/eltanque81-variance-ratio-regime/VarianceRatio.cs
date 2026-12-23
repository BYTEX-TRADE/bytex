namespace Bytex.Community.VarianceRatioRegime;

/// <summary>
/// A rolling Lo-MacKinlay variance ratio over the last <see cref="Window"/> one-bar returns.
/// </summary>
/// <remarks>
/// <para>
/// If returns are a random walk, the variance of a <see cref="Horizon"/>-bar return is
/// <see cref="Horizon"/> times the variance of a one-bar return, so the ratio is 1. Positive
/// serial correlation (moves that keep going) pushes it above 1; negative serial correlation
/// (moves that snap back) pushes it below 1.
/// </para>
/// <para>
/// The estimator is the bias-corrected, overlapping one from Lo and MacKinlay (1988):
/// <c>mu = sum(r) / n</c>, <c>varA = sum((r - mu)^2) / (n - 1)</c>,
/// <c>varC = sum over every q-bar window of (sum(r) - q*mu)^2 / m</c> with
/// <c>m = q (n - q + 1) (1 - q / n)</c>, and <c>VR = varC / varA</c>. The homoskedastic test
/// statistic is <c>z = (VR - 1) / sqrt(2 (2q - 1)(q - 1) / (3 q n))</c>.
/// </para>
/// <para>
/// Returns are simple returns <c>close / previousClose - 1</c> in <see cref="decimal"/>, so two
/// runs on two operating systems produce the same regime on the same bar. Over one bar the
/// difference from log returns is far below anything the thresholds can see.
/// </para>
/// </remarks>
public sealed class VarianceRatio
{
    private readonly decimal[] _returns;
    private readonly decimal _sqrtPhi;
    private int _count;
    private int _next;
    private decimal _previousClose;
    private bool _hasPreviousClose;

    public VarianceRatio(int window, int horizon)
    {
        if (horizon < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(horizon), horizon, "The horizon must be at least 2 bars.");
        }

        if (window < 2 * horizon)
        {
            throw new ArgumentOutOfRangeException(nameof(window), window, "The window must hold at least two horizons.");
        }

        Window = window;
        Horizon = horizon;
        _returns = new decimal[window];

        // phi is a constant of the configuration; Math.Sqrt is correctly rounded under IEEE 754,
        // so this is the same value on every platform.
        decimal phi = 2m * ((2m * horizon) - 1m) * (horizon - 1m) / (3m * horizon * window);
        _sqrtPhi = (decimal)Math.Sqrt((double)phi);
    }

    /// <summary>Number of one-bar returns in the sample (n).</summary>
    public int Window { get; }

    /// <summary>Length of the aggregated return in bars (q).</summary>
    public int Horizon { get; }

    /// <summary>True once <see cref="Window"/> returns have been seen.</summary>
    public bool IsReady => _count == Window;

    /// <summary>The variance ratio; 1 for a random walk. 1 until ready or when the sample has no variance.</summary>
    public decimal Ratio { get; private set; } = 1m;

    /// <summary>The homoskedastic z statistic of <see cref="Ratio"/>; 0 until ready.</summary>
    public decimal ZScore { get; private set; }

    /// <summary>Sum of the last <see cref="Horizon"/> one-bar returns: the direction of the recent move.</summary>
    public decimal RecentMove { get; private set; }

    /// <summary>Feeds the next close. The first close only anchors the first return.</summary>
    public void Update(decimal close)
    {
        if (close <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(close), close, "A close must be positive.");
        }

        if (!_hasPreviousClose)
        {
            _previousClose = close;
            _hasPreviousClose = true;
            return;
        }

        decimal r = (close / _previousClose) - 1m;
        _previousClose = close;

        _returns[_next] = r;
        _next = (_next + 1) % Window;
        if (_count < Window)
        {
            _count++;
        }

        if (IsReady)
        {
            Recompute();
        }
    }

    public void Reset()
    {
        Array.Clear(_returns);
        _count = 0;
        _next = 0;
        _hasPreviousClose = false;
        _previousClose = 0m;
        Ratio = 1m;
        ZScore = 0m;
        RecentMove = 0m;
    }

    private decimal At(int i) => _returns[(_next + i) % Window]; // i = 0 is the oldest return

    private void Recompute()
    {
        int n = Window;
        int q = Horizon;

        decimal sum = 0m;
        for (int i = 0; i < n; i++)
        {
            sum += At(i);
        }

        decimal mu = sum / n;

        decimal sumSq = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal d = At(i) - mu;
            sumSq += d * d;
        }

        decimal varA = sumSq / (n - 1);

        // Rolling q-bar sums over every overlapping window.
        decimal window = 0m;
        for (int i = 0; i < q; i++)
        {
            window += At(i);
        }

        decimal qMu = q * mu;
        decimal sumSqQ = 0m;
        for (int end = q - 1; end < n; end++)
        {
            if (end >= q)
            {
                window += At(end) - At(end - q);
            }

            decimal d = window - qMu;
            sumSqQ += d * d;
        }

        decimal m = q * (n - q + 1m) * (1m - ((decimal)q / n));
        decimal varC = sumSqQ / m;

        RecentMove = window; // the last q-bar sum
        if (varA <= 0m)
        {
            Ratio = 1m;
            ZScore = 0m;
            return;
        }

        Ratio = varC / varA;
        ZScore = (Ratio - 1m) / _sqrtPhi;
    }
}
