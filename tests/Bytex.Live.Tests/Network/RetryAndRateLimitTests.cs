using System.Diagnostics;
using Bytex.Live.Network;

namespace Bytex.Live.Tests.Network;

// Why: back-off and rate limiting are what keep a node from being banned by a venue; the arithmetic must hold.
public sealed class RetryAndRateLimitTests
{
    [Theory]
    [InlineData(1, 250)]
    [InlineData(2, 500)]
    [InlineData(3, 1000)]
    [InlineData(4, 2000)]
    [InlineData(5, 4000)]
    [InlineData(6, 5000)] // 8000 ms capped at the 5 s default maximum
    [InlineData(12, 5000)]
    public void Default_backoff_doubles_from_250ms_and_is_capped_at_5s_plus_under_100ms_of_jitter(int attempt, int expectedBaseMs)
    {
        RetryPolicy policy = new();

        for (int i = 0; i < 50; i++)
        {
            double delay = policy.DelayFor(attempt).TotalMilliseconds;
            Assert.InRange(delay, expectedBaseMs, expectedBaseMs + 99);
        }
    }

    [Fact]
    public void Custom_backoff_uses_its_own_initial_delay_factor_and_cap()
    {
        RetryPolicy policy = new(MaxAttempts: 10, InitialDelay: TimeSpan.FromMilliseconds(100), BackoffFactor: 3.0, MaxDelay: TimeSpan.FromMilliseconds(1000));

        Assert.InRange(policy.DelayFor(1).TotalMilliseconds, 100, 199);
        Assert.InRange(policy.DelayFor(2).TotalMilliseconds, 300, 399);
        Assert.InRange(policy.DelayFor(3).TotalMilliseconds, 900, 999);
        Assert.InRange(policy.DelayFor(4).TotalMilliseconds, 1000, 1099);
    }

    [Fact]
    public void The_None_policy_makes_a_single_attempt()
    {
        Assert.Equal(1, RetryPolicy.None.MaxAttempts);
    }

    [Fact]
    public async Task Requests_within_capacity_pass_immediately_and_the_next_one_waits_for_the_window_to_roll()
    {
        TimeSpan window = TimeSpan.FromMilliseconds(400);
        RateLimiter limiter = new(3, window);
        Stopwatch watch = Stopwatch.StartNew();

        await limiter.WaitAsync();
        await limiter.WaitAsync();
        await limiter.WaitAsync();
        TimeSpan afterBurst = watch.Elapsed;
        await limiter.WaitAsync();
        TimeSpan afterThrottled = watch.Elapsed;

        Assert.True(afterBurst < window, $"burst of 3 took {afterBurst.TotalMilliseconds} ms");
        Assert.True(afterThrottled >= window - TimeSpan.FromMilliseconds(50), $"4th request passed after only {afterThrottled.TotalMilliseconds} ms");
    }

    [Fact]
    public async Task A_weighted_request_consumes_that_many_slots()
    {
        TimeSpan window = TimeSpan.FromMilliseconds(400);
        RateLimiter limiter = new(10, window);
        Stopwatch watch = Stopwatch.StartNew();

        await limiter.WaitAsync(weight: 8);
        await limiter.WaitAsync(weight: 2);
        TimeSpan withinBudget = watch.Elapsed;
        await limiter.WaitAsync(weight: 1);
        TimeSpan overBudget = watch.Elapsed;

        Assert.True(withinBudget < window, $"weights 8 + 2 took {withinBudget.TotalMilliseconds} ms");
        Assert.True(overBudget >= window - TimeSpan.FromMilliseconds(50), $"11th unit passed after only {overBudget.TotalMilliseconds} ms");
    }

    [Fact]
    public async Task Cancelling_a_throttled_wait_throws_and_leaves_the_limiter_usable()
    {
        RateLimiter limiter = new(1, TimeSpan.FromMilliseconds(300));
        await limiter.WaitAsync();
        using CancellationTokenSource cts = new();

        Task throttled = limiter.WaitAsync(ct: cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => throttled.WaitAsync(TimeSpan.FromSeconds(15)));

        await limiter.WaitAsync().WaitAsync(TimeSpan.FromSeconds(15)); // would hang forever if the cancelled waiter kept the gate
    }

    [Fact]
    public void A_limiter_needs_a_positive_capacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RateLimiter(0, TimeSpan.FromSeconds(1)));
    }

    // A venue that refuses a request with 429 says in Retry-After when it will listen again (RFC 9110 10.2.3).
    // Retrying on this policy's own schedule instead arrives inside the window the venue just closed, is refused
    // again, and each refusal counts towards the ban the venue is keeping. The venue's number is therefore a floor.
    [Fact]
    public void The_policy_delay_stands_when_the_venue_asked_for_nothing()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), RetryPolicy.WaitBeforeRetry(TimeSpan.FromMilliseconds(250), null));
    }

    [Fact]
    public void The_venues_own_wait_wins_when_it_is_longer()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), RetryPolicy.WaitBeforeRetry(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void A_longer_policy_wait_is_not_shortened_by_the_venue()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), RetryPolicy.WaitBeforeRetry(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void A_venue_wait_of_zero_leaves_the_policy_delay_alone()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(250), RetryPolicy.WaitBeforeRetry(TimeSpan.FromMilliseconds(250), TimeSpan.Zero));
    }


    [Fact]
    public void A_Retry_After_in_seconds_is_the_wait_the_venue_asked_for()
    {
        System.Net.Http.Headers.RetryConditionHeaderValue header = new(TimeSpan.FromSeconds(30));

        Assert.Equal(TimeSpan.FromSeconds(30), RetryPolicy.WaitFromRetryAfter(header, DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void A_Retry_After_as_an_HTTP_date_is_the_time_left_until_it()
    {
        // RFC 9110 allows the date form; the wait is the distance to that instant, not a fixed backoff.
        DateTimeOffset now = new(2026, 12, 18, 21, 0, 0, TimeSpan.Zero);
        System.Net.Http.Headers.RetryConditionHeaderValue header = new(now.AddSeconds(45));

        Assert.Equal(TimeSpan.FromSeconds(45), RetryPolicy.WaitFromRetryAfter(header, now));
    }

    [Fact]
    public void A_Retry_After_that_has_already_passed_asks_for_no_wait()
    {
        DateTimeOffset now = new(2026, 12, 18, 21, 0, 0, TimeSpan.Zero);
        System.Net.Http.Headers.RetryConditionHeaderValue header = new(now.AddSeconds(-5));

        Assert.Null(RetryPolicy.WaitFromRetryAfter(header, now));
    }

    [Fact]
    public void A_response_with_no_Retry_After_asks_for_no_wait()
    {
        Assert.Null(RetryPolicy.WaitFromRetryAfter(null, DateTimeOffset.UnixEpoch));
    }
}
