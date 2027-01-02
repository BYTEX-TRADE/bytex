namespace Sireadell.PokerRegret;

/// <summary>
/// The two limits that can overrule the signal: a coin whose stop was hit is not bought for a few daily closes, and an
/// account that has fallen too far from its best daily close goes to cash for a while. Neither touches the regret book.
/// </summary>
public sealed class SafetyRule
{
    private readonly int _coolOffDays;
    private readonly decimal _brakeDrawdown;
    private readonly int _brakeDays;
    private readonly int[] _coolOff = new int[DayClock.Coins];
    private readonly bool[] _blocked = new bool[DayClock.Coins];
    private decimal _best;
    private int _brakeLeft;

    public SafetyRule(int coolOffDays, decimal brakeDrawdown, int brakeDays)
    {
        _coolOffDays = coolOffDays;
        _brakeDrawdown = brakeDrawdown;
        _brakeDays = brakeDays;
    }

    /// <summary>True from the day end at which the brake went on until the one that lifts it.</summary>
    public bool Braked => _brakeLeft > 0;

    /// <summary>The highest daily close of equity, counted again from the end of the last brake.</summary>
    public decimal Best => _best;

    /// <summary>True when the coin may not be held after the last day end, because of its own stop.</summary>
    public bool Blocked(int coin) => _blocked[coin];

    public void StopFilled(int coin) => _coolOff[coin] = _coolOffDays;

    /// <summary>Moves both limits on by one day. Returns true when the brake goes on at this close.</summary>
    public bool EndDay(decimal equity)
    {
        for (int i = 0; i < DayClock.Coins; i++)
        {
            _blocked[i] = _coolOff[i] > 0;
            _coolOff[i] = Math.Max(0, _coolOff[i] - 1);
        }

        if (_brakeLeft > 0)
        {
            _brakeLeft--;
            if (_brakeLeft == 0)
            {
                _best = equity;
            }

            return false;
        }

        _best = Math.Max(_best, equity);
        if (equity > (1m - _brakeDrawdown) * _best)
        {
            return false;
        }

        _brakeLeft = _brakeDays;
        return true;
    }

    public string Save() => string.Join('|', _coolOff[0], _coolOff[1], _blocked[0] ? 1 : 0, _blocked[1] ? 1 : 0, Text.Of(_best), _brakeLeft);

    public void Load(string state)
    {
        ArgumentNullException.ThrowIfNull(state);
        string[] f = state.Split('|');
        _coolOff[0] = (int)Text.Long(f[0]);
        _coolOff[1] = (int)Text.Long(f[1]);
        _blocked[0] = f[2] == "1";
        _blocked[1] = f[3] == "1";
        _best = Text.Decimal(f[4]);
        _brakeLeft = (int)Text.Long(f[5]);
    }
}
