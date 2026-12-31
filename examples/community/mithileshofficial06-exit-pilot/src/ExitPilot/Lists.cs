using System.Globalization;

namespace ExitPilot;

/// <summary>One validator that asked to leave Ethereum. Times are Unix seconds, UTC.</summary>
/// <param name="Day">Day of the exit, used as the name of the group of validators that left in the same block.</param>
/// <param name="Slot">Slot of the block that accepted the exit.</param>
/// <param name="Asked">Moment at which the exit was accepted.</param>
/// <param name="Validator">Number of the validator.</param>
/// <param name="Unlock">Moment at which its ETH unlocks. Ethereum fixes it when it accepts the exit.</param>
public sealed record ExitEntry(string Day, long Slot, long Asked, int Validator, long Unlock);

/// <summary>A payment from Ethereum to a validator's owner. Small ones are rewards, the large one is the payout.</summary>
public sealed record Payment(int Validator, long Block, long Time, decimal Eth);

/// <summary>Where the payout line stood in one block: the first and the last validator paid in it.</summary>
public sealed record LineReading(long Block, long Time, int First, int Last);

/// <summary>Reads and writes the CSV lists of this entry.</summary>
public static class Lists
{
    public const string ExitHeader = "day,slot,asked,asked_utc,validator,unlock,unlock_utc";
    public const string PaymentHeader = "validator,block,time,time_utc,eth";
    public const string LineHeader = "block,time,first_validator,last_validator";

    /// <summary>A Unix time as text, always in UTC.</summary>
    public static string Utc(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static IReadOnlyList<ExitEntry> ReadExits(string path) =>
        [.. Rows(path, ExitHeader).Select(c => new ExitEntry(c[0], Long(c[1]), Long(c[2]), Int(c[4]), Long(c[5])))];

    public static IReadOnlyList<Payment> ReadPayments(string path) =>
        [.. Rows(path, PaymentHeader).Select(c => new Payment(Int(c[0]), Long(c[1]), Long(c[2]), Number(c[4])))];

    public static IReadOnlyList<LineReading> ReadLine(string path) =>
        [.. Rows(path, LineHeader).Select(c => new LineReading(Long(c[0]), Long(c[1]), Int(c[2]), Int(c[3])))];

    public static void WriteExits(string path, IEnumerable<ExitEntry> exits) => Write(path, ExitHeader, exits.Select(e =>
        string.Create(CultureInfo.InvariantCulture, $"{e.Day},{e.Slot},{e.Asked},{Utc(e.Asked)},{e.Validator},{e.Unlock},{Utc(e.Unlock)}")));

    public static void WritePayments(string path, IEnumerable<Payment> payments) => Write(path, PaymentHeader, payments.Select(p =>
        string.Create(CultureInfo.InvariantCulture, $"{p.Validator},{p.Block},{p.Time},{Utc(p.Time)},{p.Eth:0.000000000}")));

    public static void WriteLine(string path, IEnumerable<LineReading> line) => Write(path, LineHeader, line.Select(r =>
        string.Create(CultureInfo.InvariantCulture, $"{r.Block},{r.Time},{r.First},{r.Last}")));

    /// <summary>The rows of a CSV file without quotes. Stops when the header isn't the expected one.</summary>
    public static IEnumerable<string[]> Rows(string path, string header)
    {
        using StreamReader reader = new(path);
        string? first = reader.ReadLine();
        if (!string.Equals(first, header, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path} must start with the line '{header}'.");
        }

        int columns = header.Split(',').Length;
        for (int number = 2; reader.ReadLine() is { } text; number++)
        {
            if (text.Length == 0)
            {
                continue;
            }

            string[] cells = text.Split(',');
            if (cells.Length != columns)
            {
                throw new InvalidDataException($"{path}, line {number.ToString(CultureInfo.InvariantCulture)}: {columns} values expected.");
            }

            yield return cells;
        }
    }

    /// <summary>Writes a CSV file with plain line feeds, so that it is the same file on every system.</summary>
    public static void Write(string path, string header, IEnumerable<string> rows)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        using StreamWriter writer = new(path) { NewLine = "\n" };
        writer.WriteLine(header);
        foreach (string row in rows)
        {
            writer.WriteLine(row);
        }
    }

    public static int Int(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    public static long Long(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    public static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
}
