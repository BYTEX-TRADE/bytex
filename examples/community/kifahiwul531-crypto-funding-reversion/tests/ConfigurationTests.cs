using System.Text.Json;
using Bytex.Backtest;
using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Plugins;
using Bytex.Core.Serialization;
using Xunit;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class ConfigurationTests
{
    private static FundingReversionConfig Valid => new()
    {
        MarketKey = Binance2025.Contract.Id,
        CandleSeries = Binance2025.Series,
    };

    [Fact]
    public void SubmittedConfigurationLoadsThroughThePublicPluginContract()
    {
        var registry = new PluginRegistry();
        IPlugin plugin = Assert.Single(PluginLoader.FindPlugins(typeof(FundingReversionPlugin).Assembly));
        Assert.Equal("kifahiwul531-crypto.funding-reversion", plugin.Id);
        Assert.True(Version.TryParse(plugin.Version, out _));
        registry.AddPlugin(plugin);
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "backtest.json"));
        var run = JsonSerializer.Deserialize<BacktestRunConfig>(json, BytexJson.Strict)!;
        StrategyDefinition definition = Assert.Single(run.Strategies);
        FundingReversion strategy = Assert.IsType<FundingReversion>(registry.CreateStrategy(definition));
        Assert.Equal(Valid with { StrategyId = new StrategyId("FundingReversion-001"), OmsType = OmsType.Netting }, strategy.Config);
        Assert.Equal(Valid.MarketKey, Assert.Single(run.Data, d => d.DataKind == "funding").MarketKey);
        Assert.Equal(Valid.CandleSeries, Assert.Single(run.Data, d => d.DataKind == "bars").CandleSeries);
        Assert.True(Assert.Single(run.Venues).SupportContingentOrders);
        Assert.True(run.ClosePositionsAtEnd);
        Assert.True(run.Engine.StopOnRuntimeModuleFault);
    }

    [Fact]
    public void OnlyOneMatchingHourlyLastPriceStreamIsAccepted()
    {
        CandleSeries series = Valid.CandleSeries;
        foreach (FundingReversionConfig config in new[]
        {
            Valid with { MarketKey = default },
            Valid with { MarketKey = MarketKey.Parse("bx-market:v2/BINANCE/ETHUSDT-PERP") },
            Valid with { CandleSeries = series with { Source = CandleOrigin.Computed } },
            Valid with { CandleSeries = series with { Spec = new SamplingRule(1, SamplingMethod.Minute, PriceType.Last) } },
            Valid with { CandleSeries = series with { Spec = new SamplingRule(2, SamplingMethod.Hour, PriceType.Last) } },
            Valid with { CandleSeries = series with { Spec = new SamplingRule(1, SamplingMethod.Hour, PriceType.Bid) } },
        })
        {
            Assert.Throws<ArgumentException>("CandleSeries", () => new FundingReversion(config));
        }

        Assert.Throws<ArgumentException>("OmsType", () => new FundingReversion(Valid with { OmsType = OmsType.Hedging }));
    }

    [Fact]
    public void BadParametersAreRejectedBeforeTheFirstEvent()
    {
        foreach ((string name, FundingReversionConfig config) in new (string, FundingReversionConfig)[]
        {
            ("FundingWindow", Valid with { FundingWindow = 1 }),
            ("EntryZ", Valid with { EntryZ = 0m }),
            ("ExitZ", Valid with { ExitZ = -1m }),
            ("ExitZ", Valid with { ExitZ = Valid.EntryZ }),
            ("MinAbsRate", Valid with { MinAbsRate = 0m }),
            ("EmaPeriod", Valid with { EmaPeriod = 1 }),
            ("AtrPeriod", Valid with { AtrPeriod = -1 }),
            ("RsiPeriod", Valid with { RsiPeriod = 0 }),
            ("AdxPeriod", Valid with { AdxPeriod = 1 }),
            ("StretchAtr", Valid with { StretchAtr = 0m }),
            ("RsiExtreme", Valid with { RsiExtreme = 50m }),
            ("RsiExtreme", Valid with { RsiExtreme = 101m }),
            ("MaxAdx", Valid with { MaxAdx = 0m }),
            ("MaxAdx", Valid with { MaxAdx = 101m }),
            ("RetestAtr", Valid with { RetestAtr = 0m }),
            ("RiskFraction", Valid with { RiskFraction = 1m }),
            ("MaxLeverage", Valid with { MaxLeverage = 0m }),
            ("MaxNotional", Valid with { MaxNotional = -1m }),
            ("StopAtr", Valid with { StopAtr = 0m }),
            ("BreakevenAtr", Valid with { BreakevenAtr = 0m }),
            ("TrailAtr", Valid with { TrailAtr = 0m }),
            ("MaxHoldHours", Valid with { MaxHoldHours = 0 }),
            ("CooldownHours", Valid with { CooldownHours = -1 }),
            ("MaxDrawdown", Valid with { MaxDrawdown = 0m }),
            ("MaxDrawdown", Valid with { MaxDrawdown = 1m }),
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(name, () => new FundingReversion(config));
        }
    }
}
