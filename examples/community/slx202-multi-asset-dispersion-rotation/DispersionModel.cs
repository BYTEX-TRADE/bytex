// SPDX-License-Identifier: Apache-2.0
using Bytex.Indicators;

namespace Slx202.DispersionRotation;

/// <summary>Only complete, contiguous three-market closes enter the model.</summary>
internal sealed class DispersionModel
{
    private readonly DispersionConfig _settings;
    private readonly RollingWindow[] _prices;
    private bool _active;

    internal DispersionModel(DispersionConfig settings)
    {
        _settings = settings;
        int length = Math.Max(settings.MomentumHours, settings.RiskHours) + 1;
        _prices = settings.Markets.Select(_ => new RollingWindow(length)).ToArray();
    }

    internal bool Ready => _prices[0].IsFull;

    internal void Clear()
    {
        _active = false;
        foreach (RollingWindow window in _prices)
        {
            window.Clear();
        }
    }

    internal void Append(decimal[] close)
    {
        for (int i = 0; i < _prices.Length; i++)
        {
            _prices[i].Add(close[i]);
        }
    }

    // Called once at the daily decision, never on an individual symbol's update.
    internal decimal[] Targets()
    {
        int t = _prices[0].Count - 1;
        decimal[] momentum = _prices.Select(p =>
            p[t - _settings.SkipHours] / p[t - _settings.MomentumHours] - 1m).ToArray();
        decimal mean = momentum.Average();
        decimal dispersion = DecimalMath.Sqrt(momentum.Average(r => (r - mean) * (r - mean)));
        _active = _active ? dispersion > _settings.ExitDispersion : dispersion >= _settings.EnterDispersion;

        // Remove the common return and disallow buying a relative winner with negative momentum.
        decimal hurdle = Math.Max(0m, mean);
        decimal[] scores = momentum.Select(r => Math.Max(0m, r - hurdle)).ToArray();
        decimal mass = scores.Sum();
        if (!_active || mass == 0m)
        {
            return new decimal[_prices.Length];
        }

        decimal[] mix = scores.Select(s => s / mass).ToArray();
        // Re-price this candidate basket on each past hour. This includes all
        // cross-covariances and keeps relative weights independent of volatility.
        var basket = new RollingWindow(_settings.RiskHours);
        for (int j = t - _settings.RiskHours + 1; j <= t; j++)
        {
            decimal change = 0m;
            for (int i = 0; i < _prices.Length; i++)
            {
                change += mix[i] * (_prices[i][j] / _prices[i][j - 1] - 1m);
            }

            basket.Add(change);
        }

        decimal volatility = basket.StandardDeviation() * DecimalMath.Sqrt(365m * 24m);
        if (volatility == 0m)
        {
            return new decimal[_prices.Length];
        }

        decimal gross = Math.Min(_settings.AnnualVolatility / volatility,
            Math.Min(_settings.GrossLimit, _settings.NameLimit / mix.Max()));
        return mix.Select(weight => weight * gross).ToArray();
    }
}
