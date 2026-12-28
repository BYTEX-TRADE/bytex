namespace Bytex.Indicators.Tests;

// TRIX(period 3): seven closes of 8 seed all three EMAs at 8; a close of 16
// moves them to 12, 10 and 9, so TRIX = 100 * (9/8 - 1) = 12.5.
public class TrixTests
{
    [Fact]
    public void Hand_computed_value()
    {
        Trix trix = new(3);
        for (int i = 0; i < 7; i++) trix.UpdateRaw(8m);
        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }
    [Fact]
    public void First_input_is_not_initialized_and_reset_clears()
    {
        Trix trix = new(3);
        trix.UpdateRaw(8m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        trix.UpdateRaw(8m);
        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }
    [Fact]
    public void Zero_previous_value_stays_uninitialized()
    {
        Trix trix = new(1);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(5m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }
    [Fact]
    public void Invalid_period_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }
}
