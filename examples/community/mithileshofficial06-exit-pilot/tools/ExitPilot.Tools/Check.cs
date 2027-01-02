using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ExitPilot.Tools;

/// <summary>
/// Recalculates every receipt from the files that Bytex wrote about a run: fills.csv, funding.csv, module_charges.csv and accounts.csv.
/// It shares no calculation with the strategy, only the rules by which common costs are divided. Every amount must match to the cent.
/// </summary>
internal sealed class Check
{
    private const string Shared = "ALL";
    private const decimal Eth = 32m;
    private const decimal HalfCent = 0.0051m;
    private const int MostShown = 10;
    private const long SaleDelay = 30 * 60;

    private readonly Dictionary<string, Exit> _byDay = new(StringComparer.Ordinal);
    private readonly Dictionary<int, Exit> _byValidator = [];
    private readonly Dictionary<string, Exchange> _exchanges = Markets.Exchanges.ToDictionary(e => e, _ => new Exchange(), StringComparer.Ordinal);
    private readonly Dictionary<string, List<(long Time, decimal Total)>> _accounts = new(StringComparer.Ordinal);
    private readonly List<string> _problems = [];
    private decimal _onTheWay;
    private decimal _unclaimed;
    private int _compared;
    private (string Exchange, decimal Equity)? _writtenOff;

    public static Command Command()
    {
        Option<string> config = new("--config") { Description = "Configuration of the run", DefaultValueFactory = _ => $"{Options.Entry}/backtest.json" };
        Option<string?> result = new("--same-as") { Description = "A result.json. Compares it with the one of this run, without the time of day at which the runs took place" };
        Command command = new("check", "Recalculate every receipt of a finished run from Bytex's own report files.") { config, result };
        command.SetAction(parse => Math.Max(new Check().Run(parse.GetValue(config)!), parse.GetValue(result) is { } other ? Compare(parse.GetValue(config)!, other) : 0));
        return command;
    }

    private int Run(string config)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(config))!;
        string name = root["engine"]!["runId"]!.GetValue<string>();
        string folder = Path.Combine(root["outputDirectory"]!.GetValue<string>(), name);
        JsonNode settings = root["strategies"]![0]!["payload"]!;
        JsonNode wallet = root["venues"]![0]!;
        string payments = wallet["modules"]!.AsArray().Select(m => m!["parameters"]!["payments"]).First(p => p is not null)!.GetValue<string>();
        decimal start = Lists.Number(wallet["startingBalances"]![0]!.GetValue<string>().Split(' ')[0]);

        List<Row> receipts = [.. Read($"{folder}/receipts.csv")];
        Read(folder, Lists.ReadExits(settings["exits"]!.GetValue<string>()), receipts);
        Replay(folder);
        ILookup<int, Payment> paid = Lists.ReadPayments(payments).ToLookup(p => p.Validator);
        foreach (Row receipt in receipts)
        {
            Compare(receipt, paid[Lists.Int(receipt["validator"])]);
        }

        decimal end = _accounts.Values.Sum(a => a[^1].Total);
        decimal explained = receipts.Sum(r => _byDay[r["day"]].Difference) - _unclaimed;
        Expect(Math.Abs(end - start - explained) < 0.01m, $"The accounts changed by {end - start}, but the receipts explain {explained}.");
        Expect(_onTheWay == 0m, $"{_onTheWay} USDT never arrived.");

        foreach (string problem in _problems.Take(MostShown))
        {
            Console.WriteLine(problem);
        }

        Console.WriteLine(_problems.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{name}: {receipts.Count} receipts and {_compared} amounts match Bytex's files to the cent. The accounts went from {start:N2} to {end:N2} USDT, exactly the sum of all receipts{(_unclaimed == 0m ? string.Empty : $" less {_unclaimed:N2} without a receipt")}.")
            : $"{name}: {_problems.Count} differences.");
        Summary(receipts);
        return _problems.Count == 0 ? 0 : 1;
    }

    private static void Summary(List<Row> receipts)
    {
        List<Row> done = [.. receipts.Where(r => r["sold_utc"].Length > 0)];
        if (done.Count == 0)
        {
            return;
        }

        List<decimal> percent = [.. done.Select(r => Lists.Number(r["difference_percent"]))];
        double wait = done.Average(r => (Configs.Seconds(r["paid_utc"]) - Configs.Seconds(r["asked_utc"])) / 86_400.0);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Within 1% of the promise: {percent.Count(p => Math.Abs(p) <= 1m)} of {done.Count}, from {percent.Min():+0.00;-0.00}% to {percent.Max():+0.00;-0.00}%. Protected to the end: {done.Count(r => r["protection"] == Receipt.Kept)}. Average wait: {wait:0.0} days. Lost on a failed exchange: {done.Sum(r => Lists.Number(r["lost_on_failed_exchange"])):N2} USDT."));
    }

    private static int Compare(string config, string other)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(config))!;
        string own = Path.Combine(root["outputDirectory"]!.GetValue<string>(), root["engine"]!["runId"]!.GetValue<string>(), "result.json");
        JsonNode[] results = [.. new[] { own, other }.Select(path => JsonNode.Parse(File.ReadAllBytes(path))!)];
        foreach (JsonNode result in results)
        {
            foreach (string clock in (string[])["runStarted", "runFinished", "elapsedSeconds"])
            {
                result.AsObject().Remove(clock);
            }
        }

        bool same = JsonNode.DeepEquals(results[0], results[1]);
        Console.WriteLine($"{own} and {other} {(same ? "are the same, except for the time of day at which the runs took place" : "are different")}.");
        return same ? 0 : 1;
    }

    private void Read(string folder, IReadOnlyList<ExitEntry> exits, List<Row> receipts)
    {
        foreach (Row receipt in receipts)
        {
            int validator = Lists.Int(receipt["validator"]);
            ExitEntry entry = exits.First(e => e.Day == receipt["day"] && e.Validator == validator);
            Exit exit = new(entry);
            _byDay.Add(entry.Day, exit);
            _byValidator.Add(validator, exit);
        }

        foreach (Row row in Read($"{folder}/accounts.csv").Where(r => r["Currency"] == "USDT"))
        {
            string account = row["AccountId"].Split('-')[0];
            if (!_accounts.TryGetValue(account, out List<(long, decimal)>? rows))
            {
                _accounts.Add(account, rows = []);
            }

            rows.Add((row.Time("Timestamp"), Lists.Number(row["Total"])));
        }
    }

    // Bytex books the charges of its modules first, then the fills, then the funding of the same moment.
    private void Replay(string folder)
    {
        SortedDictionary<long, (List<Row> Charges, List<Row> Fills, List<Row> Funding)> moments = [];
        (List<Row> Charges, List<Row> Fills, List<Row> Funding) At(long time)
        {
            if (!moments.TryGetValue(time, out (List<Row> Charges, List<Row> Fills, List<Row> Funding) moment))
            {
                moments.Add(time, moment = ([], [], []));
            }

            return moment;
        }

        foreach (Row row in Read($"{folder}/module_charges.csv"))
        {
            At(row.Time("Timestamp")).Charges.Add(row);
        }

        foreach (Row row in Read($"{folder}/fills.csv"))
        {
            At(row.Time("EventTime")).Fills.Add(row);
        }

        foreach (Row row in Read($"{folder}/funding.csv"))
        {
            At(row.Time("Timestamp")).Funding.Add(row);
        }

        foreach ((long time, (List<Row> charges, List<Row> fills, List<Row> funding)) in moments)
        {
            charges.ForEach(c => Charge(time, c["Currency"], Lists.Number(c["Amount"]), c["Reason"]));
            Leave(time);
            fills.ForEach(f => Fill(time, f));
            funding.ForEach(Fund);
            LastOneOut(time);
        }
    }

    // ----- Charges of the payout lock and the transfer desk -----

    private void Charge(long time, string currency, decimal amount, string reason)
    {
        if (reason.StartsWith("validator ", StringComparison.Ordinal))
        {
            Exit exit = _byValidator[Lists.Int(reason["validator ".Length..reason.IndexOf(':', StringComparison.Ordinal)])];
            if (currency == "USDT")
            {
                exit.EntryFee -= amount;
            }
            else if (amount < 0m)
            {
                exit.Queued -= amount;
            }
            else
            {
                exit.Returned += amount;
                exit.PaidAt = time;
                exit.Block = Lists.Long(reason[(reason.LastIndexOf(' ') + 1)..]);
            }

            return;
        }

        int colon = reason.IndexOf(':', StringComparison.Ordinal);
        string purpose = reason[..colon];
        string[] words = reason[(colon + 2)..].Split(' ');
        switch (words)
        {
            case ["fee", "for", string from, "to", string to]:
                TransferFee(purpose, from == Markets.Wallet ? to : from, -amount);
                break;
            case ["lost", "between", string from, "and", string to]:
                _onTheWay += amount;
                _exchanges[from == Markets.Wallet ? to : from].LostOnTheWay -= amount;
                break;
            case ["everything", "on", string failed, ..]:
                _writtenOff = (failed, -amount);
                break;
            case [string from, "to", _] when from == Markets.Wallet || _exchanges.ContainsKey(from):
            case ["handed", "over", ..]:
                _onTheWay += amount;
                break;
        }
    }

    private void TransferFee(string purpose, string name, decimal fee)
    {
        Exchange exchange = _exchanges[name];
        if (purpose.StartsWith("exit of ", StringComparison.Ordinal))
        {
            Exit exit = _byDay[purpose["exit of ".Length..purpose.IndexOf(',', StringComparison.Ordinal)]];
            exit.Started = true;
            if (!purpose.EndsWith("way home", StringComparison.Ordinal) || exchange.WayHome != exit)
            {
                exit.Transfers += fee;
            }

            exchange.WayHome = purpose.EndsWith("way home", StringComparison.Ordinal) ? null : exchange.WayHome;
            return;
        }

        if (exchange.WayHome is not null)
        {
            // The last exit on this exchange has already paid for this trip.
            exchange.WayHome = null;
            return;
        }

        Divide(name, fee, (exit, amount) => exit.Transfers += amount);
    }

    // ----- Fills and funding -----

    private void Fill(long time, Row row)
    {
        string[] id = row["ClientOrderId"].Split('-');
        decimal quantity = Lists.Number(row["LastQty"]);
        decimal price = Lists.Number(row["LastPx"]);
        decimal fee = Lists.Number(row["Commission"].Split(' ')[0]);
        string market = row["MarketKey"].Split('/')[1];
        if (id[0] != Shared && !int.TryParse(id[0], out _))
        {
            ClosedByExchange(_exchanges[market], quantity, price, fee);
            return;
        }

        if (market == Markets.Wallet)
        {
            Exit owner = _byValidator[Lists.Int(id[0])];
            if (id[1] == "ENTRY")
            {
                owner.Price = price;
                owner.Promised += quantity * price;
                owner.EntryFee += fee;
                owner.AskedAt = time;
            }
            else
            {
                owner.Sale += quantity * price;
                owner.SaleFee += fee;
                owner.Sold += quantity;
                owner.SoldAt = time;
            }

            return;
        }

        Exchange exchange = _exchanges[market];
        exchange.Book(row["Side"] == "Sell" ? quantity : -quantity, price);
        switch (id[1])
        {
            case "SHORT":
                Exit seller = _byValidator[Lists.Int(id[0])];
                seller.ShortFees += fee;
                seller.On(market).Open(quantity, price);
                break;
            case "COVER":
                Exit buyer = _byValidator[Lists.Int(id[0])];
                buyer.ShortFees += fee;
                buyer.Gain += buyer.On(market).Close(quantity, price);
                break;
            case "RESETBUY":
            case "RESETSELL":
                Divide(market, fee, (exit, amount) => exit.ShortFees += amount);
                decimal bought = id[1] == "RESETBUY" ? quantity : -quantity;
                exchange.Gap += bought;
                exchange.GapCash -= bought * price;
                if (exchange.Gap == 0m)
                {
                    Divide(market, exchange.GapCash, (exit, amount) => exit.Gain += amount);
                    exchange.GapCash = 0m;
                }

                break;
            default:
                // A stop order: everybody loses the same part of the short.
                Divide(market, fee, (exit, amount) => exit.ShortFees += amount);
                Divide(market, quantity, (exit, amount) => exit.Gain += exit.On(market).Close(amount, price));
                break;
        }
    }

    private void Fund(Row row)
    {
        string market = row["MarketKey"].Split('/')[1];
        decimal quantity = -Lists.Number(row["Quantity"]);
        Expect(quantity == _exchanges[market].Quantity, $"{row["Timestamp"]}: {market} paid funding for {quantity} ETH, but {_exchanges[market].Quantity} ETH were open.");
        Divide(market, Lists.Number(row["Amount"]), (exit, amount) => exit.Funding += amount);
    }

    // ----- A failed exchange -----

    private void Leave(long time)
    {
        if (_writtenOff is not { } writtenOff)
        {
            return;
        }

        _writtenOff = null;
        (string name, decimal equity) = writtenOff;
        Exchange exchange = _exchanges[name];
        decimal balance = _accounts[name].Last(r => r.Time < time).Total;

        // The written-off money is the balance plus the open gain of the short, and that gives the price at that moment.
        exchange.Failed = exchange.Quantity == 0m ? 0m : exchange.Average - ((equity - balance) / exchange.Quantity);
        exchange.Owners = Owners(name);
        Lose(exchange, equity + exchange.LostOnTheWay);
        foreach ((Exit exit, _) in exchange.Owners)
        {
            Position position = exit.On(name);
            exit.Gain += position.Close(position.Held, exchange.Failed.Value);
        }
    }

    private void ClosedByExchange(Exchange exchange, decimal quantity, decimal price, decimal fee) =>
        Lose(exchange, fee + (quantity * (price - exchange.Failed!.Value)));

    private void Lose(Exchange exchange, decimal lost)
    {
        _unclaimed += exchange.Owners.Count == 0 ? lost : 0m;
        foreach ((Exit exit, decimal share) in exchange.Owners)
        {
            exit.Lost += lost * share;
        }
    }

    // ----- Shared costs -----

    // By the size of the short. When nobody has one there, in equal parts between the exits that are still waiting.
    private IReadOnlyList<(Exit Exit, decimal Share)> Owners(string market)
    {
        List<Exit> holders = [.. _byDay.Values.Where(e => e.On(market).Held > 0m)];
        decimal total = holders.Sum(e => e.On(market).Held);
        if (holders.Count > 0)
        {
            return [.. holders.Select(e => (e, e.On(market).Held / total))];
        }

        List<Exit> waiting = [.. _byDay.Values.Where(e => e is { Started: true, Finished: false })];
        return [.. waiting.Select(e => (e, 1m / waiting.Count))];
    }

    private void Divide(string market, decimal amount, Action<Exit, decimal> add)
    {
        IReadOnlyList<(Exit Exit, decimal Share)> owners = Owners(market);
        _unclaimed += owners.Count == 0 ? amount : 0m;
        foreach ((Exit exit, decimal share) in owners)
        {
            add(exit, amount * share);
        }
    }

    /// <summary>The last exit that leaves an exchange pays for the way home of the money there.</summary>
    private void LastOneOut(long time)
    {
        foreach (Exit exit in _byDay.Values.Where(e => e is { Started: true, Finished: false, Sold: > 0m } && e.Sold == e.ToSell && Markets.Exchanges.All(m => e.On(m).Held == 0m)))
        {
            exit.Finished = true;
            foreach ((string name, Exchange exchange) in _exchanges.Where(e => e.Value.Failed is null && e.Value.WayHome is null && e.Value.Quantity == 0m))
            {
                if (_byDay.Values.All(e => !e.Started || e.Sold > 0m) && _accounts[name].Last(r => r.Time <= time).Total > 2m)
                {
                    exchange.WayHome = exit;
                    exit.Transfers += 1m;
                }
            }
        }
    }

    // ----- Comparison -----

    private void Compare(Row receipt, IEnumerable<Payment> payments)
    {
        Exit exit = _byDay[receipt["day"]];
        void Same(string column, decimal expected)
        {
            _compared++;
            Expect(Math.Abs(Lists.Number(receipt[column]) - expected) < HalfCent, string.Create(CultureInfo.InvariantCulture, $"{exit.Entry.Day}, {column}: the receipt says {receipt[column]}, Bytex's files give {expected:0.0000}."));
        }

        void Time(string column, long expected) =>
            Expect(receipt[column] == Lists.Utc(expected), $"{exit.Entry.Day}, {column}: the receipt says {receipt[column]}, but it was {Lists.Utc(expected)}.");

        Same("promised_price", exit.Price);
        Same("promised", exit.Promised);
        Same("sale", exit.Sale);
        Same("sale_fee", exit.SaleFee);
        Same("short_gain", exit.Gain);
        Same("funding", exit.Funding);
        Same("short_fees", exit.ShortFees);
        Same("transfers", exit.Transfers);
        Same("lost_on_failed_exchange", exit.Lost);
        Same("delivered", exit.Delivered);
        Same("difference", exit.Difference);
        Same("difference_percent", 100m * exit.Difference / exit.Promised);
        Same("without_protection", exit.Sale - exit.SaleFee);

        Time("asked_utc", exit.Entry.Asked);
        Time("unlock_utc", exit.Entry.Unlock);
        Time("sold_utc", exit.SoldAt);
        Payment payout = payments.First(p => p.Time >= exit.Entry.Unlock && p.Eth >= Eth / 2m);
        Time("paid_utc", payout.Time);
        Expect(exit.AskedAt == exit.Entry.Asked, $"{exit.Entry.Day}: the promise was not made in the second of the exit.");
        Expect(exit is { EntryFee: 0m, Queued: Eth } && exit.Returned == Math.Min(Eth, payout.Eth) && exit.Sold == exit.ToSell, $"{exit.Entry.Day}: the ETH did not go into the queue and come back completely.");
        Expect(exit.Block == payout.Block && exit.PaidAt >= payout.Time, $"{exit.Entry.Day}: the ETH came back before Ethereum paid.");
        Expect(exit.SoldAt >= payout.Time + SaleDelay, $"{exit.Entry.Day}: the ETH was sold too early.");
    }

    private void Expect(bool condition, string problem)
    {
        if (!condition)
        {
            _problems.Add(problem);
        }
    }

    // ----- Files -----

    private static IEnumerable<Row> Read(string path)
    {
        using StreamReader reader = new(path);
        List<string> header = Split(reader.ReadLine() ?? throw new InvalidDataException($"{path} is empty."));
        while (reader.ReadLine() is { } line)
        {
            List<string> cells = Split(line);
            yield return new Row(header.Zip(cells).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal));
        }
    }

    private static List<string> Split(string line)
    {
        List<string> cells = [];
        StringBuilder cell = new();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
        return cells;
    }

    private sealed class Row(Dictionary<string, string> cells)
    {
        public string this[string column] => cells[column];

        public long Time(string column) => Configs.Seconds(cells[column]);
    }

    /// <summary>What one exit has open on one exchange.</summary>
    private sealed class Position
    {
        private decimal _soldFor;

        public decimal Held { get; private set; }

        public void Open(decimal quantity, decimal price)
        {
            Held += quantity;
            _soldFor += quantity * price;
        }

        /// <summary>Closes a part at the average price of the whole and returns the gain.</summary>
        public decimal Close(decimal quantity, decimal price)
        {
            if (Held == 0m)
            {
                return 0m;
            }

            decimal part = quantity >= Held ? _soldFor : _soldFor * quantity / Held;
            _soldFor -= part;
            Held = Math.Max(0m, Held - quantity);
            return part - (quantity * price);
        }
    }

    /// <summary>The whole short on one exchange, as Bytex keeps it.</summary>
    private sealed class Exchange
    {
        public decimal Quantity { get; private set; }

        public decimal Average { get; private set; }

        public decimal Gap { get; set; }

        public decimal GapCash { get; set; }

        /// <summary>The exit that has already paid for the way home.</summary>
        public Exit? WayHome { get; set; }

        /// <summary>Price at the moment of the failure.</summary>
        public decimal? Failed { get; set; }

        public decimal LostOnTheWay { get; set; }

        public IReadOnlyList<(Exit Exit, decimal Share)> Owners { get; set; } = [];

        public void Book(decimal sold, decimal price)
        {
            Average = sold > 0m ? ((Quantity * Average) + (sold * price)) / (Quantity + sold) : Average;
            Quantity += sold;
        }
    }

    private sealed class Exit(ExitEntry entry)
    {
        private readonly Dictionary<string, Position> _positions = Markets.Exchanges.ToDictionary(e => e, _ => new Position(), StringComparer.Ordinal);

        public ExitEntry Entry { get; } = entry;

        public bool Started { get; set; }

        public bool Finished { get; set; }

        public decimal Price { get; set; }

        public decimal Promised { get; set; }

        public decimal EntryFee { get; set; }

        public decimal Queued { get; set; }

        public decimal Returned { get; set; }

        /// <summary>What came back, in the steps of 0.0001 ETH that the market trades.</summary>
        public decimal ToSell => Math.Round(Returned, 4, MidpointRounding.ToZero);

        public long Block { get; set; }

        public long AskedAt { get; set; }

        public long PaidAt { get; set; }

        public long SoldAt { get; set; }

        public decimal Sold { get; set; }

        public decimal Sale { get; set; }

        public decimal SaleFee { get; set; }

        public decimal Gain { get; set; }

        public decimal Funding { get; set; }

        public decimal ShortFees { get; set; }

        public decimal Transfers { get; set; }

        public decimal Lost { get; set; }

        public decimal Delivered => Sale - SaleFee + Gain + Funding - ShortFees - Transfers - Lost;

        public decimal Difference => Delivered - Promised;

        public Position On(string exchange) => _positions[exchange];
    }
}
