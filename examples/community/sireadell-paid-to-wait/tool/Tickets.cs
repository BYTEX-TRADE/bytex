namespace Sireadell.PaidToWait.Tool;

/// <summary>
/// <c>tickets</c>: every future sold, what its ticket promised in dollars, what the account held at spot when it was gone,
/// and where the difference came from. Written as a Markdown table.
/// </summary>
internal static class Tickets
{
    public static int Run(Dictionary<string, string> options)
    {
        Replay run = Replay.Load(Program.Need(options, "result"), Program.Need(options, "catalog"), Program.From(options), Program.Decimal(options, "extra", "0"));
        Console.WriteLine("| Sold | Future | Days | Premium a year | Worth before | On the ticket | Delivered | Earned | Gap | Fees | Not covered | Premium left | Ended by |");
        Console.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (Ticket t in run.Tickets)
        {
            string days = t.Closed ? FormattableString.Invariant($"{t.Days:0}") : "";
            Print($"| {Markets.Stamp(t.SoldAt, "yyyy-MM-dd")} | {t.Market.Symbol} | {days} | {100m * t.YearlyPremium:0.0} % | {t.CoinsBefore * t.SpotBefore:0} | {t.Dollars:0} | {t.Delivered:0} | {t.Delivered - (t.CoinsBefore * t.SpotBefore):0} | {t.Delivered - t.Dollars:0} | {t.FeePart:0} | {t.RestPart:0} | {t.PremiumPart:0} | {(t.Closed ? t.Settled ? "delivery" : t.Rolled ? "switch" : "trend up" : "still sold")} |");
        }

        Ticket[] closed = [.. run.Tickets.Where(t => t.Closed)];
        Ticket[] rolled = [.. closed.Where(t => t.Rolled)];
        Ticket[] early = [.. closed.Where(t => !t.Rolled)];
        Console.WriteLine();
        Print($"held to the switch: {rolled.Length}, average shortfall {Average(rolled):0.000} % of the ticket, worst {Worst(rolled):0.000} %");
        Print($"left early, trend up: {early.Length}, average shortfall {Average(early):0.000} % of the ticket, worst {Worst(early):0.000} %");
        Print($"earned over the spot value before the sale: {closed.Count(t => t.Delivered > t.CoinsBefore * t.SpotBefore)} of {closed.Length} tickets, {100m * closed.Sum(t => (t.Delivered / (t.CoinsBefore * t.SpotBefore)) - 1m):0.00} % in all");
        return 0;
    }

    /// <summary>
    /// Fees and the premium still left in the future, as a part of the ticket. The coins that no contract covered are left
    /// out: they are not on the ticket, and what they do depends on the coin's price.
    /// </summary>
    internal static decimal Shortfall(Ticket t) => -100m * (t.FeePart + t.PremiumPart) / t.Dollars;

    internal static decimal Average(Ticket[] tickets) => tickets.Length == 0 ? 0m : tickets.Average(Shortfall);

    private static decimal Worst(Ticket[] tickets) => tickets.Length == 0 ? 0m : tickets.Max(Shortfall);

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
