using System.Globalization;

namespace Sireadell.ThreeTimesHindsight;

/// <summary>What decides if a coin's hedged pair is on. Everything else is the same in all five.</summary>
public enum SwitchRule
{
    /// <summary>The submitted rule: on when the bucket is full, off when it is empty.</summary>
    Bucket,

    /// <summary>Control 1: on when the last 28 days of funding would repay a round trip, off when they add up to less than nothing.</summary>
    Forecast,

    /// <summary>Control 2: on from the first hour, for good.</summary>
    AlwaysOn,

    /// <summary>Control 3: on after a payment that shorts received, off after one they made.</summary>
    Sign,

    /// <summary>Control 4: the coin alone, with no hedge, from the first hour. Buy and hold at the same size.</summary>
    CoinOnly,
}

/// <summary>
/// One coin's switch and its running cost, in shares of the position. No engine in here: funding payments go in, on or
/// off comes out.
/// </summary>
/// <remarks>
/// A cost is a fee for switching, a payment missed while off, or a payment made while on. The bucket takes in what the
/// pair would have been paid and gives back what it would have paid. It holds one round trip of fees and no more.
/// </remarks>
public sealed class SwitchBook
{
    /// <summary>How far back <see cref="SwitchRule.Forecast"/> looks: 28 days.</summary>
    public const long Window = 28L * 86_400_000_000_000L;

    private readonly SwitchRule _rule;
    private readonly decimal _fee;
    private readonly decimal _half;
    private readonly Queue<(long At, decimal Rate)> _past = new();
    private decimal _sum;
    private long _first = -1;

    /// <param name="rule">What decides.</param>
    /// <param name="fee">The cost of one switch, both legs, as a share of the position.</param>
    /// <param name="scale">Size of the bucket in round trips. 1 is the submitted rule and the only one the proof covers.</param>
    public SwitchBook(SwitchRule rule, decimal fee, decimal scale = 1m)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fee);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        _rule = rule;
        _fee = fee;
        _half = fee * scale;
        Level = -_half;
        if (rule is SwitchRule.AlwaysOn or SwitchRule.CoinOnly)
        {
            On = true;
            Cost = fee;
            Switches = 1;
        }
    }

    public bool On { get; private set; }

    /// <summary>The bucket: minus one switch when empty, plus one switch when full.</summary>
    public decimal Level { get; private set; }

    public decimal Cost { get; private set; }

    /// <summary>The parts of payments that did not fit when they filled or emptied the bucket.</summary>
    public decimal Spill { get; private set; }

    public int Switches { get; private set; }

    /// <summary>Takes one funding payment. Returns true when it turned the pair on or off.</summary>
    public bool Add(long at, decimal rate)
    {
        Cost += On ? Math.Max(-rate, 0m) : Math.Max(rate, 0m);
        bool next = _rule switch
        {
            SwitchRule.Bucket => Pour(rate),
            SwitchRule.Forecast => LookBack(at, rate),
            SwitchRule.Sign => rate == 0m ? On : rate > 0m,
            _ => true,
        };
        if (next == On)
        {
            return false;
        }

        On = next;
        Cost += _fee;
        Switches++;
        return true;
    }

    private bool Pour(decimal rate)
    {
        decimal raw = Level + rate;
        Level = Math.Clamp(raw, -_half, _half);
        if (!On && Level == _half)
        {
            Spill += raw - _half;
            return true;
        }

        if (On && Level == -_half)
        {
            Spill += -_half - raw;
            return false;
        }

        return On;
    }

    private bool LookBack(long at, decimal rate)
    {
        if (_first < 0)
        {
            _first = at;
        }

        _past.Enqueue((at, rate));
        _sum += rate;
        while (_past.Peek().At <= at - Window)
        {
            _sum -= _past.Dequeue().Rate;
        }

        // The first 28 days only fill the window. A minute is allowed because payments are stamped a few milliseconds late.
        return at - _first >= Window - 60_000_000_000L && (On ? _sum >= 0m : _sum > 2m * _fee);
    }

    public string Save() => string.Join('|',
        On ? "1" : "0", Text(Level), Text(Cost), Text(Spill), Switches.ToString(CultureInfo.InvariantCulture),
        _first.ToString(CultureInfo.InvariantCulture),
        string.Join(',', _past.Select(p => $"{p.At.ToString(CultureInfo.InvariantCulture)}:{Text(p.Rate)}")));

    public void Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] f = text.Split('|');
        On = f[0] == "1";
        Level = Number(f[1]);
        Cost = Number(f[2]);
        Spill = Number(f[3]);
        Switches = int.Parse(f[4], CultureInfo.InvariantCulture);
        _first = long.Parse(f[5], CultureInfo.InvariantCulture);
        _past.Clear();
        _sum = 0m;
        foreach (string item in f[6].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair = item.Split(':');
            _past.Enqueue((long.Parse(pair[0], CultureInfo.InvariantCulture), Number(pair[1])));
            _sum += Number(pair[1]);
        }
    }

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
