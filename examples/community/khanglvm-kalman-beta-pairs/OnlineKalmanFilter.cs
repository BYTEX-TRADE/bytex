namespace Khanglvm.KalmanBetaPairs;

/// <summary>
/// Two-state online Kalman filter for the log-price relationship
/// <c>ln(y_t) = alpha_t + beta_t * ln(x_t) + eps_t</c>.
/// Predictions and standardized innovations are computed strictly prior to updating the state
/// with bar <c>t</c>, and covariance updates use the symmetric Joseph form.
/// </summary>
public sealed class OnlineKalmanFilter
{
    private readonly double _qAlpha;
    private readonly double _qBeta;
    private readonly double _r;

    private double _alpha;
    private double _beta;
    private double _p00;
    private double _p01;
    private double _p11;
    private int _observations;

    public OnlineKalmanFilter(
        double processNoiseAlpha,
        double processNoiseBeta,
        double measurementNoise,
        double initialBeta = 1.0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(processNoiseAlpha, 0.0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(processNoiseBeta, 0.0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(measurementNoise, 0.0);

        _qAlpha = processNoiseAlpha;
        _qBeta = processNoiseBeta;
        _r = measurementNoise;
        _beta = initialBeta;
        _p00 = 1.0;
        _p01 = 0.0;
        _p11 = 1.0;
    }

    public int Observations => _observations;

    public double Alpha => _alpha;

    public double Beta => _beta;

    public KalmanStep Update(decimal dependentPrice, decimal hedgePrice)
    {
        if (dependentPrice <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(dependentPrice), "Dependent price must be positive.");
        }

        if (hedgePrice <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(hedgePrice), "Hedge price must be positive.");
        }

        double y = Math.Log((double)dependentPrice);
        double x = Math.Log((double)hedgePrice);

        if (_observations == 0)
        {
            // Seed intercept on the first synchronized pair so the filter starts near the observed spread.
            _alpha = y - (_beta * x);
            _observations = 1;
            return new KalmanStep(0.0, Math.Sqrt(_r), 0.0, _alpha, _beta);
        }

        // Prior covariance: P_{t|t-1} = P_{t-1|t-1} + Q
        double p00 = _p00 + _qAlpha;
        double p01 = _p01;
        double p11 = _p11 + _qBeta;

        // Prior prediction error (one-step-ahead innovation, zero look-ahead)
        double predictedY = _alpha + (_beta * x);
        double innovation = y - predictedY;

        // Innovation variance: S = h^T P h + R, where h = [1, x]^T
        double ph0 = p00 + (p01 * x);
        double ph1 = p01 + (p11 * x);
        double s = ph0 + (x * ph1) + _r;
        double std = Math.Sqrt(Math.Max(s, 1e-18));
        double zScore = innovation / std;

        double priorAlpha = _alpha;
        double priorBeta = _beta;

        // Kalman gain: K = P h / S
        double k0 = ph0 / s;
        double k1 = ph1 / s;

        // Posterior state update
        _alpha = priorAlpha + (k0 * innovation);
        _beta = priorBeta + (k1 * innovation);

        // Joseph-form symmetric posterior covariance:
        // P_post = (I - K h^T) P (I - K h^T)^T + K R K^T
        double a00 = 1.0 - k0;
        double a01 = -k0 * x;
        double a10 = -k1;
        double a11 = 1.0 - (k1 * x);

        double m00 = (a00 * p00) + (a01 * p01);
        double m01 = (a00 * p01) + (a01 * p11);
        double m10 = (a10 * p00) + (a11 * p01);
        double m11 = (a10 * p01) + (a11 * p11);

        double next00 = (m00 * a00) + (m01 * a01) + (k0 * k0 * _r);
        double next01 = (m00 * a10) + (m01 * a11) + (k0 * k1 * _r);
        double next10 = (m10 * a00) + (m11 * a01) + (k1 * k0 * _r);
        double next11 = (m10 * a10) + (m11 * a11) + (k1 * k1 * _r);

        _p00 = Math.Max(next00, 1e-18);
        _p01 = 0.5 * (next01 + next10);
        _p11 = Math.Max(next11, 1e-18);
        _observations++;

        return new KalmanStep(innovation, std, zScore, priorAlpha, priorBeta);
    }
}

public readonly record struct KalmanStep(
    double Innovation,
    double InnovationStd,
    double ZScore,
    double PriorAlpha,
    double PriorBeta);
