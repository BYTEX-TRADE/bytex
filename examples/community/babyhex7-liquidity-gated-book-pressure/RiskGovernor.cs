namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>
/// Decides whether a new entry is allowed. It knows nothing about markets: only the session's starting equity, the
/// results of closed trades and the time. Pure, so its rules can be tested on their own.
/// </summary>
public sealed class RiskGovernor
{
    private readonly decimal _sessionLossLimit;
    private readonly int _lossStreakForCooldown;
    private readonly TimeSpan _cooldown;
    private decimal _sessionStartEquity;
    private decimal _sessionRealized;
    private int _lossStreak;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;

    public RiskGovernor(decimal sessionLossLimit, int lossStreakForCooldown, TimeSpan cooldown)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sessionLossLimit);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lossStreakForCooldown);
        _sessionLossLimit = sessionLossLimit;
        _lossStreakForCooldown = lossStreakForCooldown;
        _cooldown = cooldown;
    }

    /// <summary>True once the session's realized loss reached the limit; stays true until the next session.</summary>
    public bool SessionHalted { get; private set; }

    public int LossStreak => _lossStreak;

    public void StartSession(decimal equity)
    {
        _sessionStartEquity = equity;
        _sessionRealized = 0m;
        _lossStreak = 0;
        _cooldownUntil = DateTimeOffset.MinValue;
        SessionHalted = false;
    }

    /// <summary>Records a closed trade's net result (after fees) at <paramref name="time"/>.</summary>
    public void RecordTrade(decimal netPnl, DateTimeOffset time)
    {
        _sessionRealized += netPnl;
        _lossStreak = netPnl < 0m ? _lossStreak + 1 : 0;
        if (_lossStreak >= _lossStreakForCooldown)
        {
            _cooldownUntil = time + _cooldown;
            _lossStreak = 0;
        }

        if (_sessionStartEquity > 0m && -_sessionRealized >= _sessionLossLimit * _sessionStartEquity)
        {
            SessionHalted = true;
        }
    }

    /// <summary>Why an entry is refused at <paramref name="time"/>, or null when it is allowed.</summary>
    public string? Refusal(DateTimeOffset time)
    {
        if (SessionHalted)
        {
            return "session loss limit reached";
        }

        return time < _cooldownUntil ? "cooling down after a losing streak" : null;
    }
}
