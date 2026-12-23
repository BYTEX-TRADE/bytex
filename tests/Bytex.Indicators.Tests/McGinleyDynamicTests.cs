namespace Bytex.Indicators.Tests;

// McGinley Dynamic: seeded with the SMA of the first Period values, then
// MD_t = MD_{t-1} + (P_t - MD_{t-1}) / (N x (P_t / MD_{t-1})^4).
public class McGinleyDynamicTests
{
    [Fact]
    public void It_seeds_with_the_simple_moving_average()
    {
        McGinleyDynamic md = new(3);

        md.UpdateRaw(10m);
        md.UpdateRaw(20m);
        Assert.False(md.IsInitialized);

        md.UpdateRaw(30m);
        Assert.True(md.IsInitialized);
        Assert.Equal(20m, md.Value);
    }

    [Fact]
    public void It_applies_the_mcginley_recurrence_after_seeding()
    {
        McGinleyDynamic md = new(2);

        md.UpdateRaw(10m);
        md.UpdateRaw(12m);
        Assert.Equal(11m, md.Value);

        md.UpdateRaw(13m);
        Assert.Equal(11.5126m, md.Value, 4);

        md.UpdateRaw(11m);
        Assert.Equal(11.2051m, md.Value, 4);
    }

    [Fact]
    public void It_stays_flat_on_a_constant_series()
    {
        McGinleyDynamic md = new(3);

        md.UpdateRaw(5m);
        md.UpdateRaw(5m);
        md.UpdateRaw(5m);
        md.UpdateRaw(5m);

        Assert.Equal(5m, md.Value);
    }

    [Fact]
    public void Its_name_embeds_the_period()
    {
        Assert.Equal("MD(14)", new McGinleyDynamic(14).Name);
    }

    [Fact]
    public void Reset_clears_the_seed_and_value()
    {
        McGinleyDynamic md = new(3);
        md.UpdateRaw(10m);
        md.UpdateRaw(20m);
        md.UpdateRaw(30m);

        md.Reset();
        Assert.False(md.IsInitialized);
        Assert.Equal(0m, md.Value);

        md.UpdateRaw(3m);
        md.UpdateRaw(6m);
        md.UpdateRaw(9m);
        Assert.Equal(6m, md.Value);
    }
}
