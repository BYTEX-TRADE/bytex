using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Parquet;
using Parquet.Schema;

namespace ExitPilot.Tools;

/// <summary>Reads exits, unlock times, the payout line and payments from public copies of Ethereum. Nothing is sent except the questions.</summary>
internal sealed class Chain : IDisposable
{
    private const long Genesis = 1_606_824_023;
    private const long SecondsPerSlot = 12;
    private const long SecondsPerEpoch = 384;
    private const long GweiPerEth = 1_000_000_000;
    private const int Attempts = 12;
    private const int Parallel = 6;
    private const int IdsPerQuestion = 40;
    private const int ProgressStep = 10;
    private const string BeaconNode = "https://ethereum-beacon-api.publicnode.com/eth/v1/beacon/states/finalized/validators?id=";
    private const string ExitRecords = "https://data.ethpandaops.io/xatu/mainnet/databases/default/canonical_beacon_block_voluntary_exit";

    private static readonly string[] Nodes =
        ["https://ethereum-rpc.publicnode.com", "https://eth.drpc.org", "https://rpc.mevblocker.io"];

    private readonly HttpClient _http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(40) };
    private readonly Dictionary<long, Block> _blocks = [];
    private readonly int[] _asked = new int[Nodes.Length];
    private readonly int[] _failed = new int[Nodes.Length];
    private int _question;
    private int _done;

    private sealed record Block(long Number, long Time, IReadOnlyList<Payment> Payments)
    {
        public int First => Payments[0].Validator;

        public int Last => Payments[^1].Validator;
    }

    public static Command Command()
    {
        Command command = new("chain", "Read the lists of this entry again from public Ethereum data.");
        command.Subcommands.Add(ExitsCommand());
        command.Subcommands.Add(LineCommand());
        command.Subcommands.Add(PaymentsCommand());
        return command;
    }

    public void Dispose() => _http.Dispose();

    private static Command ExitsCommand()
    {
        Option<string> from = new("--from") { Description = "First day, as 2025-07-25", DefaultValueFactory = _ => "2025-07-25" };
        Option<int> days = new("--days") { Description = "Number of days", DefaultValueFactory = _ => 100 };
        Option<string> output = new("--output") { Description = "CSV file to write", DefaultValueFactory = _ => $"{Options.DataFolder}/exits.csv" };
        Command command = new("exits", "For each day: the first block with the most exits, its validators and their unlock times.") { from, days, output };
        command.SetAction(async (parse, ct) =>
        {
            using Chain chain = new();
            List<ExitEntry> exits = [];
            DateOnly first = DateOnly.ParseExact(parse.GetValue(from)!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (int i = 0; i < parse.GetValue(days); i++)
            {
                exits.AddRange(await chain.ExitsAsync(first.AddDays(i), ct).ConfigureAwait(false));
            }

            Lists.WriteExits(parse.GetValue(output)!, exits);
            Console.WriteLine($"{exits.Count} exits written to {parse.GetValue(output)}.");
            return 0;
        });
        return command;
    }

    private static Command LineCommand()
    {
        Option<long> from = new("--from") { Description = "First block", DefaultValueFactory = _ => 17_035_000 };
        Option<long> to = new("--to") { Description = "Last block", DefaultValueFactory = _ => 26_746_645 };
        Option<int> step = new("--step") { Description = "Blocks between two readings; 895 blocks are three hours", DefaultValueFactory = _ => 895 };
        Option<string> output = new("--output") { Description = "CSV file to write", DefaultValueFactory = _ => $"{Options.DataFolder}/payout-line.csv" };
        Option<bool> update = new("--update") { Description = "Keep the readings of this entry and add those since then, up to the newest block" };
        Command command = new("line", "Read which validators were paid, one block every three hours.") { from, to, step, update, output };
        command.SetAction(async (parse, ct) =>
        {
            using Chain chain = new();
            IReadOnlyList<LineReading> known = parse.GetValue(update) ? Lists.ReadLine(Options.List("payout-line.csv")) : [];
            long first = known.Count > 0 ? known[^1].Block + parse.GetValue(step) : parse.GetValue(from);
            long last = known.Count > 0 ? await chain.NewestAsync(ct).ConfigureAwait(false) : parse.GetValue(to);
            List<long> numbers = [];
            for (long number = first; number <= last; number += parse.GetValue(step))
            {
                numbers.Add(number);
            }

            if (known.Count > 0 && numbers.Count > 0 && numbers[^1] < last)
            {
                numbers.Add(last);
            }

            LineReading[] line = await chain.MapAsync(numbers, async number =>
            {
                Block block = await chain.BlockAsync(number, ct).ConfigureAwait(false);
                return new LineReading(block.Number, block.Time, block.First, block.Last);
            }, ct).ConfigureAwait(false);
            Lists.WriteLine(parse.GetValue(output)!, [.. known, .. line]);
            Console.WriteLine($"{known.Count + line.Length} readings written to {parse.GetValue(output)}, {line.Length} of them new.");
            return 0;
        });
        return command;
    }

    private static Command PaymentsCommand()
    {
        Option<string> exits = new("--exits") { Description = "List of exits", DefaultValueFactory = _ => Options.List("exits.csv") };
        Option<string> output = new("--output") { Description = "CSV file to write", DefaultValueFactory = _ => $"{Options.DataFolder}/payments.csv" };
        Option<string> readings = new("--line") { Description = "Readings of the payout line, up to the payouts", DefaultValueFactory = _ => Options.List("payout-line.csv") };
        Option<bool> all = new("--all") { Description = "Every validator of the list, not only the picks" };
        Command command = new("payments", "Find every payment to the picked validators, from the exit to the payout.") { exits, readings, output, all };
        command.SetAction(async (parse, ct) =>
        {
            using Chain chain = new();
            IReadOnlyList<LineReading> line = Lists.ReadLine(parse.GetValue(readings)!);
            List<ExitEntry> wanted = [];
            foreach (IGrouping<string, ExitEntry> day in Lists.ReadExits(parse.GetValue(exits)!).GroupBy(e => e.Day))
            {
                List<ExitEntry> group = [.. day];
                int pick = parse.GetValue(all) ? 0 : new PayoutLine(line, group[0].Asked).Choose([.. group.Select(e => (e.Validator, e.Unlock))]).Validator;
                wanted.AddRange(group.Where(e => parse.GetValue(all) || e.Validator == pick));
            }

            IReadOnlyList<Payment>[] found = await chain.MapAsync(wanted, exit => chain.PaymentsAsync(exit, line, ct), ct).ConfigureAwait(false);
            Lists.WritePayments(parse.GetValue(output)!, found.SelectMany(p => p));
            Console.WriteLine($"{wanted.Count} validators, {found.Sum(p => p.Count)} payments written to {parse.GetValue(output)}.");
            return 0;
        });
        return command;
    }

    private async Task<IReadOnlyList<ExitEntry>> ExitsAsync(DateOnly day, CancellationToken ct)
    {
        string name = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        byte[] file = await AskAsync(() => _http.GetByteArrayAsync(new Uri(string.Create(CultureInfo.InvariantCulture, $"{ExitRecords}/{day.Year}/{day.Month}/{day.Day}.parquet")), ct), ct).ConfigureAwait(false);
        List<(long Slot, int Validator)> rows = await ReadExitRecordsAsync(file, ct).ConfigureAwait(false);

        // Several observers report the same exit, so every validator counts once in its block.
        List<(long Slot, List<int> Validators)> blocks = [.. rows.Distinct().GroupBy(r => r.Slot).OrderBy(g => g.Key).Select(g => (g.Key, g.Select(r => r.Validator).Order().ToList()))];
        int most = blocks.Max(b => b.Validators.Count);
        (long slot, List<int> validators) = blocks.First(b => b.Validators.Count == most);
        Dictionary<int, long> unlocks = await UnlocksAsync(validators, ct).ConfigureAwait(false);
        return [.. validators.Select(v => new ExitEntry(name, slot, Genesis + (SecondsPerSlot * slot), v, unlocks[v]))];
    }

    private static async Task<List<(long Slot, int Validator)>> ReadExitRecordsAsync(byte[] file, CancellationToken ct)
    {
        using MemoryStream stream = new(file);
        await using ParquetReader reader = await ParquetReader.CreateAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        DataField slot = reader.Schema.GetDataFields().Single(f => f.Name == "slot");
        DataField validator = reader.Schema.GetDataFields().Single(f => f.Name == "voluntary_exit_message_validator_index");
        List<(long, int)> rows = [];
        for (int i = 0; i < reader.RowGroupCount; i++)
        {
            using ParquetRowGroupReader group = reader.OpenRowGroupReader(i);
            uint[] slots = new uint[group.RowCount];
            uint[] validators = new uint[group.RowCount];
            await group.ReadAsync<uint>(slot, slots, null, ct).ConfigureAwait(false);
            await group.ReadAsync<uint>(validator, validators, null, ct).ConfigureAwait(false);
            rows.AddRange(slots.Zip(validators, (s, v) => ((long)s, checked((int)v))));
        }

        return rows;
    }

    private async Task<Dictionary<int, long>> UnlocksAsync(IReadOnlyList<int> validators, CancellationToken ct)
    {
        Dictionary<int, long> unlocks = [];
        foreach (int[] part in validators.Chunk(IdsPerQuestion))
        {
            using JsonDocument answer = await AskAsync(() => GetJsonAsync(BeaconNode + string.Join(',', part), ct), ct).ConfigureAwait(false);
            foreach (JsonElement entry in answer.RootElement.GetProperty("data").EnumerateArray())
            {
                long epoch = Lists.Long(entry.GetProperty("validator").GetProperty("withdrawable_epoch").GetString()!);
                unlocks[Lists.Int(entry.GetProperty("index").GetString()!)] = Genesis + (SecondsPerEpoch * epoch);
            }
        }

        return unlocks;
    }

    // Every turn of the line at this validator between the exit and its payout. Turns without a payment are left out.
    private async Task<IReadOnlyList<Payment>> PaymentsAsync(ExitEntry exit, IReadOnlyList<LineReading> line, CancellationToken ct)
    {
        List<Payment> payments = [];
        for (int i = 0; i + 1 < line.Count; i++)
        {
            LineReading from = line[i];
            LineReading to = line[i + 1];
            bool turn = to.Last >= from.Last ? from.Last < exit.Validator && exit.Validator <= to.Last : exit.Validator > from.Last || exit.Validator <= to.Last;
            if (to.Time < exit.Asked || !turn)
            {
                continue;
            }

            if (await FindAsync(exit.Validator, from, to, ct).ConfigureAwait(false) is not { } payment || payment.Time < exit.Asked)
            {
                continue;
            }

            payments.Add(payment);
            if (PayoutLock.IsPayout(payment, exit.Unlock))
            {
                return payments;
            }
        }

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Validator {exit.Validator} had not been paid at the last reading, {Lists.Utc(line[^1].Time)} UTC."));
        return payments;
    }

    private async Task<Payment?> FindAsync(int validator, LineReading from, LineReading to, CancellationToken ct)
    {
        long low = from.Block;
        long high = to.Block;
        int lowNumber = from.Last;
        int highNumber = to.Last;
        while (high - low > 1)
        {
            // The line moves evenly, so the block can be guessed. Where a new lap starts, halving is safer.
            long guess = highNumber > lowNumber && validator > lowNumber
                ? low + ((high - low) * (validator - lowNumber) / (highNumber - lowNumber))
                : (low + high) / 2;
            guess = Math.Clamp(guess, low + 1, high - 1);
            Block block = await BlockAsync(guess, ct).ConfigureAwait(false);
            if (block.Payments.FirstOrDefault(p => p.Validator == validator) is { } found)
            {
                return found;
            }

            int last = block.Last;
            bool reached = validator > from.Last ? last >= validator || last < from.Last : last >= validator && last < from.Last;
            if (reached)
            {
                high = guess;
                highNumber = last;
            }
            else
            {
                low = guess;
                lowNumber = last;
            }
        }

        foreach (long number in (long[])[high, high - 1, high + 1])
        {
            Block block = await BlockAsync(number, ct).ConfigureAwait(false);
            if (block.Payments.FirstOrDefault(p => p.Validator == validator) is { } payment)
            {
                return payment;
            }
        }

        return null;
    }

    /// <summary>A few minutes behind the newest block, so that every node knows it.</summary>
    private Task<long> NewestAsync(CancellationToken ct) => AskAsync(async () =>
    {
        object question = new { jsonrpc = "2.0", id = 1, method = "eth_blockNumber", @params = Array.Empty<object>() };
        using HttpResponseMessage response = await _http.PostAsJsonAsync(Nodes[0], question, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using JsonDocument answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return Hex(answer.RootElement.GetProperty("result")) - 32;
    }, ct);

    private async Task<Block> BlockAsync(long number, CancellationToken ct)
    {
        lock (_blocks)
        {
            if (_blocks.TryGetValue(number, out Block? known))
            {
                return known;
            }
        }

        Block block = await AskAsync(async () =>
        {
            int turn = (Interlocked.Increment(ref _question) & int.MaxValue) % Nodes.Length;
            string node = Nodes[turn];
            Interlocked.Increment(ref _asked[turn]);
            Interlocked.Increment(ref _failed[turn]);
            object question = new { jsonrpc = "2.0", id = 1, method = "eth_getBlockByNumber", @params = new object[] { "0x" + number.ToString("x", CultureInfo.InvariantCulture), false } };
            using HttpResponseMessage response = await _http.PostAsJsonAsync(node, question, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using JsonDocument answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            if (!answer.RootElement.TryGetProperty("result", out JsonElement result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("withdrawals", out JsonElement paid) || paid.GetArrayLength() == 0)
            {
                throw new HttpRequestException($"{node} has no payments for block {number.ToString(CultureInfo.InvariantCulture)}.");
            }

            Interlocked.Decrement(ref _failed[turn]);
            long time = Hex(result.GetProperty("timestamp"));
            return new Block(number, time, [.. paid.EnumerateArray().Select(p =>
                new Payment((int)Hex(p.GetProperty("validatorIndex")), number, time, (decimal)Hex(p.GetProperty("amount")) / GweiPerEth))]);
        }, ct).ConfigureAwait(false);
        lock (_blocks)
        {
            _blocks[number] = block;
        }

        return block;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        await using Stream stream = await _http.GetStreamAsync(new Uri(url), ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<TOut[]> MapAsync<TIn, TOut>(IReadOnlyList<TIn> items, Func<TIn, Task<TOut>> work, CancellationToken ct)
    {
        TOut[] results = new TOut[items.Count];
        await System.Threading.Tasks.Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = ct },
            async (i, _) =>
            {
                results[i] = await work(items[i]).ConfigureAwait(false);
                if (Interlocked.Increment(ref _done) % ProgressStep == 0)
                {
                    Console.WriteLine($"{_done} of {items.Count}. {string.Join(", ", Nodes.Select((node, n) => $"{new Uri(node).Host}: {_asked[n]} questions, {_failed[n]} without an answer"))}");
                }
            }).ConfigureAwait(false);
        return results;
    }

    // Public nodes refuse a question now and then. The next attempt goes to another node after a short pause.
    private static async Task<T> AskAsync<T>(Func<Task<T>> ask, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await ask().ConfigureAwait(false);
            }
            catch (Exception e) when (attempt < Attempts && !ct.IsCancellationRequested && e is HttpRequestException or JsonException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static long Hex(JsonElement value) => long.Parse(value.GetString().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
