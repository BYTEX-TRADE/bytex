using System.Text.Json.Nodes;
using Floorkeeper.Tests.Entry;
using Floorkeeper.Tool;

namespace Floorkeeper.Tests.Tool;

/// <summary>The <c>verify</c> command on a report the Engine wrote, against copies in which one thing differs.</summary>
public sealed class VerifyCommandTests : IDisposable
{
    private const string _table = """
        coin,opened,setting,liquidated_at,ending_balance
        BTC,2020-02,guard,,23456.78
        BTC,2020-02,none,2020-03-12T10:00:00Z,2345.6
        ETH,2020-02,guard,,1
        ETH,2020-02,none,,2
        """;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("floorkeeper-verify-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public async Task Run_times_are_ignored()
    {
        Assert.Equal((0, "match", ""), await VerifyResultAsync(run =>
        {
            run["runStarted"] = 1;
            run["runFinished"] = 2;
            run["elapsedSeconds"] = "3.5";
        }));
    }

    [Fact]
    public async Task Numbers_are_compared_as_numbers()
    {
        Assert.Equal((0, "match", ""), await VerifyResultAsync(run => run["currencies"]![0]!["endingBalance"] = $"{run["currencies"]![0]!["endingBalance"]}00"));
    }

    [Fact]
    public async Task One_changed_fill_is_named()
    {
        (int code, string output, string errors) = await VerifyResultAsync(run => run["fills"]![1]!["lastPx"] = "1.25");

        Assert.Equal((2, ""), (code, output));
        Assert.Contains("fills[1].lastPx", errors, StringComparison.Ordinal);
        Assert.Contains("1.25", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_extra_fill_is_named()
    {
        int fills = 0;
        (int code, _, string errors) = await VerifyResultAsync(run =>
        {
            JsonArray list = run["fills"]!.AsArray();
            fills = list.Count;
            JsonNode extra = list[0]!.DeepClone();
            extra["lastQty"] = "77.7";
            list.Add(extra);
        });

        Assert.Equal(2, code);
        Assert.Contains($"fills: expected {fills}, got {fills + 1}", errors, StringComparison.Ordinal);
        Assert.Contains("77.7", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("liquidations")]
    [InlineData("orders")]
    [InlineData("backtestEnd")]
    public async Task A_missing_field_is_a_difference(string field)
    {
        (int code, _, string errors) = await VerifyResultAsync(run => run.Remove(field));

        Assert.Equal(2, code);
        Assert.Contains(field, errors, StringComparison.Ordinal);
    }

    /// <summary>Two files that are no reports at all must not pass as equal.</summary>
    [Fact]
    public async Task Two_empty_objects_do_not_match()
    {
        Assert.Equal(2, (await VerifyAsync("a.json", "{}", "{}")).Code);
    }

    [Fact]
    public async Task A_renamed_property_is_a_difference()
    {
        (int code, _, string errors) = await VerifyResultAsync(run =>
        {
            JsonObject order = run["orders"]![0]!.AsObject();
            order["averagePrice"] = order["avgPx"]!.DeepClone();
            order.Remove("avgPx");
        });

        Assert.Equal(2, code);
        Assert.Contains("orders[0].avgPx", errors, StringComparison.Ordinal);
        Assert.EndsWith("got no such field", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("backtestStart")]
    [InlineData("iterations")]
    [InlineData("totalOrders")]
    [InlineData("totalPositions")]
    public async Task Every_total_counts(string field)
    {
        (int code, _, string errors) = await VerifyResultAsync(run => run[field] = 7);

        Assert.Equal(2, code);
        Assert.Contains($"{field}: expected", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("currencies", "currency startingBalance endingBalance totalCommissions maxDrawdownPercent")]
    [InlineData("orders", "marketKey side type quantity filledQuantity status avgPx createdTime")]
    [InlineData("fills", "marketKey side lastQty lastPx commission eventTime")]
    [InlineData("moduleCharges", "timestamp module currency amount reason")]
    public async Task Every_field_of_a_row_counts(string list, string fields)
    {
        foreach (string field in fields.Split(' '))
        {
            (int code, _, string errors) = await VerifyResultAsync(run => run[list]![0]![field] = "changed");

            Assert.Equal(2, code);
            Assert.Contains($"{list}[0].{field}: expected", errors, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_strategy_that_stopped_is_a_difference()
    {
        Assert.Equal(2, (await VerifyResultAsync(run => run["faultedStrategies"] = new JsonArray("LoanGuard-001"))).Code);
    }

    [Fact]
    public async Task Csv_rows_are_matched_by_coin_month_and_setting()
    {
        // One coin of the table, in another order and with a number written differently.
        string part = """
            coin,opened,setting,liquidated_at,ending_balance
            BTC,2020-02,none,2020-03-12T10:00:00Z,2345.60
            BTC,2020-02,guard,,23456.78
            """;

        Assert.Equal((0, "match", ""), await VerifyAsync("table.csv", _table, part));
    }

    [Theory]
    [InlineData("BTC,2020-02,guard,,23456.79\nBTC,2020-02,none,2020-03-12T10:00:00Z,2345.6", "BTC 2020-02 guard", "ending_balance")]
    [InlineData("BTC,2020-02,guard,2020-03-12T10:00:00Z,23456.78\nBTC,2020-02,none,2020-03-12T10:00:00Z,2345.6", "BTC 2020-02 guard", "liquidated_at")]
    [InlineData("BTC,2020-02,guard,,23456.78", "BTC 2020-02 none", "missing")]
    [InlineData("BTC,2020-02,guard,,23456.78\nBTC,2020-02,guard,,23456.78", "BTC 2020-02 guard", "twice")]
    [InlineData("ETH,2020-02,guard,,1\nETH,2020-02,none,,2\nSOL,2020-10,none,,2", "SOL 2020-10 none", "not expected")]
    public async Task A_table_that_differs_names_the_row(string rows, string row, string what)
    {
        (int code, _, string errors) = await VerifyAsync("table.csv", _table, $"coin,opened,setting,liquidated_at,ending_balance\n{rows}\n");

        Assert.Equal(2, code);
        Assert.Contains(row, errors, StringComparison.Ordinal);
        Assert.Contains(what, errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("coin,opened,setting,liquidated_at,ending_balance\n")]
    [InlineData("coin,opened,setting,ending_balance\nBTC,2020-02,guard,23456.78\nBTC,2020-02,none,2345.6\n")]
    [InlineData("coin,opened,setting,closed_at,ending_balance\nBTC,2020-02,guard,,23456.78\nBTC,2020-02,none,2020-03-12T10:00:00Z,2345.6\n")]
    [InlineData("coin,opened,setting,liquidated_at,ending_balance\nBTC,2020-02,guard,,23456.78\nBTC,2020-02")]
    public async Task An_empty_or_truncated_csv_is_a_difference(string actual)
    {
        Assert.Equal(2, (await VerifyAsync("table.csv", _table, actual)).Code);
    }

    [Theory]
    [InlineData("a.json", "missing.json")]
    [InlineData("a.json", "broken.json")]
    [InlineData("a.json", "b.csv")]
    public async Task Files_that_cannot_be_compared_exit_with_1(string expected, string actual)
    {
        await File.WriteAllTextAsync(PathOf("a.json"), "{}");
        await File.WriteAllTextAsync(PathOf("broken.json"), "{ \"orders\": [");
        await File.WriteAllTextAsync(PathOf("b.csv"), _table);

        (int code, _, string errors) = await RunAsync(expected, actual);

        Assert.Equal(1, code);
        Assert.DoesNotContain("   at ", errors, StringComparison.Ordinal);
        Assert.NotEmpty(errors);
    }

    private Task<(int Code, string Output, string Errors)> VerifyResultAsync(Action<JsonObject> change)
    {
        string expected = EntryFiles.AnyResult();
        JsonObject actual = JsonNode.Parse(expected)!.AsObject();
        change(actual);
        return VerifyAsync("result.json", expected, actual.ToJsonString());
    }

    private async Task<(int Code, string Output, string Errors)> VerifyAsync(string name, string expected, string actual)
    {
        await File.WriteAllTextAsync(PathOf($"expected-{name}"), expected);
        await File.WriteAllTextAsync(PathOf($"actual-{name}"), actual);
        return await RunAsync($"expected-{name}", $"actual-{name}");
    }

    private async Task<(int Code, string Output, string Errors)> RunAsync(string expected, string actual)
    {
        using StringWriter output = new();
        using StringWriter errors = new();
        int code = await new CommandLine { Out = output, Errors = errors }.RunAsync(["verify", "--expected", PathOf(expected), "--actual", PathOf(actual)]);
        return (code, output.ToString().TrimEnd(), errors.ToString().TrimEnd());
    }

    private string PathOf(string name) => Path.Combine(_folder.FullName, name);
}
