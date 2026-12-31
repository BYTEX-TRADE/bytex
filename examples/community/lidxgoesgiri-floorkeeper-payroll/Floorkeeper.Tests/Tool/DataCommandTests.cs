using System.Globalization;
using System.Net;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Floorkeeper.Tool;

namespace Floorkeeper.Tests.Tool;

/// <summary>The <c>data</c> command from the arguments to the archive on disk. Only the web server is made up.</summary>
public sealed class DataCommandTests : IDisposable
{
    private const string _spotFile = "spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-10.zip";
    private const string _perpFile = "futures/um/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-10.zip";
    private const string _fundingFile = "futures/um/monthly/fundingRate/BTCUSDT/BTCUSDT-fundingRate-2025-10.zip";
    private const string _perpDay = "futures/um/daily/klines/BTCUSDT/1h/BTCUSDT-1h-2025-10-02.zip";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("floorkeeper-data-");
    private readonly FakeBinance _binance = new();

    private string Entry => $"{_folder.FullName.Replace('\\', '/')}/entry";

    private string Archive => $"{Entry}/archive";

    private string Checksums => $"{Entry}/checksums.csv";

    public DataCommandTests()
    {
        // Three hours of October. Spot files count in microseconds since 2025 and have no header row.
        _binance.Add(_spotFile, Hour("2025-10-01T00", 1_000_000, "100.00", "101.00", "99.00", "100.50", "7.123456"), Hour("2025-10-01T01", 1_000_000), Hour("2025-10-01T02", 1_000_000));
        _binance.Add(_perpFile, "open_time,open,high,low,close,volume", Hour("2025-10-01T00", 1_000, "100.10", "101.10", "99.10", "100.60", "9.5"), Hour("2025-10-01T01"), Hour("2025-10-01T02"));
        _binance.Add(_fundingFile, "calc_time,funding_interval_hours,last_funding_rate", $"{Epoch("2025-10-01T00") + 8},8,0.00003355", $"{Epoch("2025-10-01T02")},4,-0.00012");
        Directory.CreateDirectory(Entry);
        WriteRun("2025-10-01T01:00:00Z", "2025-10-01T03:00:00Z");
        File.WriteAllText($"{Entry}/instruments.csv", """
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee
            BTCUSDT,spot,2025-10,0.01,0.00001,0.25,0.20,0.001,0.001
            BTCUSDT,perp,2025-10,0.01,0.001,0.01,0.01,0.0002,0.0005
            """);
        WriteChecksums();
    }

    public void Dispose()
    {
        _binance.Dispose();
        _folder.Delete(recursive: true);
    }

    [Fact]
    public async Task Milliseconds_microseconds_and_a_header_row_all_give_the_same_hours()
    {
        Assert.Equal((0, ""), await DataAsync());

        IReadOnlyList<Bar> spot = await BarsAsync(SyntheticMarket.SpotBars);
        IReadOnlyList<Bar> perp = await BarsAsync(SyntheticMarket.PerpBars);
        UnixNanos[] closes = [UnixNanos.Parse("2025-10-01T01:00:00Z"), UnixNanos.Parse("2025-10-01T02:00:00Z"), UnixNanos.Parse("2025-10-01T03:00:00Z")];
        Assert.Equal(closes, spot.Select(bar => bar.EventTime));
        Assert.Equal(closes, perp.Select(bar => bar.EventTime));
        Assert.Equal((100.00m, 101.00m, 99.00m, 100.50m, 7.12345m), (spot[0].Open.Value, spot[0].High.Value, spot[0].Low.Value, spot[0].Close.Value, spot[0].Volume.Value));
        Assert.Equal((100.10m, 101.10m, 99.10m, 100.60m, 9.5m), (perp[0].Open.Value, perp[0].High.Value, perp[0].Low.Value, perp[0].Close.Value, perp[0].Volume.Value));
    }

    [Fact]
    public async Task Funding_keeps_its_exact_time_and_the_instruments_come_from_the_sheet()
    {
        Assert.Equal((0, ""), await DataAsync());

        MarketArchive archive = new(Archive);
        IReadOnlyList<FundingRateUpdate> funding = await archive.FundingRatesAsync(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"));
        Assert.Equal([(0.00003355m, "2025-10-01T00:00:00.008Z", "2025-10-01T08:00:00.008Z"), (-0.00012m, "2025-10-01T02:00:00Z", "2025-10-01T06:00:00Z")], funding.Select(row => (row.Rate, Time(row.EventTime), Time(row.NextFundingTime!.Value))));
        CurrencyPair spot = Assert.IsType<CurrencyPair>(archive.Instrument(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT")));
        CryptoPerpetual perp = Assert.IsType<CryptoPerpetual>(archive.Instrument(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP")));
        Assert.Equal((0.01m, 0.00001m, 0.25m, 0.20m, 0.001m), (spot.PriceIncrement.Value, spot.SizeIncrement.Value, spot.MarginInit, spot.MarginMaint, spot.TakerFee));
        Assert.Equal((0.01m, 0.001m, 0.01m, 0.01m, 0.0005m), (perp.PriceIncrement.Value, perp.SizeIncrement.Value, perp.MarginInit, perp.MarginMaint, perp.TakerFee));

        static string Time(UnixNanos time) => time.ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mm:ss.FFFZ", CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A_changed_byte_stops_with_2_and_leaves_the_old_archive()
    {
        await DataAsync();
        string expected = _binance.Sha256(_perpFile);
        _binance.Add(_perpFile, Hour("2025-10-01T00", 1_000, close: "100.61"), Hour("2025-10-01T01"), Hour("2025-10-01T02"));
        File.Delete($"{Entry}/raw/{_perpFile}");

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains(_perpFile, errors, StringComparison.Ordinal);
        Assert.Contains(expected, errors, StringComparison.Ordinal);
        Assert.Contains(_binance.Sha256(_perpFile), errors, StringComparison.Ordinal);
        Assert.Equal(100.60m, (await BarsAsync(SyntheticMarket.PerpBars))[0].Close.Value);
    }

    [Fact]
    public async Task A_file_that_is_already_there_is_not_fetched_again()
    {
        await DataAsync();
        _binance.Requests.Clear();

        Assert.Equal((0, ""), await DataAsync());

        Assert.Empty(_binance.Requests);
    }

    [Fact]
    public async Task A_damaged_copy_on_disk_is_fetched_again()
    {
        await DataAsync();
        await File.WriteAllBytesAsync($"{Entry}/raw/{_perpFile}", FakeBinance.Zip(("damaged.csv", Hour("2025-10-01T00") + "\n")));
        _binance.Requests.Clear();

        Assert.Equal((0, ""), await DataAsync());

        Assert.Equal([_perpFile], _binance.Requests);
        Assert.Equal(3, (await BarsAsync(SyntheticMarket.PerpBars)).Count);
    }

    [Fact]
    public async Task A_folder_that_is_not_ours_is_never_deleted()
    {
        Directory.CreateDirectory(Archive);
        await File.WriteAllTextAsync($"{Archive}/notes.txt", "mine");

        (int code, string errors) = await DataAsync();

        Assert.Equal(1, code);
        Assert.Contains("was not made by this command", errors, StringComparison.Ordinal);
        Assert.Equal("mine", await File.ReadAllTextAsync($"{Archive}/notes.txt"));
        Assert.Empty(_binance.Requests);
    }

    [Fact]
    public async Task An_old_archive_of_ours_is_replaced_as_a_whole()
    {
        await DataAsync();
        await File.WriteAllTextAsync($"{Archive}/stale.txt", "from the last build");

        Assert.Equal((0, ""), await DataAsync());

        Assert.False(File.Exists($"{Archive}/stale.txt"));
        Assert.Equal(3, (await BarsAsync(SyntheticMarket.SpotBars)).Count);
        Assert.Equal(["archive"], Directory.GetDirectories(Entry, "archive*").Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_archive_another_program_has_open_stays_whole_and_is_replaced_later()
    {
        // Windows does not let go of a file that is open. Other systems do, and there the first run already replaces the archive.
        await DataAsync();
        string open = Directory.GetFiles(Archive, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Last(file => !file.EndsWith("floorkeeper.json", StringComparison.Ordinal));
        using (File.OpenRead(open))
        {
            await DataAsync();
            Assert.Equal(3, (await BarsAsync(SyntheticMarket.SpotBars)).Count);
        }

        Assert.Equal((0, ""), await DataAsync());
        Assert.Equal(["archive"], Directory.GetDirectories(Entry, "archive*").Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_leftover_build_is_cleaned_up_but_one_in_use_is_not()
    {
        await DataAsync();
        Directory.Move(Archive, $"{Archive}.tmp");
        await File.WriteAllTextAsync($"{Archive}.tmp/stale.txt", "half a build");
        Assert.Equal((0, ""), await DataAsync());
        Assert.False(File.Exists($"{Archive}/stale.txt"));

        Directory.CreateDirectory($"{Archive}.tmp");
        using FileStream busy = new($"{Archive}.tmp/floorkeeper.json", FileMode.Create, FileAccess.Write, FileShare.None);
        (int code, string errors) = await DataAsync();

        Assert.Equal(1, code);
        Assert.Contains("archive.tmp", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_price_finer_than_the_instrument_stops_with_2()
    {
        _binance.Add(_spotFile, Hour("2025-10-01T00", 1_000_000), Hour("2025-10-01T01", 1_000_000, close: "100.505"), Hour("2025-10-01T02", 1_000_000));
        WriteChecksums();

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains("100.505", errors, StringComparison.Ordinal);
        Assert.Contains(_spotFile, errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_busy_server_is_asked_again()
    {
        _binance.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);
        _binance.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);

        Assert.Equal((0, ""), await DataAsync());

        Assert.Equal(5, _binance.Requests.Count);
    }

    [Fact]
    public async Task A_server_that_stays_down_is_given_up_on()
    {
        for (int i = 0; i < 100; i++)
        {
            _binance.Failures.Enqueue(HttpStatusCode.ServiceUnavailable);
        }

        (int code, string errors) = await DataAsync();

        Assert.Equal(1, code);
        Assert.Contains("503", errors, StringComparison.Ordinal);
        Assert.InRange(_binance.Requests.Count, 4, 12);
    }

    [Fact]
    public async Task An_unpublished_month_is_named()
    {
        using FakeBinance empty = new();

        (int code, string errors) = await DataAsync(empty);

        Assert.Equal(2, code);
        Assert.Contains("BTCUSDT-", errors, StringComparison.Ordinal);
        Assert.Contains("2025-10.zip is not published", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_year_of_the_main_example_is_36_files_and_each_needs_a_checksum()
    {
        WriteRun("2025-10-01T01:00:00Z", "2026-10-01T00:00:00Z");
        await File.WriteAllTextAsync(Checksums, "path,sha256,rows\n");

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains("36 files", errors, StringComparison.Ordinal);
        Assert.Contains("BTCUSDT-1h-2025-10.zip", errors, StringComparison.Ordinal);
        Assert.Empty(_binance.Requests);
    }

    [Theory]
    [InlineData("2025-10-01T00:00:00Z", "2025-10-01T03:00:00Z")]
    [InlineData("2025-10-01T01:00:00Z", "2025-10-01T04:00:00Z")]
    public async Task Prices_that_start_late_or_stop_early_stop_with_2(string start, string end)
    {
        WriteRun(start, end);
        _binance.Add("spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-09.zip", Hour("2025-09-30T22", 1_000_000));
        _binance.Add("futures/um/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-2025-09.zip", Hour("2025-09-30T22"));
        _binance.Add("futures/um/monthly/fundingRate/BTCUSDT/BTCUSDT-fundingRate-2025-09.zip", $"{Epoch("2025-09-30T16")},8,0.0001");
        WriteChecksums();

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains("bx-candle:v2/BINANCE/BTCUSDT", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_day_the_month_file_lacks_comes_from_the_daily_file()
    {
        ThreeDays(withDaily: true);
        WriteChecksums();

        Assert.Equal((0, ""), await DataAsync());

        Assert.Equal(72, (await BarsAsync(SyntheticMarket.PerpBars)).Count);
    }

    [Fact]
    public async Task Two_files_that_disagree_about_an_hour_stop_with_2()
    {
        ThreeDays(withDaily: true);
        _binance.Add(_perpDay, [.. Day("2025-10-02"), Hour("2025-10-01T05", close: "123.00")]);
        WriteChecksums();

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains("2025-10-01T06:00", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_hours_are_reported_not_filled()
    {
        _binance.Add(_spotFile, Hour("2025-10-01T00", 1_000_000), Hour("2025-10-01T02", 1_000_000, low: "80.00"));
        WriteChecksums();
        using StringWriter output = new();

        Assert.Equal((0, ""), await DataAsync(output: output));

        Assert.Equal(2, (await BarsAsync(SyntheticMarket.SpotBars)).Count);
        Assert.Contains("1 hour missing: 2025-10-01T02:00Z", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("deepest fall in 4 hours 20.0%", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Record_writes_published_checksums_adds_daily_files_and_keeps_other_rows()
    {
        ThreeDays(withDaily: true);
        _binance.Add(_perpDay.Replace("10-02", "10-01", StringComparison.Ordinal), [.. Day("2025-10-01")]);
        await File.WriteAllTextAsync(Checksums, $"path,sha256,rows\n{_perpFile},0000,1\nspot/monthly/klines/ETHUSDT/1h/ETHUSDT-1h-2025-10.zip,abcd,744\n");

        Assert.Equal((0, ""), await DataAsync(arguments: "--record"));

        Assert.Equal(
            $"""
            path,sha256,rows
            {_perpDay},{_binance.Sha256(_perpDay)},24
            {_fundingFile},{_binance.Sha256(_fundingFile)},2
            {_perpFile},{_binance.Sha256(_perpFile)},48
            {_spotFile},{_binance.Sha256(_spotFile)},72
            spot/monthly/klines/ETHUSDT/1h/ETHUSDT-1h-2025-10.zip,abcd,744

            """.ReplaceLineEndings("\n"),
            await File.ReadAllTextAsync(Checksums));
        Assert.Equal(72, (await BarsAsync(SyntheticMarket.PerpBars)).Count);
    }

    [Fact]
    public async Task The_table_archive_covers_every_month_of_every_run()
    {
        // Runs of a year, started from October 2025 to January 2026, end in December 2026 at the latest: 15 months of 3 files.
        WriteRun("2025-10-01T01:00:00Z", "2026-10-01T00:00:00Z");
        Directory.CreateDirectory($"{Entry}/tables");
        await File.WriteAllTextAsync($"{Entry}/tables/checksums.csv", "path,sha256,rows\n");

        (int code, string errors) = await DataAsync(arguments: ["--table", "--to", "2026-01"]);

        Assert.Equal(2, code);
        Assert.Contains("45 files", errors, StringComparison.Ordinal);
        Assert.Contains("tables/checksums.csv", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recording_a_table_makes_its_folder_and_an_archive_per_coin()
    {
        WriteRun("2025-10-01T01:00:00Z", "2026-10-01T00:00:00Z");
        foreach (string file in _binance.Paths.ToArray())
        {
            foreach (int month in Enumerable.Range(11, 11))
            {
                string name = new DateTime(2025, 1, 1).AddMonths(month - 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                string hour = $"{name}-01T00";
                _binance.Add(file.Replace("2025-10", name, StringComparison.Ordinal), file == _fundingFile ? $"{Epoch(hour)},8,0.0001" : Hour(hour));
            }
        }

        _binance.Add(_spotFile.Replace("2025-10", "2026-09", StringComparison.Ordinal), Hour("2026-09-30T23", 1_000_000));
        _binance.Add(_perpFile.Replace("2025-10", "2026-09", StringComparison.Ordinal), Hour("2026-09-30T23"));

        Assert.Equal((0, ""), await DataAsync(arguments: ["--table", "--to", "2025-10", "--record"]));

        Assert.Equal(37, (await File.ReadAllLinesAsync($"{Entry}/tables/checksums.csv")).Length);
        Assert.Equal(14, (await new MarketArchive($"{Entry}/table-BTCUSDT").BarsAsync(CandleSeries.Parse(SyntheticMarket.SpotBars))).Count);
    }

    [Fact]
    public async Task The_archive_of_a_coin_that_has_left_ends_with_its_last_price()
    {
        // November is its last month and has one hour. Nothing is asked for after it, although the table goes on to January.
        WriteRun("2025-10-01T01:00:00Z", "2026-10-01T00:00:00Z");
        await File.WriteAllTextAsync($"{Entry}/instruments.csv", """
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee,to
            BTCUSDT,spot,2025-10,0.01,0.00001,0.20,0.20,0.001,0.001,2025-11
            BTCUSDT,perp,2025-10,0.01,0.001,0.01,0.01,0.0002,0.0005,2025-11
            """);
        foreach (string file in _binance.Paths.ToArray())
        {
            _binance.Add(file.Replace("2025-10", "2025-11", StringComparison.Ordinal), file == _fundingFile ? $"{Epoch("2025-11-01T00")},8,0.0001" : Hour("2025-11-01T00"));
        }

        Assert.Equal((0, ""), await DataAsync(arguments: ["--table", "--to", "2026-01", "--record"]));

        Assert.Equal(1 + 6, (await File.ReadAllLinesAsync($"{Entry}/tables/checksums.csv")).Length);
        IReadOnlyList<Bar> bars = await new MarketArchive($"{Entry}/table-BTCUSDT").BarsAsync(CandleSeries.Parse(SyntheticMarket.SpotBars));
        Assert.Equal((4, UnixNanos.Parse("2025-11-01T01:00:00Z")), (bars.Count, bars[^1].EventTime));
    }

    [Fact]
    public async Task The_archive_can_be_of_a_coin_from_another_sheet()
    {
        string sheet = await File.ReadAllTextAsync($"{Entry}/instruments.csv");
        await File.WriteAllTextAsync($"{Entry}/others.csv", sheet);
        await File.WriteAllTextAsync($"{Entry}/instruments.csv", sheet.Replace("BTC", "ETH", StringComparison.Ordinal));

        Assert.Equal((0, ""), await DataAsync(arguments: ["--coins", $"{Entry}/others.csv"]));

        Assert.Equal(3, (await BarsAsync(SyntheticMarket.SpotBars)).Count);
    }

    [Fact]
    public async Task A_table_of_another_sheet_has_archives_of_its_own()
    {
        // The same coin can be in two sheets, with other months or other terms.
        WriteRun("2025-10-01T01:00:00Z", "2025-11-01T00:00:00Z");
        File.Copy($"{Entry}/instruments.csv", $"{Entry}/others.csv");
        _binance.Add(_spotFile, Hour("2025-10-01T00"), Hour("2025-10-31T23"));
        _binance.Add(_perpFile, Hour("2025-10-01T00"), Hour("2025-10-31T23"));

        Assert.Equal((0, ""), await DataAsync(arguments: ["--table", "--to", "2025-10", "--coins", $"{Entry}/others.csv", "--record"]));

        Assert.True(Directory.Exists($"{Entry}/others-BTCUSDT"));
        Assert.False(Directory.Exists($"{Entry}/table-BTCUSDT"));
    }

    [Fact]
    public async Task A_contract_with_a_funding_rate_in_the_sheet_has_the_prices_of_the_coin()
    {
        // 25 hours, so the rate comes up at 00:00, 08:00 and 16:00 of the first day and at 00:00 of the second.
        WriteRun("2025-10-01T01:00:00Z", "2025-10-02T01:00:00Z");
        await File.WriteAllTextAsync($"{Entry}/instruments.csv", """
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee,funding
            BTCUSDT,spot,2025-10,0.01,0.00001,0.20,0.20,0.001,0.001,
            BTCUSDT,perp,2025-10,0.01,0.001,0.01,0.01,0.0002,0.0005,-0.0001
            """);
        _binance.Add(_spotFile, [Hour("2025-10-01T00", close: "100.50", volume: "7.123456"), .. Day("2025-10-01").Skip(1), Hour("2025-10-02T00")]);

        Assert.Equal((0, ""), await DataAsync(arguments: ["--record"]));

        IReadOnlyList<Bar> perp = await BarsAsync(SyntheticMarket.PerpBars);
        Assert.Equal((25, 100.50m, 7.123m), (perp.Count, perp[0].Close.Value, perp[0].Volume.Value));
        IReadOnlyList<FundingRateUpdate> funding = await new MarketArchive(Archive).FundingRatesAsync(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"));
        Assert.Equal(
            [(-0.0001m, UnixNanos.Parse("2025-10-01T00:00:00Z")), (-0.0001m, UnixNanos.Parse("2025-10-01T08:00:00Z")), (-0.0001m, UnixNanos.Parse("2025-10-01T16:00:00Z")), (-0.0001m, UnixNanos.Parse("2025-10-02T00:00:00Z"))],
            funding.Select(row => (row.Rate, row.EventTime)));
        Assert.Equal([$"{_spotFile},{_binance.Sha256(_spotFile)},25"], (await File.ReadAllLinesAsync(Checksums)).Where(line => line.EndsWith(",25", StringComparison.Ordinal)));
        Assert.DoesNotContain(_binance.Requests, path => path.StartsWith("futures/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_funding_rate_for_the_coin_itself_is_refused()
    {
        await File.WriteAllTextAsync($"{Entry}/instruments.csv", """
            symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee,funding
            BTCUSDT,spot,2025-10,0.01,0.00001,0.20,0.20,0.001,0.001,-0.0001
            BTCUSDT,perp,2025-10,0.01,0.001,0.01,0.01,0.0002,0.0005,-0.0001
            """);

        (int code, string errors) = await DataAsync();

        Assert.Equal(1, code);
        Assert.Contains("only a contract has funding", errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--table")]
    [InlineData("--table", "--to", "December")]
    [InlineData("--table", "--to", "2025-12", "--symbols", "SOLUSDT")]
    [InlineData("--config", "twice.json")]
    public async Task Options_that_make_no_sense_exit_with_1(params string[] arguments)
    {
        (int code, string errors) = await DataAsync(arguments: arguments);

        Assert.Equal(1, code);
        Assert.NotEmpty(errors);
        Assert.Empty(_binance.Requests);
    }

    [Fact]
    public async Task A_zip_with_two_files_is_refused()
    {
        _binance.AddRaw(_fundingFile, FakeBinance.Zip(("a.csv", "1,8,0\n"), ("b.csv", "1,8,0\n")));
        WriteChecksums();

        (int code, string errors) = await DataAsync();

        Assert.Equal(2, code);
        Assert.Contains(_fundingFile, errors, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nothing")]
    [InlineData("data")]
    [InlineData("data", "--config")]
    [InlineData("data", "--config", "missing.json")]
    [InlineData("data", "--config", "x.json", "--speed", "9")]
    public async Task Wrong_usage_exits_with_1_and_says_why(params string[] arguments)
    {
        using StringWriter errors = new();

        Assert.Equal(1, await new CommandLine { Out = TextWriter.Null, Errors = errors }.RunAsync(arguments));

        Assert.NotEmpty(errors.ToString());
    }

    private Task<(int Code, string Errors)> DataAsync(params string[] arguments) => DataAsync(_binance, null, arguments);

    private async Task<(int Code, string Errors)> DataAsync(FakeBinance? binance = null, TextWriter? output = null, params string[] arguments)
    {
        using StringWriter errors = new();
        CommandLine tool = new() { Http = binance ?? _binance, Out = output ?? TextWriter.Null, Errors = errors, RawFolder = $"{Entry}/raw", RetryPause = TimeSpan.Zero };
        int code = await tool.RunAsync(["data", "--config", $"{Entry}/run/backtest.json", .. arguments]);
        return (code, errors.ToString());
    }

    private async Task<IReadOnlyList<Bar>> BarsAsync(string series) => await new MarketArchive(Archive).BarsAsync(CandleSeries.Parse(series));

    /// <summary>October 1 to 3 in both markets; the monthly perpetual file has no second day.</summary>
    private void ThreeDays(bool withDaily)
    {
        WriteRun("2025-10-01T01:00:00Z", "2025-10-04T00:00:00Z");
        _binance.Add(_spotFile, [.. Day("2025-10-01"), .. Day("2025-10-02"), .. Day("2025-10-03")]);
        _binance.Add(_perpFile, [.. Day("2025-10-01"), .. Day("2025-10-03")]);
        if (withDaily)
        {
            _binance.Add(_perpDay, [.. Day("2025-10-02")]);
        }
    }

    /// <summary>The run sits one folder below the entry, like the comparison runs do.</summary>
    private void WriteRun(string start, string end)
    {
        Directory.CreateDirectory($"{Entry}/run");
        File.WriteAllText($"{Entry}/run/backtest.json", $$"""
            {
              "engine": { "runId": "data-test" },
              "venues": [],
              "data": [
                { "catalogPath": "{{Archive}}", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.PerpBars}}" },
                { "catalogPath": "{{Archive}}", "dataKind": "bars", "candleSeries": "{{SyntheticMarket.SpotBars}}" },
                { "catalogPath": "{{Archive}}", "dataKind": "funding", "marketKey": "bx-market:v2/BINANCE/BTCUSDT-PERP" }
              ],
              "strategies": [],
              "start": "{{start}}",
              "end": "{{end}}"
            }
            """);
    }

    private void WriteChecksums() =>
        File.WriteAllText(Checksums, "path,sha256,rows\n" + string.Concat(_binance.Paths.Order(StringComparer.Ordinal).Select(path => $"{path},{_binance.Sha256(path)},0\n")));

    private static IEnumerable<string> Day(string date) => Enumerable.Range(0, 24).Select(hour => Hour($"{date}T{hour:00}"));

    private static string Hour(string opens, int unitsPerSecond = 1_000, string open = "100.00", string high = "101.00", string low = "99.00", string close = "100.00", string volume = "5") =>
        string.Create(CultureInfo.InvariantCulture, $"{Epoch(opens) / 1_000 * unitsPerSecond},{open},{high},{low},{close},{volume}");

    /// <summary>Milliseconds since 1970 at the start of an hour such as <c>2025-10-01T00</c>.</summary>
    private static long Epoch(string hour) => DateTimeOffset.Parse($"{hour}:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
}
