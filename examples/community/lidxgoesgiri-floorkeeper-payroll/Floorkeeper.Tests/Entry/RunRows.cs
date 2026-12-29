using System.Globalization;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Entry;

/// <summary>What a page shows of the rows of a table.</summary>
internal static class RunRows
{
    private static readonly string[] _header = RunTable.Header(isCash: true).Split(',');

    public static decimal Money(string[] row) => Number(row[Array.IndexOf(_header, "ending_balance")]);

    /// <summary>As the Engine reports it, with every charge as a loss.</summary>
    public static decimal Drawdown(string[] row) => Number(row[Array.IndexOf(_header, "max_drawdown_percent")]);

    /// <summary>Without the wages, which only the table of a cash account has.</summary>
    public static decimal DrawdownWithoutWages(string[] row) => Number(row[Array.IndexOf(_header, "drawdown_without_charges_percent")]);

    /// <summary>The value in the middle, or halfway between the two in the middle.</summary>
    public static decimal Middle(IEnumerable<decimal> values)
    {
        decimal[] sorted = [.. values.Order()];
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2m;
    }

    /// <summary>A tenth of the values are at or below this one.</summary>
    public static decimal WorstTenth(decimal[] values) => values.Order().ElementAt((values.Length - 1) / 10);

    public static string Text(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The drawdown in the middle of these runs and, in brackets, the deepest.</summary>
    public static string Drawdowns(string[][] rows) =>
        string.Create(CultureInfo.InvariantCulture, $"{Middle(rows.Select(Drawdown)):0.0}% ({rows.Max(Drawdown):0.0}%)");

    /// <summary>The runs that a sheet of coins stands for: one in every month from the first of the coin to <paramref name="to"/>, or to its last with prices.</summary>
    public static string[] Openings(string sheet, string to) =>
        [.. from row in File.ReadLines(sheet).Skip(1).Select(line => line.Split(','))
            where row[1] == "spot"
            let last = row[9].Length > 0 && string.CompareOrdinal(row[9], to) < 0 ? row[9] : to
            from month in Enumerable.Range(0, 99).Select(months => Later(row[2], months))
            where string.CompareOrdinal(month, last) <= 0
            select $"{row[0][..^"USDT".Length]},{month}"];

    /// <summary>The month that comes so many months after this one.</summary>
    public static string Later(string month, int months) =>
        DateOnly.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture).AddMonths(months).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
}
