using Bytex.Adapters.Okx;

namespace Bytex.Adapters.Tests.Okx;

public sealed class OkxRateLimitBackoffTests
{
    [Fact]
    public void TooManyRequestsBackoff_matches_non_zero_RequestWindow()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), OkxVenue.RequestWindow);
        Assert.Equal(OkxVenue.RequestWindow, OkxVenue.TooManyRequestsBackoff);
        Assert.True(OkxVenue.TooManyRequestsBackoff > TimeSpan.Zero);
    }
}
