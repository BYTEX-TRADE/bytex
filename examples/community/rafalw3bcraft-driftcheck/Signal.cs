namespace DriftCheck;

internal readonly record struct Signal(decimal Net, decimal Upside, decimal Largest)
{
    public bool Enter(decimal cap) => Net >= 0.003m && Upside >= 0.65m && Largest <= cap;

    public bool Exit(decimal close, decimal averageFill, long barsHeld) =>
        close <= averageFill * 0.994m || barsHeld >= 36 || Upside <= 0.45m;
}

internal sealed class Window
{
    // Recompute from 25 prices so a large return leaves the window in one step.
    private readonly Queue<decimal> _closes = new(25);

    public void Clear() => _closes.Clear();

    public Signal? Push(decimal close)
    {
        if (_closes.Count == 25)
        {
            _closes.Dequeue();
        }

        _closes.Enqueue(close);
        if (_closes.Count < 25)
        {
            return null;
        }

        decimal first = _closes.Peek();
        decimal previous = first;
        decimal total = 0m;
        decimal up = 0m;
        decimal largest = 0m;
        foreach (decimal price in _closes)
        {
            decimal change = (price - previous) / previous;
            decimal square = change * change;
            total += square;
            if (change > 0m)
            {
                up += square;
                largest = Math.Max(largest, square);
            }

            previous = price;
        }

        return new Signal((close - first) / first, total == 0m ? 0m : up / total, up == 0m ? 0m : largest / up);
    }
}
