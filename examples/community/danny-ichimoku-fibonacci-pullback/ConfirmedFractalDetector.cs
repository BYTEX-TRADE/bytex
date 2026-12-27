using Bytex.Core.Model.Data;

namespace Bytex.Community.IFP;

public enum FractalKind { High, Low }

public readonly record struct ConfirmedFractal(FractalKind Kind, int CandleIndex, decimal Price, int ConfirmedAtIndex);

/// <summary>Confirms five-left/five-right fractals only when the sixth (confirmation) bar is complete.</summary>
public sealed class ConfirmedFractalDetector
{
    private readonly List<Bar> _bars = [];
    public int Count => _bars.Count;

    /// <summary>Consumes one completed bar. Revision bars are ignored; callers must feed only final bars.</summary>
    public IReadOnlyList<ConfirmedFractal> Add(Bar bar)
    {
        if (bar.IsRevision) return [];
        _bars.Add(bar);
        int index = _bars.Count - 1;
        if (index < 10) return [];
        int pivot = index - 5;
        bool high = true, low = true;
        for (int i = pivot - 5; i <= pivot + 5; i++)
        {
            if (i == pivot) continue;
            // Ties select the earliest candle in the 11-bar window.
            if (i < pivot ? _bars[i].High.Value >= _bars[pivot].High.Value : _bars[i].High.Value > _bars[pivot].High.Value) high = false;
            if (i < pivot ? _bars[i].Low.Value <= _bars[pivot].Low.Value : _bars[i].Low.Value < _bars[pivot].Low.Value) low = false;
        }
        List<ConfirmedFractal> result = [];
        if (high) result.Add(new(FractalKind.High, pivot, _bars[pivot].High.Value, index));
        if (low) result.Add(new(FractalKind.Low, pivot, _bars[pivot].Low.Value, index));
        return result;
    }
}
