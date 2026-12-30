using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Renxlice.VpinKellyGuard;

namespace VpinKellyGuard.Tests;

public sealed class DeterminismAndCultureTests
{
    private static (string CanonicalJson, string FillsCsv, string Telemetry) RunSyntheticBacktest()
    {
        Instrument instrument = TestInstruments.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
        List<Bar> bars = BuildMeanRevertingBars(instrument, series, count: 600);

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "vpin-kelly-det-fixed" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestInstruments.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FillModel = new FillModel(seed: 42),
        });
        engine.AddData(bars.Cast<IData>());

        VpinKellyGuardStrategy strategy = new(new VpinKellyConfig
        {
            StrategyId = new StrategyId("VpinKelly-Det"),
            MarketKey = instrument.Id,
            CandleSeries = series,
            MeanPeriod = 20,
            AtrPeriod = 14,
            TrendEmaPeriod = 60,
            VpinBucketVolume = 100m,
            VpinWindowBuckets = 10,
            RoundTripCostBps = 20m,
            MinEdgeToCostRatio = 1.5m,
        });

        engine.AddStrategy(strategy);
        engine.Run();
        BacktestResult result = engine.GetResult();
        string rawJson = ReportWriter.ToJson(result);
        JsonObject? node = JsonNode.Parse(rawJson)?.AsObject();
        node?.Remove("runStarted");
        node?.Remove("runFinished");
        node?.Remove("elapsed");
        node?.Remove("elapsedSeconds");
        node?.Remove("elapsedMs");
        string canonicalJson = node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? rawJson;
        return (canonicalJson, ReportWriter.ToCsv(result.Fills), strategy.FormatTelemetrySummary());
    }

    internal static List<Bar> BuildMeanRevertingBars(Instrument instrument, CandleSeries series, int count)
    {
        List<Bar> bars = new(count);
        long startNs = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;
        long stepNs = 15L * 60L * 1_000_000_000L;

        decimal price = 50_000m;
        for (int i = 0; i < count; i++)
        {
            // Deterministic oscillating wave with slow upward drift and periodic pullbacks.
            int phase = i % 24;
            decimal delta = phase switch
            {
                < 8 => 140m,
                < 14 => -260m,
                < 18 => 220m,
                _ => 45m,
            };

            decimal open = price;
            decimal close = open + delta;
            decimal high = Math.Max(open, close) + 120m;
            decimal low = Math.Min(open, close) - 120m;
            decimal volume = 85m + ((i % 5) * 15m);

            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(
                series,
                instrument.MakePrice(open),
                instrument.MakePrice(high),
                instrument.MakePrice(low),
                instrument.MakePrice(close),
                instrument.MakeQuantity(volume),
                ts,
                ts));

            price = close;
        }

        return bars;
    }

    [Fact]
    public void Backtest_run_twice_produces_identical_json_and_telemetry()
    {
        (string json1, string fills1, string telemetry1) = RunSyntheticBacktest();
        (string json2, string fills2, string telemetry2) = RunSyntheticBacktest();

        Assert.Equal(json1, json2);
        Assert.Equal(fills1, fills2);
        Assert.Equal(telemetry1, telemetry2);
    }

    [Fact]
    public void Formatting_and_backtest_output_are_invariant_under_comma_decimal_culture()
    {
        (string invariantJson, string invariantFills, string invariantTelemetry) = RunSyntheticBacktest();

        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.NumberDecimalSeparator = ",";
        hostile.NumberFormat.NumberGroupSeparator = ".";
        hostile.NumberFormat.PercentDecimalSeparator = ",";

        try
        {
            CultureInfo.CurrentCulture = hostile;
            CultureInfo.CurrentUICulture = hostile;

            (string hostileJson, string hostileFills, string hostileTelemetry) = RunSyntheticBacktest();

            Assert.Equal(invariantJson, hostileJson);
            Assert.Equal(invariantFills, hostileFills);
            Assert.Equal(invariantTelemetry, hostileTelemetry);
            Assert.Contains("VPIN=", hostileTelemetry, StringComparison.Ordinal);
            Assert.DoesNotContain(",00", hostileTelemetry, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    [Fact]
    public void Binance_btcusdt_instrument_definition_deserializes_strictly()
    {
        string path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data", "btcusdt-spot.json"));
        string json = File.ReadAllText(path);
        Instrument instrument = InstrumentJson.Deserialize(json);

        Assert.Equal("bx-market:v2/BINANCE/BTCUSDT", instrument.Id.Value);
        Assert.Equal(0.001m, instrument.MakerFee);
        Assert.Equal(0.001m, instrument.TakerFee);
    }

    [Fact]
    public void Strategy_assembly_contains_zero_double_or_float_fields_properties_or_parameters()
    {
        Assembly asm = typeof(VpinKellyGuardStrategy).Assembly;
        List<string> violations = [];

        foreach (Type type in asm.GetTypes())
        {
            foreach (FieldInfo f in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (f.FieldType == typeof(double) || f.FieldType == typeof(float))
                {
                    violations.Add($"Field {type.Name}.{f.Name} uses {f.FieldType.Name}");
                }
            }

            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (p.PropertyType == typeof(double) || p.PropertyType == typeof(float))
                {
                    violations.Add($"Property {type.Name}.{p.Name} uses {p.PropertyType.Name}");
                }
            }

            foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (m.ReturnType == typeof(double) || m.ReturnType == typeof(float))
                {
                    violations.Add($"Method return {type.Name}.{m.Name} uses {m.ReturnType.Name}");
                }

                foreach (ParameterInfo prm in m.GetParameters())
                {
                    if (prm.ParameterType == typeof(double) || prm.ParameterType == typeof(float))
                    {
                        violations.Add($"Parameter {type.Name}.{m.Name}({prm.Name}) uses {prm.ParameterType.Name}");
                    }
                }
            }
        }

        Assert.Empty(violations);
    }
}
