using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class FundingWindowTests
{
    [Fact]
    public void SquareRootsRetainDecimalResolution()
    {
        Assert.Equal(0m, FundingWindow.SquareRoot(0m));
        Assert.Equal(1m, FundingWindow.SquareRoot(1m));
        Assert.Equal(0.00000000000001m, FundingWindow.SquareRoot(0.0000000000000000000000000001m));
        Assert.Equal(12345678901234m, FundingWindow.SquareRoot(12345678901234m * 12345678901234m));
        Assert.Equal(1.4142135623730950488016887242m, FundingWindow.SquareRoot(2m));
        Assert.Throws<ArgumentOutOfRangeException>(() => FundingWindow.SquareRoot(-1m));
    }

    [Fact]
    public void ScoreUsesPreviousPopulationAndEvictsTheOldestRate()
    {
        var history = new FundingWindow(2);
        Assert.Null(history.Update(-0.0001m));
        Assert.Null(history.Update(0.0001m));
        // Previous mean 0, population SD 0.0001. Including the new rate would shrink this shock.
        Assert.Equal(3m, history.Update(0.0003m));
        Assert.Equal(-2m, history.Update(0m)); // mean 0.0002, SD 0.0001
        Assert.Equal(0m, history.Update(0.00015m));
        Assert.Equal(2, history.Count);
        history.Reset();
        Assert.Equal(0, history.Count);
        Assert.Null(history.Update(0.00015m));
    }

    [Fact]
    public void FlatHistoryIsUnscorableAndOneUnitOfDispersionIsEnough()
    {
        var history = new FundingWindow(2);
        Assert.Null(history.Update(0.0001m));
        Assert.Null(history.Update(0.0001m));
        Assert.Null(history.Update(0.00010001m));
        Assert.Equal(-3m, history.Update(0.00009999m));
        Assert.Equal(1m, history.Update(0.00010001m));
    }

    [Fact]
    public void InvalidInputDoesNotEvictHistory()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FundingWindow(1));
        var history = new FundingWindow(2);
        history.Update(0m);
        history.Update(0.000002m);
        Assert.Throws<ArgumentOutOfRangeException>(() => history.Update(-1.01m));
        Assert.Equal(4m, history.Update(0.000005m));
    }

    [Fact]
    public void RollingScoresAgreeWithIndependentRawMomentIdentity()
    {
        const int count = 42;
        var history = new FundingWindow(count);
        // Integer observations in exchange units. Check z squared without using a second square root.
        int[] rates = [.. Enumerable.Range(0, 500).Select(i => (i * 137 + i * i) % 19001 - 9500)];
        for (int i = 0; i < rates.Length; i++)
        {
            decimal? actual = history.Update(rates[i] / 100_000_000m);
            if (i < count)
            {
                Assert.Null(actual);
                continue;
            }

            int[] previous = rates[(i - count)..i];
            decimal sum = previous.Sum();
            decimal delta = count * rates[i] - sum;
            decimal expectedSquared = delta * delta / (count * previous.Sum(x => (decimal)x * x) - sum * sum);
            decimal z = Assert.IsType<decimal>(actual);
            Assert.Equal(Math.Sign(delta), Math.Sign(z));
            Assert.InRange(Math.Abs(z * z - expectedSquared), 0m, 0.0000000000000000000000001m);
        }
    }
}
