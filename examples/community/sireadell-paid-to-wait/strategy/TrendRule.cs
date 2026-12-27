using System.Globalization;

namespace Sireadell.PaidToWait;

/// <summary>In while the daily close is above the average of the last N daily closes, out otherwise.</summary>
public sealed class TrendRule
{
    private readonly int _days;
    private readonly int _lag;
    private readonly Queue<decimal> _closes = new();
    private readonly Queue<bool> _answers = new();

    /// <param name="days">Days in the average, today's close included.</param>
    /// <param name="lag">Give the answer of this many days ago. 0 is the rule.</param>
    public TrendRule(int days, int lag = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 2);
        ArgumentOutOfRangeException.ThrowIfNegative(lag);
        (_days, _lag) = (days, lag);
    }

    /// <summary>True in, false out, null until there are enough closes.</summary>
    public bool? In => _answers.Count == _lag + 1 ? _answers.Peek() : null;

    public void Add(decimal close)
    {
        _closes.Enqueue(close);
        if (_closes.Count > _days)
        {
            _closes.Dequeue();
        }

        if (_closes.Count == _days)
        {
            _answers.Enqueue(close * _days > _closes.Sum());
            if (_answers.Count > _lag + 1)
            {
                _answers.Dequeue();
            }
        }
    }

    public string Save() => string.Join(',', _closes.Select(c => c.ToString(CultureInfo.InvariantCulture))) + "/" + string.Concat(_answers.Select(a => a ? '1' : '0'));

    public void Load(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] parts = text.Split('/');
        _closes.Clear();
        _answers.Clear();
        foreach (string close in parts[0].Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            _closes.Enqueue(decimal.Parse(close, NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        foreach (char answer in parts[1])
        {
            _answers.Enqueue(answer == '1');
        }
    }
}
