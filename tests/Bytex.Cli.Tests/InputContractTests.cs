using System.Text.Json;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Okx;
using Bytex.Backtest;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Cli.Tests;

public sealed class InputContractTests
{
    [Theory]
    [InlineData("ips", "[\"203.0.113.7\", \" 198.51.100.2\"]", "203.0.113.7, 198.51.100.2")]
    [InlineData("ip_whitelist", "[\"203.0.113.7\"]", "203.0.113.7")]
    [InlineData("ips", "\" 203.0.113.7,198.51.100.2\"", "203.0.113.7, 198.51.100.2")]
    [InlineData("ips", "[\"*\",\"203.0.113.7\"]", "")]
    [InlineData("ip_whitelist", "\"*\"", "")]
    [InlineData("ip_whitelist", "\"[]\"", "")]
    [InlineData("ips", "[]", "")]
    [InlineData("ips", "[42,null,\"  \"]", "")]
    public void Key_restrictions_preserve_addresses_and_reject_wildcards(string field, string json, string expected)
    {
        using JsonDocument doc = JsonDocument.Parse($"{{\"{field}\":{json}}}");
        Assert.Equal(expected, KeyCommands.IpList(doc.RootElement, field));
    }

    [Theory]
    [InlineData("[]", false, false)]
    [InlineData("[\"readonly\", \"withdraw\"]", false, false)]
    [InlineData("[\"read_only\", \"transfer\"]", false, false)]
    [InlineData("[\"spot_trade\", \"futures_readonly\"]", true, false)]
    [InlineData("\"contract_trade,spot_readonly\"", false, true)]
    [InlineData("[\" Futures_Trade \"]", false, true)]
    [InlineData("[\"mix_trade\"]", false, true)]
    [InlineData("\"trade\"", true, true)]
    [InlineData("\"no_trade,copy_trade\"", false, false)]
    public void Only_explicit_Bitget_authorities_can_enable_the_corresponding_market(string json, bool spot, bool futures)
    {
        using JsonDocument doc = JsonDocument.Parse($"{{\"authorities\":{json}}}");
        Assert.Equal((spot, futures), KeyCommands.BitgetTradeRights(KeyCommands.BitgetAuthorities(doc.RootElement)));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("secret")]
    [InlineData("passphrase")]
    public void Inherited_values_cannot_complete_a_partial_environment_file(string missing)
    {
        string prefix = $"BYTEX_FIXTURE_{Guid.NewGuid():N}_";
        string[] fields = ["key", "secret", "passphrase"];
        string file = Path.Combine(AppContext.BaseDirectory, $"{prefix}.env");
        try
        {
            Environment.SetEnvironmentVariable(prefix + missing, "inherited");
            File.WriteAllLines(file, fields.Where(f => f != missing).Select(f => $"export {prefix}{f}=\"value\""));
            Assert.Equal(2, EnvFile.Load(file, out var supplied));
            Assert.Throws<KeyCommands.MissingKeyException>(() =>
            {
                KeyCommands.RequireKey(supplied, prefix + "key", prefix + "secret");
                KeyCommands.RequireKey(supplied, prefix + "passphrase", prefix + "passphrase");
            });
            File.AppendAllText(file, prefix + missing + "=value");
            Assert.Equal(3, EnvFile.Load(file, out supplied));
            KeyCommands.RequireKey(supplied, prefix + "key", prefix + "secret");
            KeyCommands.RequireKey(supplied, prefix + "passphrase", prefix + "passphrase");
        }
        finally
        {
            foreach (string field in fields) { Environment.SetEnvironmentVariable(prefix + field, null); }
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("BINANCE", "1")]
    [InlineData("BINANCE", "99")]
    [InlineData("BINANCE", "CoinM")]
    [InlineData("BINANCE", "Spot,UsdMFutures")]
    [InlineData("OKX", "0")]
    [InlineData("OKX", "99")]
    [InlineData("OKX", "perp")]
    [InlineData("BYBIT", "Spot")]
    [InlineData("KUCOIN", "Futures")]
    public void Unsupported_market_names_are_refused_before_any_download(string venue, string name)
    {
        string message = Assert.Throws<ArgumentException>(() => Program.Markets(venue, name, true)).Message;
        Assert.Contains("--instrument-type", message, StringComparison.Ordinal);
        Assert.Contains(venue switch { "BINANCE" => "CoinMFutures", "OKX" => "Swap", _ => "--futures" }, message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_an_omitted_type_may_use_the_default_market()
    {
        Assert.Equal(BinanceAccountType.CoinMFutures, Program.Markets("BINANCE", "coinmfutures", false).Binance);
        Assert.Equal(OkxInstrumentType.Futures, Program.Markets("OKX", "FUTURES", false).Okx);
        Assert.Equal(BinanceAccountType.UsdMFutures, Program.Markets("BINANCE", null, true).Binance);
        Assert.Equal(OkxInstrumentType.Spot, Program.Markets("OKX", null, false).Okx);
    }

    [Fact]
    public void A_candle_import_uses_only_the_named_instruments_precision()
    {
        var btc = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");
        const string series = "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider";
        Assert.Equal(btc, Program.ImportSeries(series, btc).MarketKey);
        Assert.Throws<InvalidOperationException>(() => Program.ImportSeries(series, MarketKey.Parse("bx-market:v2/SIM/ETHUSDT")));
    }

    [Theory]
    [InlineData("close=4,CLOSE=6", true)]
    [InlineData("close=6, close=4", true)]
    [InlineData("tradeid=id, tradeID=other", false)]
    public void A_column_destination_cannot_be_assigned_twice(string mapping, bool noHeader)
    {
        Assert.Throws<ArgumentException>(() => CsvImport.Columns("unix_ms", noHeader, mapping, ","));
    }

    [Fact]
    public void A_missing_migration_input_cannot_be_created_as_an_empty_source()
    {
        string missing = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        Assert.Throws<DirectoryNotFoundException>(() => MigrationCommands.OpenSource(missing));
        Assert.False(Directory.Exists(missing));
        Assert.NotNull(MigrationCommands.OpenSource(AppContext.BaseDirectory));
    }

    [Fact]
    public void Run_and_space_are_matched_with_the_same_casing_rules_as_the_configuration()
    {
        const string batch = """{"Run":{"Venues":[],"Data":[]}}""";
        const string search = """{"rUN":{"Venues":[],"Data":[]},"SpAce":[],"Objective":{"Figure":"totalPnl","Currency":"USDT"}}""";
        Assert.Null(Program.ParseSearch(batch, "fixture.json"));
        Assert.NotNull(Program.ParseBatch(batch, "fixture.json"));
        Assert.NotNull(Program.ParseSearch(search, "fixture.json"));
        Assert.Null(Program.ParseBatch("[]", "fixture.json"));
    }

    [Fact]
    public void A_null_run_is_refused_before_output_overrides_are_applied()
    {
        Assert.Throws<InvalidOperationException>(() => Program.ParseBatch("""{"run":null}""", "fixture.json"));
        Assert.Throws<InvalidOperationException>(() => Program.ParseSearch(
            """{"run":null,"space":[],"objective":{"figure":"totalPnl","currency":"USDT"}}""", "fixture.json"));
    }

    [Theory]
    [InlineData(-5, true, 5)]
    [InlineData(9, true, -9)]
    [InlineData(-7, false, -7)]
    public void The_reported_figure_keeps_its_economic_sign(int fitness, bool minimize, int figure)
    {
        BacktestSearchObjective objective = new() { Minimize = minimize, Currency = "USDT", Figure = "returnPercent" };
        Assert.Equal((decimal?)figure, Program.ReportedFigure(objective, fitness));
    }

    [Fact]
    public void Mixed_success_does_not_hide_a_fault_and_reused_candidates_are_listed_once()
    {
        using StringWriter errors = new(System.Globalization.CultureInfo.InvariantCulture);
        Assert.False(Program.ReportFaults([("ok", [])], errors));
        Assert.True(Program.ReportFaults([("ok", []), ("run-2", ["ema"]), ("run-2", ["ema"])], errors));
        Assert.Equal($"Strategies that faulted and did not trade: run-2/ema{Environment.NewLine}", errors.ToString());
    }

    [Theory]
    [InlineData("\"instruments\":null")]
    [InlineData("\"periods\":null")]
    [InlineData("\"parameterSets\":null")]
    [InlineData("\"sweeps\":null")]
    [InlineData("\"sweeps\":[null]")]
    [InlineData("\"sweeps\":[{\"path\":\"parameterOverrides.fast\",\"values\":null}]")]
    public async Task Vault_batch_validation_rejects_null_collections_and_null_sweeps_with_InvalidDataException(string batchField)
    {
        string json = "{\"version\":2,\"grant\":{\"origin\":\"https://127.0.0.1:1\",\"certificateSha256\":\"00\",\"bearer\":\"tok\",\"pin\":\"pin\",\"expectedRevision\":\"rev\",\"sourceDigest\":\"dig\",\"generation\":\"gen\",\"expiresAt\":\"2030-01-01T00:00:00Z\"},\"batch\":{\"run\":{\"venues\":[],\"data\":[],\"strategies\":[{\"providerId\":\"bytex.document\",\"name\":\"doc\",\"payload\":{}}]}," + batchField + "}}";
        using MemoryStream input = new(System.Text.Encoding.UTF8.GetBytes(json));

        await Assert.ThrowsAsync<InvalidDataException>(() => VaultHistoricalCommand.ExecuteAsync(input, CancellationToken.None));
    }

    [Fact]
    public async Task Vault_batch_validation_rejects_huge_sweep_grid_with_InvalidDataException_instead_of_OverflowException()
    {
        string sweeps = string.Join(",", Enumerable.Range(0, 32).Select(i => $"{{\"path\":\"parameterOverrides.p{i}\",\"values\":[\"1\",\"2\"]}}"));
        string json = "{\"version\":2,\"grant\":{\"origin\":\"https://127.0.0.1:1\",\"certificateSha256\":\"00\",\"bearer\":\"tok\",\"pin\":\"pin\",\"expectedRevision\":\"rev\",\"sourceDigest\":\"dig\",\"generation\":\"gen\",\"expiresAt\":\"2030-01-01T00:00:00Z\"},\"batch\":{\"run\":{\"venues\":[],\"data\":[],\"strategies\":[{\"providerId\":\"bytex.document\",\"name\":\"doc\",\"payload\":{}}]},\"sweeps\":[" + sweeps + "]}}";
        using MemoryStream input = new(System.Text.Encoding.UTF8.GetBytes(json));

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => VaultHistoricalCommand.ExecuteAsync(input, CancellationToken.None));
        Assert.Contains("Oversized", ex.Message, StringComparison.Ordinal);
    }
}
