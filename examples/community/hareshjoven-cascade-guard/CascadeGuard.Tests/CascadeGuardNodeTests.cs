using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace CascadeGuard.Tests;

public sealed class CascadeGuardNodeTests
{
    private static object? Out(DocumentStrategy strategy, string port) => strategy.LastValues.GetValueOrDefault("guard:" + port);

    private static int Trips(DocumentStrategy strategy) => strategy.Decisions.Count(d => d.Kind == "tripped");

    [Fact]
    public void It_is_not_safe_until_the_window_is_full()
    {
        Assert.Equal(false, Out(new Scenario().Calm(Scenario.Lookback - 1).Run(), "safe"));
        Assert.Equal(true, Out(new Scenario().Calm(Scenario.Lookback).Run(), "safe"));
    }

    [Fact]
    public void A_calm_market_raises_no_warning()
    {
        DocumentStrategy strategy = new Scenario().Calm(40).Run();

        Assert.Equal(0m, Out(strategy, "signals"));
        Assert.Equal(1m, Out(strategy, "volRatio"));
        Assert.Equal(0, Trips(strategy));
    }

    [Fact]
    public void A_fast_fall_through_the_range_trips_it_once_and_closes_the_position()
    {
        DocumentStrategy strategy = new Scenario().Calm(20).Move(-20m).Move(-20m).Run();

        Assert.Equal(false, Out(strategy, "safe"));
        Assert.Equal(2m, Out(strategy, "signals"));
        Assert.Equal(true, Out(strategy, "rangeBreak"));
        Assert.Equal(1, Trips(strategy));
        Assert.Contains(strategy.Decisions, d => d.NodeId == "buy" && d.Kind == "order");
        Assert.Contains(strategy.Decisions, d => d.NodeId == "bail");
    }

    [Fact]
    public void The_volatility_ratio_is_the_recent_true_range_over_the_rest_of_the_window()
    {
        DocumentStrategy strategy = new Scenario().Calm(20).Swing(5m).Swing(5m).Run();

        Assert.Equal(5m, Out(strategy, "volRatio"));
        Assert.Equal(1m, Out(strategy, "signals"));
    }

    [Fact]
    public void One_warning_is_not_enough_by_default()
    {
        DocumentStrategy slowBreak = new Scenario().Calm(20).Move(-2.5m).Run();
        DocumentStrategy wildInsideTheRange = new Scenario().Calm(20).Swing(20m).Run();

        Assert.Equal(true, Out(slowBreak, "rangeBreak"));
        Assert.Equal(1m, Out(slowBreak, "signals"));
        Assert.Equal(1m, Out(wildInsideTheRange, "signals"));
        Assert.Equal(0, Trips(slowBreak) + Trips(wildInsideTheRange));
    }

    [Fact]
    public void Closing_exactly_at_the_prior_low_is_not_a_break()
    {
        Assert.Equal(false, Out(new Scenario().Calm(20).Move(-1m).Run(), "rangeBreak"));
        Assert.Equal(true, Out(new Scenario().Calm(20).Move(-1.01m).Run(), "rangeBreak"));
    }

    [Fact]
    public void It_releases_after_the_quiet_bars_and_not_before()
    {
        Assert.Equal(false, Out(new Scenario().Calm(20).Move(-20m).Calm(4).Run(), "safe"));
        Assert.Equal(true, Out(new Scenario().Calm(20).Move(-20m).Calm(5).Run(), "safe"));
    }

    [Fact]
    public void Another_warning_while_tripped_restarts_the_quiet_count_without_firing_again()
    {
        Scenario Twice() => new Scenario().Calm(20).Move(-20m).Calm(2).Move(-60m);

        DocumentStrategy still = Twice().Calm(4).Run();
        DocumentStrategy released = Twice().Calm(5).Run();

        Assert.Equal(false, Out(still, "safe"));
        Assert.Equal(1, Trips(still));
        Assert.Equal(true, Out(released, "safe"));
    }

    [Fact]
    public void Protecting_shorts_watches_the_other_side()
    {
        const string shorts = ", \"protect\": \"short\"";

        Assert.Equal(1, Trips(new Scenario { Settings = shorts }.Calm(20).Move(20m).Run()));
        Assert.Equal(0, Trips(new Scenario { Settings = shorts }.Calm(20).Move(-20m).Run()));
        Assert.Equal(0, Trips(new Scenario().Calm(20).Move(20m).Run()));
    }

    [Fact]
    public void Four_warnings_can_never_agree_so_four_switches_it_off()
    {
        DocumentStrategy strategy = new Scenario { Settings = ", \"minSignals\": 4" }.Calm(20).Move(-20m).Move(-20m).Run();

        Assert.Equal(0, Trips(strategy));
        Assert.Equal(true, Out(strategy, "safe"));
    }

    private static Scenario Hourly(Scenario scenario, params decimal[] rates)
    {
        foreach (decimal rate in rates[..^1])
        {
            scenario.Funding(rate).Calm(60);
        }

        return scenario.Funding(rates[^1]).Calm(30);
    }

    [Fact]
    public void Funding_is_not_ranked_until_enough_settlements_were_seen()
    {
        Assert.Null(Out(Hourly(new Scenario(), 0.0001m, 0.0002m, 0.0003m, 0.0004m).Run(), "fundingPercentile"));
        Assert.Equal(100m, Out(Hourly(new Scenario(), 0.0001m, 0.0002m, 0.0003m, 0.0004m, 0.0005m).Run(), "fundingPercentile"));
    }

    [Fact]
    public void Ties_rank_in_the_middle_so_a_default_rate_is_never_crowded()
    {
        DocumentStrategy strategy = Hourly(new Scenario(), 0.0001m, 0.0001m, 0.0001m, 0.0001m, 0.0001m).Run();

        Assert.Equal(50m, Out(strategy, "fundingPercentile"));
        Assert.Equal(0m, Out(strategy, "signals"));
    }

    [Fact]
    public void Crowded_funding_counts_for_longs_and_low_funding_for_shorts()
    {
        decimal[] rising = [0.0001m, 0.0002m, 0.0003m, 0.0004m, 0.0005m];
        decimal[] falling = [0.0005m, 0.0004m, 0.0003m, 0.0002m, -0.0001m];
        const string shorts = ", \"protect\": \"short\"";

        Assert.Equal(1m, Out(Hourly(new Scenario(), rising).Run(), "signals"));
        Assert.Equal(0m, Out(Hourly(new Scenario(), falling).Run(), "signals"));
        Assert.Equal(1m, Out(Hourly(new Scenario { Settings = shorts }, falling).Run(), "signals"));
        Assert.Equal(0m, Out(Hourly(new Scenario { Settings = shorts }, rising).Run(), "signals"));
    }

    [Fact]
    public void Crowded_funding_lets_a_single_price_warning_trip_it()
    {
        DocumentStrategy strategy = Hourly(new Scenario(), 0.0001m, 0.0002m, 0.0003m, 0.0004m, 0.0005m).Move(-2.5m).Run();

        Assert.Equal(1, Trips(strategy));
    }

    [Fact]
    public void A_restart_keeps_the_trip_and_the_funding_history()
    {
        DocumentStrategy before = Hourly(new Scenario(), 0.0001m, 0.0002m, 0.0003m, 0.0004m, 0.0005m).Move(-20m).Run();
        Assert.Equal(false, Out(before, "safe"));

        DocumentStrategy fresh = new Scenario().Funding(0.0006m).Calm(Scenario.Lookback).Run();
        DocumentStrategy after = new Scenario { State = before.Save(), Settings = ", \"cooldownBars\": 50" }.Funding(0.0006m).Calm(Scenario.Lookback).Run();

        Assert.Equal(true, Out(fresh, "safe"));
        Assert.Null(Out(fresh, "fundingPercentile"));
        Assert.Equal(false, Out(after, "safe"));
        Assert.Equal(100m, Out(after, "fundingPercentile"));
        Assert.Equal(0, Trips(after));
    }

    [Fact]
    public void A_recent_window_as_long_as_the_lookback_stops_the_strategy()
    {
        DocumentStrategy strategy = new Scenario { Settings = ", \"fast\": 10", ExpectFault = true }.Calm(20).Run();

        Assert.Empty(strategy.Decisions);
    }

    [Fact]
    public void The_example_document_is_valid_with_the_plugin_and_names_it_without()
    {
        StrategyDocument document = DocumentJson.Deserialize(CascadeGuardPlugin.ExampleDocumentJson());

        ValidationReport with = new DocumentValidator(Scenario.Catalog()).Validate(document);
        ValidationReport without = new DocumentValidator(NodeCatalog.Default).Validate(document);

        Assert.True(with.IsValid, string.Join("; ", with.Findings.Select(f => f.Code + " " + f.Message)));
        Assert.Contains(without.Blocks, b => b.Message.Contains("CascadeGuard", StringComparison.Ordinal));
    }
}
